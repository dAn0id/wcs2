using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Runtime.CompilerServices;
using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;
using GameTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

// PlayerStateManager paths that go through the SkillWorld boundary (identity,
// timers, health/armor writes) plus the slot-keyed state logic. Setters that
// write native pawn fields (speed/gravity/render/scale/...) cannot run on
// token pawns, so those are exercised via their dead/invalid-player guards.
public sealed class PlayerStateCoverageTests
{
    private static T Token<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private sealed class World : SkillWorld
    {
        public readonly CCSPlayerController Owner = Token<CCSPlayerController>();
        public readonly CCSPlayerController Victim = Token<CCSPlayerController>();
        public readonly CCSPlayerController Stranger = Token<CCSPlayerController>();
        private readonly Dictionary<CCSPlayerController, int> _slots = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<CCSPlayerController> Valid = new(ReferenceEqualityComparer.Instance);
        public readonly HashSet<CCSPlayerController> Alive = new(ReferenceEqualityComparer.Instance);
        public readonly Dictionary<int, ulong> Steam = new() { [1] = 101, [2] = 102, [3] = 103 };
        public readonly Dictionary<int, bool> Bot = new();
        public readonly int[] Hp = [0, 80, 100, 100];
        public readonly int[] MaxHp = [0, 100, 100, 100];
        public readonly int[] Armor = [0, 25, 0, 0];
        private readonly CCSPlayerPawn[] _pawns = [Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>()];
        public readonly List<(GameTimer Token, Action Callback, TimerFlags Flags, float Delay)> Timers = [];
        public readonly List<GameTimer> Cancelled = [];

        public World()
        {
            _slots[Owner] = 1;
            _slots[Victim] = 2;
            _slots[Stranger] = 3;
            Valid.Add(Owner);
            Valid.Add(Victim);
            Alive.Add(Owner);
            Alive.Add(Victim);
        }

        public override bool EntityValid(CCSPlayerController player) => player != null && Valid.Contains(player);
        public override int Slot(CCSPlayerController player) => _slots[player];
        public override ulong SteamId(CCSPlayerController player) => Steam[Slot(player)];
        public override bool IsBot(CCSPlayerController player) => Bot.GetValueOrDefault(Slot(player));
        public override bool IsHltv(CCSPlayerController player) => false;
        public override CCSPlayerController? Find(int slot) =>
            Valid.FirstOrDefault(p => _slots[p] == slot);
        public float Now = 10f;
        public override float Time => Now;
        public override bool PawnAlive(CCSPlayerController player) => Alive.Contains(player);
        public override Vector? PlayerOrigin(CCSPlayerController player) => new(10, 20, 30);
        public override Vector? Origin(CCSPlayerPawn? pawn) => pawn == null ? null : new Vector(10, 20, 30);
        public override QAngle Angles(CCSPlayerPawn pawn) => new(1, 2, 3);
        public override CCSPlayerPawn? Pawn(CCSPlayerController player) => null;
        public override bool TryLivePawn([NotNullWhen(true)] CCSPlayerController? player, out CCSPlayerPawn pawn)
        {
            pawn = player != null && Alive.Contains(player) ? _pawns[Slot(player)] : null!;
            return pawn != null;
        }
        private int Index(CCSPlayerPawn pawn) => Array.FindIndex(_pawns, p => ReferenceEquals(p, pawn));
        public override int HealthOf(CCSPlayerPawn pawn) => Hp[Index(pawn)];
        public override int MaxHealthOf(CCSPlayerPawn pawn) => MaxHp[Index(pawn)];
        public override int ArmorOf(CCSPlayerPawn pawn) => Armor[Index(pawn)];
        public override void WriteHealth(CCSPlayerPawn pawn, int value, bool setMax)
        {
            Hp[Index(pawn)] = value;
            if (setMax) MaxHp[Index(pawn)] = value;
        }
        public override void WriteArmor(CCSPlayerPawn pawn, int value) => Armor[Index(pawn)] = value;
        public override GameTimer Schedule(BasePlugin plugin, float seconds, Action callback, TimerFlags flags)
        {
            var token = Token<GameTimer>();
            Timers.Add((token, callback, flags, seconds));
            return token;
        }
        public override void Cancel(GameTimer timer) => Cancelled.Add(timer);
        public Action LastCallback => Timers[^1].Callback;
    }

    public class EffectsRecorder : DispatchProxy
    {
        public readonly List<string> Calls = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Calls.Add(method!.Name);
            return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
                ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    private readonly World world = new();
    private readonly PlayerStateManager states;
    private readonly EffectsRecorder effects;

    public PlayerStateCoverageTests()
    {
        var proxy = DispatchProxy.Create<IEffectsService, EffectsRecorder>();
        effects = (EffectsRecorder)(object)proxy;
        states = new PlayerStateManager(null!, proxy) { World = world };
    }

    [Fact]
    public void Health_MaxHealthOnlyFollowsWhenAllowedAndNeverDropsBelowOne()
    {
        states.SetHealth(world.Owner, 50, add: true);
        Assert.Equal((130, 130), (world.Hp[1], world.MaxHp[1]));
        // Lowering HP alone must not shrink the race-granted max health.
        states.SetHealth(world.Owner, 90);
        Assert.Equal((90, 130), (world.Hp[1], world.MaxHp[1]));
        states.SetHealth(world.Owner, 90, allowLowerMaxHealth: true);
        Assert.Equal((90, 90), (world.Hp[1], world.MaxHp[1]));
        // Lethal-looking writes floor at 1 HP (SetHealth never kills).
        states.SetHealth(world.Owner, -500);
        Assert.Equal((1, 90), (world.Hp[1], world.MaxHp[1]));
        states.SetHealth(world.Owner, -500, add: true);
        Assert.Equal(1, world.Hp[1]);
        // updateMaxHealth: false writes HP past the cap without raising it.
        states.SetHealth(world.Owner, 200, updateMaxHealth: false);
        Assert.Equal((200, 90), (world.Hp[1], world.MaxHp[1]));
        // Dead players are untouched.
        world.Alive.Remove(world.Owner);
        states.SetHealth(world.Owner, 10);
        Assert.Equal(200, world.Hp[1]);
    }

