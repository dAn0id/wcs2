using WCS2.Config;
using WCS2.Hud;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class SpendPanelTests
{
    [Fact]
    public void AnchorDefaultsToRightAndStaysPlayerSpecific()
    {
        var hud = new SkillHud();
        Assert.False(hud.Centered(1));
        hud.ToggleAnchor(1);
        Assert.True(hud.Centered(1));
        Assert.False(hud.Centered(2));
        hud.ToggleAnchor(1);
        Assert.False(hud.Centered(1));
        hud.ToggleAnchor(2);
        hud.Disconnect(2);
        Assert.False(hud.Centered(2));
    }

    [Theory]
    [InlineData("spAdd0", 0, 4, 0)]
    [InlineData("spAdd3", 0, 4, 3)]
    [InlineData("spAdd0", 1, 5, 4)]
    [InlineData("spAdd1", 1, 5, -1)]
    [InlineData("spAdd4", 0, 8, -1)]
    [InlineData("spAdd00", 0, 1, -1)]
    [InlineData("spAll", 0, 4, -1)]
    [InlineData("spAdd0", -1, 1, -1)]
    [InlineData("spAdd0", int.MaxValue, 4, -1)]
    [InlineData("spAdd0", 0, 0, -1)]
    public void OnlyCurrentPageButtonsResolve(string id, int page, int count, int expected)
        => Assert.Equal(expected, PanoramaMenus.SkillIndex(id, page, count));

    [Theory]
    [InlineData(2, 6, 2, "+ 1")]
    [InlineData(0, 6, 2, "No points")]
    [InlineData(1, 5, 0, "Lvl 6")]
    [InlineData(2, 10, 4, "MAX")]
    public void ButtonExplainsAvailability(int points, int level, int rank, string expected)
        => Assert.Equal(expected, PanoramaMenus.ActionLabel(points, level, rank, new SkillDefinition { RequiredLevel = 6, MaxLevel = 4 }));

    [Fact]
    public void IconsPreferSkillKeyThenTrigger()
    {
        Assert.Equal("nade", PanoramaMenus.Icon(new() { Key = "critical_grenade", Trigger = SkillTrigger.PlayerAttacker }));
        Assert.Equal("guard", PanoramaMenus.Icon(new() { Key = "armor", Trigger = SkillTrigger.PlayerVictim }));
        Assert.Equal("blitz", PanoramaMenus.Icon(new() { Key = "storm", Trigger = SkillTrigger.PlayerUltimate }));
    }
}
