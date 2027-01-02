using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills;

namespace WCS2.Core;

/// <summary>
/// Stateful per-map/per-round tracking that used to live as loose dictionaries
/// and counters inside WcsPlugin (skill-HUD preview, spectator info, decoy
/// dedup, fireball throws, poison smokes, trace-probe series). WcsPlugin
/// still gathers native entity state and applies effects; the state
/// transitions (expiry, dedup, pruning, generation guards) live here so a
/// stale entry can never silently leak across rounds, maps or reconnects.
/// </summary>
public sealed class SkillPreviewTracker
{
    /// <summary>How long a css_skillpreview / css_orcpreview demo bar stays up.</summary>
    public const float PreviewSeconds = 15f;

    private readonly Dictionary<int, (string Key, float End)> _demoBySlot = new();

    public int Requests { get; private set; }
    public int Frames { get; private set; }

    /// <summary>Starts (or replaces) the preview for a slot; counts the request.</summary>
    public void Start(int slot, string raceKey, float now)
    {
        Requests++;
        _demoBySlot[slot] = (raceKey, now + PreviewSeconds);
    }

    /// <summary>
    /// The preview race key for a slot while it is still running. Expired
    /// entries report false but are kept (the historical handler only ever
    /// replaced/forgot them, never pruned on read).
    /// </summary>
    public bool TryGetActive(int slot, float now, out string raceKey, out float end)
    {
        if (_demoBySlot.TryGetValue(slot, out var demo) && demo.End > now)
        {
            raceKey = demo.Key;
            end = demo.End;
            return true;
        }
        raceKey = string.Empty;
        end = 0f;
        return false;
    }

    public void RecordFrame() => Frames++;

    public void Forget(int slot) => _demoBySlot.Remove(slot);

    /// <summary>Map-end reset: previews drop, request/frame counters keep running.</summary>
    public void Clear() => _demoBySlot.Clear();
}

/// <summary>
/// WCS-33 spectator-info throttle and last-shown signature cache. The check
/// runs on every tick but only proceeds every <see cref="CheckEveryTicks"/>
/// ticks; a signature is only recorded once actually shown, so an open menu
/// defers the info instead of eating it.
/// </summary>
public sealed class SpectatorInfoTracker
{
    public const int CheckEveryTicks = 32;

    private readonly Dictionary<int, string> _lastSignatureBySlot = new();
    private int _tick;

    /// <summary>Advances the throttle; true on the tick a check should run.</summary>
    public bool Tick()
    {
        if (++_tick < CheckEveryTicks) return false;
        _tick = 0;
        return true;
    }

    public void Clear(int slot) => _lastSignatureBySlot.Remove(slot);

    /// <summary>
    /// Records the signature about to be shown. Returns false (and changes
    /// nothing) when the same signature was already shown to this slot.
    /// </summary>
    public bool TryRecordShown(int slot, string signature)
    {
        if (_lastSignatureBySlot.TryGetValue(slot, out string? last) && last == signature)
            return false;
        _lastSignatureBySlot[slot] = signature;
        return true;
    }
}

/// <summary>
/// Decoy-teleport dedup: EventDecoyStarted and EventDecoyDetonate can both
/// fire for one decoy, but only the configured trigger may claim it, and
/// only once per handle (index plus serial). A trigger-mode mismatch does not claim, so
/// the later correct event can still teleport.
/// </summary>
public sealed class DecoyTeleportTracker
{
    private readonly HashSet<uint> _claimedHandles = new();

    public bool TryClaim(uint handle, bool configOnDetonate, bool isDetonate)
    {
        if (configOnDetonate != isDetonate) return false;
        if (handle is 0 or uint.MaxValue) return false;
        return _claimedHandles.Add(handle);
    }

    public void Clear() => _claimedHandles.Clear();
}

/// <summary>One tracked explosive-molotov throw; the entity is resolved a frame later.</summary>
public sealed class TrackedFireballThrow<TEntity> where TEntity : class
{
    public uint HandleRaw;
    public bool IsExcluded;
    public float ThrownAt;
    public TEntity? Entity;
}

