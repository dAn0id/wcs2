using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

// WCS-27: wcs_db_backup online snapshot naming, rotation and roundtrip.
public sealed class DbBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-bak-" + Guid.NewGuid().ToString("N"));

    public DbBackupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Fact]
    public void BuildBackupFileName_UsesUtcTimestampNextToDatabaseName()
    {
        var when = new DateTimeOffset(2026, 12, 18, 23, 37, 0, TimeSpan.FromHours(1));
        Assert.Equal(
            "wcs2.backup-20261218-223700Z.sqlite",
            SqliteWcsRepository.BuildBackupFileName("wcs2.sqlite", when));
    }

    [Fact]
    public void SelectBackupsToPrune_KeepsNewestAndIgnoresForeignFiles()
    {
        string[] files =
        {
            "/data/wcs2.sqlite",
            "/data/wcs2.sqlite-wal",
            "/data/wcs2.backup-20261216-100000Z.sqlite",
            "/data/wcs2.backup-20261217-100000Z.sqlite",
            "/data/wcs2.backup-20261218-100000Z.sqlite",
            "/data/wcs2.backup-20261218-100000Z-2.sqlite",
            "/data/other.backup-20261215-100000Z.sqlite",
            "/data/wcs2.backup-manual.sqlite",
            "/data/notes.txt",
        };

        var prune = SqliteWcsRepository.SelectBackupsToPrune(files, "wcs2.sqlite", keep: 2);

        Assert.Equal(
            new[]
            {
                "/data/wcs2.backup-20261216-100000Z.sqlite",
                "/data/wcs2.backup-20261217-100000Z.sqlite",
            },
            prune);
    }

    [Fact]
    public void SelectBackupsToPrune_KeepIsFlooredAtOne()
    {
        string[] files =
        {
            "/data/wcs2.backup-20261217-100000Z.sqlite",
            "/data/wcs2.backup-20261218-100000Z.sqlite",
        };

        var prune = SqliteWcsRepository.SelectBackupsToPrune(files, "wcs2.sqlite", keep: 0);

        Assert.Equal(new[] { "/data/wcs2.backup-20261217-100000Z.sqlite" }, prune);
    }

    [Fact]
    public void WcsConfig_DatabaseBackupKeepDefaultsAndSanitizes()
    {
        var config = new WcsConfig();
        Assert.Equal(28, config.DatabaseBackupKeep);
        Assert.Equal(6, config.DatabaseBackupIntervalHours);
        config.DatabaseBackupIntervalHours = 200;
        config.ValidateAndSanitize();
        Assert.Equal(168, config.DatabaseBackupIntervalHours);

        config.DatabaseBackupKeep = 0;
        config.ValidateAndSanitize();
        Assert.Equal(1, config.DatabaseBackupKeep);
    }

    [Fact]
    public async Task CreateBackupAsync_RoundTripsAndRotates()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        // A foreign file rotation must never touch.
        string foreign = Path.Combine(_root, "keep-me.txt");
        await File.WriteAllTextAsync(foreign, "not a backup");
        // Two pre-existing snapshots; with keep=2 the oldest must be pruned.
        string old1 = Path.Combine(_root, "wcs2.backup-20200101-000000Z.sqlite");
        string old2 = Path.Combine(_root, "wcs2.backup-20200102-000000Z.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        await File.WriteAllTextAsync(old1, "old");
        await File.WriteAllTextAsync(old2, "old");

        const ulong sid = 76561198000000001UL;
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = sid, Name = "BackupTester", CurrentRace = "undead_scourge", BankLevel = 7, TotalLevel = 12 },
            new[]
            {
                new RaceRecord { SteamId = sid, RaceKey = "undead_scourge", Xp = 45, Level = 12, Unused = 2, Prestige = 1, MasteryKills = 120, MasteryTier = 1 }
            },
            new[]
            {
                new SkillRecord { SteamId = sid, RaceKey = "undead_scourge", SkillKey = "vampiric_aura", Level = 6 },
                new SkillRecord { SteamId = sid, RaceKey = "undead_scourge", SkillKey = "unholy_aura", Level = 4 }
            }));

        var result = await repo.CreateBackupAsync(keep: 2);

        Assert.True(File.Exists(result.Path));
        Assert.True(result.SizeBytes > 0);
        Assert.Equal(1, result.PrunedCount);
        Assert.False(File.Exists(old1));
        Assert.True(File.Exists(old2));
        Assert.True(File.Exists(foreign));

        // WCS-93: Mutate the live source DB after backup to prove the snapshot is isolated and immutable.
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = sid, Name = "MutatedAfterBackup", CurrentRace = "orcish_horde", BankLevel = 99, TotalLevel = 40 },
            new[]
            {
                new RaceRecord { SteamId = sid, RaceKey = "undead_scourge", Xp = 999, Level = 40, Unused = 0, Prestige = 3, MasteryKills = 500, MasteryTier = 2 }
            },
            new[]
            {
                new SkillRecord { SteamId = sid, RaceKey = "undead_scourge", SkillKey = "vampiric_aura", Level = 8 }
            }));
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 76561198000000002UL, Name = "PostBackupPlayer", CurrentRace = "human_alliance" },
            Array.Empty<RaceRecord>(),
            Array.Empty<SkillRecord>()));
        await repo.FlushAsync();

        // Open the snapshot independently (read-only) and verify integrity + player/race/skill rows + isolation.
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = result.Path,
            Mode = SqliteOpenMode.ReadOnly,
        };
        using var conn = new SqliteConnection(builder.ToString());
        await conn.OpenAsync();

        using (var quickCheck = conn.CreateCommand())
        {
            quickCheck.CommandText = "PRAGMA quick_check;";
            Assert.Equal("ok", Convert.ToString(await quickCheck.ExecuteScalarAsync()));
        }

        using (var playerCmd = conn.CreateCommand())
        {
            playerCmd.CommandText = "SELECT name, current_race, bank_level, total_level FROM players WHERE steamid = @sid;";
            playerCmd.Parameters.AddWithValue("@sid", (long)sid);
            using var reader = await playerCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("BackupTester", reader.GetString(0));
            Assert.Equal("undead_scourge", reader.GetString(1));
            Assert.Equal(7, reader.GetInt32(2));
            Assert.Equal(12, reader.GetInt32(3));
        }

        using (var raceCmd = conn.CreateCommand())
        {
            raceCmd.CommandText = "SELECT xp, level, unused, prestige, mastery_kills, mastery_tier FROM races WHERE steamid = @sid AND race_key = 'undead_scourge';";
            raceCmd.Parameters.AddWithValue("@sid", (long)sid);
            using var reader = await raceCmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(45, reader.GetInt32(0));
            Assert.Equal(12, reader.GetInt32(1));
            Assert.Equal(2, reader.GetInt32(2));
            Assert.Equal(1, reader.GetInt32(3));
            Assert.Equal(120, reader.GetInt32(4));
            Assert.Equal(1, reader.GetInt32(5));
        }

        using (var skillCmd = conn.CreateCommand())
        {
            skillCmd.CommandText = "SELECT skill_key, level FROM skills WHERE steamid = @sid AND race_key = 'undead_scourge' ORDER BY skill_key;";
            skillCmd.Parameters.AddWithValue("@sid", (long)sid);
            var skills = new Dictionary<string, int>(StringComparer.Ordinal);
            using var reader = await skillCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                skills[reader.GetString(0)] = reader.GetInt32(1);
            Assert.Equal(2, skills.Count);
            Assert.Equal(4, skills["unholy_aura"]);
            Assert.Equal(6, skills["vampiric_aura"]);
        }

        using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM players;";
            Assert.Equal(1L, Convert.ToInt64(await countCmd.ExecuteScalarAsync()));
        }
    }

    // WCS-45: menu and console triggers may fire at the same time; backups
    // must serialize instead of racing the same-second file name / rotation.
    [Fact]
    public async Task CreateBackupAsync_ConcurrentCallsSerializeToDistinctSnapshots()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        var results = await Task.WhenAll(
            repo.CreateBackupAsync(keep: 5),
            repo.CreateBackupAsync(keep: 5),
            repo.CreateBackupAsync(keep: 5));

        Assert.Equal(3, results.Select(r => r.Path).Distinct().Count());
        Assert.All(results, r =>
        {
            Assert.True(File.Exists(r.Path));
            Assert.True(r.SizeBytes > 0);
        });
    }

    // WCS-114: when queued writes cannot be flushed (blocked writer), the backup
    // must fail explicitly - no new snapshot, no rotation of older backups -
    // instead of reporting success for an incomplete snapshot.
    [Fact]
    public async Task CreateBackupAsync_BlockedWriterFailsWithoutSnapshotOrRotation()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        string old1 = Path.Combine(_root, "wcs2.backup-20200101-000000Z.sqlite");
        string old2 = Path.Combine(_root, "wcs2.backup-20200102-000000Z.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        await File.WriteAllTextAsync(old1, "old");
        await File.WriteAllTextAsync(old2, "old");

        Assert.True(await repo.FlushAsync());

        // Hold an exclusive lock so the background writer cannot persist the
        // queued save; the flush then cannot be confirmed.
        using var lockConn = new SqliteConnection($"Data Source={dbPath}");
        await lockConn.OpenAsync();
        using (var lockCmd = lockConn.CreateCommand())
        {
            lockCmd.CommandText = "BEGIN EXCLUSIVE;";
            await lockCmd.ExecuteNonQueryAsync();
        }

        const ulong sid = 76561198000000003UL;
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = sid, Name = "BlockedWriter", CurrentRace = "undead_scourge" },
            Array.Empty<RaceRecord>(),
            Array.Empty<SkillRecord>()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => repo.CreateBackupAsync(keep: 1, flushTimeout: TimeSpan.FromMilliseconds(300)));
        Assert.Contains("incomplete", ex.Message);
        // No rotation: both older snapshots survive, and no new snapshot appeared.
        Assert.True(File.Exists(old1));
        Assert.True(File.Exists(old2));
        Assert.Equal(2, Directory.EnumerateFiles(_root, "wcs2.backup-*.sqlite").Count());

        // Release the lock: the queued save drains and a backup succeeds again.
        using (var unlockCmd = lockConn.CreateCommand())
        {
            unlockCmd.CommandText = "ROLLBACK;";
            await unlockCmd.ExecuteNonQueryAsync();
        }
        Assert.True(await repo.FlushAsync());
        var result = await repo.CreateBackupAsync(keep: 5);
        Assert.True(File.Exists(result.Path));
        Assert.True(result.SizeBytes > 0);
    }

    private string Database => Path.Combine(_root, "wcs2.sqlite");
    private SqliteWcsRepository Open(bool cold = true) => new(Database, NullLogger.Instance)
        { BackupKeep = 1, ApplyPendingRestore = cold };

    private static void Save(SqliteWcsRepository repo, int level)
        => Assert.True(repo.EnqueueSavePlayer(new PlayerRecord
            { SteamId = 101, Name = "test", CurrentRace = "human_alliance", BankLevel = level }, [], []));

    private static void Execute(string path, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={path};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task KeepOneAlwaysRetainsPublishedFileAndPrunesLegacySuffixes()
    {
        using var db = Open();
        await db.InitializeAsync();
        string[] names = ["-2-3", "-10", "", "-2"];
        var files = names.Select(n => $"wcs2.backup-20200101-000000Z{n}.sqlite").ToArray();
        Assert.Equal(new[] { files[2], files[3], files[0] },
            SqliteWcsRepository.SelectBackupsToPrune(files, "wcs2.sqlite", 1));
        foreach (var file in files) File.WriteAllText(Path.Combine(_root, file), "old");
        for (int i = 0; i < 12; i++)
        {
            var result = await db.CreateBackupAsync(1);
            Assert.Equal(Path.GetFileName(result.Path), Assert.Single(db.ListBackups()));
        }
    }

    [Fact]
    public async Task AbortedWriteBlocksBackupAndReconnectUntilPersisted()
    {
        using var db = Open();
        await db.InitializeAsync();
        Save(db, 10);
        var original = await db.CreateBackupAsync(1);
        Execute(Database, "CREATE TRIGGER deny_update BEFORE UPDATE ON players BEGIN SELECT RAISE(ABORT,'test'); END;");
        db.OnSaveFailed += (_, _, _) => { };
        Save(db, 11);
        Assert.False(await db.FlushAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CreateBackupAsync(1));
        Assert.True(File.Exists(original.Path));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.LoadPlayerAsync(101));
        await db.LoadPlayerAsync(102);
        Execute(Database, "DROP TRIGGER deny_update;");
        Save(db, 11);
        Assert.True(await db.FlushAsync());
        await db.CreateBackupAsync(1);
        Assert.Equal(11, (await db.LoadPlayerAsync(101)).Player!.BankLevel);
    }

    [Fact]
    public async Task RestoreWithKeepOneSurvivesRotationAndHotReloadAndPreservesLatestProgress()
    {
        using (var db = Open())
        {
            await db.InitializeAsync();
            Save(db, 12);
            var original = await db.CreateBackupAsync(1);
            await db.VerifyBackupAsync(Path.GetFileName(original.Path), true);
            Save(db, 13);
            await db.CreateBackupAsync(1);
            Assert.False(File.Exists(original.Path));
        }
        using (var hot = Open(false))
        {
            await hot.InitializeAsync();
            Assert.True(hot.RestorePending);
            Assert.Equal(13, (await hot.LoadPlayerAsync(101)).Player!.BankLevel);
            Save(hot, 14);
            Assert.True(await hot.FlushAsync());
        }
        using var restored = Open();
        await restored.InitializeAsync();
        Assert.False(restored.IsDegraded, restored.DegradedReason);
        Assert.False(restored.RestorePending);
        Assert.Equal(12, (await restored.LoadPlayerAsync(101)).Player!.BankLevel);
        using var safety = new SqliteWcsRepository(Path.Combine(_root, Assert.Single(restored.ListBackups())), NullLogger.Instance);
        await safety.InitializeAsync();
        Assert.Equal(14, (await safety.LoadPlayerAsync(101)).Player!.BankLevel);
    }

    [Fact]
    public async Task InvalidRestoreDoesNotOverwriteLiveDatabase()
    {
        using (var db = Open())
        {
            await db.InitializeAsync();
            Save(db, 42);
            string file = Path.GetFileName((await db.CreateBackupAsync(1)).Path);
            await Assert.ThrowsAsync<InvalidDataException>(() => db.VerifyBackupAsync("../" + file, true));
            await db.VerifyBackupAsync(file, true);
            File.WriteAllText(Database + ".restore-pending", "corrupt");
        }
        using (var broken = Open())
        {
            await broken.InitializeAsync();
            Assert.True(broken.IsDegraded);
            await broken.CancelRestoreAsync();
        }
        using var reopened = Open();
        await reopened.InitializeAsync();
        Assert.Equal(42, (await reopened.LoadPlayerAsync(101)).Player!.BankLevel);
    }

    [Fact]
    public async Task MigrationPreservesUnmodifiedSchemaAndRefusesFutureBackup()
    {
        using (var db = Open()) await db.InitializeAsync();
        Execute(Database, "UPDATE settings SET value='1' WHERE setting='schema_version';");
        using var migrated = Open();
        await migrated.InitializeAsync();
        Assert.False(migrated.IsDegraded, migrated.DegradedReason);
        var name = Assert.Single(migrated.ListBackups());
        string file = Path.Combine(_root, name);
        Execute(file, "UPDATE settings SET value='999' WHERE setting='schema_version' AND value='1';");
        await Assert.ThrowsAsync<InvalidDataException>(() => migrated.VerifyBackupAsync(name, true));
        Assert.False(migrated.RestorePending);
    }

    [Fact]
    public async Task MissingDatabaseWithSnapshotsDoesNotSilentlyStartFresh()
    {
        using (var db = Open())
        {
            await db.InitializeAsync();
            await db.CreateBackupAsync(1);
        }
        File.Delete(Database);
        using var reopened = Open();
        await reopened.InitializeAsync();
        Assert.True(reopened.IsDegraded);
        Assert.False(File.Exists(Database));
    }

    [Fact]
    public async Task ScheduleHonorsDisabledIntervalAndSurvivesRestart()
    {
        using (var first = Open())
        {
            await first.InitializeAsync();
            await first.BackupIfDueAsync(28, 0, DateTime.UtcNow);
            Assert.Empty(first.ListBackups());
            await first.BackupIfDueAsync(28, 6, DateTime.UtcNow);
            Assert.Single(first.ListBackups());
        }
        using var db = Open();
        await db.InitializeAsync();
        var last = File.GetLastWriteTimeUtc(Path.Combine(_root, Assert.Single(db.ListBackups())));
        await db.BackupIfDueAsync(28, 6, last.AddHours(5));
        Assert.Single(db.ListBackups());
        await db.BackupIfDueAsync(28, 6, last.AddHours(6));
        Assert.Equal(2, db.ListBackups().Count);
    }

    [Fact]
    public async Task FailedSchemaMigrationRollsBackAllChanges()
    {
        using (var initial = Open()) await initial.InitializeAsync();
        Execute(Database, """
            UPDATE settings SET value='1' WHERE setting='schema_version';
            ALTER TABLE players DROP COLUMN hud_preference;
            CREATE TRIGGER reject_version BEFORE UPDATE ON settings BEGIN SELECT RAISE(ABORT,'test'); END;
            """);
        using var db = Open();
        await db.InitializeAsync();
        Assert.True(db.IsDegraded);
        Assert.Single(db.ListBackups());
        using var conn = new SqliteConnection($"Data Source={Database};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM pragma_table_info('players') WHERE name='hud_preference';";
        Assert.Equal(0L, cmd.ExecuteScalar());
    }
}
