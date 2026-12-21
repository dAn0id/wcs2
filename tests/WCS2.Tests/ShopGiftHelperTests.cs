using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ShopGiftHelperTests
{
    private const ulong Payer = 76561198000000001;
    private const ulong Mate = 76561198000000002;

    private static ItemDefinition MakeItem(
        string key = "boots",
        string name = "Boots of Speed",
        int cost = 2500,
        int requiredLevel = 0,
        ItemBuyMode buyMode = ItemBuyMode.AliveOnly,
        int maxCount = 1,
        int maxPerRound = 1) => new()
    {
        Key = key,
        Name = name,
        Cost = cost,
        RequiredLevel = requiredLevel,
        BuyMode = buyMode,
        MaxCount = maxCount,
        MaxPerRound = maxPerRound
    };

    [Fact]
    public void DisabledFeature_RejectsGifting()
    {
        bool ok = ShopGiftHelper.Validate(
            featureEnabled: false, payerIsBot: false, payerAlreadyGiftedThisRound: false,
            payerSteamId: Payer, payerTeam: ShopGiftHelper.TeamTerrorist, payerCash: 10000,
            recipientSteamId: Mate, recipientIsBot: false, recipientIsAlive: true, recipientProfileLoaded: true,
            recipientTeam: ShopGiftHelper.TeamTerrorist, recipientTotalLevel: 50,
            recipientOwnedCount: 0, recipientRoundBoughtCount: 0, MakeItem(), out string err);

        Assert.False(ok);
        Assert.Contains("disabled", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsSelfBotEnemySpectatorDeadAndDeadOnlyItem()
    {
        var item = MakeItem();

        // Self
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Payer, false, true, true, 2, 50, 0, 0, item, out _));
        // Bot recipient
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, true, true, true, 2, 50, 0, 0, item, out _));
        // Enemy team
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, true, true, 3, 50, 0, 0, item, out _));
        // Spectator payer
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 1, 10000, Mate, false, true, true, 1, 50, 0, 0, item, out _));
        // Dead recipient
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, false, true, 2, 50, 0, 0, item, out _));
        // DeadOnly item
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, true, true, 2, 50, 0, 0, MakeItem(buyMode: ItemBuyMode.DeadOnly), out _));
    }

    [Fact]
    public void EnforcesRecipientLevelGateStackCapRoundCapAndPayerCash()
    {
        // Level gate (no bypass!)
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, true, true, 2, 5, 0, 0, MakeItem(requiredLevel: 20), out string lvlErr));
        Assert.Contains("Total Level 20", lvlErr);

        // MaxCount cap
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, true, true, 2, 50, 1, 0, MakeItem(maxCount: 1), out _));

        // MaxPerRound cap
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 10000, Mate, false, true, true, 2, 50, 0, 1, MakeItem(maxPerRound: 1), out _));

        // Insufficient payer cash
        Assert.False(ShopGiftHelper.Validate(true, false, false, Payer, 2, 2499, Mate, false, true, true, 2, 50, 0, 0, MakeItem(cost: 2500), out _));
    }

    [Fact]
    public void ValidGiftSucceeds_AndTrackerLimitsToOnePerPayerPerRound()
    {
        var tracker = new ShopGiftTracker();
        var item = MakeItem(cost: 2500, requiredLevel: 10);

        Assert.True(ShopGiftHelper.Validate(
            true, false, tracker.HasGiftedThisRound(Payer), Payer, 2, 2500,
            Mate, false, true, true, 2, 10, 0, 0, item, out _));

        Assert.True(tracker.MarkGifted(Payer));
        Assert.True(tracker.HasGiftedThisRound(Payer));

        // Second gift in the same round is rejected
        Assert.False(ShopGiftHelper.Validate(
            true, false, tracker.HasGiftedThisRound(Payer), Payer, 2, 10000,
            Mate, false, true, true, 2, 10, 0, 0, item, out string err));
        Assert.Contains("one shop item per round", err, StringComparison.OrdinalIgnoreCase);

        // Round/map reset allows gifting again
        tracker.Clear();
        Assert.False(tracker.HasGiftedThisRound(Payer));
    }

    [Fact]
    public void TrySplitShortcutArgs_SplitsTargetAndItemCleanly()
    {
        Assert.True(ShopGiftHelper.TrySplitShortcutArgs("Daniel boots of speed", out string target, out string item));
        Assert.Equal("Daniel", target);
        Assert.Equal("boots of speed", item);

        Assert.False(ShopGiftHelper.TrySplitShortcutArgs("", out _, out _));
        Assert.False(ShopGiftHelper.TrySplitShortcutArgs("onlyone", out _, out _));
    }

    [Fact]
    public void WcsConfig_ShopGiftEnabledDefaultsToFalse()
    {
        Assert.False(new WcsConfig().ShopGiftEnabled);
    }
}
