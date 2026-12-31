using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;

namespace WCS2.Core;

// Loads, normalizes, and indexes WCS2 JSON configs (wcs.json, races, shop items),
// and handles seeding and diffing live configs against bundled defaults.
public sealed class RaceRegistry
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions JsonWriteOpts = new()
    {
        WriteIndented = true
    };

    // Config files are operator-edited text; all reads go through
    // ConfigFileReader's size caps so a huge/corrupt file cannot allocate
    // unbounded memory on the game thread.

    private readonly ILogger _logger;
    private readonly Dictionary<string, RaceDefinition> _races = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _raceSourceFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RaceDefinition> _orderedRaces = new();
    private readonly List<RaceDefinition> _disabledRaces = new();
    private readonly Dictionary<string, List<RaceDefinition>> _categories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ItemDefinition> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ItemDefinition> _orderedItems = new();

    public RaceRegistry(ILogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<RaceDefinition> Races => _orderedRaces;
    public IReadOnlyList<RaceDefinition> DisabledRaces => _disabledRaces;
    public IReadOnlyList<ItemDefinition> Items => _orderedItems;
    public int SkippedItemCount { get; private set; }
    public IReadOnlyDictionary<string, List<RaceDefinition>> Categories => _categories;

    // --- Default Config Seeding & Diffing ---

    /// <summary>
    /// Copies missing default config files from defaults/configs/ into configs/ without
    /// ever overwriting existing admin-customized .json/config files, while automatically
    /// keeping bundled .html tooling (e.g. wcs2-race-builder.html) up to date.
    /// </summary>
    public void EnsureConfigsSeeded(string moduleDirectory)
    {
        string defaultsDir = Path.Combine(moduleDirectory, "defaults", "configs");
        if (!Directory.Exists(defaultsDir))
            return;

        string targetDir = Path.Combine(moduleDirectory, "configs");
        int seeded = 0;
        int updatedTools = 0;

        try
        {
            foreach (string srcPath in Directory.EnumerateFiles(defaultsDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    string relPath = Path.GetRelativePath(defaultsDir, srcPath);
                    string destPath = Path.Combine(targetDir, relPath);
                    bool isPythonScript = destPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase);
                    bool isHtmlTool = destPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                    bool isBundledTool = isPythonScript || isHtmlTool;
                    bool exists = File.Exists(destPath);

                    if (exists)
                    {
                        // Never clobber existing admin JSON configs; only refresh bundled tooling when bytes differ
                        if (!isBundledTool)
                            continue;

                        if (File.ReadAllBytes(srcPath).AsSpan().SequenceEqual(File.ReadAllBytes(destPath)))
                            continue;
                    }

                    string? destParent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(destParent))
                        Directory.CreateDirectory(destParent);

                    if (exists)
                    {
                        // Keep the previous (possibly customized) tool as .bak before
                        // overwriting it with the bundled version (M13).
                        BackupFileBeforeOverwrite(destPath);
                        // Atomic swap via temp file so concurrent readers never observe a truncated tool file
                        string tmpPath = destPath + ".tmp";
                        File.Copy(srcPath, tmpPath, overwrite: true);
                        ApplyBundledToolPermissions(tmpPath, isPythonScript, isHtmlTool);
                        File.Move(tmpPath, destPath, overwrite: true);
                        updatedTools++;
                    }
                    else
                    {
                        File.Copy(srcPath, destPath, overwrite: false);
                        ApplyBundledToolPermissions(destPath, isPythonScript, isHtmlTool);
                        seeded++;
                    }
                }
                catch (Exception fileEx)
                {
                    _logger.LogWarning(fileEx, "[WCS2] Failed seeding default config file {SrcPath}; continuing.", srcPath);
                }
            }

            if (seeded > 0)
            {
                _logger.LogInformation("[WCS2] Seeded {Count} missing default config file(s) into configs/.", seeded);
            }

            if (updatedTools > 0)
            {
                _logger.LogInformation("[WCS2] Updated {Count} bundled tool file(s) in configs/.", updatedTools);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Error enumerating default config files from {DefaultsDir}.", defaultsDir);
        }
    }

    // Restores Unix permissions on Linux (0755 for helper scripts, 0644 for HTML tools)
    private static void ApplyBundledToolPermissions(string path, bool isPythonScript, bool isHtmlTool)
    {
        if (!OperatingSystem.IsLinux()) return;
        if (isPythonScript)
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        else if (isHtmlTool)
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead |
                UnixFileMode.OtherRead);
        }
    }

    public sealed record DefaultConfigDiff(
        string RelativePath,
        string DisplayName,
        string SourcePath,
        string TargetPath,
        bool IsNew);

    private static string NormalizeConfigText(string path)
        => ConfigFileReader.ReadAllTextCapped(path, ConfigFileReader.MaxItemsConfigBytes)
            .Replace("\r\n", "\n").TrimEnd();

    // Compares bundled defaults/configs against live configs using newline-normalized text to flag new or modified files
    public List<DefaultConfigDiff> GetDefaultConfigDiffs(string moduleDir)
    {
        var diffs = new List<DefaultConfigDiff>();
        string defaultsDir = Path.Combine(moduleDir, "defaults", "configs");
        string liveDir = Path.Combine(moduleDir, "configs");
        if (!Directory.Exists(defaultsDir))
            return diffs;

        void CheckFile(string relPath, string displayName)
        {
            string src = Path.Combine(defaultsDir, relPath);
            if (!File.Exists(src)) return;
            string dst = Path.Combine(liveDir, relPath);
            if (!File.Exists(dst))
            {
                diffs.Add(new DefaultConfigDiff(relPath, displayName, src, dst, IsNew: true));
                return;
            }
            try
            {
                if (!string.Equals(NormalizeConfigText(src), NormalizeConfigText(dst), StringComparison.Ordinal))
                    diffs.Add(new DefaultConfigDiff(relPath, displayName, src, dst, IsNew: false));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WCS2] Failed comparing default config {RelPath}.", relPath);
            }
        }

        // Shop items config
        CheckFile("items.json", "items.json (Shop Items)");

        // Default race configs
        string defaultRacesDir = Path.Combine(defaultsDir, "races");
        if (Directory.Exists(defaultRacesDir))
        {
            foreach (var srcFile in Directory.GetFiles(defaultRacesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(srcFile);
                CheckFile(Path.Combine("races", fileName), fileName);
            }
        }

        return diffs;
    }

    // Copies the current file to <path>.bak (atomic tmp + rename) before it is
    // overwritten, so admin customizations are never silently destroyed (M13).
    // Best-effort: a backup failure is logged but does not block the overwrite
    // the admin explicitly requested.
    private void BackupFileBeforeOverwrite(string path)
    {
        if (!File.Exists(path))
            return;
        try
        {
            string bakTmp = path + ".bak.tmp";
            File.Copy(path, bakTmp, overwrite: true);
            UnixFileMode? mode = TryGetUnixMode(path);
            TryApplyUnixMode(bakTmp, mode);
            File.Move(bakTmp, path + ".bak", overwrite: true);
            _logger.LogInformation("[WCS2] Backed up '{Path}' to '{BakPath}' before overwriting it.", path, path + ".bak");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Failed to back up '{Path}' before overwriting it.", path);
        }
    }

    // Copies a default config atomically via .tmp + rename with standard 0644 permissions on Linux.
    // An existing (possibly customized) target is backed up to <target>.bak first.
    private void CopyDefaultConfigFile(string sourcePath, string targetPath)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        BackupFileBeforeOverwrite(targetPath);

        string tmpPath = targetPath + ".tmp";
        File.Copy(sourcePath, tmpPath, overwrite: true);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                tmpPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead |
                UnixFileMode.OtherRead);
        }
        File.Move(tmpPath, targetPath, overwrite: true);
    }

    public bool InstallDefaultConfig(string moduleDir, DefaultConfigDiff diff)
    {
        try
        {
            if (!File.Exists(diff.SourcePath))
                return false;
            CopyDefaultConfigFile(diff.SourcePath, diff.TargetPath);
            LoadAll(Path.Combine(moduleDir, "configs"));
            _logger.LogInformation("[WCS2] Installed default config {RelPath} and reloaded races/items.", diff.RelativePath);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed installing default config {RelPath}.", diff.RelativePath);
            return false;
        }
    }

    public int InstallAllDefaultConfigs(string moduleDir)
    {
        var diffs = GetDefaultConfigDiffs(moduleDir);
        int installed = 0;
        foreach (var diff in diffs)
        {
            try
            {
                if (!File.Exists(diff.SourcePath)) continue;
                CopyDefaultConfigFile(diff.SourcePath, diff.TargetPath);
                installed++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WCS2] Failed installing default config {RelPath}.", diff.RelativePath);
            }
        }

        if (installed > 0)
        {
            LoadAll(Path.Combine(moduleDir, "configs"));
            _logger.LogInformation("[WCS2] Installed {Count} default config(s) and reloaded races/items.", installed);
        }
        return installed;
    }

    // --- Core Config Persistence (wcs.json) ---

    public WcsConfig LoadConfig(string configDir, WcsConfig? fallback = null)
        => LoadConfigInternal(configDir, fallback, issues: null);

    private WcsConfig LoadConfigInternal(string configDir, WcsConfig? fallback, List<ConfigValidationIssue>? issues)
    {
        var path = Path.Combine(configDir, "wcs.json");
        // A real cold start (no previous config, not the validate dry-run) must
        // never silently fall back to defaults: database_file, admins and the
        // updater repo would quietly revert and progress would land in a fresh
        // default database (H5). Restore wcs.json.bak when possible; otherwise
        // return defaults flagged LoadFailedDegraded so the plugin disables
        // persistence and telemetry instead of trusting them.
        bool coldStart = fallback == null && issues == null;

        if (!File.Exists(path))
        {
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "wcs.json",
                "<file>",
                "File not found; defaults would be used."));
            if (fallback != null)
            {
                _logger.LogWarning("[WCS2] wcs.json not found at {Path}, using previous config.", path);
                return fallback;
            }
            if (coldStart && TryRestoreConfigBackup(path) is { } restoredMissing)
                return restoredMissing;
            if (coldStart)
            {
                _logger.LogError(
                    "[WCS2] wcs.json not found at {Path} and no valid wcs.json.bak exists. " +
                    "Refusing to silently use defaults (database_file/admins would revert); " +
                    "running degraded without persistence. Restore wcs.json and restart.", path);
                return new WcsConfig { TelemetryEnabled = false, LoadFailedDegraded = true };
            }
            _logger.LogWarning("[WCS2] wcs.json not found at {Path}, using defaults.", path);
            return new WcsConfig();
        }

        try
        {
            return ParseConfigFile(path, issues);
        }
        catch (Exception ex)
        {
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Error,
                "wcs.json",
                "<json>",
                $"Failed to parse: {ex.Message}"));
            if (fallback != null)
            {
                _logger.LogError(ex, "[WCS2] Failed to parse {Path}; keeping previous config.", path);
                return fallback;
            }
            if (coldStart)
            {
                _logger.LogError(ex, "[WCS2] Failed to parse {Path} at cold start.", path);
                if (TryRestoreConfigBackup(path) is { } restored)
                    return restored;
                QuarantineCorruptConfig(path);
                _logger.LogError(
                    "[WCS2] No valid wcs.json.bak to restore. Refusing to silently use defaults " +
                    "(database_file/admins would revert and progress would land in a fresh default " +
                    "database); running degraded without persistence. Fix wcs.json and restart.");
                return new WcsConfig { TelemetryEnabled = false, LoadFailedDegraded = true };
            }
            _logger.LogError(ex, "[WCS2] Failed to parse {Path}; using defaults.", path);
            return new WcsConfig { TelemetryEnabled = false };
        }
    }

    private WcsConfig ParseConfigFile(string path, List<ConfigValidationIssue>? issues)
    {
        var json = ConfigFileReader.ReadAllTextCapped(path, ConfigFileReader.MaxWcsConfigBytes);
        var cfg = JsonSerializer.Deserialize<WcsConfig>(ConfigText.ConvertTelemetry(json), JsonOpts) ?? new WcsConfig();
        cfg.ValidateAndSanitize(_logger, issues != null
            ? (field, msg) => issues.Add(new ConfigValidationIssue(ConfigValidationSeverity.Warning, "wcs.json", field, msg))
            : null);
        _logger.LogInformation("[WCS2] Loaded wcs.json (default_race={Race}, xp_interval={Interval}).",
            cfg.DefaultRace, cfg.XpInterval);
        // WCS-99: real loads only (startup / wcs_reload), not the validate dry-run
        // (issues != null). Console/logger only, never logs the token value.
        if (issues == null
            && TryGetUnixMode(path) is { } mode
            && ConfigTokenPermissions.ShouldWarn(mode, !string.IsNullOrWhiteSpace(cfg.GitHubToken)))
        {
            _logger.LogWarning("{Warning}", ConfigTokenPermissions.BuildWarning(path, mode));
        }
        return cfg;
    }

    /// <summary>
    /// Cold-start recovery: if wcs.json.bak exists and parses, quarantine the
    /// corrupt/missing live file, restore the backup as wcs.json, and load it.
    /// Returns null when there is no usable backup.
    /// </summary>
    private WcsConfig? TryRestoreConfigBackup(string path)
    {
        string bakPath = path + ".bak";
        if (!File.Exists(bakPath))
            return null;
        try
        {
            // Parse first: never replace the live file with an equally broken backup.
            var cfg = ParseConfigFile(bakPath, issues: null);
            if (File.Exists(path))
                QuarantineCorruptConfig(path);
            string tmpPath = path + ".tmp";
            File.Copy(bakPath, tmpPath, overwrite: true);
            TryApplyUnixMode(tmpPath, TryGetUnixMode(bakPath));
            File.Move(tmpPath, path, overwrite: true);
            _logger.LogError(
                "[WCS2] Restored wcs.json from wcs.json.bak after cold-start failure. " +
                "Check the quarantined corrupt file and your settings, then restart if needed.");
            return cfg;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] wcs.json.bak exists but could not be restored.");
            return null;
        }
    }

    private void QuarantineCorruptConfig(string path)
    {
        try
        {
            string stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string target = $"{path}.corrupt-{stamp}Z";
            for (int suffix = 2; File.Exists(target); suffix++)
                target = $"{path}.corrupt-{stamp}Z-{suffix}";
            File.Move(path, target);
            _logger.LogError("[WCS2] Quarantined corrupt wcs.json to '{Target}'.", target);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Could not quarantine corrupt wcs.json at {Path}.", path);
        }
    }

    // Persists wcs.json atomically via temp file + rename to avoid corruption on mid-write crashes.
    // Before overwriting an existing parseable wcs.json, atomically saves a previous-version snapshot
    // to wcs.json.bak preserving Unix file permissions (best-effort: backup failures never block save).
    public bool SaveConfig(string configDir, WcsConfig config, string? setting = null)
    {
        try
        {
            Directory.CreateDirectory(configDir);
            string path = Path.Combine(configDir, "wcs.json");
            UnixFileMode? originalMode = TryGetUnixMode(path);

            bool backedUp = TryBackupExistingConfig(path, originalMode);
            string tmpPath = path + ".tmp";
            string json;
            bool bom = false;
            if (setting != null && File.Exists(path))
            {
                if (!backedUp) return false;
                byte[] original = File.ReadAllBytes(path + ".bak");
                bom = original.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble);
                string text = File.ReadAllText(path + ".bak");
                var value = JsonSerializer.SerializeToElement(config).GetProperty(setting);
                json = ConfigText.SetScalar(text, setting, value);
                var parsed = JsonSerializer.Deserialize<WcsConfig>(json, JsonOpts);
                if (parsed == null || !JsonElement.DeepEquals(value, JsonSerializer.SerializeToElement(parsed).GetProperty(setting)))
                    return false;
                if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original)) return false;
            }
            else json = JsonSerializer.Serialize(config, JsonWriteOpts) + Environment.NewLine;
            File.WriteAllText(tmpPath, json, new System.Text.UTF8Encoding(bom));
            TryApplyUnixMode(tmpPath, originalMode);
            File.Move(tmpPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed to save wcs.json in {Dir}.", configDir);
            return false;
        }
    }

    // Run in the newly loaded plugin, so even upgrades from older updaters use the new defaults.
    internal void PatchConfigOnVersionChange(string moduleDir, string version)
    {
        string stamp = Path.Combine(moduleDir, "configs", ".wcs-config-version");
        try
        {
            if (File.Exists(stamp) && File.ReadAllText(stamp) == version)
                return;

            if (!PatchWcsJsonWithMissingDefaults(moduleDir, $"WCS2 v{version} automatic update",
                    out _, out var error))
            {
                _logger.LogWarning("[WCS2] Automatic wcs.json patch failed: {Error}. Will retry on plugin load.", error);
                return;
            }

            // Only record successful checks. A failed check must remain retryable.
            string temp = stamp + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, version);
                File.Move(temp, stamp, overwrite: true);
            }
            finally
            {
                File.Delete(temp);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Cannot track wcs.json version. Will retry on plugin load.");
        }
    }

    private bool TryBackupExistingConfig(string path, UnixFileMode? originalMode)
    {
        if (!File.Exists(path))
            return false;

        string bakPath = path + ".bak";
        string bakTmpPath = path + ".bak.tmp";
        try
        {
            byte[] existingBytes = File.ReadAllBytes(path);
            if (!IsParseableJsonObject(existingBytes))
            {
                // Preserve the prior valid .bak, but do not destroy the only copy of
                // the corrupt file either: quarantine a copy before the save
                // overwrites it (M13).
                _logger.LogWarning("[WCS2] Skipping wcs.json.bak update because existing wcs.json is not a valid JSON object.");
                try
                {
                    string stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    string target = $"{path}.corrupt-{stamp}Z";
                    for (int suffix = 2; File.Exists(target); suffix++)
                        target = $"{path}.corrupt-{stamp}Z-{suffix}";
                    File.WriteAllBytes(target, existingBytes);
                    TryApplyUnixMode(target, originalMode);
                    _logger.LogWarning("[WCS2] Quarantined corrupt wcs.json copy to '{Target}' before overwriting it.", target);
                }
                catch (Exception quarantineEx)
                {
                    _logger.LogWarning(quarantineEx, "[WCS2] Could not quarantine corrupt wcs.json before overwriting it.");
                }
                return false;
            }

            File.WriteAllBytes(bakTmpPath, existingBytes);
            TryApplyUnixMode(bakTmpPath, originalMode);
            File.Move(bakTmpPath, bakPath, overwrite: true);
            _logger.LogInformation("[WCS2] Backed up previous wcs.json to wcs.json.bak.");
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(bakTmpPath)) File.Delete(bakTmpPath); } catch { /* best-effort */ }
            _logger.LogWarning(ex, "[WCS2] Failed to back up previous wcs.json to wcs.json.bak; continuing with save.");
            return false;
        }
    }

    /// <summary>
    /// WCS-90: adds top-level keys missing from the live wcs.json (compared
    /// against the bundled defaults/configs/wcs.json, so skipped versions are
    /// covered) without changing existing values or comments. Safety chain:
    /// both files must parse, the wcs.json.bak backup must succeed, the patched
    /// text is validated before writing, the write is atomic (tmp + rename,
    /// permissions preserved), and the written file is re-validated with a
    /// restore from the backup on failure. Reports key names only, never values.
    /// </summary>
    public bool PatchWcsJsonWithMissingDefaults(
        string moduleDir, string marker, out IReadOnlyList<string> addedKeys, out string? error)
    {
        addedKeys = Array.Empty<string>();
        error = null;
        string defaultPath = Path.Combine(moduleDir, "defaults", "configs", "wcs.json");
        string livePath = Path.Combine(moduleDir, "configs", "wcs.json");
        try
        {
            if (!File.Exists(defaultPath))
            {
                error = "bundled default wcs.json not found under defaults/configs/.";
                return false;
            }
            if (!File.Exists(livePath))
            {
                error = "live configs/wcs.json not found; nothing to patch.";
                return false;
            }

            string liveText = ConfigFileReader.ReadAllTextCapped(livePath, ConfigFileReader.MaxWcsConfigBytes);
            string defaultText = ConfigFileReader.ReadAllTextCapped(defaultPath, ConfigFileReader.MaxWcsConfigBytes);
            var result = WcsJsonPatcher.TryAddMissingKeys(liveText, defaultText, marker);
            if (!result.Success)
            {
                error = result.Error;
                return false;
            }
            if (result.PatchedText == liveText)
                return true;

            UnixFileMode? originalMode = TryGetUnixMode(livePath);
            if (!TryBackupExistingConfig(livePath, originalMode))
            {
                error = "could not create wcs.json.bak backup; patch aborted, wcs.json unchanged.";
                return false;
            }

            string tmpPath = livePath + ".tmp";
            var original = File.ReadAllBytes(livePath + ".bak");
            bool bom = original.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble);
            var encoding = new System.Text.UTF8Encoding(bom, throwOnInvalidBytes: true);
            if (encoding.GetString(original, bom ? 3 : 0, original.Length - (bom ? 3 : 0)) != liveText)
            {
                error = "wcs.json changed during backup. Patch cancelled.";
                return false;
            }
            File.WriteAllText(tmpPath, result.PatchedText, encoding);
            TryApplyUnixMode(tmpPath, originalMode);
            File.Move(tmpPath, livePath, overwrite: true);

            // Re-validate what actually landed on disk; restore the backup if
            // the written file does not parse or lost a key.
            string written = ConfigFileReader.ReadAllTextCapped(livePath, ConfigFileReader.MaxWcsConfigBytes);
            var verify = WcsJsonPatcher.TryAddMissingKeys(written, defaultText, marker);
            if (!verify.Success || verify.PatchedText != written || written != result.PatchedText)
            {
                string bakPath = livePath + ".bak";
                File.Copy(bakPath, tmpPath, overwrite: true);
                TryApplyUnixMode(tmpPath, originalMode);
                File.Move(tmpPath, livePath, overwrite: true);
                error = "patched wcs.json failed post-write validation; restored wcs.json.bak.";
                return false;
            }

            addedKeys = result.AddedKeys;
            _logger.LogInformation(
                "[WCS2] Patched wcs.json with {Count} missing default key(s): {Keys}.",
                addedKeys.Count, string.Join(", ", addedKeys));
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed patching wcs.json with missing default keys.");
            error = $"patch failed ({ex.Message}); check server logs.";
            return false;
        }
    }

    private static bool IsParseableJsonObject(byte[] utf8Bytes)
    {
        if (utf8Bytes.Length == 0)
            return false;
        try
        {
            var docOpts = new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            };
            var json = utf8Bytes.AsMemory();
            if (json.Span.StartsWith(System.Text.Encoding.UTF8.Preamble))
                json = json[System.Text.Encoding.UTF8.Preamble.Length..];
            using var doc = JsonDocument.Parse(json, docOpts);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static UnixFileMode? TryGetUnixMode(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
            return null;
        try { return File.GetUnixFileMode(path); }
        catch { return null; }
    }

    private static void TryApplyUnixMode(string path, UnixFileMode? mode)
    {
        if (mode == null || OperatingSystem.IsWindows())
            return;
        try { File.SetUnixFileMode(path, mode.Value); }
        catch { /* best-effort */ }
    }

    // --- Race & Shop Item Loading ---

    public void LoadAll(string configDir)
    {
        LoadRaces(Path.Combine(configDir, "races"), issues: null);
        LoadItems(Path.Combine(configDir, "items.json"), issues: null);
    }

    /// <summary>
    /// Performs a side-effect-free dry-run validation of <c>wcs.json</c>, <c>gamedata.json</c>,
    /// <c>races/*.json</c>, and <c>items.json</c> using a disposable registry and checks all
    /// loaded definitions against the engine's registered primitives and custom handlers.
    /// Does not seed files on disk or mutate any live registry or player session state.
    /// </summary>
    public static ConfigValidationReport ValidateConfigDirectory(
        string configDir,
        IReadOnlyCollection<string> knownPrimitives,
        IReadOnlyCollection<string> knownHandlers)
    {
        var issues = new List<ConfigValidationIssue>();
        issues.AddRange(Menus.MenuCatalog.Load(configDir).Issues);
        var scratch = new RaceRegistry(NullLogger.Instance);

        WcsConfig cfg = scratch.LoadConfigInternal(configDir, fallback: null, issues);
        ValidateGamedataFile(Path.Combine(configDir, "gamedata.json"), issues);
        var (skippedRaces, disabledRaces) = scratch.LoadRaces(Path.Combine(configDir, "races"), issues);
        try
        {
            var weekly = WeeklyRules.Read(configDir);
            if (weekly.Enabled) weekly.Generate(DateTimeOffset.UtcNow, scratch.Races);
        }
        catch (Exception ex)
        {
            issues.Add(new ConfigValidationIssue(ConfigValidationSeverity.Error, "weekly.json", "weekly", ex.Message));
        }
        if (scratch.Races.Count == 0 && disabledRaces > 0)
        {
            issues.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "races/",
                "enabled",
                $"All {disabledRaces} parsed race(s) are disabled (enabled=false); live reload would keep previously loaded races."));
        }
        else if (scratch.Races.Count > 0 && scratch.GetRace(cfg.DefaultRace) == null)
        {
            issues.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "wcs.json",
                "default_race",
                $"Default race '{cfg.DefaultRace}' is not among the loaded races; " +
                "new players would silently fall back to the first loaded race."));
        }

        if (cfg.BotExcludedRaces.Count > 0 && (scratch.Races.Count > 0 || scratch.DisabledRaces.Count > 0))
        {
            var disabledKeys = new HashSet<string>(
                scratch.DisabledRaces.Select(r => r.Key),
                StringComparer.OrdinalIgnoreCase);
            foreach (string excludedKey in cfg.BotExcludedRaces)
            {
                if (scratch.GetRace(excludedKey) == null && !disabledKeys.Contains(excludedKey))
                {
                    issues.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        "wcs.json",
                        "bot_excluded_races",
                        $"Excluded bot race key '{excludedKey}' does not match any parsed race."));
                }
            }
        }
        foreach (var (prefix, keys) in cfg.MapRaceRestrictions)
            foreach (string key in keys)
                if (scratch.GetRace(key) == null && !scratch.DisabledRaces.Any(r =>
                    r.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    issues.Add(new ConfigValidationIssue(ConfigValidationSeverity.Warning, "wcs.json",
                        "map_race_restrictions", $"Map prefix '{prefix}' references unknown race '{key}'."));

        scratch.LoadItems(Path.Combine(configDir, "items.json"), issues);
        scratch.ValidateAgainstEngineInternal(knownPrimitives, knownHandlers, issues);

        return new ConfigValidationReport(
            scratch.Races.Count,
            scratch.Categories.Count,
            scratch.Items.Count,
            skippedRaces,
            issues,
            disabledRaces);
    }

    private static void ValidateGamedataFile(string path, List<ConfigValidationIssue> issues)
    {
        if (!File.Exists(path))
        {
            issues.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "gamedata.json",
                "<file>",
                "File not found; built-in defaults would be used."));
            return;
        }

        try
        {
            string json = ConfigFileReader.ReadAllTextCapped(path, ConfigFileReader.MaxGamedataBytes);
            var gamedata = JsonSerializer.Deserialize<GamedataConfig>(json, JsonOpts) ?? new GamedataConfig();
            gamedata.Normalize();

            string mode = gamedata.ResolutionMode.Trim().ToLowerInvariant();
            if (mode is not ("auto" or "dynamic" or "gamedata"))
            {
                issues.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Error,
                    "gamedata.json",
                    "resolution_mode",
                    $"Invalid resolution_mode '{gamedata.ResolutionMode}' (expected auto, dynamic, or gamedata); native tracing would be disabled."));
            }

            // Weak fallback patterns are rejected at resolution time; flag them here so
            // operators see the problem in the dry-run instead of the server log.
            foreach ((string field, SignatureEntry entry) in new[]
            {
                ("linux_signatures.trace_shape", gamedata.LinuxSignatures.TraceShape),
                ("linux_signatures.game_trace_manager", gamedata.LinuxSignatures.GameTraceManager),
                ("linux_signatures.trace_filter_vtable", gamedata.LinuxSignatures.TraceFilterVtable)
            })
            {
                if (!string.IsNullOrWhiteSpace(entry.Pattern)
                    && !Services.ElfSymbolResolver.TryValidatePatternStrength(entry.Pattern, out string reason))
                {
                    issues.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        "gamedata.json",
                        field,
                        $"Weak byte pattern rejected by the tracer: {reason}."));
                }
            }
        }
        catch (Exception ex)
        {
            issues.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Error,
                "gamedata.json",
                "<json>",
                $"Failed to parse: {ex.Message}"));
        }
    }

    private (int Skipped, int Disabled) LoadRaces(string racesDir, List<ConfigValidationIssue>? issues)
    {
        if (!Directory.Exists(racesDir))
        {
            _logger.LogWarning("[WCS2] Races directory not found: {Dir}", racesDir);
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "races/",
                "<directory>",
                "Races directory not found."));
            return (0, 0);
        }

        var newRaces = new Dictionary<string, RaceDefinition>(StringComparer.OrdinalIgnoreCase);
        var newSourceFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var newDisabled = new List<RaceDefinition>();
        int skipped = 0;
        int disabled = 0;

        var raceFiles = Directory.GetFiles(racesDir, "*.json")
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (raceFiles.Count > ConfigFileReader.MaxRaceFiles)
        {
            _logger.LogWarning("[WCS2] {Count} race files found; loading only the first {Max}.",
                raceFiles.Count, ConfigFileReader.MaxRaceFiles);
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning, "races/", "<directory>",
                $"{raceFiles.Count} race files found; only the first {ConfigFileReader.MaxRaceFiles} are loaded."));
            raceFiles = raceFiles.Take(ConfigFileReader.MaxRaceFiles).ToList();
        }
        foreach (var file in raceFiles)
        {
            string relFile = $"races/{Path.GetFileName(file)}";
            try
            {
                var json = ConfigFileReader.ReadAllTextCapped(file, ConfigFileReader.MaxRaceConfigBytes);
                var race = JsonSerializer.Deserialize<RaceDefinition>(json, JsonOpts);
                if (race == null || string.IsNullOrWhiteSpace(race.Key))
                {
                    _logger.LogWarning("[WCS2] Skipping invalid race JSON: {File}", file);
                    issues?.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Error,
                        relFile,
                        "key",
                        "Missing or empty race key; file skipped."));
                    skipped++;
                    continue;
                }

                // Normalize keys, default nullable collections, and precompute action/level metadata
                race.Key = race.Key.Trim().ToLowerInvariant();
                if (!race.Enabled)
                {
                    disabled++;
                    // Null entries must not survive into legacy/migration
                    // callbacks that sum skill levels (audit low).
                    race.Skills ??= new List<SkillDefinition>();
                    race.Skills.RemoveAll(skill => skill == null);
                    race.Categories ??= new List<string>();
                    newDisabled.Add(race);
                    _logger.LogInformation("[WCS2] Race '{Key}' ({File}) is disabled (enabled=false); skipping.", race.Key, relFile);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(race.Name))
                    race.Name = race.Key;

                race.Author ??= string.Empty;
                race.Description ??= string.Empty;
                race.Categories ??= new List<string>();
                race.AllowedWeapons ??= new List<string>();
                race.RestrictedWeapons ??= new List<string>();
                race.SpawnActions ??= new List<SkillActionConfig>();
                race.DeathActions ??= new List<SkillActionConfig>();
                race.RoundStartActions ??= new List<SkillActionConfig>();
                race.RoundEndActions ??= new List<SkillActionConfig>();
                race.Skills ??= new List<SkillDefinition>();
                race.Skills.RemoveAll(s => s == null);

                SanitizeActions(race.SpawnActions, relFile, "spawn_actions", issues);
                SanitizeActions(race.DeathActions, relFile, "death_actions", issues);
                SanitizeActions(race.RoundStartActions, relFile, "round_start_actions", issues);
                SanitizeActions(race.RoundEndActions, relFile, "round_end_actions", issues);

                for (int si = 0; si < race.Skills.Count; si++)
                {
                    var skill = race.Skills[si];
                    if (string.IsNullOrWhiteSpace(skill.Key))
                        skill.Key = (skill.Name ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '_');
                    skill.Name ??= skill.Key;
                    skill.Description ??= string.Empty;
                    skill.Cooldowns ??= new List<float>();
                    skill.Chances ??= new List<float>();
                    skill.Weapons ??= new List<string>();
                    skill.Actions ??= new List<SkillActionConfig>();
                    SanitizeActions(skill.Actions, relFile, $"skills[{si}].actions", issues);
                }

                race.ValidateAndSanitize(_logger, issues != null
                    ? (field, msg) => issues.Add(new ConfigValidationIssue(ConfigValidationSeverity.Warning, relFile, field, msg))
                    : null);
                race.PrecomputeMetadata();

                if (newRaces.ContainsKey(race.Key))
                {
                    _logger.LogWarning("[WCS2] Duplicate race key '{Key}' in {File}; overwriting previous definition.", race.Key, file);
                    string prevFile = newSourceFiles.TryGetValue(race.Key, out var pf) ? pf : "previous file";
                    issues?.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        relFile,
                        "key",
                        $"Duplicate race key '{race.Key}'; overwrites '{prevFile}'."));
                }
                newRaces[race.Key] = race;
                newSourceFiles[race.Key] = relFile;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WCS2] Error loading race file {File}", file);
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Error,
                    relFile,
                    "<json>",
                    $"Failed to parse; file skipped: {ex.Message}"));
                skipped++;
            }
        }

        // Preserve existing registry if a hot-reload finds no valid race definitions
        if (newRaces.Count == 0 && _races.Count > 0)
        {
            _logger.LogWarning("[WCS2] No valid races parsed during reload; keeping {Count} previously loaded races.", _races.Count);
            return (skipped, disabled);
        }
        if (newRaces.Count == 0)
        {
            // Cold start with nothing to fall back to: gameplay progression cannot
            // work. Say so loudly with the recovery path instead of idling at 0 races.
            _logger.LogError(
                "[WCS2] NO ENABLED RACES LOADED ({Skipped} file(s) skipped as invalid, {Disabled} disabled). " +
                "Players cannot gain XP or change race. Fix configs/races/*.json (or restore defaults " +
                "with wcs_sync_defaults) and run wcs_reload.",
                skipped, disabled);
        }

        // Sort races by required level then name, and build category indices (guaranteeing inclusion in "All races")
        var newOrdered = newRaces.Values.ToList();
        newOrdered.Sort((a, b) =>
        {
            int cmp = a.RequiredLevel.CompareTo(b.RequiredLevel);
            return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        var newCategories = new Dictionary<string, List<RaceDefinition>>(StringComparer.OrdinalIgnoreCase);
        foreach (var race in newOrdered)
        {
            var cats = race.Categories is { Count: > 0 } ? race.Categories : new List<string> { "All races" };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawCat in cats)
            {
                if (string.IsNullOrWhiteSpace(rawCat)) continue;
                var cat = rawCat.Trim().Trim('[', ']');
                if (string.IsNullOrEmpty(cat) || !seen.Add(cat)) continue;
                if (!newCategories.TryGetValue(cat, out var list))
                {
                    list = new List<RaceDefinition>();
                    newCategories[cat] = list;
                }
                list.Add(race);
            }
            if (seen.Add("All races"))
            {
                if (!newCategories.TryGetValue("All races", out var allList))
                {
                    allList = new List<RaceDefinition>();
                    newCategories["All races"] = allList;
                }
                allList.Add(race);
            }
        }

        // Atomically swap rebuilt race tables into the live registry
        _races.Clear();
        foreach (var kv in newRaces) _races[kv.Key] = kv.Value;
        _raceSourceFiles.Clear();
        foreach (var kv in newSourceFiles) _raceSourceFiles[kv.Key] = kv.Value;
        _orderedRaces.Clear();
        _orderedRaces.AddRange(newOrdered);
        _disabledRaces.Clear();
        _disabledRaces.AddRange(newDisabled);
        _categories.Clear();
        foreach (var kv in newCategories) _categories[kv.Key] = kv.Value;

        if (disabled > 0)
        {
            _logger.LogInformation("[WCS2] Loaded {Count} races across {Cats} categories ({Disabled} disabled).",
                _orderedRaces.Count, _categories.Count, disabled);
        }
        else
        {
            _logger.LogInformation("[WCS2] Loaded {Count} races across {Cats} categories.",
                _orderedRaces.Count, _categories.Count);
        }
        return (skipped, disabled);
    }

    private void LoadItems(string itemsPath, List<ConfigValidationIssue>? issues)
    {
        if (!File.Exists(itemsPath))
        {
            _logger.LogWarning("[WCS2] items.json not found at {Path}", itemsPath);
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Warning,
                "items.json",
                "<file>",
                "File not found."));
            return;
        }

        try
        {
            // Stage parsed items in declaration order before swapping so malformed JSON keeps prior items intact
            var json = ConfigFileReader.ReadAllTextCapped(itemsPath, ConfigFileReader.MaxItemsConfigBytes);
            var list = JsonSerializer.Deserialize<List<ItemDefinition>>(json, JsonOpts) ?? new List<ItemDefinition>();
            var newItems = new Dictionary<string, ItemDefinition>(StringComparer.OrdinalIgnoreCase);
            var newOrder = new List<string>();
            int skippedItems = 0;
            for (int idx = 0; idx < list.Count; idx++)
            {
                var item = list[idx];
                if (item == null || string.IsNullOrWhiteSpace(item.Key))
                {
                    skippedItems++;
                    issues?.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        "items.json",
                        $"[{idx}].key",
                        "Missing or empty item key; entry skipped."));
                    continue;
                }
                item.Key = item.Key.Trim().ToLowerInvariant();
                item.Name = string.IsNullOrWhiteSpace(item.Name) ? item.Key : item.Name;
                item.Description ??= string.Empty;
                item.Category = string.IsNullOrWhiteSpace(item.Category) ? "Shop" : item.Category;
                item.Actions ??= new List<SkillActionConfig>();
                string itemKey = item.Key;
                SanitizeActions(item.Actions, "items.json", $"[{idx}].actions", issues);
                item.ValidateAndSanitize(_logger, issues != null
                    ? (field, msg) => issues.Add(new ConfigValidationIssue(ConfigValidationSeverity.Warning, "items.json", $"items['{itemKey}'].{field}", msg))
                    : null);
                item.PrecomputeMetadata();
                if (newItems.ContainsKey(item.Key))
                {
                    _logger.LogWarning("[WCS2] Duplicate shop item key '{Key}' in {Path}; overwriting previous definition.", item.Key, itemsPath);
                    issues?.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        "items.json",
                        $"items['{itemKey}'].key",
                        $"Duplicate shop item key '{itemKey}'; overwrites previous definition."));
                }
                else
                {
                    newOrder.Add(item.Key);
                }
                newItems[item.Key] = item;
            }

            _items.Clear();
            _orderedItems.Clear();
            foreach (var key in newOrder)
            {
                var item = newItems[key];
                _items[key] = item;
                _orderedItems.Add(item);
            }
            SkippedItemCount = skippedItems;
            _logger.LogInformation("[WCS2] Loaded {Count} shop items.", _orderedItems.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Error loading {Path}; keeping {Count} previously loaded items.", itemsPath, _orderedItems.Count);
            issues?.Add(new ConfigValidationIssue(
                ConfigValidationSeverity.Error,
                "items.json",
                "<json>",
                $"Failed to parse: {ex.Message}"));
        }
    }

    // --- Lookups & Action Sanitization ---

    public RaceDefinition? GetRace(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _races.TryGetValue(key.Trim(), out var r) ? r : null;
    }

    public RaceDefinition? GetDefaultRace(string defaultKey)
    {
        return GetRace(defaultKey) ?? _orderedRaces.FirstOrDefault();
    }

    public ItemDefinition? GetItem(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _items.TryGetValue(key.Trim(), out var i) ? i : null;
    }

    private static readonly HashSet<string> KnownTargetSelectors = new(StringComparer.OrdinalIgnoreCase)
    {
        "self",
        "owner",
        "victim",
        "attacker",
        "enemy",
        "team",
        "nearby_enemies",
        "nearby_teammates",
        "nearby_allies",
        "all_teammates",
        "all_allies",
        "all"
    };

    /// <summary>
    /// Cross-checks all loaded races and shop items against the skill engine's registered
    /// primitives and custom handlers, logging warnings for unknown references or target selectors.
    /// </summary>
    public void ValidateAgainstEngine(
        IReadOnlyCollection<string> knownPrimitives,
        IReadOnlyCollection<string> knownHandlers)
        => ValidateAgainstEngineInternal(knownPrimitives, knownHandlers, issues: null);

    private void ValidateAgainstEngineInternal(
        IReadOnlyCollection<string> knownPrimitives,
        IReadOnlyCollection<string> knownHandlers,
        List<ConfigValidationIssue>? issues)
    {
        var primitives = knownPrimitives != null
            ? new HashSet<string>(knownPrimitives, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handlers = knownHandlers != null
            ? new HashSet<string>(knownHandlers, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var race in _orderedRaces)
        {
            string raceFile = _raceSourceFiles.TryGetValue(race.Key, out var src) ? src : $"races/{race.Key}.json";

            if (!string.IsNullOrWhiteSpace(race.CustomHandler) && !handlers.Contains(race.CustomHandler.Trim()))
            {
                _logger.LogWarning("[WCS2] Race '{RaceKey}' references unknown custom_handler '{Handler}'.",
                    race.Key, race.CustomHandler);
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Warning,
                    raceFile,
                    "custom_handler",
                    $"Unknown custom_handler '{race.CustomHandler}'."));
            }

            ValidateActionList(race.SpawnActions, $"race '{race.Key}' spawn_actions", raceFile, "spawn_actions", primitives, issues);
            ValidateActionList(race.DeathActions, $"race '{race.Key}' death_actions", raceFile, "death_actions", primitives, issues);
            ValidateActionList(race.RoundStartActions, $"race '{race.Key}' round_start_actions", raceFile, "round_start_actions", primitives, issues);
            ValidateActionList(race.RoundEndActions, $"race '{race.Key}' round_end_actions", raceFile, "round_end_actions", primitives, issues);

            for (int si = 0; si < race.Skills.Count; si++)
            {
                var skill = race.Skills[si];
                if (!string.IsNullOrWhiteSpace(skill.CustomHandler) && !handlers.Contains(skill.CustomHandler.Trim()))
                {
                    _logger.LogWarning("[WCS2] Race '{RaceKey}' skill '{SkillKey}' references unknown custom_handler '{Handler}'.",
                        race.Key, skill.Key, skill.CustomHandler);
                    issues?.Add(new ConfigValidationIssue(
                        ConfigValidationSeverity.Warning,
                        raceFile,
                        $"skills[{si}].custom_handler",
                        $"Skill '{skill.Key}' references unknown custom_handler '{skill.CustomHandler}'."));
                }

                ValidateActionList(skill.Actions, $"race '{race.Key}' skill '{skill.Key}'", raceFile, $"skills[{si}].actions", primitives, issues);
            }
        }

        foreach (var item in _orderedItems)
        {
            ValidateActionList(item.Actions, $"shop item '{item.Key}'", "items.json", $"items['{item.Key}'].actions", primitives, issues);
        }
    }

    private void ValidateActionList(
        List<SkillActionConfig>? actions,
        string context,
        string file,
        string fieldPrefix,
        HashSet<string> knownPrimitives,
        List<ConfigValidationIssue>? issues)
    {
        if (actions == null) return;
        for (int i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (action == null) continue;

            if (string.IsNullOrWhiteSpace(action.Type) || !knownPrimitives.Contains(action.Type.Trim()))
            {
                _logger.LogWarning("[WCS2] Unknown primitive type '{Type}' in {Context}.",
                    action.Type ?? string.Empty, context);
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Warning,
                    file,
                    $"{fieldPrefix}[{i}].type",
                    $"Unknown primitive type '{action.Type ?? string.Empty}'."));
            }

            if (!string.IsNullOrWhiteSpace(action.Target) && !KnownTargetSelectors.Contains(action.Target.Trim()))
            {
                _logger.LogWarning("[WCS2] Unrecognized target selector '{Target}' in {Context} (action '{Type}').",
                    action.Target, context, action.Type ?? string.Empty);
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Warning,
                    file,
                    $"{fieldPrefix}[{i}].target",
                    $"Unrecognized target selector '{action.Target}' (action '{action.Type ?? string.Empty}')."));
            }
        }
    }

    private static void SanitizeActions(
        List<SkillActionConfig> actions,
        string file,
        string fieldPrefix,
        List<ConfigValidationIssue>? issues)
    {
        actions.RemoveAll(a => a == null);
        for (int i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            a.Type ??= string.Empty;
            a.Target = string.IsNullOrWhiteSpace(a.Target) ? "self" : a.Target;
            if (!float.IsFinite(a.Delay) || a.Delay < 0f)
            {
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Warning,
                    file,
                    $"{fieldPrefix}[{i}].delay",
                    $"Invalid delay ({a.Delay}); clamping to 0."));
                a.Delay = 0f;
            }
            else if (a.Delay > RaceDefinition.MaxActionDelaySeconds)
            {
                issues?.Add(new ConfigValidationIssue(
                    ConfigValidationSeverity.Warning,
                    file,
                    $"{fieldPrefix}[{i}].delay",
                    $"Delay ({a.Delay}) over the {RaceDefinition.MaxActionDelaySeconds}s cap; clamping."));
                a.Delay = RaceDefinition.MaxActionDelaySeconds;
            }
            a.LevelValues ??= new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            a.Params ??= new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            // Drop null level-value lists and non-finite entries (1e999
            // overflows to Infinity) so accessors never see them (M10/low).
            foreach (string key in a.LevelValues.Keys.ToList())
            {
                var values = a.LevelValues[key];
                if (values == null)
                {
                    a.LevelValues.Remove(key);
                    continue;
                }
                if (values.Count > 1024)
                    values.RemoveRange(1024, values.Count - 1024);
                for (int v = 0; v < values.Count; v++)
                    if (!double.IsFinite(values[v])) values[v] = 0.0;
            }
        }
    }
}
