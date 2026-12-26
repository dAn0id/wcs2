using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

public class AdminGivePrestigeTests
{
    [Fact]
    public void DefaultCapCountsOnlySixtyEarnedRanksPerRace()
    {
        int cap = new WCS2.Config.WcsConfig().PrestigeMax;
        Assert.Equal(60, cap);
        var race = new RaceProgress { Prestige = 59, PrestigeGranted = 60 };
        Assert.False(race.AtPrestigeCap(cap));
        race.Prestige++;
        Assert.True(race.AtPrestigeCap(cap));
        Assert.False(race.AtPrestigeCap(0));
    }

    [Theory]
    [InlineData("-1", -1)]
    [InlineData("+12", 12)]
    [InlineData("300", 300)]
    public void Parse(string input, int expected)
    {
        Assert.True(AdminGivePrestigeCommand.TryParse(["Red", "Fox", input], out var query, out var value, out _));
        Assert.Equal("Red Fox", query);
        Assert.Equal(expected, value);
    }

    [Fact]
    public void GrantsNeverConsumeEarnedCapOrRevokeEarnedRanks()
    {
        var session = new PlayerSession();
        var race = session.CurrentProgress;
        race.Prestige = 9;
        race.GrantPrestige(7);
        race.GrantPrestige(3);
        Assert.False(race.AtPrestigeCap(10));
        Assert.Equal(19, session.TotalPrestige);
        var definition = new WCS2.Config.RaceDefinition { Key = session.CurrentRaceKey };
        Assert.Equal(19, WCS2.Hud.SkillBarState.Capture(session, definition, 80)?.Prestige);
        var lines = MyInfoFormatter.FormatLines(new WCS2.Config.RaceDefinition(), race, 80, 0);
        Assert.Contains("★19", lines[0]);
        Assert.Contains("9 earned, 10 granted", lines[0]);
        race.Prestige++;
        Assert.True(race.AtPrestigeCap(10));
        Assert.False(race.AtPrestigeCap(0));
        Assert.Equal(20, session.CurrentRacePrestige);
        race.GrantPrestige(-5);
        Assert.Equal(15, session.TotalPrestige);
        race.GrantPrestige(int.MinValue);
        Assert.Equal(10, session.TotalPrestige);
        Assert.Equal(10, race.Prestige);
        Assert.Equal(0, race.PrestigeGranted);
    }

    [Fact]
    public void Guards()
    {
        Assert.False(AdminGivePrestigeCommand.CanRun(false, false));
        Assert.True(AdminGivePrestigeCommand.CanRun(true, false));
        Assert.True(AdminGivePrestigeCommand.CanRun(false, true));
        Assert.Equal(2, PlayerInfo.MatchNameIndices(["Red Fox", "Red Bird"], "Red").Count);
        Assert.False(AdminGivePrestigeCommand.TryParse(["Fox", "x"], out _, out _, out _));
        Assert.False(AdminGivePrestigeCommand.TryParse([], out _, out _, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task DisplayChangePreservesUnlocksAcrossSave(int value)
    {
        var session = new PlayerSession { SteamId = 42, BankLevel = 7 };
        var race = session.CurrentProgress;
        race.Prestige = 2;
        race.Level = 4;
        race.Unused = 3;
        race.Xp = 9;
        race.Skills["test"] = 1;
        int before = session.RecalculateTotalLevel(_ => 32);
        race.GrantPrestige(value);
        Assert.Equal(before, session.TotalLevel);
        Assert.Equal((4, 3, 9, 1, 7), (race.Level, race.Unused, race.Xp, race.Skills["test"], session.BankLevel));
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            using var repo = new SqliteWcsRepository(Path.Combine(dir.FullName, "test.sqlite"), NullLogger.Instance);
            await repo.InitializeAsync();
            var records = session.ToDbRecords();
            Assert.True(repo.EnqueueSavePlayer(records.Player, records.Races, records.Skills));
            Assert.True(await repo.FlushAsync());
            var saved = Assert.Single((await repo.LoadPlayerAsync(42)).Races);
            Assert.Equal(2, saved.Prestige);
            Assert.Equal(value, saved.PrestigeGranted);
            Assert.Equal(2, Assert.Single(await repo.GetTopPlayersAsync()).TotalPrestige);
            Assert.Equal(2, Assert.Single(await repo.GetTopPlayersByRaceAsync(race.RaceKey)).Prestige);
            race.Prestige++;
            Assert.Equal(value + 3, session.CurrentRacePrestige);
            Assert.Equal(before + 32, session.TotalLevel);
        }
        finally { dir.Delete(true); }
    }
}
