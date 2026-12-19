namespace WCS2.Core;

/// <summary>Outcome of recording one kill in <see cref="NemesisTracker"/>.</summary>
public enum NemesisKillResult
{
    /// <summary>Ordinary kill; no nemesis state changed in a player-visible way.</summary>
    None,

    /// <summary>
    /// The attacker has now killed the victim <c>threshold</c> times in a row, so the
    /// attacker becomes the victim's nemesis (announced once, when the streak reaches
    /// the threshold — further kills in the same streak do not re-announce).
    /// </summary>
    NemesisMarked,

    /// <summary>
    /// The attacker killed their nemesis (the victim had a streak of at least
    /// <c>threshold</c> kills against the attacker). Both directions of the pair are
    /// reset and the revenge kill itself does not start a new streak.
    /// </summary>
    Revenge
}

/// <summary>
/// In-memory per-pair kill-streak tracker for the nemesis bounty (WCS-53).
/// Pure helper keyed by SteamID pairs: the caller decides which kills count
/// (human-vs-human only, no team/suicide kills — see
/// <see cref="ProgressionService.AwardKillXp"/>). State is deliberately not
/// persisted; it resets on map change and when either player disconnects.
/// </summary>
public sealed class NemesisTracker
{
    // (attacker, victim) -> consecutive kills of victim by attacker without
    // victim killing attacker in between.
    private readonly Dictionary<(ulong Attacker, ulong Victim), int> _streaks = new();

    /// <summary>
    /// Records <paramref name="attackerId"/> killing <paramref name="victimId"/>.
    /// A threshold &lt;= 0 disables the feature entirely: nothing is tracked and
    /// every kill returns <see cref="NemesisKillResult.None"/>.
    /// </summary>
    public NemesisKillResult RecordKill(ulong attackerId, ulong victimId, int threshold)
    {
        if (threshold <= 0 || attackerId == 0 || victimId == 0 || attackerId == victimId)
            return NemesisKillResult.None;

        // Revenge: the victim had built a nemesis streak against the attacker.
        if (_streaks.TryGetValue((victimId, attackerId), out int againstAttacker)
            && againstAttacker >= threshold)
        {
            _streaks.Remove((victimId, attackerId));
            _streaks.Remove((attackerId, victimId));
            return NemesisKillResult.Revenge;
        }

        // Killing your tormentor before the threshold breaks their streak:
        // a nemesis needs threshold kills in a row without dying to the victim.
        _streaks.Remove((victimId, attackerId));

        int streak = _streaks.TryGetValue((attackerId, victimId), out int current) ? current + 1 : 1;
        _streaks[(attackerId, victimId)] = streak;
        return streak == threshold ? NemesisKillResult.NemesisMarked : NemesisKillResult.None;
    }

    /// <summary>Current streak of <paramref name="attackerId"/> against <paramref name="victimId"/> (0 if none).</summary>
    public int GetStreak(ulong attackerId, ulong victimId)
        => _streaks.TryGetValue((attackerId, victimId), out int streak) ? streak : 0;

    /// <summary>Drops every streak involving <paramref name="playerId"/> (disconnect).</summary>
    public void RemovePlayer(ulong playerId)
    {
        if (_streaks.Count == 0) return;
        var keys = _streaks.Keys.Where(k => k.Attacker == playerId || k.Victim == playerId).ToList();
        foreach (var key in keys)
            _streaks.Remove(key);
    }

    /// <summary>Drops all streaks (map change).</summary>
    public void Clear() => _streaks.Clear();
}
