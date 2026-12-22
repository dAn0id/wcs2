using WCS2.Config;
using WCS2.Hud;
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
        Assert.Equal("\u26053", PrestigeDisplay.ScoreboardTag(player.TotalPrestige));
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
    public void ScoreboardAndChatEachShowOneBracketPair()
    {
        var tag = PrestigeDisplay.ScoreboardTag(2);
        Assert.Equal("[\u26052] dAn!EL", $"[{tag}] dAn!EL");
        Assert.Equal("[\u26052] dAn!EL", PrestigeDisplay.Name("dAn!EL", 2));
    }

    [Fact]
    public void NoZeroOrDuplicateBadge()
    {
        Assert.Equal("Daniel", PrestigeDisplay.Name("Daniel", 0));
        Assert.Empty(PrestigeDisplay.ScoreboardTag(0));
        Assert.Equal("[\u26051] Daniel", PrestigeDisplay.Name("[\u26051] Daniel", 1));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(0, 3)]
    public void LiveBarKeepsRacePrestigeWhileScoreboardShowsTotal(int active, int other)
    {
        var player = new PlayerSession { CurrentRaceKey = "a" };
        var race = new RaceDefinition { Key = "a", Name = "Orcish Horde" };
        var progress = player.GetOrCreateRaceProgress("a");
        progress.Level = 9;
        progress.Prestige = active;
        player.GetOrCreateRaceProgress("b").Prestige = other;
        var bar = SkillBarState.Capture(player, race, 100)!;
        Assert.Equal(active, bar.Prestige);
        Assert.Equal(9, bar.Level);
        Assert.Equal(race.Name, bar.RaceName);
        progress.Prestige++;
        var updated = SkillBarState.Capture(player, race, 100)!;
        Assert.Equal(active + 1, updated.Prestige);
        Assert.Equal($"\u2605{active + other + 1}", PrestigeDisplay.ScoreboardTag(player.TotalPrestige));
    }
}
