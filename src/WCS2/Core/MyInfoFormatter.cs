using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure chat formatter for <c>!myinfo &lt;race&gt;</c> (WCS-76): renders the player's
/// own stored progress on an arbitrary race in the same layout as the no-argument
/// <c>!myinfo</c> / <c>!showskills</c> output. A null or level-0 progress (race not
/// played yet, see <see cref="PlayerSession.GetOrPeekRaceProgress"/>) renders as
/// Lv. 0 with no invested skills.
/// </summary>
public static class MyInfoFormatter
{
    public static IReadOnlyList<string> FormatLines(
        RaceDefinition race,
        RaceProgress? progress,
        int requiredXp,
        int totalLevel)
    {
        int level = Math.Max(0, progress?.Level ?? 0);
        int xp = Math.Max(0, progress?.Xp ?? 0);
        int unused = Math.Max(0, progress?.Unused ?? 0);
        int prestige = Math.Max(0, progress?.DisplayPrestige ?? 0);

        string maxLvlSuffix = race.MaxLevel > 0 ? $"/{race.MaxLevel}" : string.Empty;
        string prestigeTag = prestige > 0 ? $" ★{prestige}" : string.Empty;

        var lines = new List<string>(1 + (race.Skills?.Count ?? 0))
        {
            $"{ChatColors.Gold}{race.Name}{prestigeTag}{ChatColors.Default} | Lvl {ChatColors.Green}{level}{maxLvlSuffix}{ChatColors.Default} | XP: {xp}/{Math.Max(0, requiredXp)} | Unused: {unused} | Total Lvl: {Math.Max(0, totalLevel)}"
        };

        if (progress != null)
            lines[0] += $" | Prestige: {progress.Prestige} earned, {progress.PrestigeGranted} granted";

        foreach (var sk in race.Skills ?? [])
        {
            int lvl = progress != null && progress.Skills.TryGetValue(sk.Key, out int invested)
                ? Math.Max(0, invested)
                : 0;
            lines.Add($"  - {ChatColors.Green}{sk.Name}{ChatColors.Default}: {lvl}/{sk.MaxLevel}");
        }

        return lines;
    }
}
