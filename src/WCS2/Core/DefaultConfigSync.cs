namespace WCS2.Core;

/// <summary>Parsed action for <c>wcs_sync_defaults [list|reviewed|diff file|reject file|patch [scope]|replace [file]|&lt;name&gt;]</c>.</summary>
public enum SyncDefaultsAction
{
    List,
    Patch,
    InstallAll,
    InstallOne,
    InvalidName,
    LegacyAll,
    Diff,
    Reject,
    Reviewed,
}

/// <summary>
/// Pure/file-system logic behind <c>wcs_sync_defaults</c>: argument
/// classification, config-name safety (no path traversal out of the bundled
/// defaults), matching a query against pending/syncable default configs,
/// enumerating the syncable defaults under <c>defaults/configs/</c>, and the
/// pending-list line formatting. Installing/patching/reloading stays in
/// RaceRegistry/WcsPlugin; this only decides what would happen.
/// </summary>
public static class DefaultConfigSync
{
    /// <summary>
    /// Classifies the raw argument: empty/list, patch and replace are keywords
    /// (case-insensitive); anything else is a config name that must pass
    /// <see cref="IsSafeQuery"/> before it may reach the file system.
    /// </summary>
    public static SyncDefaultsAction Classify(string arg) => Classify(arg, out _);

