using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class SkillBarStateTests
{
    [Theory]
    [InlineData(975, 1520, 64)]
    [InlineData(999, 100, 100)]
    [InlineData(-5, 100, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(int.MaxValue, int.MaxValue, 100)]
    public void BarUsesBoundedPercentage(int xp, int target, int percent)
        => Assert.Equal(percent, SkillHud.Percent(xp, target));

    [Fact]
    public void UsesActiveRaceOrderAndIncludesUnlearnedSkills()
    {
        var session = new PlayerSession { CurrentRaceKey = "orcish_horde", PendingRaceKey = "next" };
        var race = new RaceDefinition { Key = "orcish_horde", Name = "Orcish Horde", Skills = [
            new() { Key = "reincarnation" },
            new() { Key = "chain_lightning", Trigger = SkillTrigger.PlayerUltimate }
        ] };
        session.SetSkillLevel("chain_lightning", 4);
        session.CurrentProgress.Level = 19;
        session.CurrentProgress.Xp = 750;
        var bar = Assert.IsType<SkillBarState>(SkillBarState.Capture(session, race, 1520));
        Assert.Equal((19, 750, 1520), (bar.Level, bar.Xp, bar.RequiredXp));
        Assert.Equal(0, bar.Slots[0].Level);
        Assert.True(bar.Slots[1].Ultimate);
        Assert.Equal(4, bar.Slots[1].Level);
        Assert.Null(SkillBarState.Capture(session, new RaceDefinition { Key = "next" }, 80));
    }

    [Theory]
    [InlineData(11.25f, 12)]
    [InlineData(1f, 1)]
    [InlineData(0.1f, 1)]
    [InlineData(0f, 0)]
    public void CountdownRoundsUp(float seconds, int expected)
        => Assert.Equal(expected, SkillBarState.Countdown(seconds));
}
