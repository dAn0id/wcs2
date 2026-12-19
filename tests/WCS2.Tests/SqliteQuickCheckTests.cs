using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-51: <see cref="SqliteWcsRepository.CheckIntegrityAsync"/> against temporary
/// SQLite files, plus the startup behavior of <c>InitializeAsync</c> (healthy database
/// logs no warning/error).
/// </summary>
public sealed class SqliteQuickCheckTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-quickcheck-" + Guid.NewGuid().ToString("N"));

    public SqliteQuickCheckTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    [Fact]
    public async Task CheckIntegrityAsync_HealthyDatabase_ReturnsOk()
    {
        string dbPath = Path.Combine(_root, "healthy.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        string result = await repo.CheckIntegrityAsync();

        Assert.Equal("ok", result, ignoreCase: true);
    }

    [Fact]
    public async Task InitializeAsync_HealthyDatabase_LogsNoWarningOrError()
    {
        string dbPath = Path.Combine(_root, "healthy-log.sqlite");
        var logger = new CapturingLogger();
        using var repo = new SqliteWcsRepository(dbPath, logger);

        await repo.InitializeAsync();

        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains(logger.Entries,
            e => e.Level == LogLevel.Information && e.Message.Contains("quick_check: ok"));
    }

    [Fact]
    public async Task CheckIntegrityAsync_CorruptFile_DoesNotReportOk()
    {
        string dbPath = Path.Combine(_root, "corrupt.sqlite");
        // Not a SQLite file at all: quick_check must surface this instead of "ok".
        await File.WriteAllBytesAsync(dbPath, new byte[4096]);
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);

        string? result = null;
        Exception? error = null;
        try
        {
            result = await repo.CheckIntegrityAsync();
        }
        catch (Exception ex)
        {
            error = ex;
        }

        Assert.True(error != null || !string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase),
            $"Corrupt file must not pass quick_check, got result '{result}' without an exception.");
    }
}
