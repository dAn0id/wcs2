using System.Text.Json;

namespace WCS2.Core;

internal static partial class GameplayConfigPatcher
{
    internal sealed record Change(string Mode, string Path, string Values)
    {
        public override string ToString() => $"[{Mode}] {Path}: {Values}";
    }

    private static string Short(string text, int limit)
    {
        text = new string(text.Select(c => char.IsControl(c) || c is '<' or '>' ? ' ' : c).ToArray());
        if (text.Length <= limit) return text;
        int end = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..end] + "…";
    }

    private static string Summary(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined => "missing",
        JsonValueKind.Object => "{…}",
        JsonValueKind.Array => Short(JsonSerializer.Serialize(value), 24),
        JsonValueKind.String => "\"" + Short(value.GetString()!, 22) + "\"",
        _ => Short(value.GetRawText(), 22)
    };

    // Compare the actual patch dry run with both inputs. The second pass
    // reports remaining differences that only a full replacement would affect.
    internal static List<Change> Preview(RaceRegistry.DefaultConfigDiff file)
    {
        if (file.IsNew) return [new("Replace", "New file", "Install bundled copy")];
        try
        {
            string live = File.ReadAllText(file.TargetPath);
            string stock = File.ReadAllText(file.SourcePath);
            bool shop = file.RelativePath == "items.json";
            var patch = Merge(live, stock, shop);
            using var before = JsonDocument.Parse(live, Options);
            using var after = JsonDocument.Parse(patch.Text, Options);
            using var template = JsonDocument.Parse(stock, Options);
            var changes = new List<Change>();
            Compare(before.RootElement, after.RootElement, "", "Patch");
            Compare(after.RootElement, template.RootElement, "", "Replace");
            if (changes.Count == 0) changes.Add(new("Replace", "Text only", "Comments, layout or order"));
            return changes;

            void Compare(JsonElement a, JsonElement b, string path, string mode)
            {
                if (a.ValueKind != JsonValueKind.Undefined && b.ValueKind != JsonValueKind.Undefined &&
                    JsonElement.DeepEquals(a, b)) return;
                if (a.ValueKind == JsonValueKind.Object && b.ValueKind == JsonValueKind.Object)
                {
                    Walk(Fields(a), Fields(b));
                    return;
                }
                if (a.ValueKind == JsonValueKind.Array && b.ValueKind == JsonValueKind.Array)
                {
                    string name = path.Split('.').Last().ToLowerInvariant();
                    string? id = name is "" or "skills" ? "key" :
                        name == "actions" || name.EndsWith("_actions", StringComparison.Ordinal) ? "type" : null;
                    if (id != null)
                    {
                        var left = Index(a, id);
                        var right = Index(b, id);
                        if (!left.Values.Concat(right.Values).Any(v => v.ValueKind == JsonValueKind.Undefined))
                        {
                            Walk(left, right);
                            return;
                        }
                    }
                }
                string label = path.Length > 52 ? "…" + path[^51..] : path;
                changes.Add(new(mode, Short(label, 52), Summary(a) + " → " +
                    (b.ValueKind == JsonValueKind.Undefined ? "removed" : Summary(b))));

                void Walk(Dictionary<string, JsonElement> left, Dictionary<string, JsonElement> right)
                {
                    foreach (string key in left.Keys.Union(right.Keys, StringComparer.OrdinalIgnoreCase))
                        Compare(left.GetValueOrDefault(key), right.GetValueOrDefault(key),
                            path.Length == 0 ? key : path + "." + key, mode);
                }
            }
        }
        catch (Exception)
        {
            return [new("Check", "Preview unavailable", "Check JSON and matching keys")];
        }
    }

    internal static IEnumerable<string> PreviewLines(RaceRegistry.DefaultConfigDiff file, int limit = 12)
    {
        var changes = Preview(file);
        foreach (var change in changes.Take(limit)) yield return change.ToString();
        if (changes.Count > limit) yield return $"+ {changes.Count - limit} more differences. Compare the files for full details.";
    }
}
