using WCS2.Data;

namespace WCS2.Core;

/// <summary>
/// Pure helper for the own-rank footer under <c>!wcstop</c> (WCS-63): players who
/// are not themselves in the displayed top list get one extra line with their
/// own rank instead of having to run <c>!wcsrank</c> as well.
/// </summary>
public static class TopPlayersFooter
{
    /// <summary>
    /// True when <paramref name="steamId"/> is one of the displayed entries, in
    /// which case no footer is shown (their line is already in the list).
    /// A zero SteamID (not yet authorized) never counts as listed and never
    /// gets a footer, because a rank query for it would be meaningless.
    /// </summary>
    public static bool ShouldShowOwnRank(IReadOnlyList<TopPlayerEntry> top, ulong steamId)
    {
        if (steamId == 0 || top == null || top.Count == 0)
            return false;

        for (int i = 0; i < top.Count; i++)
        {
            if (top[i].SteamId == steamId)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Formats the footer line, using the same wording as <c>ShowMyRank</c>.
    /// Note the rank comes from <c>GetPlayerRankAsync</c>, which counts players
    /// with a strictly higher total level, while the top list breaks ties by
    /// prestige and last connect — so on a tie the footer can legitimately show
    /// a rank of 10 or better for a player who is not in the displayed list.
    /// </summary>
    public static string FormatOwnRank(int rank, int totalPlayers, int totalLevel)
        => $"Your rank: #{Math.Max(1, rank)}/{Math.Max(0, totalPlayers)} (Total Lvl {Math.Max(0, totalLevel)})";
}
