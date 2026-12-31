using System.Drawing;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills;
using WCS2.Skills.Primitives;

namespace WCS2.Core;

// Owns all per-player transient gameplay state (layered speed/gravity/render/scale overrides,
// combat immunities, prop disguises, victim passives, timers, and rewind history) and enforces
// tick-level CS2 physics and movement invariants on the 64Hz server tick.
public sealed class PlayerStateManager : IPlayerStateManager
{
    internal readonly record struct InternalRewindSample(
        float Timestamp,
        System.Numerics.Vector3 Origin,
        System.Numerics.Vector3 Angles,
        int Health);

    // Fixed-capacity circular buffer holding up to 12s of 0.25s position/angle/HP samples per player
    internal sealed class RewindRingBuffer
    {
        private readonly InternalRewindSample[] _buffer = new InternalRewindSample[MaxRewindSnapshots];
        private int _head;
        private int _count;

        public int Count => _count;

        public void Clear()
        {
            _head = 0;
            _count = 0;
        }

        public void Push(in InternalRewindSample sample)
        {
            _buffer[_head] = sample;
            _head = (_head + 1) % MaxRewindSnapshots;
            if (_count < MaxRewindSnapshots) _count++;
        }

        // Returns the sample closest to targetTime, requiring at least 0.25s of elapsed history
        public bool TryGetClosest(float now, float targetTime, out InternalRewindSample best)
        {
            best = default;
            if (_count == 0) return false;
            int start = (_head - _count + MaxRewindSnapshots) % MaxRewindSnapshots;
            best = _buffer[start];
            float bestDiff = MathF.Abs(best.Timestamp - targetTime);
            for (int i = 1; i < _count; i++)
            {
                ref readonly var s = ref _buffer[(start + i) % MaxRewindSnapshots];
                float diff = MathF.Abs(s.Timestamp - targetTime);
                if (diff < bestDiff)
                {
                    best = s;
                    bestDiff = diff;
                }
            }
            return now - best.Timestamp >= 0.25f;
        }
    }

    // A player-scoped timer plus the identity that scheduled it, so slot reuse can never let
    // an old timer act on (or cancel) the new occupant's timers.
    internal readonly record struct PlayerTimerEntry(
        string? Tag,
        CounterStrikeSharp.API.Modules.Timers.Timer Timer,
        ulong SteamId,
        bool IsBot,
        long Generation, float Start = 0, float Duration = 0, float DamageRate = 0, bool Poison = false);

