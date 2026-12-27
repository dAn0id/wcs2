using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Pre-damage pipeline decisions: immunity ordering (burn before PvP),
/// trigger eligibility, multiplier/bonus accumulation and the post-armor
/// lethal-save estimate.
/// </summary>
public sealed class DamagePipelineLogicTests
{
    [Fact]
    public void DecidePrePvpBlock_OrderingGodmodeFallHeadshotBurn()
    {
        Assert.Equal(PreDamageBlock.GodMode, DamagePipelineLogic.DecidePrePvpBlock(
            godMode: true, isFallDamage: true, fallDamageImmune: true,
            isHeadshot: true, headshotImmune: true, burnImmune: true, isBurnDamage: true));
        Assert.Equal(PreDamageBlock.FallDamageImmune, DamagePipelineLogic.DecidePrePvpBlock(
            godMode: false, isFallDamage: true, fallDamageImmune: true,
            isHeadshot: true, headshotImmune: true, burnImmune: true, isBurnDamage: true));
        Assert.Equal(PreDamageBlock.HeadshotImmune, DamagePipelineLogic.DecidePrePvpBlock(
            godMode: false, isFallDamage: false, fallDamageImmune: true,
            isHeadshot: true, headshotImmune: true, burnImmune: true, isBurnDamage: true));
        Assert.Equal(PreDamageBlock.BurnImmune, DamagePipelineLogic.DecidePrePvpBlock(
            godMode: false, isFallDamage: false, fallDamageImmune: false,
            isHeadshot: false, headshotImmune: false, burnImmune: true, isBurnDamage: true));
        Assert.Equal(PreDamageBlock.None, DamagePipelineLogic.DecidePrePvpBlock(
            godMode: false, isFallDamage: true, fallDamageImmune: false,
            isHeadshot: true, headshotImmune: false, burnImmune: true, isBurnDamage: false));
    }

    [Theory]
    [InlineData(DamageTypes_t.DMG_BURN, null, null, true)]
    [InlineData(DamageTypes_t.DMG_BULLET, "inferno", null, true)]
    [InlineData(DamageTypes_t.DMG_BULLET, "entityflame", null, true)]
    [InlineData(DamageTypes_t.DMG_BULLET, "env_fire", null, true)]
    [InlineData(DamageTypes_t.DMG_BULLET, "weapon_molotov", "inferno", true)]
    [InlineData(DamageTypes_t.DMG_BULLET, "weapon_ak47", "weapon_ak47", false)]
    [InlineData(DamageTypes_t.DMG_BULLET, null, null, false)]
    public void IsBurnDamage_FlagOrFireEntity(DamageTypes_t bits, string? inflictor, string? ability, bool expected)
        => Assert.Equal(expected, DamagePipelineLogic.IsBurnDamage(bits, inflictor, ability));

    [Theory]
    // valid, isVictim, attSlot, vicSlot, ffa, attTeam, vicTeam, expected
    [InlineData(true, false, 1, 2, false, 2, 3, true)]
    [InlineData(true, false, 1, 2, false, 2, 2, false)] // same team, no FFA
    [InlineData(true, false, 1, 2, true, 2, 2, true)]   // FFA overrides team
    [InlineData(true, true, 1, 1, true, 2, 2, false)]   // self
    [InlineData(false, false, 1, 2, true, 2, 3, false)] // invalid attacker
    public void IsPvp_Gate(bool valid, bool isVictim, int attSlot, int vicSlot, bool ffa,
        int attTeam, int vicTeam, bool expected)
        => Assert.Equal(expected,
            DamagePipelineLogic.IsPvp(valid, isVictim, attSlot, vicSlot, ffa, attTeam, vicTeam));

