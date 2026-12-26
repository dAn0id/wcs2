using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace WCS2.Services;

internal static class WorkshopMigration
{
    internal const string Item = "3861001356";
    private const string ServerKey = "mm_extra_addons";
    private const string ClientKey = "mm_client_extra_addons";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Anchor the shared config to this plugin installation, independent of the
    // engine working directory and other AMP instances on the same host.
    internal static string GameRoot(string game, string module)
    {
        if (Path.IsPathFullyQualified(module))
        {
            var plugins = new DirectoryInfo(module).Parent;
            if (plugins?.Name == "plugins" && plugins.Parent?.Name == "counterstrikesharp" &&
                plugins.Parent.Parent?.Name == "addons" && plugins.Parent.Parent.Parent is { } root)
                return root.FullName;
        }

        // Nonstandard plugin layout. Some hosts supply game/ rather than game/csgo/.
        string csgo = Path.Combine(game, "csgo");
        return Directory.Exists(Path.Combine(csgo, "cfg")) ? csgo : game;
    }

    // Human Rift requires a server mount from 3.1 onward.
    internal static bool RequiresServer(string version) =>
        UpdateService.TryParseSemVer(version, out var target)
            ? target >= new Version(3, 1)
            : throw new InvalidDataException($"Unknown WCS2 version: {version}");

    internal static string Migrate(string text, bool server)
    {
        string target = server ? ServerKey : ClientKey;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool registered = false;
        string result = Regex.Replace(text, @"(?im)^[ \t]*""?(mm_(?:client_)?extra_addons)\b[^\r\n]*", line =>
        {
            string key = line.Groups[1].Value;
            var parts = Regex.Match(line.Value, @"^([ \t]*\w+[ \t]+)(""[0-9, \t]*""|[0-9,]+)([ \t]*(?://.*)?)$");
            if (!seen.Add(key) || !parts.Success)
                throw new InvalidDataException($"Ambiguous {key} in multiaddonmanager.cfg. Review it manually.");
            var ids = parts.Groups[2].Value.Trim('"').Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
            int removed = ids.RemoveAll(id => id == Item);
            registered |= removed > 0;
            bool wanted = key.Equals(target, StringComparison.OrdinalIgnoreCase);
            if (removed == (wanted ? 1 : 0)) return line.Value;
            if (wanted) ids.Add(Item);
            return parts.Groups[1].Value + "\"" + string.Join(",", ids) + "\"" + parts.Groups[3].Value;
        });
        // Only the installer opts servers into Workshop downloads.
        if (!registered) return text;
        if (seen.Contains(target)) return result;
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        return result + (result.EndsWith('\n') ? "" : nl) + target + " \"" + Item + "\"" + nl;
    }

    internal sealed record Change(string SrcFile, string DestPath, string Backup)
    {
        internal void CheckUnchanged()
        {
            if (!File.ReadAllBytes(DestPath).SequenceEqual(File.ReadAllBytes(Backup)))
                throw new IOException($"Configuration changed during migration: {DestPath}");
        }
    }

    internal static Change? Stage(string game, string version, string? stagingDir = null)
        => StageConfig(game, text => Migrate(text, RequiresServer(version)), stagingDir);

    internal static Change? StageConfig(string game, Func<string, string> transform, string? stagingDir = null)
    {
        string dir = Path.Combine(game, "cfg", "multiaddonmanager");
        string path = Path.Combine(dir, "multiaddonmanager.cfg");
        if (new DirectoryInfo(Path.Combine(game, "cfg")).LinkTarget != null ||
            new DirectoryInfo(dir).LinkTarget != null || new FileInfo(path).LinkTarget != null)
            throw new IOException($"Refusing to edit linked configuration: {path}");
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string before = Utf8.GetString(bytes.AsSpan(bom ? Encoding.UTF8.Preamble.Length : 0));
        string after = transform(before);
        if (before == after) return null;

        string token = Guid.NewGuid().ToString("N");
        string staged = Path.Combine(stagingDir ?? dir, $"multiaddonmanager.cfg.{token}.tmp");
        string backup = $"{path}.wcs2-{token}.bak";
        File.Copy(path, backup);
        try
        {
            if (!File.ReadAllBytes(backup).SequenceEqual(bytes))
                throw new IOException($"Configuration changed during migration: {path}");
            using var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(stream.SafeFileHandle, File.GetUnixFileMode(path));
            if (bom) stream.Write(Encoding.UTF8.Preamble);
            stream.Write(Utf8.GetBytes(after));
            return new Change(staged, path, backup);
        }
        catch
        {
            File.Delete(staged);
            throw;
        }
    }

    // Older builds cannot migrate during install. Complete the transition on first load.
    internal static void OnLoad(string game, string module, string version, ILogger log)
    {
        string stamp = Path.Combine(module, "configs", ".wcs-workshop-version");
        try
        {
            // A legacy downgrade only updates the older config stamp. Check both
            // so reinstalling the same version after a downgrade runs again.
            string configStamp = Path.Combine(module, "configs", ".wcs-config-version");
            if (File.Exists(stamp) && File.ReadAllText(stamp) == version &&
                File.Exists(configStamp) && File.ReadAllText(configStamp) == version) return;
            if (Stage(GameRoot(game, module), version) is { } change)
            {
                try
                {
                    change.CheckUnchanged();
                    File.Move(change.SrcFile, change.DestPath, overwrite: true);
                }
                finally { File.Delete(change.SrcFile); }
                log.LogWarning("[WCS2] Migrated multiaddonmanager.cfg. Restart CS2 and reconnect to load Workshop resources.");
            }
            File.WriteAllText(stamp, version);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "[WCS2] Workshop migration failed. Check multiaddonmanager.cfg. Will retry on plugin load.");
        }
    }
}
