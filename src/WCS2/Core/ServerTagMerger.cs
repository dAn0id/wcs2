namespace WCS2.Core;

/// <summary>
/// Result of merging desired tags into the current <c>sv_tags</c> value:
/// the new comma-joined value plus which tags were added / stripped, so the
/// caller only executes the ConVar write (and logs) when something changed.
/// </summary>
public readonly record struct ServerTagMergeResult(
    string Updated,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed)
{
    public bool Changed => Added.Count > 0 || Removed.Count > 0;
}

/// <summary>
/// Pure <c>sv_tags</c> bookkeeping for WcsPlugin.EnsureServerTag /
/// StripChallengeTagsFromSvTags: required + configured + active telemetry
/// challenge tags are merged in, stale <c>wcs2v-*</c> challenge tokens are
/// stripped, and every token is sanitized so a configured tag can never break
/// out of the quoted <c>sv_tags "..."</c> console command. The telemetry
/// challenge-tag validation itself stays in TelemetryService; callers pass
/// only an already-validated active tag (or null).
/// </summary>
public static class ServerTagMerger
{
    public const string ChallengeTagPrefix = "wcs2v-";

    /// <summary>Strips quotes, semicolons, commas and newlines that could break the sv_tags command.</summary>
    public static string Sanitize(string raw)
        => raw
            .Replace("\"", string.Empty)
            .Replace(";", string.Empty)
            .Replace(",", string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Trim();

    /// <summary>
    /// Desired tag set, in order: the required tags and the configured
    /// <c>server_tag</c> list (only when at least one configured tag survives
    /// sanitizing), then the active telemetry challenge tag. De-duplicated
    /// case-insensitively, first spelling wins.
    /// </summary>
    public static List<string> DesiredTags(
        string? configuredRaw,
        IReadOnlyList<string> requiredTags,
        string? activeChallengeTag)
    {
        var desired = new List<string>();
        void AddDesired(string candidate)
        {
            string clean = Sanitize(candidate);
            if (!string.IsNullOrEmpty(clean)
                && !desired.Any(t => string.Equals(t, clean, StringComparison.OrdinalIgnoreCase)))
            {
                desired.Add(clean);
            }
        }

        string rawTag = configuredRaw ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(rawTag))
        {
            var configuredTags = new List<string>();
            foreach (string part in rawTag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string clean = Sanitize(part);
                if (!string.IsNullOrEmpty(clean)
                    && !configuredTags.Any(t => string.Equals(t, clean, StringComparison.OrdinalIgnoreCase)))
                {
                    configuredTags.Add(clean);
                }
            }

            if (configuredTags.Count > 0)
            {
                foreach (string req in requiredTags)
                    AddDesired(req);
                foreach (string cfgTag in configuredTags)
                    AddDesired(cfgTag);
            }
        }

        if (!string.IsNullOrEmpty(activeChallengeTag))
            AddDesired(activeChallengeTag);

        return desired;
    }

    /// <summary>
    /// Merges <paramref name="desiredTags"/> into the current sv_tags value:
    /// existing tags keep their order (sanitized, de-duplicated), stale
    /// challenge tokens other than <paramref name="activeChallengeTag"/> are
    /// removed, missing desired tags are appended.
    /// </summary>
    public static ServerTagMergeResult Merge(
        string? currentRaw,
        IReadOnlyList<string> desiredTags,
        string? activeChallengeTag)
    {
        string current = currentRaw ?? string.Empty;
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removed = new List<string>();

        foreach (string part in current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clean = Sanitize(part);
            if (string.IsNullOrEmpty(clean))
                continue;

            if (clean.StartsWith(ChallengeTagPrefix, StringComparison.OrdinalIgnoreCase)
                && (activeChallengeTag == null
                    || !string.Equals(clean, activeChallengeTag, StringComparison.OrdinalIgnoreCase)))
            {
                removed.Add(clean);
                continue;
            }

            if (seen.Add(clean))
                tags.Add(clean);
        }

        var added = new List<string>();
        foreach (string tag in desiredTags)
        {
            if (seen.Add(tag))
            {
                tags.Add(tag);
                added.Add(tag);
            }
        }

        return new ServerTagMergeResult(string.Join(",", tags), added, removed);
    }

    /// <summary>
    /// Unload cleanup: drops every challenge token. Returns the rewritten
    /// value, or null when nothing was removed (the caller then leaves
    /// sv_tags untouched, even if sanitizing alone would rewrite it).
    /// Unlike <see cref="Merge"/> this keeps duplicate non-challenge tags.
    /// </summary>
    public static string? StripChallengeTags(string? currentRaw)
    {
        string current = currentRaw ?? string.Empty;
        if (string.IsNullOrWhiteSpace(current))
            return null;

        var kept = new List<string>();
        bool removedAny = false;

        foreach (string part in current.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string clean = Sanitize(part);
            if (string.IsNullOrEmpty(clean))
                continue;

            if (clean.StartsWith(ChallengeTagPrefix, StringComparison.OrdinalIgnoreCase))
            {
                removedAny = true;
                continue;
            }

            kept.Add(clean);
        }

        return removedAny ? string.Join(",", kept) : null;
    }
}
