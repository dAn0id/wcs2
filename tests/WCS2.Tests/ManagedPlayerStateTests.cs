using WCS2.Skills;
using System.Drawing;
using WCS2.Core;
using Xunit;
using static WCS2.Core.PlayerStateManager;

namespace WCS2.Tests;

public class ManagedPlayerStateTests
{
    [Fact]
    public void Movement_UsesLowestOverrideThenAddsAndMultiplies()
    {
        var s = new TransientPlayerState { BaseSpeed = 1.2f, AdditiveSpeed = .3f, BaseGravity = .8f };
        s.TimedSpeedEffects["slow"] = (.4f, false);
        s.TimedSpeedEffects["sprint"] = (2f, false);
        s.TimedSpeedEffects["bonus"] = (.1f, true);
        s.SpeedMultipliers["boots"] = 1.5f;
        s.TimedGravityOverrides["jump"] = .6f;
        s.TimedGravityOverrides["lift"] = .2f;
        s.GravityMultipliers["sock"] = .5f;
        Assert.Equal(.75f, ComputeEffectiveSpeed(s), 4);
        Assert.Equal(.1f, ComputeGravity(s), 4);
        s.TimedSpeedEffects.Clear();
        s.TimedGravityOverrides.Clear();
        Assert.Equal(2.25f, ComputeEffectiveSpeed(s), 4);
        Assert.Equal(.4f, ComputeGravity(s), 4);
        s.SpeedMultipliers["boost"] = 2;
        s.GravityMultipliers["boost"] = .01f;
        Assert.Equal(3, ComputeEffectiveSpeed(s));
        Assert.Equal(.05f, ComputeGravity(s));
        s.TimedSpeedEffects["root"] = (-5, true);
        s.SpeedMultipliers.Clear();
        s.BaseGravity = 10;
        s.GravityMultipliers.Clear();
        Assert.Equal(.1f, ComputeEffectiveSpeed(s));
        Assert.Equal(4, ComputeGravity(s));
    }

