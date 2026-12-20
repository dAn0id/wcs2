using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure console formatter for <c>wcs_list_races</c> (WCS-74): lists all active and
/// disabled (<c>enabled: false</c>) races without truncation, sorted by required level
/// then display name, including exact race keys, skill counts, and categories.
/// </summary>
public static class RaceListFormatter
{
    public static IReadOnlyList<string> FormatLines(
        IReadOnlyList<RaceDefinition>? activeRaces,
        IReadOnlyList<RaceDefinition>? disabledRaces = null)
    {
        var active = (activeRaces ?? Array.Empty<RaceDefinition>())
            .OrderBy(r => r.RequiredLevel)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var disabled = (disabledRaces ?? Array.Empty<RaceDefinition>())
            .OrderBy(r => r.RequiredLevel)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (active.Count == 0 && disabled.Count == 0)
            return ["[WCS2] No races loaded."];

        var lines = new List<string>(1 + active.Count + disabled.Count)
        {
            disabled.Count > 0
                ? $"[WCS2] Races ({active.Count} active, {disabled.Count} disabled):"
                : $"[WCS2] Races ({active.Count} active):"
        };

        foreach (var r in active)
            lines.Add(FormatEntry(r, isDisabled: false));

        foreach (var r in disabled)
            lines.Add(FormatEntry(r, isDisabled: true));

        return lines;
    }

    private static string FormatEntry(RaceDefinition r, bool isDisabled)
    {
        string cats = r.Categories is { Count: > 0 }
            ? string.Join(", ", r.Categories.Where(c => !string.IsNullOrWhiteSpace(c)))
            : "Standard";
        if (string.IsNullOrWhiteSpace(cats))
            cats = "Standard";

        int skillCount = r.Skills?.Count ?? 0;
        string disabledTag = isDisabled ? " [DISABLED]" : string.Empty;
        return $"[WCS2]   {r.Key} | {r.Name} | req={r.RequiredLevel} | skills={skillCount} | categories={cats}{disabledTag}";
    }
}