    [Theory]
    [InlineData("weapon_knife", true)]
    [InlineData("weapon_bayonet", true)]
    [InlineData("weapon_taser", true)]
    [InlineData("weapon_ak47", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsAllowedHexMelee_KnifeBayonetTaserOnly(string? weapon, bool expected)
        => Assert.Equal(expected, DamagePipelineLogic.IsAllowedHexMelee(weapon));

    [Fact]
    public void TriggerEligibility_SessionRaceAndDisabledGateEverything()
    {
        Assert.True(DamagePipelineLogic.NeedsVictimTrigger(true, true, false, true, false, false));
        Assert.True(DamagePipelineLogic.NeedsVictimTrigger(true, true, false, false, true, false));
        Assert.True(DamagePipelineLogic.NeedsVictimTrigger(true, true, false, false, false, true));
        Assert.False(DamagePipelineLogic.NeedsVictimTrigger(true, true, false, false, false, false));
        Assert.False(DamagePipelineLogic.NeedsVictimTrigger(true, true, true, true, true, true));
        Assert.False(DamagePipelineLogic.NeedsVictimTrigger(false, true, false, true, true, true));
        Assert.False(DamagePipelineLogic.NeedsVictimTrigger(true, false, false, true, true, true));

        Assert.True(DamagePipelineLogic.NeedsAttackerTrigger(true, true, false, true, false));
        Assert.True(DamagePipelineLogic.NeedsAttackerTrigger(true, true, false, false, true));
        Assert.False(DamagePipelineLogic.NeedsAttackerTrigger(true, true, true, true, true));

        Assert.True(DamagePipelineLogic.CanLethalSave(true, true, false, true, false));
        Assert.True(DamagePipelineLogic.CanLethalSave(true, true, false, false, true));
        Assert.False(DamagePipelineLogic.CanLethalSave(true, true, false, false, false));
        Assert.False(DamagePipelineLogic.CanLethalSave(true, true, true, true, true));
    }

    [Fact]
    public void Pipeline_VictimMultiplierReducesWithoutBonus()
    {
        var state = new DamagePipelineState(100f);
        state.ApplyVictimMultiplier(0.5f);
        Assert.Equal(50f, state.Damage);
        Assert.Equal(0f, state.WcsBonusDamage);
        Assert.True(state.Modified);
    }

    [Fact]
    public void Pipeline_NearOneMultipliersAreIgnored()
    {
        var state = new DamagePipelineState(100f);
        state.ApplyVictimMultiplier(1.0005f);
        state.ApplyAttacker(0.9995f, 0f);
        state.ApplyTimedMultiplier(1f);
        Assert.Equal(100f, state.Damage);
        Assert.False(state.Modified);
    }

    [Fact]
    public void Pipeline_AttackerBonusCountsOnlyTheIncrease()
    {
        var state = new DamagePipelineState(40f);
        state.ApplyAttacker(1.5f, 10f); // 40*1.5+10 = 70, bonus 30
        Assert.Equal(70f, state.Damage);
        Assert.Equal(30f, state.WcsBonusDamage);

        var reduced = new DamagePipelineState(40f);
        reduced.ApplyAttacker(0.5f, 0f); // reduction creates no bonus
        Assert.Equal(20f, reduced.Damage);
        Assert.Equal(0f, reduced.WcsBonusDamage);
        Assert.True(reduced.Modified);
    }

    [Fact]
    public void Pipeline_TimedAndIncomingAmplification()
    {
        var state = new DamagePipelineState(50f);
        state.ApplyTimedMultiplier(2f);
        Assert.Equal(100f, state.Damage);
        Assert.Equal(50f, state.WcsBonusDamage);

        // Incoming multiplier at/below 1.01 never applies, even below 1.
        state.ApplyIncomingMultiplier(1.01f);
        state.ApplyIncomingMultiplier(0.5f);
        Assert.Equal(100f, state.Damage);

        state.ApplyIncomingMultiplier(1.5f);
        Assert.Equal(150f, state.Damage);
        Assert.Equal(100f, state.WcsBonusDamage);
    }

    [Fact]
    public void Pipeline_ShieldAbsorbCapsBonusAndReportsFullAbsorb()
    {
        var state = new DamagePipelineState(100f);
        state.ApplyAttacker(1f, 60f); // damage 160, bonus 60
        Assert.False(state.ApplyShieldAbsorb(120)); // 40 remains
        Assert.Equal(40f, state.Damage);
        Assert.Equal(40f, state.WcsBonusDamage); // capped at remaining damage

        var full = new DamagePipelineState(30f);
        Assert.True(full.ApplyShieldAbsorb(30));
        Assert.Equal(0f, full.Damage);

        var none = new DamagePipelineState(30f);
        Assert.False(none.ApplyShieldAbsorb(0));
        Assert.Equal(30f, none.Damage);
        Assert.False(none.Modified);
    }

    [Fact]
    public void Pipeline_DamageNeverGoesNegative()
    {
        var state = new DamagePipelineState(10f);
        state.ApplyVictimMultiplier(-2f);
        Assert.Equal(0f, state.Damage);
        var attacker = new DamagePipelineState(10f);
        attacker.ApplyAttacker(0f, -50f);
        Assert.Equal(0f, attacker.Damage);
    }

    [Theory]
    // damage, armor, type, hitGroup, headshot, helmet, weaponRatio, expected
    [InlineData(100f, 0, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, 1.55f, 100f)] // no armor
    [InlineData(0f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, 1.55f, 0f)]
    [InlineData(100f, 100, DamageTypes_t.DMG_FALL, HitGroup_t.HITGROUP_CHEST, false, false, 1.55f, 100f)] // fall ignores armor
    [InlineData(100f, 100, DamageTypes_t.DMG_BURN, HitGroup_t.HITGROUP_CHEST, false, false, 1.55f, 100f)]
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_LEFTLEG, false, false, 1.55f, 100f)] // legs unarmored
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_HEAD, true, false, 1.55f, 100f)] // no helmet
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_HEAD, true, true, 1.55f, 77.5f)] // AK ratio 1.55*0.5
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, null, 50f)] // unknown weapon fallback
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, 0f, 50f)] // non-positive ratio fallback
    [InlineData(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, 3f, 100f)] // ratio clamped to 1
    [InlineData(100f, 10, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, null, 80f)] // armor pool exhausted: 100-2*10
    [InlineData(30f, 5, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false, false, null, 20f)]
    public void EstimatePostArmorDamage_Cases(float damage, int armor, DamageTypes_t type,
        HitGroup_t hitGroup, bool headshot, bool helmet, float? ratio, float expected)
    {
        float actual = DamagePipelineLogic.EstimatePostArmorDamage(
            damage, armor, type, hitGroup, headshot, () => helmet, () => ratio);
        Assert.Equal(expected, actual, precision: 3);
    }

    [Fact]
    public void EstimatePostArmorDamage_NativeInputsAreLazy()
    {
        bool helmetRead = false, ratioRead = false;
        float Estimate(float damage, int armor, DamageTypes_t type, HitGroup_t hitGroup, bool headshot)
            => DamagePipelineLogic.EstimatePostArmorDamage(damage, armor, type, hitGroup, headshot,
                () => { helmetRead = true; return true; },
                () => { ratioRead = true; return 1.55f; });

        // No armor / armor-ignoring type / leg hit: neither native input is read.
        Assert.Equal(100f, Estimate(100f, 0, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false));
        Assert.Equal(100f, Estimate(100f, 100, DamageTypes_t.DMG_FALL, HitGroup_t.HITGROUP_CHEST, false));
        Assert.Equal(100f, Estimate(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_LEFTLEG, false));
        Assert.False(helmetRead);
        Assert.False(ratioRead);

        // Armored chest hit reads the weapon ratio but not the helmet.
        Assert.Equal(77.5f, Estimate(100f, 100, DamageTypes_t.DMG_BULLET, HitGroup_t.HITGROUP_CHEST, false), precision: 3);
        Assert.False(helmetRead);
        Assert.True(ratioRead);
    }
}
