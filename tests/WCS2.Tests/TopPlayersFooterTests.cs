using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for the <c>!wcstop</c> own-rank footer helper (WCS-63).
/// </summary>
public sealed class TopPlayersFooterTests
{
    private static TopPlayerEntry Entry(ulong steamId, int totalLevel = 100)
        => new() { SteamId = steamId, Name = $"P{steamId}", TotalLevel = totalLevel };

    [Fact]
    public void ShouldShowOwnRank_FalseWhenPlayerIsInTopList()
    {
        var top = new[] { Entry(111), Entry(222), Entry(333) };

        Assert.False(TopPlayersFooter.ShouldShowOwnRank(top, 222));
    }

    [Fact]
    public void ShouldShowOwnRank_TrueWhenPlayerIsOutsideTopList()
    {
        var top = Enumerable.Range(1, 10).Select(i => Entry((ulong)(1000 + i))).ToList();

        Assert.True(TopPlayersFooter.ShouldShowOwnRank(top, 9999));
    }

    [Fact]
    public void ShouldShowOwnRank_FalseForEmptyListAndZeroSteamId()
    {
        Assert.False(TopPlayersFooter.ShouldShowOwnRank([], 222));
        Assert.False(TopPlayersFooter.ShouldShowOwnRank(new[] { Entry(111) }, 0));
    }

    [Fact]
    public void FormatOwnRank_FormatsRankTotalAndLevel()
    {
        Assert.Equal("Your rank: #23/140 (Total Lvl 57)",
            TopPlayersFooter.FormatOwnRank(rank: 23, totalPlayers: 140, totalLevel: 57));
    }

    [Fact]
    public void FormatOwnRank_TieCanShowRankInsideTopTen()
    {
        // GetPlayerRankAsync counts strictly higher total levels, while the top
        // list breaks ties by prestige/last-connect: a tied player can be absent
        // from the list yet rank #10 or better. The footer must still render.
        var top = Enumerable.Range(1, 10).Select(i => Entry((ulong)(1000 + i), totalLevel: 100)).ToList();

        Assert.True(TopPlayersFooter.ShouldShowOwnRank(top, 9999));
        Assert.Equal("Your rank: #10/11 (Total Lvl 100)",
            TopPlayersFooter.FormatOwnRank(rank: 10, totalPlayers: 11, totalLevel: 100));
    }
}
