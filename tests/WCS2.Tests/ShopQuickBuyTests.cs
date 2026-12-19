using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>!shop &lt;query&gt;</c> quick-buy item resolution (WCS-69).
/// </summary>
public sealed class ShopQuickBuyTests
{
    private static ItemDefinition MakeItem(string key, string name) => new() { Key = key, Name = name };

    private static readonly ItemDefinition[] Items =
    [
        MakeItem("boots_of_speed", "Boots of Speed"),
        MakeItem("softlanding_boots", "Softlanding Boots"),
        MakeItem("tome_of_experience", "Tome of Experience"),
        MakeItem("orb_of_frost", "Orb of Frost"),
        MakeItem("cloak_of_shadows", "Cloak of Shadows"),
    ];

    [Fact]
    public void ResolveItem_MatchesExactKeyAndName_IgnoringCaseUnderscoresAndSpaces()
    {
        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "tome_of_experience", out var m1, out _));
        Assert.Equal("tome_of_experience", m1!.Key);

        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "Tome of Experience", out var m2, out _));
        Assert.Equal("tome_of_experience", m2!.Key);

        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "boots of speed", out var m3, out _));
        Assert.Equal("boots_of_speed", m3!.Key);
    }

    [Fact]
    public void ResolveItem_MatchesUniquePrefixAndSubstring()
    {
        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "tome", out var m1, out _));
        Assert.Equal("tome_of_experience", m1!.Key);

        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "frost", out var m2, out _));
        Assert.Equal("orb_of_frost", m2!.Key);

        Assert.True(ShopQuickBuyHelper.ResolveItem(Items, "softlanding", out var m3, out _));
        Assert.Equal("softlanding_boots", m3!.Key);
    }

    [Fact]
    public void ResolveItem_ExactMatchWinsOverPrefixAmbiguity()
    {
        var items = new[]
        {
            MakeItem("boots", "Boots"),
            MakeItem("boots_of_speed", "Boots of Speed"),
        };

        Assert.True(ShopQuickBuyHelper.ResolveItem(items, "boots", out var match, out var ambiguous));
        Assert.Equal("boots", match!.Key);
        Assert.Empty(ambiguous);
    }

    [Fact]
    public void ResolveItem_ReportsAmbiguousAndUnknown()
    {
        // "boots" is a prefix of Boots of Speed and a substring of Softlanding Boots;
        // prefix precedence means only the prefix stage decides, so use a query that is
        // a substring of both to exercise ambiguity.
        Assert.False(ShopQuickBuyHelper.ResolveItem(Items, "oot", out var m1, out var ambiguous));
        Assert.Null(m1);
        Assert.Equal(2, ambiguous.Count);

        Assert.False(ShopQuickBuyHelper.ResolveItem(Items, "nonexistent", out var m2, out var ambiguous2));
        Assert.Null(m2);
        Assert.Empty(ambiguous2);

        Assert.False(ShopQuickBuyHelper.ResolveItem(Items, "  ", out var m3, out var ambiguous3));
        Assert.Null(m3);
        Assert.Empty(ambiguous3);
    }
}
