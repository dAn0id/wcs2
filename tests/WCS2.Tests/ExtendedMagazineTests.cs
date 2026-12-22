using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-28: Unit tests for Extended Magazine (+50% clip scaling per weapon), full reloads, and per-handle reload vs. weapon-switch-back gating.
/// </summary>
public sealed class ExtendedMagazineTests
{
    [Theory]
    [InlineData(30, 1.5f, 45)]   // AK-47 / M4A4
    [InlineData(20, 1.5f, 30)]   // M4A1-S / Glock
    [InlineData(12, 1.5f, 18)]   // USP-S
    [InlineData(7, 1.5f, 11)]    // Desert Eagle (10.5 -> 11)
    [InlineData(5, 1.5f, 8)]     // AWP (7.5 -> 8)
    [InlineData(50, 1.5f, 75)]   // P90
    [InlineData(150, 2.0f, 250)] // Clamped at 250
    [InlineData(30, 1.0f, 30)]   // Identity at 1.0x
    [InlineData(30, 0.5f, 30)]   // Sub-1 multiplier does not shrink
    [InlineData(0, 1.5f, 0)]     // Zero base clip -> 0
    public void ResolveExtendedClip_ScalesPerWeaponCapacity(int baseMax, float multiplier, int expected)
    {
        Assert.Equal(expected, WeaponService.ResolveExtendedClip(baseMax, multiplier));
    }

    [Theory]
    [InlineData(30, 45)]
    [InlineData(45, 45)]
    [InlineData(29, 29)]
    [InlineData(0, 0)]
    public void ExtendFullClip_OnlyBoostsFullBaseMagazine(int clip, int expected)
    {
        Assert.Equal(expected, WeaponService.ExtendFullClip(clip, 30, 1.5f));
    }

    [Fact]
    public void ExtendedMagazine_EveryReloadIncludingLastReceivesBonus()
    {
        int clip = WeaponService.ExtendFullClip(30, 30, 1.5f);
        Assert.Equal(45, clip);
        foreach (int previous in new[] { 12, 0, 29 })
        {
            Assert.True(WeaponService.ShouldBoostActiveWeapon(true, previous, 30, 30, 1.5f));
            clip = WeaponService.ExtendFullClip(30, 30, 1.5f);
            Assert.Equal(45, clip);
        }
    }

    [Theory]
    [InlineData(1, 2, 8, 1.5f, false)] // Shell-by-shell reload still in progress
    [InlineData(0, 30, 30, 1.5f, true)]   // Empty reload finished -> boost
    [InlineData(12, 30, 30, 1.5f, true)]  // Tactical reload finished -> boost
    [InlineData(45, 44, 30, 1.5f, false)] // Firing shot -> do not boost
    [InlineData(30, 29, 30, 1.5f, false)] // Firing shot -> do not boost
    [InlineData(30, 45, 30, 1.5f, false)] // Already boosted (> baseMax) -> do not re-trigger
    [InlineData(0, 30, 30, 1.0f, false)]  // No active multiplier -> do not boost
    [InlineData(-1, 30, 30, 1.5f, false)] // Uninitialized previousClip -> false
    public void ShouldApplyReloadClipBoost_DetectsReloadCompletionOnly(
        int previousClip,
        int currentClip,
        int baseMax,
        float multiplier,
        bool expected)
    {
        Assert.Equal(expected, WeaponService.ShouldApplyReloadClipBoost(previousClip, currentClip, baseMax, multiplier));
    }

    [Theory]
    [InlineData(20, 13, 1, 19)]
    [InlineData(20, 12, 1, 19)]
    [InlineData(20, 19, 1, 19)]
    [InlineData(20, 13, 2, 18)]
    [InlineData(20, 13, 0, 13)]
    [InlineData(14, 13, 1, 13)]
    [InlineData(13, 12, 1, 12)]
    [InlineData(20, 0, 1, 0)]
    public void P2000_RepairsOnlyClampedShots(int previous, int observed, int shots, int expected)
        => Assert.Equal(expected, WeaponService.ReconcileExtendedClip(previous, observed, 13, shots));

    [Fact]
    public void P2000_CountsDownAllTwentyShots()
    {
        int clip = WeaponService.ExtendFullClip(13, 13, 1.5f);
        for (int remaining = 19; remaining >= 0; remaining--)
        {
            int observed = Math.Min(13, clip - 1);
            clip = WeaponService.ReconcileExtendedClip(clip, observed, 13, 1);
            Assert.Equal(remaining, clip);
        }
    }

    [Theory]
    [InlineData(19, 13, 3, 2, false, true)]  // Reload from above base
    [InlineData(13, 13, 1, 0, false, true)]  // Same clip, final spare
    [InlineData(5, 13, 3, 2, false, true)]
    [InlineData(0, 13, 1, 0, false, true)]
    [InlineData(5, 13, 3, 2, true, false)]   // Animation still running
    [InlineData(19, 13, 3, 2, true, false)]
    [InlineData(13, 13, 3, 3, false, false)] // Cancel or switch back
    [InlineData(14, 13, 3, 3, false, false)] // Shot
    [InlineData(19, 0, 3, 2, false, false)]  // No full magazine
    [InlineData(20, 20, 3, 2, false, false)] // Already boosted
    public void P2000_ReloadUsesCompletedMagazineSwap(int before, int clip, int oldReserve,
        int reserve, bool reloading, bool expected)
    {
        bool boost = WeaponService.ShouldBoostActiveWeapon(true, before, clip, 13, 1.5f,
            oldReserve, reserve, reloading);
        Assert.Equal(expected, boost);
        if (boost) Assert.Equal(20, WeaponService.ExtendFullClip(clip, 13, 1.5f));
    }

    [Fact]
    public void ShouldBoostActiveWeapon_BlocksWeaponSwitchBackExploit()
    {
        // Unseen AK at full base clip (30) -> boosts once to 45
        Assert.True(WeaponService.ShouldBoostActiveWeapon(hasTrackedHandle: false, previousClipForHandle: 0, currentClip: 30, baseMaxClip: 30, multiplier: 1.5f));

        // Player fires AK from 45 down to 30, switches to pistol, then switches back to the same AK handle at 30:
        // handle is already tracked with previousClip == 30, so switching back must NOT re-boost to 45.
        Assert.False(WeaponService.ShouldBoostActiveWeapon(hasTrackedHandle: true, previousClipForHandle: 30, currentClip: 30, baseMaxClip: 30, multiplier: 1.5f));

        // Player then fires 1 more shot (29) and completes a real reload back to 30 -> boosts cleanly!
        Assert.True(WeaponService.ShouldBoostActiveWeapon(hasTrackedHandle: true, previousClipForHandle: 29, currentClip: 30, baseMaxClip: 30, multiplier: 1.5f));
    }
}
