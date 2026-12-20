using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ItemListFormatterTests
{
    private static ItemDefinition Item(
        string key,
        string name,
        int cost,
        int requiredLevel = 0,
        ItemDuration duration = ItemDuration.UntilDeath,
        int maxCount = 1,
        int maxPerRound = 1,
        string category = "Combat") => new()
    {
        Key = key,
        Name = name,
        Cost = cost,
        RequiredLevel = requiredLevel,
        Duration = duration,
        MaxCount = maxCount,
        MaxPerRound = maxPerRound,
        Category = category
    };

    [Fact]
    public void FormatLines_EmptyList_ReturnsClearMessage()
    {
        var lines = ItemListFormatter.FormatLines(Array.Empty<ItemDefinition>());
        Assert.Single(lines);
        Assert.Equal("[WCS2] No shop items loaded.", lines[0]);

        var withSkipped = ItemListFormatter.FormatLines(Array.Empty<ItemDefinition>(), skippedCount: 2);
        Assert.Single(withSkipped);
        Assert.Contains("2 skipped", withSkipped[0]);
    }

    [Fact]
    public void FormatLines_SortsByCostThenNameThenKey_AndIncludesAllFields()
    {
        var items = new[]
        {
            Item("tome", "Tome of Experience", 4000, requiredLevel: 0, duration: ItemDuration.Instant, maxCount: 0, maxPerRound: 2, category: "Utility"),
            Item("boots", "Boots of Speed", 2500, requiredLevel: 10, duration: ItemDuration.UntilDeath, maxCount: 1, maxPerRound: 1, category: "Movement"),
            Item("ankh", "Ankh of Reincarnation", 2500, requiredLevel: 0, duration: ItemDuration.Round, maxCount: 1, maxPerRound: 0, category: "")
        };

        var lines = ItemListFormatter.FormatLines(items);

        Assert.Equal(4, lines.Count);
        Assert.Equal("[WCS2] Shop Items (3 loaded):", lines[0]);
        Assert.Equal("[WCS2]   ankh | Ankh of Reincarnation | $2500 | req=0 | dur=Round | max=1 | round=unlimited | category=Shop", lines[1]);
        Assert.Equal("[WCS2]   boots | Boots of Speed | $2500 | req=10 | dur=UntilDeath | max=1 | round=1 | category=Movement", lines[2]);
        Assert.Equal("[WCS2]   tome | Tome of Experience | $4000 | req=0 | dur=Instant | max=unlimited | round=2 | category=Utility", lines[3]);
    }

    [Fact]
    public void FormatLines_DistinguishesSkippedInvalidItemsInHeader()
    {
        var items = new[] { Item("helm", "Helm of Excellence", 2000) };

        var lines = ItemListFormatter.FormatLines(items, skippedCount: 1);

        Assert.Equal(2, lines.Count);
        Assert.Contains("1 loaded, 1 skipped — not available", lines[0]);
        Assert.Contains("helm | Helm of Excellence", lines[1]);
    }
}
