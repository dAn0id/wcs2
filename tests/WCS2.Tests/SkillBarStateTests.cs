using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class SkillBarStateTests
{
    [Theory]
    [InlineData(SkillTrigger.PlayerAttacker, true, true, true)]
    [InlineData(SkillTrigger.PlayerVictim, true, true, true)]
    [InlineData(SkillTrigger.PlayerKill, true, true, true)]
    [InlineData(SkillTrigger.PlayerVictim, false, true, false)]
    [InlineData(SkillTrigger.PlayerAttacker, true, false, false)]
    [InlineData(SkillTrigger.PlayerSpawn, true, true, false)]
    [InlineData(SkillTrigger.PlayerUltimate, true, true, false)]
    public void CombatPulseOnlyForAppliedAutoSkills(SkillTrigger trigger, bool activated, bool applied, bool expected)
        => Assert.Equal(expected, SkillExecutionEngine.ShouldPulse(trigger, activated, applied));

    [Fact]
    public void SustainedFireAllowsThePreviousPulseToFade()
    {
        Assert.True(SkillHud.CanPulse(1f, float.NegativeInfinity));
        Assert.False(SkillHud.CanPulse(1.5f, 1f));
        Assert.True(SkillHud.CanPulse(1.81f, 1f));
        Assert.True(SkillHud.CanPulse(0f, 100f));
    }

    [Fact]
    public void ReviveRestoresBarButMatchPanelOverridesLifeAndPreviews()
    {
        Assert.False(SkillHud.ShowLiveBar(false, false, false));
        Assert.True(SkillHud.ShowLiveBar(false, true, false));
        Assert.False(SkillHud.ShowLiveBar(true, true, false));
        Assert.False(SkillHud.ShowLiveBar(true, false, true));
        Assert.True(SkillHud.ShowLiveBar(false, true, false));
    }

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
        session.CurrentProgress.Unused = 3;
        session.GetOrPeekRaceProgress("next").Unused = 8;
        var bar = Assert.IsType<SkillBarState>(SkillBarState.Capture(session, race, 1520));
        Assert.Equal((19, 750, 1520), (bar.Level, bar.Xp, bar.RequiredXp));
        Assert.Equal(3, bar.Unspent);
        session.CurrentProgress.Unused = 0;
        Assert.Equal(0, SkillBarState.Capture(session, race, 1520)!.Unspent);
        Assert.Equal(0, bar.Slots[0].Level);
        Assert.True(bar.Slots[1].Ultimate);
        Assert.Equal(4, bar.Slots[1].Level);
        Assert.Null(SkillBarState.Capture(session, new RaceDefinition { Key = "next" }, 80));
    }

    [Theory]
    [InlineData(0, 9, 8, 0)]
    [InlineData(8, 8, 8, 0)]
    [InlineData(8, 8, 7, 1)]
    [InlineData(8, 8, 0, 3)]
    [InlineData(8, 4, 0, 0)]
    public void HudOnlyShowsSpendablePointsWithoutChangingProgress(int cap, int level, int rank, int expected)
    {
        var session = new PlayerSession { CurrentRaceKey = "test" };
        var race = new RaceDefinition { Key = "test", MaxLevel = cap, Skills = [
            new() { Key = "skill", MaxLevel = 8, RequiredLevel = 5 }
        ] };
        session.CurrentProgress.Level = level;
        session.SetSkillLevel("skill", rank);
        session.CurrentProgress.Unused = 3;
        Assert.Equal(expected, SkillBarState.Capture(session, race, 80)!.Unspent);
        Assert.Equal(3, session.CurrentProgress.Unused);
    }

    [Theory]
    [InlineData(11.25f, 12)]
    [InlineData(1f, 1)]
    [InlineData(0.1f, 1)]
    [InlineData(0f, 0)]
    public void CountdownRoundsUp(float seconds, int expected)
        => Assert.Equal(expected, SkillBarState.Countdown(seconds));
}
