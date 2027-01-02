using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Stateful tracking extracted from WcsPlugin: skill preview expiry,
/// spectator-info throttle/dedupe, decoy claim dedup, fireball throw
/// correlation bookkeeping, poison-smoke pending/cloud lifecycle and the
/// trace-probe generation guard. Stale state leaking across rounds, maps
/// or reconnects is the failure mode under test.
/// </summary>
public sealed class PluginTrackersTests
{
    // --- SkillPreviewTracker ---

    [Fact]
    public void SkillPreview_ActiveUntilExpiry_ThenInactive()
    {
        var tracker = new SkillPreviewTracker();
        tracker.Start(slot: 3, "orcish_horde", now: 100f);

        Assert.True(tracker.TryGetActive(3, 100f, out string key, out float end));
        Assert.Equal("orcish_horde", key);
        Assert.Equal(115f, end);
        Assert.True(tracker.TryGetActive(3, 114.9f, out _, out _));
        Assert.False(tracker.TryGetActive(3, 115f, out _, out _)); // end is exclusive
        Assert.False(tracker.TryGetActive(4, 100f, out _, out _)); // other slot
        Assert.Equal(1, tracker.Requests);
    }

    [Fact]
    public void SkillPreview_RestartReplaces_ForgetAndClearDrop()
    {
        var tracker = new SkillPreviewTracker();
        tracker.Start(1, "a", 0f);
        tracker.Start(1, "b", 10f);
        Assert.True(tracker.TryGetActive(1, 20f, out string key, out float end));
        Assert.Equal("b", key);
        Assert.Equal(25f, end);
        Assert.Equal(2, tracker.Requests);

        tracker.RecordFrame();
        tracker.RecordFrame();
        tracker.Forget(1);
        Assert.False(tracker.TryGetActive(1, 20f, out _, out _));

        tracker.Start(2, "c", 0f);
        tracker.Clear();
        Assert.False(tracker.TryGetActive(2, 1f, out _, out _));
        // Counters survive a map-end clear (wcs_hud_status diagnostics).
        Assert.Equal(3, tracker.Requests);
        Assert.Equal(2, tracker.Frames);
    }

    // --- SpectatorInfoTracker ---

    [Fact]
    public void SpectatorInfo_ThrottlesToEvery32Ticks()
    {
        var tracker = new SpectatorInfoTracker();
        for (int i = 0; i < 31; i++)
            Assert.False(tracker.Tick());
        Assert.True(tracker.Tick());
        for (int i = 0; i < 31; i++)
            Assert.False(tracker.Tick());
        Assert.True(tracker.Tick());
    }

    [Fact]
    public void SpectatorInfo_SignatureShownOncePerTargetChange()
    {
        var tracker = new SpectatorInfoTracker();
        Assert.True(tracker.TryRecordShown(1, "5|orc|3|0"));
        Assert.False(tracker.TryRecordShown(1, "5|orc|3|0")); // same target: no repeat
        Assert.True(tracker.TryRecordShown(1, "6|human|3|0")); // target changed
        Assert.True(tracker.TryRecordShown(2, "6|human|3|0")); // other spectator
        tracker.Clear(1); // alive again / opted out: next spectate shows again
        Assert.True(tracker.TryRecordShown(1, "6|human|3|0"));
    }

    // --- DecoyTeleportTracker ---

    [Fact]
    public void Decoy_OnlyConfiguredTriggerClaims_AndOnlyOnce()
    {
        var tracker = new DecoyTeleportTracker();
        // Land-triggered config: detonate event must not claim the decoy.
        Assert.False(tracker.TryClaim(42, configOnDetonate: false, isDetonate: true));
        Assert.True(tracker.TryClaim(42, configOnDetonate: false, isDetonate: false));
        Assert.False(tracker.TryClaim(42, configOnDetonate: false, isDetonate: false)); // dedup
        Assert.False(tracker.TryClaim(42, configOnDetonate: true, isDetonate: true));
        // Invalid entity ids never claim.
        Assert.False(tracker.TryClaim(0, configOnDetonate: false, isDetonate: false));
        Assert.False(tracker.TryClaim(uint.MaxValue, configOnDetonate: false, isDetonate: false));
        // A new serial in the same slot must work in the same round.
        Assert.True(tracker.TryClaim(42u + (1u << 16), false, false));
        // Round/map reset frees entity indices for reuse.
        tracker.Clear();
        Assert.True(tracker.TryClaim(42, configOnDetonate: true, isDetonate: true));
    }

