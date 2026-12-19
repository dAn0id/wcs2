using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>wcs_set_race</c> argument parsing and player name resolution (WCS-67).
/// </summary>
public sealed class AdminSetRaceCommandTests
{
    [Fact]
    public void TryParse_AcceptsSteamIdSingleWordAndMultiWordNames()
    {
        Assert.True(AdminSetRaceCommand.TryParse(["76561198000000001", "chronomancer"], out string q1, out string r1, out string e1));
        Assert.Equal("76561198000000001", q1);
        Assert.Equal("chronomancer", r1);
        Assert.Equal(string.Empty, e1);

        Assert.True(AdminSetRaceCommand.TryParse(["Player", "With", "Spaces", "undead_scourge"], out string q2, out string r2, out string e2));
        Assert.Equal("Player With Spaces", q2);
        Assert.Equal("undead_scourge", r2);
        Assert.Equal(string.Empty, e2);
    }

    [Fact]
    public void TryParse_RejectsMissingOrBlankArguments()
    {
        Assert.False(AdminSetRaceCommand.TryParse([], out _, out _, out string e1));
        Assert.Contains("Usage:", e1);

        Assert.False(AdminSetRaceCommand.TryParse(["only_one"], out _, out _, out string e2));
        Assert.Contains("Usage:", e2);

        Assert.False(AdminSetRaceCommand.TryParse(["   ", "undead_scourge"], out _, out _, out string e3));
        Assert.Contains("Usage:", e3);

        Assert.False(AdminSetRaceCommand.TryParse(["Alice", "   "], out _, out _, out string e4));
        Assert.Contains("Invalid race key", e4);

        Assert.False(AdminSetRaceCommand.TryParse(["Alice", "two words"], out _, out _, out string e5));
        Assert.Contains("Invalid race key", e5);
    }

    [Fact]
    public void PlayerLookup_DistinguishesExactUniqueAndAmbiguousMatches()
    {
        var names = new[] { "Dan", "Daniel", "Danny", "Alice" };
        // Exact match wins over substring matches
        Assert.Equal([0], PlayerInfo.MatchNameIndices(names, "Dan"));
        // Ambiguous substring returns multiple indices
        Assert.Equal(3, PlayerInfo.MatchNameIndices(names, "Da").Count);
        // Unique match
        Assert.Equal([3], PlayerInfo.MatchNameIndices(names, "Ali"));
        // No match
        Assert.Empty(PlayerInfo.MatchNameIndices(names, "Zoe"));
    }
}
