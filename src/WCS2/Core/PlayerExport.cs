using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using WCS2.Data;

namespace WCS2.Core;

/// <summary>
/// Pure serializer for <c>wcs_export_player &lt;steamid64&gt;</c> (WCS-70): turns the stored
/// player/races/skills records into one JSON document for support and migration. SteamIDs are
/// emitted as strings so JavaScript consumers do not lose integer precision. Output is indented
/// so the command can print it line by line to a console/RCON with limited line length.
/// </summary>
public static class PlayerExport
{
    public static string Serialize(LoadedPlayerData data, DateTimeOffset exportedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(data);
        var player = data.Player ?? throw new ArgumentException("Player record is required.", nameof(data));

        var races = new JsonArray();
        foreach (var race in data.Races.OrderBy(r => r.RaceKey, StringComparer.OrdinalIgnoreCase))
        {
            races.Add(new JsonObject
            {
                ["race_key"] = race.RaceKey,
                ["xp"] = race.Xp,
                ["level"] = race.Level,
                ["unused"] = race.Unused,
                ["prestige"] = race.Prestige,
                ["prestige_granted"] = race.PrestigeGranted,
                ["prestige_levels"] = race.PrestigeLevels,
                ["mastery_kills"] = race.MasteryKills,
                ["mastery_tier"] = race.MasteryTier,
            });
        }

        var skills = new JsonArray();
        foreach (var skill in data.Skills
                     .OrderBy(s => s.RaceKey, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(s => s.SkillKey, StringComparer.OrdinalIgnoreCase))
        {
            skills.Add(new JsonObject
            {
                ["race_key"] = skill.RaceKey,
                ["skill_key"] = skill.SkillKey,
                ["level"] = skill.Level,
            });
        }

        var root = new JsonObject
        {
            ["exported_at"] = exportedAtUtc.ToUniversalTime()
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["player"] = new JsonObject
            {
                ["steam_id"] = player.SteamId.ToString(CultureInfo.InvariantCulture),
                ["name"] = player.Name,
                ["current_race"] = player.CurrentRace,
                ["last_connect"] = player.LastConnect,
                ["bank_level"] = player.BankLevel,
                ["rested_xp"] = player.RestedXp,
                ["total_level"] = player.TotalLevel,
                ["menu_type"] = player.MenuType,
                ["menu_select_key"] = player.MenuSelectKey,
                ["inspect_ultimate"] = player.InspectUltimate,
                ["ultimate_notifications"] = player.UltimateNotifications,
                ["ultimate_sounds"] = player.UltimateSounds,
                ["skill_sounds"] = player.SkillSounds,
                ["skill_sound_volume"] = player.SkillSoundVolume,
                ["effect_quality"] = player.EffectQuality,
                ["kill_recap_enabled"] = player.KillRecapEnabled,
                ["kill_recap_seconds"] = player.KillRecapSeconds,
                ["shop_auto_buy_enabled"] = player.ShopAutoBuyEnabled,
                ["weekly_hud_enabled"] = player.WeeklyHudEnabled,
                ["hud_preference"] = player.HudPreference,
                ["effects_hud_enabled"] = player.EffectsHudEnabled,
                ["weekly_hud_position"] = player.WeeklyHudPosition,
                ["skill_hud_position"] = player.SkillHudPosition,
                ["item_hud_enabled"] = player.ItemHudEnabled,
                ["spawn_text_enabled"] = player.SpawnTextEnabled,
                ["spectator_info_enabled"] = player.SpectatorInfoEnabled,
                ["favorite_races"] = player.FavoriteRaces,
            },
            ["races"] = races,
            ["skills"] = skills,
        };

        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
