namespace WCS2.Core;

/// <summary>Outcome of processing one death/kill event in <see cref="MostWantedTracker"/>.</summary>
public readonly record struct MostWantedKillOutcome(
    bool BountyClaimed,
    int VictimStreakBeforeDeath,
    bool AttackerBecameMostWanted,
    int AttackerNewStreak)
{
    public static readonly MostWantedKillOutcome None = new(false, 0, false, 0);
}

/// <summary>
/// In-memory per-player map kill-streak tracker for the opt-in Most-Wanted bounty (WCS-81).
/// Tracks consecutive human-vs-human kills without dying; resets on death, disconnect, and
/// map change. Bots, suicides, world deaths, and team kills never build streaks or claim bounties.
/// </summary>
public sealed class MostWantedTracker
{
    private readonly Dictionary<ulong, int> _streaks = new();

    /// <summary>
    /// Processes a player death event.
    /// When <paramref name="threshold"/> &lt;= 0, the feature is disabled: nothing is tracked
    /// and <see cref="MostWantedKillOutcome.None"/> is returned.
    /// </summary>
    public MostWantedKillOutcome RecordKillEvent(
        ulong attackerId,
        ulong victimId,
        bool attackerIsBot,
        bool victimIsBot,
        bool isTeamKill,
        int threshold)
    {
        if (threshold <= 0)
            return MostWantedKillOutcome.None;

        // Any death of a tracked human (including suicide, world death, bot kill, or TK) resets their streak.
        int victimPrevStreak = 0;
        if (victimId != 0 && !victimIsBot && _streaks.Remove(victimId, out int prev))
            victimPrevStreak = prev;

        bool validHumanEnemyKill =
            !attackerIsBot
            && !victimIsBot
            && !isTeamKill
            && attackerId != 0
            && victimId != 0
            && attackerId != victimId;

        if (!validHumanEnemyKill)
            return new MostWantedKillOutcome(false, victimPrevStreak, false, 0);

        bool bountyClaimed = victimPrevStreak >= threshold;

        int newStreak = _streaks.TryGetValue(attackerId, out int current) ? current + 1 : 1;
        _streaks[attackerId] = newStreak;

        // Announce strictly once when the attacker first reaches the threshold on this streak.
        bool attackerBecameMostWanted = newStreak == threshold;

        return new MostWantedKillOutcome(bountyClaimed, victimPrevStreak, attackerBecameMostWanted, newStreak);
    }

    /// <summary>Current unbroken human kill streak for <paramref name="playerId"/> (0 if none).</summary>
    public int GetStreak(ulong playerId)
        => _streaks.TryGetValue(playerId, out int streak) ? streak : 0;

    /// <summary>Returns true when <paramref name="playerId"/> currently holds an active bounty.</summary>
    public bool IsMostWanted(ulong playerId, int threshold)
        => threshold > 0 && GetStreak(playerId) >= threshold;

    /// <summary>Drops streak state for a disconnecting or forgotten player.</summary>
    public void RemovePlayer(ulong playerId)
    {
        if (playerId != 0)
            _streaks.Remove(playerId);
    }

    /// <summary>Drops all streaks (map change).</summary>
    public void Clear() => _streaks.Clear();
}
