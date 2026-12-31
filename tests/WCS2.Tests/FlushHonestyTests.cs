using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M7: a flush must not report success over a failed/dropped
/// queued write, and LoadPlayerAsync must refuse a stale read then.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class FlushHonestyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public FlushHonestyTests() => Directory.CreateDirectory(_root);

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


}
