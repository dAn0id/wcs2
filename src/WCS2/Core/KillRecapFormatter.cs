using System.Net;
using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

/// <summary>
/// Pure formatting for the kill-recap toast and the consolidated spawn
/// summary. WcsPlugin gathers the death-tick/spawn snapshot (attacker name,
/// race, level, HP, active skills/items); everything user-visible is built
/// here, with attacker-controlled strings (player/race/weapon names)
/// HTML-encoded for the center-HTML toast.
/// </summary>
public static class KillRecapFormatter
{
    /// <summary>
    /// Formats the optional WCS skill damage share line for the Kill Recap
    /// HTML toast. Returns an empty string when no skill damage (&lt; 1) was
    /// recorded so non-skill deaths stay unchanged.
    /// </summary>
    public static string BuildSkillLine(float wcsSkillDamage, float totalDamage, string? lastSkillSource)
    {
        if (!float.IsFinite(wcsSkillDamage) || wcsSkillDamage < 1f)
            return string.Empty;

        int dmg = (int)MathF.Round(wcsSkillDamage);
        string sharePart = string.Empty;
        if (float.IsFinite(totalDamage) && totalDamage >= 1f)
        {
            float effectiveTotal = MathF.Max(totalDamage, wcsSkillDamage);
            int pct = Math.Clamp((int)MathF.Round(wcsSkillDamage / effectiveTotal * 100f), 1, 100);
            sharePart = $" ({pct}%)";
        }

        string cleanSource = (lastSkillSource ?? string.Empty).Trim();
        if (cleanSource.Equals("wcs_skill", StringComparison.OrdinalIgnoreCase))
            cleanSource = string.Empty;
        string sourcePart = !string.IsNullOrEmpty(cleanSource)
            ? $" — {WebUtility.HtmlEncode(cleanSource)}"
            : string.Empty;

        return $"<br><font color='#7dd3fc'>WCS Skill Damage: +{dmg}{sharePart}{sourcePart}</font>";
    }

    /// <summary>
    /// Builds the Kill Recap toast HTML from the death-tick snapshot (the
    /// attacker may die or disconnect before the deferred toast is shown, so
    /// nothing is read live later). Weapon names lose their weapon_ prefix;
    /// a missing attacker name renders as Unknown.
    /// </summary>
    public static string BuildHtml(
        string? attackerName,
        string? rawWeapon,
        bool isHeadshot,
        string raceName,
        int attackerLevel,
        int attackerPrestige,
        int attackerHp,
        float wcsBonusDamage,
        float totalDamage,
        string? lastSkillSource)
    {
        string cleanWeapon = (rawWeapon ?? string.Empty).Trim();
        if (cleanWeapon.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase))
            cleanWeapon = cleanWeapon[7..];

        string encodedAttacker = WebUtility.HtmlEncode(
            string.IsNullOrWhiteSpace(attackerName) ? "Unknown" : attackerName);
        string encodedWeapon = WebUtility.HtmlEncode(cleanWeapon);
        string encodedRace = WebUtility.HtmlEncode(raceName);

        string hsTag = isHeadshot ? " <font color='#ff9f43'>[HS]</font>" : string.Empty;
        string weaponPart = !string.IsNullOrEmpty(encodedWeapon)
            ? $" <font color='#cbd5e1'>({encodedWeapon})</font>{hsTag}"
            : hsTag;
        string prestigePart = attackerPrestige > 0 ? $" ★{attackerPrestige}" : string.Empty;
        string wcsLine = BuildSkillLine(wcsBonusDamage, totalDamage, lastSkillSource);

        return
            $"<font color='#ff6b6b'><b>KILLED BY</b></font> <font color='#ffffff'><b>{encodedAttacker}</b></font>{weaponPart}" +
            $"<br><font color='#ffd166'>{encodedRace} Lv.{attackerLevel}{prestigePart}</font> <font color='#94a3b8'>|</font> <font color='#a3e635'>HP: {attackerHp}</font>" +
            wcsLine;
    }

    /// <summary>Whether a spawn summary is worth scheduling at all.</summary>
    public static bool ShouldScheduleSpawnSummary(
        bool isBot, bool isValid, int activeSkillCount, int activeItemCount, bool isFeaturedRace)
        => !isBot && isValid
           && (activeSkillCount > 0 || activeItemCount > 0 || isFeaturedRace);

    /// <summary>
    /// The items line is suppressed when the Panorama item HUD already shows
    /// the items (HUD enabled globally and per-player, HUD healthy, race has
    /// skills to render); otherwise chat is the only place they appear.
    /// </summary>
    public static bool ShouldShowSpawnSummaryItems(
        int activeItemCount,
        bool itemHudEnabled, bool sessionItemHudEnabled,
        bool hudFailed, bool hudReady, int raceSkillCount)
        => activeItemCount > 0
           && !(itemHudEnabled && sessionItemHudEnabled && !hudFailed && hudReady && raceSkillCount > 0);

    /// <summary>
    /// Consolidated spawn summary chat lines (featured note, skills, items),
    /// in display order; empty sections produce no line.
    /// </summary>
    public static List<string> BuildSpawnSummaryLines(
        string? featuredNote,
        IReadOnlyList<string> activeSkills,
        IReadOnlyList<string> activeItems,
        bool showItems)
    {
        var lines = new List<string>();
        if (featuredNote != null)
            lines.Add($"{ChatColors.Gold}{featuredNote}");
        if (activeSkills.Count > 0)
            lines.Add($"{ChatColors.White}Skills:{ChatColors.Default} {string.Join(", ", activeSkills)}");
        if (showItems && activeItems.Count > 0)
            lines.Add($"{ChatColors.White}Items:{ChatColors.Default} {string.Join(", ", activeItems)}");
        return lines;
    }
}
