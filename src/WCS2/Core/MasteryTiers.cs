namespace WCS2.Core;

/// <summary>
/// Pure race-mastery tier logic (WCS-57): maps lifetime human-vs-human kills
/// with a race to mastery tiers (Bronze/Silver/Gold by default) and computes
/// the one-time Level Bank reward for newly reached tiers. The already
/// rewarded tier is persisted per (player, race), so a tier can never pay
/// twice, even after reconnects or threshold changes in the config.
/// </summary>
public static class MasteryTiers
{
    /// <summary>Highest tier reached at <paramref name="kills"/> (0 = none).</summary>
    public static int TierForKills(int kills, IReadOnlyList<int> thresholds)
    {
        int tier = 0;
        for (int i = 0; i < thresholds.Count; i++)
        {
            if (kills >= thresholds[i])
                tier = i + 1;
        }
        return tier;
    }

    /// <summary>Display name for a 1-based tier.</summary>
    public static string Name(int tier) => tier switch
    {
        1 => "Bronze",
        2 => "Silver",
        3 => "Gold",
        > 3 => $"Mastery {tier}",
        _ => "None",
    };

    /// <summary>
    /// Evaluates a kill count against the already rewarded tier. Returns the
    /// tier that should now be stored as rewarded and the summed one-time bank
    /// reward for all tiers crossed since then (0 when nothing new was reached).
    /// A stored tier above the currently reachable one (thresholds raised in
    /// config) is kept, never lowered, so rewards are not re-earned later.
    /// </summary>
    public static (int NewRewardedTier, int BankReward) Evaluate(
        int kills,
        int rewardedTier,
        IReadOnlyList<int> thresholds,
        IReadOnlyList<int> bankRewards)
    {
        int reached = TierForKills(Math.Max(0, kills), thresholds);
        if (reached <= rewardedTier)
            return (Math.Max(0, rewardedTier), 0);

        int reward = 0;
        for (int tier = rewardedTier + 1; tier <= reached; tier++)
        {
            int idx = tier - 1;
            if (idx >= 0 && idx < bankRewards.Count)
                reward += Math.Max(0, bankRewards[idx]);
        }
        return (reached, reward);
    }

    /// <summary>One-line progress text for !myraceinfo / !raceinfo.</summary>
    public static string FormatProgress(int kills, IReadOnlyList<int> thresholds)
    {
        kills = Math.Max(0, kills);
        int tier = TierForKills(kills, thresholds);
        if (tier >= thresholds.Count)
            return $"Mastery: {Name(tier)} ({kills} kills, max tier)";
        int next = thresholds[tier];
        string current = tier > 0 ? $"{Name(tier)}, " : string.Empty;
        return $"Mastery: {current}{kills}/{next} kills to {Name(tier + 1)}";
    }
}
