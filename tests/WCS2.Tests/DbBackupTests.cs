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
        Assert.Equal(5, config.DatabaseBackupKeep);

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
        await File.WriteAllTextAsync(old1, "old");
        await File.WriteAllTextAsync(old2, "old");

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 76561198000000001UL, Name = "BackupTester", CurrentRace = "undead_scourge" },
            Array.Empty<RaceRecord>(),
            Array.Empty<SkillRecord>()));

        var result = await repo.CreateBackupAsync(keep: 2);

        Assert.True(File.Exists(result.Path));
        Assert.True(result.SizeBytes > 0);
        Assert.Equal(1, result.PrunedCount);
        Assert.False(File.Exists(old1));
        Assert.True(File.Exists(old2));
        Assert.True(File.Exists(foreign));

        // The snapshot is a standalone database containing the saved player.
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = result.Path,
            Mode = SqliteOpenMode.ReadOnly,
        };
        using var conn = new SqliteConnection(builder.ToString());
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM players WHERE steamid = 76561198000000001;";
        Assert.Equal("BackupTester", await cmd.ExecuteScalarAsync());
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
}
