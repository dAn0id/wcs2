using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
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

    private readonly ShopService shop = new(null!, null!, null!);
    private readonly PlayerSession session = new() { IsLoaded = true };
    private readonly ItemDefinition item = new()
    {
        Key = "boots", Name = "Boots", Cost = 2500, MaxCount = 1,
        Trigger = SkillTrigger.PlayerBuy, MaxPerRound = 1
    };
    private int money = 10000;

    private bool Buy(Func<ItemActionResult> apply, out string message, bool alive = true, bool rebuy = false)
        => shop.TryPurchase(session, item, alive, rebuy, money, delta => money += delta, apply, out message);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedEffect_RefundsAndAllowsRetry(bool throws)
    {
        int chargedBalance = -1;
        Assert.False(Buy(() =>
        {
            chargedBalance = money;
            return throws ? throw new InvalidOperationException() : ItemActionResult.TotalFailure;
        }, out var message));
        Assert.Equal(7500, chargedBalance);
        Assert.Contains("refunded", message);
        Assert.Equal(10000, money);
        Assert.Equal(0, session.GetItemCount(item.Key));
        Assert.Equal(0, session.GetRoundPurchaseCount(item.Key));
        Assert.Empty(session.LastPurchasedItems);
        Assert.True(Buy(() => ItemActionResult.FullSuccess, out _));
    }

    [Fact]
    public void PartialFailure_KeepsPurchaseAndReportsMissingEffect()
    {
        Assert.True(Buy(() => ItemActionResult.PartialFailure, out var message));
        Assert.Contains("part of its effect", message);
        Assert.Equal(7500, money);
        Assert.Equal(1, session.GetItemCount(item.Key));
        Assert.Equal(1, session.GetRoundPurchaseCount(item.Key));
        Assert.Equal(item.Key, Assert.Single(session.LastPurchasedItems));
        Assert.False(Buy(() => ItemActionResult.FullSuccess, out var reason));
        Assert.Contains("maximum", reason);
        Assert.Equal(7500, money);
    }

    [Fact]
    public void InstantItem_UsesNoSlotButEnforcesRoundLimit()
    {
        shop.MaxItems = 0;
        item.Duration = ItemDuration.Instant;
        Assert.True(Buy(() => ItemActionResult.FullSuccess, out _));
        Assert.Empty(session.LastPurchasedItems);
        Assert.Equal(0, session.GetItemCount(item.Key));
        Assert.False(Buy(() => ItemActionResult.FullSuccess, out var message));
        Assert.Contains("per round", message);
        Assert.Equal(7500, money);
    }

    [Fact]
    public void DeadRebuy_DefersSpawnEffectAndPreservesHistory()
    {
        item.Trigger = SkillTrigger.PlayerSpawn;
        item.BuyMode = ItemBuyMode.Both;
        money = item.Cost;
        session.LastPurchasedItems.Add("belt");
        Assert.True(Buy(() => ItemActionResult.TotalFailure, out _, alive: false, rebuy: true));
        Assert.Equal(0, money);
        Assert.Equal(1, session.GetItemCount(item.Key));
        Assert.Equal("belt", Assert.Single(session.LastPurchasedItems));
    }

    [Fact]
    public void PurchaseGates_DoNotChargeOrExecuteEffects()
    {
        int calls = 0;
        void Reject(string reason, bool alive = true)
        {
            Assert.False(Buy(() => { calls++; return ItemActionResult.FullSuccess; }, out var message, alive));
            Assert.Contains(reason, message);
        }
        session.IsLoaded = false;
        Reject("loading");
        session.IsLoaded = true;
        item.RequiredLevel = 10;
        Reject("Total Level");
        item.RequiredLevel = 0;
        Reject("alive", false);
        item.BuyMode = ItemBuyMode.DeadOnly;
        Reject("dead");
        item.BuyMode = ItemBuyMode.Both;
        shop.MaxItems = 0;
        Reject("equip");
        shop.MaxItems = 1;
        item.Cost = money + 1;
        Reject("Not enough money");
        Assert.Equal(0, calls);
        Assert.Equal(10000, money);
        Assert.Equal(0, session.GetRoundPurchaseCount(item.Key));
        Assert.Equal(0, session.EquippedCount);
    }

    [Fact]
    public void DeathThenRoundEnd_PreservesRebuyStacksAndResetsLimits()
    {
        var registry = new RaceRegistry(NullLogger.Instance);
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "items.json"), """
                [
                    {"key":"boots","duration":1},
                    {"key":"shield","duration":2,"max_count":2}
                ]
                """);
            registry.LoadAll(dir.FullName);
            Assert.Equal(ItemDuration.Round, registry.GetItem("shield")?.Duration);
            Assert.Equal(ItemDuration.UntilDeath, registry.GetItem("boots")?.Duration);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
        var service = new ShopService(registry, null!, null!);
        session.AddItemCount("boots");
        session.AddItemCount("shield", 2);
        session.AddItemCount("obsolete");
        session.RecordRoundPurchase("boots");
        service.OnPlayerDeath(session);
        Assert.Equal(0, session.GetItemCount("boots"));
        Assert.Equal(0, session.GetItemCount("obsolete"));
        Assert.Equal(2, session.GetItemCount("shield"));
        Assert.Equal(1, session.GetRoundPurchaseCount("boots"));

        var survivor = new PlayerSession();
        survivor.AddItemCount("boots");
        survivor.AddItemCount("shield");
        service.OnRoundEnd([session, survivor]);
        Assert.Equal(0, session.GetRoundPurchaseCount("boots"));
        Assert.Empty(session.ActiveItems);
        Assert.Equal(new[] { "boots", "shield", "shield" }, session.LastPurchasedItems);
        Assert.Equal(1, survivor.GetItemCount("boots"));
        Assert.Equal(0, survivor.GetItemCount("shield"));
        Assert.Equal("shield", Assert.Single(survivor.LastPurchasedItems));
    }
}