    // Per-slot mutable container for all active buffs, overrides, immunities, and tracked resources
    internal sealed class TransientPlayerState
    {
        // Layered speed, gravity, and jump overrides
        public float BaseSpeed { get; set; } = 1.0f;
        public float AdditiveSpeed { get; set; } = 0f;
        public float EffectiveSpeed { get; set; } = 1.0f;
        public bool HasCustomSpeed { get; set; }
        public Dictionary<string, (float Value, bool Additive)> TimedSpeedEffects { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> SpeedMultipliers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public float BaseGravity { get; set; } = 1.0f;
        public bool HasCustomGravity { get; set; }
        public Dictionary<string, float> TimedGravityOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> GravityMultipliers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public float TargetGravity { get; set; } = 1.0f;
        public bool WasOnLadder { get; set; }
        public float LongjumpMultiplier { get; set; } = 1.0f;

        // Visual, FOV, scale, and movetype overrides
        public Color BaseRenderColor { get; set; } = Color.FromArgb(255, 255, 255, 255);
        public Dictionary<string, (Color Color, long Order)> TimedRenderOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Color RenderColor { get; set; } = Color.FromArgb(255, 255, 255, 255);
        public bool HasCustomRender { get; set; }
        public (uint Pawn, int Argb)? PendingRenderReset { get; set; }
        public bool HasCustomInvisibility { get; set; }
        public bool IsGlowing { get; set; }
        public bool HasCustomFov { get; set; }
        public bool HasCustomScale { get; set; }
        // Survives death until a live reset. The engine can reuse a scaled pawn.
        public uint? ScaledPawn { get; set; }
        public bool HasCustomMoveType { get; set; }

        // Combat modifiers, status immunities, footsteps, and weapon handling
        public float TimedDamageMultiplier { get; set; } = 1.0f;
        public float TimedDamageAbsorb { get; set; } = 0f;
        public bool IsFrozen { get; set; }
        public bool IsGodMode { get; set; }
        public bool FallDamageImmune { get; set; }
        public bool HeadshotImmune { get; set; }
        public int HeadshotBlockCharges { get; set; }
        public bool BurnImmune { get; set; }
        public bool FreezeImmune { get; set; }
        public bool SilentFootsteps { get; set; }
        public uint SilentFootstepsPawnIndex { get; set; }
        public bool JetpackEnabled { get; set; }
        public float JetpackThrust { get; set; } = 320f;
        public bool NoBlockEnabled { get; set; }
        public float BaseAttackSpeedMultiplier { get; set; } = 1.0f;
        public float? TimedAttackSpeedMultiplier { get; set; }
        public float AttackSpeedMultiplier => TimedAttackSpeedMultiplier ?? BaseAttackSpeedMultiplier;
        public bool NoRecoilEnabled { get; set; }
        public nint CachedNoRecoilWeaponHandle { get; set; }
        public CCSWeaponBase? CachedNoRecoilWeapon { get; set; }
        public nint CachedMovementServicesHandle { get; set; }
        public CCSPlayer_MovementServices? CachedMovementServices { get; set; }

        // Scale, ammo, special abilities, and visibility/disguise state
        public float Scale { get; set; } = 1.0f;
        public float BaseScale { get; set; } = 1.0f;
        public float PassiveInfiniteAmmoChance { get; set; } = 0f;
        public float TimedInfiniteAmmoChance { get; set; } = 0f;
        public ExplosiveMolotovConfig? PassiveExplosiveMolotov { get; set; }
        public ExplosiveMolotovConfig? TimedExplosiveMolotov { get; set; }
        public PoisonSmokeConfig? PassivePoisonSmoke { get; set; }
        public PoisonSmokeConfig? TimedPoisonSmoke { get; set; }
        public DecoyTeleportConfig? PassiveDecoyTeleport { get; set; }
        public DecoyTeleportConfig? TimedDecoyTeleport { get; set; }
        public bool IsHexed { get; set; }
        public bool HexKnifeOnly { get; set; }
        public float HexIncomingDamageMultiplier { get; set; } = 1.0f;
        public bool IsSpiritWalking { get; set; }
        public bool SpiritWalkBreakOnAttack { get; set; }
        public Dictionary<string, int> TempHealthBonuses { get; } = new(StringComparer.OrdinalIgnoreCase);
        // Net HP/max-HP/armor granted by PlayerSpawn effects (race spawn actions,
        // spawn skills, spawn items) during the current life. A same-life reset
        // (race switch, skill reset/refund, prestige) removes exactly this
        // contribution before the new loadout is applied, so spawn bonuses can
        // neither stack across race cycles nor heal for free. Cleared without
        // subtraction on death/spawn, where the engine resets the pawn anyway.
        public int SpawnHealthDelta { get; set; }
        public int SpawnMaxHealthDelta { get; set; }
        public int SpawnArmorDelta { get; set; }
        // Once-per-life spawn grants already consumed (weapon grants, chance
        // attempts for spawn weapon skills, immediate restocks). Preserved
        // across same-life resets so race cycling cannot re-grant them;
        // cleared on death/spawn/disconnect with the rest of the life state.
        public Dictionary<string, int> SpawnGrantCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public AirDashConfig? PassiveAirDash { get; set; }
        public AirDashConfig? TimedAirDash { get; set; }
        public ulong AirDashPrevButtons { get; set; }
        public bool AirDashJumpedOff { get; set; }
        public float AirDashAirSince { get; set; } = -1f;
        public float AirDashArmedAt { get; set; }
        public float AirDashNextReadyAt { get; set; }
        public bool HiddenFromEnemies { get; set; }
        public CDynamicProp? DisguiseProp { get; set; }
        public uint DisguisePropIndex { get; set; }

        // Fast typed victim passive state (avoids CustomData boxing on every bullet hit)
        public float BaseEvasionChance { get; set; }
        public float VictimEvasionChance { get; set; }
        public int VictimEvasionCount { get; set; }
        public bool VoodooActive { get; set; }
        public int VoodooEvadedCount { get; set; }
        public float VictimDamageAbsorb { get; set; }
        public string VictimMirrorType { get; set; } = "reflection";
        public bool VictimMirrorBypass { get; set; }
        public int VictimMirrorMin { get; set; }
        public int VictimMirrorMax { get; set; }
        public string VictimMirrorLabel { get; set; } = "Spiked Carapace";
        public bool UltimateImmune { get; set; }
        public bool HasLegacyVictimPassive { get; set; }

        // Owner identity of the player this state belongs to; Generation increments when a
        // different player starts using a state whose cleanup was missed, invalidating old timers.
        public ulong OwnerSteamId { get; set; }
        public bool OwnerIsBot { get; set; }
        public bool HasOwner { get; set; }
        public long Generation { get; set; }
        public float ClipMultiplier { get; set; } = 1.0f;
        public Dictionary<uint, int> PendingShots { get; } = new();
        public Dictionary<uint, (int Clip, int Reserve)> LastAmmoByWeaponHandle { get; } = new();
        public List<PlayerTimerEntry> Timers { get; } = new();
        // Tracked with entity identity for deferred-removal re-checks.
        public List<(CBaseEntity Entity, uint Index, uint Handle)> SpawnedEntities { get; } = new();
        public Dictionary<string, object?> CustomData { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> RoundProcCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, (float SkillDamage, float TotalDamage, string? LastSource)> WcsDamageByAttacker { get; } = new();
    }

    /// <summary>
    /// Hard safety-net ceiling for pawn health and max health. The strongest
    /// stock combination (Barbarian spawn HP + Gem of Life + capped heals/temp
    /// HP) stays well below 300, so 500 never clips legitimate play; it only
    /// bounds config mistakes and any remaining stacking vector.
    /// </summary>
    public const int MaxHealthCap = 500;

    private const int MaxRewindSnapshots = 48; // 12 seconds at 0.25s intervals
    private const float RewindSampleInterval = 0.25f;

    internal SkillWorld World { get; init; } = SkillWorld.Live;
    private readonly BasePlugin _plugin;
    private readonly Dictionary<int, TransientPlayerState> _states = new();
    // Cached OnTick snapshot (audit low): rebuilt only when states are
    // added/removed instead of allocating _states.ToArray() every tick.
    private (int Slot, TransientPlayerState State)[] _tickSnapshot = [];
    private int _statesVersion;
    private int _tickSnapshotVersion = -1;
    private readonly Dictionary<int, RewindRingBuffer> _rewindBuffers = new();
    private readonly Dictionary<uint, int> _entityHiddenFromSlot = new();
    private readonly HashSet<int> _silentPawnIndices = new();
    // Reused scratch vector to avoid managed allocations on jump, jetpack, and air-dash ticks
    private readonly Vector _scratchVelocity = new(0f, 0f, 0f);
    // O(1) active-feature counters allow CheckTransmit and sound-filter hooks to short-circuit when unused
    private int _hiddenFromEnemiesCount;
    private int _activeDisguiseCount;
    private int _silentFootstepsCount;
    private int _silentUnindexedCount;
    private long _renderOverrideSeq;
    private float _nextRewindSampleTime;

    private readonly IEffectsService _effects;

    public PlayerStateManager(BasePlugin plugin, IEffectsService effects)
    {
        _effects = effects;
        _plugin = plugin;
    }

    // --- State Access & Lifecycle Resets ---

    internal TransientPlayerState? HudState(int slot, ulong owner)
        => _states.TryGetValue(slot, out var state) && (!state.HasOwner || state.OwnerSteamId == owner) ? state : null;

    internal void DescribePeriodicEffect(int slot, string tag, float duration, float rate, bool poison)
    {
        if (!_states.TryGetValue(slot, out var state)) return;
        int i = state.Timers.FindLastIndex(timer => timer.Tag == tag);
        if (i >= 0) state.Timers[i] = state.Timers[i] with { Duration = duration, DamageRate = rate, Poison = poison };
    }

    internal TransientPlayerState GetOrCreate(int slot)
    {
        if (!_states.TryGetValue(slot, out var s))
        {
            s = new TransientPlayerState();
            _states[slot] = s;
            _statesVersion++;
        }
        return s;
    }

    public static bool TryGetAlivePawn(CCSPlayerController? player, out CCSPlayerPawn pawn)
    {
        pawn = null!;
        if (player == null || !player.IsValid || !player.PawnIsAlive) return false;
        var p = player.PlayerPawn?.Value;
        if (p == null || !p.IsValid || p.LifeState != (byte)LifeState_t.LIFE_ALIVE) return false;
        pawn = p;
        return true;
    }

    private void SetHiddenFromEnemies(TransientPlayerState state, bool hidden)
    {
        if (state.HiddenFromEnemies == hidden) return;
        state.HiddenFromEnemies = hidden;
        if (hidden)
            _hiddenFromEnemiesCount++;
        else if (_hiddenFromEnemiesCount > 0)
            _hiddenFromEnemiesCount--;
    }

    private void ClearSilentFootstepsInternal(TransientPlayerState state)
    {
        if (!state.SilentFootsteps) return;
        state.SilentFootsteps = false;
        if (_silentFootstepsCount > 0)
            _silentFootstepsCount--;
        if (state.SilentFootstepsPawnIndex > 0)
        {
            _silentPawnIndices.Remove((int)state.SilentFootstepsPawnIndex);
            state.SilentFootstepsPawnIndex = 0;
        }
        else if (_silentUnindexedCount > 0)
        {
            _silentUnindexedCount--;
        }
    }

    public void ResetAllOnMapChange()
    {
        foreach (var state in _states.Values)
        {
            foreach (var entry in state.Timers)
            {
                try { World.Cancel(entry.Timer); } catch { }
            }
            state.Timers.Clear();
            state.SpawnedEntities.Clear();
            state.DisguiseProp = null;
            state.DisguisePropIndex = 0;
        }
        _states.Clear();
        _statesVersion++;
        _rewindBuffers.Clear();
        _entityHiddenFromSlot.Clear();
        _silentPawnIndices.Clear();
        _hiddenFromEnemiesCount = 0;
        _activeDisguiseCount = 0;
        _silentFootstepsCount = 0;
        _silentUnindexedCount = 0;
        _nextRewindSampleTime = 0f;
    }

    public void ResetTransientStateBySlot(int slot)
    {
        _rewindBuffers.Remove(slot);
        RemoveAttackerFromDamageRecaps(slot);
        if (!_states.TryGetValue(slot, out var state)) return;
        foreach (var entry in state.Timers)
        {
            try { World.Cancel(entry.Timer); } catch { }
        }
        state.Timers.Clear();

        foreach (var (ent, index, handle) in state.SpawnedEntities)
            World.RemoveTrackedEntity(ent, index, handle);
        state.SpawnedEntities.Clear();
        ClearPropDisguiseInternal(state);
        SetHiddenFromEnemies(state, false);
        ClearSilentFootstepsInternal(state);
        _states.Remove(slot);
        _statesVersion++;
    }

    internal static bool MatchesOldRender((uint Pawn, int Argb)? pending, uint pawn, Color current) =>
        pending is { } old && old.Pawn == pawn && current.A < 255 && old.Argb == current.ToArgb();

    /// <summary>
    /// Clears transient modifiers. With <paramref name="sameLife"/> (race switch,
    /// skill reset/refund, prestige while alive) temporary HP and the current
    /// life's spawn HP/armor contribution are subtracted from the pawn first, so
    /// re-applying the new loadout cannot stack bonuses or heal for free. On
    /// death/spawn the contribution is only forgotten: the engine has already
    /// reset the pawn, and subtracting would punish the fresh life.
    /// </summary>
    public void ResetTransientState(CCSPlayerController player, bool isDisconnect = false, bool sameLife = false)
    {
        if (player == null || !World.EntityValid(player)) return;
        int slot = World.Slot(player);
        _rewindBuffers.Remove(slot);
        if (!_states.TryGetValue(slot, out var state)) return;

        // 1. Kill all player-scoped timers
        foreach (var entry in state.Timers)
        {
            try { World.Cancel(entry.Timer); } catch { }
        }
        state.Timers.Clear();

        // 2. Remove tracked spawned entities (props/wards/etc.)
        foreach (var (ent, index, handle) in state.SpawnedEntities)
            World.RemoveTrackedEntity(ent, index, handle);
        state.SpawnedEntities.Clear();

        // 3. Remove prop disguise and update O(1) filter counters
        ClearPropDisguiseInternal(state);
        SetHiddenFromEnemies(state, false);
        ClearSilentFootstepsInternal(state);

        // 4. Reset modified properties only on valid (and for pawn properties, alive) pawns
        if (!isDisconnect && World.EntityValid(player))
        {
            if (state.HasCustomFov)
                World.WriteFov(player, 90);

            if (World.Pawn(player) is { } pawn && World.PawnEntityAlive(pawn))
            {
                if (state.HasCustomSpeed)
                    World.WriteVelocityModifier(pawn, 1.0f);

                if (state.HasCustomGravity)
                    World.WriteGravity(pawn, 1.0f);

                if (state.IsFrozen || state.HasCustomMoveType
                    || World.MoveTypeOf(pawn) == MoveType_t.MOVETYPE_NONE
                    || World.MoveTypeOf(pawn) == MoveType_t.MOVETYPE_FLY
                    || World.MoveTypeOf(pawn) == MoveType_t.MOVETYPE_NOCLIP)
                {
                    ApplyMoveType(pawn, MoveType_t.MOVETYPE_WALK);
                }

                if (state.NoBlockEnabled && World.HasCollision(pawn))
                    World.WriteCollisionGroup(pawn, (byte)CollisionGroup.COLLISION_GROUP_PLAYER);

                if (state.ScaledPawn is uint scaledPawn
                    ? World.HasPawnHandle(player, out uint currentPawn) && currentPawn == scaledPawn
                    : state.HasCustomScale || MathF.Abs(state.Scale - 1.0f) > 0.001f)
                {
                    ApplyScale(pawn, 1.0f);
                }
                state.ScaledPawn = null;

                if (state.HasCustomRender || (World.HasPawnHandle(player, out uint pawnRaw) && MatchesOldRender(state.PendingRenderReset, pawnRaw, World.RenderOf(pawn))))
                {
                    ApplyRenderToPlayerAndGear(pawn, Color.FromArgb(255, 255, 255, 255));
                }

                state.PendingRenderReset = null;
                if (state.IsGlowing)
                    ApplyGlow(pawn, false, Color.FromArgb(0, 0, 0, 0));
            }
            else if (state.HasCustomRender && state.RenderColor.A < 255 && World.HasPawnHandle(player, out uint deadRaw))
            {
                // Death clears the effect before spawn. Never write to the corpse.
                state.PendingRenderReset = (deadRaw, state.RenderColor.ToArgb());
            }
        }

        if (isDisconnect)
        {
            RemoveAttackerFromDamageRecaps(slot);
            _states.Remove(slot);
            _statesVersion++;
        }
        else
        {
            bool alive = World.TryLivePawn(player, out var livePawn);
            if (sameLife && alive)
            {
                RevertLifeHealthBonuses(state, livePawn);
                // SpawnGrantCounts deliberately survive: consumed once-per-life
                // weapon/restock grants stay consumed across the switch.
            }
            else
            {
                ClearLifeHealthBonuses(state);
                state.SpawnGrantCounts.Clear();
            }
            ResetModifiers(state, alive);
        }
    }

    // Subtracts temporary HP (Soul Harvest, Archon form, ...) and the spawn
    // HP/armor contribution from a living pawn. Their expiry timers were
    // already cancelled above, so without this the bonus HP would become
    // permanent and re-applying spawn effects would stack on top of it.
    // HP floors at 1: removing a bonus must never kill the player.
    private void RevertLifeHealthBonuses(TransientPlayerState state, CCSPlayerPawn pawn)
    {
        int tempHp = 0;
        foreach (int bonus in state.TempHealthBonuses.Values)
            tempHp += Math.Max(0, bonus);

        if (tempHp != 0 || state.SpawnHealthDelta != 0 || state.SpawnMaxHealthDelta != 0)
        {
            int newHp = Math.Clamp(World.HealthOf(pawn) - tempHp - state.SpawnHealthDelta, 1, MaxHealthCap);
            int newMax = Math.Clamp(World.MaxHealthOf(pawn) - state.SpawnMaxHealthDelta, 1, MaxHealthCap);
            World.WriteHealth(pawn, newHp);
            if (newMax != World.MaxHealthOf(pawn))
                World.WriteMaxHealth(pawn, newMax);
        }

        if (state.SpawnArmorDelta != 0)
            World.WriteArmor(pawn, Math.Clamp(World.ArmorOf(pawn) - state.SpawnArmorDelta, 0, 250));

        ClearLifeHealthBonuses(state);
    }

    private static void ClearLifeHealthBonuses(TransientPlayerState state)
    {
        state.SpawnHealthDelta = 0;
        state.SpawnMaxHealthDelta = 0;
        state.SpawnArmorDelta = 0;
    }

    /// <summary>Records HP/max-HP granted by a PlayerSpawn effect this life (see TransientPlayerState).</summary>
    public void RecordSpawnHealth(CCSPlayerController player, int healthDelta, int maxHealthDelta)
    {
        if (player == null || !World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        state.SpawnHealthDelta += healthDelta;
        state.SpawnMaxHealthDelta += maxHealthDelta;
    }

    /// <summary>Records armor granted by a PlayerSpawn effect this life (see TransientPlayerState).</summary>
    public void RecordSpawnArmor(CCSPlayerController player, int armorDelta)
    {
        if (player == null || !World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).SpawnArmorDelta += armorDelta;
    }

    /// <summary>How many times a once-per-life spawn grant was consumed this life.</summary>
    public int SpawnGrantCount(CCSPlayerController player, string grantKey)
    {
        if (player == null || !World.EntityValid(player)) return 0;
        return _states.TryGetValue(World.Slot(player), out var state)
            ? state.SpawnGrantCounts.GetValueOrDefault(grantKey)
            : 0;
    }

    /// <summary>True once a spawn grant reached its per-life allowance (default: once).</summary>
    public bool IsSpawnGrantConsumed(CCSPlayerController player, string grantKey, int maxGrants = 1)
        => SpawnGrantCount(player, grantKey) >= Math.Max(1, maxGrants);

    /// <summary>Marks one consumption of a once-per-life spawn grant.</summary>
    public void RecordSpawnGrant(CCSPlayerController player, string grantKey)
    {
        if (player == null || !World.EntityValid(player)) return;
        var counts = GetOrCreate(World.Slot(player)).SpawnGrantCounts;
        counts[grantKey] = counts.GetValueOrDefault(grantKey) + 1;
    }

    internal static void ResetModifiers(TransientPlayerState state, bool alive)
    {
        // Reset fields in place to reuse the slot's TransientPlayerState and its collections
        state.HasOwner = false;
        state.BaseSpeed = 1.0f;
        state.AdditiveSpeed = 0f;
        state.EffectiveSpeed = 1.0f;
        state.HasCustomSpeed = false;
        state.TimedSpeedEffects.Clear();
        state.SpeedMultipliers.Clear();
        state.BaseGravity = 1.0f;
        state.HasCustomGravity = false;
        state.TimedGravityOverrides.Clear();
        state.GravityMultipliers.Clear();
        state.TargetGravity = 1.0f;
        state.WasOnLadder = false;
        state.LongjumpMultiplier = 1.0f;
        state.BaseRenderColor = Color.FromArgb(255, 255, 255, 255);
        state.TimedRenderOverrides.Clear();
        state.RenderColor = Color.FromArgb(255, 255, 255, 255);
        state.HasCustomRender = false;
        state.HasCustomInvisibility = false;
        state.IsGlowing = false;
        state.HasCustomFov = false;
        state.HasCustomScale = false;
        state.HasCustomMoveType = false;
        state.TimedDamageMultiplier = 1.0f;
        state.TimedDamageAbsorb = 0f;
        state.IsFrozen = false;
        state.IsGodMode = false;
        state.FallDamageImmune = false;
        state.HeadshotImmune = false;
        state.HeadshotBlockCharges = 0;
        state.BurnImmune = false;
        state.FreezeImmune = false;
        state.JetpackEnabled = false;
        state.NoBlockEnabled = false;
        state.BaseAttackSpeedMultiplier = 1.0f;
        state.TimedAttackSpeedMultiplier = null;
        state.NoRecoilEnabled = false;
        state.CachedNoRecoilWeaponHandle = 0;
        state.CachedNoRecoilWeapon = null;
        state.CachedMovementServicesHandle = 0;
        state.CachedMovementServices = null;
        state.Scale = 1.0f;
        state.BaseScale = 1.0f;
        state.PassiveInfiniteAmmoChance = 0f;
        state.TimedInfiniteAmmoChance = 0f;
        state.PassiveExplosiveMolotov = null;
        state.TimedExplosiveMolotov = null;
        state.PassivePoisonSmoke = null;
        state.TimedPoisonSmoke = null;
        state.PassiveDecoyTeleport = null;
        state.TimedDecoyTeleport = null;
        state.IsHexed = false;
        state.HexKnifeOnly = false;
        state.HexIncomingDamageMultiplier = 1.0f;
        state.IsSpiritWalking = false;
        state.SpiritWalkBreakOnAttack = false;
        // Temp HP and spawn HP/armor deltas were already reverted (same-life
        // reset) or forgotten (death/spawn) by ResetTransientState.
        state.TempHealthBonuses.Clear();
        state.PassiveAirDash = null;
        state.TimedAirDash = null;
        state.AirDashPrevButtons = 0UL;
        state.AirDashJumpedOff = false;
        state.AirDashAirSince = -1f;
        state.AirDashArmedAt = 0f;
        state.AirDashNextReadyAt = 0f;
        state.BaseEvasionChance = 0f;
        state.VictimEvasionChance = 0f;
        state.VictimEvasionCount = 0;
        state.VoodooActive = false;
        state.VoodooEvadedCount = 0;
        state.VictimDamageAbsorb = 0f;
        state.VictimMirrorType = "reflection";
        state.VictimMirrorBypass = false;
        state.VictimMirrorMin = 0;
        state.VictimMirrorMax = 0;
        state.VictimMirrorLabel = "Spiked Carapace";
        state.UltimateImmune = false;
        state.HasLegacyVictimPassive = false;
        state.ClipMultiplier = 1.0f;
        state.LastAmmoByWeaponHandle.Clear();
        state.PendingShots.Clear();
        state.CustomData.Clear();
        // Clear kill-recap damage history on alive resets (spawn/race-change/skill-reset) while
        // preserving it across death resets so OnPlayerDeath can read and clear it cleanly.
        if (alive)
            state.WcsDamageByAttacker.Clear();
        // Intentionally preserve state.RoundProcCounts across non-disconnect resets (revives/race-change/skill-reset);
        // RoundProcCounts is cleared at EventRoundStart (ClearAllRoundProcCounts), map change, and disconnect.
    }

    private void RemoveAttackerFromDamageRecaps(int attackerSlot)
    {
        foreach (var st in _states.Values)
            st.WcsDamageByAttacker.Remove(attackerSlot);
    }

    // --- Health & Armor ---

    public void SetClipMultiplier(CCSPlayerController player, float multiplier)
    {
        if (!World.TryLivePawn(player, out _)) return;
        float clamped = float.IsFinite(multiplier) ? Math.Clamp(multiplier, 1.0f, 5.0f) : 1.0f;
        var st = GetOrCreate(World.Slot(player));
        st.ClipMultiplier = MathF.Max(st.ClipMultiplier, clamped);
    }

    public void SetHealth(CCSPlayerController player, int value, bool add = false, bool updateMaxHealth = true, bool allowLowerMaxHealth = false)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        // Global safety-net cap (see MaxHealthCap); long math so extreme
        // config values cannot overflow past the clamp.
        long desired = add ? (long)World.HealthOf(pawn) + value : value;
        int newHp = (int)Math.Clamp(desired, 1L, MaxHealthCap);
        bool setMax = updateMaxHealth && (newHp > World.MaxHealthOf(pawn)
            || (allowLowerMaxHealth && newHp != World.MaxHealthOf(pawn)));
        World.WriteHealth(pawn, newHp, setMax);
    }

    /// <summary>Writes max health independently of current health, clamped to [1, MaxHealthCap].</summary>
    public void SetMaxHealth(CCSPlayerController player, int value)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        int clamped = Math.Clamp(value, 1, MaxHealthCap);
        if (clamped != World.MaxHealthOf(pawn))
            World.WriteMaxHealth(pawn, clamped);
    }

