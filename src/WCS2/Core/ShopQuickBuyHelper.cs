using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure item-query resolver for <c>!shop &lt;query&gt;</c> quick-buy (WCS-69).
/// Matches case-insensitively against item key and display name with precedence:
/// exact &gt; prefix &gt; substring. Underscores and spaces are treated alike, so
/// <c>boots_of_speed</c> and <c>boots of speed</c> both match exactly.
/// </summary>
public static class ShopQuickBuyHelper
{
    public static bool ResolveItem(
        IReadOnlyList<ItemDefinition> items,
        string? query,
        out ItemDefinition? match,
        out IReadOnlyList<ItemDefinition> ambiguousMatches)
    {
        match = null;
        ambiguousMatches = Array.Empty<ItemDefinition>();

        string trimmed = Normalize(query);
        if (items == null || items.Count == 0 || trimmed.Length == 0)
            return false;

        // 1. Exact key or display name match wins immediately
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (Normalize(item.Key) == trimmed || Normalize(item.Name) == trimmed)
            {
                match = item;
                return true;
            }
        }

        // 2. Prefix match on key or name
        var prefix = items.Where(item =>
            Normalize(item.Key).StartsWith(trimmed, StringComparison.Ordinal)
            || Normalize(item.Name).StartsWith(trimmed, StringComparison.Ordinal)).ToList();
        if (prefix.Count == 1)
        {
            match = prefix[0];
            return true;
        }
        if (prefix.Count > 1)
        {
            ambiguousMatches = prefix;
            return false;
        }

        // 3. Substring match on key or name
        var substring = items.Where(item =>
            Normalize(item.Key).Contains(trimmed, StringComparison.Ordinal)
            || Normalize(item.Name).Contains(trimmed, StringComparison.Ordinal)).ToList();
        if (substring.Count == 1)
        {
            match = substring[0];
            return true;
        }
        if (substring.Count > 1)
        {
            ambiguousMatches = substring;
            return false;
        }

        return false;
    }

    private static string Normalize(string? value)
        => (value ?? string.Empty).Trim().Replace('_', ' ').ToLowerInvariant();
}
