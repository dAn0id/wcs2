using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>!bank [amount|all]</c> argument parsing and open-skill-point clamping (WCS-68).
/// </summary>
public sealed class BankWithdrawCommandTests
{
    [Fact]
    public void TryParse_HandlesMenuPositiveAmountAndCaseInsensitiveAll()
    {
        Assert.True(BankWithdrawCommand.TryParse("", out var m0, out int a0, out string e0));
        Assert.Equal(BankWithdrawMode.Menu, m0);
        Assert.Equal(0, a0);
        Assert.Equal(string.Empty, e0);

        Assert.True(BankWithdrawCommand.TryParse("10", out var m1, out int a1, out string e1));
        Assert.Equal(BankWithdrawMode.Amount, m1);
        Assert.Equal(10, a1);
        Assert.Equal(string.Empty, e1);

        Assert.True(BankWithdrawCommand.TryParse("  ALL ", out var m2, out int a2, out string e2));
        Assert.Equal(BankWithdrawMode.All, m2);
        Assert.Equal(0, a2);
        Assert.Equal(string.Empty, e2);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("10 20")]
    public void TryParse_RejectsZeroNegativeAndInvalidArguments(string raw)
    {
        Assert.False(BankWithdrawCommand.TryParse(raw, out _, out _, out string err));
        Assert.Contains("Usage:", err);
    }

    [Fact]
    public void ComputeAllWithdrawAmount_CapsByOpenSkillPoints_RaceMaxLevel_AndBankBalance()
    {
        // Race has 4 skills * 8 = 32 max points; player has 8 invested + 2 unused = 10 -> 22 open needed; bank has 50 -> withdraw 22
        int w1 = BankWithdrawCommand.ComputeAllWithdrawAmount(
            bankAvailable: 50,
            totalSkillMaxPoints: 32,
            investedSkillPoints: 8,
            unusedSkillPoints: 2,
            raceLevel: 10,
            raceMaxLevel: 0,
            out int open1);
        Assert.Equal(22, open1);
        Assert.Equal(22, w1);

        // Bank has less than open needed (15 < 22) -> withdraw only 15 (cannot exceed player's bank)
        int w2 = BankWithdrawCommand.ComputeAllWithdrawAmount(
            bankAvailable: 15,
            totalSkillMaxPoints: 32,
            investedSkillPoints: 8,
            unusedSkillPoints: 2,
            raceLevel: 10,
            raceMaxLevel: 0,
            out int open2);
        Assert.Equal(22, open2);
        Assert.Equal(15, w2);

        // Player already has enough skill points to max all skills (32/32) -> withdraw 0
        int w3 = BankWithdrawCommand.ComputeAllWithdrawAmount(
            bankAvailable: 40,
            totalSkillMaxPoints: 32,
            investedSkillPoints: 20,
            unusedSkillPoints: 12,
            raceLevel: 32,
            raceMaxLevel: 0,
            out int open3);
        Assert.Equal(0, open3);
        Assert.Equal(0, w3);

        // Race has explicit max_level tighter than open skill points -> respects max_level too
        int w4 = BankWithdrawCommand.ComputeAllWithdrawAmount(
            bankAvailable: 50,
            totalSkillMaxPoints: 32,
            investedSkillPoints: 5,
            unusedSkillPoints: 0,
            raceLevel: 20,
            raceMaxLevel: 25,
            out int open4);
        Assert.Equal(27, open4);
        Assert.Equal(5, w4);
    }
}