    // --- FireballThrowTracker ---

    private sealed class FakeProjectile
    {
        public bool Valid = true;
        public Vector3? Origin;
    }

    private static FireballThrowSnapshot Snapshot(TrackedFireballThrow<FakeProjectile> t)
        => new(t.IsExcluded, t.ThrownAt, t.HandleRaw,
            t.Entity != null, t.Entity?.Valid ?? false, t.Entity?.Origin);

    [Fact]
    public void Fireball_BeginThrowPrunesExtinguishedAndExpired()
    {
        var tracker = new FireballThrowTracker<FakeProjectile>();
        var extinguished = tracker.BeginThrow(1, isExcluded: false, now: 0f, Snapshot);
        tracker.ClaimProjectile(extinguished, 11, new FakeProjectile { Valid = false });
        var expired = tracker.BeginThrow(1, isExcluded: false, now: 1f, Snapshot);
        tracker.ClaimProjectile(expired, 12, new FakeProjectile { Origin = new Vector3(0, 0, 0) });

        // At t=20 both earlier throws are prunable (>12s / invalidated);
        // the detonation must match the fresh throw, not a stale one.
        var fresh = tracker.BeginThrow(1, isExcluded: true, now: 20f, Snapshot);
        Assert.True(tracker.MatchDetonation(1, 20.5f, new Vector3(0, 0, 0), Snapshot));
        Assert.True(fresh.IsExcluded);
    }

    [Fact]
    public void Fireball_MatchDetonationDropsExpiredAndMatched_KeepsOthers()
    {
        var tracker = new FireballThrowTracker<FakeProjectile>();
        var old = tracker.BeginThrow(2, isExcluded: false, now: 0f, Snapshot);
        tracker.ClaimProjectile(old, 21, new FakeProjectile { Origin = new Vector3(1000, 0, 0) });
        var near = tracker.BeginThrow(2, isExcluded: false, now: 14f, Snapshot);
        tracker.ClaimProjectile(near, 22, new FakeProjectile { Origin = new Vector3(10, 0, 0) });
        var later = tracker.BeginThrow(2, isExcluded: true, now: 14.5f, Snapshot);
        tracker.ClaimProjectile(later, 23, new FakeProjectile { Origin = new Vector3(500, 0, 0) });

        // Detonation at origin at t=16: first throw expired (>15s), second matches by proximity.
        Assert.False(tracker.MatchDetonation(2, 16f, Vector3.Zero, Snapshot));
        // Only the excluded later throw remains tracked.
        Assert.True(tracker.MatchDetonation(2, 16.5f, new Vector3(500, 0, 0), Snapshot));
        // Nothing left: no exclusion, no crash.
        Assert.False(tracker.MatchDetonation(2, 17f, Vector3.Zero, Snapshot));
        Assert.False(tracker.MatchDetonation(9, 17f, Vector3.Zero, Snapshot));
    }

    [Fact]
    public void Fireball_ClaimedHandlesAndClearAndRemoveSlot()
    {
        var tracker = new FireballThrowTracker<FakeProjectile>();
        var tracked = tracker.BeginThrow(1, isExcluded: false, now: 0f, Snapshot);
        Assert.False(tracker.IsProcessed(99));
        tracker.ClaimProjectile(tracked, 99, new FakeProjectile());
        Assert.True(tracker.IsProcessed(99));
        Assert.Contains(99u, tracker.ProcessedHandles);
        Assert.Equal(99u, tracked.HandleRaw);

        tracker.RemoveSlot(1); // disconnect/death: throws drop, handles stay claimed
        Assert.False(tracker.MatchDetonation(1, 1f, Vector3.Zero, Snapshot));
        Assert.True(tracker.IsProcessed(99));

        tracker.Clear(); // round/map reset drops both
        Assert.False(tracker.IsProcessed(99));
    }

    // --- PoisonSmokeTracker ---

    private sealed class FakeTimer
    {
        public int Kills;
    }

    private static PendingPoisonSmoke Pending(float thrownAt)
        => new(1, 76561198000000000UL, false, CsTeam.Terrorist, new PoisonSmokeConfig(), thrownAt);

