namespace WCS2.Core;

/// <summary>
/// Pure decision helper for the opt-in round MVP XP award (WCS-86).
/// CS2 fires <c>round_mvp</c> once per round for its picked MVP; the award itself
/// goes through the regular GiveXp path (event multiplier, min_players_for_xp and
/// bot handling exactly like the bomb/hostage objective awards).
/// </summary>
public static class MvpXpHelper
{
    /// <summary>Upper bound for <c>mvp_xp</c>, matching the comeback_xp clamp.</summary>
    public const int MaxMvpXp = 200;

    public static int ClampMvpXp(int mvpXp) => Math.Clamp(mvpXp, 0, MaxMvpXp);

    /// <summary>
    /// True only when the feature is enabled (<paramref name="mvpXp"/> &gt; 0), the
    /// round is not warmup, and the MVP controller is present and valid.
    /// </summary>
    public static bool ShouldAward(int mvpXp, bool isWarmup, bool hasValidPlayer)
        => mvpXp > 0 && !isWarmup && hasValidPlayer;
}
