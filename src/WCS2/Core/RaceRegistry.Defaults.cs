using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;

namespace WCS2.Core;

public sealed partial class RaceRegistry
{
    // Keep the previous bundle's fingerprints outside defaults/, which is replaced
    // before the new plugin loads. Never infer a baseline from an operator's file.
    internal const string DefaultStamp = ".wcs-defaults.json";
    private sealed record Baseline(string Version, Dictionary<string, string> Hashes);

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))));

    private static void SaveBaseline(string stamp, Baseline baseline)
    {
        string temp = stamp + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(baseline));
            File.Move(temp, stamp, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    // Before the built-in updater replaces defaults/, compare the working files
    // directly to this installation's templates. Recheck after hot reload in
    // case an admin edited the file while the update was being installed.
    internal static void CaptureStockConfigs(string moduleDir, string version, ILogger logger)
    {
        string live = Path.Combine(moduleDir, "configs");
        if (!Directory.Exists(live)) return;
        var stock = new Dictionary<string, string>();
        var files = DefaultConfigSync.EnumerateSyncable(moduleDir);
        foreach (var file in files)
        {
            if (file.IsNew) continue;
            try
            {
                string hash = Fingerprint(File.ReadAllText(file.SourcePath));
                if (Fingerprint(File.ReadAllText(file.TargetPath)) == hash)
                    stock[file.RelativePath.Replace(Path.DirectorySeparatorChar, '/')] = hash;
                else
                    logger.LogInformation("[WCS2] Keeping customized {File}.", file.RelativePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "[WCS2] Skipping unreadable {File}.", file.RelativePath);
            }
        }
        SaveBaseline(Path.Combine(live, DefaultStamp), new Baseline(version, stock));
        logger.LogInformation("[WCS2] {Count} of {Total} working configs match the installed race and shop defaults.",
            stock.Count, files.Count);
    }

    internal void RefreshUnmodifiedDefaults(string moduleDir, string version)
    {
        string live = Path.Combine(moduleDir, "configs");
        string stamp = Path.Combine(live, DefaultStamp);
        try
        {
            if (!Version.TryParse(version, out var current) || !Directory.Exists(live)) return;
            Baseline? previous = null;
            if (File.Exists(stamp))
            {
                try { previous = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(stamp)); }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "[WCS2] Invalid default fingerprints. Preserving live configs.");
                }
            }

            // Never install older templates during a rollback. Record their hashes
            // so that the next upgrade also compares against the correct bundle.
            bool upgrade = Version.TryParse(previous?.Version, out var old) && current > old;
            if (current == old && previous?.Hashes != null) return;
            var files = DefaultConfigSync.EnumerateSyncable(moduleDir);
            if (files.Count == 0) return;
            var next = new Dictionary<string, string>();
            int updated = 0, preserved = 0;
            foreach (var file in files)
            {
                string key = file.RelativePath.Replace(Path.DirectorySeparatorChar, '/');
                try
                {
                    string template = File.ReadAllText(file.SourcePath);
                    string hash = Fingerprint(template);
                    next[key] = hash;
                    if (file.IsNew) continue;

                    string path = file.TargetPath;
                    string active = Fingerprint(File.ReadAllText(path));
                    if (active == hash) continue;
                    if (!upgrade || previous?.Hashes == null ||
                        !previous.Hashes.TryGetValue(key, out var prior) || active != prior ||
                        File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                        File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint))
                    {
                        preserved++;
                        continue;
                    }

                    // Reject malformed replacement JSON before touching either live file or backup.
                    bool valid = key == "items.json"
                        ? JsonSerializer.Deserialize<List<ItemDefinition>>(template, JsonOpts) is { Count: > 0 } items &&
                          items.All(i => !string.IsNullOrWhiteSpace(i?.Key))
                        : !string.IsNullOrWhiteSpace(JsonSerializer.Deserialize<RaceDefinition>(template, JsonOpts)?.Key);
                    if (!valid) throw new InvalidDataException("Missing race or shop item keys.");

                    string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        File.WriteAllText(tmp, template);
                        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, File.GetUnixFileMode(path));
                        if (Fingerprint(File.ReadAllText(path)) != prior)
                        {
                            preserved++;
                            continue;
                        }
                        File.Replace(tmp, path, path + ".pre-update.bak");
                        updated++;
                        _logger.LogInformation("[WCS2] Updated unmodified default {File}.", key);
                    }
                    finally { File.Delete(tmp); }
                }
                catch (Exception ex)
                {
                    next.Remove(key);
                    _logger.LogWarning(ex, "[WCS2] Could not refresh {File}. Review with wcs_sync_defaults list.", key);
                }
            }

            SaveBaseline(stamp, new Baseline(version, next));
            _logger.LogInformation("[WCS2] Default configs v{Version}: {Updated} updated, {Preserved} differing files preserved. Review differences with wcs_sync_defaults list.",
                version, updated, preserved);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Could not track race and shop defaults. Check wcs_sync_defaults list.");
        }
    }
}
