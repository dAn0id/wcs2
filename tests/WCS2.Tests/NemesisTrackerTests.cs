using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-53: nemesis bounty streak tracking. Bot/team/suicide exclusion happens at the
/// call site in ProgressionService.AwardKillXp (human-vs-human gate, same as race
/// stats); the tracker itself is a pure SteamID-pair helper.
/// </summary>
public sealed class NemesisTrackerTests
{
    private const ulong A = 1001;
    private const ulong B = 1002;
    private const ulong C = 1003;

    [Fact]
    public void Streak_MarksNemesisExactlyAtThreshold_AndOnlyOnce()
    {
        var tracker = new NemesisTracker();
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, threshold: 3));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, threshold: 3));
        Assert.Equal(NemesisKillResult.NemesisMarked, tracker.RecordKill(A, B, threshold: 3));
        // Further kills in the same streak do not re-announce.
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, threshold: 3));
        Assert.Equal(4, tracker.GetStreak(A, B));
    }

    [Fact]
    public void RevengeKill_ResetsBothDirections_AndStartsNoNewStreak()
    {
        var tracker = new NemesisTracker();
        tracker.RecordKill(A, B, 3);
        tracker.RecordKill(A, B, 3);
        Assert.Equal(NemesisKillResult.NemesisMarked, tracker.RecordKill(A, B, 3));

        Assert.Equal(NemesisKillResult.Revenge, tracker.RecordKill(B, A, 3));
        Assert.Equal(0, tracker.GetStreak(A, B));
        Assert.Equal(0, tracker.GetStreak(B, A));

        // The next kill is an ordinary first streak kill again.
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(B, A, 3));
        Assert.Equal(1, tracker.GetStreak(B, A));
    }

    [Fact]
    public void KillingTormentorBeforeThreshold_BreaksTheirStreak()
    {
        var tracker = new NemesisTracker();
        tracker.RecordKill(A, B, 3);
        tracker.RecordKill(A, B, 3);
        // B kills A before A reaches the threshold: A's streak is broken,
        // so A's next two kills against B must not mark a nemesis.
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(B, A, 3));
        Assert.Equal(0, tracker.GetStreak(A, B));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, 3));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, 3));
        Assert.Equal(NemesisKillResult.NemesisMarked, tracker.RecordKill(A, B, 3));
    }

    [Fact]
    public void StreaksArePerVictimPair()
    {
        var tracker = new NemesisTracker();
        tracker.RecordKill(A, B, 3);
        tracker.RecordKill(A, C, 3);
        tracker.RecordKill(A, B, 3);
        tracker.RecordKill(A, C, 3);
        Assert.Equal(2, tracker.GetStreak(A, B));
        Assert.Equal(2, tracker.GetStreak(A, C));
        Assert.Equal(NemesisKillResult.NemesisMarked, tracker.RecordKill(A, C, 3));
        Assert.Equal(2, tracker.GetStreak(A, B));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void NonPositiveThreshold_DisablesTrackingEntirely(int threshold)
    {
        var tracker = new NemesisTracker();
        for (int i = 0; i < 5; i++)
            Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, B, threshold));
        Assert.Equal(0, tracker.GetStreak(A, B));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(B, A, threshold));
    }

    [Fact]
    public void SelfAndZeroIds_AreIgnored()
    {
        var tracker = new NemesisTracker();
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, A, 3));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(0, B, 3));
        Assert.Equal(NemesisKillResult.None, tracker.RecordKill(A, 0, 3));
        Assert.Equal(0, tracker.GetStreak(A, A));
    }

    [Fact]
    public void RemovePlayerAndClear_DropStreaks()
    {
        var tracker = new NemesisTracker();
        tracker.RecordKill(A, B, 3);
        tracker.RecordKill(A, C, 3);
        tracker.RemovePlayer(B);
        Assert.Equal(0, tracker.GetStreak(A, B));
        Assert.Equal(1, tracker.GetStreak(A, C));
        tracker.Clear();
        Assert.Equal(0, tracker.GetStreak(A, C));
    }

    [Fact]
    public void ConfigDefaults_AndBonusCapSanitize()
    {
        var config = new WcsConfig();
        Assert.Equal(3, config.NemesisKills);
        Assert.Equal(25, config.NemesisBonusXp);

        // nemesis_kills <= 0 is the off switch and must survive sanitizing.
        config.NemesisKills = 0;
        config.NemesisBonusXp = 5000;
        config.ValidateAndSanitize();
        Assert.Equal(0, config.NemesisKills);
        Assert.Equal(1000, config.NemesisBonusXp);

        config.NemesisBonusXp = -10;
        config.ValidateAndSanitize();
        Assert.Equal(0, config.NemesisBonusXp);
    }
}
