using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

public sealed class PerformanceProfilerTests
{
    internal sealed class Clock : TimeProvider
    {
        private long _time;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Interlocked.Read(ref _time);
        public void Advance(int ms) => Interlocked.Add(ref _time, ms);
    }

    private readonly Clock _clock = new();
    private readonly CapturingHttpLogger _log = new();
    private int _tick = 100;
    private readonly PerformanceProfiler _profiler;

    public PerformanceProfilerTests()
    {
        _profiler = new PerformanceProfiler(() => _tick, _clock);
        _profiler.Configure(new WcsConfig { PerformanceProfilerEnabled = true }, _log);
    }

    [Fact]
    public void DefaultsAndDisabledPathDoNotAccessEngineOrAllocatePerCall()
    {
        var config = new WcsConfig();
        Assert.False(config.PerformanceProfilerEnabled);
        Assert.Equal(5, config.PerformanceProfilerThresholdMs);
        Assert.Equal(10, config.PerformanceProfilerCooldownSeconds);
        var profiler = new PerformanceProfiler(() => throw new InvalidOperationException(), _clock);
        profiler.Configure(config, _log);
        profiler.Game("Tick").Dispose();
        profiler.Database("Backup").Dispose();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            using var game = profiler.Game("Tick");
            using var db = profiler.Database("Backup");
            _clock.Advance(100);
        }
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void JsonSettingsAndValidation()
    {
        var config = JsonSerializer.Deserialize<WcsConfig>("""
            {"performance_profiler_enabled":true,"performance_profiler_threshold_ms":1.5,"performance_profiler_cooldown_seconds":2}
            """)!;
        config.ValidateAndSanitize();
        Assert.True(config.PerformanceProfilerEnabled);
        Assert.Equal(1.5, config.PerformanceProfilerThresholdMs);
        Assert.Equal(2, config.PerformanceProfilerCooldownSeconds);
        config.PerformanceProfilerThresholdMs = double.NaN;
        config.PerformanceProfilerCooldownSeconds = 0;
        var warnings = new List<string>();
        config.ValidateAndSanitize(onWarning: (key, _) => warnings.Add(key));
        Assert.Contains("performance_profiler_threshold_ms", warnings);
        Assert.Contains("performance_profiler_cooldown_seconds", warnings);
        Assert.Equal(5, config.PerformanceProfilerThresholdMs);
        Assert.Equal(10, config.PerformanceProfilerCooldownSeconds);
    }

    private void NextTick()
    {
        _tick++;
        _profiler.Game("OnTick").Dispose();
    }

    [Fact]
    public void ManySmallCallsReportPreviousTickWithInclusiveBreakdownWithoutDoubleCounting()
    {
        using (_profiler.Game("Teleport"))
        {
            using (_profiler.Game("Trace.Hull")) _clock.Advance(1);
            using (_profiler.Game("Trace.Hull")) _clock.Advance(2);
        }
        NextTick();
        Assert.Empty(_log.Entries);
        using (_profiler.Game("Teleport"))
        {
            using (_profiler.Game("Trace.Hull")) _clock.Advance(2);
            using (_profiler.Game("Trace.Hull")) _clock.Advance(1);
        }
        using (_profiler.Game("Primitive", "health")) _clock.Advance(2);
        NextTick();
        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("game tick=101 measured=5.00ms", entry.Message);
        Assert.Contains("Primitive.health=2.00ms", entry.Message);
        Assert.Contains("Trace.Hull=3.00ms/2x/max=2.00ms", entry.Message);
    }

    [Fact]
    public void CooldownIsIndependentForGameAndEachDatabaseOperation()
    {
        for (int i = 0; i < 3; i++)
        {
            if (i == 2) _clock.Advance(10000);
            using (_profiler.Game("HUD")) _clock.Advance(10);
            NextTick();
            using (_profiler.Database("Save")) _clock.Advance(10);
            using (_profiler.Database("Backup")) _clock.Advance(12);
        }
        Assert.Equal(6, _log.Entries.Count);
        Assert.Equal(3, _log.Entries.Count(e => e.Message.Contains("suppressed=1")));
    }

    [Fact]
    public void ReloadAndUnloadDiscardOutstandingScopes()
    {
        var pending = _profiler.Database("Save");
        using (_profiler.Game("Event")) _clock.Advance(12);
        _profiler.Configure(new WcsConfig(), _log);
        pending.Dispose();
        NextTick();
        _profiler.Configure(new WcsConfig { PerformanceProfilerEnabled = true }, _log);
        using (_profiler.Game("HUD")) _clock.Advance(12);
        NextTick();
        _profiler.Stop();
        using (_profiler.Database("Backup")) _clock.Advance(12);
        Assert.Contains("HUD", Assert.Single(_log.Entries).Message);
    }

    [Fact]
    public async Task ParallelDatabaseScopesNeverReadGameTick()
    {
        var profiler = new PerformanceProfiler(() => throw new InvalidOperationException(), _clock);
        profiler.Configure(new WcsConfig { PerformanceProfilerEnabled = true }, _log);
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() =>
        {
            using var timing = profiler.Database("Save");
            _clock.Advance(6);
        })));
        Assert.Contains("sqlite operation=Save", Assert.Single(_log.Entries).Message);
    }

    [Fact]
    public async Task RealBackupIsProfiledWithoutEngineAccess()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var profiler = new PerformanceProfiler(() => throw new InvalidOperationException());
            profiler.Configure(new WcsConfig { PerformanceProfilerEnabled = true, PerformanceProfilerThresholdMs = 0.1 }, _log);
            using var db = new SqliteWcsRepository(Path.Combine(folder.FullName, "test.sqlite"), _log) { Profiler = profiler };
            await db.InitializeAsync();
            var backup = await db.CreateBackupAsync(2);
            Assert.True(File.Exists(backup.Path));
            Assert.True(_log.Contains("[Perf] sqlite operation=Backup"));
        }
        finally { folder.Delete(true); }
    }
}
