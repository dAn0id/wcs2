using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit H7: backup before migration/update and a staged
/// wcs_db_restore that quarantines the current database on next load.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class DatabaseBackupRestoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public DatabaseBackupRestoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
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
    public async Task LegacyDatabase_MigratesWithPreMigrationBackup()
    {
        string dbPath = DbPath();
        // Pre-prestige_levels schema: migrating it must snapshot first.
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
            INSERT INTO races (steamid, race_key, level, prestige) VALUES (42, 'undead_scourge', 30, 2);
            """);

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        Assert.False(repo.IsDegraded);
        // H7: a snapshot was taken before migrating.
        Assert.Single(SqliteWcsRepository.ListBackupFiles(_root, "wcs2.sqlite"));
        Assert.Equal(64L, Convert.ToInt64(await ScalarAsync(dbPath,
            "SELECT prestige_levels FROM races WHERE steamid = 42;")));
        Assert.Equal(94L, Convert.ToInt64(await ScalarAsync(dbPath,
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


}
