using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills.Primitives;
using Xunit;
using GameTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

public class MatchWorkflowTests
{
    // Only the engine clock, entities, native timers and visual effects are simulated.
    private sealed class Match() : PrimitiveScenario(simulateCombat: true)
    {
        public PlayerStateManager States => (PlayerStateManager)State;
        public CombatService Damage => (CombatService)Combat;
        public readonly int[] Hp = [0, 100, 100, 100];
        public readonly int[] Armor = [0, 0, 0, 0];
        public readonly ulong[] Id = [0, 101, 102, 103];
        public Action<CCSPlayerController>? Death;
        public override ulong SteamId(CCSPlayerController p) => Id[Slot(p)];
        public override bool IsBot(CCSPlayerController p) => Id[Slot(p)] == 0;
        public override bool IsAlive([NotNullWhen(true)] CCSPlayerController? p) => IsValidPlayer(p) && Hp[Slot(p)] > 0;
        public override bool TryLivePawn([NotNullWhen(true)] CCSPlayerController? p, out CCSPlayerPawn pawn)
        {
            pawn = GetAlivePawn(p)!;
            return pawn is not null;
        }
        // No native render state to restore on spawn.
        public override CCSPlayerPawn? Pawn(CCSPlayerController p) => null;
        public override Vector? PlayerOrigin(CCSPlayerController p) => CloneOrigin(p);
        public override IEnumerable<CCSPlayerController> Players() => [Owner, Victim, Second];
        public override bool Connected(CCSPlayerController p) => !Disconnected;
        public override bool PawnAlive(CCSPlayerController p) => IsAlive(p);
        private int Index(CCSPlayerPawn pawn) => 1 + Array.FindIndex(pawns, x => ReferenceEquals(x, pawn));
        public override int HealthOf(CCSPlayerPawn pawn) => Hp[Index(pawn)];
        public override int ArmorOf(CCSPlayerPawn pawn) => Armor[Index(pawn)];
        public readonly int[] MaxHp = [0, 100, 100, 100];
        public override int MaxHealthOf(CCSPlayerPawn pawn) => MaxHp[Index(pawn)];
        public override void WriteHealth(CCSPlayerPawn pawn, int value, bool setMax)
        {
            Hp[Index(pawn)] = value;
            if (setMax) MaxHp[Index(pawn)] = value;
        }
        public override void WriteArmor(CCSPlayerPawn pawn, int value) => Armor[Index(pawn)] = value;
        public override Vector Velocity(CCSPlayerPawn pawn) => new(5, -3, 10);
        public override void CommitDeath(CCSPlayerController p) => Death?.Invoke(p);

        private readonly Dictionary<GameTimer, (Action Call, float Due, float Interval)> timers = new(ReferenceEqualityComparer.Instance);
        public override GameTimer Schedule(BasePlugin plugin, float seconds, Action callback, TimerFlags flags)
        {
            Assert.True(flags.HasFlag(TimerFlags.STOP_ON_MAPCHANGE));
            var token = (GameTimer)RuntimeHelpers.GetUninitializedObject(typeof(GameTimer));
            Assert.True(seconds > 0);
            timers.Add(token, (callback, Now + seconds, flags.HasFlag(TimerFlags.REPEAT) ? seconds : 0));
            return token;
        }
        public override void Cancel(GameTimer timer) => timers.Remove(timer);
        public int Active => timers.Count;
        public Action Pending => timers.Single().Value.Call;
        public void Tick(float seconds = .5f)
        {
            float end = Now + seconds;
            while (timers.Count > 0)
            {
                var (timer, task) = timers.MinBy(pair => pair.Value.Due);
                if (task.Due > end) break;
                Now = task.Due;
                if (task.Interval == 0) timers.Remove(timer);
                else timers[timer] = (task.Call, Now + task.Interval, task.Interval);
                task.Call();
            }
            Now = end;
        }
    }

