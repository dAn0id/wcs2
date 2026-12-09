using System.Drawing;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills;

namespace WCS2.Core;

public sealed class PlayerStateManager : IPlayerStateManager
{
    private sealed class TransientPlayerState
    {
        public float BaseSpeed { get; set; } = 1.0f;
        public float AdditiveSpeed { get; set; } = 0f;
        public Dictionary<string, (float Value, bool Additive)> TimedSpeedEffects { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> SpeedMultipliers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public float BaseGravity { get; set; } = 1.0f;
        public Dictionary<string, float> TimedGravityOverrides { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, float> GravityMultipliers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public float TargetGravity { get; set; } = 1.0f;
        public bool WasOnLadder { get; set; }
        public float LongjumpMultiplier { get; set; } = 1.0f;
        public Color BaseRenderColor { get; set; } = Color.FromArgb(255, 255, 255, 255);
        public Color? TimedRenderColor { get; set; }
        public Color RenderColor => TimedRenderColor ?? BaseRenderColor;
        public bool IsGlowing { get; set; }
        public float TimedDamageMultiplier { get; set; } = 1.0f;
        public float TimedDamageAbsorb { get; set; } = 0f;
        public bool IsFrozen { get; set; }
        public bool IsGodMode { get; set; }
        public bool FallDamageImmune { get; set; }
        public bool HeadshotImmune { get; set; }
        public bool BurnImmune { get; set; }
        public bool FreezeImmune { get; set; }
        public bool SilentFootsteps { get; set; }
        public bool JetpackEnabled { get; set; }
        public float JetpackThrust { get; set; } = 320f;
        public bool NoBlockEnabled { get; set; }
        public float BaseAttackSpeedMultiplier { get; set; } = 1.0f;
        public float? TimedAttackSpeedMultiplier { get; set; }
        public float AttackSpeedMultiplier => TimedAttackSpeedMultiplier ?? BaseAttackSpeedMultiplier;
        public bool NoRecoilEnabled { get; set; }
        public float Scale { get; set; } = 1.0f;
        public float BaseScale { get; set; } = 1.0f;
        public float PassiveInfiniteAmmoChance { get; set; } = 0f;
        public float TimedInfiniteAmmoChance { get; set; } = 0f;
        public ExplosiveMolotovConfig? PassiveExplosiveMolotov { get; set; }
        public ExplosiveMolotovConfig? TimedExplosiveMolotov { get; set; }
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
        public List<(string? Tag, CounterStrikeSharp.API.Modules.Timers.Timer Timer)> Timers { get; } = new();
        public List<CBaseEntity> SpawnedEntities { get; } = new();
        public Dictionary<string, object?> CustomData { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> RoundProcCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<RewindSnapshot> RewindHistory { get; } = new(48);
    }

    private const int MaxRewindSnapshots = 48; // 12 seconds at 0.25s intervals
    private const float RewindSampleInterval = 0.25f;

    private readonly BasePlugin _plugin;
    private readonly Dictionary<int, TransientPlayerState> _states = new();
    private readonly Dictionary<uint, int> _entityHiddenFromSlot = new();
    private float _nextRewindSampleTime;

    public PlayerStateManager(BasePlugin plugin)
    {
        _plugin = plugin;
    }

    private TransientPlayerState GetOrCreate(int slot)
    {
        if (!_states.TryGetValue(slot, out var s))
        {
            s = new TransientPlayerState();
            _states[slot] = s;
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

    public void ResetAllOnMapChange()
    {
        foreach (var state in _states.Values)
        {
            foreach (var (_, timer) in state.Timers)
            {
                try { timer.Kill(); } catch { }
            }
            state.Timers.Clear();
            state.SpawnedEntities.Clear();
            state.DisguiseProp = null;
            state.DisguisePropIndex = 0;
        }
        _states.Clear();
        _entityHiddenFromSlot.Clear();
        _nextRewindSampleTime = 0f;
    }

    public void ResetTransientStateBySlot(int slot)
    {
        if (!_states.TryGetValue(slot, out var state)) return;
        foreach (var (_, timer) in state.Timers)
        {
            try { timer.Kill(); } catch { }
        }
        state.Timers.Clear();

        foreach (var ent in state.SpawnedEntities)
        {
            try
            {
                if (ent != null && ent.IsValid)
                    ent.Remove();
            }
            catch { /* entity may already be freed */ }
        }
        state.SpawnedEntities.Clear();
        ClearPropDisguiseInternal(state);
        _states.Remove(slot);
    }

    public void ResetTransientState(CCSPlayerController player, bool isDisconnect = false)
    {
        if (player == null || !player.IsValid) return;
        int slot = player.Slot;
        if (!_states.TryGetValue(slot, out var state)) return;

        // 1. Kill all player-scoped timers
        foreach (var (_, timer) in state.Timers)
        {
            timer.Kill();
        }
        state.Timers.Clear();

        // 2. Remove tracked spawned entities (props/wards/etc.)
        foreach (var ent in state.SpawnedEntities)
        {
            try
            {
                if (ent != null && ent.IsValid)
                    ent.Remove();
            }
            catch { /* entity may already be freed */ }
        }
        state.SpawnedEntities.Clear();

        // 3. Remove prop disguise
        ClearPropDisguiseInternal(state);

        // 4. Reset pawn properties if valid and alive
        if (!isDisconnect && player.IsValid && player.PlayerPawn?.Value is { IsValid: true } pawn)
        {
            pawn.VelocityModifier = 1.0f;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");

            pawn.GravityScale = 1.0f;
            pawn.ActualGravityScale = 1.0f;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_flGravityScale");

            if (state.IsFrozen || pawn.MoveType == MoveType_t.MOVETYPE_NONE || pawn.MoveType == MoveType_t.MOVETYPE_FLY || pawn.MoveType == MoveType_t.MOVETYPE_NOCLIP)
            {
                ApplyMoveType(pawn, MoveType_t.MOVETYPE_WALK);
            }

            if (state.NoBlockEnabled && pawn.Collision != null)
            {
                pawn.Collision.CollisionGroup = (byte)CollisionGroup.COLLISION_GROUP_PLAYER;
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_Collision");
            }

            if (MathF.Abs(state.Scale - 1.0f) > 0.001f)
            {
                ApplyScale(pawn, 1.0f);
            }

            ApplyRenderToPlayerAndGear(pawn, Color.FromArgb(255, 255, 255, 255));
            if (state.IsGlowing)
                ApplyGlow(pawn, false, Color.FromArgb(0, 0, 0, 0));

            player.DesiredFOV = 90;
            Utilities.SetStateChanged(player, "CBasePlayerController", "m_iDesiredFOV");
        }

        if (isDisconnect)
        {
            _states.Remove(slot);
        }
        else
        {
            state.BaseSpeed = 1.0f;
            state.AdditiveSpeed = 0f;
            state.TimedSpeedEffects.Clear();
            state.SpeedMultipliers.Clear();
            state.BaseGravity = 1.0f;
            state.TimedGravityOverrides.Clear();
            state.GravityMultipliers.Clear();
            state.TargetGravity = 1.0f;
            state.WasOnLadder = false;
            state.LongjumpMultiplier = 1.0f;
            state.BaseRenderColor = Color.FromArgb(255, 255, 255, 255);
            state.TimedRenderColor = null;
            state.IsGlowing = false;
            state.TimedDamageMultiplier = 1.0f;
            state.TimedDamageAbsorb = 0f;
            state.IsFrozen = false;
            state.IsGodMode = false;
            state.FallDamageImmune = false;
            state.HeadshotImmune = false;
            state.BurnImmune = false;
            state.FreezeImmune = false;
            state.SilentFootsteps = false;
            state.JetpackEnabled = false;
            state.NoBlockEnabled = false;
            state.BaseAttackSpeedMultiplier = 1.0f;
            state.TimedAttackSpeedMultiplier = null;
            state.NoRecoilEnabled = false;
            state.Scale = 1.0f;
            state.BaseScale = 1.0f;
            state.PassiveInfiniteAmmoChance = 0f;
            state.TimedInfiniteAmmoChance = 0f;
            state.PassiveExplosiveMolotov = null;
            state.TimedExplosiveMolotov = null;
            state.PassiveAirDash = null;
            state.TimedAirDash = null;
            state.AirDashPrevButtons = 0UL;
            state.AirDashJumpedOff = false;
            state.AirDashAirSince = -1f;
            state.AirDashArmedAt = 0f;
            state.AirDashNextReadyAt = 0f;
            state.HiddenFromEnemies = false;
            state.CustomData.Clear();
            state.RoundProcCounts.Clear();
            state.RewindHistory.Clear();
        }
    }

    public void SetHealth(CCSPlayerController player, int value, bool add = false, bool updateMaxHealth = true, bool allowLowerMaxHealth = false)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        int newHp = add ? pawn.Health + value : value;
        newHp = Math.Max(1, newHp);
        pawn.Health = newHp;
        if (updateMaxHealth && (newHp > pawn.MaxHealth || (allowLowerMaxHealth && newHp != pawn.MaxHealth)))
        {
            pawn.MaxHealth = newHp;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }

    public void SetArmor(CCSPlayerController player, int value, bool add = false, bool giveHelmet = false)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        int newArmor = add ? pawn.ArmorValue + value : value;
        pawn.ArmorValue = Math.Clamp(newArmor, 0, 250);
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");

        if (giveHelmet && pawn.ItemServices != null)
        {
            var itemSvc = new CCSPlayer_ItemServices(pawn.ItemServices.Handle);
            itemSvc.HasHelmet = true;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_pItemServices");
        }
    }

    public void SetSpeed(CCSPlayerController player, float value, bool additive = false, float duration = 0f, string? source = null)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);

        if (duration > 0f)
        {
            string timerTag = source ?? "speed_temp";
            CancelPlayerTimers(player, timerTag);

            state.TimedSpeedEffects[timerTag] = (value, additive);
            ApplySpeed(pawn, state);

            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.TimedSpeedEffects.Remove(timerTag)) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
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
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);

        string timerTag = $"spd_mult_{source}";
        CancelPlayerTimers(player, timerTag);

        state.SpeedMultipliers[source] = Math.Clamp(multiplier, 0.1f, 3.0f);
        ApplySpeed(pawn, state);

        if (duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.SpeedMultipliers.Remove(source)) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
                    ApplySpeed(livePawn, st);
            }, repeat: false, tag: timerTag);
        }
    }

    public void ClearSpeedMultiplier(CCSPlayerController player, string source)
    {
        if (player == null || !player.IsValid || string.IsNullOrWhiteSpace(source)) return;
        CancelPlayerTimers(player, $"spd_mult_{source}");
        if (!_states.TryGetValue(player.Slot, out var state)) return;
        if (!state.SpeedMultipliers.Remove(source)) return;
        if (TryGetAlivePawn(player, out var pawn))
            ApplySpeed(pawn, state);
    }

    private static float ComputeEffectiveSpeed(TransientPlayerState state)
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

    private static void ApplySpeed(CCSPlayerPawn pawn, TransientPlayerState state)
    {
        pawn.VelocityModifier = ComputeEffectiveSpeed(state);
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    private static void RecomputeAndApplyGravity(CCSPlayerPawn pawn, TransientPlayerState state)
    {
        float effective = state.BaseGravity;
        if (state.TimedGravityOverrides.Count > 0)
        {
            effective = state.TimedGravityOverrides.Values.Min();
        }
        foreach (float mult in state.GravityMultipliers.Values)
            effective *= mult;
        state.TargetGravity = Math.Clamp(effective, 0.05f, 4.0f);
        ApplyGravity(pawn, state.TargetGravity);
    }

    public void SetGravityMultiplier(CCSPlayerController player, string source, float multiplier, float duration = 0f)
    {
        if (string.IsNullOrWhiteSpace(source)) return;
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);

        string timerTag = $"grav_mult_{source}";
        CancelPlayerTimers(player, timerTag);

        state.GravityMultipliers[source] = Math.Clamp(multiplier, 0.1f, 4.0f);
        RecomputeAndApplyGravity(pawn, state);

        if (duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.GravityMultipliers.Remove(source)) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
                    RecomputeAndApplyGravity(livePawn, st);
            }, repeat: false, tag: timerTag);
        }
    }

    public void SetGravity(CCSPlayerController player, float scale, float duration = 0f, string? source = null)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);
        float clamped = Math.Clamp(scale, 0.05f, 4.0f);
        string tag = source ?? "gravity_temp";

        CancelPlayerTimers(player, tag);

        if (duration > 0f)
        {
            state.TimedGravityOverrides[tag] = clamped;
            RecomputeAndApplyGravity(pawn, state);

            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                if (!st.TimedGravityOverrides.Remove(tag)) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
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

    private static void ApplyGravity(CCSPlayerPawn pawn, float scale)
    {
        pawn.GravityScale = scale;
        pawn.ActualGravityScale = scale;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_flGravityScale");
    }

    public void SetLongjump(CCSPlayerController player, float multiplier, bool additive = false)
    {
        if (!player.IsValid) return;
        var state = GetOrCreate(player.Slot);
        state.LongjumpMultiplier = additive
            ? Math.Clamp(state.LongjumpMultiplier + multiplier, 1.0f, 3.5f)
            : Math.Clamp(multiplier, 1.0f, 3.5f);
    }

    public void OnPlayerJump(CCSPlayerController player)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(player.Slot, out var state)) return;
        if (state.LongjumpMultiplier <= 1.01f) return;

        var vel = pawn.AbsVelocity;
        var boosted = new Vector(
            vel.X * state.LongjumpMultiplier,
            vel.Y * state.LongjumpMultiplier,
            vel.Z);
        pawn.Teleport(null, null, boosted);
    }

    public void SetInvisibility(CCSPlayerController player, int alpha, int r = 255, int g = 255, int b = 255, float duration = 0f)
        => SetColor(player, r, g, b, alpha, duration);

    public void SetColor(CCSPlayerController player, int r, int g, int b, int a = 255, float duration = 0f)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);
        var color = Color.FromArgb(
            Math.Clamp(a, 0, 255),
            Math.Clamp(r, 0, 255),
            Math.Clamp(g, 0, 255),
            Math.Clamp(b, 0, 255));

        CancelPlayerTimers(player, "render_temp");

        if (duration > 0f)
        {
            state.TimedRenderColor = color;
            state.HiddenFromEnemies = state.RenderColor.A == 0 && state.DisguiseProp == null;
            ApplyRenderToPlayerAndGear(pawn, state.RenderColor);

            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                st.TimedRenderColor = null;
                st.HiddenFromEnemies = st.RenderColor.A == 0 && st.DisguiseProp == null;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
                    ApplyRenderToPlayerAndGear(livePawn, st.RenderColor);
            }, repeat: false, tag: "render_temp");
        }
        else
        {
            state.BaseRenderColor = color;
            state.TimedRenderColor = null;
            state.HiddenFromEnemies = state.RenderColor.A == 0 && state.DisguiseProp == null;
            ApplyRenderToPlayerAndGear(pawn, state.RenderColor);
        }
    }

    private static void ApplyGlow(CCSPlayerPawn pawn, bool enabled, Color color)
    {
        try
        {
            var glow = pawn.Glow;
            if (glow == null) return;
            glow.GlowColorOverride = enabled ? color : Color.FromArgb(0, 0, 0, 0);
            glow.GlowType = enabled ? 3 : 0;
            glow.GlowTeam = -1;
            glow.GlowRange = enabled ? 5000 : 0;
            glow.GlowRangeMin = 0;
            glow.Glowing = enabled;
            Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_Glow");
        }
        catch { /* ignore if glow schema unavailable */ }
    }

    public void SetGlow(CCSPlayerController player, Color color, float duration = 0f)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "glow_temp");

        state.IsGlowing = true;
        ApplyGlow(pawn, true, color);

        if (duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                st.IsGlowing = false;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
                    ApplyGlow(livePawn, false, Color.FromArgb(0, 0, 0, 0));
            }, repeat: false, tag: "glow_temp");
        }
    }

    public void ClearGlow(CCSPlayerController player)
    {
        if (player == null || !player.IsValid) return;
        CancelPlayerTimers(player, "glow_temp");
        if (_states.TryGetValue(player.Slot, out var st))
            st.IsGlowing = false;
        if (TryGetAlivePawn(player, out var pawn))
            ApplyGlow(pawn, false, Color.FromArgb(0, 0, 0, 0));
    }

    public void SetTimedDamageMultiplier(CCSPlayerController player, float multiplier, float duration)
    {
        if (player == null || !player.IsValid || duration <= 0f) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "dmg_mult_temp");
        state.TimedDamageMultiplier = Math.Clamp(multiplier, 0.25f, 3.0f);

        int slot = player.Slot;
        SchedulePlayerTimer(player, duration, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedDamageMultiplier = 1.0f;
        }, repeat: false, tag: "dmg_mult_temp");
    }

    public float GetDamageMultiplier(CCSPlayerController player)
        => player != null && player.IsValid && _states.TryGetValue(player.Slot, out var st)
            ? st.TimedDamageMultiplier
            : 1.0f;

    public void SetTimedDamageAbsorb(CCSPlayerController player, float absorb, float duration)
    {
        if (player == null || !player.IsValid || duration <= 0f) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "dmg_absorb_temp");
        state.TimedDamageAbsorb = Math.Clamp(absorb, 0f, 0.85f);

        int slot = player.Slot;
        SchedulePlayerTimer(player, duration, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedDamageAbsorb = 0f;
        }, repeat: false, tag: "dmg_absorb_temp");
    }

    public float GetTimedDamageAbsorb(CCSPlayerController player)
        => player != null && player.IsValid && _states.TryGetValue(player.Slot, out var st)
            ? st.TimedDamageAbsorb
            : 0f;

    public void ReapplyRenderState(CCSPlayerController player)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(player.Slot, out var state)) return;
        if (state.RenderColor.A < 255 || state.RenderColor.R < 255 || state.RenderColor.G < 255 || state.RenderColor.B < 255)
        {
            ApplyRenderToPlayerAndGear(pawn, state.RenderColor);
        }
        ApplySpeed(pawn, state);
    }

    private static void ApplyRenderToPlayerAndGear(CCSPlayerPawn pawn, Color color)
    {
        ApplyRenderToEntity(pawn, color);

        if (pawn.WeaponServices?.MyWeapons != null)
        {
            foreach (var handle in pawn.WeaponServices.MyWeapons)
            {
                var weapon = handle?.Value;
                if (weapon != null && weapon.IsValid)
                    ApplyRenderToEntity(weapon, color);
            }
        }

        if (pawn.MyWearables != null)
        {
            foreach (var handle in pawn.MyWearables)
            {
                var wearable = handle?.Value;
                if (wearable != null && wearable.IsValid)
                    ApplyRenderToEntity(wearable, color);
            }
        }
    }

    private static void ApplyRenderToEntity(CBaseModelEntity entity, Color color)
    {
        entity.RenderMode = color.A < 255 ? RenderMode_t.kRenderTransAlpha : RenderMode_t.kRenderNormal;
        entity.Render = color;
        Utilities.SetStateChanged(entity, "CBaseModelEntity", "m_nRenderMode");
        Utilities.SetStateChanged(entity, "CBaseModelEntity", "m_clrRender");
    }

    public void SetFreeze(CCSPlayerController player, bool frozen, float duration = 0f)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);
        if (frozen && state.FreezeImmune) return;

        CancelPlayerTimers(player, "freeze_temp");
        state.IsFrozen = frozen;
        ApplyMoveType(pawn, frozen ? MoveType_t.MOVETYPE_NONE : MoveType_t.MOVETYPE_WALK);

        if (frozen && duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                var p = Utilities.GetPlayerFromSlot(slot);
                if (!TryGetAlivePawn(p, out var livePawn)) return;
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
        if (!TryGetAlivePawn(player, out var pawn)) return;
        ApplyMoveType(pawn, moveType);
    }

    private static void ApplyMoveType(CCSPlayerPawn pawn, MoveType_t moveType)
    {
        pawn.MoveType = moveType;
        Schema.SetSchemaValue(pawn.Handle, "CBaseEntity", "m_nActualMoveType", (byte)moveType);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }

    public void SetGodMode(CCSPlayerController player, bool enabled, float duration = 0f)
    {
        if (!player.IsValid) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "godmode_temp");
        state.IsGodMode = enabled;

        if (enabled && duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.IsGodMode = false;
            }, repeat: false, tag: "godmode_temp");
        }
    }

    public bool IsGodMode(CCSPlayerController player)
        => player.IsValid && _states.TryGetValue(player.Slot, out var st) && st.IsGodMode;

    public void SetJetpack(CCSPlayerController player, bool enabled, float thrust = 320f, float duration = 0f)
    {
        if (!player.IsValid) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "jetpack_temp");
        state.JetpackEnabled = enabled;
        state.JetpackThrust = thrust;

        if (enabled && duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.JetpackEnabled = false;
            }, repeat: false, tag: "jetpack_temp");
        }
    }

    public void SetFallDamageImmune(CCSPlayerController player, bool immune)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).FallDamageImmune = immune;
    }

    public bool IsFallDamageImmune(CCSPlayerController player)
        => player.IsValid && _states.TryGetValue(player.Slot, out var st) && st.FallDamageImmune;

    public void SetHeadshotImmune(CCSPlayerController player, bool immune)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).HeadshotImmune = immune;
    }

    public bool IsHeadshotImmune(CCSPlayerController player)
        => player.IsValid && _states.TryGetValue(player.Slot, out var st) && st.HeadshotImmune;

    public void SetBurnImmune(CCSPlayerController player, bool immune)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).BurnImmune = immune;
    }

    public bool IsBurnImmune(CCSPlayerController player)
        => player.IsValid && _states.TryGetValue(player.Slot, out var st) && st.BurnImmune;

    public void SetFreezeImmune(CCSPlayerController player, bool immune)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).FreezeImmune = immune;
    }

    public bool IsFreezeImmune(CCSPlayerController player)
        => player.IsValid && _states.TryGetValue(player.Slot, out var st) && st.FreezeImmune;

    public void SetSilentFootsteps(CCSPlayerController player, bool enabled)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).SilentFootsteps = enabled;
    }

    public bool IsSilentFootsteps(int slot)
        => _states.TryGetValue(slot, out var st) && st.SilentFootsteps;

    public bool HasAnySilentFootsteps()
    {
        foreach (var st in _states.Values)
            if (st.SilentFootsteps) return true;
        return false;
    }

    public void SetCash(CCSPlayerController player, int amount, bool add = true)
    {
        if (!player.IsValid || player.InGameMoneyServices == null) return;
        int cur = player.InGameMoneyServices.Account;
        player.InGameMoneyServices.Account = Math.Clamp(add ? cur + amount : amount, 0, 16000);
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    public void SetNoBlock(CCSPlayerController player, bool enabled)
    {
        if (!TryGetAlivePawn(player, out var pawn) || pawn.Collision == null) return;
        var state = GetOrCreate(player.Slot);
        state.NoBlockEnabled = enabled;
        pawn.Collision.CollisionGroup = (byte)(enabled
            ? CollisionGroup.COLLISION_GROUP_DISSOLVING
            : CollisionGroup.COLLISION_GROUP_PLAYER);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_Collision");
    }

    public void SetAttackSpeed(CCSPlayerController player, float multiplier, float duration = 0f)
    {
        if (!player.IsValid) return;
        var state = GetOrCreate(player.Slot);
        float clamped = Math.Clamp(multiplier, 0.5f, 2.0f);
        CancelPlayerTimers(player, "attackspeed_temp");

        if (duration > 0f)
        {
            state.TimedAttackSpeedMultiplier = clamped;
            int slot = player.Slot;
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
        if (!player.IsValid) return;
        var state = GetOrCreate(player.Slot);
        CancelPlayerTimers(player, "norecoil_temp");
        state.NoRecoilEnabled = enabled;

        if (enabled && duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                if (_states.TryGetValue(slot, out var st))
                    st.NoRecoilEnabled = false;
            }, repeat: false, tag: "norecoil_temp");
        }
    }

    public void SetFov(CCSPlayerController player, uint fov, float duration = 0f)
    {
        if (!player.IsValid) return;
        CancelPlayerTimers(player, "fov_temp");
        player.DesiredFOV = fov;
        Utilities.SetStateChanged(player, "CBasePlayerController", "m_iDesiredFOV");

        if (duration > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, duration, () =>
            {
                var p = Utilities.GetPlayerFromSlot(slot);
                if (p != null && p.IsValid)
                {
                    p.DesiredFOV = 90;
                    Utilities.SetStateChanged(p, "CBasePlayerController", "m_iDesiredFOV");
                }
            }, repeat: false, tag: "fov_temp");
        }
    }

    public void SetScale(CCSPlayerController player, float scale, float durationSeconds = 0f)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        float clamped = Math.Clamp(scale, 0.4f, 2.0f);
        var state = GetOrCreate(player.Slot);

        CancelPlayerTimers(player, "scale_temp");
        state.Scale = clamped;
        if (durationSeconds <= 0f)
        {
            state.BaseScale = clamped;
        }
        ApplyScale(pawn, clamped);

        if (durationSeconds > 0f)
        {
            int slot = player.Slot;
            SchedulePlayerTimer(player, durationSeconds, () =>
            {
                if (!_states.TryGetValue(slot, out var st)) return;
                float restore = st.BaseScale;
                st.Scale = restore;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (TryGetAlivePawn(p, out var livePawn))
                {
                    ApplyScale(livePawn, restore);
                }
            }, repeat: false, tag: "scale_temp");
        }
    }

    private static void ApplyScale(CCSPlayerPawn pawn, float scale)
    {
        pawn.AcceptInput("SetScale", null, null, scale.ToString(CultureInfo.InvariantCulture));
        var skel = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance();
        if (skel != null)
        {
            skel.Scale = scale;
        }
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
        Server.NextFrame(() =>
        {
            if (pawn.IsValid)
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
        });
    }

    public void SetInfiniteAmmo(CCSPlayerController player, float chancePercent, float durationSeconds = 0f)
    {
        if (!player.IsValid) return;
        float clamped = Math.Clamp(chancePercent, 0f, 100f);
        var state = GetOrCreate(player.Slot);

        if (durationSeconds <= 0f)
        {
            state.PassiveInfiniteAmmoChance = clamped <= 0f
                ? 0f
                : MathF.Max(state.PassiveInfiniteAmmoChance, clamped);
            return;
        }

        CancelPlayerTimers(player, "infinite_ammo_temp");
        state.TimedInfiniteAmmoChance = clamped;
        int slot = player.Slot;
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
        if (!player.IsValid || config == null) return;
        var state = GetOrCreate(player.Slot);

        if (durationSeconds <= 0f)
        {
            state.PassiveExplosiveMolotov = config;
            return;
        }

        CancelPlayerTimers(player, "explosive_molotov_temp");
        state.TimedExplosiveMolotov = config;
        int slot = player.Slot;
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

    public void SetAirDash(CCSPlayerController player, AirDashConfig config, float durationSeconds = 0f)
    {
        if (!player.IsValid || config == null) return;
        var state = GetOrCreate(player.Slot);

        ulong initButtons = 0UL;
        if (TryGetAlivePawn(player, out var pawn))
        {
            var buttons = pawn.MovementServices?.As<CCSPlayer_MovementServices>()?.Buttons;
            if (buttons != null && buttons.ButtonStates.Length > 0)
                initButtons = buttons.ButtonStates[0];
        }

        state.AirDashPrevButtons = initButtons;
        state.AirDashJumpedOff = false;
        state.AirDashAirSince = -1f;
        state.AirDashArmedAt = Server.CurrentTime;
        state.AirDashNextReadyAt = 0f;

        if (durationSeconds <= 0f)
        {
            state.PassiveAirDash = config;
            return;
        }

        CancelPlayerTimers(player, "air_dash_temp");
        state.TimedAirDash = config;
        int slot = player.Slot;
        SchedulePlayerTimer(player, durationSeconds, () =>
        {
            if (_states.TryGetValue(slot, out var st))
                st.TimedAirDash = null;
        }, repeat: false, tag: "air_dash_temp");
    }

    public void SetPropDisguise(CCSPlayerController player, string modelPath)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        var state = GetOrCreate(player.Slot);
        ClearPropDisguiseInternal(state);

        // Create and validate prop BEFORE hiding the player model so creation failures never leave the player invisible
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override");
        if (prop == null || !prop.IsValid) return;

        prop.SetModel(modelPath);
        prop.Teleport(pawn.AbsOrigin ?? Vector.Zero, pawn.AbsRotation ?? QAngle.Zero, Vector.Zero);
        prop.DispatchSpawn();
        prop.AcceptInput("SetParent", pawn, prop, "!activator");

        CancelPlayerTimers(player, "render_temp");
        state.DisguiseProp = prop;
        state.DisguisePropIndex = prop.Index;
        _entityHiddenFromSlot[prop.Index] = player.Slot;

        state.BaseRenderColor = Color.FromArgb(0, 255, 255, 255);
        state.TimedRenderColor = null;
        state.HiddenFromEnemies = false;
        ApplyRenderToPlayerAndGear(pawn, state.RenderColor);
    }

    public void ClearPropDisguise(CCSPlayerController player)
    {
        if (!player.IsValid) return;
        if (!_states.TryGetValue(player.Slot, out var state)) return;
        ClearPropDisguiseInternal(state);

        CancelPlayerTimers(player, "render_temp");
        state.BaseRenderColor = Color.FromArgb(255, 255, 255, 255);
        state.TimedRenderColor = null;
        state.HiddenFromEnemies = false;

        if (TryGetAlivePawn(player, out var pawn))
        {
            ApplyRenderToPlayerAndGear(pawn, state.RenderColor);
        }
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
            try
            {
                if (state.DisguiseProp.IsValid)
                    state.DisguiseProp.Remove();
            }
            catch { /* already removed */ }
            state.DisguiseProp = null;
        }
    }

    public void TrackSpawnedEntity(CCSPlayerController player, CBaseEntity entity)
    {
        if (!player.IsValid || entity == null || !entity.IsValid) return;
        GetOrCreate(player.Slot).SpawnedEntities.Add(entity);
    }

    public void SchedulePlayerTimer(CCSPlayerController player, float delaySeconds, Action callback, bool repeat = false, string? tag = null)
    {
        if (!player.IsValid || delaySeconds <= 0f) return;
        var state = GetOrCreate(player.Slot);
        TimerFlags flags = repeat ? (TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE) : TimerFlags.STOP_ON_MAPCHANGE;

        CounterStrikeSharp.API.Modules.Timers.Timer? created = null;
        created = _plugin.AddTimer(delaySeconds, () =>
        {
            if (!repeat && created != null)
            {
                state.Timers.RemoveAll(t => ReferenceEquals(t.Timer, created));
            }
            callback();
        }, flags);

        state.Timers.Add((tag, created));
    }

    public void CancelPlayerTimers(CCSPlayerController player, string? tag = null)
    {
        if (!player.IsValid) return;
        CancelPlayerTimersBySlot(player.Slot, tag);
    }

    public void CancelPlayerTimersBySlot(int slot, string? tag = null)
    {
        if (!_states.TryGetValue(slot, out var state)) return;

        for (int i = state.Timers.Count - 1; i >= 0; i--)
        {
            if (tag == null || string.Equals(state.Timers[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                state.Timers[i].Timer.Kill();
                state.Timers.RemoveAt(i);
            }
        }
    }

    public void SetCustomData<T>(CCSPlayerController player, string key, T value)
    {
        if (!player.IsValid) return;
        GetOrCreate(player.Slot).CustomData[key] = value;
    }

    public T? GetCustomData<T>(CCSPlayerController player, string key, T? defaultValue = default)
    {
        if (!player.IsValid) return defaultValue;
        if (_states.TryGetValue(player.Slot, out var st) && st.CustomData.TryGetValue(key, out var val) && val is T typed)
            return typed;
        return defaultValue;
    }

    public bool IsPlayerHiddenFromEnemies(int slot)
        => _states.TryGetValue(slot, out var st) && st.HiddenFromEnemies;

    public bool IsEntityHiddenFromPlayer(uint entityIndex, int viewerSlot)
        => _entityHiddenFromSlot.TryGetValue(entityIndex, out var hiddenSlot) && hiddenSlot == viewerSlot;

    public bool HasAnyCheckTransmitFilters()
    {
        if (_entityHiddenFromSlot.Count > 0) return true;
        foreach (var st in _states.Values)
            if (st.HiddenFromEnemies) return true;
        return false;
    }

    public List<(int OwnerSlot, CDynamicProp Prop)> GetActiveDisguiseProps()
    {
        var list = new List<(int, CDynamicProp)>();
        foreach (var (slot, st) in _states)
        {
            if (st.DisguiseProp != null && st.DisguiseProp.IsValid)
                list.Add((slot, st.DisguiseProp));
        }
        return list;
    }

    public void OnWeaponFire(CCSPlayerController player)
    {
        if (!TryGetAlivePawn(player, out var pawn)) return;
        if (!_states.TryGetValue(player.Slot, out var state)) return;

        if (state.NoRecoilEnabled && pawn.WeaponServices?.ActiveWeapon?.Value is { IsValid: true } rw)
        {
            var csWeapon = new CCSWeaponBase(rw.Handle);
            csWeapon.AccuracyPenalty = 0f;
            Utilities.SetStateChanged(csWeapon, "CCSWeaponBase", "m_fAccuracyPenalty");
        }

        if (state.AttackSpeedMultiplier > 1.01f && pawn.WeaponServices?.ActiveWeapon?.Value is { IsValid: true } weapon)
        {
            int now = Server.TickCount;
            int delta = weapon.NextPrimaryAttackTick - now;
            if (delta > 2)
            {
                weapon.NextPrimaryAttackTick = now + Math.Max(2, (int)(delta / state.AttackSpeedMultiplier));
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
        }
    }

    public bool TryGetRewindSnapshot(CCSPlayerController player, float secondsAgo, out RewindSnapshot snapshot)
    {
        snapshot = default;
        if (player == null || !player.IsValid) return false;
        if (!_states.TryGetValue(player.Slot, out var st) || st.RewindHistory.Count == 0)
            return false;

        float now = Server.CurrentTime;
        float clampedSec = Math.Clamp(secondsAgo, 0.25f, 12.0f);
        float targetTime = now - clampedSec;

        RewindSnapshot best = st.RewindHistory[0];
        float bestDiff = MathF.Abs(best.Timestamp - targetTime);
        for (int i = 1; i < st.RewindHistory.Count; i++)
        {
            var s = st.RewindHistory[i];
            float diff = MathF.Abs(s.Timestamp - targetTime);
            if (diff < bestDiff)
            {
                best = s;
                bestDiff = diff;
            }
        }

        // Require at least 0.25s of elapsed history so rewinding immediately on spawn refunds cleanly
        if (now - best.Timestamp < 0.25f)
            return false;

        snapshot = best;
        return true;
    }

    public void ClearRewindHistory(CCSPlayerController player)
    {
        if (player != null && player.IsValid && _states.TryGetValue(player.Slot, out var st))
            st.RewindHistory.Clear();
    }

    public void OnTick()
    {
        float sampleNow = Server.CurrentTime;
        if (sampleNow >= _nextRewindSampleTime)
        {
            _nextRewindSampleTime = sampleNow + RewindSampleInterval;
            foreach (var p in Utilities.GetPlayers())
            {
                if (!TryGetAlivePawn(p, out var livePawn)) continue;
                var orig = livePawn.AbsOrigin;
                if (orig == null) continue;
                var st = GetOrCreate(p!.Slot);
                var eye = livePawn.EyeAngles;
                if (st.RewindHistory.Count >= MaxRewindSnapshots)
                    st.RewindHistory.RemoveAt(0);
                st.RewindHistory.Add(new RewindSnapshot(
                    sampleNow,
                    new Vector(orig.X, orig.Y, orig.Z),
                    new QAngle(eye.X, eye.Y, eye.Z),
                    livePawn.Health));
            }
        }

        if (_states.Count == 0) return;

        foreach (var (slot, state) in _states)
        {
            // Fast skip if nothing tick-relevant is active for this player
            bool needsGravityCheck = Math.Abs(state.TargetGravity - 1.0f) > 0.01f || state.WasOnLadder;
            bool needsSpeedEnforce = state.SpeedMultipliers.Count > 0 || state.TimedSpeedEffects.Count > 0;
            AirDashConfig? airDashCfg = state.TimedAirDash ?? state.PassiveAirDash;
            if (!needsGravityCheck && !needsSpeedEnforce && !state.JetpackEnabled && !state.NoRecoilEnabled && airDashCfg == null) continue;

            var player = Utilities.GetPlayerFromSlot(slot);
            if (!TryGetAlivePawn(player, out var pawn)) continue;

            // Keep active timed slows/speed multipliers from being eroded by CS2's VelocityModifier recovery toward 1.0
            if (needsSpeedEnforce)
            {
                float desired = ComputeEffectiveSpeed(state);
                if (pawn.VelocityModifier > desired + 0.02f || (desired > 1.0f && pawn.VelocityModifier < desired - 0.02f))
                {
                    ApplySpeed(pawn, state);
                }
            }

            // Ladder exit gravity restore
            if (needsGravityCheck)
            {
                bool onLadder = pawn.MoveType == MoveType_t.MOVETYPE_LADDER;
                if (state.WasOnLadder && !onLadder && Math.Abs(state.TargetGravity - 1.0f) > 0.01f)
                {
                    ApplyGravity(pawn, state.TargetGravity);
                }
                state.WasOnLadder = onLadder;
            }

            // Jetpack upward thrust when holding Jump
            if (state.JetpackEnabled && (player!.Buttons & PlayerButtons.Jump) != 0)
            {
                var vel = pawn.AbsVelocity;
                pawn.Teleport(null, null, new Vector(vel.X, vel.Y, Math.Max(vel.Z, state.JetpackThrust)));
            }

            if (state.NoRecoilEnabled && pawn.WeaponServices?.ActiveWeapon?.Value is { IsValid: true } rw)
            {
                var csWeapon = new CCSWeaponBase(rw.Handle);
                csWeapon.AccuracyPenalty = 0f;
            }

            // Passive midair double-jump directional dash (air_dash)
            if (airDashCfg != null)
            {
                var buttons = pawn.MovementServices?.As<CCSPlayer_MovementServices>()?.Buttons;
                if (buttons != null && buttons.ButtonStates.Length > 0)
                {
                    ulong currentButtons = buttons.ButtonStates[0];
                    bool jumpDown = (currentButtons & (ulong)PlayerButtons.Jump) != 0;
                    bool jumpPressed = (state.AirDashPrevButtons & (ulong)PlayerButtons.Jump) == 0 && jumpDown;
                    bool onGround = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
                    float now = Server.CurrentTime;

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
                        float yawDeg = pawn.EyeAngles.Y + yawOffset;
                        float pitchRad = pawn.EyeAngles.X * (MathF.PI / 180f);
                        float yawRad = yawDeg * (MathF.PI / 180f);
                        float cosPitch = MathF.Cos(pitchRad);
                        float dx = cosPitch * MathF.Cos(yawRad);
                        float dy = cosPitch * MathF.Sin(yawRad);
                        float dz = -MathF.Sin(pitchRad);
                        if (dz < airDashCfg.MinZ) dz = airDashCfg.MinZ;

                        pawn.Teleport(null, null, new Vector(dx * airDashCfg.Force, dy * airDashCfg.Force, dz * airDashCfg.Force));

                        state.AirDashJumpedOff = false;
                        state.AirDashNextReadyAt = now + airDashCfg.Cooldown;

                        if (!string.IsNullOrWhiteSpace(airDashCfg.Sound))
                        {
                            try
                            {
                                pawn.EmitSound(airDashCfg.Sound, volume: Math.Clamp(airDashCfg.SoundVolume, 0.05f, 1.0f));
                            }
                            catch { /* ignore invalid sound event */ }
                        }

                        if (!string.IsNullOrWhiteSpace(airDashCfg.Message) && !player!.IsBot)
                        {
                            player.PrintToChat($" {ChatColors.Green}[WCS]{ChatColors.Default} {airDashCfg.Message}");
                        }
                    }

                    state.AirDashPrevButtons = currentButtons;
                }
            }
        }
    }
}
