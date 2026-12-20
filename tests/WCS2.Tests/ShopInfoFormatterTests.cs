using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-79: !shopinfo &lt;query&gt; detail formatting. Resolution itself is
/// ShopQuickBuyHelper (covered by ShopQuickBuyTests); ambiguous/unknown
/// queries only report and never buy.
/// </summary>
public sealed class ShopInfoFormatterTests
{
    private static ItemDefinition Boots() => new()
    {
        Key = "boots_of_speed",
        Name = "Boots of Speed",
        Description = "+30% movement speed.",
        Category = "Movement",
        Cost = 3000,
        RequiredLevel = 5,
        BuyMode = ItemBuyMode.AliveOnly,
        Duration = ItemDuration.UntilDeath,
        MaxCount = 1,
        MaxPerRound = 1,
    };

    [Fact]
    public void FormatItemDetail_ShowsHeaderDescriptionAndMeta()
    {
        var lines = ShopInfoFormatter.FormatItemDetail(Boots());

        Assert.Equal(3, lines.Count);
        Assert.Equal("Boots of Speed (boots_of_speed) — $3000", lines[0]);
        Assert.Equal("+30% movement speed.", lines[1]);
        Assert.Contains("Category: Movement", lines[2]);
        Assert.Contains("Duration: until death", lines[2]);
        Assert.Contains("buy while alive", lines[2]);
        Assert.Contains("max 1 owned, max 1/round", lines[2]);
        Assert.Contains("requires total level 5", lines[2]);
    }

    [Fact]
    public void FormatItemDetail_InstantDeadOnlyUnlimited_OmitsRequiredLevel()
    {
        var item = Boots();
        item.Description = string.Empty;
        item.Category = string.Empty;
        item.RequiredLevel = 0;
        item.BuyMode = ItemBuyMode.DeadOnly;
        item.Duration = ItemDuration.Instant;
        item.MaxCount = 0;
        item.MaxPerRound = 0;

        var lines = ShopInfoFormatter.FormatItemDetail(item);

        Assert.Equal(2, lines.Count); // no empty description line
        Assert.Contains("Duration: instant", lines[1]);
        Assert.Contains("buy while dead", lines[1]);
        Assert.Contains("unlimited owned, no per-round limit", lines[1]);
        Assert.DoesNotContain("requires total level", lines[1]);
        Assert.DoesNotContain("Category:", lines[1]);
    }

    [Fact]
    public void FormatAmbiguous_ListsMatchesWithoutBuying()
    {
        var matches = new[] { Boots(), new ItemDefinition { Key = "softlanding_boots", Name = "Softlanding Boots" } };

        string text = ShopInfoFormatter.FormatAmbiguous("boots", matches);

        Assert.Contains("matches 2 items", text);
        Assert.Contains("Boots of Speed, Softlanding Boots", text);
    }

    [Fact]
    public void FormatUnknown_PointsToFullList()
    {
        string text = ShopInfoFormatter.FormatUnknown("xyzzy");
        Assert.Contains("Unknown item 'xyzzy'", text);
        Assert.Contains("!shopinfo", text);
    }
}
