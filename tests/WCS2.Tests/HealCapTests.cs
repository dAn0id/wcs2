using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-32: CombatService.ResolveHealCap must respect lowered race MaxHealth (e.g. 40/50 HP)
/// instead of inflating to 100, while still honoring explicit caps and safe fallback when MaxHealth &lt;= 0.
/// </summary>
public sealed class HealCapTests
{
    [Theory]
    [InlineData(40, 0, 40)]    // Defiladed Destructor (40 base HP)
    [InlineData(50, 0, 50)]    // Archon Sorcerer (50 base HP)
    [InlineData(100, 0, 100)]  // Standard 100 HP
    [InlineData(150, 0, 150)]  // Boosted max HP race
    [InlineData(0, 0, 100)]    // Uninitialized/zero MaxHealth falls back to 100
    [InlineData(-10, 0, 100)]  // Invalid negative MaxHealth falls back to 100
    [InlineData(50, 80, 80)]   // Explicit cap overrides lowered MaxHealth
    [InlineData(150, 120, 120)] // Explicit cap overrides higher MaxHealth
    [InlineData(0, 75, 75)]    // Explicit cap overrides uninitialized MaxHealth
    public void ResolveHealCap_RespectsLoweredRaceMaxHealthAndExplicitCap(
        int pawnMaxHealth,
        int explicitCap,
        int expected)
    {
        Assert.Equal(expected, CombatService.ResolveHealCap(pawnMaxHealth, explicitCap));
    }
}
