using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit H5: corrupt/missing wcs.json at cold start must not silently
/// fall back to the default database; restore .bak or degrade.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class CorruptConfigColdStartTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public CorruptConfigColdStartTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
        public bool Has(LogLevel level, string fragment)
            => Entries.Any(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));
    }

    private string ConfigDir()
    {
        string dir = Path.Combine(_root, "configs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void CorruptConfig_ColdStart_RestoresValidBackupAndQuarantines()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"), "{ broken !!!");
        File.WriteAllText(Path.Combine(dir, "wcs.json.bak"),
            """{"kill_xp": 42, "database_file": "custom.sqlite", "telemetry_enabled": true}""");
        var logger = new CapturingLogger();

        var cfg = new RaceRegistry(logger).LoadConfig(dir);

        Assert.False(cfg.LoadFailedDegraded);
        Assert.Equal(42, cfg.KillXp);
        Assert.Equal("custom.sqlite", cfg.DatabaseFile);
        // Live file restored from backup, corrupt copy quarantined.
        Assert.Contains("custom.sqlite", File.ReadAllText(Path.Combine(dir, "wcs.json")));
        Assert.Single(Directory.EnumerateFiles(dir, "wcs.json.corrupt-*"));
    }


    [Fact]
    public void CorruptConfig_ColdStartWithoutBackup_DegradesInsteadOfDefaultDatabase()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"),
            """{"database_file": "custom.sqlite", "kill_xp": }""");
        var logger = new CapturingLogger();

        var cfg = new RaceRegistry(logger).LoadConfig(dir);

        Assert.True(cfg.LoadFailedDegraded);
        Assert.False(cfg.TelemetryEnabled);
        Assert.True(logger.Has(LogLevel.Error, "Refusing to silently use defaults"));
        Assert.Single(Directory.EnumerateFiles(dir, "wcs.json.corrupt-*"));
        Assert.False(File.Exists(Path.Combine(dir, "wcs.json")));
    }


    [Fact]
    public void MissingConfig_ColdStart_DegradesOrRestoresBackup()
    {
        string dir = ConfigDir();
        var cfg = new RaceRegistry(NullLogger.Instance).LoadConfig(dir);
        Assert.True(cfg.LoadFailedDegraded);
        Assert.False(cfg.TelemetryEnabled);

        string dir2 = ConfigDir();
        File.WriteAllText(Path.Combine(dir2, "wcs.json.bak"), """{"kill_xp": 33}""");
        var restored = new RaceRegistry(NullLogger.Instance).LoadConfig(dir2);
        Assert.False(restored.LoadFailedDegraded);
        Assert.Equal(33, restored.KillXp);
        Assert.True(File.Exists(Path.Combine(dir2, "wcs.json")));
    }


    [Fact]
    public void CorruptConfig_ReloadKeepsPreviousAndLeavesFileAlone()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"), "{ broken");
        var fallback = new WcsConfig { KillXp = 37 };

        var cfg = new RaceRegistry(NullLogger.Instance).LoadConfig(dir, fallback);

        Assert.Same(fallback, cfg);
        Assert.True(File.Exists(Path.Combine(dir, "wcs.json")));
        Assert.Empty(Directory.EnumerateFiles(dir, "wcs.json.corrupt-*"));
    }


}
