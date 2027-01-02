using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;

namespace WCS2.Core;

public sealed partial class RaceRegistry
{
    internal sealed record PatchSummary(int Changed, int Added, IReadOnlyList<string> Errors)
    {
        public string Message => $"Patched {Changed} file(s), added {Added} missing key(s). " +
            (Errors.Count == 0 ? "Existing values kept." : $"{Errors.Count} failed. Check server logs.");
    }

    // Shared by the console and both admin menus. Only enumerated files can be
    // selected. Never create a deleted race, skill or item in this operation.
    internal PatchSummary PatchDefaults(string moduleDir, string version, string scope)
    {
        int changed = 0, added = 0;
        var errors = new List<string>();
        var files = new List<DefaultConfigDiff>();
        string target = scope.ToLowerInvariant();
        try
        {
            if (target is not ("" or "wcs" or "wcs.json"))
            {
                var defaults = DefaultConfigSync.EnumerateSyncable(moduleDir);
                if (target == "all") files.AddRange(defaults);
                else if (target == "races") files.AddRange(defaults.Where(d => d.RelativePath != "items.json"));
                else if (DefaultConfigSync.IsSafeQuery(scope) &&
                         DefaultConfigSync.FindMatching(scope, defaults) is { } one)
                    files.Add(one);
                else return new(0, 0, [DefaultConfigSync.FormatNoMatch(scope)]);
                if (files.Count == 0) errors.Add("No bundled race or shop files found for this scope.");
            }
            if (target is "" or "wcs" or "wcs.json" or "all")
            {
                if (!PatchWcsJsonWithMissingDefaults(moduleDir, $"WCS2 v{version}", out var keys, out var error))
                    errors.Add(DefaultConfigSync.FormatPatchFailed(error));
                else if (keys.Count > 0) { changed++; added += keys.Count; }
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        foreach (var file in files)
        {
            try
            {
                int count = PatchGameplayFile(file);
                if (count == 0) continue;
                added += count;
                changed++;
                _logger.LogInformation("[WCS2] Patched {File}: added {Count} missing keys.", file.RelativePath, count);
            }
            catch (Exception ex)
            {
                errors.Add($"{file.RelativePath}: {ex.Message}");
            }
        }
        foreach (string error in errors) _logger.LogWarning("[WCS2] Patch failed: {Error}", error);
        return new(changed, added, errors);
    }

    private static int PatchGameplayFile(DefaultConfigDiff file)
    {
        string path = file.TargetPath;
        if (file.IsNew) throw new InvalidDataException("No live file. Use replace to install it.");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Linked paths cannot be patched.");

        byte[] bytes = File.ReadAllBytes(path);
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var encoding = new UTF8Encoding(bom, throwOnInvalidBytes: true);
        string live = encoding.GetString(bytes.AsSpan(bom ? 3 : 0));
        bool shop = file.RelativePath == "items.json";
        var patch = GameplayConfigPatcher.Merge(live, File.ReadAllText(file.SourcePath), shop);
        if (patch.Added == 0) return 0;

        if (shop) JsonSerializer.Deserialize<List<ItemDefinition>>(patch.Text, JsonOpts);
        else JsonSerializer.Deserialize<RaceDefinition>(patch.Text, JsonOpts);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, patch.Text, encoding);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, File.GetUnixFileMode(path));
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new IOException("Live file changed while patching.");
            File.Replace(tmp, path, path + ".bak");
        }
        finally { File.Delete(tmp); }
        return patch.Added;
    }
}
