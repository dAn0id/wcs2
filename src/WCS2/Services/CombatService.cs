using System.Drawing;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills.Primitives;
using WCS2.Skills;

namespace WCS2.Services;

/// <summary>
/// Implements WCS2's skill combat pipeline: direct and AoE damage with armor absorption,
/// friendly-fire/immunity checks, lethal skill-kill attribution, burn/regen timers, knockback, and radius queries.
/// </summary>
public sealed class CombatService : ICombatService
{
    public readonly record struct PendingSkillKill(
        int AttackerSlot,
        ulong AttackerSteamId,
        bool AttackerIsBot,
        string WeaponHint,
        float CreatedAt);

    internal SkillWorld World { get; init; } = SkillWorld.Live;
    private readonly IPlayerStateManager _state;
    private readonly IEffectsService _effects;
    private readonly ISessionProvider _sessions;
    private readonly Dictionary<int, PendingSkillKill> _pendingSkillKills = new();
    private int _skillDamageDepth;
    internal Action<CCSPlayerController, CCSPlayerController, int>? OnSkillHit { get; set; }

    // Re-entrancy depth guard so nested lethal skill kills never clear the flag prematurely
    public bool IsApplyingSkillDamage => _skillDamageDepth > 0;

    /// <summary>
    /// Optional lethal-save hook (wired by WcsPlugin): invoked before lethal skill damage is
    /// applied so cheat_death can cancel the blow. Weapon evasion/absorb stay bypassed for
    /// skill damage; only the lethal-save phase runs. Returns true when the victim was saved.
    /// </summary>
    public Func<CCSPlayerController, CCSPlayerController?, int, string, bool>? LethalSaveHandler { get; set; }

    /// <summary>Pure gate for the lethal-save hook: only lethal skill damage qualifies.</summary>
    public static bool IsLethalSkillDamage(bool isSkillDamage, int currentHealth, int damage)
        => isSkillDamage && currentHealth > 0 && damage >= currentHealth;

    public CombatService(IPlayerStateManager state, IEffectsService effects, ISessionProvider sessions)
    {
        _state = state;
        _effects = effects;
        _sessions = sessions;
    }

    // --- Pending Skill Kill Attribution ---

    public bool TryConsumePendingSkillKill(int victimSlot, out PendingSkillKill kill)
    {
        if (_pendingSkillKills.Remove(victimSlot, out kill))
        {
            // Reject stale entries older than 1s just in case
            if (World.Time - kill.CreatedAt <= 1.0f)
                return true;
        }
        kill = default;
        return false;
    }

    public void ClearPendingSkillKills() => _pendingSkillKills.Clear();

    // --- Direct & Area Damage Pipeline ---

    internal Action<CCSPlayerController, CCSPlayerController, int>? OnShieldHit { get; set; }

    internal int AbsorbShield(CCSPlayerController victim, CCSPlayerController? attacker, float damage)
    {
        var shield = _state.GetCustomData<EnergyShield>(victim, EnergyShield.Key);
        if (shield == null) return 0;
        float now = World.Time;
        int absorbed = shield.Absorb(damage, now);
        if (absorbed == 0) return 0;
        if (attacker != null && World.EntityValid(attacker)) OnShieldHit?.Invoke(attacker, victim, absorbed);
        if (World.PlayerOrigin(victim) is { } pos)
            _effects.PlaySkillFx(shield.Value(now) == 0 ? SkillFx.Fracture : SkillFx.Shield, pos, victim);
        return absorbed;
    }

    public float ReduceSkillDamage(CCSPlayerController victim, float damage, string damageType)
        => _state.GetCustomData<DamageResistances>(victim, DamageResistances.StateKey)
            ?.Reduce(damageType, damage, World.Time) ?? damage;

