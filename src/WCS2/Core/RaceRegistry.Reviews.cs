using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace WCS2.Core;

public sealed partial class RaceRegistry
{
    internal enum ReviewAction { Patch, Replace, Reject }
    private sealed record Decision(string Revision, string Action);
    private const string ReviewFile = ".wcs-config-reviews.json";

    // Match the exact pair, including the live state AFTER applying a patch.
    // An unrelated version bump must not bring a reviewed change back.
    private static string Revision(string template, string? live) =>
        Fingerprint(template.TrimEnd()) + ":" + (live == null ? "missing" : Fingerprint(live.TrimEnd()));

    private static string ReviewKey(DefaultConfigDiff file) =>
        file.RelativePath.Replace(Path.DirectorySeparatorChar, '/');

    private static Dictionary<string, Decision> ReadReviews(string moduleDir)
    {
        string path = Path.Combine(moduleDir, "configs", ReviewFile);
        return File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, Decision>>(File.ReadAllText(path)) ?? []
            : [];
    }

    private bool Remember(string moduleDir, DefaultConfigDiff file, ReviewAction action, string revision)
    {
        try
        {
            var decisions = ReadReviews(moduleDir);
            decisions[ReviewKey(file)] = new(revision, action.ToString());
            string path = Path.Combine(moduleDir, "configs", ReviewFile);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(decisions));
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Could not save decision for {File}.", file.RelativePath);
            return false;
        }
    }

    internal bool RejectDefault(string moduleDir, DefaultConfigDiff file) =>
        file.Review != "Reject" && ReadChanges(moduleDir).Contains(file) &&
        Remember(moduleDir, file, ReviewAction.Reject, file.Revision);

    public List<DefaultConfigDiff> GetDefaultConfigDiffs(string moduleDir) =>
        ReadChanges(moduleDir).Where(f => f.Review == null).ToList();

    internal List<DefaultConfigDiff> ReadChanges(string moduleDir)
    {
        var result = new List<DefaultConfigDiff>();
        Dictionary<string, Decision> reviews;
        try { reviews = ReadReviews(moduleDir); }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Cannot read reviews. Bulk changes disabled until {File} is repaired.", ReviewFile);
            return result;
        }
        foreach (var file in DefaultConfigSync.EnumerateSyncable(moduleDir))
        {
            try
            {
                string source = NormalizeConfigText(file.SourcePath);
                string? active = file.IsNew ? null : NormalizeConfigText(file.TargetPath);
                if (source == active) continue;
                string revision = Revision(source, active);
                reviews.TryGetValue(ReviewKey(file), out var prior);
                result.Add(file with { Revision = revision, Review = prior?.Revision == revision ? prior.Action : null });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WCS2] Failed comparing default config {RelPath}.", file.RelativePath);
            }
        }
        return result;
    }
}