    [Fact]
    public void DeathRespawnAndNewRound_KeepOnlyTheAppropriateState()
    {
        var g = new Match();
        var s = g.States;
        s.IncrementRoundProcCount(2, "revive");
        s.SetTimedDamageMultiplier(g.Victim, 2, 10);
        s.SetTimedDamageAbsorb(g.Victim, .4f, 10);
        g.Cast("energy_shield", new { capacity = 10 }, target: "victim");
        g.Damage.ApplyRegen(g.Victim, 5, 1);
        Assert.Equal(3, g.Active);
        g.Death = p => s.ResetTransientState(p);
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 110, "blast"));
        Assert.Equal(0, g.Hp[2]);
        Assert.Equal(0, g.Active);
        Assert.Equal(1, s.GetDamageMultiplier(g.Victim));
        Assert.Equal(0, s.GetTimedDamageAbsorb(g.Victim));
        Assert.Null(s.GetCustomData<EnergyShield>(g.Victim, EnergyShield.Key));
        Assert.Equal(100, s.GetOrCreate(2).WcsDamageByAttacker[1].TotalDamage);
        g.Hp[2] = 50;
        s.ResetTransientState(g.Victim);
        g.Tick(1);
        Assert.Equal(50, g.Hp[2]);
        Assert.Empty(s.GetOrCreate(2).WcsDamageByAttacker);
        Assert.Equal(1, s.GetRoundProcCount(2, "revive"));
        s.ClearAllRoundProcCounts();
        Assert.Equal(0, s.GetRoundProcCount(2, "revive"));
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("slot")]
    [InlineData("map")]
    public void Rejoin_OldCallbacksCannotTouchNewSession(string reason)
    {
        var g = new Match();
        var s = g.States;
        s.IncrementRoundProcCount(1, "save");
        s.RecordTotalDamageDealt(2, 1, 25);
        s.SetGodMode(g.Owner, true, 1);
        var queued = g.Pending;
        if (reason == "disconnect") s.ResetTransientState(g.Owner, isDisconnect: true);
        else if (reason == "slot") s.ResetTransientStateBySlot(1);
        else s.ResetAllOnMapChange();
        Assert.Equal(0, g.Active);
        Assert.Equal(0, s.GetRoundProcCount(1, "save"));
        Assert.Equal(0, s.GetAndClearWcsDamageRecap(2, 1).TotalDamage);
        s.SetGodMode(g.Owner, true, 2);
        queued();
        Assert.True(s.IsGodMode(g.Owner));
        Assert.Equal(1, g.Active);
        g.Tick(2);
        Assert.False(s.IsGodMode(g.Owner));
        Assert.Empty(s.GetOrCreate(1).Timers);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public void SlotReuseWithoutDisconnect_OldBurnCannotHitReplacementOrCancelNewBurn(int replacement)
    {
        var g = new Match();
        g.Damage.ApplyBurn(g.Victim, g.Owner, 2, 15);
        g.Id[2] = (ulong)replacement;
        g.Damage.ApplyBurn(g.Victim, g.Owner, 1, 4);
        g.Tick();
        Assert.Equal(96, g.Hp[2]);
        Assert.Equal(1, g.Active);
        g.Tick();
        Assert.Equal(92, g.Hp[2]);
        Assert.Equal(0, g.Active);
    }

    [Fact]
    public void TemporaryBonuses_RefreshByTagAndExpireIndependentlyOfPermanentProtection()
    {
        var g = new Match();
        var s = g.States;
        s.SetTimedDamageMultiplier(g.Owner, 2, 1);
        s.SetTimedDamageMultiplier(g.Owner, 5, 1);
        s.SetTimedDamageAbsorb(g.Owner, 1, 1);
        s.SetGodMode(g.Owner, true);
        Assert.Equal(2, g.Active);
        Assert.Equal(3, s.GetDamageMultiplier(g.Owner));
        Assert.Equal(.85f, s.GetTimedDamageAbsorb(g.Owner));
        g.Tick(1);
        Assert.Equal(1, s.GetDamageMultiplier(g.Owner));
        Assert.Equal(0, s.GetTimedDamageAbsorb(g.Owner));
        Assert.False(g.Damage.DealDamage(g.Owner, g.Victim, 100));
        s.ResetTransientState(g.Owner);
        Assert.True(g.Damage.DealDamage(g.Owner, g.Victim, 20));
        Assert.Equal(80, g.Hp[1]);
    }

    [Fact]
    public void FireHit_ResistsBeforeShieldThenArmorAndReportsOnlyHpDamage()
    {
        var g = new Match();
        g.Cast("damage_resistance", new { resistance = .5, damage_type = "fire", duration = 1 }, target: "victim");
        g.Cast("energy_shield", new { capacity = 12 }, target: "victim");
        g.Armor[2] = 10;
        List<int> absorbed = [], hits = [];
        g.Damage.OnShieldHit = (_, _, value) => absorbed.Add(value);
        g.Damage.OnSkillHit = (_, _, value) => hits.Add(value);
        Assert.False(g.Damage.DealDamage(g.Victim, g.Owner, 8, "fire", damageType: "fire"));
        Assert.Empty(hits);
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 40, "fire", damageType: "fire"));
        Assert.Equal([4, 8], absorbed);
        Assert.Equal([9], hits);
        Assert.Equal(91, g.Hp[2]);
        Assert.Equal(7, g.Armor[2]);
        Assert.Equal((9f, 9f, "fire"), g.States.GetAndClearWcsDamageRecap(2, 1));
        g.Tick(1);
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 40, "fire", damageType: "fire"));
        Assert.Equal(58, g.Hp[2]);
        Assert.Equal(0, g.Armor[2]);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    public void Explosion_RespectsTeamsRadiusAndExcludedCaster(bool ffa, bool allies, int expected)
    {
        var g = new Match { FreeForAll = ffa, Reviving = true };
        List<int> targets = [];
        var center = new Vector(0, 0, 0);
        Assert.Equal(expected, g.Damage.DealAreaDamage(center, 150, 15, g.Owner, allies, onHit: p => targets.Add(g.Slot(p))));
        Assert.Equal(expected, targets.Count);
        Assert.Equal(100, g.Hp[1]);
        Assert.Equal(85, g.Hp[2]);
        Assert.Equal(expected == 2 ? 85 : 100, g.Hp[3]);
        Assert.Equal(0, g.Damage.DealAreaDamage(center, 99, 50, g.Owner, true));
        Assert.Equal(ffa, g.Damage.DealDamage(g.Second, g.Owner, 10));
        g.Hp[2] = 0;
        Assert.Empty(g.Damage.GetPlayersInRadius(center, 100, exclude: g.Owner));
    }

    [Fact]
    public void LethalSave_PreventsFirstKillAndAttributesNextOnceDuringDeath()
    {
        var g = new Match();
        int saves = 0, kills = 0;
        g.Damage.LethalSaveHandler = (_, _, _, _) => ++saves == 1;
        g.Death = p =>
        {
            kills++;
            Assert.True(g.Damage.IsApplyingSkillDamage);
            Assert.True(g.Damage.TryConsumePendingSkillKill(g.Slot(p), out var kill));
            Assert.Equal(new CombatService.PendingSkillKill(1, 101, false, "storm", g.Now), kill);
            Assert.False(g.Damage.TryConsumePendingSkillKill(2, out _));
        };
        g.Damage.DealDamage(g.Victim, g.Owner, 10);
        Assert.Equal(0, saves);
        g.Damage.DealDamage(g.Victim, g.Owner, 90);
        Assert.Equal(90, g.Hp[2]);
        Assert.Equal(0, kills);
        g.Damage.DealDamage(g.Victim, g.Owner, 120, "storm");
        Assert.Equal(1, kills);
        Assert.False(g.Damage.IsApplyingSkillDamage);
        Assert.False(g.Damage.TryConsumePendingSkillKill(2, out _));
    }

    [Fact]
    public void NestedKills_KeepOuterAttributionAndCleanUpEvenIfDeathHookThrows()
    {
        var g = new Match();
        g.Death = p =>
        {
            if (ReferenceEquals(p, g.Second))
            {
                Assert.True(g.Damage.TryConsumePendingSkillKill(3, out var nested));
                Assert.Equal("inner", nested.WeaponHint);
                return;
            }
            g.Damage.DealDamage(g.Second, g.Owner, 100, "inner");
            Assert.True(g.Damage.IsApplyingSkillDamage);
            throw new InvalidOperationException("death hook");
        };
        Assert.Throws<InvalidOperationException>(() => g.Damage.DealDamage(g.Victim, g.Owner, 100));
        Assert.False(g.Damage.IsApplyingSkillDamage);
        Assert.False(g.Damage.TryConsumePendingSkillKill(2, out _));
    }

    [Fact]
    public void Burn_RefreshesAndStopsOnDeathWithoutCreditingReplacementAttacker()
    {
        var g = new Match();
        g.Hp[2] = 15;
        g.Armor[2] = 30;
        g.Damage.ApplyBurn(g.Victim, g.Owner, 2, 5);
        g.Tick();
        Assert.Equal(10, g.Hp[2]);
        g.Damage.ApplyBurn(g.Victim, g.Owner, 3, 10);
        Assert.Equal(1, g.Active);
        g.Id[1] = 998;
        g.Death = p => Assert.False(g.Damage.TryConsumePendingSkillKill(2, out _));
        g.Tick();
        Assert.Equal(0, g.Hp[2]);
        Assert.Equal(30, g.Armor[2]);
        Assert.Equal(0, g.Active);
        Assert.Single(g.Invocations("SendFade"));
    }

    [Theory]
    [InlineData("inferno")]
    [InlineData("BURN")]
    [InlineData("fire")]
    public void FireImmunity_BlocksOnlyFireUntilLifeReset(string source)
    {
        var g = new Match();
        g.States.SetBurnImmune(g.Victim, true);
        g.Damage.ApplyBurn(g.Victim, g.Owner, 1);
        Assert.Equal(0, g.Active);
        Assert.False(g.Damage.DealDamage(g.Victim, g.Owner, 20, source));
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 10, "knife"));
        g.States.ResetTransientState(g.Victim);
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 20, source));
        Assert.Equal(70, g.Hp[2]);
    }

    [Fact]
    public void Regen_RefreshesCapsAndExpiresBeforeTheFinalTick()
    {
        var g = new Match();
        g.Hp[1] = 41;
        g.Damage.ApplyRegen(g.Owner, 20, .5f);
        g.Damage.ApplyRegen(g.Owner, 6, .5f, 50, 2);
        Assert.Equal(1, g.Active);
        g.Tick();
        Assert.Equal(47, g.Hp[1]);
        g.Tick();
        Assert.Equal(50, g.Hp[1]);
        g.Tick();
        Assert.Equal([6, 3], g.Invocations("ShowHealing").Select(a => (int)a[1]!));
        g.Damage.DealDamage(g.Owner, g.Victim, 10);
        g.Tick();
        Assert.Equal(40, g.Hp[1]);
        Assert.Equal(0, g.Active);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Poison_StopsAtRoundBoundaryEvenWhenNextRoundAlreadyStarted(bool restart)
    {
        var g = new Match();
        g.Engine.OnRoundStart();
        g.Cast("burn_dot", new { damage_type = "poison", weapon_hint = "poison", duration = 3, interval = .5, damage_per_tick = 8 });
        g.Tick(.25f);
        Assert.Equal(100, g.Hp[2]);
        g.Tick(.75f);
        Assert.Equal(84, g.Hp[2]);
        g.Engine.OnRoundEnd();
        if (restart) g.Engine.OnRoundStart();
        g.Tick(2);
        Assert.Equal(84, g.Hp[2]);
        Assert.Equal(0, g.Active);
    }

    [Theory]
    [InlineData(50, 45, 50, 5)]
    [InlineData(145, 100, 110, 10)]
    [InlineData(100, 100, 100, 0)]
    public void Vampirism_AfterSpawnRespectsRaceCapAndReportsActualHeal(int cap, int hp, int expected, int healed)
    {
        var g = new Match();
        g.States.SetHealth(g.Owner, cap, allowLowerMaxHealth: true);
        g.States.SetHealth(g.Owner, hp);
        g.States.SetArmor(g.Victim, 10);
        int before = g.Hp[2];
        Assert.True(g.Damage.DealDamage(g.Victim, g.Owner, 50, isSkillDamage: false));
        Assert.Equal(60, g.Hp[2]);
        g.Cast("vampiric", new { percent = .25, cap_to_max_health = true }, damageDealt: before - g.Hp[2]);
        Assert.Equal(expected, g.Hp[1]);
        Assert.Equal(cap, g.MaxHp[1]);
        Assert.Equal(healed, g.Invocations("ShowHealing").Sum(a => (int)a[1]!));
    }

    [Theory]
    [InlineData(false, 300)]
    [InlineData(true, -300)]
    public void Knockback_PushAndPullKeepMinimumLiftAndIgnoreDeadPlayers(bool pull, int horizontal)
    {
        var g = new Match();
        g.Damage.PushDirection(g.Victim, new Vector(0, 0, 0), 300, 45, pull);
        g.Hp[2] = 0;
        g.Damage.PushDirection(g.Victim, new Vector(0, 0, 0), 300);
        var move = Assert.Single(g.Invocations("Move"));
        Assert.Null(move[1]);
        var velocity = Assert.IsType<Vector>(move[3]);
        Assert.Equal(horizontal, velocity.X);
        Assert.Equal(0, velocity.Y);
        Assert.Equal(45, velocity.Z);
    }

    [Theory]
    [InlineData(true, 25, 27, 50)]
    [InlineData(false, 20, 30, 40)]
    public void Impulse_CanAddToOrReplaceMomentum(bool additive, int x, int y, int z)
    {
        var g = new Match();
        g.Damage.PushPlayer(g.Victim, new Vector(20, 30, 40), additive);
        var velocity = Assert.IsType<Vector>(Assert.Single(g.Invocations("Move"))[3]);
        Assert.Equal(x, velocity.X);
        Assert.Equal(y, velocity.Y);
        Assert.Equal(z, velocity.Z);
    }
}
