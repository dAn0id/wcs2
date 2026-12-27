using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ProgressionAwardTests
{
    private readonly PlayerSession session = new() { IsLoaded = true };
    private readonly WcsConfig config = new() { XpInterval = 100 };

    [Theory]
    [InlineData(0, 3, 50, 300)]
    // WCS-140: at the cap the 250 surplus XP are discarded, only 50 are credited.
    [InlineData(2, 2, 0, 50)]
    public void SurplusXp_RollsOverUntilCap(int cap, int expectedLevel, int remainder, int expectedCredited)
    {
        var progress = session.CurrentProgress;
        progress.Xp = 50;
        session.ClearDirtyRaces();
        var award = ProgressionService.ApplyXp(session, cap, 300, 1, false, config);
        Assert.Equal(1, award.OldTotal);
        Assert.Equal(expectedLevel, progress.Level);
        Assert.Equal(expectedLevel, progress.Unused);
        Assert.Equal(remainder, progress.Xp);
        Assert.Equal(expectedCredited, award.Total);
        Assert.Equal(expectedLevel - 1, session.MapSession.LevelsGained);
        Assert.Equal(expectedCredited, session.MapSession.XpGained);
        Assert.Single(session.ToDbRecords(dirtyRacesOnly: true).Races);
    }

    [Fact]
    public void CapSurplus_OnlyMissingXpCredited()
    {
        // WCS-140 (codex): 10 XP short of max level, +500 requested -> 10 credited.
        var progress = session.CurrentProgress;
        progress.Xp = 90;
        var award = ProgressionService.ApplyXp(session, 2, 500, 1, false, config);
        Assert.Equal(10, award.Total);
        Assert.Equal(2, progress.Level);
        Assert.Equal(0, progress.Xp);
        Assert.Equal(10, session.MapSession.XpGained);
    }

    [Fact]
    public void CapSurplus_RestedBonusDoesNotInflateCreditedXp()
    {
        // WCS-140: rested bonus counts toward the gain, but the cap still limits
        // the credited amount to the 10 XP actually missing.
        var progress = session.CurrentProgress;
        progress.Xp = 90;
        session.RestedXp = 50;
        config.RestedXpEnabled = true;
        config.RestedXpGainedBase = 10;
        config.RestedXpGainedPercent = 0;
        var award = ProgressionService.ApplyXp(session, 2, 5, 1, false, config);
        Assert.Equal(10, award.Rested);
        Assert.Equal(10, award.Total);
        Assert.Equal(2, progress.Level);
        Assert.Equal(0, progress.Xp);
    }

    [Fact]
    public void CappedRace_DoesNotConsumeRestedXpOrAwardPoints()
    {
        session.RestedXp = 50;
        config.RestedXpEnabled = true;
        Assert.Equal(0, ProgressionService.ApplyXp(session, 1, 200, 2, true, config).Total);
        Assert.Equal(0, ProgressionService.ApplyLevels(session, 1, 2));
        Assert.Equal(50, session.RestedXp);
        Assert.Equal(1, session.CurrentProgress.Unused);
        Assert.Equal(0, session.MapSession.XpGained);
    }

    [Theory]
    [InlineData(false, 20)]
    [InlineData(true, 0)]
    public void RestedBonus_IsAddedAfterScalingForHumansOnly(bool bot, int bonus)
    {
        session.IsBot = bot;
        session.RestedXp = 50;
        config.RestedXpEnabled = true;
        config.RestedXpGainedBase = 10;
        config.RestedXpGainedPercent = 0.25f;
        config.FeaturedRaceEnabled = true;
        config.FeaturedRaceXpFactor = 1.5f;
        var award = ProgressionService.ApplyXp(session, 0, 20, 2, true, config);
        Assert.True(award.Featured);
        Assert.Equal(60, award.Scaled);
        Assert.Equal(bonus, award.Rested);
        Assert.Equal(50 - bonus, session.RestedXp);
        Assert.Equal(60 + bonus, session.CurrentProgress.Xp);
        Assert.Equal(bot ? 0 : 80, session.MapSession.XpGained);
    }

    [Fact]
    public void LevelChanges_ClampAndReconcileSpentPoints()
    {
        var p = session.CurrentProgress;
        p.Xp = 30;
        Assert.Equal(4, ProgressionService.ApplyLevels(session, 5, 10));
        Assert.Equal(0, p.Xp);
        p.Skills["bash"] = 2;
        p.Unused = 3;
        Assert.Equal(-2, ProgressionService.ApplyLevels(session, 5, -2));
        Assert.Equal(1, p.Unused);
        Assert.Equal(2, p.Skills["bash"]);
        Assert.Equal(-3, ProgressionService.ApplyLevels(session, 5, -10));
        Assert.Empty(p.Skills);
        Assert.Equal(0, p.Unused);
        Assert.Equal(0, p.Level);
    }

    [Fact]
    public void IncrementalSave_OnlyWritesChangedRaceAndItsSkills()
    {
        session.GetOrCreateRaceProgress("other").Skills["passive"] = 1;
        var progress = session.CurrentProgress;
        progress.Unused = 0;
        progress.Skills["speed"] = 1;
        session.ClearDirtyRaces();
        ProgressionService.ApplyXp(session, 0, 125, 1, false, config);
        var snapshot = session.ToDbRecords(dirtyRacesOnly: true);
        var race = Assert.Single(snapshot.Races);
        Assert.Equal(session.CurrentRaceKey, race.RaceKey);
        Assert.Equal(25, race.Xp);
        Assert.Equal(2, race.Level);
        Assert.Equal(1, race.Unused);
        var skill = Assert.Single(snapshot.Skills);
        Assert.Equal(race.RaceKey, skill.RaceKey);
        Assert.Equal("speed", skill.SkillKey);
        Assert.Equal(2, session.ToDbRecords().Races.Count);
    }
}
