using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-34: Unit tests for wcs_playerinfo argument parsing, online name matching and formatting.
/// </summary>
public sealed class PlayerInfoTests
{
    [Theory]
    [InlineData("76561198000000034", true, 76561198000000034UL)]
    [InlineData(" 76561198000000034 ", true, 76561198000000034UL)]
    [InlineData("\"76561198000000034\"", true, 76561198000000034UL)]
    [InlineData("7656119800000003", false, 0UL)]   // 16 digits
    [InlineData("765611980000000340", false, 0UL)] // 18 digits
    [InlineData("12345678901234567", false, 0UL)]  // wrong prefix
    [InlineData("Anna", false, 0UL)]
    [InlineData("", false, 0UL)]
    [InlineData(null, false, 0UL)]
    public void TryParseSteamId64_AcceptsOnlyPlausibleSteamId64(string? raw, bool expectedOk, ulong expectedId)
    {
        bool ok = PlayerInfo.TryParseSteamId64(raw, out ulong steamId);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedId, steamId);
    }

    [Fact]
    public void MatchNameIndices_ExactMatchBeatsSubstringAndReportsAmbiguity()
    {
        var names = new List<string> { "Anna", "Annabelle", "Bo", "anna2" };

        Assert.Equal(new[] { 0 }, PlayerInfo.MatchNameIndices(names, "anna"));   // exact wins
        Assert.Equal(new[] { 0, 1, 3 }, PlayerInfo.MatchNameIndices(names, "ann")); // ambiguous partial
        Assert.Equal(new[] { 2 }, PlayerInfo.MatchNameIndices(names, "BO"));
        Assert.Empty(PlayerInfo.MatchNameIndices(names, "xyz"));
        Assert.Empty(PlayerInfo.MatchNameIndices(names, "  "));
    }

    [Fact]
    public void FormatPlayerInfo_ShowsStatusRaceAndTotals()
    {
        var lines = PlayerInfo.FormatPlayerInfo(
            76561198000000034UL, "Anna", online: false, "Orcish Horde",
            raceLevel: 12, raceXp: 340, unusedPoints: 2,
            totalLevel: 87, racePrestige: 1, totalPrestige: 3, bankLevel: 5);

        Assert.Equal(3, lines.Count);
        Assert.Equal("Anna (76561198000000034) — offline", lines[0]);
        Assert.Contains("Orcish Horde Lv. 12", lines[1]);
        Assert.Contains("2 unspent skill point(s)", lines[1]);
        Assert.Contains("Total level: 87", lines[2]);
        Assert.Contains("Level bank: 5", lines[2]);
    }
}
