using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class MapSessionStatsTests
{
    [Fact]
    public void Counters_AccumulateKillsDeathsXpAndLevels()
    {
        var stats = new MapSessionStats();
        stats.RecordKill();
        stats.RecordKill();
        stats.RecordDeath();
        stats.RecordXpAward(120, 1);
        stats.RecordXpAward(35, 0);

        Assert.Equal(2, stats.Kills);
        Assert.Equal(1, stats.Deaths);
        Assert.Equal(155, stats.XpGained);
        Assert.Equal(1, stats.LevelsGained);
        Assert.Equal(2.0, stats.KillDeathRatio);
    }

    [Fact]
    public void RecordXpAward_IgnoresZeroAndNegativeAwards()
    {
        var stats = new MapSessionStats();
        stats.RecordXpAward(0, 0);
        stats.RecordXpAward(-50, -1);

        Assert.Equal(0, stats.XpGained);
        Assert.Equal(0, stats.LevelsGained);
    }

    [Fact]
    public void KillDeathRatio_WithoutDeaths_IsKillCount()
    {
        var stats = new MapSessionStats();
        Assert.Equal(0.0, stats.KillDeathRatio);

        stats.RecordKill();
        stats.RecordKill();
        stats.RecordKill();
        Assert.Equal(3.0, stats.KillDeathRatio);
    }

    [Fact]
    public void Reset_ClearsAllCounters()
    {
        var stats = new MapSessionStats();
        stats.RecordKill();
        stats.RecordDeath();
        stats.RecordXpAward(200, 2);

        stats.Reset();

        Assert.Equal(0, stats.Kills);
        Assert.Equal(0, stats.Deaths);
        Assert.Equal(0, stats.XpGained);
        Assert.Equal(0, stats.LevelsGained);
    }

    [Fact]
    public void FormatChatLines_ShowsRaceKdAndGains()
    {
        var stats = new MapSessionStats();
        stats.RecordKill();
        stats.RecordKill();
        stats.RecordKill();
        stats.RecordDeath();
        stats.RecordDeath();
        stats.RecordXpAward(340, 2);

        var lines = stats.FormatChatLines("Undead Scourge", 12);

        Assert.Equal(2, lines.Count);
        Assert.Contains("Undead Scourge Lvl 12", lines[0]);
        Assert.Contains("3 kills / 2 deaths (K/D 1.50)", lines[0]);
        Assert.Contains("+340 XP gained, +2 level-ups", lines[1]);
    }
}
