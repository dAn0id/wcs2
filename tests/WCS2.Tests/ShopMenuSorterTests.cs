using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for flat shop menu sorting (WCS-59): buyable items first,
/// owned/round-capped/unaffordable items at the bottom, preserving config order.
/// </summary>
public sealed class ShopMenuSorterTests
{
    private static ItemDefinition MakeItem(
        string key,
        int cost,
        int maxCount = 1,
        int maxPerRound = 0,
        ItemDuration duration = ItemDuration.UntilDeath)
        => new()
        {
            Key = key,
            Name = key,
            Cost = cost,
            MaxCount = maxCount,
            MaxPerRound = maxPerRound,
            Duration = duration
        };

    [Fact]
    public void SortForPlayer_PlacesBuyableItemsFirst_AndUnavailableAtBottom_Stably()
    {
        var items = new[]
        {
            MakeItem("expensive", cost: 8000),
            MakeItem("owned_item", cost: 1500, maxCount: 1),
            MakeItem("buyable_a", cost: 2000),
            MakeItem("capped_instant", cost: 1000, maxCount: 1, maxPerRound: 1, duration: ItemDuration.Instant),
            MakeItem("buyable_b", cost: 3500),
            MakeItem("buyable_instant", cost: 3000, maxCount: 1, maxPerRound: 1, duration: ItemDuration.Instant)
        };

        var owned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["owned_item"] = 1,
            ["buyable_instant"] = 1 // Instant items ignore owned count; only max_per_round caps them
        };
        var roundBought = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["capped_instant"] = 1
        };

        var sorted = ShopMenuSorter.SortForPlayer(
            items,
            k => owned.GetValueOrDefault(k, 0),
            k => roundBought.GetValueOrDefault(k, 0),
            currentMoney: 4000);

        Assert.Equal(
            ["buyable_a", "buyable_b", "buyable_instant", "expensive", "owned_item", "capped_instant"],
            sorted.Select(i => i.Key).ToArray());
    }

    [Fact]
    public void SortForPlayer_HandlesEmpty_AllBuyable_AndNoneBuyable()
    {
        Assert.Empty(ShopMenuSorter.SortForPlayer([], _ => 0, _ => 0, 5000));

        var items = new[]
        {
            MakeItem("a", cost: 1000),
            MakeItem("b", cost: 2000),
            MakeItem("c", cost: 3000)
        };

        var allBuyable = ShopMenuSorter.SortForPlayer(items, _ => 0, _ => 0, 5000);
        Assert.Equal(["a", "b", "c"], allBuyable.Select(i => i.Key).ToArray());

        var noneBuyable = ShopMenuSorter.SortForPlayer(items, _ => 0, _ => 0, 500);
        Assert.Equal(["a", "b", "c"], noneBuyable.Select(i => i.Key).ToArray());
    }
}
