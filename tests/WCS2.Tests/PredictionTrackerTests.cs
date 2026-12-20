using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class PredictionTrackerTests
{
    private const ulong Alice = 76561198000000001;
    private const ulong Bob = 76561198000000002;

    [Theory]
    [InlineData("t", PredictionTracker.TeamTerrorist, true)]
    [InlineData("TERROR", PredictionTracker.TeamTerrorist, true)]
    [InlineData("terrorist", PredictionTracker.TeamTerrorist, true)]
    [InlineData("ct", PredictionTracker.TeamCounterTerrorist, true)]
    [InlineData("Counter", PredictionTracker.TeamCounterTerrorist, true)]
    [InlineData("draw", 0, false)]
    [InlineData("", 0, false)]
    [InlineData(null, 0, false)]
    public void TryParseTeam_HandlesAliasesAndInvalidInput(string? raw, int expectedTeam, bool expectedOk)
    {
        bool ok = PredictionTracker.TryParseTeam(raw, out int team);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedTeam, team);
    }

    [Fact]
    public void DisabledAliveAndBotPlayersCannotPredict()
    {
        var tracker = new PredictionTracker();

        Assert.False(tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, isBot: false, isAlive: false, predictionXp: 0, out _));
        Assert.False(tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, isBot: false, isAlive: true, predictionXp: 5, out _));
        Assert.False(tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, isBot: true, isAlive: false, predictionXp: 5, out _));
        Assert.Equal(0, tracker.Count);
    }

    [Fact]
    public void FirstPredictionLocks_AndCorrectPickPaysStrictlyOnce()
    {
        var tracker = new PredictionTracker();

        Assert.True(tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, false, false, 5, out _));
        // Second pick is rejected and reports the locked pick
        Assert.False(tracker.TryPlacePrediction(Alice, PredictionTracker.TeamCounterTerrorist, false, false, 5, out int existing));
        Assert.Equal(PredictionTracker.TeamTerrorist, existing);

        Assert.True(tracker.TryPlacePrediction(Bob, PredictionTracker.TeamCounterTerrorist, false, false, 5, out _));

        var winners = tracker.EvaluateRoundEnd(PredictionTracker.TeamTerrorist);
        Assert.Equal([Alice], winners);
        Assert.Equal(0, tracker.Count);

        // Re-evaluating pays nobody
        Assert.Empty(tracker.EvaluateRoundEnd(PredictionTracker.TeamTerrorist));
    }

    [Fact]
    public void DrawOrInvalidWinnerPaysNobody_AndDisconnectOrClearResets()
    {
        var tracker = new PredictionTracker();
        tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, false, false, 5, out _);
        Assert.Empty(tracker.EvaluateRoundEnd(winningTeam: 0));
        Assert.Equal(0, tracker.Count);

        tracker.TryPlacePrediction(Alice, PredictionTracker.TeamTerrorist, false, false, 5, out _);
        tracker.TryPlacePrediction(Bob, PredictionTracker.TeamTerrorist, false, false, 5, out _);
        tracker.RemovePlayer(Alice);
        Assert.Equal([Bob], tracker.EvaluateRoundEnd(PredictionTracker.TeamTerrorist));

        tracker.TryPlacePrediction(Alice, PredictionTracker.TeamCounterTerrorist, false, false, 5, out _);
        tracker.Clear();
        Assert.Empty(tracker.EvaluateRoundEnd(PredictionTracker.TeamCounterTerrorist));
    }

    [Fact]
    public void WcsConfig_PredictionXpDefaultsToZeroAndClampsTo200()
    {
        var defaults = new WcsConfig();
        Assert.Equal(0, defaults.PredictionXp);

        var warnings = new List<string>();
        var high = new WcsConfig { PredictionXp = 500 };
        high.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(PredictionTracker.MaxPredictionXp, high.PredictionXp);
        Assert.Contains("prediction_xp", warnings);
    }
}
