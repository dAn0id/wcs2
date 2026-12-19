using System.Globalization;

namespace WCS2.Core;

/// <summary>
/// Pure helpers for <c>wcs_playerinfo &lt;name|steamid64&gt;</c> (WCS-34): argument parsing,
/// online name matching and output formatting, kept free of engine types for unit tests.
/// </summary>
public static class PlayerInfo
{
    /// <summary>
    /// True for a plausible SteamID64 (17 digits, individual-account prefix 7656119).
    /// Anything else is treated as a player-name query.
    /// </summary>
    public static bool TryParseSteamId64(string? raw, out ulong steamId)
    {
        steamId = 0;
        string trimmed = (raw ?? string.Empty).Trim().Trim('"', '\'');
        if (trimmed.Length != 17 || !trimmed.StartsWith("7656119", StringComparison.Ordinal))
            return false;
        return ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out steamId);
    }

    /// <summary>
    /// Indices of name matches for a query: exact (case-insensitive) matches win over
    /// substring matches, so a full name never reports ambiguity against longer names.
    /// </summary>
    public static List<int> MatchNameIndices(IReadOnlyList<string> names, string query)
    {
        string q = (query ?? string.Empty).Trim();
        var exact = new List<int>();
        var partial = new List<int>();
        if (q.Length == 0) return exact;
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i] ?? string.Empty;
            if (name.Equals(q, StringComparison.OrdinalIgnoreCase))
                exact.Add(i);
            else if (name.Contains(q, StringComparison.OrdinalIgnoreCase))
                partial.Add(i);
        }
        return exact.Count > 0 ? exact : partial;
    }

    /// <summary>Multi-line player summary for console/chat output.</summary>
    public static List<string> FormatPlayerInfo(
        ulong steamId, string name, bool online, string raceName,
        int raceLevel, int raceXp, int unusedPoints,
        int totalLevel, int racePrestige, int totalPrestige, int bankLevel)
    {
        return new List<string>
        {
            $"{name} ({steamId}) — {(online ? "online" : "offline")}",
            $"Race: {raceName} Lv. {Math.Max(0, raceLevel)} (XP {Math.Max(0, raceXp)}, {Math.Max(0, unusedPoints)} unspent skill point(s), prestige ★{Math.Max(0, racePrestige)})",
            $"Total level: {Math.Max(0, totalLevel)} | Total prestige: ★{Math.Max(0, totalPrestige)} | Level bank: {Math.Max(0, bankLevel)}"
        };
    }
}