/// <summary>
/// Per-slot fireball throw correlation plus the set of projectile handles
/// already claimed by a throw. Pruning/matching rules themselves are
/// <see cref="FireballLogic"/>; this owns the mutable collections and the
/// removal bookkeeping (descending indices, expired + matched together).
/// </summary>
public sealed class FireballThrowTracker<TEntity> where TEntity : class
{
    private readonly Dictionary<int, List<TrackedFireballThrow<TEntity>>> _throwsBySlot = new();
    private readonly HashSet<uint> _processedHandles = new();

    /// <summary>
    /// Tracks a new throw for a slot, first pruning smoke-extinguished /
    /// expired earlier throws so they never desync later correlation.
    /// </summary>
    public TrackedFireballThrow<TEntity> BeginThrow(
        int slot, bool isExcluded, float now,
        Func<TrackedFireballThrow<TEntity>, FireballThrowSnapshot> snapshot)
    {
        if (!_throwsBySlot.TryGetValue(slot, out var throws))
        {
            throws = new List<TrackedFireballThrow<TEntity>>(4);
            _throwsBySlot[slot] = throws;
        }
        else
        {
            var prune = FireballLogic.IndicesToPruneOnThrow(throws.Select(snapshot).ToList(), now);
            for (int i = prune.Count - 1; i >= 0; i--)
                throws.RemoveAt(prune[i]);
        }

        var tracked = new TrackedFireballThrow<TEntity>
        {
            IsExcluded = isExcluded,
            ThrownAt = now,
        };
        throws.Add(tracked);
        return tracked;
    }

    public bool IsProcessed(uint handleRaw) => _processedHandles.Contains(handleRaw);

    public IReadOnlySet<uint> ProcessedHandles => _processedHandles;

    /// <summary>Claims a resolved projectile for a tracked throw.</summary>
    public void ClaimProjectile(TrackedFireballThrow<TEntity> tracked, uint handleRaw, TEntity entity)
    {
        _processedHandles.Add(handleRaw);
        tracked.HandleRaw = handleRaw;
        tracked.Entity = entity;
    }

    /// <summary>
    /// Matches a detonation back to its throw, dropping expired throws and
    /// the matched one. Returns whether the matched throw was excluded
    /// (false when nothing was tracked for the slot).
    /// </summary>
    public bool MatchDetonation(
        int slot, float now, Vector3 detonation,
        Func<TrackedFireballThrow<TEntity>, FireballThrowSnapshot> snapshot)
    {
        if (!_throwsBySlot.TryGetValue(slot, out var throws) || throws.Count == 0)
            return false;

        var match = FireballLogic.MatchDetonation(throws.Select(snapshot).ToList(), now, detonation);
        var remove = match.ExpiredIndices
            .Concat(match.Index >= 0 ? [match.Index] : Array.Empty<int>())
            .OrderByDescending(i => i);
        foreach (int i in remove)
            throws.RemoveAt(i);
        return match.IsExcluded;
    }

    public void RemoveSlot(int slot) => _throwsBySlot.Remove(slot);

    /// <summary>Round/map reset: throws and claimed handles both drop.</summary>
    public void Clear()
    {
        _processedHandles.Clear();
        _throwsBySlot.Clear();
    }
}

/// <summary>Thrown poison smoke awaiting detonation, with its owner's identity snapshot.</summary>
public readonly record struct PendingPoisonSmoke(
    int OwnerSlot,
    ulong OwnerSteamId,
    bool OwnerIsBot,
    CsTeam OwnerTeam,
    PoisonSmokeConfig Config,
    float ThrownAt);

/// <summary>
/// Pending poison smokes (by projectile entity index) and active cloud
/// timers (by detonation entity id). Timer killing is injected so the
/// tracker stays engine-free; a replaced/stopped cloud always kills its
/// previous timer exactly once.
/// </summary>
public sealed class PoisonSmokeTracker<TTimer> where TTimer : class
{
    private readonly Dictionary<int, PendingPoisonSmoke> _pendingByEntity = new();
    private readonly Dictionary<int, TTimer> _cloudTimerByEntity = new();