    [Fact]
    public void Poison_PendingTakeOnce_AndStalePrunedOnAdd()
    {
        var tracker = new PoisonSmokeTracker<FakeTimer>();
        tracker.AddPending(10, Pending(thrownAt: 0f), now: 0f);
        tracker.AddPending(11, Pending(thrownAt: 5f), now: 5f);
        // Adding at t=40 prunes pendings older than 30s (both), keeps the new one.
        tracker.AddPending(12, Pending(thrownAt: 40f), now: 40f);

        Assert.False(tracker.TryTakePending(10, out _));
        Assert.False(tracker.TryTakePending(11, out _));
        Assert.True(tracker.TryTakePending(12, out var pending));
        Assert.Equal(40f, pending.ThrownAt);
        Assert.False(tracker.TryTakePending(12, out _)); // taken once

        tracker.AddPending(13, Pending(thrownAt: 41f), now: 41f);
        tracker.RemovePending(13); // smoke expired before detonation
        Assert.False(tracker.TryTakePending(13, out _));
    }

    [Fact]
    public void Poison_CloudTimerReplacedAndStoppedExactlyOnce()
    {
        var tracker = new PoisonSmokeTracker<FakeTimer>();
        var first = new FakeTimer();
        var second = new FakeTimer();
        tracker.StartCloud(7, first, t => t.Kills++);
        tracker.StartCloud(7, second, t => t.Kills++); // re-detonation replaces
        Assert.Equal(1, first.Kills);
        Assert.Equal(0, second.Kills);

        tracker.StopCloud(7, t => t.Kills++);
        tracker.StopCloud(7, t => t.Kills++); // already stopped: no double kill
        Assert.Equal(1, second.Kills);

        var third = new FakeTimer();
        tracker.StartCloud(8, third, t => t.Kills++);
        tracker.AddPending(20, Pending(0f), now: 0f);
        tracker.ClearAll(t => t.Kills++);
        Assert.Equal(1, third.Kills);
        Assert.False(tracker.TryTakePending(20, out _));
    }

    // --- TraceProbeState ---

    [Fact]
    public void TraceProbe_ScheduleGuards()
    {
        var state = new TraceProbeState();
        Assert.False(state.TrySchedule(unloaded: true, useNativeTrace: true, canRunVerificationProbe: true, out _));
        Assert.False(state.TrySchedule(unloaded: false, useNativeTrace: false, canRunVerificationProbe: true, out _));
        Assert.False(state.TrySchedule(unloaded: false, useNativeTrace: true, canRunVerificationProbe: false, out _));
        Assert.True(state.TrySchedule(unloaded: false, useNativeTrace: true, canRunVerificationProbe: true, out int gen));
        // One series at a time.
        Assert.False(state.TrySchedule(unloaded: false, useNativeTrace: true, canRunVerificationProbe: true, out _));
        Assert.Equal(state.Generation, gen);
    }

    [Fact]
    public void TraceProbe_StaleGenerationTimerIsIgnored_AndKeepsNewerSchedule()
    {
        var state = new TraceProbeState();
        Assert.True(state.TrySchedule(false, true, true, out int oldGen));
        state.ResetForMap(); // map change / reload bumps generation
        Assert.True(state.TrySchedule(false, true, true, out int newGen));
        Assert.NotEqual(oldGen, newGen);

        // The old timer firing must not clear the newer series' scheduled flag.
        Assert.Equal(TraceProbeTimerAction.Ignore, state.OnTimerFired(oldGen, unloaded: false, canRunVerificationProbe: true));
        Assert.True(state.VerifyScheduled);
        Assert.Equal(TraceProbeTimerAction.Probe, state.OnTimerFired(newGen, unloaded: false, canRunVerificationProbe: true));
        Assert.False(state.VerifyScheduled);
    }

    [Fact]
    public void TraceProbe_VerifiedOrUnavailableSkipsProbe_RetryCanReschedule()
    {
        var state = new TraceProbeState();
        Assert.True(state.TrySchedule(false, true, true, out int gen));
        // Tracer died before the timer fired: no probe, but rescheduling is possible.
        Assert.Equal(TraceProbeTimerAction.Ignore, state.OnTimerFired(gen, unloaded: false, canRunVerificationProbe: false));
        Assert.True(state.TrySchedule(false, true, true, out gen));
        Assert.Equal(TraceProbeTimerAction.Probe, state.OnTimerFired(gen, unloaded: false, canRunVerificationProbe: true));
        state.MarkVerified();
        Assert.False(state.TrySchedule(false, true, true, out _)); // verified this map

        state.ResetForMap();
        Assert.True(state.TrySchedule(false, true, true, out _));
        Assert.Equal(0.5f, TraceProbeState.DelayForAttempt(1));
        Assert.Equal(1f, TraceProbeState.DelayForAttempt(2));
        Assert.Equal(1f, TraceProbeState.DelayForAttempt(5));
    }
}