    [Fact]
    public void Armor_ClampsToZeroThrough250AndIgnoresDead()
    {
        states.SetArmor(world.Owner, 300, add: true);
        Assert.Equal(250, world.Armor[1]);
        states.SetArmor(world.Owner, -1000, add: true);
        Assert.Equal(0, world.Armor[1]);
        states.SetArmor(world.Owner, 42);
        Assert.Equal(42, world.Armor[1]);
        states.SetArmor(world.Owner, 999);
        Assert.Equal(250, world.Armor[1]);
        world.Alive.Remove(world.Owner);
        states.SetArmor(world.Owner, 0);
        Assert.Equal(250, world.Armor[1]);
    }

    [Fact]
    public void TimedDamageModifiers_ClampRefreshCancelsOldTimerAndExpire()
    {
        states.SetTimedDamageMultiplier(world.Owner, 99f, 5f);
        Assert.Equal(3f, states.GetDamageMultiplier(world.Owner));
        var firstTimer = world.Timers[^1].Token;

        // Refreshing replaces the effect and cancels the previous expiry timer.
        states.SetTimedDamageMultiplier(world.Owner, 0.01f, 5f);
        Assert.Equal(0.25f, states.GetDamageMultiplier(world.Owner));
        Assert.Contains(firstTimer, world.Cancelled);
        Assert.Single(states.GetOrCreate(1).Timers);

        world.LastCallback();
        Assert.Equal(1f, states.GetDamageMultiplier(world.Owner));
        Assert.Empty(states.GetOrCreate(1).Timers);

        states.SetTimedDamageAbsorb(world.Owner, 0.99f, 5f);
        Assert.Equal(0.85f, states.GetTimedDamageAbsorb(world.Owner));
        states.SetTimedDamageAbsorb(world.Owner, -1f, 5f);
        Assert.Equal(0f, states.GetTimedDamageAbsorb(world.Owner));
        world.LastCallback();
        Assert.Equal(0f, states.GetTimedDamageAbsorb(world.Owner));

        // Non-positive durations and unknown players are no-ops with neutral reads.
        states.SetTimedDamageMultiplier(world.Owner, 2f, 0f);
        states.SetTimedDamageAbsorb(world.Owner, 0.5f, -1f);
        Assert.Equal(1f, states.GetDamageMultiplier(world.Owner));
        Assert.Equal(0f, states.GetTimedDamageAbsorb(world.Stranger));
        Assert.Equal(1f, states.GetDamageMultiplier(world.Stranger));
    }

    [Fact]
    public void GodModeAndBurnImmune_TimedExpiryAndManualToggle()
    {
        states.SetGodMode(world.Owner, true);
        Assert.True(states.IsGodMode(world.Owner));
        Assert.Empty(world.Timers); // permanent: no expiry timer

        states.SetGodMode(world.Owner, true, duration: 3f);
        Assert.Single(world.Timers);
        world.LastCallback();
        Assert.False(states.IsGodMode(world.Owner));

        states.SetGodMode(world.Owner, true, duration: 3f);
        states.SetGodMode(world.Owner, false);
        Assert.False(states.IsGodMode(world.Owner));
        Assert.Contains(world.Timers[^1].Token, world.Cancelled);

        Assert.False(states.IsGodMode(world.Stranger));
        states.SetBurnImmune(world.Owner, true);
        Assert.True(states.IsBurnImmune(world.Owner));
        states.SetBurnImmune(world.Owner, false);
        Assert.False(states.IsBurnImmune(world.Owner));
        Assert.False(states.IsBurnImmune(world.Stranger));
    }

    [Fact]
    public void SchedulePlayerTimer_OneShotSelfRemovesAndRepeatStays()
    {
        int fired = 0;
        states.SchedulePlayerTimer(world.Owner, 0f, () => fired++);
        states.SchedulePlayerTimer(world.Owner, -1f, () => fired++);
        Assert.Empty(world.Timers);

        states.SchedulePlayerTimer(world.Owner, 1f, () => fired++, tag: "once");
        Assert.True(world.Timers[^1].Flags.HasFlag(TimerFlags.STOP_ON_MAPCHANGE));
        Assert.False(world.Timers[^1].Flags.HasFlag(TimerFlags.REPEAT));
        world.LastCallback();
        Assert.Equal(1, fired);
        Assert.Empty(states.GetOrCreate(1).Timers);

        states.SchedulePlayerTimer(world.Owner, 1f, () => fired++, repeat: true, tag: "loop");
        Assert.True(world.Timers[^1].Flags.HasFlag(TimerFlags.REPEAT));
        world.LastCallback();
        world.LastCallback();
        Assert.Equal(3, fired);
        Assert.Single(states.GetOrCreate(1).Timers);

        // Tag cancel is case-insensitive.
        states.CancelPlayerTimersBySlot(1, "LOOP");
        Assert.Empty(states.GetOrCreate(1).Timers);
        Assert.Contains(world.Timers[^1].Token, world.Cancelled);
    }

