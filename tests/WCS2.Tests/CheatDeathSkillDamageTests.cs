using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-21: Cheat Death must get a chance to save against lethal synthetic skill
/// damage (burn/ward/chain ticks), while non-lethal skill damage and weapon
/// damage never enter the lethal-save phase.
/// </summary>
public sealed class CheatDeathSkillDamageTests
{
    [Theory]
    [InlineData(true, 1, 1, true)]    // 1-HP burn tick is lethal
    [InlineData(true, 50, 55, true)]  // overkill skill damage
    [InlineData(true, 50, 50, true)]  // exactly lethal
    [InlineData(true, 50, 49, false)] // non-lethal skill damage: no save phase
    [InlineData(false, 1, 100, false)] // weapon damage uses the pre-damage hook instead
    [InlineData(true, 0, 10, false)]  // already dead
    public void IsLethalSkillDamage_GatesSavePhase(bool isSkillDamage, int health, int damage, bool expected)
    {
        Assert.Equal(expected, CombatService.IsLethalSkillDamage(isSkillDamage, health, damage));
    }
}
