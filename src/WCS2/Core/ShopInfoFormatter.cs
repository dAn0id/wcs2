using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure chat formatting for <c>!shopinfo &lt;query&gt;</c> (WCS-79): the detail
/// view of a single shop item plus the ambiguous/unknown replies. Item
/// resolution itself is <see cref="ShopQuickBuyHelper.ResolveItem"/> (WCS-69);
/// this formatter only renders, so the fields shown here stay the same ones
/// the full <c>!shopinfo</c> list and the shop menu use (name, cost,
/// description) plus duration, buy mode, required level and stack limits.
/// </summary>
public static class ShopInfoFormatter
{
    /// <summary>Detail lines for one item (header, description, meta).</summary>
    public static IReadOnlyList<string> FormatItemDetail(ItemDefinition item)
    {
        var lines = new List<string>
        {
            $"{item.Name} ({item.Key}) — ${item.Cost}",
        };
        if (!string.IsNullOrWhiteSpace(item.Description))
            lines.Add(item.Description.Trim());
        lines.Add(FormatMeta(item));
        return lines;
    }

    private static string FormatMeta(ItemDefinition item)
    {
        string duration = item.Duration switch
        {
            ItemDuration.Instant => "instant",
            ItemDuration.Round => "this round",
            _ => "until death",
        };
        string buyMode = item.BuyMode switch
        {
            ItemBuyMode.DeadOnly => "buy while dead",
            ItemBuyMode.Both => "buy alive or dead",
            _ => "buy while alive",
        };
        string maxCount = item.MaxCount > 0 ? $"max {item.MaxCount} owned" : "unlimited owned";
        string maxPerRound = item.MaxPerRound > 0 ? $"max {item.MaxPerRound}/round" : "no per-round limit";
        string required = item.RequiredLevel > 0 ? $" | requires total level {item.RequiredLevel}" : string.Empty;
        string category = string.IsNullOrWhiteSpace(item.Category) ? string.Empty : $"Category: {item.Category.Trim()} | ";
        return $"{category}Duration: {duration} | {buyMode} | {maxCount}, {maxPerRound}{required}";
    }

    /// <summary>Reply when a query matches several items (display only, never buys).</summary>
    public static string FormatAmbiguous(string query, IReadOnlyList<ItemDefinition> matches)
    {
        string list = string.Join(", ", matches.Take(5).Select(i => i.Name));
        return $"Ambiguous item '{query}' matches {matches.Count} items: {list}. Be more specific, e.g. !shopinfo <exact name>.";
    }

    /// <summary>Reply when a query matches no item.</summary>
    public static string FormatUnknown(string query)
        => $"Unknown item '{query}'. Use !shopinfo for the full list or !shop to browse.";
}
