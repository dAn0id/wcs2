using System.Text;
using System.Text.Json;

namespace WCS2.Core;

/// <summary>
/// WCS-90: adds top-level keys that exist in the bundled default wcs.json but are
/// missing from the live wcs.json (e.g. after skipping several WCS2 versions),
/// without touching any existing value, comment, or formatting. The merge is
/// textual: new keys are inserted before the root object's closing brace, so
/// JSONC comments survive (a parse+serialize round-trip would destroy them).
/// Nested objects are only added as a whole when their top-level key is missing.
/// The result is validated before it is returned: it must parse, contain every
/// default key, and keep every pre-existing live value unchanged.
/// </summary>
public static class WcsJsonPatcher
{
    public sealed record PatchResult(
        bool Success,
        IReadOnlyList<string> AddedKeys,
        string? PatchedText,
        string? Error);

    private static readonly JsonDocumentOptions JsoncOpts = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static PatchResult TryAddMissingKeys(string liveText, string defaultText, string marker)
    {
        JsonDocument liveDoc;
        JsonDocument defaultDoc;
        try
        {
            liveDoc = JsonDocument.Parse(liveText, JsoncOpts);
        }
        catch (JsonException ex)
        {
            return Fail($"live wcs.json is not valid JSONC ({ex.Message}); nothing was changed.");
        }

        try
        {
            defaultDoc = JsonDocument.Parse(defaultText, JsoncOpts);
        }
        catch (JsonException ex)
        {
            liveDoc.Dispose();
            return Fail($"bundled default wcs.json is not valid JSONC ({ex.Message}); nothing was changed.");
        }

        using (liveDoc)
        using (defaultDoc)
        {
            if (liveDoc.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("live wcs.json root is not a JSON object; nothing was changed.");
            if (defaultDoc.RootElement.ValueKind != JsonValueKind.Object)
                return Fail("bundled default wcs.json root is not a JSON object; nothing was changed.");

            if (defaultDoc.RootElement.TryGetProperty("telemetry_enabled", out _))
            {
                string migrated = ConfigText.ConvertTelemetry(liveText);
                if (migrated != liveText)
                    return TryAddMissingKeys(migrated, defaultText, marker);
            }

            var liveKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in liveDoc.RootElement.EnumerateObject())
                liveKeys.Add(prop.Name);

            var missing = new List<JsonProperty>();
            foreach (var prop in defaultDoc.RootElement.EnumerateObject())
            {
                if (!liveKeys.Contains(prop.Name))
                    missing.Add(prop);
            }

            if (missing.Count == 0)
            {
                string annotated = ConfigText.AddHelp(liveText, defaultText);
                string? error = ValidatePatched(annotated, liveDoc.RootElement, defaultDoc.RootElement);
                return error == null ? new PatchResult(true, Array.Empty<string>(), annotated, null) : Fail(error);
            }

            int closeBrace = FindRootCloseBrace(liveText);
            if (closeBrace < 0)
                return Fail("could not locate the root object's closing brace in live wcs.json; nothing was changed.");

            string insertion = BuildInsertion(liveText, closeBrace, missing, marker);
            string patched = ConfigText.AddHelp(liveText[..closeBrace] + insertion + liveText[closeBrace..], defaultText);

            string? validationError = ValidatePatched(patched, liveDoc.RootElement, defaultDoc.RootElement);
            if (validationError != null)
                return Fail($"patched wcs.json failed validation ({validationError}); nothing was changed.");

            return new PatchResult(
                true,
                missing.Select(p => p.Name).ToList(),
                patched,
                null);
        }
    }

    private static PatchResult Fail(string error)
        => new(false, Array.Empty<string>(), null, error);

    private static string BuildInsertion(
        string liveText, int closeBrace, List<JsonProperty> missing, string marker)
    {
        // Decide whether a comma must separate the last existing property from
        // the first inserted one: not needed for an empty object or when the
        // live file already ends its property list with a trailing comma.
        char prev = PreviousSignificantChar(liveText, closeBrace);
        var sb = new StringBuilder();
        if (prev != '{' && prev != ',')
            sb.Append(',');
        sb.Append('\n');
        sb.Append("  // Added by wcs_sync_defaults patch (").Append(marker)
          .Append("): keys introduced by newer WCS2 versions; existing values were not changed.\n");
        for (int i = 0; i < missing.Count; i++)
        {
            sb.Append("  ")
              .Append(JsonSerializer.Serialize(missing[i].Name))
              .Append(": ")
              .Append(SerializeValueIndented(missing[i].Value));
            if (i < missing.Count - 1)
                sb.Append(',');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private static string SerializeValueIndented(JsonElement value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            value.WriteTo(writer);
        }
        string json = Encoding.UTF8.GetString(stream.ToArray());
        // Re-indent continuation lines (nested objects/arrays) by two spaces so
        // the inserted block aligns with the surrounding top-level properties.
        return json.Replace("\n", "\n  ");
    }

    private static string? ValidatePatched(string patched, JsonElement liveRoot, JsonElement defaultRoot)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(patched, JsoncOpts);
        }
        catch (JsonException ex)
        {
            return ex.Message;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return "patched root is not a JSON object";

            var patchedProps = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in doc.RootElement.EnumerateObject())
                patchedProps[prop.Name] = prop.Value;

            foreach (var prop in defaultRoot.EnumerateObject())
            {
                if (!patchedProps.ContainsKey(prop.Name))
                    return $"default key '{prop.Name}' is still missing";
            }

            foreach (var prop in liveRoot.EnumerateObject())
            {
                if (!patchedProps.TryGetValue(prop.Name, out var patchedValue))
                    return $"existing key '{prop.Name}' disappeared";
                if (!JsonElement.DeepEquals(prop.Value, patchedValue))
                    return $"existing value of '{prop.Name}' changed";
            }

            return null;
        }
    }

    /// <summary>
    /// Finds the index of the root object's closing brace, skipping strings and
    /// JSONC comments. Returns -1 when no balanced root object exists.
    /// </summary>
    private static int FindRootCloseBrace(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                i = SkipString(text, i);
                if (i < 0)
                    return -1;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                int eol = text.IndexOf('\n', i);
                if (eol < 0)
                    return -1;
                i = eol;
            }
            else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                    return -1;
                i = end + 1;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
                if (depth < 0)
                    return -1;
            }
        }
        return -1;
    }

    private static int SkipString(string text, int start)
    {
        for (int i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
                i++;
            else if (text[i] == '"')
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Last non-whitespace, non-comment character before <paramref name="index"/>,
    /// found by scanning forward so commas inside comments/strings never count.
    /// Only used to decide on the separating comma before inserted keys.
    /// </summary>
    private static char PreviousSignificantChar(string text, int index)
        => LastSignificantBefore(text, index);

    private static char LastSignificantBefore(string text, int index)
    {
        char last = '\0';
        for (int i = 0; i < index; i++)
        {
            char c = text[i];
            if (c == '"')
            {
                int end = SkipString(text, i);
                if (end < 0)
                    break;
                last = '"';
                i = end;
            }
            else if (c == '/' && i + 1 < index && text[i + 1] == '/')
            {
                int eol = text.IndexOf('\n', i);
                if (eol < 0 || eol >= index)
                    break;
                i = eol;
            }
            else if (c == '/' && i + 1 < index && text[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0 || end + 1 >= index)
                    break;
                i = end + 1;
            }
            else if (!char.IsWhiteSpace(c))
            {
                last = c;
            }
        }
        return last;
    }
}
