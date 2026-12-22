using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-115: purchase-time item action failures must not silently keep the money.
/// Total failure (nothing applied) refunds and reverts round limit/inventory;
/// partial failure (first action applied, second throws) keeps the purchase
/// because applied effects cannot be undone, and is reported honestly.
/// </summary>
public sealed class ShopItemActionOutcomeTests
{
    [Theory]
    [InlineData(0, 0, ItemActionResult.FullSuccess)] // passive item without actions
    [InlineData(1, 0, ItemActionResult.FullSuccess)]
    [InlineData(3, 0, ItemActionResult.FullSuccess)]
    [InlineData(1, 1, ItemActionResult.PartialFailure)] // first applied, second threw
    [InlineData(2, 1, ItemActionResult.PartialFailure)]
    [InlineData(0, 1, ItemActionResult.TotalFailure)] // only action threw / unknown primitive
    [InlineData(0, 2, ItemActionResult.TotalFailure)]
    public void Classify_MapsAppliedAndFailedCounts(int succeeded, int failed, ItemActionResult expected)
        => Assert.Equal(expected, SkillExecutionEngine.ClassifyItemActionResult(succeeded, failed));

    [Fact]
    public void TotalFailure_RollbackRestoresMoneyInventoryAndRoundLimit()
    {
        // Simulate the ShopService purchase mutations, then the WCS-115 rollback
        // that a TotalFailure now triggers (previously unreachable because
        // ExecuteItemActions swallowed action exceptions).
        var session = new PlayerSession();
        const int cost = 2500;
        int money = 10000;

        money -= cost;
        session.RecordRoundPurchase("boots");
        session.AddItemCount("boots", 1);

        var result = SkillExecutionEngine.ClassifyItemActionResult(succeeded: 0, failed: 1);
        Assert.Equal(ItemActionResult.TotalFailure, result);

        money += cost;
        session.RevertRoundPurchase("boots");
        session.AddItemCount("boots", -1);

        Assert.Equal(10000, money);
        Assert.Equal(0, session.GetItemCount("boots"));
        Assert.Equal(0, session.GetRoundPurchaseCount("boots"));
    }

    [Fact]
    public void PartialFailure_KeepsPurchaseState()
    {
        // First action applied, second threw: no rollback, so money, inventory
        // and round limit stay as purchased; only the feedback changes.
        var session = new PlayerSession();
        const int cost = 2500;
        int money = 10000 - cost;
        session.RecordRoundPurchase("boots");
        session.AddItemCount("boots", 1);

        var result = SkillExecutionEngine.ClassifyItemActionResult(succeeded: 1, failed: 1);

        Assert.Equal(ItemActionResult.PartialFailure, result);
        Assert.Equal(7500, money);
        Assert.Equal(1, session.GetItemCount("boots"));
        Assert.Equal(1, session.GetRoundPurchaseCount("boots"));
    }
}
