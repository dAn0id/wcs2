using System.Text;
using System.Text.Json;

namespace WCS2.Menus;

// Only called after startup seeding and validation. Reloads and dry runs must never migrate.
internal static class UiVersionMigration
{
    internal const string Marker = ".wcs-ui2-migrated";
    internal const string Backup = "ui.json.pre-ui2.bak";

    internal static MenuCatalog LoadForStartup(string dir, Action<string> info, Action<Exception> warning)
    {
        var current = MenuCatalog.Load(dir);
        if (!current.Valid) return current;
        try
        {
            if (!Apply(dir)) return current;
            info("Migrated ui.json to UI 2. Set uiVersion to 1 and reload to use the original layout.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            warning(ex);
        }
        return MenuCatalog.Load(dir);
    }

    private static bool Apply(string dir)
    {
        string path = Path.Combine(dir, "ui.json");
        string marker = Path.Combine(dir, Marker);
        if (File.Exists(marker) || !File.Exists(path)) return false;
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Cannot replace a linked ui.json.");

        byte[] bytes = File.ReadAllBytes(path);
        int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var reader = new Utf8JsonReader(bytes.AsSpan(offset), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        bool changed = false;
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName ||
                !reader.ValueTextEquals("uiVersion"u8)) continue;
            if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out int version) ||
                version is not (1 or 2)) throw new JsonException("Invalid uiVersion.");
            if (version == 1)
            {
                // Both values are one byte. Keep comments, translations, BOM and line endings intact.
                int index = checked(offset + (int)reader.TokenStartIndex);
                string backup = Path.Combine(dir, Backup);
                if (!File.Exists(backup)) File.Copy(path, backup);
                if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(bytes))
                    throw new IOException("Existing UI backup differs from ui.json.");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.Copy(path, temp);
                    using (var stream = File.OpenWrite(temp))
                    {
                        stream.Position = index;
                        stream.WriteByte((byte)'2');
                    }
                    if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                        throw new IOException("ui.json changed during migration.");
                    File.Move(temp, path, overwrite: true);
                    changed = true;
                }
                finally { File.Delete(temp); }
            }
            break;
        }

        // Record UI 2 installations too, so a later manual opt-out survives restarts.
        using var stamp = new FileStream(marker, FileMode.CreateNew, FileAccess.Write);
        stamp.Write("3.7.2\n"u8);
        return changed;
    }
}
