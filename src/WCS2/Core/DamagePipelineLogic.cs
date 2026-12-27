using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;

namespace WCS2.Core;

/// <summary>Which pre-damage immunity (if any) blocks a hit before PvP skill triggers run.</summary>
public enum PreDamageBlock
{
    None,
    GodMode,
    FallDamageImmune,
    HeadshotImmune,
    BurnImmune,
}

/// <summary>
/// Pure decision/math core of WcsPlugin.OnPlayerTakeDamagePre: immunity
/// ordering, PvP gating, hex melee allowance, skill-trigger eligibility,
/// the damage-multiplier/bonus accumulation, and the post-armor lethal-save
/// estimate. The plugin gathers the native/state inputs and applies the
/// result to CTakeDamageInfo; everything that decides <i>how much</i> damage
/// lands (and what counts as WCS bonus damage for the kill recap) lives here.
/// </summary>
public static class DamagePipelineLogic
{
    /// <summary>
    /// Pre-PvP immunity order: godmode, then fall, then permanent headshot
    /// immunity, then burn. Burn deliberately runs before the PvP check so it
    /// also blocks the player's own Molotov/Incendiary fire; finite
    /// headshot-block charges are NOT decided here (they are only consumed on
    /// actual PvP enemy hits, after the PvP gate).
    /// </summary>
    public static PreDamageBlock DecidePrePvpBlock(
        bool godMode,
        bool isFallDamage, bool fallDamageImmune,
        bool isHeadshot, bool headshotImmune,
        bool burnImmune, bool isBurnDamage)
    {
        if (godMode) return PreDamageBlock.GodMode;
        if (isFallDamage && fallDamageImmune) return PreDamageBlock.FallDamageImmune;
        if (isHeadshot && headshotImmune) return PreDamageBlock.HeadshotImmune;
        if (burnImmune && isBurnDamage) return PreDamageBlock.BurnImmune;
        return PreDamageBlock.None;
    }

