using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure race-query resolver for <c>!wcstop &lt;race&gt;</c> (WCS-64).
/// Matches only active loaded races (disabled races are excluded from the registry)
/// with precedence: exact key/name &gt; prefix key/name &gt; substring key/name.
/// </summary>
public static class RaceLeaderboardHelper
{
    public static bool ResolveRace(
        IReadOnlyList<RaceDefinition> races,
        string? query,
        out RaceDefinition? match,
        out IReadOnlyList<RaceDefinition> ambiguousMatches)
    {
        match = null;
        ambiguousMatches = Array.Empty<RaceDefinition>();

        string trimmed = query?.Trim() ?? string.Empty;
        if (races == null || races.Count == 0 || string.IsNullOrEmpty(trimmed))
            return false;

        // 1. Exact key or display name match wins immediately
        for (int i = 0; i < races.Count; i++)
        {
            var r = races[i];
            if (r.Key.Equals(trimmed, StringComparison.OrdinalIgnoreCase)
                || r.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                match = r;
                return true;
            }
        }

        // 2. Prefix match on key or name
        var prefix = races.Where(r =>
            r.Key.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)
            || r.Name.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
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
        var substring = races.Where(r =>
            r.Key.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || r.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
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
}
