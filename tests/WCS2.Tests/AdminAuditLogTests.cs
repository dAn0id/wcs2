using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-29: Unit tests for admin_log SQLite table (idempotent migration, single-writer insert,
/// newest-first query with limit clamping, and console line formatting).
/// </summary>
public sealed class AdminAuditLogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-audit-" + Guid.NewGuid().ToString("N"));

    public AdminAuditLogTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Theory]
    [InlineData("", 20)]
    [InlineData(null, 20)]
    [InlineData("50", 50)]
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("9999", 200)]
    [InlineData("notanumber", 20)]
    public void ParseAdminLogLimit_ClampsAndDefaults(string? raw, int expected)
    {
        Assert.Equal(expected, SqliteWcsRepository.ParseAdminLogLimit(raw, defaultLimit: 20));
    }

    [Theory]
    [InlineData(null, null, null, 20)]
    [InlineData("25", null, null, 25)]
    [InlineData("-5", null, null, 1)]
    [InlineData(" set_level ", null, "set_level", 20)]
    [InlineData("reload", "5", "reload", 5)]
    [InlineData("reload", "invalid", "reload", 20)]
    [InlineData("reload", "500", "reload", 200)]
    public void ParseArgs(string? first, string? second, string? action, int count)
    {
        Assert.Equal((action, count), SqliteWcsRepository.ParseAdminLogArgs(first, second));
    }

    [Fact]
    public void FormatAdminLogLines_FormatsConsoleAndPlayerEntries()
    {
        var rows = new[]
        {
            new AdminLogRecord
            {
                Id = 2,
                TimestampUtc = 1766102400, // 2025-12-19 00:00:00Z
                AdminSteamId = 76561198000000001UL,
                AdminName = "AdminA",
                Action = "give_xp",
                TargetSteamId = 76561198000000002UL,
                Details = "+100 XP to PlayerB"
            },
            new AdminLogRecord
            {
                Id = 1,
                TimestampUtc = 1766102300,
                AdminSteamId = 0UL,
                AdminName = "CONSOLE",
                Action = "reload",
                TargetSteamId = 0UL,
                Details = "wcs_reload"
            }
        };

        List<string> lines = SqliteWcsRepository.FormatAdminLogLines(rows);
        Assert.Equal(2, lines.Count);
        Assert.Contains("[AdminA (76561198000000001)] give_xp target=76561198000000002 | +100 XP to PlayerB", lines[0]);
        Assert.Contains("[CONSOLE] reload | wcs_reload", lines[1]);
    }

    [Fact]
    public async Task EnqueueAdminLog_PersistsNewestFirstAndRespectsLimit()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        await repo.InitializeAsync(); // idempotent

        for (int i = 1; i <= 5; i++)
        {
            Assert.True(repo.EnqueueAdminLog(new AdminLogRecord
            {
                TimestampUtc = 1766100000 + i,
                AdminSteamId = i == 1 ? 0UL : 76561198000000001UL,
                AdminName = i == 1 ? "CONSOLE" : "AdminA",
                Action = $"act_{i}",
                TargetSteamId = 0UL,
                Details = $"detail {i}"
            }));
        }

        await repo.FlushAsync();

        var top3 = await repo.GetRecentAdminLogsAsync(limit: 3);
        Assert.Equal(3, top3.Count);
        Assert.Equal("act_5", top3[0].Action);
        Assert.Equal("act_4", top3[1].Action);
        Assert.Equal("act_3", top3[2].Action);

        var all = await repo.GetRecentAdminLogsAsync(limit: 50);
        Assert.Equal(5, all.Count);
        Assert.Equal(0UL, all[^1].AdminSteamId);
        Assert.Equal("CONSOLE", all[^1].AdminName);

        var match = Assert.Single(await repo.GetRecentAdminLogsAsync(1, "ACT_2"));
        Assert.Equal("act_2", match.Action);
        Assert.Empty(await repo.GetRecentAdminLogsAsync(20, "act_%"));
        Assert.Empty(await repo.GetRecentAdminLogsAsync(20, "unknown"));
        Assert.Empty(await repo.GetRecentAdminLogsAsync(20, "' OR 1=1 --"));
    }
}
