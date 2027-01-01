using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M8: shutdown drain must log dropped work instead of
/// discarding it silently, and must not checkpoint beside a live writer.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class ShutdownDrainTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public ShutdownDrainTests() => Directory.CreateDirectory(_root);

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

    private string DbPath(string name = "wcs2.sqlite") => Path.Combine(_root, name);

    [Fact]
    public async Task Dispose_LogsDroppedWorkWhenWriterCannotDrain()
    {
        string dbPath = DbPath();
        var logger = new CapturingLogger();
        var repo = new SqliteWcsRepository(dbPath, logger)
        {
            WriterDrainTimeout = TimeSpan.FromMilliseconds(300),
            WriterCancelTimeout = TimeSpan.FromMilliseconds(300),
        };
        await repo.InitializeAsync();

        using var lockConn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await lockConn.OpenAsync();
        using (var cmd = lockConn.CreateCommand())
        {
            cmd.CommandText = "BEGIN EXCLUSIVE;";
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 101, Name = "Stuck", CurrentRace = "undead_scourge" },
            Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));

        repo.Dispose();

        Assert.True(logger.Has(LogLevel.Error, "did not drain"));
        Assert.True(logger.Has(LogLevel.Error, "NOT be persisted"));
        using var cmd2 = lockConn.CreateCommand();
        cmd2.CommandText = "ROLLBACK;";
        await cmd2.ExecuteNonQueryAsync();
    }


}