    public bool DealDamage(
        CCSPlayerController victim,
        CCSPlayerController? attacker,
        float damage,
        string weaponHint = "world",
        bool ignoreArmor = false,
        bool isSkillDamage = true,
        bool allowFriendlyFire = false,
        string damageType = "physical")
    {
        if (!float.IsFinite(damage) || damage <= 0f) return false;
        if (!World.TryLivePawn(victim, out var victimPawn)) return false;
        if (_state.IsGodMode(victim)) return false;
        if (_state.IsBurnImmune(victim)
            && (weaponHint.Equals("inferno", StringComparison.OrdinalIgnoreCase)
                || weaponHint.Equals("burn", StringComparison.OrdinalIgnoreCase)
                || weaponHint.Equals("fire", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!allowFriendlyFire && attacker != null && World.EntityValid(attacker) && World.Slot(attacker) != World.Slot(victim)
            && !_sessions.IsFriendlyFireAllowed() && World.Team(attacker) == World.Team(victim))
        {
            return false;
        }

        if (isSkillDamage)
        {
            damage = ReduceSkillDamage(victim, damage, damageType);
            if (damage <= 0f) return false;
        }
        int dmgInt = Math.Max(1, (int)Math.Round(damage));

        if (isSkillDamage)
        {
            dmgInt -= AbsorbShield(victim, attacker, dmgInt);
            if (dmgInt <= 0) return false;
        }

        // Optional simple armor absorption when not ignoring armor
        if (!ignoreArmor && World.ArmorOf(victimPawn) > 0)
        {
            int armorAbsorb = Math.Min(World.ArmorOf(victimPawn), dmgInt / 4);
            World.WriteArmor(victimPawn, World.ArmorOf(victimPawn) - armorAbsorb);
            dmgInt = Math.Max(1, dmgInt - armorAbsorb);
        }

        int applied = dmgInt;
        if (isSkillDamage && attacker != null && World.EntityValid(attacker) && World.Slot(attacker) != World.Slot(victim) && applied > 0)
        {
            _state.RecordTotalDamageDealt(World.Slot(victim), World.Slot(attacker), applied);
            _state.RecordWcsDamageDealt(World.Slot(victim), World.Slot(attacker), applied, weaponHint);
        }

        // Non-lethal hits subtract health directly and replicate m_iHealth.
        int health = World.HealthOf(victimPawn);
        int remainingHp = health - dmgInt;
        void ShowHit()
        {
            if (isSkillDamage && attacker != null && World.EntityValid(attacker) && World.Slot(attacker) != World.Slot(victim))
                OnSkillHit?.Invoke(attacker, victim, Math.Min(health, dmgInt));
        }

        if (remainingHp > 0)
        {
            World.WriteHealth(victimPawn, remainingHp);
            ShowHit();
            return true;
        }

        // Cheat Death may cancel lethal skill damage (per-round limit lives in the primitive).
        // Non-lethal skill damage and weapon evasion/absorb are unaffected.
        if (IsLethalSkillDamage(isSkillDamage, World.HealthOf(victimPawn), dmgInt)
            && LethalSaveHandler?.Invoke(victim, attacker, dmgInt, weaponHint) == true)
        {
            return true;
        }

        ShowHit();

        // Lethal skill damage: record pending attribution BEFORE CommitSuicide so HookMode.Pre
        // EventPlayerDeath rewrites attacker/weapon once instead of firing a duplicate EventPlayerDeath.
        int victimSlot = World.Slot(victim);
        if (attacker != null && World.EntityValid(attacker) && World.Slot(attacker) != victimSlot)
        {
            _pendingSkillKills[victimSlot] = new PendingSkillKill(
                World.Slot(attacker),
                World.SteamId(attacker),
                World.IsBot(attacker),
                string.IsNullOrWhiteSpace(weaponHint) ? "world" : weaponHint,
                World.Time);
        }

        if (isSkillDamage) _skillDamageDepth++;
        try
        {
            World.WriteHealth(victimPawn, 0);
            World.CommitDeath(victim);
        }
        finally
        {
            if (isSkillDamage) _skillDamageDepth = Math.Max(0, _skillDamageDepth - 1);
            // Clean up if CommitSuicide didn't dispatch EventPlayerDeath for any reason
            _pendingSkillKills.Remove(victimSlot);
        }

        return true;
    }

    public int DealAreaDamage(
        Vector origin,
        float radius,
        float damage,
        CCSPlayerController attacker,
        bool hitAllies = false,
        string weaponHint = "hegrenade",
        Action<CCSPlayerController>? onHit = null)
    {
        if (!float.IsFinite(radius) || !float.IsFinite(damage) || radius <= 0f || damage <= 0f || !World.EntityValid(attacker)) return 0;

        // Restrict AoE targets to the opposing team unless friendly fire or explicit ally-hit is enabled.
        CsTeam? teamFilter;
        if (hitAllies || _sessions.IsFriendlyFireAllowed())
        {
            teamFilter = null;
        }
        else if (World.Team(attacker) == CsTeam.Terrorist)
        {
            teamFilter = CsTeam.CounterTerrorist;
        }
        else if (World.Team(attacker) == CsTeam.CounterTerrorist)
        {
            teamFilter = CsTeam.Terrorist;
        }
        else
        {
            return 0;
        }

        var targets = GetPlayersInRadius(origin, radius, teamFilter, exclude: attacker, aliveOnly: true);
        int hits = 0;
        foreach (var t in targets)
        {
            if (DealDamage(t, attacker, damage, weaponHint, ignoreArmor: false, isSkillDamage: true, allowFriendlyFire: hitAllies))
            {
                onHit?.Invoke(t);
                hits++;
            }
        }
        return hits;
    }

    // --- Periodic Effects (Burn & Regeneration) ---

    public void ApplyBurn(
        CCSPlayerController victim,
        CCSPlayerController attacker,
        float duration,
        float damagePerTick = 5f,
        float interval = 0.5f)
    {
        if (!World.TryLivePawn(victim, out _)) return;
        if (_state.IsBurnImmune(victim)) return;
        if (!float.IsFinite(duration) || !float.IsFinite(damagePerTick) || !float.IsFinite(interval)
            || duration <= 0f || damagePerTick <= 0f || interval <= 0.1f) return;

        // Snapshot slot/SteamID/bot identity so repeating ticks safely cancel if a slot is reused.
        int victimSlot = World.Slot(victim);
        ulong victimSteamId = World.SteamId(victim);
        bool victimIsBot = World.IsBot(victim);
        int attackerSlot = World.EntityValid(attacker) ? World.Slot(attacker) : -1;
        ulong attackerSteamId = World.EntityValid(attacker) ? World.SteamId(attacker) : 0UL;
        bool attackerIsBot = World.EntityValid(attacker) && World.IsBot(attacker);
        int totalTicks = Math.Max(1, (int)Math.Ceiling(duration / interval));
        int tickCount = 0;
        string tag = $"burn_tick_{attackerSlot}";

        _state.CancelPlayerTimers(victim, tag);
        _state.SchedulePlayerTimer(victim, interval, () =>
        {
            var v = World.Find(victimSlot);
            if (!World.TryLivePawn(v, out _)
                || World.IsBot(v) != victimIsBot
                || (!victimIsBot && World.SteamId(v) != victimSteamId))
            {
                _state.CancelPlayerTimersBySlot(victimSlot, tag);
                return;
            }

            tickCount++;
            CCSPlayerController? att = null;
            if (attackerSlot >= 0)
            {
                var cand = World.Find(attackerSlot);
                if (cand != null && World.EntityValid(cand) && World.IsBot(cand) == attackerIsBot && (attackerIsBot || World.SteamId(cand) == attackerSteamId))
                    att = cand;
            }

            DealDamage(v, att, damagePerTick, "inferno", ignoreArmor: true, isSkillDamage: true, damageType: "fire");

            if (World.TryLivePawn(v, out var postPawn))
            {
                _effects.SendFade(v, Color.FromArgb(65, 255, 90, 0), 150, 150);
                if (World.Origin(postPawn) is { } pos)
                    _effects.DrawBeamRing(pos, 26f, Color.OrangeRed, 2f, 0.35f, 10, 20f);
            }
            else
            {
                _state.CancelPlayerTimersBySlot(victimSlot, tag);
                return;
            }

            if (tickCount >= totalTicks)
                _state.CancelPlayerTimersBySlot(victimSlot, tag);
        }, repeat: true, tag: tag);
    }

    public void ApplyRegen(
        CCSPlayerController player,
        int healPerTick,
        float interval,
        int maxHealthCap = 0,
        float duration = 0f,
        string? tag = null)
    {
        if (!World.TryLivePawn(player, out _)) return;
        if (healPerTick <= 0 || interval <= 0.1f) return;

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        string timerTag = tag ?? "regen";
        float endTime = duration > 0f ? World.Time + duration : float.MaxValue;

        // Replace any existing regen timer under the same tag; ticks stop on death, slot change, or duration expiry.
        _state.CancelPlayerTimers(player, timerTag);
        _state.SchedulePlayerTimer(player, interval, () =>
        {
            var p = World.Find(slot);
            if (!World.TryLivePawn(p, out _)
                || World.IsBot(p) != isBot
                || (!isBot && World.SteamId(p) != steamId))
            {
                _state.CancelPlayerTimersBySlot(slot, timerTag);
                return;
            }
            if (World.Time >= endTime)
            {
                _state.CancelPlayerTimersBySlot(slot, timerTag);
                return;
            }
            HealPlayer(p, healPerTick, maxHealthCap);
        }, repeat: true, tag: timerTag);
    }

    /// <summary>
    /// Resolves the effective health cap for healing: uses <paramref name="maxHealthCap"/> when
    /// explicitly specified (&gt; 0), otherwise respects the pawn's <paramref name="pawnMaxHealth"/>
    /// (including lowered race caps such as 40 or 50 HP), falling back to 100 only when
    /// <paramref name="pawnMaxHealth"/> is non-positive.
    /// </summary>
    public static int ResolveHealCap(int pawnMaxHealth, int maxHealthCap = 0)
        => maxHealthCap > 0
            ? maxHealthCap
            : (pawnMaxHealth > 0 ? pawnMaxHealth : 100);

    public void HealPlayer(CCSPlayerController player, int amount, int maxHealthCap = 0)
    {
        if (amount <= 0 || !World.TryLivePawn(player, out var pawn)) return;
        int cap = ResolveHealCap(World.MaxHealthOf(pawn), maxHealthCap);
        if (World.HealthOf(pawn) >= cap) return;
        int previous = World.HealthOf(pawn);
        World.WriteHealth(pawn, Math.Min(cap, previous + amount));
        _effects.ShowHealing(player, World.HealthOf(pawn) - previous);
    }

    // --- Knockback & Spatial Queries ---

    public void PushPlayer(CCSPlayerController target, Vector velocity, bool additive = false)
    {
        if (!World.TryLivePawn(target, out var pawn)) return;
        if (additive)
        {
            var current = World.Velocity(pawn);
            velocity = new Vector(current.X + velocity.X, current.Y + velocity.Y, current.Z + velocity.Z);
        }
        World.Move(pawn, null, null, velocity);
    }

    public void PushDirection(CCSPlayerController target, Vector fromOrigin, float force, float upwardBoost = 100f, bool pull = false)
    {
        if (!World.TryLivePawn(target, out var pawn) || World.Origin(pawn) is not { } origin) return;
        float dx = origin.X - fromOrigin.X;
        float dy = origin.Y - fromOrigin.Y;
        float dz = origin.Z - fromOrigin.Z;
        float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (len < 0.001f) len = 1f;

        // Normalize displacement from fromOrigin (inverted when pulling) and enforce a minimum upward lift.
        float sign = pull ? -1f : 1f;
        var vel = new Vector(
            (dx / len) * force * sign,
            (dy / len) * force * sign,
            MathF.Max(upwardBoost, (dz / len) * force * sign + upwardBoost));
        World.Move(pawn, null, null, vel);
    }

    public List<CCSPlayerController> GetPlayersInRadius(
        Vector origin,
        float radius,
        CsTeam? teamFilter = null,
        CCSPlayerController? exclude = null,
        bool aliveOnly = true)
    {
        var result = new List<CCSPlayerController>();
        if (!float.IsFinite(radius) || radius < 0f) return result;
        float r2 = radius * radius;
        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || !World.Connected(p)) continue;
            if (exclude != null && World.Slot(p) == World.Slot(exclude)) continue;
            if (aliveOnly && !World.PawnAlive(p)) continue;
            if (teamFilter.HasValue && World.Team(p) != teamFilter.Value) continue;
            var pos = World.PlayerOrigin(p);
            if (pos == null) continue;

            float dx = pos.X - origin.X;
            float dy = pos.Y - origin.Y;
            float dz = pos.Z - origin.Z;
            if (dx * dx + dy * dy + dz * dz <= r2)
                result.Add(p);
        }
        return result;
    }
}
