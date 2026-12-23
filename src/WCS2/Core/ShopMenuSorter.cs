using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Category and sorting helper for <c>!shopmenu</c> (WCS-59): places currently
/// buyable items (affordable, not already owned/maxed, not round-capped) at the top
/// and unavailable items at the bottom while preserving relative config order inside
/// each group.
/// </summary>
public static class ShopMenuSorter
{
    internal static bool IsOwned(ItemDefinition item, int count)
        => item.Duration != ItemDuration.Instant && item.MaxCount > 0 && count >= item.MaxCount;

    private static readonly HashSet<string> Icons = new(StringComparer.OrdinalIgnoreCase)
    {
        "amulet_of_the_cat",
        "antidote",
        "arcane_barrier",
        "belt_of_vitality",
        "berserkers_ring",
        "boots_of_speed",
        "cloak_of_shadows",
        "custom",
        "pickpocket",
        "bounty_contract",
        "extended_magazine",
        "fireproof_vest",
        "flaming_bullets",
        "gem_of_life",
        "helm_of_excellence",
        "holy_water",
        "mirror_shield",
        "orb_of_frost",
        "rubber_gloves",
        "rune_of_wisdom",
        "scroll_of_respawn",
        "sock_of_feathers",
        "softlanding_boots",
        "steady_grip",
        "stoneform_plate",
        "talisman_of_evasion",
        "tome_of_experience",
        "vampire_dagger",
    };

    internal static string Icon(string key) => Icons.Contains(key) ? "shop_" + key.ToLowerInvariant() : "shop_custom";

    internal static string Category(ItemDefinition item)
        => string.IsNullOrWhiteSpace(item.Category) ? "Shop" : item.Category.Trim();

    internal static string[] Categories(IEnumerable<ItemDefinition> items)
    {
        string[] order = ["Offensive", "Defensive", "Health & Recovery", "Movement", "Stealth", "Economy", "Experience", "Resistances"];
        int Position(string category)
        {
            int index = Array.FindIndex(order, name => name.Equals(category, StringComparison.OrdinalIgnoreCase));
            return index < 0 ? order.Length : index;
        }
        return items.Select(Category).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(Position)
            .Prepend("All Items").ToArray();
    }

    public static bool IsBuyableNow(
        ItemDefinition item,
        int ownedCount,
        int roundPurchaseCount,
        int currentMoney,
        int totalLevel = int.MaxValue,
        bool? isAlive = null)
    {
        bool maxed = IsOwned(item, ownedCount);
        bool roundCapped = item.MaxPerRound > 0 && roundPurchaseCount >= item.MaxPerRound;
        bool levelLocked = item.RequiredLevel > 0 && totalLevel < item.RequiredLevel;
        bool buyModeBlocked = isAlive.HasValue && (
            (item.BuyMode == ItemBuyMode.AliveOnly && !isAlive.Value) ||
            (item.BuyMode == ItemBuyMode.DeadOnly && isAlive.Value));
        return !maxed && !roundCapped && !levelLocked && !buyModeBlocked && currentMoney >= item.Cost;
    }

    public static List<ItemDefinition> SortForPlayer(
        IReadOnlyList<ItemDefinition> items,
        Func<string, int> getOwnedCount,
        Func<string, int> getRoundPurchaseCount,
        int currentMoney,
        int totalLevel = int.MaxValue,
        bool? isAlive = null)
    {
        if (items == null || items.Count == 0)
            return new List<ItemDefinition>();

        var buyable = new List<ItemDefinition>(items.Count);
        var unavailable = new List<ItemDefinition>(items.Count);

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            int owned = getOwnedCount(item.Key);
            int roundCount = getRoundPurchaseCount(item.Key);
            if (IsBuyableNow(item, owned, roundCount, currentMoney, totalLevel, isAlive))
                buyable.Add(item);
            else
                unavailable.Add(item);
        }

        buyable.AddRange(unavailable);
        return buyable;
    }
}
