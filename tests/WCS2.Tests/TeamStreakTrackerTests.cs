using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for the opt-in team comeback XP streak tracker and config sanitization (WCS-65).
/// </summary>
public sealed class TeamStreakTrackerTests
{
    [Fact]
    public void Streak_TriggersAtThreshold_AndResetsOnWin()
    {
        var tracker = new TeamStreakTracker();

        // T wins 3 rounds in a row -> CT loss streak 1, 2, 3 (below threshold 4)
        for (int i = 1; i <= 3; i++)
        {
            Assert.False(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 4, false, false, out int loser, out int streak));
            Assert.Equal(TeamStreakTracker.TeamCounterTerrorist, loser);
            Assert.Equal(i, streak);
        }

        // 4th T win -> CT reaches threshold 4 and triggers comeback
        Assert.True(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 4, false, false, out int loser4, out int streak4));
        Assert.Equal(TeamStreakTracker.TeamCounterTerrorist, loser4);
        Assert.Equal(4, streak4);

        // 5th T win -> continues triggering while streak stays >= threshold
        Assert.True(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 4, false, false, out _, out int streak5));
        Assert.Equal(5, streak5);

        // CT wins -> CT streak resets to 0, T streak becomes 1
        Assert.False(tracker.RecordRoundResult(TeamStreakTracker.TeamCounterTerrorist, 4, false, false, out int loser6, out int streak6));
        Assert.Equal(TeamStreakTracker.TeamTerrorist, loser6);
        Assert.Equal(1, streak6);
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));
    }

    [Fact]
    public void DrawWarmupFfaAndReset_BehaveCleanly()
    {
        var tracker = new TeamStreakTracker();
        tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 4, false, false, out _, out _);
        tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 4, false, false, out _, out _);
        Assert.Equal(2, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));

        // Draw resets both streaks
        Assert.False(tracker.RecordRoundResult(winnerTeam: 0, 4, false, false, out _, out _));
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamTerrorist));

        // Warmup resets and never triggers
        tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 2, false, false, out _, out _);
        Assert.False(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 2, false, isWarmup: true, out _, out _));
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));

        // FFA never triggers or accumulates team loss streaks
        Assert.False(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 2, ffaEnabled: true, false, out _, out _));
        Assert.False(tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 2, ffaEnabled: true, false, out _, out _));
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));

        // MapChange Reset clears streaks
        tracker.RecordRoundResult(TeamStreakTracker.TeamTerrorist, 2, false, false, out _, out _);
        Assert.Equal(1, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));
        tracker.Reset();
        Assert.Equal(0, tracker.GetLossStreak(TeamStreakTracker.TeamCounterTerrorist));
    }

    [Fact]
    public void ConfigDefaults_AndSanitizeClamps()
    {
        var cfg = new WcsConfig();
        Assert.Equal(0, cfg.ComebackXp);
        Assert.Equal(4, cfg.ComebackAfterLosses);

        var warnings = new List<string>();
        cfg.ComebackXp = 500;
        cfg.ComebackAfterLosses = 1;
        cfg.ValidateAndSanitize(onWarning: (field, _) => warnings.Add(field));
        Assert.Equal(200, cfg.ComebackXp);
        Assert.Equal(2, cfg.ComebackAfterLosses);
        Assert.Contains("comeback_xp", warnings);
        Assert.Contains("comeback_after_losses", warnings);

        cfg.ComebackXp = -10;
        cfg.ValidateAndSanitize();
        Assert.Equal(0, cfg.ComebackXp);
    }
}
