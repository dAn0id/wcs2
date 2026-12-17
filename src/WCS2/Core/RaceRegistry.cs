using System.Text.Json;
using Microsoft.Extensions.Logging;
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

    private readonly ILogger _logger;
    private readonly Dictionary<string, RaceDefinition> _races = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RaceDefinition> _orderedRaces = new();
    private readonly Dictionary<string, List<RaceDefinition>> _categories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ItemDefinition> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ItemDefinition> _orderedItems = new();

    public RaceRegistry(ILogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<RaceDefinition> Races => _orderedRaces;
    public IReadOnlyList<ItemDefinition> Items => _orderedItems;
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
        => File.ReadAllText(path).Replace("\r\n", "\n").TrimEnd();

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

    // Copies a default config atomically via .tmp + rename with standard 0644 permissions on Linux
    private static void CopyDefaultConfigFile(string sourcePath, string targetPath)
    {
        string? dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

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
    {
        var path = Path.Combine(configDir, "wcs.json");
        if (!File.Exists(path))
        {
            _logger.LogWarning("[WCS2] wcs.json not found at {Path}, using {Mode}.",
                path, fallback != null ? "previous config" : "defaults");
            return fallback ?? new WcsConfig();
        }

        try
        {
            var json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<WcsConfig>(json, JsonOpts) ?? new WcsConfig();
            cfg.ValidateAndSanitize(_logger);
            _logger.LogInformation("[WCS2] Loaded wcs.json (default_race={Race}, xp_interval={Interval}).",
                cfg.DefaultRace, cfg.XpInterval);
            return cfg;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed to parse {Path}; keeping {Mode}.",
                path, fallback != null ? "previous config" : "defaults");
            return fallback ?? new WcsConfig();
        }
    }

    // Persists wcs.json atomically via temp file + rename to avoid corruption on mid-write crashes
    public bool SaveConfig(string configDir, WcsConfig config)
    {
        try
        {
            Directory.CreateDirectory(configDir);
            string path = Path.Combine(configDir, "wcs.json");
            string tmpPath = path + ".tmp";
            string json = JsonSerializer.Serialize(config, JsonWriteOpts);
            File.WriteAllText(tmpPath, json + Environment.NewLine);
            File.Move(tmpPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed to save wcs.json in {Dir}.", configDir);
            return false;
        }
    }

    // --- Race & Shop Item Loading ---

    public void LoadAll(string configDir)
    {
        LoadRaces(Path.Combine(configDir, "races"));
        LoadItems(Path.Combine(configDir, "items.json"));
    }

    private void LoadRaces(string racesDir)
    {
        if (!Directory.Exists(racesDir))
        {
            _logger.LogWarning("[WCS2] Races directory not found: {Dir}", racesDir);
            return;
        }

        var newRaces = new Dictionary<string, RaceDefinition>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.GetFiles(racesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = File.ReadAllText(file);
                var race = JsonSerializer.Deserialize<RaceDefinition>(json, JsonOpts);
                if (race == null || string.IsNullOrWhiteSpace(race.Key))
                {
                    _logger.LogWarning("[WCS2] Skipping invalid race JSON: {File}", file);
                    continue;
                }

                // Normalize keys, default nullable collections, and precompute action/level metadata
                race.Key = race.Key.Trim().ToLowerInvariant();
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

                SanitizeActions(race.SpawnActions);
                SanitizeActions(race.DeathActions);
                SanitizeActions(race.RoundStartActions);
                SanitizeActions(race.RoundEndActions);

                foreach (var skill in race.Skills)
                {
                    if (string.IsNullOrWhiteSpace(skill.Key))
                        skill.Key = (skill.Name ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '_');
                    skill.Name ??= skill.Key;
                    skill.Description ??= string.Empty;
                    skill.Cooldowns ??= new List<float>();
                    skill.Chances ??= new List<float>();
                    skill.Weapons ??= new List<string>();
                    skill.Actions ??= new List<SkillActionConfig>();
                    SanitizeActions(skill.Actions);
                }

                race.ValidateAndSanitize(_logger);
                race.PrecomputeMetadata();

                if (newRaces.ContainsKey(race.Key))
                {
                    _logger.LogWarning("[WCS2] Duplicate race key '{Key}' in {File}; overwriting previous definition.", race.Key, file);
                }
                newRaces[race.Key] = race;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WCS2] Error loading race file {File}", file);
            }
        }

        // Preserve existing registry if a hot-reload finds no valid race definitions
        if (newRaces.Count == 0 && _races.Count > 0)
        {
            _logger.LogWarning("[WCS2] No valid races parsed during reload; keeping {Count} previously loaded races.", _races.Count);
            return;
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
        _orderedRaces.Clear();
        _orderedRaces.AddRange(newOrdered);
        _categories.Clear();
        foreach (var kv in newCategories) _categories[kv.Key] = kv.Value;

        _logger.LogInformation("[WCS2] Loaded {Count} races across {Cats} categories.",
            _orderedRaces.Count, _categories.Count);
    }

    private void LoadItems(string itemsPath)
    {
        if (!File.Exists(itemsPath))
        {
            _logger.LogWarning("[WCS2] items.json not found at {Path}", itemsPath);
            return;
        }

        try
        {
            // Stage parsed items in declaration order before swapping so malformed JSON keeps prior items intact
            var json = File.ReadAllText(itemsPath);
            var list = JsonSerializer.Deserialize<List<ItemDefinition>>(json, JsonOpts) ?? new List<ItemDefinition>();
            var newItems = new Dictionary<string, ItemDefinition>(StringComparer.OrdinalIgnoreCase);
            var newOrder = new List<string>();
            foreach (var item in list)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Key)) continue;
                item.Key = item.Key.Trim().ToLowerInvariant();
                item.Name = string.IsNullOrWhiteSpace(item.Name) ? item.Key : item.Name;
                item.Description ??= string.Empty;
                item.Category = string.IsNullOrWhiteSpace(item.Category) ? "Shop" : item.Category;
                item.Actions ??= new List<SkillActionConfig>();
                SanitizeActions(item.Actions);
                item.ValidateAndSanitize(_logger);
                item.PrecomputeMetadata();
                if (newItems.ContainsKey(item.Key))
                {
                    _logger.LogWarning("[WCS2] Duplicate shop item key '{Key}' in {Path}; overwriting previous definition.", item.Key, itemsPath);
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
            _logger.LogInformation("[WCS2] Loaded {Count} shop items.", _orderedItems.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Error loading {Path}; keeping {Count} previously loaded items.", itemsPath, _orderedItems.Count);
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
    {
        var primitives = knownPrimitives != null
            ? new HashSet<string>(knownPrimitives, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var handlers = knownHandlers != null
            ? new HashSet<string>(knownHandlers, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var race in _orderedRaces)
        {
            if (!string.IsNullOrWhiteSpace(race.CustomHandler) && !handlers.Contains(race.CustomHandler.Trim()))
            {
                _logger.LogWarning("[WCS2] Race '{RaceKey}' references unknown custom_handler '{Handler}'.",
                    race.Key, race.CustomHandler);
            }

            ValidateActionList(race.SpawnActions, $"race '{race.Key}' spawn_actions", primitives);
            ValidateActionList(race.DeathActions, $"race '{race.Key}' death_actions", primitives);
            ValidateActionList(race.RoundStartActions, $"race '{race.Key}' round_start_actions", primitives);
            ValidateActionList(race.RoundEndActions, $"race '{race.Key}' round_end_actions", primitives);

            foreach (var skill in race.Skills)
            {
                if (!string.IsNullOrWhiteSpace(skill.CustomHandler) && !handlers.Contains(skill.CustomHandler.Trim()))
                {
                    _logger.LogWarning("[WCS2] Race '{RaceKey}' skill '{SkillKey}' references unknown custom_handler '{Handler}'.",
                        race.Key, skill.Key, skill.CustomHandler);
                }

                ValidateActionList(skill.Actions, $"race '{race.Key}' skill '{skill.Key}'", primitives);
            }
        }

        foreach (var item in _orderedItems)
        {
            ValidateActionList(item.Actions, $"shop item '{item.Key}'", primitives);
        }
    }

    private void ValidateActionList(
        List<SkillActionConfig>? actions,
        string context,
        HashSet<string> knownPrimitives)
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
            }

            if (!string.IsNullOrWhiteSpace(action.Target) && !KnownTargetSelectors.Contains(action.Target.Trim()))
            {
                _logger.LogWarning("[WCS2] Unrecognized target selector '{Target}' in {Context} (action '{Type}').",
                    action.Target, context, action.Type ?? string.Empty);
            }
        }
    }

    private static void SanitizeActions(List<SkillActionConfig> actions)
    {
        actions.RemoveAll(a => a == null);
        for (int i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            a.Type ??= string.Empty;
            a.Target = string.IsNullOrWhiteSpace(a.Target) ? "self" : a.Target;
            if (!float.IsFinite(a.Delay) || a.Delay < 0f)
                a.Delay = 0f;
            a.LevelValues ??= new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            a.Params ??= new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
