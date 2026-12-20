using System.Globalization;
using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure parsing and point-balance logic for the <c>wcs_set_level</c> console
/// command (WCS-78), kept free of engine types for unit tests. Syntax:
/// <c>wcs_set_level &lt;name|steamid64&gt; &lt;level&gt;</c> — the level is the
/// last argument, everything before it is the target query, so player names
/// containing spaces work unquoted (same shape as <see cref="AdminGrantCommand"/>).
/// Target resolution itself reuses <see cref="PlayerInfo.TryParseSteamId64"/>
/// and <see cref="PlayerInfo.MatchNameIndices"/> in the plugin handler.
/// </summary>
public static class AdminSetLevelCommand
{
    /// <summary>Parser upper bound (typo guard); the race cap clamps further.</summary>
    public const int MaxRequestedLevel = 10_000;

    /// <summary>
    /// Parses command arguments (without the command name) into target query and
    /// requested level. The level must be a plain integer within
    /// <c>0..MaxRequestedLevel</c>; signs, decimals and overflow are rejected.
    /// Clamping to the active race's cap happens in <see cref="ClampLevel"/>.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args, out string query, out int level, out string error)
    {
        query = string.Empty;
        level = 0;
        error = string.Empty;

        if (args.Count < 2)
        {
            error = "Usage: wcs_set_level <name|steamid64> <level>";
            return false;
        }

        string rawLevel = (args[^1] ?? string.Empty).Trim();
        if (!int.TryParse(rawLevel, NumberStyles.None, CultureInfo.InvariantCulture, out level)
            || level < 0 || level > MaxRequestedLevel)
        {
            error = $"Invalid level '{rawLevel}': expected an integer between 0 and {MaxRequestedLevel}. " +
                    "Usage: wcs_set_level <name|steamid64> <level>";
            level = 0;
            return false;
        }

        query = string.Join(" ", args.Take(args.Count - 1)).Trim().Trim('"', '\'');
        if (query.Length == 0)
        {
            error = "Usage: wcs_set_level <name|steamid64> <level>";
            level = 0;
            return false;
        }

        return true;
    }

    /// <summary>Clamps a requested level to <c>[0, raceMaxLevel]</c>.</summary>
    public static int ClampLevel(int requestedLevel, int raceMaxLevel)
        => Math.Clamp(requestedLevel, 0, Math.Max(0, raceMaxLevel));

    /// <summary>
    /// Sets <paramref name="progress"/> to <paramref name="newLevel"/> (already
    /// clamped), zeroes XP and restores the exact point balance
    /// <c>Unused + sum(Skills) == Level</c>. Prestige is untouched.
    /// When lowering below the invested points, removal is deterministic:
    /// first every skill whose <see cref="SkillDefinition.RequiredLevel"/> is
    /// above the new level (it could not be re-bought there), then points from
    /// the last-defined skill backwards (ultimates/high tiers first), draining
    /// each skill before moving to the previous one. Skill keys not present in
    /// <paramref name="raceSkills"/> (stale entries) are removed first, in
    /// ordinal key order. Returns the number of skill points removed.
    /// </summary>
    public static int ApplyToProgress(
        RaceProgress progress, IReadOnlyList<SkillDefinition> raceSkills, int newLevel)
    {
        newLevel = Math.Max(0, newLevel);
        int removed = 0;

        var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var skill in raceSkills)
        {
            if (skill != null && !string.IsNullOrWhiteSpace(skill.Key))
                knownKeys.Add(skill.Key);
        }

        // 1) Stale keys and skills gated above the new level lose all points.
        foreach (string key in progress.Skills.Keys
                     .Where(k => !knownKeys.Contains(k))
                     .OrderBy(k => k, StringComparer.Ordinal)
                     .ToList())
        {
            removed += Math.Max(0, progress.Skills[key]);
            progress.Skills.Remove(key);
        }

        for (int i = raceSkills.Count - 1; i >= 0; i--)
        {
            var skill = raceSkills[i];
            if (skill == null || skill.RequiredLevel <= newLevel)
                continue;
            if (progress.Skills.TryGetValue(skill.Key, out int invested) && invested > 0)
            {
                removed += invested;
                progress.Skills.Remove(skill.Key);
            }
        }

        // 2) Still over budget: drain last-defined skills first.
        int spent = progress.Skills.Values.Sum(v => Math.Max(0, v));
        for (int i = raceSkills.Count - 1; i >= 0 && spent > newLevel; i--)
        {
            var skill = raceSkills[i];
            if (skill == null || !progress.Skills.TryGetValue(skill.Key, out int invested) || invested <= 0)
                continue;

            int take = Math.Min(invested, spent - newLevel);
            removed += take;
            spent -= take;
            if (take >= invested)
                progress.Skills.Remove(skill.Key);
            else
                progress.Skills[skill.Key] = invested - take;
        }

        progress.Level = newLevel;
        progress.Xp = 0;
        progress.Unused = newLevel - progress.Skills.Values.Sum(v => Math.Max(0, v));
        return removed;
    }
}
