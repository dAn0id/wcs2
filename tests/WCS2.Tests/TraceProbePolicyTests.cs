using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public class TraceProbePolicyTests
{
    [Theory]
    [InlineData(CsTeam.None, false)]
    [InlineData(CsTeam.Spectator, false)]
    [InlineData(CsTeam.Terrorist, true)]
    [InlineData(CsTeam.CounterTerrorist, true)]
    public void OnlyActiveTeamsCanWinOrSupplyLivingProbes(CsTeam team, bool active)
    {
        Assert.Equal(active, TraceProbePolicy.EarnsWinXp(team, team));
        Assert.Equal(active, TraceProbePolicy.Eligible(team, true, false, true));
        Assert.False(TraceProbePolicy.Eligible(team, false, false, true));
        Assert.False(TraceProbePolicy.Eligible(team, true, true, true));
        Assert.False(TraceProbePolicy.Eligible(team, true, false, false));
        Assert.False(TraceProbePolicy.EarnsWinXp(team, CsTeam.None));
        Assert.False(TraceProbePolicy.EarnsWinXp(team, CsTeam.Spectator));
    }

    [Fact]
    public void LosingTeamGetsNoWinXp()
    {
        Assert.False(TraceProbePolicy.EarnsWinXp(CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(TraceProbePolicy.EarnsWinXp(CsTeam.CounterTerrorist, CsTeam.Terrorist));
    }

    [Fact]
    public void RejectsUninitializedOrNonFinitePositions()
    {
        Assert.False(TraceProbePolicy.ValidPosition(Vector3.Zero));
        Assert.False(TraceProbePolicy.ValidPosition(new(5, float.NaN, 9)));
        Assert.False(TraceProbePolicy.ValidPosition(new(float.PositiveInfinity, 4, 9)));
        Assert.True(TraceProbePolicy.ValidPosition(new(-400, 0, 4)));
    }

    [Fact]
    public void EmptyPassWaitsEvenIfPreviousPlayersFailed()
    {
        var series = new TraceProbePolicy();
        Assert.Equal(ProbeDecision.Retry, series.Evaluate([(Vector3.One, ProbeResult.Failed)], 1));
        Assert.Equal(ProbeDecision.WaitForSpawn, series.Evaluate([], 2));
    }

    [Fact]
    public void SuccessfulAlternativePreventsFallbackEvenOnFinalPass()
    {
        var series = new TraceProbePolicy();
        Assert.Equal(ProbeDecision.Passed, series.Evaluate([
            (Vector3.One, ProbeResult.Blocked), (Vector3.UnitX, ProbeResult.Passed)], 3));
    }

    [Fact]
    public void OneBlockedPositionCannotDisableTracing()
    {
        var series = new TraceProbePolicy();
        for (int attempt = 1; attempt <= 3; attempt++)
            Assert.Equal(attempt == 3 ? ProbeDecision.WaitForSpawn : ProbeDecision.Retry,
                series.Evaluate([(Vector3.One, ProbeResult.Blocked)], attempt));
    }

    [Fact]
    public void RepeatedFailuresAtDifferentPositionsEnableFallback()
    {
        var series = new TraceProbePolicy();
        for (int attempt = 1; attempt <= 3; attempt++)
            Assert.Equal(attempt == 3 ? ProbeDecision.Fallback : ProbeDecision.Retry,
                series.Evaluate([(Vector3.One * attempt, ProbeResult.Blocked)], attempt));
    }

    [Fact]
    public void BrokenTraceCallsStillFailSafeWithOnePlayer()
    {
        var series = new TraceProbePolicy();
        for (int attempt = 1; attempt <= 3; attempt++)
            Assert.Equal(attempt == 3 ? ProbeDecision.Fallback : ProbeDecision.Retry,
                series.Evaluate([(Vector3.One, ProbeResult.Failed)], attempt));
    }
}
