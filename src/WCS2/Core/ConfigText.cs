using System.Text;
using System.Text.Json;

namespace WCS2.Core;

// Use token offsets rather than line patterns: comments, escaped quotes and URLs can all contain JSON punctuation.
internal static class ConfigText
{
    private readonly record struct Field(string Name, int Start, int End, bool Object);

    private static List<Field> Fields(byte[] bytes)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        var result = new List<Field>();
        var parents = new Stack<string>();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject && parents.Count > 0) parents.Pop();
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            string name = (parents.TryPeek(out var parent) ? parent + "/" : "") + reader.GetString();
            reader.Read();
            int start = (int)reader.TokenStartIndex;
            bool obj = reader.TokenType == JsonTokenType.StartObject;
            if (obj) parents.Push(name);
            if (reader.TokenType == JsonTokenType.StartArray) reader.Skip();
            result.Add(new(name, start, (int)reader.BytesConsumed, obj));
        }
        return result;
    }

    private static int AfterComma(byte[] bytes, int end)
    {
        int i = end;
        while (i < bytes.Length && bytes[i] is 32 or 9) i++;
        return i < bytes.Length && bytes[i] == ',' ? i + 1 : end;
    }

    private static string Tail(byte[] bytes, int offset)
    {
        int end = offset;
        while (end < bytes.Length && bytes[end] != '\n' && bytes[end] != '\r') end++;
        return Encoding.UTF8.GetString(bytes, offset, end - offset).Trim();
    }

    internal static string AddHelp(string text, string template)
    {
        var defaults = Encoding.UTF8.GetBytes(template);
        var help = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in Fields(defaults))
        {
            string tail = Tail(defaults, AfterComma(defaults, field.End));
            if (tail.StartsWith("//", StringComparison.Ordinal)) help[field.Name] = tail;
        }
        if (help.Count == 0) return text;

        var bytes = Encoding.UTF8.GetBytes(text);
        using var output = new MemoryStream();
        int last = 0;
        foreach (var field in Fields(bytes))
        {
            if (!help.TryGetValue(field.Name, out var comment)) continue;
            int pos = AfterComma(bytes, field.End);
            // Never replace an admin note or comment out another field on a compact line.
            if (Tail(bytes, pos).Length != 0) continue;
            output.Write(bytes, last, pos - last);
            output.Write(Encoding.UTF8.GetBytes(" " + comment));
            last = pos;
        }
        if (last == 0) return text;
        output.Write(bytes, last, bytes.Length - last);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    // Convert only the root setting. Older updaters may already have appended
    // telemetry_enabled=true to an opted-out file. A false value always wins.
    internal static string ConvertTelemetry(string text, bool legacy = false)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        var spans = new List<(int Start, int End)>();
        bool enabled = true, convert = false;
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) continue;
            bool nested = string.Equals(reader.GetString(), "telemetry", StringComparison.OrdinalIgnoreCase);
            if (!nested && !string.Equals(reader.GetString(), "telemetry_enabled", StringComparison.OrdinalIgnoreCase)) continue;
            convert |= legacy != nested;
            int start = (int)reader.TokenStartIndex;
            reader.Read();
            using var value = JsonDocument.ParseValue(ref reader);
            var root = value.RootElement;
            if (nested && root.ValueKind == JsonValueKind.Object)
            {
                foreach (var field in root.EnumerateObject())
                    if (field.Name.Equals("enabled", StringComparison.OrdinalIgnoreCase))
                        enabled &= field.Value.ValueKind == JsonValueKind.True;
            }
            else enabled &= !nested && root.ValueKind == JsonValueKind.True;
            spans.Add((start, (int)reader.BytesConsumed));
        }
        if (!convert && spans.Count <= 1) return text;

        var result = new StringBuilder();
        int last = 0;
        foreach (var (start, end) in spans)
        {
            result.Append(Encoding.UTF8.GetString(bytes, last, start - last));
            if (last == 0)
            {
                result.Append(legacy ? "\"telemetry\": { \"enabled\": " : "\"telemetry_enabled\": ");
                result.Append(enabled ? "true" : "false");
                if (legacy) result.Append(" }");
                last = end;
            }
            else last = AfterComma(bytes, end);
        }
        result.Append(Encoding.UTF8.GetString(bytes, last, bytes.Length - last));
        return result.ToString();
    }

    // Edit the selected scalar without reserializing unrelated settings.
    internal static string SetScalar(string text, string name, JsonElement value)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var fields = Fields(bytes).Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (fields.Count == 0)
        {
            string template = JsonSerializer.Serialize(new Dictionary<string, JsonElement> { [name] = value });
            var added = WcsJsonPatcher.TryAddMissingKeys(text, template, "Admin Settings");
            return added.PatchedText ?? throw new JsonException(added.Error);
        }
        var field = fields.Single();
        if (field.Object || bytes[field.Start] == '[') throw new JsonException("Expected a scalar setting.");
        return Encoding.UTF8.GetString(bytes.AsSpan(0, field.Start)) + value.GetRawText()
            + Encoding.UTF8.GetString(bytes.AsSpan(field.End));
    }
}
