using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Crash-audit strand C (DB/config startup &amp; data safety): corrupt database and
/// config handling, quarantine/restore, schema-version guard, pre-migration
/// backup, flush honesty, shutdown drain logging, value reconciliation, and
/// default-sync backups. Audit items H4, H5, H7, M6-M9, M11, M13 plus lows.
/// </summary>
public sealed class DataSafetyAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-datasafety-" + Guid.NewGuid().ToString("N"));

    public DataSafetyAuditTests() => Directory.CreateDirectory(_root);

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

    // --- H4: corrupt database must not kill startup ---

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

    // --- M9: schema version / compatibility ---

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

    [Fact]
    public async Task LegacyDatabase_MigratesWithPreMigrationBackupAndOverflowSafeMath()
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
        // H7: a snapshot was taken before migrating.
        Assert.Single(SqliteWcsRepository.ListBackupFiles(_root, "wcs2.sqlite"));
        Assert.Equal((long)int.MaxValue, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT prestige_levels FROM races WHERE steamid = 42;")));
        Assert.Equal((long)int.MaxValue, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT total_level FROM players WHERE steamid = 42;")));
        Assert.Equal(SqliteWcsRepository.CurrentSchemaVersion.ToString(),
            await ScalarAsync(dbPath, "SELECT value FROM settings WHERE setting = 'schema_version';"));
    }

    [Fact]
    public async Task HealthyCurrentDatabase_DoesNotTakePreMigrationBackup()
    {
        string dbPath = DbPath();
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
            await repo.InitializeAsync();
        SqliteConnection.ClearAllPools();

        using var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo2.InitializeAsync();

        Assert.False(repo2.IsDegraded);
        Assert.Empty(SqliteWcsRepository.ListBackupFiles(_root, "wcs2.sqlite"));
    }

    // --- H7: staged restore ---

    [Fact]
    public async Task RestoreBackup_StagesAndAppliesOnNextInitializeWithQuarantine()
    {
        string dbPath = DbPath();
        const ulong sid = 76561198000000012UL;
        string backupName;
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            Assert.True(repo.EnqueueSavePlayer(
                new PlayerRecord { SteamId = sid, Name = "Snapshot", CurrentRace = "undead_scourge" },
                Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            Assert.True(await repo.FlushAsync());
            backupName = Path.GetFileName((await repo.CreateBackupAsync(keep: 5)).Path);

            // Progress after the snapshot, plus a stale sidecar next to the live DB.
            Assert.True(repo.EnqueueSavePlayer(
                new PlayerRecord { SteamId = sid, Name = "AfterSnapshot", CurrentRace = "undead_scourge" },
                Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            Assert.True(await repo.FlushAsync());

            var staged = await repo.RestoreBackupAsync(backupName);
            Assert.True(File.Exists(staged.PendingPath));
            // Live database still serves current data until restart.
            Assert.Equal("AfterSnapshot", (await repo.LoadPlayerAsync(sid)).Player?.Name);
        }
        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(dbPath + "-wal", "stale wal from before restore");

        using var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo2.InitializeAsync();

        Assert.False(repo2.IsDegraded);
        Assert.Equal("Snapshot", (await repo2.LoadPlayerAsync(sid)).Player?.Name);
        Assert.False(File.Exists(dbPath + ".restore-pending"));
        // Previous database quarantined (not deleted), stale sidecar handled with it.
        Assert.Single(Directory.EnumerateFiles(_root, "wcs2.sqlite.pre-restore-*"),
            f => !f.EndsWith("-wal", StringComparison.Ordinal)
                 && !f.EndsWith("-shm", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoreBackup_RejectsTraversalAndCorruptCandidates()
    {
        string dbPath = DbPath();
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.RestoreBackupAsync("../wcs2.backup-20260101-000000Z.sqlite"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.RestoreBackupAsync("wcs2.sqlite"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.RestoreBackupAsync("wcs2.backup-20260101-000000Z.sqlite")); // missing

        string corrupt = Path.Combine(_root, "wcs2.backup-20260102-000000Z.sqlite");
        await File.WriteAllBytesAsync(corrupt, new byte[1024]);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.RestoreBackupAsync(Path.GetFileName(corrupt)));
        Assert.Contains("integrity check", ex.Message);
        Assert.False(File.Exists(repo.PendingRestorePath));
    }

    // --- M7/M8: flush honesty and shutdown drain ---

    [Fact]
    public async Task Flush_ReportsFalseWhenQueuedWriteFails()
    {
        string dbPath = DbPath();
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        // Break the schema under the writer so the save fails after retries.
        await ExecSqlAsync(dbPath, "DROP TABLE players;");

        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 99, Name = "Doomed", CurrentRace = "undead_scourge" },
            Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));

        Assert.False(await repo.FlushAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task LoadPlayer_RefusesStaleReadWhenFlushCannotConfirm()
    {
        string dbPath = DbPath();
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        using var lockConn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        await lockConn.OpenAsync();
        using (var cmd = lockConn.CreateCommand())
        {
            cmd.CommandText = "BEGIN EXCLUSIVE;";
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 100, Name = "Blocked", CurrentRace = "undead_scourge" },
            Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));

        // Flush times out behind the lock: the load must refuse the stale read
        // instead of hydrating outdated progress (takes the 5s flush timeout).
        await Assert.ThrowsAsync<InvalidOperationException>(() => repo.LoadPlayerAsync(100));

        using (var cmd = lockConn.CreateCommand())
        {
            cmd.CommandText = "ROLLBACK;";
            await cmd.ExecuteNonQueryAsync();
        }
        Assert.True(await repo.FlushAsync(TimeSpan.FromSeconds(15)));
    }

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

    // --- M11: value reconciliation on save/load ---

    [Fact]
    public async Task SaveAndLoad_ClampNegativeAndExplodedValues()
    {
        string dbPath = DbPath();
        const ulong sid = 76561198000000013UL;
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord
            {
                SteamId = sid, Name = "Clamp", CurrentRace = "undead_scourge",
                BankLevel = -50, RestedXp = int.MaxValue, TotalLevel = -1,
                EffectQuality = 99, KillRecapSeconds = 12345, SkillSoundVolume = 500,
            },
            new[]
            {
                new RaceRecord
                {
                    SteamId = sid, RaceKey = "undead_scourge", Xp = -10, Level = int.MaxValue,
                    Unused = -3, Prestige = -1, PrestigeLevels = int.MaxValue,
                },
            },
            new[] { new SkillRecord { SteamId = sid, RaceKey = "undead_scourge", SkillKey = "aura", Level = -2 } }));
        Assert.True(await repo.FlushAsync());

        var data = await repo.LoadPlayerAsync(sid);
        Assert.Equal(0, data.Player!.BankLevel);
        Assert.Equal(SqliteWcsRepository.MaxSaneProgressionValue, data.Player.RestedXp);
        Assert.Equal(0, data.Player.TotalLevel);
        Assert.Equal(3, data.Player.EffectQuality);
        Assert.Equal(7, data.Player.KillRecapSeconds);
        Assert.Equal(100, data.Player.SkillSoundVolume);
        var race = Assert.Single(data.Races);
        Assert.Equal(0, race.Xp);
        Assert.Equal(SqliteWcsRepository.MaxSaneProgressionValue, race.Level);
        Assert.Equal(0, race.Unused);
        Assert.Equal(0, race.Prestige);
        Assert.Empty(data.Skills); // level <= 0 rows are not persisted
    }

    [Fact]
    public async Task AdminLog_PrunesToRetentionLimit()
    {
        string dbPath = DbPath();
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance) { AdminLogKeepLimit = 5 };
        await repo.InitializeAsync();

        for (int i = 0; i < 8; i++)
            Assert.True(repo.EnqueueAdminLog(new AdminLogRecord { Action = $"act{i}", AdminName = "root" }));
        Assert.True(await repo.FlushAsync());

        var rows = await repo.GetRecentAdminLogsAsync(limit: 200);
        Assert.Equal(5, rows.Count);
        Assert.Equal("act7", rows[0].Action);
        Assert.Equal("act3", rows[^1].Action);
    }

    [Fact]
    public void FormatAdminLogLines_OutOfRangeTimestampDoesNotThrow()
    {
        var lines = SqliteWcsRepository.FormatAdminLogLines(new[]
        {
            new AdminLogRecord { TimestampUtc = long.MaxValue, Action = "x" },
            new AdminLogRecord { TimestampUtc = long.MinValue, Action = "y" },
            new AdminLogRecord { TimestampUtc = 1767225600, Action = "z" },
        });
        Assert.Contains("out of range", lines[0]);
        Assert.Contains("out of range", lines[1]);
        Assert.Contains("2026-01-01", lines[2]);
    }

    // --- H5/M6/M13: config cold start, validation, backups ---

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

    [Theory]
    [InlineData("../evil.sqlite")]
    [InlineData("/absolute/evil.sqlite")]
    [InlineData("sub/dir.sqlite")]
    [InlineData("sub\\dir.sqlite")]
    [InlineData("..")]
    [InlineData("")]
    public void DatabaseFile_PathTraversalResetsToDefault(string value)
    {
        var cfg = new WcsConfig { DatabaseFile = value };
        cfg.ValidateAndSanitize();
        Assert.Equal("wcs2.sqlite", cfg.DatabaseFile);
    }

    [Fact]
    public void DatabaseFile_PlainNameKept_AdminZeroRemoved_BackupKeepCapped()
    {
        var cfg = new WcsConfig
        {
            DatabaseFile = "my-server.sqlite3",
            AdminSteamIds = new List<ulong> { 0, 76561198000000001UL, 76561198000000001UL },
            DatabaseBackupKeep = 100000,
        };
        cfg.ValidateAndSanitize();
        Assert.Equal("my-server.sqlite3", cfg.DatabaseFile);
        Assert.Equal(new[] { 76561198000000001UL }, cfg.AdminSteamIds);
        Assert.Equal(100, cfg.DatabaseBackupKeep);
    }

    [Fact]
    public void SaveConfig_CorruptExisting_QuarantinesCopyAndPreservesValidBackup()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"), "{ broken !!!");
        File.WriteAllText(Path.Combine(dir, "wcs.json.bak"), """{"kill_xp": 55}""");

        Assert.True(new RaceRegistry(NullLogger.Instance).SaveConfig(dir, new WcsConfig { KillXp = 77 }));

        Assert.Equal("""{"kill_xp": 55}""", File.ReadAllText(Path.Combine(dir, "wcs.json.bak")));
        string quarantined = Assert.Single(Directory.EnumerateFiles(dir, "wcs.json.corrupt-*"));
        Assert.Equal("{ broken !!!", File.ReadAllText(quarantined));
        Assert.Contains("\"kill_xp\": 77", File.ReadAllText(Path.Combine(dir, "wcs.json")));
    }

    [Fact]
    public void InstallDefaultConfig_BacksUpCustomizedFileFirst()
    {
        string moduleDir = Path.Combine(_root, "module");
        string defaultsRaces = Path.Combine(moduleDir, "defaults", "configs", "races");
        string liveRaces = Path.Combine(moduleDir, "configs", "races");
        Directory.CreateDirectory(defaultsRaces);
        Directory.CreateDirectory(liveRaces);
        File.WriteAllText(Path.Combine(defaultsRaces, "test_race.json"),
            """{"key":"test_race","name":"Default","skills":[]}""");
        File.WriteAllText(Path.Combine(liveRaces, "test_race.json"),
            """{"key":"test_race","name":"Customized","skills":[]}""");

        var registry = new RaceRegistry(NullLogger.Instance);
        var diff = Assert.Single(registry.GetDefaultConfigDiffs(moduleDir));
        Assert.True(registry.InstallDefaultConfig(moduleDir, diff));

        Assert.Contains("Default", File.ReadAllText(Path.Combine(liveRaces, "test_race.json")));
        Assert.Contains("Customized", File.ReadAllText(Path.Combine(liveRaces, "test_race.json.bak")));
    }

    [Fact]
    public void OversizedConfig_ColdStart_DegradesInsteadOfReadingUnbounded()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"),
            "{\"kill_xp\": 1, \"pad\": \"" + new string('x', (int)RaceRegistry.MaxMainConfigBytes) + "\"}");

        var cfg = new RaceRegistry(NullLogger.Instance).LoadConfig(dir);

        Assert.True(cfg.LoadFailedDegraded);
    }

    [Fact]
    public void AllRacesDisabled_ColdStart_LogsLoudError()
    {
        string dir = ConfigDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(racesDir, "off.json"),
            """{"key":"off_race","name":"Off","enabled":false,"skills":[]}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        var logger = new CapturingLogger();

        var registry = new RaceRegistry(logger);
        registry.LoadAll(dir);

        Assert.Empty(registry.Races);
        Assert.Single(registry.DisabledRaces);
        Assert.True(logger.Has(LogLevel.Error, "NO ENABLED RACES LOADED"));
    }

    // --- M11: RestoreProfile caps ---

    [Fact]
    public void RestoreProfile_ReconcilesToRaceAndConfigCaps()
    {
        string dir = ConfigDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(racesDir, "capped.json"), """
            {"key":"capped","name":"Capped","max_level":10,"skills":[
              {"key":"aura","name":"Aura","max_level":4,"required_level":0},
              {"key":"bolt","name":"Bolt","max_level":6,"required_level":0}]}
            """);
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(dir);
        Assert.NotNull(registry.GetRace("capped"));

        var config = new WcsConfig
        {
            DefaultRace = "capped",
            PrestigeMax = 5,
            RestedXpPoolCap = 100,
            MasteryKillThresholds = new List<int> { 10, 20 },
            MasteryBankRewards = new List<int> { 1, 2 },
        };
        var service = new ProgressionService(null!, config, registry, null!, null!, NullLogger.Instance);
        var session = new PlayerSession { SteamId = 4242 };
        var data = new LoadedPlayerData
        {
            Player = new PlayerRecord
            {
                CurrentRace = "capped", BankLevel = -5, RestedXp = 99999,
                EffectQuality = 42, KillRecapSeconds = 999,
            },
            Races = new List<RaceRecord>
            {
                new()
                {
                    RaceKey = "capped", Xp = -1, Level = 500, Unused = -2,
                    Prestige = 99, PrestigeLevels = -1, MasteryKills = -1, MasteryTier = 99,
                },
                // Unknown race: values preserved (generic bounds only).
                new() { RaceKey = "removed_race", Level = 500, Prestige = 99 },
            },
            Skills = new List<SkillRecord>
            {
                new() { RaceKey = "capped", SkillKey = "aura", Level = 99 },
                new() { RaceKey = "capped", SkillKey = "bolt", Level = -1 },
            },
        };

        service.RestoreProfile(session, data, now: 2000);

        Assert.Equal(0, session.BankLevel);
        Assert.Equal(100, session.RestedXp);
        Assert.Equal(3, session.EffectQuality);
        Assert.Equal(7, session.KillRecapSeconds);
        var prog = session.CurrentProgress;
        Assert.Equal(10, prog.Level);
        Assert.Equal(0, prog.Xp);
        Assert.Equal(0, prog.Unused);
        Assert.Equal(5, prog.Prestige);
        Assert.Equal(0, prog.PrestigeLevels);
        Assert.Equal(0, prog.MasteryKills);
        Assert.Equal(2, prog.MasteryTier);
        Assert.Equal(4, session.GetSkillLevel("aura"));
        Assert.Equal(0, prog.Skills["bolt"]);
        var removed = session.GetOrPeekRaceProgress("removed_race");
        Assert.Equal(500, removed.Level); // race cap unknown: preserved
        Assert.Equal(5, removed.Prestige); // prestige_max is a global cap
        // Corrected values are marked for saving.
        Assert.True(session.IsDirty);
        Assert.Contains(session.ToDbRecords(dirtyRacesOnly: true).Races,
            r => r.RaceKey == "capped" && r.Level == 10);
    }

    // --- Low: corrupt weekly-active.json ---

    [Fact]
    public void CorruptWeeklyActive_QuarantinedAndFreshDrawSaved()
    {
        string bundled = FindBundledConfigDir();
        string moduleDir = Path.Combine(_root, "weekly-module");
        string configDir = Path.Combine(moduleDir, "configs");
        string dataDir = Path.Combine(moduleDir, "data");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(dataDir);
        File.Copy(Path.Combine(bundled, "weekly.json"), Path.Combine(configDir, "weekly.json"));
        var objectives = Path.Combine(bundled, "weekly-objectives.json");
        if (File.Exists(objectives))
            File.Copy(objectives, Path.Combine(configDir, "weekly-objectives.json"));
        File.WriteAllText(Path.Combine(dataDir, "weekly-active.json"), "{ corrupt draw !!!");

        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(bundled);
        var warnings = new List<string>();
        var calendar = new WeeklyCalendar(moduleDir, () => registry.Races, warnings.Add);
        calendar.Reload();

        Assert.NotNull(calendar.Current);
        Assert.Single(Directory.EnumerateFiles(dataDir, "weekly-active.json.corrupt-*"));
        Assert.Contains(warnings, w => w.Contains("quarantined", StringComparison.OrdinalIgnoreCase));
        // Fresh draw persisted in place of the corrupt file.
        Assert.True(File.Exists(Path.Combine(dataDir, "weekly-active.json")));
    }

    private static string FindBundledConfigDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "configs");
            if (File.Exists(Path.Combine(candidate, "wcs.json")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate bundled src/WCS2/configs directory.");
    }
}