    /// <summary>Records a thrown smoke, forgetting stale pendings first.</summary>
    public void AddPending(int entityIndex, PendingPoisonSmoke pending, float now)
    {
        PruneStale(now);
        _pendingByEntity[entityIndex] = pending;
    }

    /// <summary>Takes the pending smoke for a detonating entity, if one was tracked.</summary>
    public bool TryTakePending(int entityId, out PendingPoisonSmoke pending)
        => _pendingByEntity.Remove(entityId, out pending);

    public void RemovePending(int entityId) => _pendingByEntity.Remove(entityId);

    public void PruneStale(float now)
    {
        if (_pendingByEntity.Count == 0) return;
        var keys = _pendingByEntity.Keys.ToList();
        var stale = PoisonSmokeLogic.StalePendingIndices(
            keys.Select(k => _pendingByEntity[k].ThrownAt).ToList(), now);
        foreach (int i in stale)
            _pendingByEntity.Remove(keys[i]);
    }

    /// <summary>Starts a cloud timer, killing any previous timer for the entity first.</summary>
    public void StartCloud(int entityId, TTimer timer, Action<TTimer> kill)
    {
        StopCloud(entityId, kill);
        _cloudTimerByEntity[entityId] = timer;
    }

    public void StopCloud(int entityId, Action<TTimer> kill)
    {
        if (_cloudTimerByEntity.Remove(entityId, out var timer))
            kill(timer);
    }

    /// <summary>Kills every cloud timer and forgets every pending smoke.</summary>
    public void ClearAll(Action<TTimer> kill)
    {
        foreach (var timer in _cloudTimerByEntity.Values)
            kill(timer);
        _cloudTimerByEntity.Clear();
        _pendingByEntity.Clear();
    }
}

/// <summary>What a fired trace-probe timer should do next.</summary>
public enum TraceProbeTimerAction
{
    /// <summary>Stale generation or already verified/unavailable: do nothing.</summary>
    Ignore,
    /// <summary>Run the probe series against current candidates.</summary>
    Probe,
}

/// <summary>
/// Native-trace verification state for one map: generation counter (bumped
/// on load/reload/map start so timers from an older series go stale),
/// verified flag and the one-series-at-a-time scheduling guard.
/// </summary>
public sealed class TraceProbeState
{
    public int Generation { get; private set; }
    public bool VerifiedThisMap { get; private set; }
    public bool VerifyScheduled { get; private set; }

    /// <summary>Load / map start: new generation, nothing verified or scheduled.</summary>
    public void ResetForMap()
    {
        Generation++;
        VerifiedThisMap = false;
        VerifyScheduled = false;
    }

    /// <summary>
    /// Whether a probe series may be scheduled now. The probe is the controlled
    /// verification step, so it is schedulable whenever resolution/static checks
    /// passed — including while gameplay is still degraded pending revalidation
    /// on an unknown build or after failed probes + reload. On success the
    /// series is marked scheduled and its generation returned for the timer guard.
    /// </summary>
    public bool TrySchedule(bool unloaded, bool useNativeTrace, bool canRunVerificationProbe, out int generation)
    {
        generation = Generation;
        if (unloaded || VerifiedThisMap || VerifyScheduled || !useNativeTrace || !canRunVerificationProbe)
            return false;
        VerifyScheduled = true;
        return true;
    }

    /// <summary>Timer delay for a probe attempt: first attempt sooner than retries.</summary>
    public static float DelayForAttempt(int attempt) => attempt == 1 ? 0.5f : 1f;

    /// <summary>
    /// A scheduled timer fired. A stale generation leaves the (newer)
    /// scheduled flag untouched; a current one clears it before probing.
    /// </summary>
    public TraceProbeTimerAction OnTimerFired(int generation, bool unloaded, bool canRunVerificationProbe)
    {
        if (unloaded || generation != Generation)
            return TraceProbeTimerAction.Ignore;
        VerifyScheduled = false;
        if (!canRunVerificationProbe || VerifiedThisMap)
            return TraceProbeTimerAction.Ignore;
        return TraceProbeTimerAction.Probe;
    }

    /// <summary>Probe series finished (verified or fallen back to dash-teleport).</summary>
    public void MarkVerified() => VerifiedThisMap = true;
}
