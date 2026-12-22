using System.Text;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public class PrestigeDisplayTests
{
    [Fact]
    public void TotalFollowsPlayerAcrossRacesWithoutRenaming()
    {
        var player = new PlayerSession { PlayerName = "Daniel", CurrentRaceKey = "a" };
        player.GetOrCreateRaceProgress("a").Prestige = 1;
        player.GetOrCreateRaceProgress("b").Prestige = 2;
        player.CurrentRaceKey = "c";
        Assert.Equal("[\u26053] Daniel", PrestigeDisplay.Name(player.PlayerName, player.TotalPrestige));
        Assert.Equal("Orc [\u26053]", PrestigeDisplay.Scoreboard("Orc", player.TotalPrestige));
        Assert.Equal("Daniel", player.PlayerName);
    }

    [Theory]
    [InlineData("#Cstrike_Chat_All", true)]
    [InlineData("Cstrike_Chat_CT_Dead", true)]
    [InlineData("#Cstrike_Chat_T", true)]
    [InlineData("#Cstrike_Name_Change", false)]
    [InlineData(null, false)]
    public void FilterPlayerMessages(string? key, bool expected) =>
        Assert.Equal(expected, PrestigeDisplay.IsPlayerChat(key));

    [Fact]
    public void NoZeroOrDuplicateBadge()
    {
        Assert.Equal("Daniel", PrestigeDisplay.Name("Daniel", 0));
        Assert.Equal("Orc", PrestigeDisplay.Scoreboard("Orc", 0));
        Assert.Equal("[\u26051] Daniel", PrestigeDisplay.Name("[\u26051] Daniel", 1));
    }

    [Theory]
    [InlineData("Defiladed Destructor")]
    [InlineData("\U0001F409\U0001F409\U0001F409")]
    public void KeepBadgeAndValidUtf8(string race)
    {
        var tag = PrestigeDisplay.Scoreboard(race, 123);
        Assert.EndsWith("[\u2605123]", tag);
        Assert.True(tag.Length <= 12);
        Assert.True(new UTF8Encoding(false, true).GetByteCount(tag) <= 15);
    }
}