    [Fact]
    public void SchedulePlayerTimer_SlotReuseInvalidatesOldCallbackButNotNewOccupant()
    {
        int oldFired = 0, newFired = 0;
        states.SchedulePlayerTimer(world.Owner, 5f, () => oldFired++, tag: "burn");
        var oldCallback = world.LastCallback;
        long generationBefore = states.GetOrCreate(1).Generation;

        // A different human takes the slot without disconnect cleanup.
        world.Steam[1] = 999;
        states.SchedulePlayerTimer(world.Owner, 5f, () => newFired++, tag: "burn");
        var newCallback = world.LastCallback;
        Assert.True(states.GetOrCreate(1).Generation > generationBefore);
        Assert.Equal(2, states.GetOrCreate(1).Timers.Count);

        oldCallback();
        Assert.Equal(0, oldFired);
        Assert.Single(states.GetOrCreate(1).Timers); // only the new timer remains
        newCallback();
        Assert.Equal(1, newFired);
        Assert.Empty(states.GetOrCreate(1).Timers);
    }

    [Fact]
    public void SchedulePlayerTimer_DisconnectAndStateReplacementSkipCallback()
    {
        int fired = 0;
        states.SchedulePlayerTimer(world.Owner, 5f, () => fired++);
        var queued = world.LastCallback;
        world.Valid.Remove(world.Owner);
        queued();
        Assert.Equal(0, fired);
        Assert.Empty(states.GetOrCreate(1).Timers);
        Assert.Contains(world.Timers[^1].Token, world.Cancelled);

        world.Valid.Add(world.Owner);
        states.SchedulePlayerTimer(world.Owner, 5f, () => fired++);
        queued = world.LastCallback;
        states.ResetTransientStateBySlot(1); // state object replaced
        states.GetOrCreate(1);
        queued();
        Assert.Equal(0, fired);
    }

    [Fact]
    public void CancelPlayerTimers_IdentityScopingProtectsOtherOccupants()
    {
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "a");
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "b");

        // Another identity must not cancel the owner's timers.
        states.CancelPlayerTimersBySlot(1, "a", steamId: 999, isBot: false);
        Assert.Equal(2, states.GetOrCreate(1).Timers.Count);
        Assert.Empty(world.Cancelled);

        states.CancelPlayerTimersBySlot(1, "A", steamId: 101, isBot: false);
        Assert.Single(states.GetOrCreate(1).Timers);

        // Slot now shows a different live occupant: bare slot cancel follows
        // the live identity and therefore spares the stale timer...
        world.Steam[1] = 999;
        states.CancelPlayerTimersBySlot(1);
        Assert.Single(states.GetOrCreate(1).Timers);
        // ...but once the slot is empty, the orphan is cleaned up.
        world.Valid.Remove(world.Owner);
        states.CancelPlayerTimersBySlot(1);
        Assert.Empty(states.GetOrCreate(1).Timers);

