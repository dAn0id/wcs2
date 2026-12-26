using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure serializers for the admin diagnostics commands <c>wcs_export_race</c> and
/// <c>wcs_dump_player</c> (WCS-102). Race/item definitions carry no secrets, and their
/// runtime-only metadata is <see cref="JsonIgnoreAttribute"/>d, so serializing the loaded
/// definition shows exactly what seed/sync/reload produced. Output is indented for
/// line-by-line console/RCON printing and capped by the caller: exceeding
/// <see cref="MaxOutputChars"/> must be reported, never silently truncated, so the
/// printed document is always valid JSON or an explicit error.
/// </summary>
public static class RaceExport
{
    /// <summary>Hard cap for one console dump; larger output is an explicit error.</summary>
    public const int MaxOutputChars = 65536;

    private static readonly JsonSerializerOptions DefinitionOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static bool ExceedsOutputCap(string json) => json.Length > MaxOutputChars;

    /// <summary>Serializes one loaded race definition (active or disabled) as JSON.</summary>
    public static string SerializeRace(RaceDefinition race, DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(race);

        var root = new JsonObject
        {
            ["exported_at"] = FormatTimestamp(exportedAtUtc),
            ["race"] = JsonSerializer.SerializeToNode(race, DefinitionOptions),
        };
        return root.ToJsonString(DefinitionOptions);
    }

    /// <summary>
    /// Serializes an online player's live session for troubleshooting a race + shop-item
    /// combination: current race progress, every skill of that race with the invested
    /// level and its full definition, and every active shop item with count and full
    /// item definition. <paramref name="race"/>/<paramref name="getItem"/> resolve the
    /// loaded definitions; unknown keys are still listed (without a definition) so a
    /// stale session entry is visible instead of hidden.
    /// </summary>
    public static string SerializePlayerDump(
        PlayerSession session,
        RaceDefinition? race,
        Func<string, ItemDefinition?> getItem,
        DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(getItem);

        var progress = session.GetOrPeekRaceProgress(session.CurrentRaceKey);

        var skills = new JsonArray();
        if (race != null)
        {
            foreach (var skill in race.Skills)
            {
                skills.Add(new JsonObject
                {
                    ["skill_key"] = skill.Key,
                    ["invested_level"] = progress.Skills.TryGetValue(skill.Key, out int lvl) ? lvl : 0,
                    ["definition"] = JsonSerializer.SerializeToNode(skill, DefinitionOptions),
                });
            }
        }
        // Invested skills whose key is not in the loaded race (stale/custom mismatch)
        // are exactly what troubleshooting needs to see, so list them too.
        foreach (var (skillKey, level) in progress.Skills
                     .Where(kv => race == null || race.Skills.All(s =>
                         !string.Equals(s.Key, kv.Key, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            skills.Add(new JsonObject
            {
                ["skill_key"] = skillKey,
                ["invested_level"] = level,
                ["definition"] = null,
                ["note"] = "not in loaded race definition",
            });
        }

        var items = new JsonArray();
        foreach (var (itemKey, count) in session.ActiveItems
                     .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var item = getItem(itemKey);
            items.Add(new JsonObject
            {
                ["item_key"] = itemKey,
                ["count"] = count,
                ["definition"] = item == null
                    ? null
                    : JsonSerializer.SerializeToNode(item, DefinitionOptions),
            });
        }

        var root = new JsonObject
        {
            ["exported_at"] = FormatTimestamp(exportedAtUtc),
            ["player"] = new JsonObject
            {
                // SteamID as string so JavaScript consumers keep integer precision.
                ["steam_id"] = session.SteamId.ToString(CultureInfo.InvariantCulture),
                ["name"] = session.PlayerName,
                ["is_bot"] = session.IsBot,
                ["is_loaded"] = session.IsLoaded,
                ["bank_level"] = session.BankLevel,
                ["total_level"] = session.TotalLevel,
                ["pending_race_key"] = session.PendingRaceKey,
                ["pending_skill_reset"] = session.PendingSkillReset,
                ["skills_disabled"] = session.SkillsDisabled,
                ["ultimate_blocked"] = session.UltimateBlocked,
            },
            ["current_race"] = new JsonObject
            {
                ["race_key"] = session.CurrentRaceKey,
                ["race_name"] = race?.Name,
                ["level"] = progress.Level,
                ["xp"] = progress.Xp,
                ["unused_points"] = progress.Unused,
                ["prestige"] = progress.Prestige,
                ["prestige_granted"] = progress.PrestigeGranted,
                ["prestige_levels"] = progress.PrestigeLevels,
                ["mastery_kills"] = progress.MasteryKills,
                ["mastery_tier"] = progress.MasteryTier,
                ["skills"] = skills,
            },
            ["active_items"] = items,
        };
        return root.ToJsonString(DefinitionOptions);
    }

    private static string FormatTimestamp(DateTimeOffset utc)
        => utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
