using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

public class AdminSetPrestigeTests
{
    [Theory]
    [InlineData("-1", 0, 0)]
    [InlineData("300", 0, 100)]
    [InlineData("8", 5, 5)]
    [InlineData("3", 5, 3)]
    public void Parse(string input, int max, int expected)
    {
        Assert.True(AdminSetPrestigeCommand.TryParse(["Red", "Fox", input], max, out var query, out var value, out _));
        Assert.Equal("Red Fox", query);
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Guards()
    {
        Assert.False(AdminSetPrestigeCommand.CanRun(false, false));
        Assert.True(AdminSetPrestigeCommand.CanRun(true, false));
        Assert.True(AdminSetPrestigeCommand.CanRun(false, true));
        Assert.Equal(2, PlayerInfo.MatchNameIndices(["Red Fox", "Red Bird"], "Red").Count);
        Assert.False(AdminSetPrestigeCommand.TryParse(["Fox", "x"], 0, out _, out _, out _));
        Assert.False(AdminSetPrestigeCommand.TryParse([], 0, out _, out _, out _));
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
        race.SetDisplayedPrestige(value);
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
            Assert.Equal(value, saved.Prestige);
            Assert.Equal(value - 2, saved.PrestigeOffset);
            race.Prestige++;
            Assert.Equal(value + 1, session.CurrentRacePrestige);
            Assert.Equal(before + 32, session.TotalLevel);
        }
        finally { dir.Delete(true); }
    }
}
