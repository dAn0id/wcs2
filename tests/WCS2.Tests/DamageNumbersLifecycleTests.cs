using System.Drawing;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// DamageNumbers lifecycle behind the native world-text entity: healing/hit
// orchestration gates, draw cap and failure handling, transmit filtering,
// and tick/clear pruning, driven through the clock/tick/draw sinks.
public sealed class DamageNumbersLifecycleTests
{
    private sealed class Harness
    {
        public readonly DamageNumbers Numbers = new();
        public readonly CapturingHttpLogger Log = new();
        public readonly List<(int Slot, Vector Pos, string Label, Color Color, float Size, bool Healing)> Drawn = new();
        public float Now = 100f;
        public int Tick = 50;
        public bool DrawOk = true;

        public Harness()
        {
            Numbers.Clock = () => Now;
            Numbers.TickSource = () => Tick;
            Numbers.DrawSink = (slot, pos, label, color, size, healing) =>
            {
                if (!DrawOk) return false;
                Drawn.Add((slot, pos, label, color, size, healing));
                return true;
            };
        }

        public bool Draw(int slot = 1, bool healing = false) =>
            Numbers.ExecuteDraw(slot, new Vector(10, 20, 30), "-25", Color.White, 100, Log, healing);
    }

    [Fact]
    public void ExecuteHealing_GatesShortCircuitBeforePawnRead()
    {
        bool pawnRead = false, drawn = false;
        (float, float, float, float, float, float) Pawn()
        {
            pawnRead = true;
            return (0, 0, 0, 18, 0, 64);
        }
        foreach (var (amount, valid, bot, visible, hasPawn) in new[]
                 {
                     (0, true, false, true, true),   // nothing healed
                     (10, false, false, true, true), // invalid player
                     (10, true, true, true, true),   // bot
                     (10, true, false, false, true), // opted out
                     (10, true, false, true, false)  // no pawn
                 })
        {
            Assert.False(DamageNumbers.ExecuteHealing(amount, valid, bot, visible, hasPawn,
                100, Pawn, _ => drawn = true));
        }
        Assert.False(pawnRead);
        Assert.False(drawn);
    }

    [Fact]
    public void ExecuteHealing_DrawsPlannedNumberOnce()
    {
        DamageNumbers.HealingPlan? plan = null;
        bool ok = DamageNumbers.ExecuteHealing(25, true, false, true, true, size: 100,
            pawnData: () => (10f, 20f, 30f, 18f, 0f, 64f), draw: p => plan = p);
        Assert.True(ok);
        Assert.NotNull(plan);
        Assert.Equal("+25", plan!.Value.Label);
        Assert.Equal(72f, plan.Value.Size);
        Assert.Equal(125f, plan.Value.X, 3); // 115 ahead at pitch 18, yaw 0
        Assert.Equal(94f, plan.Value.Z, 3);  // origin + eye height, no rise
    }

    [Fact]
    public void ExecuteShowHit_GatedHitsDrawNothingAndKeepCriticalMark()
    {
        var h = new Harness();
        var drawn = new List<DamageNumbers.HitPlan>();
        void Draw(DamageNumbers.HitPlan plan, (float, float, float) at) => drawn.Add(plan);
        h.Numbers.MarkCritical(attacker: 1, victim: 2); // tick 50 via TickSource

        // Self-hit, opted-out attacker, missing origin and zero damage are gated.
        Assert.False(h.Numbers.ExecuteShowHit(30, 1, 1, true, (0, 0, 0), 100, true, false, 50, Draw));
        Assert.False(h.Numbers.ExecuteShowHit(30, 1, 2, false, (0, 0, 0), 100, true, false, 50, Draw));
        Assert.False(h.Numbers.ExecuteShowHit(30, 1, 2, true, null, 100, true, false, 50, Draw));
        Assert.False(h.Numbers.ExecuteShowHit(0, 1, 2, true, (0, 0, 0), 100, true, false, 50, Draw));
        Assert.Empty(drawn);

        // The mark survived the gated hits and styles the real weapon hit.
        Assert.True(h.Numbers.ExecuteShowHit(30, 1, 2, true, (10, 20, 30), 100, true, false, 50, Draw));
        var plan = Assert.Single(drawn);
        Assert.Equal("-30", plan.Label);
        Assert.Equal(Color.Gold, plan.Color);
        Assert.Equal(125f, plan.Size);
    }

    [Fact]
    public void ExecuteShowHit_ShieldHitAnchorsLowerAndNonWeaponKeepsMark()
    {
        var h = new Harness();
        (DamageNumbers.HitPlan Plan, (float X, float Y, float Z) At)? seen = null;
        h.Numbers.MarkCriticalAt(1, 2, tick: 50);

        Assert.True(h.Numbers.ExecuteShowHit(40, 1, 2, true, (10, 20, 30), 100,
            weaponHit: false, shield: true, tick: 50,
            draw: (plan, at) => seen = (plan, at)));
        Assert.Equal(Color.DeepSkyBlue, seen!.Value.Plan.Color);
        Assert.Equal((10f, 20f, 54f), seen.Value.At); // shield height offset 24

        // Non-weapon hit left the mark for the weapon hit on the same tick.
        Assert.True(h.Numbers.ConsumeCritical(1, 2, weaponHit: true, currentTick: 50));
    }

