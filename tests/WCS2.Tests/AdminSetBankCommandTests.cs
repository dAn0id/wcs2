using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-97: wcs_set_bank parsing. The level count is the last argument; exact
/// balances 0..10000 are accepted (including 0 for reductions), everything
/// else is rejected with a usage message. The non-admin guard and online-only
/// target resolution mirror wcs_set_level/wcs_give_bank in the plugin handler.
/// </summary>
public sealed class AdminSetBankCommandTests
{
    [Fact]
    public void TryParse_NameAndLevels()
    {
        Assert.True(AdminSetBankCommand.TryParse(
            new[] { "Daniel", "250" }, out string query, out int levels, out string error));
        Assert.Equal("Daniel", query);
        Assert.Equal(250, levels);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryParse_NameWithSpacesAndZero()
    {
        Assert.True(AdminSetBankCommand.TryParse(
            new[] { "John", "Doe", "Jr", "0" }, out string query, out int levels, out _));
        Assert.Equal("John Doe Jr", query);
        Assert.Equal(0, levels);
    }

    [Fact]
    public void TryParse_SteamIdAndMax()
    {
        Assert.True(AdminSetBankCommand.TryParse(
            new[] { "76561197960265728", "10000" }, out string query, out int levels, out _));
        Assert.Equal("76561197960265728", query);
        Assert.Equal(AdminSetBankCommand.MaxBankLevel, levels);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("10001")]
    [InlineData("99999999999999999999")]
    public void TryParse_InvalidLevels_RejectedWithUsage(string rawLevels)
    {
        Assert.False(AdminSetBankCommand.TryParse(
            new[] { "Daniel", rawLevels }, out _, out int levels, out string error));
        Assert.Equal(0, levels);
        Assert.Contains("Usage: wcs_set_bank", error);
    }

    public static IEnumerable<object[]> MissingPartsCases()
    {
        yield return new object[] { Array.Empty<string>() };
        yield return new object[] { new[] { "Daniel" } };
        yield return new object[] { new[] { "", "10" } };
    }

    [Theory]
    [MemberData(nameof(MissingPartsCases))]
    public void TryParse_MissingParts_RejectedWithUsage(string[] args)
    {
        Assert.False(AdminSetBankCommand.TryParse(args, out _, out _, out string error));
        Assert.Contains("Usage: wcs_set_bank", error);
    }
}
