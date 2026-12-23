using System.Drawing;
using CounterStrikeSharp.API;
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
            if (Server.CurrentTime - kill.CreatedAt <= 1.0f)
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
        float now = Server.CurrentTime;
        int absorbed = shield.Absorb(damage, now);
        if (absorbed == 0) return 0;
        if (attacker is { IsValid: true }) OnShieldHit?.Invoke(attacker, victim, absorbed);
        if (victim.PlayerPawn.Value?.AbsOrigin is { } pos)
            _effects.PlaySkillFx(shield.Value(now) == 0 ? SkillFx.Fracture : SkillFx.Shield, pos, victim);
        return absorbed;
    }

    public float ReduceSkillDamage(CCSPlayerController victim, float damage, string damageType)
        => _state.GetCustomData<DamageResistances>(victim, DamageResistances.StateKey)
            ?.Reduce(damageType, damage, Server.CurrentTime) ?? damage;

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
        if (!PlayerStateManager.TryGetAlivePawn(victim, out var victimPawn)) return false;
        if (_state.IsGodMode(victim)) return false;
        if (_state.IsBurnImmune(victim)
            && (weaponHint.Equals("inferno", StringComparison.OrdinalIgnoreCase)
                || weaponHint.Equals("burn", StringComparison.OrdinalIgnoreCase)
                || weaponHint.Equals("fire", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!allowFriendlyFire && attacker != null && attacker.IsValid && attacker.Slot != victim.Slot
            && !_sessions.IsFriendlyFireAllowed() && attacker.Team == victim.Team)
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
        if (!ignoreArmor && victimPawn.ArmorValue > 0)
        {
            int armorAbsorb = Math.Min(victimPawn.ArmorValue, dmgInt / 4);
            victimPawn.ArmorValue -= armorAbsorb;
            Utilities.SetStateChanged(victimPawn, "CCSPlayerPawn", "m_ArmorValue");
            dmgInt = Math.Max(1, dmgInt - armorAbsorb);
        }

        int applied = dmgInt;
        if (isSkillDamage && attacker != null && attacker.IsValid && attacker.Slot != victim.Slot && applied > 0)
        {
            _state.RecordTotalDamageDealt(victim.Slot, attacker.Slot, applied);
            _state.RecordWcsDamageDealt(victim.Slot, attacker.Slot, applied, weaponHint);
        }

        // Non-lethal hits subtract health directly and replicate m_iHealth.
        int health = victimPawn.Health;
        int remainingHp = health - dmgInt;
        void ShowHit()
        {
            if (isSkillDamage && attacker is { IsValid: true } && attacker.Slot != victim.Slot)
                OnSkillHit?.Invoke(attacker, victim, Math.Min(health, dmgInt));
        }

        if (remainingHp > 0)
        {
            victimPawn.Health = remainingHp;
            Utilities.SetStateChanged(victimPawn, "CBaseEntity", "m_iHealth");
            ShowHit();
            return true;
        }

        // Cheat Death may cancel lethal skill damage (per-round limit lives in the primitive).
        // Non-lethal skill damage and weapon evasion/absorb are unaffected.
        if (IsLethalSkillDamage(isSkillDamage, victimPawn.Health, dmgInt)
            && LethalSaveHandler?.Invoke(victim, attacker, dmgInt, weaponHint) == true)
        {
            return true;
        }

        ShowHit();

        // Lethal skill damage: record pending attribution BEFORE CommitSuicide so HookMode.Pre
        // EventPlayerDeath rewrites attacker/weapon once instead of firing a duplicate EventPlayerDeath.
        int victimSlot = victim.Slot;
        bool hasExternalAttacker = attacker != null && attacker.IsValid && attacker.Slot != victimSlot;
        if (hasExternalAttacker)
        {
            _pendingSkillKills[victimSlot] = new PendingSkillKill(
                attacker!.Slot,
                attacker.SteamID,
                attacker.IsBot,
                string.IsNullOrWhiteSpace(weaponHint) ? "world" : weaponHint,
                Server.CurrentTime);
        }

        if (isSkillDamage) _skillDamageDepth++;
        try
        {
            victimPawn.Health = 0;
            Utilities.SetStateChanged(victimPawn, "CBaseEntity", "m_iHealth");
            victim.CommitSuicide(false, true);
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
        if (!float.IsFinite(radius) || !float.IsFinite(damage) || radius <= 0f || damage <= 0f || !attacker.IsValid) return 0;

        // Restrict AoE targets to the opposing team unless friendly fire or explicit ally-hit is enabled.
        CsTeam? teamFilter;
        if (hitAllies || _sessions.IsFriendlyFireAllowed())
        {
            teamFilter = null;
        }
        else if (attacker.Team == CsTeam.Terrorist)
        {
            teamFilter = CsTeam.CounterTerrorist;
        }
        else if (attacker.Team == CsTeam.CounterTerrorist)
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
        if (!PlayerStateManager.TryGetAlivePawn(victim, out _)) return;
        if (_state.IsBurnImmune(victim)) return;
        if (!float.IsFinite(duration) || !float.IsFinite(damagePerTick) || !float.IsFinite(interval)
            || duration <= 0f || damagePerTick <= 0f || interval <= 0.1f) return;

        // Snapshot slot/SteamID/bot identity so repeating ticks safely cancel if a slot is reused.
        int victimSlot = victim.Slot;
        ulong victimSteamId = victim.SteamID;
        bool victimIsBot = victim.IsBot;
        int attackerSlot = attacker.IsValid ? attacker.Slot : -1;
        ulong attackerSteamId = attacker.IsValid ? attacker.SteamID : 0UL;
        bool attackerIsBot = attacker.IsValid && attacker.IsBot;
        int totalTicks = Math.Max(1, (int)Math.Ceiling(duration / interval));
        int tickCount = 0;
        string tag = $"burn_tick_{attackerSlot}";

        _state.CancelPlayerTimers(victim, tag);
        _state.SchedulePlayerTimer(victim, interval, () =>
        {
            var v = Utilities.GetPlayerFromSlot(victimSlot);
            if (!PlayerStateManager.TryGetAlivePawn(v, out var vPawn)
                || v!.IsBot != victimIsBot
                || (!victimIsBot && v.SteamID != victimSteamId))
            {
                _state.CancelPlayerTimersBySlot(victimSlot, tag);
                return;
            }

            tickCount++;
            CCSPlayerController? att = null;
            if (attackerSlot >= 0)
            {
                var cand = Utilities.GetPlayerFromSlot(attackerSlot);
                if (cand != null && cand.IsValid && cand.IsBot == attackerIsBot && (attackerIsBot || cand.SteamID == attackerSteamId))
                    att = cand;
            }

            DealDamage(v, att, damagePerTick, "inferno", ignoreArmor: true, isSkillDamage: true, damageType: "fire");

            if (PlayerStateManager.TryGetAlivePawn(v, out var postPawn))
            {
                _effects.SendFade(v, Color.FromArgb(65, 255, 90, 0), 150, 150);
                if (postPawn.AbsOrigin is { } pos)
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
        if (!PlayerStateManager.TryGetAlivePawn(player, out _)) return;
        if (healPerTick <= 0 || interval <= 0.1f) return;

        int slot = player.Slot;
        ulong steamId = player.SteamID;
        bool isBot = player.IsBot;
        string timerTag = tag ?? "regen";
        float endTime = duration > 0f ? Server.CurrentTime + duration : float.MaxValue;

        // Replace any existing regen timer under the same tag; ticks stop on death, slot change, or duration expiry.
        _state.CancelPlayerTimers(player, timerTag);
        _state.SchedulePlayerTimer(player, interval, () =>
        {
            var p = Utilities.GetPlayerFromSlot(slot);
            if (!PlayerStateManager.TryGetAlivePawn(p, out _)
                || p!.IsBot != isBot
                || (!isBot && p.SteamID != steamId))
            {
                _state.CancelPlayerTimersBySlot(slot, timerTag);
                return;
            }
            if (Server.CurrentTime >= endTime)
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
        if (amount <= 0 || !PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        int cap = ResolveHealCap(pawn.MaxHealth, maxHealthCap);
        if (pawn.Health >= cap) return;
        int previous = pawn.Health;
        pawn.Health = Math.Min(cap, pawn.Health + amount);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        _effects.ShowHealing(player, pawn.Health - previous);
    }

    // --- Knockback & Spatial Queries ---

    public void PushPlayer(CCSPlayerController target, Vector velocity, bool additive = false)
    {
        if (!PlayerStateManager.TryGetAlivePawn(target, out var pawn)) return;
        var finalVel = additive
            ? new Vector(pawn.AbsVelocity.X + velocity.X, pawn.AbsVelocity.Y + velocity.Y, pawn.AbsVelocity.Z + velocity.Z)
            : velocity;
        pawn.Teleport(null, null, finalVel);
    }

    public void PushDirection(CCSPlayerController target, Vector fromOrigin, float force, float upwardBoost = 100f, bool pull = false)
    {
        if (!PlayerStateManager.TryGetAlivePawn(target, out var pawn) || pawn.AbsOrigin == null) return;
        float dx = pawn.AbsOrigin.X - fromOrigin.X;
        float dy = pawn.AbsOrigin.Y - fromOrigin.Y;
        float dz = pawn.AbsOrigin.Z - fromOrigin.Z;
        float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (len < 0.001f) len = 1f;

        // Normalize displacement from fromOrigin (inverted when pulling) and enforce a minimum upward lift.
        float sign = pull ? -1f : 1f;
        var vel = new Vector(
            (dx / len) * force * sign,
            (dy / len) * force * sign,
            MathF.Max(upwardBoost, (dz / len) * force * sign + upwardBoost));
        pawn.Teleport(null, null, vel);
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
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || p.Connected != PlayerConnectedState.Connected) continue;
            if (exclude != null && p.Slot == exclude.Slot) continue;
            if (aliveOnly && !p.PawnIsAlive) continue;
            if (teamFilter.HasValue && p.Team != teamFilter.Value) continue;
            var pos = p.PlayerPawn?.Value?.AbsOrigin;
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
