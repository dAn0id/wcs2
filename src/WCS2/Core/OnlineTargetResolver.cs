namespace WCS2.Core;

/// <summary>Outcome of resolving an admin/support command target query against online players.</summary>
public enum OnlineTargetOutcome
{
    Found,
    SteamIdNotOnline,
    NameNotFound,
    AmbiguousName,
}

/// <summary>
/// Result of <see cref="OnlineTargetResolver.Resolve"/>: the matched index into the
/// candidate list (when found), the parsed SteamID64 (when the query was one) and
/// the ambiguous candidate names (when the name query matched several players).
/// </summary>
public readonly record struct OnlineTargetResult(
    OnlineTargetOutcome Outcome,
    int Index,
    ulong SteamId,
    IReadOnlyList<string> AmbiguousNames)
{
    public bool Found => Outcome == OnlineTargetOutcome.Found;
}

/// <summary>Which command family's error wording <see cref="OnlineTargetResolver.FormatError"/> produces.</summary>
public enum OnlineTargetErrorStyle
{
    /// <summary>Admin grant/set commands: offline targets are simply rejected.</summary>
    Admin,
    /// <summary>wcs_playerinfo: name misses point at the SteamID64 offline lookup.</summary>
    PlayerInfo,
    /// <summary>wcs_dump_player: misses point at wcs_export_player for stored data.</summary>
    DumpPlayer,
    /// <summary>!gift shortcut: only alive human teammates are candidates.</summary>
    GiftTeammate,
}

/// <summary>
/// Pure online-target resolution shared by the admin console commands
/// (wcs_give_xp/bank, wcs_set_race, wcs_reset_skills, wcs_set_level,
/// wcs_give_prestige, wcs_set_bank), wcs_playerinfo, wcs_dump_player and the
/// !gift shortcut. A SteamID64 query matches exactly; a name query uses
/// <see cref="PlayerInfo.MatchNameIndices"/> (exact match wins over substring).
/// Kept free of engine types: callers pass the already-filtered candidate
/// (SteamID, name) pairs and map the returned index back to their player list,
/// so an admin command can never silently act on the wrong player.
/// </summary>
public static class OnlineTargetResolver
{
    public static OnlineTargetResult Resolve(
        IReadOnlyList<(ulong SteamId, string Name)> candidates, string query)
    {
        if (PlayerInfo.TryParseSteamId64(query, out ulong steamId))
        {
            for (int i = 0; i < candidates.Count; i++)
            {
                if (candidates[i].SteamId == steamId)
                    return new OnlineTargetResult(OnlineTargetOutcome.Found, i, steamId, []);
            }
            return new OnlineTargetResult(OnlineTargetOutcome.SteamIdNotOnline, -1, steamId, []);
        }

        return ResolveByName(candidates.Select(c => c.Name).ToList(), query);
    }

    /// <summary>Name-only resolution (the !gift shortcut never accepts a SteamID64).</summary>
    public static OnlineTargetResult ResolveByName(IReadOnlyList<string> names, string query)
    {
        var matches = PlayerInfo.MatchNameIndices(names, query);
        return matches.Count switch
        {
            1 => new OnlineTargetResult(OnlineTargetOutcome.Found, matches[0], 0UL, []),
            0 => new OnlineTargetResult(OnlineTargetOutcome.NameNotFound, -1, 0UL, []),
            _ => new OnlineTargetResult(
                OnlineTargetOutcome.AmbiguousName, -1, 0UL,
                matches.Select(i => names[i]).ToList()),
        };
    }

    /// <summary>
    /// The exact rejection message for a non-found result, per command family.
    /// Returns an empty string for a found target (callers only reply on failure).
    /// </summary>
    public static string FormatError(string query, OnlineTargetResult result, OnlineTargetErrorStyle style)
    {
        return result.Outcome switch
        {
            OnlineTargetOutcome.Found => string.Empty,
            OnlineTargetOutcome.SteamIdNotOnline => style switch
            {
                OnlineTargetErrorStyle.DumpPlayer =>
                    $"No online player with SteamID64 {result.SteamId}. For stored data use wcs_export_player {result.SteamId}.",
                _ => $"No online player with SteamID64 {result.SteamId} found.",
            },
            OnlineTargetOutcome.NameNotFound => style switch
            {
                OnlineTargetErrorStyle.PlayerInfo =>
                    $"No online player matches '{query}'. Offline lookup needs a SteamID64.",
                OnlineTargetErrorStyle.DumpPlayer =>
                    $"No online player matches '{query}'. Offline lookup needs wcs_export_player <steamid64>.",
                OnlineTargetErrorStyle.GiftTeammate =>
                    $"No alive human teammate matches '{query}'. Use !gift to pick from a menu.",
                _ => $"No online player matches '{query}'.",
            },
            OnlineTargetOutcome.AmbiguousName => style switch
            {
                OnlineTargetErrorStyle.GiftTeammate =>
                    $"Ambiguous teammate '{query}': {string.Join(", ", result.AmbiguousNames.Take(5))}. Use !gift to pick from a menu.",
                _ => $"Ambiguous name '{query}' matches {result.AmbiguousNames.Count} players: " +
                     $"{string.Join(", ", result.AmbiguousNames)}. Use a SteamID64.",
            },
            _ => string.Empty,
        };
    }
}
