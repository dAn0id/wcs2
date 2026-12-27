using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-50: wcs_give_xp / wcs_give_bank argument parsing. The amount is the last
/// argument; the target query (name with spaces or SteamID64) is everything before
/// it. Name matching itself is PlayerInfo.MatchNameIndices (exact beats substring),
/// covered here for the ambiguous/missing cases the command reports.
/// </summary>
public sealed class AdminGrantCommandTests
{
    [Fact]
    public void Parse_NameAndAmount()
    {
        Assert.True(AdminGrantCommand.TryParse(
            new[] { "Daniel", "500" }, "wcs_give_xp", AdminGrantCommand.MaxXpAmount,
            out string query, out int amount, out string error));
        Assert.Equal("Daniel", query);
        Assert.Equal(500, amount);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void Parse_NameWithSpaces_AmountIsLastArgument()
    {
        Assert.True(AdminGrantCommand.TryParse(
            new[] { "John", "Doe", "Jr", "10" }, "wcs_give_bank", AdminGrantCommand.MaxBankAmount,
            out string query, out int amount, out _));
        Assert.Equal("John Doe Jr", query);
        Assert.Equal(10, amount);
    }

    [Fact]
    public void Parse_SteamId64Query()
    {
        Assert.True(AdminGrantCommand.TryParse(
            new[] { "76561197960265728", "100" }, "wcs_give_xp", AdminGrantCommand.MaxXpAmount,
            out string query, out int amount, out _));
        Assert.Equal(100, amount);
        Assert.True(PlayerInfo.TryParseSteamId64(query, out ulong steamId));
        Assert.Equal(76561197960265728UL, steamId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("99999999999999999999")]
    [InlineData("100001")] // above MaxXpAmount
    public void Parse_InvalidAmountsRejected(string rawAmount)
    {
        Assert.False(AdminGrantCommand.TryParse(
            new[] { "Daniel", rawAmount }, "wcs_give_xp", AdminGrantCommand.MaxXpAmount,
            out _, out int amount, out string error));
        Assert.Equal(0, amount);
        Assert.Contains("Usage: wcs_give_xp", error);
    }

    [Fact]
    public void Parse_BankCapIsLowerThanXpCap()
    {
        Assert.False(AdminGrantCommand.TryParse(
            new[] { "Daniel", "1001" }, "wcs_give_bank", AdminGrantCommand.MaxBankAmount,
            out _, out _, out _));
        Assert.True(AdminGrantCommand.TryParse(
            new[] { "Daniel", "1000" }, "wcs_give_bank", AdminGrantCommand.MaxBankAmount,
            out _, out int amount, out _));
        Assert.Equal(1000, amount);
    }

    [Fact]
    public void Parse_MissingArgumentsShowUsage()
    {
        foreach (string[] args in new[] { Array.Empty<string>(), new[] { "Daniel" }, new[] { "500" } })
        {
            Assert.False(AdminGrantCommand.TryParse(
                args, "wcs_give_xp", AdminGrantCommand.MaxXpAmount,
                out _, out _, out string error));
            Assert.Equal("Usage: wcs_give_xp <name|steamid64> <amount>", error);
        }
    }

    [Fact]
    public void TargetMatching_AmbiguousSubstringVsExactAndMissing()
    {
        var names = new List<string> { "Daniel", "Danielle", "agy" };

        // Substring matching both names is ambiguous for the command.
        Assert.Equal(2, PlayerInfo.MatchNameIndices(names, "Dani").Count);
        // Exact match wins over the longer substring match.
        Assert.Equal(new[] { 0 }, PlayerInfo.MatchNameIndices(names, "daniel"));
        // Unknown target matches nobody.
        Assert.Empty(PlayerInfo.MatchNameIndices(names, "nobody"));
    }
}

/// <summary>
/// WCS-140: admin XP grants report/audit only XP actually credited. 0 XP (max level
/// or race no longer in the registry) is a failure without a success audit; rested
/// bonus (awarded &gt; requested) and cap surplus (awarded &lt; requested) report the
/// credited amount; bulk grants count successes and skipped targets separately.
/// </summary>
public sealed class AdminXpGrantOutcomeTests
{
    [Fact]
    public void ZeroAwarded_IsFailureNotSuccess()
    {
        Assert.False(AdminXpGrantOutcome.IsSuccess(0));
        string message = AdminXpGrantOutcome.FormatSingle("Daniel", 500, 0);
        Assert.StartsWith("No XP credited to Daniel", message);
        Assert.Contains("requested +500 XP", message);
        Assert.DoesNotContain("Gave", message);
    }

    [Theory]
    [InlineData(500, 500, "Gave +500 XP to Daniel.")]
    [InlineData(500, 550, "Gave +550 XP to Daniel (requested +500 XP).")] // rested bonus
    [InlineData(500, 10, "Gave +10 XP to Daniel (requested +500 XP).")] // cap surplus discarded
    public void PositiveAwarded_ReportsCreditedAmount(int requested, int awarded, string expected)
    {
        Assert.True(AdminXpGrantOutcome.IsSuccess(awarded));
        Assert.Equal(expected, AdminXpGrantOutcome.FormatSingle("Daniel", requested, awarded));
    }

    [Fact]
    public void Bulk_AllSkipped_IsFailure()
    {
        string message = AdminXpGrantOutcome.FormatBulk(100, targets: 3, succeeded: 0, totalAwarded: 0);
        Assert.StartsWith("No XP credited to any of the 3", message);
        Assert.DoesNotContain("Gave XP to", message);
    }

    [Fact]
    public void Bulk_PartialSuccess_CountsSkippedAndTotal()
    {
        string message = AdminXpGrantOutcome.FormatBulk(100, targets: 3, succeeded: 2, totalAwarded: 210);
        Assert.Contains("Gave XP to 2 of 3", message);
        Assert.Contains("+210 XP total", message);
        Assert.Contains("1 skipped", message);
    }
}
