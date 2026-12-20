using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>wcs_reset_skills</c> argument parsing and player name
/// resolution (WCS-75). Name matching itself is PlayerInfo.MatchNameIndices
/// (exact beats substring), shared with wcs_give_xp / wcs_set_race.
/// </summary>
public sealed class AdminResetSkillsCommandTests
{
    [Fact]
    public void TryParse_AcceptsSteamIdSingleWordAndMultiWordNames()
    {
        Assert.True(AdminResetSkillsCommand.TryParse(["76561198000000001"], out string q1, out string e1));
        Assert.Equal("76561198000000001", q1);
        Assert.Equal(string.Empty, e1);
        Assert.True(PlayerInfo.TryParseSteamId64(q1, out ulong steamId));
        Assert.Equal(76561198000000001UL, steamId);

        Assert.True(AdminResetSkillsCommand.TryParse(["Daniel"], out string q2, out _));
        Assert.Equal("Daniel", q2);

        Assert.True(AdminResetSkillsCommand.TryParse(["Player", "With", "Spaces"], out string q3, out _));
        Assert.Equal("Player With Spaces", q3);
    }

    [Fact]
    public void TryParse_RejectsMissingOrBlankArguments()
    {
        Assert.False(AdminResetSkillsCommand.TryParse([], out _, out string e1));
        Assert.Equal("Usage: wcs_reset_skills <name|steamid64>", e1);

        Assert.False(AdminResetSkillsCommand.TryParse(["   "], out _, out string e2));
        Assert.Contains("Usage:", e2);

        Assert.False(AdminResetSkillsCommand.TryParse(["", " "], out _, out string e3));
        Assert.Contains("Usage:", e3);
    }

    [Fact]
    public void PlayerLookup_DistinguishesExactUniqueAmbiguousAndMissingMatches()
    {
        var names = new[] { "Dan", "Daniel", "Danny", "Alice" };
        // Exact match wins over substring matches
        Assert.Equal([0], PlayerInfo.MatchNameIndices(names, "Dan"));
        // Ambiguous substring returns multiple indices (handler reports them, no reset)
        Assert.Equal(3, PlayerInfo.MatchNameIndices(names, "Da").Count);
        // Unique match
        Assert.Equal([3], PlayerInfo.MatchNameIndices(names, "Ali"));
        // No match
        Assert.Empty(PlayerInfo.MatchNameIndices(names, "Zoe"));
    }
}