    public void SetArmor(CCSPlayerController player, int value, bool add = false, bool giveHelmet = false)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        int newArmor = add ? World.ArmorOf(pawn) + value : value;
        World.WriteArmor(pawn, Math.Clamp(newArmor, 0, 250));

        if (giveHelmet)
            World.WriteHelmet(pawn);
    }

    // --- Layered Speed & Gravity Overrides ---

    public void SetSpeed(CCSPlayerController player, float value, bool additive = false, float duration = 0f, string? source = null)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));

        if (duration > 0f)
        {
            string timerTag = source ?? "speed_temp";
            CancelPlayerTimers(player, timerTag);

            state.TimedSpeedEffects[timerTag] = (value, additive);
            ApplySpeed(pawn, state);

            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.TimedSpeedEffects.Remove(timerTag)) return;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                    ApplySpeed(livePawn, st);
            }, repeat: false, tag: timerTag);
        }
        else
        {
            if (additive)
                state.AdditiveSpeed += value;
            else
                state.BaseSpeed = Math.Max(0.1f, value);
            ApplySpeed(pawn, state);
        }
    }

    public void SetSpeedMultiplier(CCSPlayerController player, string source, float multiplier, float duration = 0f)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));

        string timerTag = $"spd_mult_{source}";
        CancelPlayerTimers(player, timerTag);

        state.SpeedMultipliers[source] = Math.Clamp(multiplier, 0.1f, 3.0f);
        ApplySpeed(pawn, state);

        if (duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.SpeedMultipliers.Remove(source)) return;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                    ApplySpeed(livePawn, st);
            }, repeat: false, tag: timerTag);
        }
    }

    public void ClearSpeedMultiplier(CCSPlayerController player, string source)
    {
        if (player == null || !World.EntityValid(player) || string.IsNullOrWhiteSpace(source)) return;
        CancelPlayerTimers(player, $"spd_mult_{source}");
        if (!_states.TryGetValue(World.Slot(player), out var state)) return;
        if (!state.SpeedMultipliers.Remove(source)) return;
        if (World.TryLivePawn(player, out var pawn))
            ApplySpeed(pawn, state);
    }

    // Resolves layered speed: (lowest timed absolute set OR base+additive) + timed additives, then all named multipliers
    internal static float ComputeEffectiveSpeed(TransientPlayerState state)
    {
        float speed = state.BaseSpeed + state.AdditiveSpeed;
        float? lowestSet = null;
        float timedAdditive = 0f;

        foreach (var (val, isAdd) in state.TimedSpeedEffects.Values)
        {
            if (isAdd)
            {
                timedAdditive += val;
            }
            else
            {
                float clamped = Math.Max(0.1f, val);
                lowestSet = lowestSet.HasValue ? Math.Min(lowestSet.Value, clamped) : clamped;
            }
        }

        if (lowestSet.HasValue)
            speed = lowestSet.Value;

        speed = Math.Max(0.1f, speed + timedAdditive);

        foreach (float mult in state.SpeedMultipliers.Values)
            speed *= mult;
        return Math.Clamp(speed, 0.1f, 3.0f);
    }

    private void ApplySpeed(CCSPlayerPawn pawn, TransientPlayerState state)
    {
        float effective = ComputeEffectiveSpeed(state);
        float previous = state.EffectiveSpeed;
        state.EffectiveSpeed = effective;
        state.HasCustomSpeed = true;

        // A modifier below both normal speed and our old cap can be hit tagging.
        // Spirit Walk clears tagging immediately. WCS slows are already part of effective.
        float current = World.VelocityModifierOf(pawn);
        if (!state.IsSpiritWalking && current < 1f && current < previous && current < effective) return;
        World.WriteVelocityModifier(pawn, effective);
    }

    // Resolves layered gravity: lowest active timed override (or BaseGravity) scaled by all named multipliers
    private void RecomputeAndApplyGravity(CCSPlayerPawn pawn, TransientPlayerState state)
    {
        state.TargetGravity = ComputeGravity(state);
        state.HasCustomGravity = true;
        ApplyGravity(pawn, state.TargetGravity);
    }

    internal static float ComputeGravity(TransientPlayerState state)
    {
        float effective = state.BaseGravity;
        if (state.TimedGravityOverrides.Count > 0)
        {
            effective = state.TimedGravityOverrides.Values.Min();
        }
        foreach (float mult in state.GravityMultipliers.Values)
            effective *= mult;
        return Math.Clamp(effective, 0.05f, 4.0f);
    }

    public void SetGravityMultiplier(CCSPlayerController player, string source, float multiplier, float duration = 0f)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));

        string timerTag = $"grav_mult_{source}";
        CancelPlayerTimers(player, timerTag);

        state.GravityMultipliers[source] = Math.Clamp(multiplier, 0.1f, 4.0f);
        RecomputeAndApplyGravity(pawn, state);

        if (duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.GravityMultipliers.Remove(source)) return;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                    RecomputeAndApplyGravity(livePawn, st);
            }, repeat: false, tag: timerTag);
        }
    }

    public void SetGravity(CCSPlayerController player, float scale, float duration = 0f, string? source = null)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        float clamped = Math.Clamp(scale, 0.05f, 4.0f);
        string tag = source ?? "gravity_temp";

        CancelPlayerTimers(player, tag);

        if (duration > 0f)
        {
            state.TimedGravityOverrides[tag] = clamped;
            RecomputeAndApplyGravity(pawn, state);

            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.TimedGravityOverrides.Remove(tag)) return;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                    RecomputeAndApplyGravity(livePawn, st);
            }, repeat: false, tag: tag);
        }
        else
        {
            state.TimedGravityOverrides.Remove(tag);
            state.BaseGravity = clamped;
            RecomputeAndApplyGravity(pawn, state);
        }
    }

    private void ApplyGravity(CCSPlayerPawn pawn, float scale) => World.WriteGravity(pawn, scale);

    // --- Longjump ---

    public void SetLongjump(CCSPlayerController player, float multiplier, bool additive = false)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        state.LongjumpMultiplier = additive
            ? Math.Clamp(state.LongjumpMultiplier + multiplier, 1.0f, 3.5f)
            : Math.Clamp(multiplier, 1.0f, 3.5f);
    }

    public void OnPlayerJump(CCSPlayerController player)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(World.Slot(player), out var state)) return;
        if (state.LongjumpMultiplier <= 1.01f) return;

        var vel = World.Velocity(pawn);
        _scratchVelocity.X = vel.X * state.LongjumpMultiplier;
        _scratchVelocity.Y = vel.Y * state.LongjumpMultiplier;
        _scratchVelocity.Z = vel.Z;
        World.Move(pawn, null, null, _scratchVelocity);
    }

    // --- Render Color, Invisibility & Glow ---

    public void SetInvisibility(CCSPlayerController player, int alpha, int r = 255, int g = 255, int b = 255, float duration = 0f, string? source = null)
    {
        int clampedAlpha = Math.Clamp(alpha, 0, 255);
        // Preserve stronger passive invisibility when stacking base/passive sources (e.g. race cloak + Cloak of Shadows)
        if (duration <= 0f && string.IsNullOrEmpty(source) && World.TryLivePawn(player, out _))
        {
            var state = GetOrCreate(World.Slot(player));
            if (state.HasCustomInvisibility)
                clampedAlpha = Math.Min(state.BaseRenderColor.A, clampedAlpha);
            if (clampedAlpha < 255)
                state.HasCustomInvisibility = true;
        }
        SetColor(player, r, g, b, clampedAlpha, duration, source ?? "invis_temp");
    }

    // Combines the lowest alpha (strongest invisibility) with the RGB tint of the most recent timed override
    internal static Color ComputeEffectiveRenderColor(TransientPlayerState state)
    {
        int minAlpha = state.BaseRenderColor.A;
        Color tint = state.BaseRenderColor;
        long latestOrder = -1;

        foreach (var (c, order) in state.TimedRenderOverrides.Values)
        {
            if (c.A < minAlpha)
                minAlpha = c.A;
            if (order > latestOrder)
            {
                latestOrder = order;
                tint = c;
            }
        }

        return Color.FromArgb(minAlpha, tint.R, tint.G, tint.B);
    }

    // Recomputes render color, toggles enemy CheckTransmit hiding at alpha == 0 (when undisguised), and updates pawn + gear
    private void UpdateEffectiveRender(TransientPlayerState state, CCSPlayerPawn? pawn)
    {
        state.RenderColor = ComputeEffectiveRenderColor(state);
        state.HasCustomRender = true;
        SetHiddenFromEnemies(state, state.RenderColor.A == 0 && state.DisguiseProp == null);
        if (World.PawnEntityAlive(pawn))
            ApplyRenderToPlayerAndGear(pawn!, state.RenderColor);
    }

    public void SetColor(CCSPlayerController player, int r, int g, int b, int a = 255, float duration = 0f, string? source = null)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        var color = Color.FromArgb(
            Math.Clamp(a, 0, 255),
            Math.Clamp(r, 0, 255),
            Math.Clamp(g, 0, 255),
            Math.Clamp(b, 0, 255));

        string key = string.IsNullOrWhiteSpace(source) ? "render_temp" : source;

        if (duration > 0f)
        {
            CancelPlayerTimers(player, key);
            state.TimedRenderOverrides[key] = (color, ++_renderOverrideSeq);
            UpdateEffectiveRender(state, pawn);

            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.TimedRenderOverrides.Remove(key)) return;
                var p = World.Find(slot);
                World.TryLivePawn(p, out var livePawn);
                UpdateEffectiveRender(st, livePawn);
            }, repeat: false, tag: key);
        }
        else
        {
            state.BaseRenderColor = color;
            if (state.TimedRenderOverrides.Remove(key))
                CancelPlayerTimers(player, key);
            UpdateEffectiveRender(state, pawn);
        }
    }

    private void ApplyGlow(CCSPlayerPawn pawn, bool enabled, Color color) => World.WriteGlow(pawn, enabled, color);

    public void SetGlow(CCSPlayerController player, Color color, float duration = 0f)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "glow_temp");

        state.IsGlowing = true;
        ApplyGlow(pawn, true, color);

        if (duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                st.IsGlowing = false;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                    ApplyGlow(livePawn, false, Color.FromArgb(0, 0, 0, 0));
            }, repeat: false, tag: "glow_temp");
        }
    }

    public void ClearGlow(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player)) return;
        CancelPlayerTimers(player, "glow_temp");
        if (_states.TryGetValue(World.Slot(player), out var st))
            st.IsGlowing = false;
        if (World.TryLivePawn(player, out var pawn))
            ApplyGlow(pawn, false, Color.FromArgb(0, 0, 0, 0));
    }

    // --- Timed Damage Modifiers & Render Re-application ---

    public void SetTimedDamageMultiplier(CCSPlayerController player, float multiplier, float duration)
    {
        if (player == null || !World.EntityValid(player) || duration <= 0f) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "dmg_mult_temp");
        state.TimedDamageMultiplier = Math.Clamp(multiplier, 0.25f, 3.0f);

        int slot = World.Slot(player);
        SchedulePlayerTimer(player, duration, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedDamageMultiplier = 1.0f;
        }, repeat: false, tag: "dmg_mult_temp");
    }

    public float GetDamageMultiplier(CCSPlayerController player)
        => player != null && World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st)
            ? st.TimedDamageMultiplier
            : 1.0f;

    public void SetTimedDamageAbsorb(CCSPlayerController player, float absorb, float duration)
    {
        if (player == null || !World.EntityValid(player) || duration <= 0f) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "dmg_absorb_temp");
        state.TimedDamageAbsorb = Math.Clamp(absorb, 0f, 0.85f);

        int slot = World.Slot(player);
        SchedulePlayerTimer(player, duration, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedDamageAbsorb = 0f;
        }, repeat: false, tag: "dmg_absorb_temp");
    }

    public float GetTimedDamageAbsorb(CCSPlayerController player)
        => player != null && World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st)
            ? st.TimedDamageAbsorb
            : 0f;

    // Re-syncs custom render color (including newly equipped weapons/wearables) and speed after spawn/equip events
    public void ReapplyRenderState(CCSPlayerController player)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(World.Slot(player), out var state)) return;
        if (state.HasCustomRender && (state.RenderColor.A < 255 || state.RenderColor.R < 255 || state.RenderColor.G < 255 || state.RenderColor.B < 255))
        {
            ApplyRenderToPlayerAndGear(pawn, state.RenderColor);
        }
        if (state.HasCustomSpeed)
        {
            ApplySpeed(pawn, state);
        }
    }

    private void ApplyRenderToPlayerAndGear(CCSPlayerPawn pawn, Color color)
    {
        World.WriteRender(pawn, color);
        foreach (var gear in World.GearEntities(pawn))
            World.WriteRender(gear, color);
    }

    // --- Movement, Freeze, GodMode & Immunities ---

    public void Cleanse(CCSPlayerController player)
    {
        if (!World.TryLivePawn(player, out var pawn) || !_states.TryGetValue(World.Slot(player), out var state)) return;
        if (state.IsFrozen) SetFreeze(player, false);
        foreach (var tag in state.Timers.Select(t => t.Tag).Where(t =>
            t != null && (t.StartsWith("dot_") || t.StartsWith("burn_tick_"))).Distinct().ToArray())
            CancelPlayerTimers(player, tag);
        foreach (var key in state.SpeedMultipliers.Keys.Where(k =>
            k.StartsWith("aura_slow_") || k == "poison_smoke" ||
            (state.SpeedMultipliers[k] < 1 && state.Timers.Any(t => t.Tag == $"spd_mult_{k}"))).ToArray())
            ClearSpeedMultiplier(player, key);
        foreach (var (tag, effect) in state.TimedSpeedEffects.ToArray())
        {
            if (effect.Value >= (effect.Additive ? 0 : 1)) continue;
            CancelPlayerTimers(player, tag);
            state.TimedSpeedEffects.Remove(tag);
        }
        CancelPlayerTimers(player, "guard_is_frozen");
        state.CustomData.Remove("is_frozen");
        if (state.CustomData.Remove("wcs2.cleanse_guards", out var keys) && keys is HashSet<string> guards)
            foreach (var key in guards)
            {
                CancelPlayerTimers(player, $"guard_{key}");
                state.CustomData.Remove(key);
            }
        ApplySpeed(pawn, state);
    }

    public void SetFreeze(CCSPlayerController player, bool frozen, float duration = 0f)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        if (frozen && state.FreezeImmune) return;

        CancelPlayerTimers(player, "freeze_temp");
        state.IsFrozen = frozen;
        ApplyMoveType(pawn, frozen ? MoveType_t.MOVETYPE_NONE : MoveType_t.MOVETYPE_WALK);

        if (frozen && duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                var p = World.Find(slot);
                if (!World.TryLivePawn(p, out var livePawn)) return;
                if (_states.TryGetValue(slot, out var st) && st.IsFrozen)
                {
                    st.IsFrozen = false;
                    ApplyMoveType(livePawn, MoveType_t.MOVETYPE_WALK);
                }
            }, repeat: false, tag: "freeze_temp");
        }
    }

    public void SetMoveType(CCSPlayerController player, MoveType_t moveType)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        GetOrCreate(World.Slot(player)).HasCustomMoveType = true;
        ApplyMoveType(pawn, moveType);
    }

    private void ApplyMoveType(CCSPlayerPawn pawn, MoveType_t moveType) => World.WriteMoveType(pawn, moveType);

    public void SetGodMode(CCSPlayerController player, bool enabled, float duration = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "godmode_temp");
        state.IsGodMode = enabled;

        if (enabled && duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.IsGodMode = false;
            }, repeat: false, tag: "godmode_temp");
        }
    }

    public bool IsGodMode(CCSPlayerController player)
        => World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st) && st.IsGodMode;

    public void SetJetpack(CCSPlayerController player, bool enabled, float thrust = 320f, float duration = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "jetpack_temp");
        state.JetpackEnabled = enabled;
        state.JetpackThrust = thrust;

        if (enabled && duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.JetpackEnabled = false;
            }, repeat: false, tag: "jetpack_temp");
        }
    }

    public void SetFallDamageImmune(CCSPlayerController player, bool immune)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).FallDamageImmune = immune;
    }

    public bool IsFallDamageImmune(CCSPlayerController player)
        => World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st) && st.FallDamageImmune;

    public void SetHeadshotImmune(CCSPlayerController player, bool immune)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).HeadshotImmune = immune;
    }

    public bool IsHeadshotImmune(CCSPlayerController player)
        => World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st) && st.HeadshotImmune;

    public void AddHeadshotBlockCharges(CCSPlayerController player, int charges)
    {
        if (player == null || !World.EntityValid(player)) return;
        var st = GetOrCreate(World.Slot(player));
        st.HeadshotBlockCharges = Math.Max(0, st.HeadshotBlockCharges + charges);
    }

    public bool TryConsumeHeadshotBlock(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player)) return false;
        if (!_states.TryGetValue(World.Slot(player), out var st) || st.HeadshotBlockCharges <= 0)
            return false;
        st.HeadshotBlockCharges--;
        return true;
    }

    /// <summary>
    /// Pure aggregation helper updating a per-(victim, attacker) damage recap entry with
    /// total damage and/or WCS skill damage and latest skill source name.
    /// </summary>
    public static (float SkillDamage, float TotalDamage, string? LastSource) AggregateDamageRecap(
        (float SkillDamage, float TotalDamage, string? LastSource) current,
        float addedSkillDamage,
        float addedTotalDamage,
        string? sourceName)
    {
        float nextSkill = current.SkillDamage + (addedSkillDamage > 0f && float.IsFinite(addedSkillDamage) ? addedSkillDamage : 0f);
        float nextTotal = current.TotalDamage + (addedTotalDamage > 0f && float.IsFinite(addedTotalDamage) ? addedTotalDamage : 0f);
        if (nextTotal < nextSkill)
            nextTotal = nextSkill;
        string? nextSource = !string.IsNullOrWhiteSpace(sourceName) ? sourceName.Trim() : current.LastSource;
        return (nextSkill, nextTotal, nextSource);
    }

    public void RecordTotalDamageDealt(int victimSlot, int attackerSlot, float totalDamage)
    {
        if (victimSlot < 0 || attackerSlot < 0 || victimSlot == attackerSlot || totalDamage <= 0f || !float.IsFinite(totalDamage)) return;
        var st = GetOrCreate(victimSlot);
        st.WcsDamageByAttacker.TryGetValue(attackerSlot, out var cur);
        st.WcsDamageByAttacker[attackerSlot] = AggregateDamageRecap(cur, addedSkillDamage: 0f, addedTotalDamage: totalDamage, sourceName: null);
    }

    public void RecordWcsDamageDealt(int victimSlot, int attackerSlot, float wcsBonusDamage, string? sourceName = null)
    {
        if (victimSlot < 0 || attackerSlot < 0 || victimSlot == attackerSlot || wcsBonusDamage <= 0f || !float.IsFinite(wcsBonusDamage)) return;
        var st = GetOrCreate(victimSlot);
        st.WcsDamageByAttacker.TryGetValue(attackerSlot, out var cur);
        st.WcsDamageByAttacker[attackerSlot] = AggregateDamageRecap(cur, addedSkillDamage: wcsBonusDamage, addedTotalDamage: 0f, sourceName: sourceName);
    }

    public (float TotalWcsDamage, float TotalDamage, string? LastSource) GetAndClearWcsDamageRecap(int victimSlot, int attackerSlot)
    {
        if (!_states.TryGetValue(victimSlot, out var st) || st.WcsDamageByAttacker.Count == 0)
            return (0f, 0f, null);

        var result = st.WcsDamageByAttacker.TryGetValue(attackerSlot, out var entry)
            ? entry
            : (0f, 0f, (string?)null);
        st.WcsDamageByAttacker.Clear();
        return result;
    }

    public void SetBurnImmune(CCSPlayerController player, bool immune)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).BurnImmune = immune;
    }

    public bool IsBurnImmune(CCSPlayerController player)
        => World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st) && st.BurnImmune;

    public void SetFreezeImmune(CCSPlayerController player, bool immune)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).FreezeImmune = immune;
    }

    public bool IsFreezeImmune(CCSPlayerController player)
        => World.EntityValid(player) && _states.TryGetValue(World.Slot(player), out var st) && st.FreezeImmune;

    // --- Silent Footsteps, Cash, Collision & Weapon Modifiers ---

    // Indexes the player's pawn entity index for O(1) footstep sound suppression (or defers indexing if pawn isn't spawned yet)
    public void SetSilentFootsteps(CCSPlayerController player, bool enabled)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        if (!enabled)
        {
            ClearSilentFootstepsInternal(state);
            return;
        }

        uint pawnIdx = World.PawnIndexOf(player);
        if (!state.SilentFootsteps)
        {
            state.SilentFootsteps = true;
            _silentFootstepsCount++;
            state.SilentFootstepsPawnIndex = pawnIdx;
            if (pawnIdx > 0)
                _silentPawnIndices.Add((int)pawnIdx);
            else
                _silentUnindexedCount++;
        }
        else if (pawnIdx > 0 && state.SilentFootstepsPawnIndex != pawnIdx)
        {
            if (state.SilentFootstepsPawnIndex > 0)
                _silentPawnIndices.Remove((int)state.SilentFootstepsPawnIndex);
            else if (_silentUnindexedCount > 0)
                _silentUnindexedCount--;
            state.SilentFootstepsPawnIndex = pawnIdx;
            _silentPawnIndices.Add((int)pawnIdx);
        }
    }

    public bool IsSilentFootsteps(int slot)
        => _states.TryGetValue(slot, out var st) && st.SilentFootsteps;

    public bool HasAnySilentFootsteps() => _silentFootstepsCount > 0;

    /// <summary>
    /// O(1) check whether a UserMessage 208 source_entity_index belongs to an active silent-footsteps pawn.
    /// Avoids entity marshaling for non-silent players.
    /// </summary>
    public bool IsSilentFootstepsEntity(int entityIndex)
    {
        if (_silentFootstepsCount <= 0 || entityIndex <= 0)
            return false;

        if (_silentPawnIndices.Contains(entityIndex))
            return true;

        if (_silentUnindexedCount <= 0)
            return false;

        // Rare fallback if SetSilentFootsteps(true) was called before the player's pawn was initialized
        foreach (var (slot, st) in _states)
        {
            if (!st.SilentFootsteps || st.SilentFootstepsPawnIndex > 0) continue;
            var p = World.Find(slot);
            uint pawnIndex = p != null && World.EntityValid(p) ? World.PawnIndexOf(p) : 0u;
            if (pawnIndex > 0)
            {
                st.SilentFootstepsPawnIndex = pawnIndex;
                _silentPawnIndices.Add((int)pawnIndex);
                if (_silentUnindexedCount > 0) _silentUnindexedCount--;
                if ((int)pawnIndex == entityIndex) return true;
            }
        }
        return false;
    }

    public void SetCash(CCSPlayerController player, int amount, bool add = true)
    {
        if (!World.EntityValid(player) || World.CashAccount(player) is not { } cur) return;
        World.WriteCash(player, Math.Clamp(add ? cur + amount : amount, 0, 16000));
    }

    public void SetNoBlock(CCSPlayerController player, bool enabled)
    {
        if (!World.TryLivePawn(player, out var pawn) || !World.HasCollision(pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        state.NoBlockEnabled = enabled;
        World.WriteCollisionGroup(pawn, (byte)(enabled
            ? CollisionGroup.COLLISION_GROUP_DISSOLVING
            : CollisionGroup.COLLISION_GROUP_PLAYER));
    }

    public void SetAttackSpeed(CCSPlayerController player, float multiplier, float duration = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        float clamped = Math.Clamp(multiplier, 0.5f, 2.0f);
        CancelPlayerTimers(player, "attackspeed_temp");

        if (duration > 0f)
        {
            state.TimedAttackSpeedMultiplier = clamped;
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.TimedAttackSpeedMultiplier = null;
            }, repeat: false, tag: "attackspeed_temp");
        }
        else
        {
            state.BaseAttackSpeedMultiplier = clamped;
            state.TimedAttackSpeedMultiplier = null;
        }
    }

    public void SetNoRecoil(CCSPlayerController player, bool enabled, float duration = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "norecoil_temp");
        state.NoRecoilEnabled = enabled;

        if (enabled && duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.NoRecoilEnabled = false;
            }, repeat: false, tag: "norecoil_temp");
        }
    }

    // Schema FOV bounds (audit low): CS2 FOV outside this range is invalid.
    internal static uint ClampFov(uint fov) => Math.Clamp(fov, 30u, 160u);

    public void SetFov(CCSPlayerController player, uint fov, float duration = 0f)
    {
        if (!World.EntityValid(player)) return;
        fov = ClampFov(fov);
        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "fov_temp");
        state.HasCustomFov = fov != 90;
        World.WriteFov(player, fov);

        if (float.IsFinite(duration) && duration > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.HasCustomFov = false;
                var p = World.Find(slot);
                if (p != null && World.EntityValid(p))
                    World.WriteFov(p, 90);
            }, repeat: false, tag: "fov_temp");
        }
    }

    public void SetScale(CCSPlayerController player, float scale, float durationSeconds = 0f)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        float clamped = Math.Clamp(scale, 0.4f, 2.0f);
        var state = GetOrCreate(World.Slot(player));

        CancelPlayerTimers(player, "scale_temp");
        state.Scale = clamped;
        state.HasCustomScale = true;
        if (durationSeconds <= 0f)
        {
            state.BaseScale = clamped;
        }
        ApplyScale(pawn, clamped);
        state.ScaledPawn = World.HasPawnHandle(player, out uint raw) ? raw : null;

        if (durationSeconds > 0f)
        {
            int slot = World.Slot(player);
            SchedulePlayerTimer(player, durationSeconds, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                float restore = st.BaseScale;
                st.Scale = restore;
                if (MathF.Abs(restore - 1.0f) <= 0.001f)
                    st.HasCustomScale = false;
                var p = World.Find(slot);
                if (World.TryLivePawn(p, out var livePawn))
                {
                    ApplyScale(livePawn, restore);
                    if (!st.HasCustomScale) st.ScaledPawn = null;
                }
            }, repeat: false, tag: "scale_temp");
        }
    }

    private void ApplyScale(CCSPlayerPawn pawn, float scale) => World.WriteScale(pawn, scale);

    // --- Infinite Ammo, Round Proc Counters & Special Abilities ---

    public void SetInfiniteAmmo(CCSPlayerController player, float chancePercent, float durationSeconds = 0f)
    {
        if (!World.EntityValid(player)) return;
        float clamped = Math.Clamp(chancePercent, 0f, 100f);
        var state = GetOrCreate(World.Slot(player));

        if (durationSeconds <= 0f)
        {
            state.PassiveInfiniteAmmoChance = clamped <= 0f
                ? 0f
                : MathF.Max(state.PassiveInfiniteAmmoChance, clamped);
            return;
        }

        CancelPlayerTimers(player, "infinite_ammo_temp");
        state.TimedInfiniteAmmoChance = clamped;
        int slot = World.Slot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedInfiniteAmmoChance = 0f;
        }, repeat: false, tag: "infinite_ammo_temp");
    }

    public float GetInfiniteAmmoChance(int slot)
    {
        if (!_states.TryGetValue(slot, out var st)) return 0f;
        return MathF.Max(st.PassiveInfiniteAmmoChance, st.TimedInfiniteAmmoChance);
    }

    public int GetRoundProcCount(int slot, string key)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        if (_states.TryGetValue(slot, out var st) && st.RoundProcCounts.TryGetValue(key, out int count))
            return count;
        return 0;
    }

    public int IncrementRoundProcCount(int slot, string key)
    {
        if (string.IsNullOrEmpty(key)) return 0;
        var st = GetOrCreate(slot);
        int next = st.RoundProcCounts.TryGetValue(key, out int cur) ? cur + 1 : 1;
        st.RoundProcCounts[key] = next;
        return next;
    }

    public void ClearAllRoundProcCounts()
    {
        foreach (var st in _states.Values)
            st.RoundProcCounts.Clear();
    }

    public void SetExplosiveMolotov(CCSPlayerController player, ExplosiveMolotovConfig config, float durationSeconds = 0f)
    {
        if (!World.EntityValid(player) || config == null) return;
        var state = GetOrCreate(World.Slot(player));

        if (durationSeconds <= 0f)
        {
            state.PassiveExplosiveMolotov = config;
            return;
        }

        CancelPlayerTimers(player, "explosive_molotov_temp");
        state.TimedExplosiveMolotov = config;
        int slot = World.Slot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedExplosiveMolotov = null;
        }, repeat: false, tag: "explosive_molotov_temp");
    }

    public bool TryGetExplosiveMolotov(int slot, out ExplosiveMolotovConfig config)
    {
        if (_states.TryGetValue(slot, out var st))
        {
            var active = st.TimedExplosiveMolotov ?? st.PassiveExplosiveMolotov;
            if (active != null)
            {
                config = active;
                return true;
            }
        }
        config = null!;
        return false;
    }

    public void SetPoisonSmoke(CCSPlayerController player, PoisonSmokeConfig config, float durationSeconds = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));

        if (durationSeconds <= 0f)
        {
            state.PassivePoisonSmoke = config;
            return;
        }

        CancelPlayerTimers(player, "poison_smoke_temp");
        state.TimedPoisonSmoke = config;
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            var live = World.Find(slot);
            if (live == null || !World.EntityValid(live) || World.IsBot(live) != isBot || (!isBot && World.SteamId(live) != steamId))
                return;
            if (_states.TryGetValue(slot, out var st))
                st.TimedPoisonSmoke = null;
        }, repeat: false, tag: "poison_smoke_temp");
    }

    public bool TryGetPoisonSmoke(int slot, out PoisonSmokeConfig config)
    {
        if (_states.TryGetValue(slot, out var st))
        {
            var active = st.TimedPoisonSmoke ?? st.PassivePoisonSmoke;
            if (active.HasValue)
            {
                config = active.Value;
                return true;
            }
        }
        config = default;
        return false;
    }

    public void SetDecoyTeleport(CCSPlayerController player, DecoyTeleportConfig config, float durationSeconds = 0f)
    {
        if (!World.EntityValid(player)) return;
        var state = GetOrCreate(World.Slot(player));

        if (durationSeconds <= 0f)
        {
            state.PassiveDecoyTeleport = config;
            return;
        }

        CancelPlayerTimers(player, "decoy_teleport_temp");
        state.TimedDecoyTeleport = config;
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            var live = World.Find(slot);
            if (live == null || !World.EntityValid(live) || World.IsBot(live) != isBot || (!isBot && World.SteamId(live) != steamId))
                return;
            if (_states.TryGetValue(slot, out var st))
                st.TimedDecoyTeleport = null;
        }, repeat: false, tag: "decoy_teleport_temp");
    }

    public bool TryGetDecoyTeleport(int slot, out DecoyTeleportConfig config)
    {
        if (_states.TryGetValue(slot, out var st))
        {
            var active = st.TimedDecoyTeleport ?? st.PassiveDecoyTeleport;
            if (active.HasValue)
            {
                config = active.Value;
                return true;
            }
        }
        config = default;
        return false;
    }

    public void SetHexChicken(
        CCSPlayerController player,
        float durationSeconds,
        float incomingDamageMultiplier = 1.0f,
        bool knifeOnly = true,
        string? chickenModel = null)
    {
        if (!World.TryLivePawn(player, out var pawn) || float.IsNaN(durationSeconds) || durationSeconds <= 0f) return;

        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "hex_chicken");

        string modelPath = WCS2.Services.EffectsService.IsSafeResourcePath(chickenModel, ".vmdl")
            ? chickenModel!.Trim()
            : "models/chicken/chicken.vmdl";
        SetPropDisguise(player, modelPath);

        state.IsHexed = true;
        state.HexKnifeOnly = knifeOnly;
        state.HexIncomingDamageMultiplier = Math.Clamp(incomingDamageMultiplier, 1.0f, 3.0f);

        if (knifeOnly)
        {
            World.EnforceKnife(pawn);
            if (!World.IsBot(player))
                World.ExecuteClientCommand(player, "slot3");
        }

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            var live = World.Find(slot);
            if (live == null || !World.EntityValid(live) || World.IsBot(live) != isBot || (!isBot && World.SteamId(live) != steamId))
                return;
            if (_states.TryGetValue(slot, out var st))
            {
                st.IsHexed = false;
                st.HexKnifeOnly = false;
                st.HexIncomingDamageMultiplier = 1.0f;
            }
            ClearPropDisguise(live);
        }, repeat: false, tag: "hex_chicken");
    }

    public bool IsHexed(int slot)
        => _states.TryGetValue(slot, out var st) && st.IsHexed;

    public bool IsHexKnifeOnly(int slot)
        => _states.TryGetValue(slot, out var st) && st.IsHexed && st.HexKnifeOnly;

    public float GetIncomingDamageMultiplier(int slot)
        => _states.TryGetValue(slot, out var st) && st.IsHexed ? st.HexIncomingDamageMultiplier : 1.0f;

    public void SetSpiritWalk(
        CCSPlayerController player,
        float durationSeconds,
        float speedMultiplier,
        int alpha,
        bool breakOnAttack,
        Color tintColor)
    {
        if (!World.TryLivePawn(player, out _) || durationSeconds <= 0f) return;

        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, "spirit_walk");

        state.IsSpiritWalking = true;
        state.SpiritWalkBreakOnAttack = breakOnAttack;

        SetSpeedMultiplier(player, "spirit_walk", Math.Clamp(speedMultiplier, 0.5f, 2.5f), durationSeconds);
        SetGodMode(player, true, durationSeconds);
        SetNoBlock(player, true);
        SetInvisibility(player, Math.Clamp(alpha, 0, 255), tintColor.R, tintColor.G, tintColor.B, durationSeconds, source: "spirit_walk");

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            var live = World.Find(slot);
            if (live == null || !World.EntityValid(live) || World.IsBot(live) != isBot || (!isBot && World.SteamId(live) != steamId))
                return;
            CancelSpiritWalk(live, silent: true);
        }, repeat: false, tag: "spirit_walk");
    }

    public bool IsSpiritWalking(int slot)
        => _states.TryGetValue(slot, out var st) && st.IsSpiritWalking;

    public bool ShouldBreakSpiritWalkOnAttack(int slot)
        => _states.TryGetValue(slot, out var st) && st.IsSpiritWalking && st.SpiritWalkBreakOnAttack;

    public void CancelSpiritWalk(CCSPlayerController player, bool silent = false)
    {
        if (player == null || !World.EntityValid(player)) return;
        if (!_states.TryGetValue(World.Slot(player), out var state) || !state.IsSpiritWalking) return;

        state.IsSpiritWalking = false;
        state.SpiritWalkBreakOnAttack = false;

        CancelPlayerTimers(player, "spirit_walk");
        ClearSpeedMultiplier(player, "spirit_walk");

        if (state.TimedRenderOverrides.Remove("spirit_walk"))
        {
            World.TryLivePawn(player, out var pawn);
            UpdateEffectiveRender(state, pawn);
        }

        SetGodMode(player, false);
        SetNoBlock(player, false);
        if (World.PawnAlive(player) && World.PlayerOrigin(player) is { } exit)
            _effects.PlaySkillFx(SkillFx.Spirit, exit, player);
    }

    public void AddTemporaryHealth(CCSPlayerController player, int bonusHp, float durationSeconds, string tag)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        if (bonusHp <= 0 || durationSeconds <= 0f) return;

        string key = string.IsNullOrWhiteSpace(tag) ? "default" : tag;
        string timerTag = $"temphp_{key}";

        var state = GetOrCreate(World.Slot(player));
        CancelPlayerTimers(player, timerTag);

        state.TempHealthBonuses.TryGetValue(key, out int previousBonus);
        // Store only the bonus that actually fits under the global HP cap, so
        // expiry/cleanup subtracts exactly what was granted.
        int baseHp = World.HealthOf(pawn) - previousBonus;
        int effectiveBonus = Math.Clamp(bonusHp, 0, Math.Max(0, MaxHealthCap - baseHp));
        int delta = effectiveBonus - previousBonus;
        if (effectiveBonus > 0)
            state.TempHealthBonuses[key] = effectiveBonus;
        else
            state.TempHealthBonuses.Remove(key);

        if (delta != 0)
            World.WriteHealth(pawn, Math.Clamp(World.HealthOf(pawn) + delta, 1, MaxHealthCap));

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            var live = World.Find(slot);
            if (live == null || !World.EntityValid(live) || World.IsBot(live) != isBot || (!isBot && World.SteamId(live) != steamId))
                return;
            if (!_states.TryGetValue(slot, out var st)) return;
            if (!st.TempHealthBonuses.Remove(key, out int amt) || amt <= 0) return;

            if (World.TryLivePawn(live, out var livePawn))
                World.WriteHealth(livePawn, Math.Max(1, World.HealthOf(livePawn) - amt));
        }, repeat: false, tag: timerTag);
    }

    // Arms passive or timed air-dash and snapshots current buttons so holding Jump at activation doesn't misfire
    public void SetAirDash(CCSPlayerController player, AirDashConfig config, float durationSeconds = 0f)
    {
        if (!World.EntityValid(player) || config == null) return;
        var state = GetOrCreate(World.Slot(player));

        ulong initButtons = 0UL;
        if (World.TryLivePawn(player, out var pawn) && World.MovementButtonState(pawn) is { } buttons)
            initButtons = buttons;

        state.AirDashPrevButtons = initButtons;
        state.AirDashJumpedOff = false;
        state.AirDashAirSince = -1f;
        state.AirDashArmedAt = World.Time;
        state.AirDashNextReadyAt = 0f;

        if (durationSeconds <= 0f)
        {
            state.PassiveAirDash = config;
            return;
        }

        CancelPlayerTimers(player, "air_dash_temp");
        state.TimedAirDash = config;
        int slot = World.Slot(player);
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedAirDash = null;
        }, repeat: false, tag: "air_dash_temp");
    }

    // --- Prop Disguise ---

    public void SetPropDisguise(CCSPlayerController player, string modelPath)
    {
        // Unsafe config model: keep the player visible, spawn nothing (M5).
        if (!WCS2.Services.EffectsService.IsSafeResourcePath(modelPath, ".vmdl")) return;
        if (!World.TryLivePawn(player, out var pawn)) return;
        var state = GetOrCreate(World.Slot(player));
        ClearPropDisguiseInternal(state);

        // Create and validate prop BEFORE hiding the player model so creation failures never leave the player invisible
        var prop = World.CreatePropDisguise(pawn, modelPath);
        if (prop == null) return;

        // Hide the attached prop from the wearer via CheckTransmit so it doesn't obstruct first-person view, then hide the player model
        CancelAllTimedRenderOverrides(player, state);
        state.DisguiseProp = prop;
        state.DisguisePropIndex = World.PropIndex(prop);
        _entityHiddenFromSlot[state.DisguisePropIndex] = World.Slot(player);
        _activeDisguiseCount++;

        state.BaseRenderColor = Color.FromArgb(0, 255, 255, 255);
        UpdateEffectiveRender(state, pawn);
    }

    public void ClearPropDisguise(CCSPlayerController player)
    {
        if (!World.EntityValid(player)) return;
        if (!_states.TryGetValue(World.Slot(player), out var state)) return;
        ClearPropDisguiseInternal(state);

        CancelAllTimedRenderOverrides(player, state);
        state.BaseRenderColor = Color.FromArgb(255, 255, 255, 255);
        state.HasCustomInvisibility = false;
        World.TryLivePawn(player, out var pawn);
        UpdateEffectiveRender(state, pawn);
    }

    private void CancelAllTimedRenderOverrides(CCSPlayerController player, TransientPlayerState state)
    {
        if (state.TimedRenderOverrides.Count > 0)
        {
            foreach (var key in state.TimedRenderOverrides.Keys)
                CancelPlayerTimers(player, key);
            state.TimedRenderOverrides.Clear();
        }
        CancelPlayerTimers(player, "render_temp");
        CancelPlayerTimers(player, "invis_temp");
    }

    private void ClearPropDisguiseInternal(TransientPlayerState state)
    {
        if (state.DisguisePropIndex > 0)
        {
            _entityHiddenFromSlot.Remove(state.DisguisePropIndex);
            state.DisguisePropIndex = 0;
        }
        if (state.DisguiseProp != null)
        {
            if (_activeDisguiseCount > 0)
                _activeDisguiseCount--;
            // Only remove if it is still the tracked prop (index re-check).
            var (index, _) = World.EntityIdentity(state.DisguiseProp);
            if (state.DisguisePropIndex == 0 || index == state.DisguisePropIndex)
                World.RemoveEntity(state.DisguiseProp);
            state.DisguiseProp = null;
        }
    }

    // --- Spawned Entities, Scoped Timers & Custom Data ---

    public void TrackSpawnedEntity(CCSPlayerController player, CBaseEntity entity)
    {
        if (!World.EntityValid(player) || !World.EntityValid(entity)) return;
        var state = GetOrCreate(World.Slot(player));
        // Growth cap (audit low): tracked props are round-scoped; refuse to
        // track beyond a generous bound instead of growing without limit.
        if (state.SpawnedEntities.Count >= MaxTrackedEntitiesPerPlayer) return;
        var (index, handle) = World.EntityIdentity(entity);
        state.SpawnedEntities.Add((entity, index, handle));
    }

    internal const int MaxTrackedEntitiesPerPlayer = 128;
    internal const int MaxTimersPerPlayer = 256;

    /// <summary>
    /// Identity check for slot-based timers: same bot flag, and for humans the same SteamID.
    /// Bots carry no stable SteamID, so bot-to-bot slot reuse is additionally guarded by the
    /// state reference/generation check in <see cref="SchedulePlayerTimer"/>.
    /// </summary>
    public static bool IsSamePlayerIdentity(ulong capturedSteamId, bool capturedIsBot, ulong liveSteamId, bool liveIsBot)
        => capturedIsBot == liveIsBot && (capturedIsBot || capturedSteamId == liveSteamId);

    // Schedules a map-change-safe, player-scoped timer that self-removes from state.Timers on one-shot completion.
    // The scheduling player's identity (slot, SteamID, bot flag) plus the state generation are
    // captured here once, centrally: if the slot has been reused by someone else when the timer
    // fires, the callback is skipped and the timer kills itself instead of acting on the new
    // occupant (or removing their same-tagged effects). This covers every timed effect
    // (speed/gravity/render/freeze/godmode/jetpack/FOV/scale/damage/...) without each callback
    // having to re-implement the check.
    public void SchedulePlayerTimer(CCSPlayerController player, float delaySeconds, Action callback, bool repeat = false, string? tag = null)
    {
        // NaN/Infinity delays never reach the CSS timer (audit low); the
        // delay is also capped so a config value cannot pin a timer forever.
        if (!World.EntityValid(player) || delaySeconds <= 0f) return;
        // NaN/+Infinity become the cap so cleanup timers still eventually
        // run instead of leaving timed state applied forever.
        delaySeconds = float.IsNaN(delaySeconds) ? 3600f : Math.Min(delaySeconds, 3600f);
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        var state = GetOrCreate(slot);

        if (!state.HasOwner)
        {
            state.OwnerSteamId = steamId;
            state.OwnerIsBot = isBot;
            state.HasOwner = true;
        }
        else if (!IsSamePlayerIdentity(state.OwnerSteamId, state.OwnerIsBot, steamId, isBot))
        {
            // A different player is using a state whose disconnect cleanup was missed:
            // invalidate every timer the previous occupant scheduled.
            state.Generation++;
            state.OwnerSteamId = steamId;
            state.OwnerIsBot = isBot;
        }
        long generation = state.Generation;

        // Growth cap (audit low): at the cap, cancel the oldest one-shot
        // timer to make room instead of growing state.Timers without bound.
        if (state.Timers.Count >= MaxTimersPerPlayer)
        {
            int evict = state.Timers.FindIndex(t => t.Duration > 0);
            if (evict < 0) evict = 0;
            try { World.Cancel(state.Timers[evict].Timer); } catch { }
            state.Timers.RemoveAt(evict);
        }

        TimerFlags flags = repeat ? (TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE) : TimerFlags.STOP_ON_MAPCHANGE;

        CounterStrikeSharp.API.Modules.Timers.Timer? created = null;
        created = World.Schedule(_plugin, delaySeconds, () =>
        {
            var live = World.Find(slot);
            bool stillOwner = _states.TryGetValue(slot, out var current)
                && ReferenceEquals(current, state)
                && state.Generation == generation
                && live != null && World.EntityValid(live)
                && IsSamePlayerIdentity(steamId, isBot, World.SteamId(live), World.IsBot(live));
            if (!stillOwner)
            {
                // Slot reused (or state replaced): never run against the new occupant.
                state.Timers.RemoveAll(t => ReferenceEquals(t.Timer, created));
                try { if (created != null) World.Cancel(created); } catch { }
                return;
            }

            if (!repeat && created != null)
            {
                state.Timers.RemoveAll(t => ReferenceEquals(t.Timer, created));
            }
            // A throwing timer callback must not abort sibling timers or
            // repeat every interval unguarded (audit M14).
            try { callback(); }
            catch { /* contained: player timers are best-effort effects */ }
        }, flags);

        state.Timers.Add(new PlayerTimerEntry(tag, created, steamId, isBot, generation, World.Time, repeat ? 0 : delaySeconds));
    }

    public void CancelPlayerTimers(CCSPlayerController player, string? tag = null)
    {
        if (!World.EntityValid(player)) return;
        CancelPlayerTimersBySlot(World.Slot(player), tag, World.SteamId(player), World.IsBot(player));
    }

    // Cancels timers of the slot's current occupant only. A stale callback that tries to cancel
    // "its" timer after the slot was reused must not delete the new player's same-tagged timer;
    // its own timer is already self-killed by the SchedulePlayerTimer wrapper. When the slot is
    // empty, all matching entries are orphans and are cancelled as cleanup.
    public void CancelPlayerTimersBySlot(int slot, string? tag = null)
    {
        var live = World.Find(slot);
        if (live != null && World.EntityValid(live))
            CancelPlayerTimersBySlot(slot, tag, World.SteamId(live), World.IsBot(live));
        else
            CancelPlayerTimersBySlot(slot, tag, steamId: null, isBot: null);
    }

    // Identity-scoped cancel: only timers scheduled by exactly this player are removed.
    public void CancelPlayerTimersBySlot(int slot, string? tag, ulong steamId, bool isBot)
        => CancelPlayerTimersBySlot(slot, tag, (ulong?)steamId, (bool?)isBot);

    private void CancelPlayerTimersBySlot(int slot, string? tag, ulong? steamId, bool? isBot)
    {
        if (!_states.TryGetValue(slot, out var state)) return;

        for (int i = state.Timers.Count - 1; i >= 0; i--)
        {
            var entry = state.Timers[i];
            if (tag != null && !string.Equals(entry.Tag, tag, StringComparison.OrdinalIgnoreCase))
                continue;
            if (steamId.HasValue && isBot.HasValue
                && !IsSamePlayerIdentity(entry.SteamId, entry.IsBot, steamId.Value, isBot.Value))
                continue;
            try { World.Cancel(entry.Timer); } catch { }
            state.Timers.RemoveAt(i);
        }
    }

    public void SetCustomData<T>(CCSPlayerController player, string key, T value)
    {
        if (!World.EntityValid(player)) return;
        var st = GetOrCreate(World.Slot(player));
        st.CustomData[key] = value;
        if (string.Equals(key, "evasion_chance", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "damage_absorb", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "spiked_carapace_max", StringComparison.OrdinalIgnoreCase))
        {
            st.HasLegacyVictimPassive = true;
        }
    }

    public T? GetCustomData<T>(CCSPlayerController player, string key, T? defaultValue = default)
    {
        if (!World.EntityValid(player)) return defaultValue;
        if (_states.TryGetValue(World.Slot(player), out var st) && st.CustomData.TryGetValue(key, out var val) && val is T typed)
            return typed;
        return defaultValue;
    }

    // --- Typed Victim Passives & CheckTransmit Queries ---

    // Fast gate used by damage hooks to skip victim passive evaluation when none are configured
    public bool HasAnyVictimPassives(int slot)
    {
        if (!_states.TryGetValue(slot, out var st)) return false;
        return st.VictimEvasionChance > 0f
            || st.VictimDamageAbsorb > 0f
            || st.TimedDamageAbsorb > 0f
            || st.VictimMirrorMax > 0
            || st.HasLegacyVictimPassive;
    }

    public float GetBaseEvasionChance(int slot)
        => _states.TryGetValue(slot, out var st) ? st.BaseEvasionChance : 0f;

    public void SetBaseEvasionChance(CCSPlayerController player, float chance)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).BaseEvasionChance = Math.Clamp(chance, 0f, 100f);
    }

    public float GetVictimEvasionChance(int slot)
        => _states.TryGetValue(slot, out var st) ? st.VictimEvasionChance : 0f;

    public void SetVictimEvasionChance(CCSPlayerController player, float chance)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).VictimEvasionChance = Math.Clamp(chance, 0f, 100f);
    }

    public int GetVictimEvasionCount(int slot)
        => _states.TryGetValue(slot, out var st) ? st.VictimEvasionCount : 0;

    public int IncrementVictimEvasionCount(int slot)
        => ++GetOrCreate(slot).VictimEvasionCount;

    public void ResetVictimEvasionCount(CCSPlayerController player)
    {
        if (!World.EntityValid(player)) return;
        if (_states.TryGetValue(World.Slot(player), out var st))
            st.VictimEvasionCount = 0;
    }

    public bool IsVoodooActive(int slot)
        => _states.TryGetValue(slot, out var st) && st.VoodooActive;

    public void SetVoodooActive(CCSPlayerController player, bool active)
    {
        if (!World.EntityValid(player)) return;
        var st = GetOrCreate(World.Slot(player));
        st.VoodooActive = active;
        if (active)
            st.VoodooEvadedCount = 0;
    }

    public int GetVoodooEvadedCount(int slot)
        => _states.TryGetValue(slot, out var st) ? st.VoodooEvadedCount : 0;

    public int IncrementVoodooEvadedCount(int slot)
        => ++GetOrCreate(slot).VoodooEvadedCount;

    public float GetVictimDamageAbsorb(int slot)
        => _states.TryGetValue(slot, out var st) ? st.VictimDamageAbsorb : 0f;

    public void SetVictimDamageAbsorb(CCSPlayerController player, float absorb)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).VictimDamageAbsorb = Math.Clamp(absorb, 0f, 0.95f);
    }

    public void GetVictimMirror(int slot, out int minDamage, out int maxDamage, out string label, out bool ignoreArmor, out string damageType)
    {
        if (_states.TryGetValue(slot, out var st))
        {
            minDamage = st.VictimMirrorMin;
            maxDamage = st.VictimMirrorMax;
            label = st.VictimMirrorLabel;
            ignoreArmor = st.VictimMirrorBypass;
            damageType = st.VictimMirrorType;
            return;
        }
        minDamage = 0;
        maxDamage = 0;
        damageType = "reflection";
        ignoreArmor = false;
        label = "Spiked Carapace";
    }

    public void SetVictimMirror(CCSPlayerController player, int minDamage, int maxDamage, string label, bool ignoreArmor, string damageType)
    {
        if (!World.EntityValid(player)) return;
        var st = GetOrCreate(World.Slot(player));
        st.VictimMirrorType = damageType;
        st.VictimMirrorBypass = ignoreArmor;
        st.VictimMirrorMin = Math.Max(0, minDamage);
        st.VictimMirrorMax = Math.Max(0, maxDamage);
        st.VictimMirrorLabel = string.IsNullOrWhiteSpace(label) ? "Spiked Carapace" : label;
    }

    public bool IsUltimateImmune(int slot)
        => _states.TryGetValue(slot, out var st) && st.UltimateImmune;

    public void SetUltimateImmune(CCSPlayerController player, bool immune)
    {
        if (!World.EntityValid(player)) return;
        GetOrCreate(World.Slot(player)).UltimateImmune = immune;
    }

    // Zero-allocation CheckTransmit filter queries for hidden players and active prop disguises
    public bool IsPlayerHiddenFromEnemies(int slot)
        => _states.TryGetValue(slot, out var st) && st.HiddenFromEnemies;

    public bool IsEntityHiddenFromPlayer(uint entityIndex, int viewerSlot)
        => _entityHiddenFromSlot.TryGetValue(entityIndex, out var hiddenSlot) && hiddenSlot == viewerSlot;

    public bool HasAnyCheckTransmitFilters()
        => _hiddenFromEnemiesCount > 0 || _activeDisguiseCount > 0;

    public void FillHiddenFromEnemySlots(List<int> target)
    {
        target.Clear();
        if (_hiddenFromEnemiesCount <= 0) return;
        foreach (var (slot, st) in _states)
        {
            if (st.HiddenFromEnemies)
                target.Add(slot);
        }
    }

    public void FillActiveDisguiseProps(List<(int OwnerSlot, CDynamicProp Prop)> target)
    {
        target.Clear();
        if (_activeDisguiseCount <= 0) return;
        foreach (var (slot, st) in _states)
        {
            if (st.DisguiseProp == null) continue;
            if (World.EntityValid(st.DisguiseProp))
            {
                target.Add((slot, st.DisguiseProp));
            }
            else
            {
                // Prune externally destroyed disguise props so _entityHiddenFromSlot & filters don't stay stuck
                ClearPropDisguiseInternal(st);
            }
        }
    }

    public List<(int OwnerSlot, CDynamicProp Prop)> GetActiveDisguiseProps()
    {
        var list = new List<(int, CDynamicProp)>();
        FillActiveDisguiseProps(list);
        return list;
    }

    // --- Weapon Fire & Rewind History ---

    // Caches typed native wrappers per pointer handle to avoid per-tick/per-shot wrapper allocations
    private CCSWeaponBase GetCachedWeaponBase(TransientPlayerState state, CBasePlayerWeapon weapon)
    {
        nint handle = World.WeaponHandle(weapon);
        if (state.CachedNoRecoilWeapon != null && state.CachedNoRecoilWeaponHandle == handle)
            return state.CachedNoRecoilWeapon;
        var csWeapon = World.WrapWeapon(handle);
        state.CachedNoRecoilWeaponHandle = handle;
        state.CachedNoRecoilWeapon = csWeapon;
        return csWeapon;
    }

    private CCSPlayer_MovementServices? GetCachedMovementServices(TransientPlayerState state, CCSPlayerPawn pawn)
    {
        if (World.MovementServicesHandle(pawn) is not { } handle) return null;
        if (state.CachedMovementServices != null && state.CachedMovementServicesHandle == handle)
            return state.CachedMovementServices;
        var typed = World.WrapMovementServices(handle);
        state.CachedMovementServicesHandle = handle;
        state.CachedMovementServices = typed;
        return typed;
    }

    private void SuppressRecoil(CCSPlayerPawn pawn, CCSWeaponBase weapon) => World.SuppressRecoil(pawn, weapon);

    // Applies no-recoil and compresses NextPrimaryAttackTick for active attack-speed boosts
    public void OnWeaponFire(CCSPlayerController player)
    {
        if (!World.TryLivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(World.Slot(player), out var state)) return;

        var (activeWeapon, activeRaw) = World.ActiveWeapon(pawn);
        if (!World.EntityValid(activeWeapon)) return;

        // weapon_fire can precede the engine's clip update. Reconcile on the next tick.
        if (state.ClipMultiplier > 1.001f)
        {
            state.LastAmmoByWeaponHandle.TryAdd(activeRaw, (World.ClipOf(activeWeapon!), World.ReserveOf(activeWeapon!)));
            state.PendingShots[activeRaw] = state.PendingShots.GetValueOrDefault(activeRaw) + 1;
        }

        if (state.NoRecoilEnabled)
        {
            SuppressRecoil(pawn, GetCachedWeaponBase(state, activeWeapon!));
        }

        if (state.AttackSpeedMultiplier > 1.01f)
        {
            int now = World.TickCount;
            int delta = World.NextAttackTickOf(activeWeapon!) - now;
            if (delta > 2)
                World.WriteNextAttackTick(activeWeapon!, now + Math.Max(2, (int)(delta / state.AttackSpeedMultiplier)));
        }
    }

    public void SetRewindTracking(int slot, bool enabled)
    {
        if (enabled)
        {
            if (!_rewindBuffers.ContainsKey(slot))
                _rewindBuffers[slot] = new RewindRingBuffer();
        }
        else
        {
            _rewindBuffers.Remove(slot);
        }
    }

    public bool TryGetRewindSnapshot(CCSPlayerController player, float secondsAgo, out RewindSnapshot snapshot)
    {
        snapshot = default;
        if (player == null || !World.EntityValid(player)) return false;
        if (!_rewindBuffers.TryGetValue(World.Slot(player), out var buf) || buf.Count == 0)
            return false;

        float now = World.Time;
        float clampedSec = Math.Clamp(secondsAgo, 0.25f, 12.0f);
        float targetTime = now - clampedSec;

        if (!buf.TryGetClosest(now, targetTime, out var best))
            return false;

        snapshot = new RewindSnapshot(
            best.Timestamp,
            new Vector(best.Origin.X, best.Origin.Y, best.Origin.Z),
            new QAngle(best.Angles.X, best.Angles.Y, best.Angles.Z),
            best.Health);
        return true;
    }

    public void ClearRewindHistory(CCSPlayerController player)
    {
        if (player != null && World.EntityValid(player) && _rewindBuffers.TryGetValue(World.Slot(player), out var buf))
            buf.Clear();
    }

    // --- 64Hz Tick Loop ---

    public void OnTick()
    {
        // Sample position/angles/HP every 0.25s for players with active rewind tracking
        if (_rewindBuffers.Count > 0)
        {
            float sampleNow = World.Time;
            if (sampleNow >= _nextRewindSampleTime)
            {
                _nextRewindSampleTime = sampleNow + RewindSampleInterval;
                // Snapshot: native calls below (teleport/sound/chat) can re-enter event
                // handlers that add/remove state; never enumerate a mutating dictionary.
                foreach (var (slot, buf) in _rewindBuffers.ToArray())
                {
                    if (!_rewindBuffers.TryGetValue(slot, out var curBuf) || !ReferenceEquals(curBuf, buf)) continue;
                    var p = World.Find(slot);
                    if (!World.TryLivePawn(p, out var livePawn)) continue;
                    var orig = World.Origin(livePawn);
                    if (orig == null) continue;
                    var eye = World.Angles(livePawn);
                    buf.Push(new InternalRewindSample(
                        sampleNow,
                        new System.Numerics.Vector3(orig.X, orig.Y, orig.Z),
                        new System.Numerics.Vector3(eye.X, eye.Y, eye.Z),
                        World.HealthOf(livePawn)));
                }
            }
        }

        if (_states.Count == 0) return;

        if (_tickSnapshotVersion != _statesVersion)
        {
            _tickSnapshot = _states.Select(e => (e.Key, e.Value)).ToArray();
            _tickSnapshotVersion = _statesVersion;
        }
        foreach (var (slot, state) in _tickSnapshot)
        {
            // Skip states removed/replaced mid-tick so a reused slot is never ticked with stale state.
            if (!_states.TryGetValue(slot, out var currentState) || !ReferenceEquals(currentState, state)) continue;
            // Fast skip if nothing tick-relevant is active for this player
            bool needsGravityCheck = Math.Abs(state.TargetGravity - 1.0f) > 0.01f || state.WasOnLadder;
            bool needsSpeedEnforce = state.IsSpiritWalking || (state.HasCustomSpeed && state.EffectiveSpeed != 1f);
            bool needsClipMultiplier = state.ClipMultiplier > 1.001f;
            AirDashConfig? airDashCfg = state.TimedAirDash ?? state.PassiveAirDash;
            if (!state.HexKnifeOnly && !needsGravityCheck && !needsSpeedEnforce && !needsClipMultiplier && !state.JetpackEnabled && !state.NoRecoilEnabled && airDashCfg == null) continue;

            var player = World.Find(slot);
            if (!World.TryLivePawn(player, out var pawn)) continue;

            // Bots and predicted weapon switches can bypass the client slot command.
            if (state.HexKnifeOnly)
                World.EnforceKnife(pawn);

            // Re-apply extended magazine capacity when a reload finishes or an unseen full firearm is equipped.
            // Tracking clip counts per weapon handle prevents weapon-switch-back exploits (e.g. AK 45->30 -> pistol -> AK).
            if (needsClipMultiplier)
            {
                var (activeWeapon, handleRaw) = World.ActiveWeapon(pawn);
                if (World.EntityValid(activeWeapon))
                {
                    state.PendingShots.Remove(handleRaw, out int shots);
                    int curClip = World.ClipOf(activeWeapon!);
                    int baseMax = World.BaseMaxClip(activeWeapon!);
                    if (baseMax > 0)
                    {
                        bool hasTracked = state.LastAmmoByWeaponHandle.TryGetValue(handleRaw, out var previous);
                        int prevClip = previous.Clip;
                        int reserve = World.ReserveOf(activeWeapon!);
                        bool reloading = World.WeaponInReload(GetCachedWeaponBase(state, activeWeapon!));
                        if (shots > 0 && prevClip > baseMax)
                        {
                            int corrected = WCS2.Services.WeaponService.ReconcileExtendedClip(prevClip, curClip, baseMax, shots);
                            if (corrected != curClip)
                                World.WriteClip(activeWeapon!, curClip = corrected);
                            // Also refresh clients that predicted a clamp while the server counted correctly.
                            World.NotifyClipChanged(activeWeapon!);
                        }
                        else if (WCS2.Services.WeaponService.ShouldBoostActiveWeapon(hasTracked, prevClip, curClip,
                            baseMax, state.ClipMultiplier, previous.Reserve, reserve, reloading))
                        {
                            World.BoostClip(activeWeapon!, state.ClipMultiplier);
                            curClip = World.ClipOf(activeWeapon!);
                        }
                        // CS2 can update the reserve and clip on different animation ticks.
                        // Retain the pre-reload snapshot until the weapon finishes reloading.
                        if (!reloading || !hasTracked || shots > 0)
                            state.LastAmmoByWeaponHandle[handleRaw] = (curClip, reserve);
                    }
                }
            }

            // The triggering hit may tag the pawn after Spirit Walk starts in the pre-damage hook.
            if (needsSpeedEnforce)
            {
                float desired = state.EffectiveSpeed;
                float currentModifier = World.VelocityModifierOf(pawn);
                bool restoreSpeed = state.IsSpiritWalking
                    ? currentModifier != desired
                    : currentModifier == 1f || currentModifier > desired + 0.02f ||
                      (currentModifier > 1f && currentModifier < desired - 0.02f);
                if (restoreSpeed)
                    World.WriteVelocityModifier(pawn, desired);
            }

            // Ladder exit gravity restore
            if (needsGravityCheck)
            {
                bool onLadder = World.MoveTypeOf(pawn) == MoveType_t.MOVETYPE_LADDER;
                if (state.WasOnLadder && !onLadder && Math.Abs(state.TargetGravity - 1.0f) > 0.01f)
                {
                    ApplyGravity(pawn, state.TargetGravity);
                }
                state.WasOnLadder = onLadder;
            }

            // Jetpack upward thrust when holding Jump
            if (state.JetpackEnabled && (World.ButtonsOf(player!) & PlayerButtons.Jump) != 0)
            {
                var vel = World.Velocity(pawn);
                _scratchVelocity.X = vel.X;
                _scratchVelocity.Y = vel.Y;
                _scratchVelocity.Z = Math.Max(vel.Z, state.JetpackThrust);
                World.Move(pawn, null, null, _scratchVelocity);
            }

            if (state.NoRecoilEnabled && World.ActiveWeapon(pawn).Weapon is { } rw && World.EntityValid(rw))
            {
                SuppressRecoil(pawn, GetCachedWeaponBase(state, rw));
            }

            // Passive midair double-jump directional dash (air_dash)
            if (airDashCfg != null)
            {
                var movementServices = GetCachedMovementServices(state, pawn);
                if (movementServices != null && World.MovementButtonState(movementServices) is { } currentButtons)
                {
                    bool jumpDown = (currentButtons & (ulong)PlayerButtons.Jump) != 0;
                    bool jumpPressed = (state.AirDashPrevButtons & (ulong)PlayerButtons.Jump) == 0 && jumpDown;
                    bool onGround = (World.FlagsOf(pawn) & (uint)PlayerFlags.FL_ONGROUND) != 0;
                    float now = World.Time;

                    if (onGround)
                    {
                        state.AirDashAirSince = -1f;
                        state.AirDashJumpedOff = jumpDown;
                    }
                    else if (state.AirDashAirSince < 0f)
                    {
                        state.AirDashAirSince = now;
                        state.AirDashJumpedOff = state.AirDashJumpedOff || jumpDown;
                    }

                    // Detect rising-edge Jump press midair after grace/delay/cooldown windows, then launch along WASD-offset eye vector
                    if (!onGround
                        && state.AirDashJumpedOff
                        && jumpPressed
                        && now > state.AirDashAirSince + airDashCfg.AirPressDelay
                        && now > state.AirDashArmedAt + airDashCfg.GracePeriod
                        && now >= state.AirDashNextReadyAt)
                    {
                        float yawOffset = (currentButtons & (ulong)PlayerButtons.Back) != 0 ? 180f
                            : (currentButtons & (ulong)PlayerButtons.Moveleft) != 0 ? 90f
                            : (currentButtons & (ulong)PlayerButtons.Moveright) != 0 ? -90f
                            : 0f;
                        var eyeAngles = World.Angles(pawn);
                        float yawDeg = eyeAngles.Y + yawOffset;
                        float pitchRad = eyeAngles.X * (MathF.PI / 180f);
                        float yawRad = yawDeg * (MathF.PI / 180f);
                        float cosPitch = MathF.Cos(pitchRad);
                        float dx = cosPitch * MathF.Cos(yawRad);
                        float dy = cosPitch * MathF.Sin(yawRad);
                        float dz = -MathF.Sin(pitchRad);
                        if (dz < airDashCfg.MinZ) dz = airDashCfg.MinZ;

                        _scratchVelocity.X = dx * airDashCfg.Force;
                        _scratchVelocity.Y = dy * airDashCfg.Force;
                        _scratchVelocity.Z = dz * airDashCfg.Force;
                        World.Move(pawn, null, null, _scratchVelocity);

                        state.AirDashJumpedOff = false;
                        if (World.Origin(pawn) is { } dash) _effects.PlaySkillFx(SkillFx.Dash, dash, player);
                        state.AirDashNextReadyAt = now + airDashCfg.Cooldown;

                        if (!string.IsNullOrWhiteSpace(airDashCfg.Sound))
                            _effects.EmitSound(player!, airDashCfg.Sound, airDashCfg.SoundVolume);

                        if (!string.IsNullOrWhiteSpace(airDashCfg.Message) && !World.IsBot(player!))
                        {
                            World.PrintToChat(player!, $" {ChatColors.Green}[WCS]{ChatColors.Default} {airDashCfg.Message}");
                        }
                    }

                    state.AirDashPrevButtons = currentButtons;
                }
            }
        }
    }
}
