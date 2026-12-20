namespace WCS2.Core;

/// <summary>
/// Pure helper for the opt-in team race-diversity bonus (WCS-96). Counts the
/// distinct spawn races of human players per team (bots and disabled races
/// never count) and reports which players qualify once their team reaches
/// the configured diversity threshold. Spawn races (first spawn of the
/// round) are used instead of the race at round end so late race-hopping
/// cannot farm the threshold.
/// </summary>
public static class TeamDiversityBonusHelper
{
    public const int TeamTerrorist = 2;
    public const int TeamCounterTerrorist = 3;
    public const int MaxBonusXp = 200;
    public const int MinRacesFloor = 2;
    public const int MinRacesCap = 10;

    /// <summary>One player's spawn-race record for the current round.</summary>
    public readonly record struct Entry(ulong SteamId, int Team, string? RaceKey, bool IsBot, bool RaceEnabled);

    public static int ClampBonusXp(int xp) => Math.Clamp(xp, 0, MaxBonusXp);

    public static int ClampMinRaces(int minRaces) => Math.Clamp(minRaces, MinRacesFloor, MinRacesCap);

    /// <summary>
    /// Returns the SteamIds that earn the bonus (human players whose team
    /// fielded at least <paramref name="minRaces"/> distinct enabled spawn
    /// races) plus the distinct-race count per qualifying team for chat
    /// feedback. Each player appears at most once even with duplicate entries.
    /// </summary>
    public static (IReadOnlyList<ulong> EligibleSteamIds, IReadOnlyDictionary<int, int> DistinctRacesByTeam)
        Evaluate(IEnumerable<Entry> entries, int minRaces)
    {
        int threshold = ClampMinRaces(minRaces);
        var racesByTeam = new Dictionary<int, HashSet<string>>();
        var playersByTeam = new Dictionary<int, HashSet<ulong>>();

        foreach (var entry in entries)
        {
            if (entry.IsBot || !entry.RaceEnabled || entry.SteamId == 0)
                continue;
            if (entry.Team is not (TeamTerrorist or TeamCounterTerrorist))
                continue;
            string raceKey = (entry.RaceKey ?? string.Empty).Trim();
            if (raceKey.Length == 0)
                continue;

            if (!racesByTeam.TryGetValue(entry.Team, out var races))
                racesByTeam[entry.Team] = races = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            races.Add(raceKey);

            if (!playersByTeam.TryGetValue(entry.Team, out var players))
                playersByTeam[entry.Team] = players = new HashSet<ulong>();
            players.Add(entry.SteamId);
        }

        var eligible = new List<ulong>();
        var distinctByTeam = new Dictionary<int, int>();
        foreach (var (team, races) in racesByTeam)
        {
            if (races.Count < threshold)
                continue;
            distinctByTeam[team] = races.Count;
            eligible.AddRange(playersByTeam[team]);
        }

        return (eligible, distinctByTeam);
    }
}