        states.CancelPlayerTimersBySlot(63); // unknown slot: no-op
        states.CancelPlayerTimers(world.Stranger); // invalid player: no-op
    }

    [Fact]
    public void CustomData_TypedRoundTripDefaultsAndLegacyPassiveFlag()
    {
        states.SetCustomData(world.Owner, "charges", 3);
        Assert.Equal(3, states.GetCustomData<int>(world.Owner, "CHARGES")); // case-insensitive
        Assert.Equal(7, states.GetCustomData<int>(world.Owner, "missing", 7));
        Assert.Equal("fallback", states.GetCustomData<string>(world.Owner, "charges", "fallback")); // wrong type
        states.SetCustomData(world.Owner, "charges", 4);
        Assert.Equal(4, states.GetCustomData<int>(world.Owner, "charges"));
        Assert.False(states.HasAnyVictimPassives(1));

        foreach (string legacy in new[] { "evasion_chance", "damage_absorb", "spiked_carapace_max" })
        {
            var fresh = new PlayerStateManager(null!, null!) { World = world };
            fresh.SetCustomData(world.Owner, legacy, 1);
            Assert.True(fresh.HasAnyVictimPassives(1), legacy);
        }
    }

    [Fact]
    public void ResetTransientState_AliveClearsRecapDeathKeepsItRoundProcsSurvive()
    {
        var state = states.GetOrCreate(1);
        state.IsHexed = state.IsGodMode = state.IsFrozen = true;
        state.TimedSpeedEffects["slow"] = (0.2f, false);
        state.CustomData["proc"] = true;
        states.IncrementRoundProcCount(1, "save");
        states.RecordTotalDamageDealt(1, 2, 50);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { });

        states.ResetTransientState(world.Owner);
        Assert.Same(state, states.GetOrCreate(1)); // state object reused
        Assert.False(state.IsHexed || state.IsGodMode || state.IsFrozen);
        Assert.Empty(state.TimedSpeedEffects);
        Assert.Empty(state.CustomData);
        Assert.Empty(state.Timers);
        Assert.Single(world.Cancelled);
        Assert.Equal(1, states.GetRoundProcCount(1, "save"));
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(1, 2).TotalDamage);

        // Death reset: recap survives for the death handler, procs still kept.
        states.RecordTotalDamageDealt(1, 2, 33);
        world.Alive.Remove(world.Owner);
        states.ResetTransientState(world.Owner);
        Assert.Equal(33, states.GetAndClearWcsDamageRecap(1, 2).TotalDamage);
        Assert.Equal(1, states.GetRoundProcCount(1, "save"));
    }

    [Fact]
    public void ResetTransientState_DisconnectRemovesStateAndOutgoingRecap()
    {
        var state = states.GetOrCreate(1);
        states.IncrementRoundProcCount(1, "save");
        states.RecordTotalDamageDealt(2, 1, 70);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { });

        states.ResetTransientState(world.Owner, isDisconnect: true);
        Assert.NotSame(state, states.GetOrCreate(1));
        Assert.Equal(0, states.GetRoundProcCount(1, "save"));
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(2, 1).TotalDamage);
        Assert.Single(world.Cancelled);

        // Unknown slot and invalid player are no-ops.
        states.ResetTransientState(world.Stranger);
        states.ResetTransientState(null!);
    }

    [Fact]
    public void ResetBySlot_CleansDisguiseSilentHiddenAndSpawnedEntities()
    {
        var state = states.GetOrCreate(1);
        state.DisguiseProp = Token<CDynamicProp>();
        state.DisguisePropIndex = 55;
        state.SilentFootsteps = true;
        state.SilentFootstepsPawnIndex = 7;
        state.HiddenFromEnemies = true;
        state.SpawnedEntities.Add(Token<CBaseEntity>());
        state.SpawnedEntities.Add(null!);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { });
        states.RecordTotalDamageDealt(2, 1, 10);

        states.ResetTransientStateBySlot(1);
        Assert.NotSame(state, states.GetOrCreate(1));
        Assert.False(states.HasAnyCheckTransmitFilters());
        Assert.False(states.HasAnySilentFootsteps());
        Assert.False(states.IsEntityHiddenFromPlayer(55, 1));
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(2, 1).TotalDamage);

        // Resetting an empty slot still scrubs that slot as a recap attacker.
        states.RecordTotalDamageDealt(2, 9, 10);
        states.ResetTransientStateBySlot(9);
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(2, 9).TotalDamage);
    }

    [Fact]
    public void ResetAllOnMapChange_CancelsEveryTimerAndIsIdempotent()
    {
        states.SchedulePlayerTimer(world.Owner, 5f, () => { });
        states.SchedulePlayerTimer(world.Victim, 5f, () => { });
        states.IncrementRoundProcCount(1, "save");
        states.SetRewindTracking(1, true);
        var ownerState = states.GetOrCreate(1);

        states.ResetAllOnMapChange();
        Assert.Equal(2, world.Cancelled.Count);
        Assert.NotSame(ownerState, states.GetOrCreate(1));
        Assert.Equal(0, states.GetRoundProcCount(1, "save"));
        Assert.False(states.HasAnySilentFootsteps());
        Assert.False(states.HasAnyCheckTransmitFilters());

        states.ResetAllOnMapChange(); // empty: no-op, no throw
    }

    [Fact]
    public void DamageRecap_RejectsInvalidInputAndAggregatesSources()
    {
        var entry = PlayerStateManager.AggregateDamageRecap((10f, 20f, "fire"), float.NaN, float.PositiveInfinity, "  ");
        Assert.Equal((10f, 20f, "fire"), entry);
        entry = PlayerStateManager.AggregateDamageRecap(entry, -5f, -5f, null);
        Assert.Equal((10f, 20f, "fire"), entry);
        // Skill damage can never exceed the reported total.
        entry = PlayerStateManager.AggregateDamageRecap(entry, 50f, 0f, "  chain lightning ");
        Assert.Equal((60f, 60f, "chain lightning"), entry);

        states.RecordTotalDamageDealt(1, 1, 100); // self
        states.RecordTotalDamageDealt(-1, 2, 100);
        states.RecordWcsDamageDealt(1, -2, 100);
        states.RecordTotalDamageDealt(1, 2, 0);
        states.RecordWcsDamageDealt(1, 2, float.NaN);
        Assert.Equal((0f, 0f, null), states.GetAndClearWcsDamageRecap(1, 2));

        states.RecordWcsDamageDealt(1, 2, 30, "burn");
        states.RecordTotalDamageDealt(1, 2, 80);
        states.RecordWcsDamageDealt(1, 3, 5, "ice");
        // Asking for the wrong attacker returns zeroes but clears the recap.
        Assert.Equal((0f, 0f, null), states.GetAndClearWcsDamageRecap(1, 99));
        Assert.Equal((0f, 0f, null), states.GetAndClearWcsDamageRecap(1, 2));
        Assert.Equal((0f, 0f, null), states.GetAndClearWcsDamageRecap(63, 2));
    }

    [Fact]
    public void SlotQueries_UnknownSlotsAreNeutralAndSeededPassivesGate()
    {
        Assert.False(states.HasAnyVictimPassives(9));
        Assert.Equal(0, states.GetBaseEvasionChance(9));
        Assert.Equal(0, states.GetVictimEvasionChance(9));
        Assert.Equal(0, states.GetVictimDamageAbsorb(9));
        Assert.False(states.IsVoodooActive(9));
        Assert.False(states.IsHexed(9));
        Assert.False(states.IsSpiritWalking(9));
        Assert.Equal(1, states.GetIncomingDamageMultiplier(9));
        Assert.Equal(0, states.GetInfiniteAmmoChance(9));
        states.GetVictimMirror(9, out int min, out int max, out string label, out bool bypass, out string type);
        Assert.Equal((0, 0, "Spiked Carapace", false, "reflection"), (min, max, label, bypass, type));
        Assert.False(states.TryGetExplosiveMolotov(9, out _));
        Assert.False(states.TryGetPoisonSmoke(9, out _));
        Assert.False(states.TryGetDecoyTeleport(9, out _));
        Assert.False(states.IsPlayerHiddenFromEnemies(9));
        Assert.False(states.IsSilentFootsteps(9));
        Assert.False(states.IsSilentFootstepsEntity(0));
        Assert.False(states.IsSilentFootstepsEntity(-3));
        Assert.False(states.IsSilentFootstepsEntity(12));

        var target = new List<int> { 1, 2 };
        states.FillHiddenFromEnemySlots(target);
        Assert.Empty(target);
        var props = new List<(int, CDynamicProp)> { (1, Token<CDynamicProp>()) };
        states.FillActiveDisguiseProps(props);
        Assert.Empty(props);
        Assert.Empty(states.GetActiveDisguiseProps());

        // Each passive family independently opens the fast gate.
        foreach (var seed in new Action<PlayerStateManager.TransientPlayerState>[]
        {
            s => s.VictimEvasionChance = 0.1f,
            s => s.VictimDamageAbsorb = 0.1f,
            s => s.TimedDamageAbsorb = 0.1f,
            s => s.VictimMirrorMax = 1,
        })
        {
            var fresh = new PlayerStateManager(null!, null!) { World = world };
            seed(fresh.GetOrCreate(4));
            Assert.True(fresh.HasAnyVictimPassives(4));
        }
    }

    [Fact]
    public void SlotQueries_HexSpiritAmmoAndCountersFollowState()
    {
        var s = states.GetOrCreate(1);
        s.HexKnifeOnly = true;
        s.HexIncomingDamageMultiplier = 2.5f;
        Assert.False(states.IsHexKnifeOnly(1)); // knife-only requires hexed
        Assert.Equal(1, states.GetIncomingDamageMultiplier(1));
        s.IsHexed = true;
        Assert.True(states.IsHexKnifeOnly(1));
        Assert.Equal(2.5f, states.GetIncomingDamageMultiplier(1));

        s.SpiritWalkBreakOnAttack = true;
        Assert.False(states.ShouldBreakSpiritWalkOnAttack(1));
        s.IsSpiritWalking = true;
        Assert.True(states.ShouldBreakSpiritWalkOnAttack(1));

        s.PassiveInfiniteAmmoChance = 30;
        s.TimedInfiniteAmmoChance = 55;
        Assert.Equal(55, states.GetInfiniteAmmoChance(1));
        s.TimedInfiniteAmmoChance = 0;
        Assert.Equal(30, states.GetInfiniteAmmoChance(1));

        Assert.Equal(1, states.IncrementVictimEvasionCount(5));
        Assert.Equal(2, states.IncrementVictimEvasionCount(5));
        Assert.Equal(2, states.GetVictimEvasionCount(5));
        Assert.Equal(1, states.IncrementVoodooEvadedCount(5));
        Assert.Equal(1, states.GetVoodooEvadedCount(5));

        Assert.Equal(0, states.GetRoundProcCount(1, ""));
        Assert.Equal(0, states.IncrementRoundProcCount(1, null!));
        Assert.Equal(1, states.IncrementRoundProcCount(1, "Hit"));
        Assert.Equal(2, states.IncrementRoundProcCount(1, "hit")); // case-insensitive
        states.ClearAllRoundProcCounts();
        Assert.Equal(0, states.GetRoundProcCount(1, "hit"));
    }

    [Fact]
    public void NullAndInvalidPlayers_AreRejectedWithoutTouchingState()
    {
        states.GetOrCreate(1).HeadshotBlockCharges = 2;
        Assert.False(PlayerStateManager.TryGetAlivePawn(null, out _));
        states.ClearSpeedMultiplier(null!, "boots");
        states.ClearGlow(null!);
        states.AddHeadshotBlockCharges(null!, 3);
        Assert.False(states.TryConsumeHeadshotBlock(null!));
        Assert.Equal(2, states.GetOrCreate(1).HeadshotBlockCharges);
        states.CancelSpiritWalk(null!);
        states.SetTimedDamageMultiplier(null!, 2f, 5f);
        states.SetTimedDamageAbsorb(null!, 0.5f, 5f);
        Assert.Equal(1f, states.GetDamageMultiplier(null!));
        Assert.Equal(0f, states.GetTimedDamageAbsorb(null!));
        states.SetGodMode(null!, true);
        Assert.False(states.IsGodMode(null!));
        states.SetBurnImmune(null!, true);
        Assert.False(states.IsBurnImmune(null!));
        states.SetCustomData(null!, "k", 1);
        Assert.Equal(7, states.GetCustomData<int>(null!, "k", 7));
        states.CancelPlayerTimers(null!);
        int fired = 0;
        states.SchedulePlayerTimer(null!, 1f, () => fired++);
        states.SchedulePlayerTimer(world.Stranger, 1f, () => fired++);
        Assert.Empty(world.Timers);
        Assert.Equal(0, fired);
        Assert.False(states.TryGetRewindSnapshot(null!, 1f, out _));
        states.ClearRewindHistory(null!);
    }

    [Fact]
    public void RewindTracking_ToggleAndIdleTickAreSafe()
    {
        states.OnTick(); // no buffers, no states
        states.GetOrCreate(1); // idle state: nothing tick-relevant
        states.OnTick();

        states.SetRewindTracking(1, true);
        states.SetRewindTracking(1, true); // already tracked: keeps buffer
        states.SetRewindTracking(1, false);
        states.SetRewindTracking(1, false); // already off: no-op
        states.SetRewindTracking(63, false);
        // No samples were ever recorded, so there is no snapshot to return.
        Assert.False(states.TryGetRewindSnapshot(null!, 1f, out var snapshot));
        Assert.Equal(0, snapshot.Health);
    }

    [Fact]
    public void RenderAndMovementHelpers_EdgeClamps()
    {
        var s = new PlayerStateManager.TransientPlayerState
        {
            BaseSpeed = 0.05f,
            BaseGravity = 0.01f,
            BaseRenderColor = Color.FromArgb(200, 1, 2, 3),
        };
        Assert.Equal(0.1f, PlayerStateManager.ComputeEffectiveSpeed(s));
        Assert.Equal(0.05f, PlayerStateManager.ComputeGravity(s));
        s.TimedSpeedEffects["boost"] = (0.5f, true);
        Assert.Equal(0.55f, PlayerStateManager.ComputeEffectiveSpeed(s), 4);
        s.TimedRenderOverrides["cloak"] = (Color.FromArgb(0, 9, 9, 9), 1);
        Assert.Equal(Color.FromArgb(0, 9, 9, 9), PlayerStateManager.ComputeEffectiveRenderColor(s));
    }

    [Fact]
    public void StateOnlySetters_ClampStackAndExpire()
    {
        var s = states.GetOrCreate(1);
        states.SetLongjump(world.Owner, 99f);
        Assert.Equal(3.5f, s.LongjumpMultiplier);
        states.SetLongjump(world.Owner, -99f, additive: true);
        Assert.Equal(1f, s.LongjumpMultiplier);
        states.SetLongjump(world.Owner, 0.5f, additive: true);
        Assert.Equal(1.5f, s.LongjumpMultiplier);

        states.SetJetpack(world.Owner, true, thrust: 400f, duration: 2f);
        Assert.True(s.JetpackEnabled);
        Assert.Equal(400f, s.JetpackThrust);
        world.LastCallback();
        Assert.False(s.JetpackEnabled);

        states.SetFallDamageImmune(world.Owner, true);
        states.SetHeadshotImmune(world.Owner, true);
        states.SetFreezeImmune(world.Owner, true);
        Assert.True(states.IsFallDamageImmune(world.Owner));
        Assert.True(states.IsHeadshotImmune(world.Owner));
        Assert.True(states.IsFreezeImmune(world.Owner));
        states.SetFallDamageImmune(world.Owner, false);
        Assert.False(states.IsFallDamageImmune(world.Owner));
        Assert.False(states.IsHeadshotImmune(world.Stranger));

        states.AddHeadshotBlockCharges(world.Owner, 2);
        states.AddHeadshotBlockCharges(world.Owner, -5);
        Assert.Equal(0, s.HeadshotBlockCharges);
        states.AddHeadshotBlockCharges(world.Owner, 2);
        Assert.True(states.TryConsumeHeadshotBlock(world.Owner));
        Assert.True(states.TryConsumeHeadshotBlock(world.Owner));
        Assert.False(states.TryConsumeHeadshotBlock(world.Owner));

        states.SetAttackSpeed(world.Owner, 99f);
        Assert.Equal(2f, s.AttackSpeedMultiplier);
        states.SetAttackSpeed(world.Owner, 0.1f, duration: 2f);
        Assert.Equal(0.5f, s.AttackSpeedMultiplier); // timed overrides base
        world.LastCallback();
        Assert.Equal(2f, s.AttackSpeedMultiplier); // back to base after expiry

        states.SetNoRecoil(world.Owner, true, duration: 2f);
        Assert.True(s.NoRecoilEnabled);
        world.LastCallback();
        Assert.False(s.NoRecoilEnabled);

        states.SetClipMultiplier(world.Owner, 2f);
        states.SetClipMultiplier(world.Owner, 1.5f); // never lowers
        Assert.Equal(2f, s.ClipMultiplier);
        states.SetClipMultiplier(world.Owner, float.NaN);
        Assert.Equal(2f, s.ClipMultiplier);
        states.SetClipMultiplier(world.Owner, 99f);
        Assert.Equal(5f, s.ClipMultiplier);
    }

    [Fact]
    public void PassiveSetters_ClampAndResetCounters()
    {
        var s = states.GetOrCreate(1);
        states.SetBaseEvasionChance(world.Owner, 250f);
        Assert.Equal(100f, states.GetBaseEvasionChance(1));
        states.SetVictimEvasionChance(world.Owner, -5f);
        Assert.Equal(0f, states.GetVictimEvasionChance(1));
        states.SetVictimEvasionChance(world.Owner, 25f);
        Assert.True(states.HasAnyVictimPassives(1));

        states.IncrementVictimEvasionCount(1);
        states.ResetVictimEvasionCount(world.Owner);
        Assert.Equal(0, states.GetVictimEvasionCount(1));

        states.IncrementVoodooEvadedCount(1);
        states.SetVoodooActive(world.Owner, true);
        Assert.True(states.IsVoodooActive(1));
        Assert.Equal(0, states.GetVoodooEvadedCount(1)); // activation resets
        states.IncrementVoodooEvadedCount(1);
        states.SetVoodooActive(world.Owner, false);
        Assert.Equal(1, states.GetVoodooEvadedCount(1)); // deactivation keeps

        states.SetVictimDamageAbsorb(world.Owner, 2f);
        Assert.Equal(0.95f, states.GetVictimDamageAbsorb(1));
        states.SetVictimMirror(world.Owner, -3, 9, "  ", true, "fire");
        states.GetVictimMirror(1, out int min, out int max, out string label, out bool bypass, out string type);
        Assert.Equal((0, 9, "Spiked Carapace", true, "fire"), (min, max, label, bypass, type));
        states.SetUltimateImmune(world.Owner, true);
        Assert.True(states.IsUltimateImmune(1));
        Assert.Equal(25f, s.VictimEvasionChance);
    }

    [Fact]
    public void GrenadeAndAmmoSetters_PassiveTimedAndExpiry()
    {
        states.SetInfiniteAmmo(world.Owner, 30f);
        states.SetInfiniteAmmo(world.Owner, 10f); // passive keeps the strongest
        Assert.Equal(30f, states.GetInfiniteAmmoChance(1));
        states.SetInfiniteAmmo(world.Owner, 250f, durationSeconds: 2f);
        Assert.Equal(100f, states.GetInfiniteAmmoChance(1));
        world.LastCallback();
        Assert.Equal(30f, states.GetInfiniteAmmoChance(1));
        states.SetInfiniteAmmo(world.Owner, 0f); // zero clears the passive
        Assert.Equal(0f, states.GetInfiniteAmmoChance(1));

        states.SetExplosiveMolotov(world.Owner, new ExplosiveMolotovConfig(BaseDamage: 60));
        states.SetExplosiveMolotov(world.Owner, new ExplosiveMolotovConfig(BaseDamage: 90), durationSeconds: 2f);
        Assert.True(states.TryGetExplosiveMolotov(1, out var fire));
        Assert.Equal(90, fire.BaseDamage);
        world.LastCallback();
        Assert.True(states.TryGetExplosiveMolotov(1, out fire));
        Assert.Equal(60, fire.BaseDamage);
        states.SetExplosiveMolotov(world.Owner, null!);
        Assert.True(states.TryGetExplosiveMolotov(1, out fire)); // null config ignored

        states.SetPoisonSmoke(world.Owner, new PoisonSmokeConfig(DamagePerTick: 3));
        states.SetPoisonSmoke(world.Owner, new PoisonSmokeConfig(DamagePerTick: 7), durationSeconds: 2f);
        Assert.True(states.TryGetPoisonSmoke(1, out var smoke));
        Assert.Equal(7, smoke.DamagePerTick);
        world.LastCallback();
        Assert.True(states.TryGetPoisonSmoke(1, out smoke));
        Assert.Equal(3, smoke.DamagePerTick);

        states.SetDecoyTeleport(world.Owner, new DecoyTeleportConfig(true, true, 500, 0, 0, 0, ""));
        states.SetDecoyTeleport(world.Owner, new DecoyTeleportConfig(false, false, 900, 0, 0, 0, ""), durationSeconds: 2f);
        Assert.True(states.TryGetDecoyTeleport(1, out var decoy));
        Assert.Equal(900, decoy.MaxDistance);
        // Slot reused by another human before expiry: timed config must survive
        // the stale callback (identity check inside the expiry callback).
        var stale = world.LastCallback;
        world.Steam[1] = 999;
        stale();
        Assert.True(states.TryGetDecoyTeleport(1, out decoy));
        Assert.Equal(900, decoy.MaxDistance);
    }

    [Fact]
    public void Blink_HudFollowsTimerAndConsumedCastNeverReportsExpiry()
    {
        var cfg = new DecoyTeleportConfig(false, true, 900, 0, 0, 0, "") { Blink = true };
        states.SetDecoyTeleport(world.Owner, cfg, 10);
        var state = states.GetOrCreate(1);
        var start = Assert.Single(state.Timers).Start;
        var tile = Assert.Single(WCS2.Hud.EffectsHud.FromState(state, start + 3.5f).Buffs);
        Assert.Equal(("Blink", "7s", 35), (tile.Name, tile.Value, tile.Sweep));
        var pending = world.LastCallback;
        states.FinishBlink(world.Owner);
        Assert.Empty(state.Timers);
        Assert.Empty(WCS2.Hud.EffectsHud.FromState(state, start + 4).Buffs);
        pending();
        Assert.DoesNotContain("PrintChat", effects.Calls);
        states.SetDecoyTeleport(world.Owner, cfg, 10);
        world.LastCallback();
        Assert.Contains("PrintChat", effects.Calls);
        Assert.False(states.TryGetDecoyTeleport(1, out _));
    }

    [Fact]
    public void AirDash_ArmingSnapshotsAndTimedExpiry()
    {
        var s = states.GetOrCreate(1);
        s.AirDashJumpedOff = true;
        s.AirDashNextReadyAt = 99f;
        world.Alive.Remove(world.Owner); // no pawn buttons to snapshot
        states.SetAirDash(world.Owner, new AirDashConfig(Force: 700f));
        Assert.Equal(700f, s.PassiveAirDash!.Force);
        Assert.False(s.AirDashJumpedOff);
        Assert.Equal(world.Now, s.AirDashArmedAt);
        Assert.Equal(0f, s.AirDashNextReadyAt);
        Assert.Equal(-1f, s.AirDashAirSince);

        states.SetAirDash(world.Owner, new AirDashConfig(Force: 900f), durationSeconds: 2f);
        Assert.Equal(900f, s.TimedAirDash!.Force);
        world.LastCallback();
        Assert.Null(s.TimedAirDash);
        Assert.Equal(700f, s.PassiveAirDash.Force);
        states.SetAirDash(world.Owner, null!);
        Assert.Equal(700f, s.PassiveAirDash.Force);
    }

    [Fact]
    public void GlowAndDisguiseClear_ExpireAndRestoreRender()
    {
        var s = states.GetOrCreate(1);
        states.SetGlow(world.Owner, Color.Red, duration: 2f);
        Assert.True(s.IsGlowing);
        world.LastCallback();
        Assert.False(s.IsGlowing);
        states.SetGlow(world.Owner, Color.Red);
        states.ClearGlow(world.Owner);
        Assert.False(s.IsGlowing);

        s.DisguiseProp = Token<CDynamicProp>();
        s.DisguisePropIndex = 55;
        s.BaseRenderColor = Color.FromArgb(0, 255, 255, 255);
        s.HasCustomInvisibility = true;
        s.TimedRenderOverrides["cloak"] = (Color.FromArgb(10, 1, 2, 3), 1);
        world.Alive.Remove(world.Owner); // render restore applies on respawn
        states.ClearPropDisguise(world.Owner);
        Assert.Null(s.DisguiseProp);
        Assert.Equal(0u, s.DisguisePropIndex);
        Assert.Equal(255, s.BaseRenderColor.A);
        Assert.False(s.HasCustomInvisibility);
        Assert.Empty(s.TimedRenderOverrides);
        Assert.Equal(255, s.RenderColor.A);
        Assert.False(states.IsPlayerHiddenFromEnemies(1));
    }

    [Fact]
    public void CancelSpiritWalk_ClearsAllWalkState()
    {
        var s = states.GetOrCreate(1);
        s.IsSpiritWalking = s.SpiritWalkBreakOnAttack = true;
        s.SpeedMultipliers["spirit_walk"] = 1.5f;
        s.TimedRenderOverrides["spirit_walk"] = (Color.FromArgb(40, 1, 2, 3), 1);
        s.IsGodMode = true;
        world.Alive.Remove(world.Owner);
        states.CancelSpiritWalk(world.Owner);
        Assert.False(s.IsSpiritWalking || s.SpiritWalkBreakOnAttack);
        Assert.Empty(s.SpeedMultipliers);
        Assert.Empty(s.TimedRenderOverrides);
        Assert.False(s.IsGodMode);
        Assert.DoesNotContain("PlaySkillFx", effects.Calls); // dead: no exit effect

        states.CancelSpiritWalk(world.Owner); // not walking: no-op
    }

    [Fact]
    public void DeadPlayer_PawnWriteSettersLeaveStateUntouched()
    {
        var s = states.GetOrCreate(1);
        s.BaseSpeed = 1.2f;
        world.Alive.Remove(world.Owner);
        states.SetSpeed(world.Owner, 0.5f);
        states.SetSpeed(world.Owner, 0.5f, duration: 2f, source: "slow");
        states.SetSpeedMultiplier(world.Owner, "boots", 2f, duration: 2f);
        states.SetGravity(world.Owner, 0.5f, duration: 2f);
        states.SetGravityMultiplier(world.Owner, "sock", 0.5f, duration: 2f);
        states.SetColor(world.Owner, 1, 2, 3, 40, duration: 2f);
        states.SetInvisibility(world.Owner, 0);
        states.SetFreeze(world.Owner, true, duration: 2f);
        states.SetMoveType(world.Owner, MoveType_t.MOVETYPE_FLY);
        states.SetNoBlock(world.Owner, true);
        states.SetScale(world.Owner, 1.5f, durationSeconds: 2f);
        states.SetHexChicken(world.Owner, 5f);
        states.SetSpiritWalk(world.Owner, 5f, 1.5f, 40, true, Color.Blue);
        states.AddTemporaryHealth(world.Owner, 50, 5f, "aura");
        states.SetPropDisguise(world.Owner, "models/chicken/chicken.vmdl");
        states.SetClipMultiplier(world.Owner, 3f);
        states.OnPlayerJump(world.Owner);
        states.OnWeaponFire(world.Owner);
        states.Cleanse(world.Owner);
        states.ReapplyRenderState(world.Owner);
        Assert.Equal(1.2f, s.BaseSpeed);
        Assert.Empty(s.TimedSpeedEffects);
        Assert.Empty(s.SpeedMultipliers);
        Assert.Empty(s.TimedGravityOverrides);
        Assert.Empty(s.GravityMultipliers);
        Assert.Empty(s.TimedRenderOverrides);
        Assert.False(s.IsFrozen || s.HasCustomMoveType || s.NoBlockEnabled || s.IsHexed || s.IsSpiritWalking);
        Assert.Empty(s.TempHealthBonuses);
        Assert.Null(s.DisguiseProp);
        Assert.Equal(1f, s.ClipMultiplier);
        Assert.Empty(world.Timers);
    }

    [Fact]
    public void InvalidPlayer_StateOnlySettersCreateNothing()
    {
        states.SetLongjump(world.Stranger, 2f);
        states.SetJetpack(world.Stranger, true);
        states.SetFallDamageImmune(world.Stranger, true);
        states.SetAttackSpeed(world.Stranger, 2f);
        states.SetNoRecoil(world.Stranger, true);
        states.SetInfiniteAmmo(world.Stranger, 50f);
        states.SetExplosiveMolotov(world.Stranger, new ExplosiveMolotovConfig());
        states.SetBaseEvasionChance(world.Stranger, 50f);
        states.SetVoodooActive(world.Stranger, true);
        states.SetVictimMirror(world.Stranger, 1, 2, "x", false, "fire");
        states.SetUltimateImmune(world.Stranger, true);
        states.SetSilentFootsteps(world.Stranger, true);
        states.TrackSpawnedEntity(world.Stranger, null!);
        Assert.Equal(0f, states.GetInfiniteAmmoChance(3));
        Assert.False(states.HasAnyVictimPassives(3));
        Assert.False(states.TryGetExplosiveMolotov(3, out _));
        Assert.False(states.IsUltimateImmune(3));
        Assert.False(states.IsSilentFootsteps(3));
        Assert.Empty(world.Timers);
    }

    [Fact]
    public void Rewind_SamplesOnTickAndSnapshotClampsAge()
    {
        states.SetRewindTracking(1, true);
        world.Now = 10f;
        states.OnTick(); // first sample at t=10
        world.Now = 10.1f;
        states.OnTick(); // inside the 0.25s sample interval: no new sample
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 1f, out _)); // too young
        world.Hp[1] = 55;
        world.Now = 11f;
        states.OnTick(); // second sample at t=11
        Assert.True(states.TryGetRewindSnapshot(world.Owner, 1f, out var snapshot));
        Assert.Equal(10f, snapshot.Timestamp);
        Assert.Equal(80, snapshot.Health);
        Assert.Equal(10f, snapshot.Origin.X);
        // Age is clamped to at least 0.25s, so this returns the t=11 sample.
        world.Now = 11.3f;
        Assert.True(states.TryGetRewindSnapshot(world.Owner, 0f, out snapshot));
        Assert.Equal(11f, snapshot.Timestamp);
        Assert.Equal(55, snapshot.Health);

        states.ClearRewindHistory(world.Owner);
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 1f, out _));
        states.SetRewindTracking(1, false);
        world.Now = 12f;
        states.OnTick();
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 1f, out _));
    }
}