    [Fact]
    public void ExecuteDraw_TracksSuccessfulSpawnAtJitteredHeadHeight()
    {
        var h = new Harness();
        Assert.True(h.Draw(slot: 3));
        var drawn = Assert.Single(h.Drawn);
        Assert.Equal(3, drawn.Slot);
        Assert.InRange(drawn.Pos.X, 0f, 20f);   // origin 10 +/- 10 jitter
        Assert.InRange(drawn.Pos.Y, 10f, 30f);
        Assert.Equal(106f, drawn.Pos.Z);        // origin 30 + 76 head height
        Assert.Equal(1, h.Numbers.ActiveCount);

        // Healing numbers sit exactly at the planned spot, no jitter/head offset.
        Assert.True(h.Draw(slot: 3, healing: true));
        Assert.Equal((10f, 20f, 30f), (h.Drawn[1].Pos.X, h.Drawn[1].Pos.Y, h.Drawn[1].Pos.Z));
        Assert.Equal(2, h.Numbers.ActiveCount);
    }

    [Fact]
    public void ExecuteDraw_FailedSpawnIsNotTrackedAndCapStopsSpawning()
    {
        var h = new Harness { DrawOk = false };
        Assert.False(h.Draw());
        Assert.Equal(0, h.Numbers.ActiveCount);
        Assert.Empty(h.Drawn);

        h.DrawOk = true;
        for (int i = 0; i < DamageNumbers.MaxActive; i++)
            Assert.True(h.Draw());
        Assert.Equal(DamageNumbers.MaxActive, h.Numbers.ActiveCount);
        Assert.False(h.Draw()); // cap: no further spawn attempt
        Assert.Equal(DamageNumbers.MaxActive, h.Drawn.Count);
    }

    [Fact]
    public void ExecuteDraw_SpawnExceptionIsLoggedAndNotTracked()
    {
        var h = new Harness();
        h.Numbers.DrawSink = (_, _, _, _, _, _) => throw new InvalidOperationException("no entity");
        Assert.False(h.Draw());
        Assert.Equal(0, h.Numbers.ActiveCount);
        Assert.True(h.Log.Contains("Could not display damage number"));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void HiddenFrom_OnlyOtherOwnersValidNumbersInSpawnOrder()
    {
        var h = new Harness();
        List<int> Hidden(int viewer)
        {
            var hidden = new List<int>();
            h.Numbers.FilterFor(viewer, hidden, n => n.Owner != 3,
                (items, n) => items.Add(n.Owner));
            return hidden;
        }
        Assert.Empty(Hidden(1));
        foreach (int slot in new[] { 1, 2, 3, 4 }) Assert.True(h.Draw(slot));
        Assert.Equal([2, 4], Hidden(1));
        Assert.Equal([1, 2, 4], Hidden(9));
    }

    [Fact]
    public void Tick_RisesYoungNumbersAndRemovesExpiredDisabledAndInvalid()
    {
        var h = new Harness();
        Assert.True(h.Draw(slot: 1));
        Assert.True(h.Draw(slot: 2));
        var risen = new List<(int Owner, float Rise)>();
        var removed = new List<int>();
        void Tick(bool enabled, float now, bool valid = true) => h.Numbers.TickCore(
            enabled, now, _ => valid,
            (n, rise) => risen.Add((n.Owner, rise)), n => removed.Add(n.Owner));

        Tick(enabled: true, now: h.Now + 0.5f); // half-life: rise 30, stay tracked
        Assert.Equal([(2, 30f), (1, 30f)], risen); // back-to-front
        Assert.Empty(removed);
        Assert.Equal(2, h.Numbers.ActiveCount);

        Tick(enabled: true, now: h.Now + 1f); // expired at exactly one second
        Assert.Equal([2, 1], removed);
        Assert.Equal(0, h.Numbers.ActiveCount);

        Assert.True(h.Draw(slot: 1));
        Tick(enabled: false, now: h.Now); // feature toggled off mid-flight
        Assert.Equal(0, h.Numbers.ActiveCount);

        Assert.True(h.Draw(slot: 1));
        Tick(enabled: true, now: h.Now, valid: false); // entity already gone
        Assert.Equal(0, h.Numbers.ActiveCount);

        Assert.True(h.Draw(slot: 1));
        Tick(enabled: true, now: h.Now - 1f); // clock skew: negative age
        Assert.Equal(0, h.Numbers.ActiveCount);

        h.Numbers.Tick(enabled: true); // empty tick is a no-op
        Assert.Equal(0, h.Numbers.ActiveCount);
    }

    [Fact]
    public void Clear_PerSlotKeepsOtherOwnersAndFullClearDropsCriticalMarks()
    {
        var h = new Harness();
        Assert.True(h.Draw(slot: 1));
        Assert.True(h.Draw(slot: 2));
        Assert.True(h.Draw(slot: 1));
        h.Numbers.MarkCriticalAt(1, 2, tick: 50);

        var removed = new List<int>();
        h.Numbers.ClearCore(slot: 1, n => removed.Add(n.Owner));
        Assert.Equal([1, 1], removed);
        Assert.Equal(1, h.Numbers.ActiveCount);
        // Per-slot cleanup (opt-out) does not drop critical marks.
        Assert.True(h.Numbers.ConsumeCritical(1, 2, weaponHit: true, currentTick: 50));

        h.Numbers.MarkCriticalAt(1, 2, tick: 50);
        h.Numbers.ClearCore(slot: null, n => removed.Add(n.Owner));
        Assert.Equal(0, h.Numbers.ActiveCount);
        Assert.False(h.Numbers.ConsumeCritical(1, 2, weaponHit: true, currentTick: 50));
    }

    [Fact]
    public void ToggleOffClearsOnlyThatSlotsNumbers()
    {
        var h = new Harness();
        Assert.True(h.Draw(slot: 1));
        Assert.True(h.Draw(slot: 2));
        Assert.False(h.Numbers.Toggle(steamId: 100, slot: 1));
        Assert.Equal(1, h.Numbers.ActiveCount);
        Assert.True(h.Numbers.Toggle(steamId: 100, slot: 1));
        Assert.Equal(1, h.Numbers.ActiveCount); // toggling back on draws nothing
    }
}
