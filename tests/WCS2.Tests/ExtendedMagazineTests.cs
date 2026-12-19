using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-28: Unit tests for Extended Magazine (+50% clip scaling per weapon), reserve ammo
/// deduction (no free bullets), and per-handle reload vs. weapon-switch-back gating.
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
    [InlineData(30, 90, 30, 1.5f, 45, 75)] // Full boost drawn from reserve (total 120 preserved)
    [InlineData(30, 89, 30, 1.5f, 45, 74)] // Tactical reload 29->30 then +15 from reserve
    [InlineData(30, 6, 30, 1.5f, 36, 0)]   // Low reserve caps boost; zero free bullets created
    [InlineData(30, 0, 30, 1.5f, 30, 0)]   // Empty reserve -> no boost
    [InlineData(45, 75, 30, 1.5f, 45, 75)] // Already boosted -> unchanged
    [InlineData(30, 90, 30, 1.0f, 30, 90)] // 1.0x -> unchanged
    public void ComputeClipExtensionFromReserve_DrawsExtraAmmoFromReserveOnly(
        int currentClip,
        int reserveAmmo,
        int baseMax,
        float multiplier,
        int expectedClip,
        int expectedReserve)
    {
        var (newClip, newReserve) = WeaponService.ComputeClipExtensionFromReserve(currentClip, reserveAmmo, baseMax, multiplier);
        Assert.Equal(expectedClip, newClip);
        Assert.Equal(expectedReserve, newReserve);
    }

    [Theory]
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
