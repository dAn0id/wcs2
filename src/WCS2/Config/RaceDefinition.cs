using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WCS2.Skills;

namespace WCS2.Config;

/// <summary>
/// Declarative schema for a playable WCS race loaded from JSON, including access constraints,
/// weapon allow/deny lists, lifecycle actions, and skill definitions.
/// </summary>
public sealed class RaceDefinition
{
    // Sanitize caps (audit M10): generous bounds that only fire on malformed
    // custom configs, keeping level arithmetic far from int overflow.
    public const int MaxRequiredLevel = 100_000;
    public const int MaxRaceLevel = 100_000;
    public const int MaxTeamLimit = 64;
    public const int MaxSkillLevel = 1_000;
    public const int MaxEffectiveLevel = 1_000_000;
    public const float MaxCooldownSeconds = 3_600f;
    public const float MaxActionDelaySeconds = 300f;

    // --- Identity & Access Constraints ---

    // Null preserves the built-in selection for older race files. Empty explicitly opts out.
    [JsonPropertyName("player_model")]
    public string? PlayerModel { get; set; }

    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Allows admins to disable a bundled or custom race without deleting its JSON file
    /// (which would otherwise be re-seeded from <c>defaults/configs/races/</c> on startup/reload).
    /// Missing <c>enabled</c> defaults to <c>true</c>.
    /// </summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("required_level")]
    public int RequiredLevel { get; set; } = 0;

    [JsonPropertyName("max_level")]
    public int MaxLevel { get; set; } = 0;

    [JsonPropertyName("team_limit")]
    public int TeamLimit { get; set; } = 0;

    [JsonPropertyName("restrict_team")]
    public int RestrictTeam { get; set; } = 0;

    [JsonPropertyName("categories")]
    public List<string> Categories { get; set; } = new() { "All races" };

    // --- Weapon Restrictions & Lifecycle Actions ---

    /// <summary>
    /// If non-empty, restricts ALL weapons except these (e.g. ["weapon_p250"] or ["weapon_knife"]).
    /// </summary>
    [JsonPropertyName("allowed_weapons")]
    public List<string> AllowedWeapons { get; set; } = new();

    /// <summary>
    /// Specific weapons blocked for this race when AllowedWeapons is empty.
    /// </summary>
    [JsonPropertyName("restricted_weapons")]
    public List<string> RestrictedWeapons { get; set; } = new();

    [JsonPropertyName("spawn_actions")]
    public List<SkillActionConfig> SpawnActions { get; set; } = new();

    [JsonPropertyName("death_actions")]
    public List<SkillActionConfig> DeathActions { get; set; } = new();

    [JsonPropertyName("round_start_actions")]
    public List<SkillActionConfig> RoundStartActions { get; set; } = new();

    [JsonPropertyName("round_end_actions")]
    public List<SkillActionConfig> RoundEndActions { get; set; } = new();

    [JsonPropertyName("custom_handler")]
    public string? CustomHandler { get; set; }

    [JsonPropertyName("skills")]
    public List<SkillDefinition> Skills { get; set; } = new();

    // --- Precomputed Hot-Path Metadata ---

    /// <summary>
    /// Canonical effective max level for this race used uniformly by TotalLevel, Prestige
    /// preservation, and bot setup.
    /// </summary>
    public int GetEffectiveMaxLevel()
    {
        // Long arithmetic + hard cap: an unsanitized custom race (huge skill
        // max_levels) must not wrap the sum negative (audit M10).
        long skillSum = 0;
        if (Skills != null)
        {
            for (int i = 0; i < Skills.Count; i++)
            {
                var s = Skills[i];
                if (s != null && s.MaxLevel > 0)
                    skillSum += s.MaxLevel;
            }
        }

        long effective = skillSum <= 0
            ? Math.Max((long)MaxLevel, 32)
            : MaxLevel <= 0 ? skillSum : Math.Max((long)MaxLevel, skillSum);
        return (int)Math.Clamp(effective, 1, MaxEffectiveLevel);
    }

    [JsonIgnore]
    public int ComputedMaxLevel => GetEffectiveMaxLevel();

