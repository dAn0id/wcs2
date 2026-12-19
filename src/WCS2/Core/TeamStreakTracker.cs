namespace WCS2.Core;

/// <summary>
/// Pure in-memory tracker for consecutive round losses per team (T=2, CT=3) used by the
/// opt-in comeback XP bonus (WCS-65). Resets on map change, draws, and warmup, and is
/// disabled in FFA mode where team loss streaks do not exist.
/// </summary>
public sealed class TeamStreakTracker
{
    public const int TeamTerrorist = 2;
    public const int TeamCounterTerrorist = 3;

    private int _tLosses;
    private int _ctLosses;

    public int GetLossStreak(int team) => team switch
    {
        TeamTerrorist => _tLosses,
        TeamCounterTerrorist => _ctLosses,
        _ => 0
    };

    public void Reset()
    {
        _tLosses = 0;
        _ctLosses = 0;
    }

    /// <summary>
    /// Records one round outcome and returns <c>true</c> if the losing team's consecutive
    /// loss streak has reached or exceeded <paramref name="threshold"/>.
    /// </summary>
    public bool RecordRoundResult(
        int winnerTeam,
        int threshold,
        bool ffaEnabled,
        bool isWarmup,
        out int losingTeam,
        out int losingStreak)
    {
        losingTeam = 0;
        losingStreak = 0;

        if (ffaEnabled)
            return false;

        if (isWarmup)
        {
            Reset();
            return false;
        }

        if (winnerTeam == TeamTerrorist)
        {
            _tLosses = 0;
            _ctLosses++;
            losingTeam = TeamCounterTerrorist;
            losingStreak = _ctLosses;
        }
        else if (winnerTeam == TeamCounterTerrorist)
        {
            _ctLosses = 0;
            _tLosses++;
            losingTeam = TeamTerrorist;
            losingStreak = _tLosses;
        }
        else
        {
            // Draw / no winning team resets both streaks cleanly
            Reset();
            return false;
        }

        return threshold >= 2 && losingStreak >= threshold;
    }
}
