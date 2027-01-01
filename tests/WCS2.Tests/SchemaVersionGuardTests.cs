using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M9: schema version is read before migrating; newer/foreign
/// databases degrade untouched and are never stamped down.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class SchemaVersionGuardTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public SchemaVersionGuardTests() => Directory.CreateDirectory(_root);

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

    private static async Task ExecSqlAsync(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    [Fact]
    public async Task NewerSchemaVersion_RefusesDowngradeAndLeavesFileUntouched()
    {
        string dbPath = DbPath();
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
            await repo.InitializeAsync();
        SqliteConnection.ClearAllPools();
        await ExecSqlAsync(dbPath, "UPDATE settings SET value = '99' WHERE setting = 'schema_version';");

        var logger = new CapturingLogger();
        using var repo2 = new SqliteWcsRepository(dbPath, logger);
        await repo2.InitializeAsync();

        Assert.True(repo2.IsDegraded);
        Assert.Contains("99", repo2.DegradedReason);
        // Not stamped down, not quarantined: the newer data stays exactly as-is.
        Assert.Equal("99", await ScalarAsync(dbPath,
            "SELECT value FROM settings WHERE setting = 'schema_version';"));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.corrupt-*"));
    }


    [Fact]
    public async Task ForeignSqliteFile_IsNotMigrated()
    {
        string dbPath = DbPath();
        await ExecSqlAsync(dbPath, "CREATE TABLE other_app (id INTEGER PRIMARY KEY, payload TEXT);");

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        Assert.True(repo.IsDegraded);
        Assert.Contains("foreign", repo.DegradedReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='players';")));
    }


}
