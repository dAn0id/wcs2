using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure validation and per-round anti-spam guard for opt-in shop gifting (WCS-100, <c>!gift</c>).
/// Ensures gifts are only sent when enabled, to alive human teammates on the same team,
/// respecting all recipient level/buy-mode/stack/per-round limits with zero credit deduction
/// on failure, and capped at one gift per payer per round.
/// </summary>
public static class ShopGiftHelper
{
    public const int TeamTerrorist = 2;
    public const int TeamCounterTerrorist = 3;

    public static bool Validate(
        bool featureEnabled,
        bool payerIsBot,
        bool payerAlreadyGiftedThisRound,
        ulong payerSteamId,
        int payerTeam,
        int payerCash,
        ulong recipientSteamId,
        bool recipientIsBot,
        bool recipientIsAlive,
        bool recipientProfileLoaded,
        int recipientTeam,
        int recipientTotalLevel,
        int recipientOwnedCount,
        int recipientRoundBoughtCount,
        ItemDefinition? item,
        out string error)
    {
        error = string.Empty;

        if (!featureEnabled)
        {
            error = "Shop gifting is currently disabled on this server.";
            return false;
        }

        if (payerIsBot || payerSteamId == 0)
        {
            error = "Only human players can gift shop items.";
            return false;
        }

        if (payerAlreadyGiftedThisRound)
        {
            error = "You can only gift one shop item per round.";
            return false;
        }

        if (item == null)
        {
            error = "Item not found.";
            return false;
        }

        if (recipientSteamId == 0 || recipientSteamId == payerSteamId)
        {
            error = "You cannot gift a shop item to yourself.";
            return false;
        }

        if (recipientIsBot)
        {
            error = "You can only gift shop items to human teammates.";
            return false;
        }

        if (payerTeam is not (TeamTerrorist or TeamCounterTerrorist) || recipientTeam != payerTeam)
        {
            error = "You can only gift shop items to teammates on your team.";
            return false;
        }

        if (!recipientIsAlive)
        {
            error = "You can only gift shop items to alive teammates.";
            return false;
        }

        if (!recipientProfileLoaded)
        {
            error = "Recipient's profile is still loading — please try again in a moment.";
            return false;
        }

        if (item.BuyMode == ItemBuyMode.DeadOnly)
        {
            error = $"{item.Name} can only be bought while dead and cannot be gifted to an alive teammate.";
            return false;
        }

        if (item.RequiredLevel > 0 && recipientTotalLevel < item.RequiredLevel)
        {
            error = $"Recipient needs Total Level {item.RequiredLevel} for {item.Name}.";
            return false;
        }

        if (item.MaxCount > 0 && recipientOwnedCount >= item.MaxCount)
        {
            error = $"Recipient already owns the maximum ({item.MaxCount}) of {item.Name}.";
            return false;
        }

        if (item.MaxPerRound > 0 && recipientRoundBoughtCount >= item.MaxPerRound)
        {
            error = $"Recipient has reached the per-round limit ({item.MaxPerRound}) for {item.Name}.";
            return false;
        }

        int cost = Math.Max(0, item.Cost);
        if (payerCash < cost)
        {
            error = $"Not enough money to gift {item.Name} (need ${cost}, have ${Math.Max(0, payerCash)}).";
            return false;
        }

        return true;
    }

    /// <summary>Splits <c>!gift &lt;teammate&gt; &lt;item&gt;</c> into target token and item query.</summary>
    public static bool TrySplitShortcutArgs(string? rawArgs, out string targetQuery, out string itemQuery)
    {
        targetQuery = string.Empty;
        itemQuery = string.Empty;
        if (string.IsNullOrWhiteSpace(rawArgs))
            return false;

        string trimmed = rawArgs.Trim();
        int space = trimmed.IndexOf(' ');
        if (space <= 0 || space >= trimmed.Length - 1)
            return false;

        targetQuery = trimmed[..space].Trim().Trim('"', '\'');
        itemQuery = trimmed[(space + 1)..].Trim().Trim('"', '\'');
        return targetQuery.Length > 0 && itemQuery.Length > 0;
    }
}

/// <summary>Per-round tracker enforcing at most one shop gift per payer per round.</summary>
public sealed class ShopGiftTracker
{
    private readonly HashSet<ulong> _giftedThisRound = new();

    public bool HasGiftedThisRound(ulong payerSteamId)
        => payerSteamId != 0 && _giftedThisRound.Contains(payerSteamId);

    public bool MarkGifted(ulong payerSteamId)
        => payerSteamId != 0 && _giftedThisRound.Add(payerSteamId);

    public void RemovePlayer(ulong payerSteamId)
    {
        if (payerSteamId != 0)
            _giftedThisRound.Remove(payerSteamId);
    }

    public void Clear() => _giftedThisRound.Clear();
}
