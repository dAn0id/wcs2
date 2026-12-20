using System.Globalization;
using WCS2.Config;

namespace WCS2.Core;

/// <summary>
/// Pure deterministic helper for the weekly Featured Race XP rotation (WCS-54).
/// Picks one eligible race per ISO-8601 week with zero database state so all servers
/// and restarts agree on the same featured race, and applies the featured XP factor
/// with an explicit combined cap alongside runtime XP events.
/// </summary>
public static class FeaturedRaceHelper
{
    public const float DefaultXpFactor = 1.25f;
    public const float MinXpFactor = 1.0f;
    public const float MaxXpFactor = 2.0f;
    public const float MaxCombinedMultiplier = 3.0f;
    public const int DefaultMaxRequiredLevel = 60;

    /// <summary>
    /// Deterministically selects one enabled race key for the ISO-8601 week of <paramref name="utcNow"/>.
    /// When <paramref name="maxRequiredLevel"/> &gt; 0, restricts the pool to races with
    /// <see cref="RaceDefinition.RequiredLevel"/> &lt;= <paramref name="maxRequiredLevel"/>.
    /// Returns null if no eligible races exist.
    /// </summary>
    public static string? SelectFeaturedRaceKey(
        IEnumerable<RaceDefinition> races,
        DateTime utcNow,
        int maxRequiredLevel = DefaultMaxRequiredLevel)
    {
        if (races == null)
            return null;

        var eligible = races
            .Where(r => r != null
                && r.Enabled
                && !string.IsNullOrWhiteSpace(r.Key)
                && (maxRequiredLevel <= 0 || r.RequiredLevel <= maxRequiredLevel))
            .Select(r => r.Key.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (eligible.Count == 0)
            return null;
        if (eligible.Count == 1)
            return eligible[0];

        int isoYear = ISOWeek.GetYear(utcNow);
        int isoWeek = ISOWeek.GetWeekOfYear(utcNow);
        int weekSerial = isoYear * 53 + (isoWeek - 1);
        int index = ((weekSerial % eligible.Count) + eligible.Count) % eligible.Count;
        return eligible[index];
    }

    /// <summary>
    /// Scales <paramref name="baseXp"/> using the active event multiplier and, when the player
    /// is on the weekly Featured Race, multiplies by <paramref name="featuredFactor"/> capped
    /// at <paramref name="maxCombinedMultiplier"/> (default 3.0x).
    /// When featured mode is disabled or the player is on another race, matches
    /// <see cref="XpMultiplierState.Apply(int, float)"/> identically.
    /// </summary>
    public static (int ScaledXp, float EffectiveMultiplier, bool FeaturedApplied) ScaleXp(
        int baseXp,
        float eventMultiplier,
        bool isFeaturedRace,
        bool featuredEnabled,
        float featuredFactor,
        float maxCombinedMultiplier = MaxCombinedMultiplier)
    {
        if (baseXp <= 0)
            return (0, eventMultiplier, false);

        bool applyFeatured = featuredEnabled
            && isFeaturedRace
            && float.IsFinite(featuredFactor)
            && featuredFactor > 1.0001f;

        if (!applyFeatured)
            return (XpMultiplierState.Apply(baseXp, eventMultiplier), eventMultiplier, false);

        float safeEvent = float.IsFinite(eventMultiplier) && eventMultiplier > 0f ? eventMultiplier : 1.0f;
        float combined = MathF.Min(maxCombinedMultiplier, safeEvent * featuredFactor);
        return (XpMultiplierState.Apply(baseXp, combined), combined, true);
    }

    /// <summary>Formats the bonus percentage for UI/chat labels (e.g. 1.25f -> "+25%").</summary>
    public static string FormatBonusPercent(float featuredFactor)
    {
        if (!float.IsFinite(featuredFactor) || featuredFactor <= 1.0f)
            return "+0%";
        int pct = (int)MathF.Round((featuredFactor - 1.0f) * 100f);
        return $"+{Math.Max(0, pct)}%";
    }
}
