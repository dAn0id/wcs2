using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class MostWantedTrackerTests
{
    private const ulong Alice = 76561198000000001;
    private const ulong Bob = 76561198000000002;
    private const ulong Charlie = 76561198000000003;

    [Fact]
    public void DisabledWhenThresholdIsZeroOrNegative_TracksNothing()
    {
        var tracker = new MostWantedTracker();

        var r0 = tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 0);
        var rNeg = tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: -3);

        Assert.Equal(MostWantedKillOutcome.None, r0);
        Assert.Equal(MostWantedKillOutcome.None, rNeg);
        Assert.Equal(0, tracker.GetStreak(Alice));
        Assert.False(tracker.IsMostWanted(Alice, 0));
    }

    [Fact]
    public void AnnouncesStrictlyOnceAtThreshold_AndContinuesTrackingHigherStreaks()
    {
        var tracker = new MostWantedTracker();

        for (int i = 1; i <= 4; i++)
        {
            var r = tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 5);
            Assert.False(r.BountyClaimed);
            Assert.False(r.AttackerBecameMostWanted);
            Assert.Equal(i, r.AttackerNewStreak);
            Assert.False(tracker.IsMostWanted(Alice, 5));
        }

        var fifth = tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 5);
        Assert.True(fifth.AttackerBecameMostWanted);
        Assert.Equal(5, fifth.AttackerNewStreak);
        Assert.True(tracker.IsMostWanted(Alice, 5));

        // 6th kill must NOT re-announce
        var sixth = tracker.RecordKillEvent(Alice, Charlie, false, false, false, threshold: 5);
        Assert.False(sixth.AttackerBecameMostWanted);
        Assert.Equal(6, sixth.AttackerNewStreak);
        Assert.True(tracker.IsMostWanted(Alice, 5));
    }

    [Fact]
    public void BountyIsClaimedAtMostOncePerStreak_AndResetsVictim()
    {
        var tracker = new MostWantedTracker();
        for (int i = 0; i < 5; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 5);

        // Charlie kills Most-Wanted Alice -> bounty claimed once
        var claim = tracker.RecordKillEvent(Charlie, Alice, false, false, false, threshold: 5);
        Assert.True(claim.BountyClaimed);
        Assert.Equal(5, claim.VictimStreakBeforeDeath);
        Assert.Equal(0, tracker.GetStreak(Alice));
        Assert.False(tracker.IsMostWanted(Alice, 5));
        Assert.Equal(1, tracker.GetStreak(Charlie));

        // Killing Alice again immediately does NOT pay a second bounty
        var secondKill = tracker.RecordKillEvent(Bob, Alice, false, false, false, threshold: 5);
        Assert.False(secondKill.BountyClaimed);
        Assert.Equal(0, secondKill.VictimStreakBeforeDeath);
    }

    [Fact]
    public void SingleKillCanBothClaimBountyAndTriggerKillerMostWanted()
    {
        var tracker = new MostWantedTracker();
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);
        for (int i = 0; i < 2; i++)
            tracker.RecordKillEvent(Charlie, Bob, false, false, false, threshold: 3);

        var dual = tracker.RecordKillEvent(Charlie, Alice, false, false, false, threshold: 3);
        Assert.True(dual.BountyClaimed);
        Assert.Equal(3, dual.VictimStreakBeforeDeath);
        Assert.True(dual.AttackerBecameMostWanted);
        Assert.Equal(3, dual.AttackerNewStreak);
    }

    [Fact]
    public void BotsNeverBuildStreaksOrClaimBounties_ButKillingHumanResetsTheirStreak()
    {
        var tracker = new MostWantedTracker();

        // Human killing a bot does not increment streak
        var killBot = tracker.RecordKillEvent(Alice, 0, attackerIsBot: false, victimIsBot: true, isTeamKill: false, threshold: 3);
        Assert.Equal(0, tracker.GetStreak(Alice));
        Assert.False(killBot.AttackerBecameMostWanted);

        // Build a Most-Wanted streak on humans
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);
        Assert.True(tracker.IsMostWanted(Alice, 3));

        // Bot kills Most-Wanted Alice -> Alice's streak resets, NO bounty claimed
        var botKillsAlice = tracker.RecordKillEvent(0, Alice, attackerIsBot: true, victimIsBot: false, isTeamKill: false, threshold: 3);
        Assert.False(botKillsAlice.BountyClaimed);
        Assert.Equal(3, botKillsAlice.VictimStreakBeforeDeath);
        Assert.Equal(0, tracker.GetStreak(Alice));
    }

    [Fact]
    public void TeamKillsAndSuicidesResetVictimWithoutPayingBountyOrBuildingStreak()
    {
        var tracker = new MostWantedTracker();
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);

        // Team kill resets Alice, awards no bounty, gives Charlie no streak
        var tk = tracker.RecordKillEvent(Charlie, Alice, attackerIsBot: false, victimIsBot: false, isTeamKill: true, threshold: 3);
        Assert.False(tk.BountyClaimed);
        Assert.Equal(0, tracker.GetStreak(Alice));
        Assert.Equal(0, tracker.GetStreak(Charlie));

        // Rebuild streak and suicide
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);
        var suicide = tracker.RecordKillEvent(Alice, Alice, attackerIsBot: false, victimIsBot: false, isTeamKill: false, threshold: 3);
        Assert.False(suicide.BountyClaimed);
        Assert.Equal(0, tracker.GetStreak(Alice));

        // Rebuild streak and die to world (attackerId = 0)
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);
        var worldDeath = tracker.RecordKillEvent(0, Alice, attackerIsBot: true, victimIsBot: false, isTeamKill: false, threshold: 3);
        Assert.False(worldDeath.BountyClaimed);
        Assert.Equal(0, tracker.GetStreak(Alice));
    }

    [Fact]
    public void RemovePlayerAndClear_ResetStreaks()
    {
        var tracker = new MostWantedTracker();
        for (int i = 0; i < 3; i++)
            tracker.RecordKillEvent(Alice, Bob, false, false, false, threshold: 3);
        tracker.RecordKillEvent(Charlie, Bob, false, false, false, threshold: 3);

        tracker.RemovePlayer(Alice);
        Assert.Equal(0, tracker.GetStreak(Alice));
        Assert.Equal(1, tracker.GetStreak(Charlie));

        tracker.Clear();
        Assert.Equal(0, tracker.GetStreak(Charlie));
    }

    [Fact]
    public void WcsConfig_DefaultsAndSanitizeClampBountyXp()
    {
        var defaults = new WcsConfig();
        Assert.Equal(0, defaults.BountyStreakThreshold);
        Assert.Equal(50, defaults.BountyXp);

        var warnings = new List<string>();
        var negative = new WcsConfig { BountyXp = -25 };
        negative.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(0, negative.BountyXp);
        Assert.Contains("bounty_xp", warnings);

        warnings.Clear();
        var huge = new WcsConfig { BountyXp = 5000 };
        huge.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(1000, huge.BountyXp);
        Assert.Contains("bounty_xp", warnings);
    }
}