    [Fact]
    public void Render_CombinesLatestTintWithStrongestInvisibility()
    {
        var s = new TransientPlayerState { BaseRenderColor = Color.FromArgb(120, 10, 20, 30) };
        s.TimedRenderOverrides["burn"] = (Color.Red, 3);
        s.TimedRenderOverrides["cloak"] = (Color.FromArgb(50, Color.Blue), 2);
        Assert.Equal(Color.FromArgb(50, Color.Red), ComputeEffectiveRenderColor(s));
        s.TimedRenderOverrides.Remove("CLOAK");
        Assert.Equal(Color.FromArgb(120, Color.Red), ComputeEffectiveRenderColor(s));
        s.TimedRenderOverrides.Clear();
        Assert.Equal(s.BaseRenderColor, ComputeEffectiveRenderColor(s));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LifeReset_PreservesRoundLimitsAndOnlyKeepsRecapOnDeath(bool alive)
    {
        var manager = new PlayerStateManager(null!, null!);
        var s = manager.GetOrCreate(1);
        manager.IncrementRoundProcCount(1, "save");
        manager.RecordTotalDamageDealt(1, 2, 80);
        s.IsHexed = s.HexKnifeOnly = s.IsSpiritWalking = s.SpiritWalkBreakOnAttack = true;
        s.VoodooActive = s.UltimateImmune = s.FreezeImmune = s.FallDamageImmune = true;
        s.HasCustomInvisibility = s.IsFrozen = s.IsGodMode = s.NoRecoilEnabled = true;
        s.TimedSpeedEffects["slow"] = (.2f, false);
        s.GravityMultipliers["sock"] = .5f;
        s.TempHealthBonuses["aura"] = 30;
        s.CustomData["proc"] = true;
        s.PendingShots[3] = 2;
        s.BaseRenderColor = Color.Transparent;
        s.VictimMirrorMin = 3;
        s.VictimMirrorMax = 9;
        s.VictimDamageAbsorb = s.VictimEvasionChance = s.PassiveInfiniteAmmoChance = .5f;
        s.HexIncomingDamageMultiplier = 2;
        s.VoodooEvadedCount = s.VictimEvasionCount = 2;
        Assert.True(manager.IsHexed(1));
        Assert.True(manager.IsHexKnifeOnly(1));
        Assert.True(manager.IsSpiritWalking(1));
        Assert.True(manager.ShouldBreakSpiritWalkOnAttack(1));
        Assert.True(manager.IsUltimateImmune(1));
        Assert.Equal(3, manager.IncrementVictimEvasionCount(1));
        Assert.Equal(3, manager.IncrementVoodooEvadedCount(1));
        Assert.Equal(.5f, manager.GetInfiniteAmmoChance(1));
        ResetModifiers(s, alive);
        Assert.False(manager.IsHexed(1) || manager.IsHexKnifeOnly(1) || manager.IsSpiritWalking(1));
        Assert.False(manager.IsUltimateImmune(1) || manager.IsVoodooActive(1));
        Assert.False(s.IsGodMode || s.FallDamageImmune || s.IsFrozen || s.NoRecoilEnabled || s.HasCustomInvisibility);
        Assert.Equal(1, manager.GetIncomingDamageMultiplier(1));
        Assert.Equal(0, manager.GetVictimEvasionChance(1));
        Assert.Equal(0, manager.GetVictimDamageAbsorb(1));
        Assert.Equal(0, manager.GetVictimEvasionCount(1));
        Assert.Equal(0, manager.GetVoodooEvadedCount(1));
        Assert.Equal(0, manager.GetInfiniteAmmoChance(1));
        manager.GetVictimMirror(1, out int min, out int max, out _, out bool bypass, out string type);
        Assert.Equal((0, 0, false, "reflection"), (min, max, bypass, type));
        Assert.Equal(1, ComputeEffectiveSpeed(s));
        Assert.Equal(1, ComputeGravity(s));
        Assert.Equal(Color.White.ToArgb(), ComputeEffectiveRenderColor(s).ToArgb());
        Assert.Empty(s.PendingShots);
        Assert.Empty(s.TempHealthBonuses);
        Assert.Empty(s.CustomData);
        Assert.Equal(1, manager.GetRoundProcCount(1, "save"));
        Assert.Equal(alive ? 0 : 80, manager.GetAndClearWcsDamageRecap(1, 2).TotalDamage);
    }

    [Fact]
    public void Rewind_WrapsAndRejectsSamplesUnderAQuarterSecondOld()
    {
        var buffer = new RewindRingBuffer();
        Assert.False(buffer.TryGetClosest(1, 0, out _));
        for (int i = 0; i < 50; i++)
            buffer.Push(new(i * .25f, default, default, i));
        Assert.Equal(48, buffer.Count);
        Assert.True(buffer.TryGetClosest(13, 0, out var oldest));
        Assert.Equal(2, oldest.Health);
        Assert.True(buffer.TryGetClosest(13, 11.96f, out var nearest));
        Assert.Equal(48, nearest.Health);
        Assert.False(buffer.TryGetClosest(12.4f, 12.25f, out _));
        Assert.True(buffer.TryGetClosest(12.5f, 12.25f, out _));
        buffer.Clear();
        Assert.False(buffer.TryGetClosest(14, 12, out _));
    }

    [Fact]
    public void Grenades_TimedEffectsOverridePassivesUntilExpiryAndClearOnReset()
    {
        var manager = new PlayerStateManager(null!, null!);
        var state = manager.GetOrCreate(4);
        state.PassiveExplosiveMolotov = new ExplosiveMolotovConfig(BaseDamage: 60);
        state.PassivePoisonSmoke = new PoisonSmokeConfig(DamagePerTick: 3);
        state.PassiveDecoyTeleport = new DecoyTeleportConfig(true, true, 500, 0, 0, 0, "");
        state.TimedExplosiveMolotov = new ExplosiveMolotovConfig(BaseDamage: 90);
        state.TimedPoisonSmoke = new PoisonSmokeConfig(DamagePerTick: 7);
        state.TimedDecoyTeleport = new DecoyTeleportConfig(false, false, 900, 0, 0, 0, "");

        void Check(float damage, float tick, float distance)
        {
            Assert.True(manager.TryGetExplosiveMolotov(4, out var fire));
            Assert.True(manager.TryGetPoisonSmoke(4, out var smoke));
            Assert.True(manager.TryGetDecoyTeleport(4, out var teleport));
            Assert.Equal(damage, fire.BaseDamage);
            Assert.Equal(tick, smoke.DamagePerTick);
            Assert.Equal(distance, teleport.MaxDistance);
        }

        Check(90, 7, 900);
        state.TimedExplosiveMolotov = null;
        state.TimedPoisonSmoke = null;
        state.TimedDecoyTeleport = null;
        Check(60, 3, 500);
        ResetModifiers(state, true);
        Assert.False(manager.TryGetExplosiveMolotov(4, out _));
        Assert.False(manager.TryGetPoisonSmoke(4, out _));
        Assert.False(manager.TryGetDecoyTeleport(4, out _));
    }
}
