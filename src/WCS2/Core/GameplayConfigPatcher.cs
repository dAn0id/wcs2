using System.Text;
using System.Text.Json;

namespace WCS2.Core;

// Walk parsed objects for matching, but splice only new fields into the original
// UTF-8 bytes. Re-serializing the whole document would discard JSONC comments.
internal static partial class GameplayConfigPatcher
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
    };

    private static Dictionary<string, JsonElement> Fields(JsonElement obj) =>
        obj.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);

    private static string Identity(JsonElement obj, string field)
    {
        if (obj.ValueKind != JsonValueKind.Object || !Fields(obj).TryGetValue(field, out var value)
            || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"Missing or invalid '{field}'.");
        return value.GetString()!.Trim();
    }

    private static Dictionary<string, JsonElement> Index(JsonElement array, string field)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in array.EnumerateArray())
        {
            string key = Identity(entry, field);
            if (result.TryAdd(key, entry)) continue;
            if (field == "key") throw new InvalidDataException($"Duplicate key '{key}'.");
            // Multiple actions can share a type. Never infer identity by position.
            result[key] = default;
        }
        return result;
    }

    internal static (string Text, int Added) Merge(string live, string template, bool shop)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(live);
        using var original = JsonDocument.Parse(bytes, Options);
        using var defaults = JsonDocument.Parse(template, Options);
        var root = original.RootElement;
        var source = defaults.RootElement;
        var expected = shop ? JsonValueKind.Array : JsonValueKind.Object;
        if (root.ValueKind != expected || source.ValueKind != expected)
            throw new InvalidDataException("Unexpected configuration root.");
        if (!shop && !Identity(root, "key").Equals(Identity(source, "key"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Race keys do not match.");

        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        reader.Read();
        using var output = new MemoryStream();
        int cursor = 0, added = 0;
        string newline = live.Contains("\r\n") ? "\r\n" : "\n";
        Visit(ref reader, root, source, shop ? "items" : "race");
        if (added == 0) return (live, 0);
        output.Write(bytes.AsSpan(cursor));
        string result = Encoding.UTF8.GetString(output.ToArray());
        using var verified = JsonDocument.Parse(result, Options);
        return (result, added);

        void Visit(ref Utf8JsonReader r, JsonElement current, JsonElement bundled, string name)
        {
            if (current.ValueKind != bundled.ValueKind) { r.Skip(); return; }
            if (current.ValueKind == JsonValueKind.Array)
            {
                bool actions = name.Equals("actions", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("_actions", StringComparison.OrdinalIgnoreCase);
                if (!actions && name != "items" && !name.Equals("skills", StringComparison.OrdinalIgnoreCase))
                {
                    r.Skip();
                    return;
                }
                string id = actions ? "type" : "key";
                var targets = Index(current, id);
                var sources = Index(bundled, id);
                foreach (var entry in current.EnumerateArray())
                {
                    r.Read();
                    string key = Identity(entry, id);
                    if (targets[key].ValueKind == JsonValueKind.Object &&
                        sources.TryGetValue(key, out var match) && match.ValueKind == JsonValueKind.Object)
                        Visit(ref r, entry, match, id);
                    else r.Skip();
                }
                r.Read();
                return;
            }
            if (current.ValueKind != JsonValueKind.Object) { r.Skip(); return; }

            var fields = Fields(current);
            var baseline = Fields(bundled);
            // A level_values entry takes precedence over a flat params entry.
            // Adding it blindly could silently undo an operator's fixed amount.
            if (name == "type")
            {
                ProtectOverride("params", "level_values");
                ProtectOverride("level_values", "params");
            }

            void ProtectOverride(string existing, string incoming)
            {
                if (!fields.TryGetValue(existing, out var local) || local.ValueKind != JsonValueKind.Object ||
                    !baseline.TryGetValue(incoming, out var defaultsBlock) || defaultsBlock.ValueKind != JsonValueKind.Object)
                    return;
                var filtered = Fields(defaultsBlock);
                int initial = filtered.Count;
                foreach (var prop in local.EnumerateObject()) filtered.Remove(prop.Name);
                if (filtered.Count == initial) return;
                if (filtered.Count == 0) baseline.Remove(incoming);
                else baseline[incoming] = JsonSerializer.SerializeToElement(filtered);
            }

            var missing = baseline.Where(p => !fields.ContainsKey(p.Key)
                && !p.Key.Equals("skills", StringComparison.OrdinalIgnoreCase)
                && !p.Key.Equals("actions", StringComparison.OrdinalIgnoreCase)
                && !p.Key.EndsWith("_actions", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (missing.Length > 0)
            {
                int start = checked((int)r.TokenStartIndex + 1);
                output.Write(bytes.AsSpan(cursor, start - cursor));
                cursor = start;
                string prefix = newline + new string(' ', (r.CurrentDepth + 1) * 2);
                string insertion = prefix + string.Join("," + prefix, missing.Select(p =>
                    JsonSerializer.Serialize(p.Key) + ": " + p.Value.GetRawText()));
                if (fields.Count > 0) insertion += ",";
                if (bytes[start] != '\r' && bytes[start] != '\n')
                    insertion += newline + new string(' ', r.CurrentDepth * 2);
                output.Write(Encoding.UTF8.GetBytes(insertion));
                added += missing.Length;
            }
            foreach (var prop in current.EnumerateObject())
            {
                r.Read(); // property name
                r.Read(); // value
                if (baseline.TryGetValue(prop.Name, out var value))
                    Visit(ref r, prop.Value, value, prop.Name);
                else r.Skip();
            }
            r.Read(); // closing brace
        }
    }
}