    internal static SyncDefaultsAction Classify(string arg, out string scope)
    {
        arg = arg?.Trim() ?? "";
        scope = arg;
        var parts = arg.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1)
        {
            if (parts.Length != 2 || !IsSafeQuery(parts[1])) return SyncDefaultsAction.InvalidName;
            scope = parts[1];
            if (parts[0].Equals("diff", StringComparison.OrdinalIgnoreCase)) return SyncDefaultsAction.Diff;
            if (parts[0].Equals("reject", StringComparison.OrdinalIgnoreCase)) return SyncDefaultsAction.Reject;
            if (parts[0].Equals("patch", StringComparison.OrdinalIgnoreCase)) return SyncDefaultsAction.Patch;
            if (parts[0].Equals("replace", StringComparison.OrdinalIgnoreCase))
                return scope.Equals("all", StringComparison.OrdinalIgnoreCase)
                    ? SyncDefaultsAction.InstallAll : SyncDefaultsAction.InstallOne;
            return SyncDefaultsAction.InvalidName;
        }
        if (string.IsNullOrEmpty(arg) || arg.Equals("list", StringComparison.OrdinalIgnoreCase))
            return SyncDefaultsAction.List;
        if (arg.Equals("patch", StringComparison.OrdinalIgnoreCase))
        {
            scope = "";
            return SyncDefaultsAction.Patch;
        }
        if (arg.Equals("reviewed", StringComparison.OrdinalIgnoreCase)) return SyncDefaultsAction.Reviewed;
        if (arg.Equals("diff", StringComparison.OrdinalIgnoreCase) || arg.Equals("reject", StringComparison.OrdinalIgnoreCase))
            return SyncDefaultsAction.InvalidName;
        if (arg.Equals("all", StringComparison.OrdinalIgnoreCase))
            return SyncDefaultsAction.LegacyAll;
        if (arg.Equals("replace", StringComparison.OrdinalIgnoreCase))
            return SyncDefaultsAction.InstallAll;
        return IsSafeQuery(arg) ? SyncDefaultsAction.InstallOne : SyncDefaultsAction.InvalidName;
    }

    /// <summary>
    /// Rejects rooted paths, drive specifiers, null bytes, and relative
    /// traversal segments in user config queries.
    /// </summary>
    public static bool IsSafeQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return false;
        if (query.Contains('\0') || query.Contains(':')) return false;
        if (Path.IsPathRooted(query)) return false;

        string norm = query.Replace('\\', '/');
        if (norm.StartsWith('/') || norm.EndsWith('/')) return false;

        foreach (string seg in norm.Split('/'))
        {
            if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..")
                return false;
        }
        return true;
    }

    /// <summary>
    /// Finds the default config a query refers to: exact relative path first
    /// (with or without <c>.json</c>), then filename/stem (race key) match,
    /// both case-insensitive. Exact-path matches win over stem matches so
    /// e.g. <c>races/items</c> never resolves to the shop <c>items.json</c>.
    /// </summary>
    public static RaceRegistry.DefaultConfigDiff? FindMatching(
        string query,
        IReadOnlyList<RaceRegistry.DefaultConfigDiff> candidates)
    {
        string q = query.Replace('\\', '/').Trim();
        string qWithJson = q.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? q : q + ".json";

        // 1. Exact relative path match (e.g. "races/barbarian.json", "races/barbarian", "items.json")
        foreach (var c in candidates)
        {
            string rel = c.RelativePath.Replace('\\', '/');
            if (rel.Equals(q, StringComparison.OrdinalIgnoreCase)
                || rel.Equals(qWithJson, StringComparison.OrdinalIgnoreCase))
            {
                return c;
            }
        }

        // 2. Filename or stem / race-key match (e.g. "barbarian.json", "barbarian", "items")
        foreach (var c in candidates)
        {
            string rel = c.RelativePath.Replace('\\', '/');
            string fileName = Path.GetFileName(rel);
            string stem = Path.GetFileNameWithoutExtension(rel);
            if (fileName.Equals(q, StringComparison.OrdinalIgnoreCase)
                || stem.Equals(q, StringComparison.OrdinalIgnoreCase))
            {
                return c;
            }
        }

        return null;
    }

    /// <summary>
    /// Enumerates all installable default configs under defaults/configs/ so
    /// already-matching files can still be force-restored by name. Only
    /// items.json and races/*.json are syncable; every candidate is verified
    /// to stay inside the defaults/live config roots.
    /// </summary>
    public static List<RaceRegistry.DefaultConfigDiff> EnumerateSyncable(string moduleDirectory)
    {
        var list = new List<RaceRegistry.DefaultConfigDiff>();
        string defaultsDir = Path.GetFullPath(Path.Combine(moduleDirectory, "defaults", "configs"));
        string liveDir = Path.GetFullPath(Path.Combine(moduleDirectory, "configs"));
        if (!Directory.Exists(defaultsDir))
            return list;

        string defaultsRoot = defaultsDir.EndsWith(Path.DirectorySeparatorChar) ? defaultsDir : defaultsDir + Path.DirectorySeparatorChar;
        string liveRoot = liveDir.EndsWith(Path.DirectorySeparatorChar) ? liveDir : liveDir + Path.DirectorySeparatorChar;

        void AddIfValid(string relPath, string displayName)
        {
            string src = Path.GetFullPath(Path.Combine(defaultsDir, relPath));
            string dst = Path.GetFullPath(Path.Combine(liveDir, relPath));
            if (!src.StartsWith(defaultsRoot, StringComparison.Ordinal) || !dst.StartsWith(liveRoot, StringComparison.Ordinal))
                return;
            if (!File.Exists(src))
                return;
            list.Add(new RaceRegistry.DefaultConfigDiff(relPath, displayName, src, dst, IsNew: !File.Exists(dst)));
        }

        AddIfValid("items.json", "items.json (Shop Items)");

        string defaultRacesDir = Path.Combine(defaultsDir, "races");
        if (Directory.Exists(defaultRacesDir))
        {
            foreach (string srcFile in Directory.GetFiles(defaultRacesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(srcFile);
                AddIfValid(Path.Combine("races", fileName), fileName);
            }
        }

        return list;
    }

    /// <summary>Pending-list header/footer and outcome messages (exact command wording).</summary>
    public static string FormatPendingHeader(int count) => $"Pending default configs ({count}):";

    public const string PendingListFooter =
        "Use 'wcs_sync_defaults diff <file>', 'wcs_sync_defaults patch [scope]', 'reject <file>' or 'reviewed'. Replace overwrites files.";

    public static string FormatInvalidName(string arg)
        => $"Invalid config name '{arg}' (path traversal and rooted paths are not allowed).";

    public static string FormatNoMatch(string arg)
        => $"No default config matched '{arg}'. Run 'wcs_sync_defaults list' to see pending defaults.";

    public static string FormatPatchFailed(string? error)
        => $"Patching wcs.json failed: {error}";

    public static string FormatPatchSuccess(IReadOnlyList<string> addedKeys)
        => $"Patched wcs.json with {addedKeys.Count} missing default key(s) " +
           $"({string.Join(", ", addedKeys)}), backup in wcs.json.bak, and reloaded WCS2.";

    public static string FormatInstallAllSuccess(int installed, int raceCount, int itemCount)
        => $"Installed {installed} default config(s) and reloaded WCS2 ({raceCount} races, {itemCount} items).";

    public static string FormatInstallOneSuccess(string relativePath, int raceCount, int itemCount)
        => $"Installed default config '{relativePath.Replace('\\', '/')}' and reloaded WCS2 ({raceCount} races, {itemCount} items).";

    public static string FormatInstallOneFailed(string relativePath)
        => $"Failed installing default config '{relativePath.Replace('\\', '/')}'. Check server logs.";

    /// <summary>One pending-defaults list line, e.g. <c>  [NEW] races/barbarian.json</c>.</summary>
    public static string FormatPendingLine(RaceRegistry.DefaultConfigDiff diff)
    {
        string tag = diff.IsNew ? "[NEW]" : "[UPDATED]";
        string relNorm = diff.RelativePath.Replace('\\', '/');
        string label = string.Equals(diff.DisplayName, Path.GetFileName(relNorm), StringComparison.OrdinalIgnoreCase)
            ? relNorm
            : diff.DisplayName.StartsWith(relNorm, StringComparison.OrdinalIgnoreCase)
                ? diff.DisplayName
                : $"{relNorm} ({diff.DisplayName})";
        return $"  {tag} {label}";
    }
}
