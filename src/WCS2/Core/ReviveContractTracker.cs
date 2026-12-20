namespace WCS2.Core;

/// <summary>
/// Pure in-memory per-round tracker for opt-in teammate revive support contracts (WCS-88).
/// A human reviver earns a capped XP reward at round end (at most once per round) only if
/// a human teammate they revived survives to round end on the same team. Bots, self-revives,
/// deaths, disconnects, and team changes never qualify; state resets every round and map change.
/// </summary>
public sealed class ReviveContractTracker
{
    public const int MaxContractXp = 100;

    // reviver SteamID -> set of revived human teammate SteamIDs still alive in this round.
    private readonly Dictionary<ulong, HashSet<ulong>> _activeByReviver = new();

    /// <summary>
    /// Records a teammate revive event. Ignored when <paramref name="contractXp"/> &lt;= 0,
    /// when either player is a bot, or on self-revive.
    /// </summary>
    public bool RecordRevive(
        ulong reviverId,
        ulong revivedId,
        bool reviverIsBot,
        bool revivedIsBot,
        int contractXp)
    {
        if (contractXp <= 0
            || reviverIsBot
            || revivedIsBot
            || reviverId == 0
            || revivedId == 0
            || reviverId == revivedId)
        {
            return false;
        }

        if (!_activeByReviver.TryGetValue(reviverId, out var revivedSet))
        {
            revivedSet = new HashSet<ulong>();
            _activeByReviver[reviverId] = revivedSet;
        }
        return revivedSet.Add(revivedId);
    }

    /// <summary>
    /// Marks <paramref name="playerId"/> as dead for the current round, cancelling any pending
    /// survival contract where they were the revived teammate.
    /// </summary>
    public void OnPlayerDeath(ulong playerId)
    {
        if (playerId == 0 || _activeByReviver.Count == 0)
            return;

        RemoveRevivedFromAll(playerId);
    }

    /// <summary>
    /// Removes <paramref name="playerId"/> on disconnect or team change, cancelling both
    /// contracts where they were the revived teammate and contracts where they were the reviver.
    /// </summary>
    public void OnPlayerDisconnectOrTeamChange(ulong playerId)
    {
        if (playerId == 0 || _activeByReviver.Count == 0)
            return;

        _activeByReviver.Remove(playerId);
        RemoveRevivedFromAll(playerId);
    }

    /// <summary>
    /// Evaluates pending contracts at round end and immediately clears round state so each
    /// eligible reviver is returned at most once per round.
    /// </summary>
    public IReadOnlyList<ulong> EvaluateRoundEnd(
        IReadOnlySet<ulong> survivingHumanIds,
        IReadOnlyDictionary<ulong, int>? teamBySteamId = null)
    {
        if (_activeByReviver.Count == 0 || survivingHumanIds == null || survivingHumanIds.Count == 0)
        {
            _activeByReviver.Clear();
            return Array.Empty<ulong>();
        }

        var winners = new List<ulong>();
        foreach (var (reviverId, revivedSet) in _activeByReviver)
        {
            int reviverTeam = 0;
            bool checkTeam = teamBySteamId != null;
            if (checkTeam && !teamBySteamId!.TryGetValue(reviverId, out reviverTeam))
                continue;

            bool hasSurvivingTeammate = false;
            foreach (ulong revivedId in revivedSet)
            {
                if (!survivingHumanIds.Contains(revivedId))
                    continue;
                if (checkTeam && (!teamBySteamId!.TryGetValue(revivedId, out int revivedTeam) || revivedTeam != reviverTeam))
                    continue;
                hasSurvivingTeammate = true;
                break;
            }

            if (hasSurvivingTeammate)
                winners.Add(reviverId);
        }

        _activeByReviver.Clear();
        return winners;
    }

    /// <summary>Clears all pending contracts (round start, warmup, or map change).</summary>
    public void Clear() => _activeByReviver.Clear();

    public int ActiveReviverCount => _activeByReviver.Count;

    private void RemoveRevivedFromAll(ulong revivedId)
    {
        List<ulong>? emptyRevivers = null;
        foreach (var (reviverId, revivedSet) in _activeByReviver)
        {
            if (revivedSet.Remove(revivedId) && revivedSet.Count == 0)
            {
                emptyRevivers ??= new List<ulong>();
                emptyRevivers.Add(reviverId);
            }
        }

        if (emptyRevivers != null)
        {
            foreach (ulong key in emptyRevivers)
                _activeByReviver.Remove(key);
        }
    }
}
