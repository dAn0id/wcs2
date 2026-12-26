using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class GiftTransactionTests
{
    private readonly ShopService shop = new(null!, null!, null!);
    private readonly PlayerSession recipient = new();
    private readonly ItemDefinition item = new() { Key = "gift", Name = "Gift", Cost = 300,
        Trigger = SkillTrigger.PlayerBuy, Duration = ItemDuration.UntilDeath };
    private int cash = 400;

    [Theory]
    [InlineData(ItemActionResult.FullSuccess, false)]
    [InlineData(ItemActionResult.PartialFailure, false)]
    [InlineData(ItemActionResult.TotalFailure, false)]
    [InlineData(ItemActionResult.TotalFailure, true)]
    public void Gift_RollsBackOnlyTotalFailure(ItemActionResult result, bool throws)
    {
        recipient.AddItemCount(item.Key, 1);
        recipient.RecordRoundPurchase(item.Key);
        bool applied = false;
        bool ok = shop.CompleteGift(recipient, item, 42, "Alice", "Bob", true, cash, n => cash += n,
            () =>
            {
                applied = true;
                return throws ? throw new InvalidOperationException() : result;
            }, out var payer, out var receiver);
        Assert.True(applied);
        Assert.Equal(result != ItemActionResult.TotalFailure, ok);
        Assert.Equal(ok ? 100 : 400, cash);
        Assert.Equal(ok ? 2 : 1, recipient.GetItemCount(item.Key));
        Assert.Equal(ok ? 2 : 1, recipient.GetRoundPurchaseCount(item.Key));
        Assert.Equal(ok, shop.HasGiftedThisRound(42));
        Assert.Equal(result == ItemActionResult.PartialFailure, payer.Contains("part of"));
        if (ok)
        {
            Assert.Contains("Alice", receiver);
            Assert.Contains("Bob", payer);
        }
        else
        {
            Assert.Null(receiver);
            Assert.Contains("refunded", payer);
        }
        shop.OnPlayerDisconnect(42);
        Assert.False(shop.HasGiftedThisRound(42));
    }

    [Fact]
    public void InsufficientFunds_DoNotApplyOrReserveGift()
    {
        Assert.False(shop.CompleteGift(recipient, item, 42, "Alice", "Bob", true, 299,
            _ => throw new InvalidOperationException(), () => throw new InvalidOperationException(),
            out var reason, out var receiver));
        Assert.Contains("Not enough", reason);
        Assert.Null(receiver);
        Assert.False(shop.HasGiftedThisRound(42));
        Assert.Equal(0, recipient.GetRoundPurchaseCount(item.Key));
    }

    [Theory]
    [InlineData(true, ItemDuration.Instant, 1, 0)]
    [InlineData(false, ItemDuration.UntilDeath, 0, 1)]
    [InlineData(true, ItemDuration.Round, 1, 1)]
    public void SpawnGifts_OnlyApplyImmediatelyToLivingRecipients(bool alive, ItemDuration duration,
        int expectedCalls, int inventory)
    {
        item.Trigger = SkillTrigger.PlayerSpawn;
        item.Duration = duration;
        int calls = 0;
        Assert.True(shop.CompleteGift(recipient, item, 42, "Alice", "Bob", alive, cash, n => cash += n,
            () => { calls++; return ItemActionResult.FullSuccess; }, out _, out _));
        Assert.Equal(expectedCalls, calls);
        Assert.Equal(inventory, recipient.GetItemCount(item.Key));
        Assert.Equal(1, recipient.GetRoundPurchaseCount(item.Key));
        Assert.Equal(100, cash);
        Assert.True(shop.HasGiftedThisRound(42));
        shop.OnMapChange();
        Assert.False(shop.HasGiftedThisRound(42));
    }
}
