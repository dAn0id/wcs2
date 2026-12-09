using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;

namespace WCS2.Core;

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

    /// <summary>
    /// Copies missing default config files from defaults/configs/ into configs/ without
    /// ever overwriting existing admin-customized .json/config files, while automatically
    /// keeping bundled .html/.py tooling (e.g. wcs2-race-builder.html, wcs2-race-builder.py) up to date.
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

                race.Key = race.Key.Trim().ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(race.Name))
                    race.Name = race.Key;

                race.Skills ??= new List<SkillDefinition>();
                race.Categories ??= new List<string>();

                foreach (var skill in race.Skills)
                {
                    if (skill == null) continue;
                    if (string.IsNullOrWhiteSpace(skill.Key))
                        skill.Key = (skill.Name ?? string.Empty).Trim().ToLowerInvariant().Replace(' ', '_');
                }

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

        if (newRaces.Count == 0 && _races.Count > 0)
        {
            _logger.LogWarning("[WCS2] No valid races parsed during reload; keeping {Count} previously loaded races.", _races.Count);
            return;
        }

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
            var json = File.ReadAllText(itemsPath);
            var list = JsonSerializer.Deserialize<List<ItemDefinition>>(json, JsonOpts) ?? new List<ItemDefinition>();
            var newItems = new Dictionary<string, ItemDefinition>(StringComparer.OrdinalIgnoreCase);
            var newOrder = new List<string>();
            foreach (var item in list)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Key)) continue;
                item.Key = item.Key.Trim().ToLowerInvariant();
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
}
