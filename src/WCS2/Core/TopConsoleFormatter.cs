using WCS2.Data;

namespace WCS2.Core;

/// <summary>
/// Pure argument parser and console formatter for <c>wcs_top</c> (WCS-87), the
/// console/RCON counterpart of <c>!wcstop [race]</c>. Deliberately prints no
/// SteamID64: rank, name and level/prestige are enough for support and events,
/// and <c>wcs_playerinfo</c> remains the place for identity lookups.
/// </summary>
public static class TopConsoleFormatter
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 50;

    /// <summary>
    /// Parses <c>wcs_top</c> arguments: none (global top 10), a bare limit
    /// (<c>wcs_top 20</c>), a race query (<c>wcs_top undead_scourge</c>, display
    /// names with spaces work too), or race query plus trailing limit
    /// (<c>wcs_top undead scourge 5</c>). Limits are clamped to [1, 50].
    /// </summary>
    public static (string? RaceQuery, int Limit) ParseArgs(IReadOnlyList<string>? args)
    {
        var tokens = (args ?? Array.Empty<string>())
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(a => a.Trim())
            .ToList();

        if (tokens.Count == 0)
            return (null, DefaultLimit);

        if (tokens.Count == 1 && int.TryParse(tokens[0], out int bareLimit))
            return (null, ClampLimit(bareLimit));

        if (tokens.Count > 1 && int.TryParse(tokens[^1], out int trailingLimit))
            return (string.Join(" ", tokens.Take(tokens.Count - 1)), ClampLimit(trailingLimit));

        return (string.Join(" ", tokens), DefaultLimit);
    }

    public static int ClampLimit(int limit) => Math.Clamp(limit, 1, MaxLimit);

    public static IReadOnlyList<string> FormatGlobalLines(
        IReadOnlyList<TopPlayerEntry>? entries,
        Func<string, string?>? raceNameResolver = null)
    {
        var list = entries ?? Array.Empty<TopPlayerEntry>();
        if (list.Count == 0)
            return ["[WCS2] No ranked players recorded yet."];

        var lines = new List<string>(1 + list.Count)
        {
            $"[WCS2] Top {list.Count} players (global):"
        };
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            string raceName = raceNameResolver?.Invoke(e.CurrentRace) ?? e.CurrentRace;
            string prestige = e.TotalPrestige > 0 ? $" prestige={e.TotalPrestige}" : string.Empty;
            lines.Add($"[WCS2]   #{i + 1} {e.Name} | total_level={e.TotalLevel}{prestige} | race={raceName}");
        }
        return lines;
    }

    public static IReadOnlyList<string> FormatRaceLines(
        IReadOnlyList<RaceTopPlayerEntry>? entries,
        string raceName)
    {
        var list = entries ?? Array.Empty<RaceTopPlayerEntry>();
        if (list.Count == 0)
            return [$"[WCS2] No ranked players recorded for {raceName} yet."];

        var lines = new List<string>(1 + list.Count)
        {
            $"[WCS2] Top {list.Count} players ({raceName}):"
        };
        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            string prestige = e.Prestige > 0 ? $" prestige={e.Prestige}" : string.Empty;
            lines.Add($"[WCS2]   #{i + 1} {e.Name} | level={e.Level}{prestige} | xp={e.Xp}");
        }
        return lines;
    }
}
