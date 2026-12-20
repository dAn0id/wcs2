namespace WCS2.Core;

/// <summary>
/// Pure in-memory per-round tracker for opt-in dead/spectator round-winner predictions (WCS-94).
/// Accepts at most one locked prediction per human dead player/spectator per round (no edits),
/// pays correct picks once on valid T/CT round wins, and resets on round start, map change,
/// and player disconnect.
/// </summary>
public sealed class PredictionTracker
{
    public const int TeamTerrorist = 2;
    public const int TeamCounterTerrorist = 3;
    public const int MaxPredictionXp = 200;

    private readonly Dictionary<ulong, int> _predictions = new();

    /// <summary>Parses a team token (<c>t</c>/<c>terror</c>/<c>terrorist</c> or <c>ct</c>/<c>counter</c>).</summary>
    public static bool TryParseTeam(string? raw, out int team)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "t":
            case "terror":
            case "terrorist":
            case "terrorists":
                team = TeamTerrorist;
                return true;
            case "ct":
            case "counter":
            case "counter-terrorist":
            case "counterterrorist":
            case "cts":
                team = TeamCounterTerrorist;
                return true;
            default:
                team = 0;
                return false;
        }
    }

    public static string FormatTeamName(int team) => team switch
    {
        TeamTerrorist => "Terrorists",
        TeamCounterTerrorist => "Counter-Terrorists",
        _ => "Unknown"
    };

    /// <summary>
    /// Places a locked prediction for <paramref name="steamId"/>. Returns false if disabled,
    /// invalid team, bot, alive player, or already locked this round (setting <paramref name="existingTeam"/>).
    /// </summary>
    public bool TryPlacePrediction(
        ulong steamId,
        int team,
        bool isBot,
        bool isAlive,
        int predictionXp,
        out int existingTeam)
    {
        existingTeam = 0;
        if (predictionXp <= 0 || isBot || isAlive || steamId == 0)
            return false;
        if (team is not (TeamTerrorist or TeamCounterTerrorist))
            return false;

        if (_predictions.TryGetValue(steamId, out existingTeam))
            return false;

        _predictions[steamId] = team;
        return true;
    }

    public bool TryGetPrediction(ulong steamId, out int team)
        => _predictions.TryGetValue(steamId, out team);

    /// <summary>
    /// Evaluates predictions against <paramref name="winningTeam"/> (2 = T, 3 = CT; draws/other pay nobody)
    /// and immediately clears all predictions so no pick can pay twice.
    /// </summary>
    public IReadOnlyList<ulong> EvaluateRoundEnd(int winningTeam)
    {
        if (_predictions.Count == 0 || winningTeam is not (TeamTerrorist or TeamCounterTerrorist))
        {
            _predictions.Clear();
            return Array.Empty<ulong>();
        }

        var winners = new List<ulong>();
        foreach (var (steamId, pickedTeam) in _predictions)
        {
            if (pickedTeam == winningTeam)
                winners.Add(steamId);
        }

        _predictions.Clear();
        return winners;
    }

    public void RemovePlayer(ulong steamId)
    {
        if (steamId != 0)
            _predictions.Remove(steamId);
    }

    public void Clear() => _predictions.Clear();

    public int Count => _predictions.Count;
}
