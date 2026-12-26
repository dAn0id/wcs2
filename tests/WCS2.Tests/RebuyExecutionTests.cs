using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class RebuyExecutionTests
{
    [Fact]
    public void PartialRebuy_ChargesOnlySuccessfulItemsAndGroupsReasons()
    {
        var boots = new ItemDefinition { Key = "boots", Name = "Boots", Cost = 400, MaxCount = 2 };
        var ring = new ItemDefinition { Key = "ring", Name = "Ring", Cost = 600, MaxCount = 2 };
        var plan = ShopService.PlanRebuy(["boots", "ring", "boots", "ring", "ring"],
            key => key == "boots" ? boots : ring, 2500, 5, true, _ => 0, _ => 0);
        Assert.Equal(2000, plan.TotalCost);
        var attempts = new List<string>();
        Assert.True(ShopService.ExecuteRebuy(plan, false, key =>
        {
            attempts.Add(key);
            return key == "boots";
        }, out var message));
        Assert.Equal(new[] { "boots", "ring", "boots", "ring" }, attempts);
        Assert.Contains("Boots x2", message);
        Assert.Contains("($800)", message);
        Assert.Contains("Ring x2 (purchase failed)", message);
        Assert.Contains("Ring (already owned)", message);
        Assert.Single(plan.Skipped);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "All previous shop items are already owned.")]
    public void AlreadyOwned_AutoBuyStaysSilent(bool automatic, string? expected)
    {
        var plan = new RebuyPlan([], [("Boots", "already owned")], 0);
        Assert.False(ShopService.ExecuteRebuy(plan, automatic, _ => throw new InvalidOperationException(), out var message));
        Assert.Equal(expected, message);
    }

    [Fact]
    public void FailedManualPurchase_ExplainsWhyNothingWasBought()
    {
        var plan = new RebuyPlan([new() { Key = "ring", Name = "Ring", Cost = 600 }], [], 600);
        Assert.False(ShopService.ExecuteRebuy(plan, false, _ => false, out var message));
        Assert.Equal("Rebuy: Nothing bought; skipped Ring (purchase failed).", message);
    }
}
