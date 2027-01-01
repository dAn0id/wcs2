using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ProfilerStatisticsTests
{
    private readonly PerformanceProfilerTests.Clock _clock = new();
    private readonly PerformanceProfiler _profiler;
    private readonly WcsConfig _config = new() { PerformanceProfilerEnabled = true };
    private int _tick;

    public ProfilerStatisticsTests()
    {
        _profiler = new PerformanceProfiler(() => _tick, _clock, () => "de_test");
        _profiler.Configure(_config, NullLogger.Instance);
    }

    [Fact]
    public void BoundedSpikesIgnoreLogCooldownAndIncludeNestedCallsOnlyOnce()
    {
        for (_tick = 1; _tick <= 110; _tick++)
        {
            using (_profiler.Game("Event", "RoundStart"))
            {
                using (_profiler.Game("Trace.Hull")) _clock.Advance(2);
                using (_profiler.Game("Trace.Hull")) _clock.Advance(3);
                _clock.Advance(15);
            }
        }
        _profiler.Stop();
        var summary = _profiler.Overview();
        Assert.Equal(110, summary.Slow);
        Assert.Equal(110, summary.Critical);
        Assert.Equal(20, summary.Ticks.Average);
        var spikes = _profiler.RecentSpikes();
        Assert.Equal(100, spikes.Length);
        Assert.Equal(110, spikes[0].Tick);
        Assert.Equal(11, spikes[^1].Tick);
        Assert.Equal("de_test", spikes[0].Map);
        Assert.Equal(2, spikes[0].Sections[1].Calls);
        var game = _profiler.Operations(false);
        Assert.Equal("Event.RoundStart", game[0].Name);
        Assert.Equal(220, game[1].Times.Calls);
        Assert.Equal(5, game[1].Times.Average);
        _clock.Advance(1000);
        Assert.Equal(TimeSpan.FromMilliseconds(2200), _profiler.Overview().Duration);
        _profiler.ApplySettings(_config);
        _profiler.Reset();
        using (_profiler.Game("OnTick")) _clock.Advance(1);
        _profiler.Stop();
        Assert.Equal(1, _profiler.Overview().Ticks.Count);
        Assert.Equal(0, _profiler.Overview().Slow);
        Assert.Empty(_profiler.RecentSpikes());
    }

    [Fact]
    public void PercentilesUseRecentSamplesWhileLifetimePeakSurvives()
    {
        using (_profiler.Game("Test")) _clock.Advance(3000);
        for (_tick = 1; _tick <= 1024; _tick++)
            using (_profiler.Game("Test")) _clock.Advance(_tick);
        _profiler.Stop();
        var metrics = _profiler.Overview().Ticks;
        Assert.Equal(973, metrics.P95);
        Assert.Equal(3000, metrics.Peak);
        Assert.Equal(1025, metrics.Count);
    }

    [Fact]
    public async Task DatabaseResultsAreThreadSafeAndLateWritesCannotUndoReset()
    {
        await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => Task.Run(() =>
        {
            using var scope = _profiler.Database("Check");
            _clock.Advance(1);
            _profiler.Operations(true);
        })));
        Assert.Equal(100, Assert.Single(_profiler.Operations(true)).Times.Count);
        var pending = _profiler.Database("Backup");
        _profiler.Reset();
        pending.Dispose();
        Assert.Empty(_profiler.Operations(true));
        Assert.Empty(_profiler.Operations(false));
    }
}
