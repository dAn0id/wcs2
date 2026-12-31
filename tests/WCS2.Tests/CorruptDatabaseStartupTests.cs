using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit H4: a corrupt database must not prevent plugin load; it is
/// quarantined, the newest valid backup restored, else degraded mode.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class CorruptDatabaseStartupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public CorruptDatabaseStartupTests() => Directory.CreateDirectory(_root);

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
    public async Task CorruptDatabase_NoBackup_DegradesAndQuarantinesInsteadOfThrowing()
    {
        string dbPath = DbPath();
        await File.WriteAllBytesAsync(dbPath, new byte[4096]); // not SQLite at all
        await File.WriteAllTextAsync(dbPath + "-wal", "stale wal");
        var logger = new CapturingLogger();
        using var repo = new SqliteWcsRepository(dbPath, logger);

        await repo.InitializeAsync(); // must not throw

        Assert.True(repo.IsDegraded);
        Assert.True(logger.Has(LogLevel.Error, "DATABASE DEGRADED MODE"));
        // Corrupt file + sidecar quarantined, nothing silently recreated.
        Assert.False(File.Exists(dbPath));
        Assert.Single(Directory.EnumerateFiles(_root, "wcs2.sqlite.corrupt-*"),
            f => !f.EndsWith("-wal", StringComparison.Ordinal));
        // No stale sidecar is left next to the (removed) database file: SQLite
        // discards an invalid -wal during the probe, a valid one is quarantined
        // together with the main file.
        Assert.False(File.Exists(dbPath + "-wal"));
        // Persistence is off, loudly: loads throw (caller retries), saves refuse.
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.LoadPlayerAsync(123));
        Assert.False(repo.EnqueueSavePlayer(new PlayerRecord { SteamId = 123 },
            Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
        Assert.False(await repo.FlushAsync());
    }

    [Fact]
    public async Task CorruptDatabase_WithValidBackup_RestoresNewestAndKeepsQuarantine()
    {
        string dbPath = DbPath();
        const ulong sid = 76561198000000011UL;
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            Assert.True(repo.EnqueueSavePlayer(
                new PlayerRecord { SteamId = sid, Name = "BeforeCrash", CurrentRace = "undead_scourge", BankLevel = 7 },
                Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            Assert.True(await repo.FlushAsync());
            await repo.CreateBackupAsync(keep: 5);
        }
        SqliteConnection.ClearAllPools();

        // Simulate corruption of the live file (truncated copy / wrong file).
        await File.WriteAllBytesAsync(dbPath, new byte[2048]);
        var logger = new CapturingLogger();
        using var restored = new SqliteWcsRepository(dbPath, logger);
        await restored.InitializeAsync();

        Assert.False(restored.IsDegraded);
        Assert.True(logger.Has(LogLevel.Error, "Restored database from backup"));
        Assert.Single(Directory.EnumerateFiles(_root, "wcs2.sqlite.corrupt-*"));
        var data = await restored.LoadPlayerAsync(sid);
        Assert.Equal("BeforeCrash", data.Player?.Name);
        Assert.Equal(7, data.Player?.BankLevel);
    }

    [Fact]
    public async Task ZeroByteDatabase_WithBackup_RestoresInsteadOfStartingEmpty()
    {
        string dbPath = DbPath();
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            await repo.CreateBackupAsync(keep: 5);
        }
        SqliteConnection.ClearAllPools();
        await File.WriteAllBytesAsync(dbPath, Array.Empty<byte>());

        using var restored = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await restored.InitializeAsync();

        Assert.False(restored.IsDegraded);
        Assert.True(new FileInfo(dbPath).Length > 0);
        Assert.Single(Directory.EnumerateFiles(_root, "wcs2.sqlite.corrupt-*"));
    }

    [Fact]
    public async Task LockedDatabase_AtStartup_DegradesWithoutQuarantiningHealthyFile()
    {
        string dbPath = DbPath();
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
            await repo.InitializeAsync();
        SqliteConnection.ClearAllPools();

        // Another process/instance holds the database: this is transient, not
        // corruption, so the healthy file must be left exactly where it is.
        using var lockConn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await lockConn.OpenAsync();
        using (var cmd = lockConn.CreateCommand())
        {
            cmd.CommandText = "BEGIN EXCLUSIVE;";
            await cmd.ExecuteNonQueryAsync();
        }

        using var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo2.InitializeAsync();

        Assert.True(repo2.IsDegraded);
        Assert.True(File.Exists(dbPath));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.corrupt-*"));

        using var cmd2 = lockConn.CreateCommand();
        cmd2.CommandText = "ROLLBACK;";
        await cmd2.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task LegacyDatabase_MigratesWithOverflowSafeMath()
    {
        string dbPath = DbPath();
        // Pre-prestige_levels schema with an extreme prestige value that would
        // overflow prestige * cost in the old migration.
        await ExecSqlAsync(dbPath, """
            CREATE TABLE players (steamid INTEGER PRIMARY KEY, name TEXT NOT NULL DEFAULT '',
                current_race TEXT NOT NULL DEFAULT 'undead_scourge', lastconnect INTEGER NOT NULL DEFAULT 0,
                bank_level INTEGER NOT NULL DEFAULT 0, rested_xp INTEGER NOT NULL DEFAULT 0,
                menu_type TEXT NOT NULL DEFAULT 'wasd');
            CREATE TABLE races (steamid INTEGER NOT NULL, race_key TEXT NOT NULL,
                xp INTEGER NOT NULL DEFAULT 0, level INTEGER NOT NULL DEFAULT 0,
                unused INTEGER NOT NULL DEFAULT 0, prestige INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key));
            CREATE TABLE skills (steamid INTEGER NOT NULL, race_key TEXT NOT NULL,
                skill_key TEXT NOT NULL, level INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key, skill_key));
            INSERT INTO players (steamid, name) VALUES (42, 'Legacy');
            INSERT INTO races (steamid, race_key, level, prestige) VALUES (42, 'undead_scourge', 30, 2000000000);
            """);

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync(); // must not throw on overflow

        Assert.False(repo.IsDegraded);
        Assert.Equal((long)int.MaxValue, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT prestige_levels FROM races WHERE steamid = 42;")));
        Assert.Equal((long)int.MaxValue, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT total_level FROM players WHERE steamid = 42;")));
        Assert.Equal(SqliteWcsRepository.CurrentSchemaVersion.ToString(),
            await ScalarAsync(dbPath, "SELECT value FROM settings WHERE setting = 'schema_version';"));
    }

}
