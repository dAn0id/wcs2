using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure console formatter for <c>wcs_list_items</c> (WCS-80): lists all loaded shop items
/// in the same console dialect as <see cref="RaceListFormatter"/>, sorted by cost then name
/// then key, including required level, duration, limits, and category.
/// </summary>
public static class ItemListFormatter
{
    public static IReadOnlyList<string> FormatLines(
        IReadOnlyList<ItemDefinition>? items,
        int skippedCount = 0)
    {
        int skipped = Math.Max(0, skippedCount);
        var sorted = (items ?? Array.Empty<ItemDefinition>())
            .Where(i => i != null)
            .OrderBy(i => i.Cost)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sorted.Count == 0)
        {
            return skipped > 0
                ? [$"[WCS2] No shop items loaded ({skipped} skipped during validation — run wcs_reload validate for details)."]
                : ["[WCS2] No shop items loaded."];
        }

        string header = skipped > 0
            ? $"[WCS2] Shop Items ({sorted.Count} loaded, {skipped} skipped — not available; run wcs_reload validate for details):"
            : $"[WCS2] Shop Items ({sorted.Count} loaded):";

        var lines = new List<string>(1 + sorted.Count) { header };
        foreach (var item in sorted)
            lines.Add(FormatEntry(item));

        return lines;
    }

    private static string FormatEntry(ItemDefinition item)
    {
        string category = string.IsNullOrWhiteSpace(item.Category) ? "Shop" : item.Category.Trim();
        string maxCount = item.MaxCount > 0 ? item.MaxCount.ToString() : "unlimited";
        string maxPerRound = item.MaxPerRound > 0 ? item.MaxPerRound.ToString() : "unlimited";
        return $"[WCS2]   {item.Key} | {item.Name} | ${item.Cost} | req={item.RequiredLevel} | dur={item.Duration} | max={maxCount} | round={maxPerRound} | category={category}";
    }
}