    /// <summary>
    /// Burn damage is either flagged DMG_BURN or comes from a fire entity
    /// (inferno/entityflame/env_fire inflictor, inferno ability).
    /// </summary>
    public static bool IsBurnDamage(DamageTypes_t bits, string? inflictorName, string? abilityName)
    {
        if ((bits & DamageTypes_t.DMG_BURN) != 0)
            return true;
        string infName = inflictorName ?? string.Empty;
        string abName = abilityName ?? string.Empty;
        return infName.Equals("inferno", StringComparison.OrdinalIgnoreCase)
               || infName.Equals("entityflame", StringComparison.OrdinalIgnoreCase)
               || infName.Equals("env_fire", StringComparison.OrdinalIgnoreCase)
               || abName.Equals("inferno", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>PvP gate: a valid, distinct attacker on the other team (or anyone under FFA).</summary>
    public static bool IsPvp(
        bool attackerValid, bool attackerIsVictim,
        int attackerSlot, int victimSlot,
        bool ffaEnabled, int attackerTeamNum, int victimTeamNum)
        => attackerValid && !attackerIsVictim && attackerSlot != victimSlot
           && (ffaEnabled || attackerTeamNum != victimTeamNum);

    /// <summary>Hex knife-only enforcement still allows knife/bayonet and taser hits.</summary>
    public static bool IsAllowedHexMelee(string? weaponName)
    {
        string name = weaponName ?? string.Empty;
        return name.Contains("knife", StringComparison.OrdinalIgnoreCase)
               || name.Contains("bayonet", StringComparison.OrdinalIgnoreCase)
               || name.Contains("taser", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether victim passives (evasion/absorb/thorns/mirror...) need a
    /// SkillContext at all; standard gunfights skip the allocation.
    /// </summary>
    public static bool NeedsVictimTrigger(
        bool hasSession, bool hasRace, bool skillsDisabled,
        bool raceHasNonLethalVictimSkills, bool hasActiveItems, bool hasAnyVictimPassives)
        => hasSession && hasRace && !skillsDisabled
           && (raceHasNonLethalVictimSkills || hasActiveItems || hasAnyVictimPassives);

    /// <summary>Whether attacker skills/items need a SkillContext for this hit.</summary>
    public static bool NeedsAttackerTrigger(
        bool hasSession, bool hasRace, bool skillsDisabled,
        bool raceHasAttackerSkills, bool hasActiveItems)
        => hasSession && hasRace && !skillsDisabled
           && (raceHasAttackerSkills || hasActiveItems);

    /// <summary>
    /// Whether the lethal-save phase (cheat_death skills/items) may run for
    /// this victim; shared by the weapon-damage pipeline and synthetic skill
    /// damage so a 1-HP skill tick cannot bypass Cheat Death.
    /// </summary>
    public static bool CanLethalSave(
        bool hasSession, bool hasRace, bool skillsDisabled,
        bool raceHasCheatDeathSkill, bool hasActiveItems)
        => hasSession && hasRace && !skillsDisabled
           && (raceHasCheatDeathSkill || hasActiveItems);

    /// <summary>
    /// Approximates CS2's post-armor HP loss so lethal-save skills only
    /// trigger when a hit would actually kill. Fall/drown/burn/poison and leg
    /// hits ignore armor; headshots need a helmet; the weapon's raw
    /// VData.ArmorRatio (null/unknown = conservative 0.5 penetration) decides
    /// the split, capped by the armor actually available. Helmet and weapon
    /// ratio are lazy: the native reads behind them only happen when armor
    /// actually applies to this hit.
    /// </summary>
    public static float EstimatePostArmorDamage(
        float damage, int armor, DamageTypes_t dmgType, HitGroup_t hitGroup,
        bool isHeadshot, Func<bool> hasHelmet, Func<float?> weaponArmorRatio)
    {
        if (armor <= 0 || damage <= 0f)
            return damage;

        if ((dmgType & (DamageTypes_t.DMG_FALL | DamageTypes_t.DMG_DROWN | DamageTypes_t.DMG_BURN | DamageTypes_t.DMG_POISON)) != 0)
            return damage;

        if (hitGroup == HitGroup_t.HITGROUP_LEFTLEG || hitGroup == HitGroup_t.HITGROUP_RIGHTLEG)
            return damage;

        if (isHeadshot && !hasHelmet())
            return damage;

        // CS2 weapon armor penetration: VData.ArmorRatio * 0.5 (e.g. AK-47 1.55 -> 0.775, Glock 0.94 -> 0.47, HE/unknown -> 0.5)
        float? rawRatio = weaponArmorRatio();
        float armorRatio = rawRatio is > 0f ? rawRatio.Value * 0.5f : 0.5f;
        armorRatio = Math.Clamp(armorRatio, 0.1f, 1.0f);
        if (armorRatio >= 0.999f)
            return damage;

        float flNew = damage * armorRatio;
        float flArmor = (damage - flNew) * 0.5f;
        if (flArmor > armor)
        {
            flNew = damage - (armor * 2.0f);
        }

        return MathF.Max(0f, flNew);
    }
}

/// <summary>
/// Accumulates the pre-damage pipeline's damage mutations in order (victim
/// multiplier, attacker multiplier+bonus, timed attacker multiplier, incoming
/// amplification, shield absorb) and tracks how much of the final damage is
/// WCS bonus damage for the kill recap. Only increases count as bonus;
/// reductions never create negative bonus, and shield absorb caps the bonus
/// at the damage that actually remains.
/// </summary>
public sealed class DamagePipelineState
{
    public DamagePipelineState(float damage) => Damage = damage;

    public float Damage { get; private set; }
    public float WcsBonusDamage { get; private set; }
    public bool Modified { get; private set; }

    /// <summary>Victim-trigger multiplier (evasion/absorb): no bonus tracking.</summary>
    public void ApplyVictimMultiplier(float multiplier)
    {
        if (MathF.Abs(multiplier - 1.0f) > 0.001f)
        {
            Damage = MathF.Max(0f, Damage * multiplier);
            Modified = true;
        }
    }

    /// <summary>Attacker-trigger multiplier plus flat bonus damage.</summary>
    public void ApplyAttacker(float multiplier, float bonusDamage)
    {
        if (MathF.Abs(multiplier - 1.0f) > 0.001f || bonusDamage > 0f)
        {
            float before = Damage;
            Damage = MathF.Max(0f, Damage * multiplier + bonusDamage);
            if (Damage > before)
                WcsBonusDamage += Damage - before;
            Modified = true;
        }
    }

    /// <summary>Timed attacker damage multiplier (e.g. Archon form).</summary>
    public void ApplyTimedMultiplier(float multiplier)
    {
        if (MathF.Abs(multiplier - 1.0f) > 0.001f)
        {
            float before = Damage;
            Damage = MathF.Max(0f, Damage * multiplier);
            if (Damage > before)
                WcsBonusDamage += Damage - before;
            Modified = true;
        }
    }

    /// <summary>
    /// Incoming-damage amplification on hexed victims: only amplification
    /// above 1.01x applies, a multiplier below 1 never reduces damage here.
    /// </summary>
    public void ApplyIncomingMultiplier(float multiplier)
    {
        if (multiplier > 1.01f)
        {
            float before = Damage;
            Damage = MathF.Max(0f, Damage * multiplier);
            if (Damage > before)
                WcsBonusDamage += Damage - before;
            Modified = true;
        }
    }

    /// <summary>
    /// Applies energy-shield absorb. Returns true when the hit is fully
    /// absorbed (caller blocks it); otherwise caps the tracked WCS bonus at
    /// the remaining damage.
    /// </summary>
    public bool ApplyShieldAbsorb(int absorbed)
    {
        if (absorbed <= 0)
            return false;
        Damage = Math.Max(0, Damage - absorbed);
        if (Damage <= 0)
            return true;
        WcsBonusDamage = Math.Min(WcsBonusDamage, Damage);
        Modified = true;
        return false;
    }
}