    /// <summary>
    /// Validates and clamps race and skill constraints (preventing max_level <= 0 prestige exploits
    /// and negative level requirements) and logs warnings for duplicate skill keys.
    /// </summary>
    public void ValidateAndSanitize(ILogger? logger = null, Action<string, string>? onWarning = null)
    {
        void Warn(string field, string message)
        {
            logger?.LogWarning("[WCS2] Race '{Key}' {Field}: {Message}", Key, field, message);
            onWarning?.Invoke(field, message);
        }

        int ClampField(string field, int value, int min, int max)
        {
            int clamped = Math.Clamp(value, min, max);
            if (clamped != value)
                Warn(field, $"Value {value} out of [{min}, {max}]; clamping to {clamped}.");
            return clamped;
        }

        RequiredLevel = ClampField("required_level", RequiredLevel, 0, MaxRequiredLevel);
        MaxLevel = ClampField("max_level", MaxLevel, 0, MaxRaceLevel);
        TeamLimit = ClampField("team_limit", TeamLimit, 0, MaxTeamLimit);

        if (RestrictTeam < 0 || RestrictTeam > 3)
        {
            Warn("restrict_team", $"Invalid value ({RestrictTeam}); clamping to 0.");
            RestrictTeam = 0;
        }

        // Normalize explicit JSON nulls so later passes never dereference them
        // (audit low: skills [null] / null collections in custom configs).
        Categories = CleanStrings(Categories);
        AllowedWeapons = CleanStrings(AllowedWeapons);
        RestrictedWeapons = CleanStrings(RestrictedWeapons);
        SpawnActions ??= new List<SkillActionConfig>();
        DeathActions ??= new List<SkillActionConfig>();
        RoundStartActions ??= new List<SkillActionConfig>();
        RoundEndActions ??= new List<SkillActionConfig>();
        Skills ??= new List<SkillDefinition>();
        Skills.RemoveAll(skill => skill == null);

        // allowed_weapons takes precedence everywhere it is applied, so a
        // restricted_weapons list next to it would be silently ignored.
        bool hasAllowed = AllowedWeapons.Count > 0;
        bool hasRestricted = RestrictedWeapons.Count > 0;
        if (hasAllowed && hasRestricted)
        {
            Warn("restricted_weapons",
                "Both allowed_weapons and restricted_weapons are set; allowed_weapons takes precedence and restricted_weapons is ignored. Remove one of the two lists.");
        }

        var seenSkillKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Skills.Count; i++)
        {
            var skill = Skills[i];

            skill.MaxLevel = ClampField($"skills[{i}].max_level", skill.MaxLevel, 1, MaxSkillLevel);
            skill.RequiredLevel = ClampField(
                $"skills[{i}].required_level", skill.RequiredLevel, 0, MaxRequiredLevel);
            skill.Cooldowns = SanitizeCooldowns(skill.Cooldowns, i, Warn);
            skill.Chances = SanitizeChances(skill.Chances, i, Warn);
            skill.Weapons = CleanStrings(skill.Weapons);
            skill.Actions ??= new List<SkillActionConfig>();
            skill.Actions.RemoveAll(a => a == null);

            if (!string.IsNullOrWhiteSpace(skill.Key) && !seenSkillKeys.Add(skill.Key))
                Warn($"skills[{i}].key", $"Duplicate skill key '{skill.Key}'.");
        }
    }

    private static List<string> CleanStrings(List<string>? values)
        => values == null
            ? new List<string>()
            : values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList();

    // Cooldowns: finite, [0, MaxCooldownSeconds]; NaN becomes "no cooldown".
    private static List<float> SanitizeCooldowns(
        List<float>? values, int skillIndex, Action<string, string> warn)
    {
        if (values == null) return new List<float>();
        var result = new List<float>(Math.Min(values.Count, 1024));
        bool changed = values.Count > 1024;
        for (int i = 0; i < Math.Min(values.Count, 1024); i++)
        {
            float v = values[i];
            float clamped = float.IsNaN(v) ? 0f : Math.Clamp(v, 0f, MaxCooldownSeconds);
            if (clamped != v) changed = true;
            result.Add(clamped);
        }
        if (changed)
            warn($"skills[{skillIndex}].cooldowns",
                $"Cooldowns clamped to finite [0, {MaxCooldownSeconds}] seconds (max 1024 entries).");
        return result;
    }

    // Chances: finite, [0, 100]; NaN becomes the empty-list default of 100%.
    private static List<float> SanitizeChances(
        List<float>? values, int skillIndex, Action<string, string> warn)
    {
        if (values == null) return new List<float>();
        var result = new List<float>(Math.Min(values.Count, 1024));
        bool changed = values.Count > 1024;
        for (int i = 0; i < Math.Min(values.Count, 1024); i++)
        {
            float v = values[i];
            float clamped = float.IsNaN(v) ? 100f : Math.Clamp(v, 0f, 100f);
            if (clamped != v) changed = true;
            result.Add(clamped);
        }
        if (changed)
            warn($"skills[{skillIndex}].chances",
                "Chances clamped to finite [0, 100] (max 1024 entries).");
        return result;
    }

    [JsonIgnore]
    public bool HasAttackerSkills { get; internal set; }

    [JsonIgnore]
    public bool HasVictimSkills { get; internal set; }

    [JsonIgnore]
    public bool HasNonLethalVictimSkills { get; internal set; }

    [JsonIgnore]
    public bool HasCheatDeathSkill { get; internal set; }

    [JsonIgnore]
    public bool HasRewindSkill { get; internal set; }

    /// <summary>
    /// Precomputes skill metadata and aggregate trigger flags at config load time so damage hooks
    /// can skip races with no relevant combat skills without iterating skill lists per hit.
    /// </summary>
    internal void PrecomputeMetadata()
    {
        Skills ??= new List<SkillDefinition>();
        bool hasAttacker = false;
        bool hasVictim = false;
        bool hasNonLethalVictim = false;
        bool hasCheatDeath = false;
        bool hasRewind = false;

        foreach (var skill in Skills)
        {
            if (skill == null) continue;
            skill.PrecomputeMetadata();

            if (skill.Trigger == SkillTrigger.PlayerAttacker)
                hasAttacker = true;
            else if (skill.Trigger == SkillTrigger.PlayerVictim)
            {
                hasVictim = true;
                if (skill.HasCheatDeath)
                    hasCheatDeath = true;
                else
                    hasNonLethalVictim = true;
            }

            if (skill.HasRewind)
                hasRewind = true;
        }

        if (!hasRewind)
        {
            hasRewind = ContainsActionType(SpawnActions, "rewind")
                        || ContainsActionType(DeathActions, "rewind")
                        || ContainsActionType(RoundStartActions, "rewind")
                        || ContainsActionType(RoundEndActions, "rewind");
        }

        HasAttackerSkills = hasAttacker;
        HasVictimSkills = hasVictim;
        HasNonLethalVictimSkills = hasNonLethalVictim;
        HasCheatDeathSkill = hasCheatDeath;
        HasRewindSkill = hasRewind;
    }

    private static bool ContainsActionType(List<SkillActionConfig>? actions, string type)
    {
        if (actions == null) return false;
        for (int i = 0; i < actions.Count; i++)
        {
            if (actions[i] != null && string.Equals(actions[i].Type, type, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

/// <summary>
/// Declarative schema for a single race skill, defining its trigger, level scaling curves,
/// optional weapon filters, and either composable primitive actions or a bespoke custom handler.
/// </summary>
public sealed class SkillDefinition
{
    // Maps legacy CS:S/CS:GO weapon names and projectile classnames to canonical CS2 weapon_* keys
    private static readonly Dictionary<string, string> LegacyWeaponAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scout"] = "weapon_ssg08",
        ["weapon_scout"] = "weapon_ssg08",
        ["sg552"] = "weapon_sg556",
        ["weapon_sg552"] = "weapon_sg556",
        ["m3"] = "weapon_nova",
        ["weapon_m3"] = "weapon_nova",
        ["tmp"] = "weapon_mp9",
        ["weapon_tmp"] = "weapon_mp9",
        ["galil"] = "weapon_galilar",
        ["weapon_galil"] = "weapon_galilar",
        ["mp5navy"] = "weapon_mp5sd",
        ["weapon_mp5navy"] = "weapon_mp5sd",
        ["p228"] = "weapon_p250",
        ["weapon_p228"] = "weapon_p250",
        ["usp"] = "weapon_usp_silencer",
        ["weapon_usp"] = "weapon_usp_silencer",
        ["m4a1_silencer"] = "weapon_m4a1_silencer",
        ["knife_t"] = "weapon_knife",
        ["weapon_knife_t"] = "weapon_knife",
        ["hegrenade_projectile"] = "weapon_hegrenade",
        ["weapon_hegrenade_projectile"] = "weapon_hegrenade",
        ["flashbang_projectile"] = "weapon_flashbang",
        ["weapon_flashbang_projectile"] = "weapon_flashbang",
        ["smokegrenade_projectile"] = "weapon_smokegrenade",
        ["weapon_smokegrenade_projectile"] = "weapon_smokegrenade",
        ["molotov_projectile"] = "weapon_molotov",
        ["weapon_molotov_projectile"] = "weapon_molotov",
        ["inferno"] = "weapon_molotov"
    };

    // --- Core Definition & Scaling ---

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("icon")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; set; }

    [JsonPropertyName("icon_color")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconColor { get; set; }

    [JsonPropertyName("trigger")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SkillTrigger Trigger { get; set; } = SkillTrigger.PlayerSpawn;

    [JsonPropertyName("max_level")]
    public int MaxLevel { get; set; } = 8;

    [JsonPropertyName("required_level")]
    public int RequiredLevel { get; set; } = 0;

    /// <summary>
    /// Cooldown in seconds indexed by skill level (0-based for level 1..MaxLevel). Empty = no cooldown.
    /// </summary>
    [JsonPropertyName("cooldowns")]
    public List<float> Cooldowns { get; set; } = new();

    /// <summary>
    /// Optional proc chance (0-100) indexed by skill level (0-based for level 1..MaxLevel). Empty = 100%.
    /// </summary>
    [JsonPropertyName("chances")]
    public List<float> Chances { get; set; } = new();

    /// <summary>
    /// Optional weapon filter for attacker/victim/kill triggers (e.g. ["weapon_knife"] or ["weapon_hegrenade"]).
    /// </summary>
    [JsonPropertyName("weapons")]
    public List<string> Weapons { get; set; } = new();

    /// <summary>
    /// Optional bespoke C# ISkillHandler key. If set, executed instead of (or before) Actions.
    /// </summary>
    [JsonPropertyName("custom_handler")]
    public string? CustomHandler { get; set; }

    [JsonPropertyName("actions")]
    public List<SkillActionConfig> Actions { get; set; } = new();

    // --- Precomputed Hot-Path Metadata ---

    [JsonIgnore]
    public bool HasCheatDeath { get; internal set; }

    [JsonIgnore]
    public bool HasRewind { get; internal set; }

    [JsonIgnore]
    public string[] NormalizedWeapons { get; internal set; } = Array.Empty<string>();

    [JsonIgnore]
    public string[] NormalizedShortWeapons { get; internal set; } = Array.Empty<string>();

    [JsonIgnore]
    public bool MatchesAnyKnife { get; internal set; }

    /// <summary>
    /// Precomputes action flags and normalized full/short weapon filter arrays at load time
    /// so <see cref="MatchesWeapon"/> stays allocation-free on combat hot paths.
    /// </summary>
    internal void PrecomputeMetadata()
    {
        bool hasCheatDeath = false;
        bool hasRewind = false;
        if (Actions != null)
        {
            for (int i = 0; i < Actions.Count; i++)
            {
                var a = Actions[i];
                if (a == null) continue;
                if (string.Equals(a.Type, "cheat_death", StringComparison.OrdinalIgnoreCase))
                    hasCheatDeath = true;
                else if (string.Equals(a.Type, "rewind", StringComparison.OrdinalIgnoreCase))
                    hasRewind = true;
            }
        }
        HasCheatDeath = hasCheatDeath;
        HasRewind = hasRewind;

        if (Weapons == null || Weapons.Count == 0)
        {
            NormalizedWeapons = Array.Empty<string>();
            NormalizedShortWeapons = Array.Empty<string>();
            MatchesAnyKnife = false;
            return;
        }

        var full = new List<string>(Weapons.Count);
        var shortNames = new List<string>(Weapons.Count);
        bool matchesKnife = false;

        for (int i = 0; i < Weapons.Count; i++)
        {
            var raw = Weapons[i];
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string norm = NormalizeWeaponFilterEntry(raw);
            if (string.IsNullOrEmpty(norm)) continue;

            if (IsKnifeSpan(norm.AsSpan()))
                matchesKnife = true;

            full.Add(norm);
            shortNames.Add(norm.StartsWith("weapon_", StringComparison.Ordinal) ? norm[7..] : norm);
        }

        NormalizedWeapons = full.Count > 0 ? full.ToArray() : Array.Empty<string>();
        NormalizedShortWeapons = shortNames.Count > 0 ? shortNames.ToArray() : Array.Empty<string>();
        MatchesAnyKnife = matchesKnife;
    }

    // --- Weapon Matching & Level Lookups ---

    /// <summary>
    /// Checks whether an incoming weapon classname matches this skill's weapon filter using
    /// span comparisons (with knife-variant matching and legacy alias fallback).
    /// </summary>
    public bool MatchesWeapon(string? actualWeapon)
    {
        var full = NormalizedWeapons;
        if (full.Length == 0)
            return true;

        if (string.IsNullOrWhiteSpace(actualWeapon))
            return false;

        ReadOnlySpan<char> rawSpan = actualWeapon.AsSpan().Trim();
        if (MatchesAnyKnife && IsKnifeSpan(rawSpan))
            return true;

        ReadOnlySpan<char> shortSpan = rawSpan.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)
            ? rawSpan[7..]
            : rawSpan;

        var shortNames = NormalizedShortWeapons;
        for (int i = 0; i < full.Length; i++)
        {
            if (rawSpan.Equals(full[i].AsSpan(), StringComparison.OrdinalIgnoreCase)
                || shortSpan.Equals(shortNames[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Fallback for legacy/projectile aliases (e.g., "inferno", "hegrenade_projectile") without allocating in the common path
        if (LegacyWeaponAliases.TryGetValue(actualWeapon.Trim(), out var aliased))
        {
            ReadOnlySpan<char> aliasSpan = aliased.AsSpan();
            ReadOnlySpan<char> aliasShort = aliasSpan.StartsWith("weapon_", StringComparison.Ordinal)
                ? aliasSpan[7..]
                : aliasSpan;
            for (int i = 0; i < full.Length; i++)
            {
                if (aliasSpan.Equals(full[i].AsSpan(), StringComparison.OrdinalIgnoreCase)
                    || aliasShort.Equals(shortNames[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string NormalizeWeaponFilterEntry(string weaponName)
    {
        var clean = weaponName.Trim().ToLowerInvariant();
        if (LegacyWeaponAliases.TryGetValue(clean, out var mapped))
            return mapped;
        if (!clean.StartsWith("weapon_", StringComparison.Ordinal) && !clean.StartsWith("item_", StringComparison.Ordinal))
            clean = "weapon_" + clean;
        return LegacyWeaponAliases.TryGetValue(clean, out var mapped2) ? mapped2 : clean;
    }

    private static bool IsKnifeSpan(ReadOnlySpan<char> w)
    {
        return w.Contains("knife", StringComparison.OrdinalIgnoreCase)
               || w.Contains("bayonet", StringComparison.OrdinalIgnoreCase)
               || w.Equals("weapon_melee", StringComparison.OrdinalIgnoreCase)
               || w.Equals("melee", StringComparison.OrdinalIgnoreCase);
    }

    public float GetCooldown(int skillLevel)
    {
        if (Cooldowns == null || Cooldowns.Count == 0 || skillLevel <= 0) return 0f;
        int idx = Math.Clamp(skillLevel - 1, 0, Cooldowns.Count - 1);
        float value = Cooldowns[idx];
        return float.IsNaN(value) ? 0f : Math.Clamp(value, 0f, RaceDefinition.MaxCooldownSeconds);
    }

    public float GetChance(int skillLevel)
    {
        if (Chances == null || Chances.Count == 0 || skillLevel <= 0) return 100f;
        int idx = Math.Clamp(skillLevel - 1, 0, Chances.Count - 1);
        float value = Chances[idx];
        return float.IsNaN(value) ? 100f : Math.Clamp(value, 0f, 100f);
    }
}

/// <summary>
/// Single declarative primitive step inside a skill, race lifecycle hook, or shop item action list.
/// </summary>
public sealed class SkillActionConfig
{
    // --- Action Schema ---

    /// <summary>
    /// Primitive type key (e.g. "health", "speed", "gravity", "invisibility", "bonus_damage", "vampiric",
    /// "freeze", "teleport", "beam_ring", "sound", "message", etc.).
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Target selector: "self", "victim", "attacker", "nearby_enemies", "nearby_allies".
    /// </summary>
    [JsonPropertyName("target")]
    public string Target { get; set; } = "self";

    /// <summary>
    /// Optional delay in seconds before executing this action.
    /// </summary>
    [JsonPropertyName("delay")]
    public float Delay { get; set; } = 0f;

    /// <summary>
    /// Per-skill-level numeric values (index 0 = level 1). Example: { "amount": [10, 20, 30, 40] }.
    /// </summary>
    [JsonPropertyName("level_values")]
    public Dictionary<string, List<double>> LevelValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Constant / typed parameters (strings, bools, numbers, color arrays, weapon lists).
    /// </summary>
    [JsonPropertyName("params")]
    public Dictionary<string, JsonElement> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ResolveDamageType()
    {
        string type = GetString("damage_type").Trim().ToLowerInvariant();
        if (type is "" or "auto")
        {
            type = Type.Trim().ToLowerInvariant() switch
            {
                "aoe_freeze" => "ice",
                "damage_absorb" or "reflect_damage" => "reflection",
                "aoe_damage" or "splash_damage" or "archon" or "aim_explosion" or "explosive_molotov" => "explosion",
                "poison_smoke" => "poison",
                "burn_dot" or "elemental_weapon" => "fire",
                "chain_lightning" => "lightning",
                "random_enemy_drain" => "life_drain",
                "soul_harvest" => "soul",
                "aura" => GetString("effect", "burn").Trim().ToLowerInvariant() switch
                {
                    "burn" => "fire",
                    "poison" => "poison",
                    _ => "physical"
                },
                _ => "physical"
            };
        }
        return type;
    }

    public bool IgnoresArmor()
    {
        string type = ResolveDamageType();
        return GetBool("ignore_armor", type is "poison" or "fire" or "lightning" or "life_drain" or "soul" or "shadow");
    }

    // --- Level-Scaled & Typed Parameter Accessors ---

    /// <summary>
    /// Resolves a numeric parameter for the given 1-based skill level (clamped to array bounds),
    /// falling back to a flat numeric entry in <see cref="Params"/> and then <paramref name="defaultValue"/>.
    /// </summary>
    public double GetLevelDouble(string key, int skillLevel, double defaultValue = 0.0)
    {
        // Null dictionaries/lists (explicit JSON nulls) and non-finite values
        // (1e999 overflows to Infinity) fall back instead of throwing or
        // propagating NaN/Infinity into gameplay math (audit M10/low).
        if (LevelValues != null
            && LevelValues.TryGetValue(key, out var list) && list is { Count: > 0 })
        {
            int idx = Math.Clamp(Math.Max(1, skillLevel) - 1, 0, list.Count - 1);
            return double.IsFinite(list[idx]) ? list[idx] : defaultValue;
        }
        if (Params != null
            && Params.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Number
            && el.TryGetDouble(out double value) && double.IsFinite(value))
        {
            return value;
        }
        return defaultValue;
    }

    public float GetLevelFloat(string key, int skillLevel, float defaultValue = 0f)
    {
        double value = GetLevelDouble(key, skillLevel, defaultValue);
        return (float)Math.Clamp(value, float.MinValue, float.MaxValue);
    }

    public int GetLevelInt(string key, int skillLevel, int defaultValue = 0)
        => (int)Math.Clamp(Math.Round(GetLevelDouble(key, skillLevel, defaultValue)),
            int.MinValue, int.MaxValue);

    public string GetString(string key, string defaultValue = "")
    {
        if (Params != null
            && Params.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? defaultValue;
        return defaultValue;
    }

    public bool GetBool(string key, bool defaultValue = false)
    {
        if (Params != null && Params.TryGetValue(key, out var el))
        {
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            // 1.5 or > int.MaxValue must not throw FormatException (audit M10).
            if (el.ValueKind == JsonValueKind.Number)
                return el.TryGetDouble(out double value) && value != 0.0;
        }
        return defaultValue;
    }

    public List<string> GetStringList(string key)
    {
        var result = new List<string>();
        if (Params != null && Params.TryGetValue(key, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } s)
                    result.Add(s);
            }
        }
        return result;
    }
}
