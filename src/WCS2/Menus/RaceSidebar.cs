using WCS2.Config;

namespace WCS2.Menus;

internal sealed record RaceTab(string Label, IReadOnlyList<RaceDefinition> Races);

internal static class RaceSidebar
{
    internal static List<RaceTab> Build(IReadOnlyList<RaceDefinition> races,
        IReadOnlyDictionary<string, List<RaceDefinition>> categories, Func<string, bool> played)
    {
        var tabs = new List<RaceTab>();
        void Add(string label, IReadOnlyList<RaceDefinition> rows)
        {
            if (rows.Count > 0) tabs.Add(new(label, rows));
        }

        Add("All Races", races);
        // Use the registry's normalized, enabled entries. Aliases can coexist on custom servers.
        var groups = categories.Where(c => !c.Key.Equals("All races", StringComparison.OrdinalIgnoreCase))
            .GroupBy(c => c.Key.ToLowerInvariant() switch
            {
                "standard races" or "standard" => "Standard",
                "knife races" or "knife-only" => "Knife-Only",
                "custom" => "Custom",
                _ => c.Key
            }, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.SelectMany(c => c.Value)
                .DistinctBy(r => r.Key, StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "Standard", "Knife-Only", "Custom" })
            if (groups.Remove(name, out var rows)) Add(name, rows);

        var known = new List<RaceDefinition>();
        var fresh = new List<RaceDefinition>();
        foreach (var race in races)
            (played(race.Key) ? known : fresh).Add(race);
        Add("Already Played", known);
        Add("Not Played", fresh);

        var sorted = races.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        static char Initial(RaceDefinition r) => char.ToUpperInvariant(r.Name.TrimStart().FirstOrDefault());
        Add("A – H", sorted.Where(r => Initial(r) is >= 'A' and <= 'H').ToList());
        Add("I – Z", sorted.Where(r => Initial(r) is >= 'I' and <= 'Z').ToList());
        Add("#", sorted.Where(r => Initial(r) is < 'A' or > 'Z').ToList());
        foreach (var (name, rows) in groups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            Add(tabs.Any(t => t.Label.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"Category: {name}" : name, rows);
        return tabs;
    }
}
