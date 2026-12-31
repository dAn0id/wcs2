using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Data;
namespace WCS2.Tests;

// Split from PR #116 (crash/gamebreaking audit 2026-12-31).
// Audit lows: bounded growth (hidden set, VPK verification).
public sealed class AuditLowsBoundedGrowthTests
{
    [Fact]
    public void DamageNumbers_HiddenSetIsCappedAndForgottenOnDisconnect()
    {
        var numbers = new DamageNumbers();
        Assert.False(numbers.Toggle(42, slot: 1));
        Assert.False(numbers.Visible(42));
        numbers.Forget(42);
        Assert.True(numbers.Visible(42));

        for (ulong id = 1; id <= DamageNumbers.MaxHiddenPlayers + 10; id++)
            numbers.Toggle(id, slot: 1);
        Assert.True(numbers.HiddenCount <= DamageNumbers.MaxHiddenPlayers);
    }

    [Fact]
    public void PlayerModels_VerifyAllMissingPackageVerifiesNothing()
    {
        var results = PlayerModels.VerifyAll(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk"));
        Assert.Equal(PlayerModels.Models.Count, results.Count);
        Assert.All(results.Values, Assert.False);
    }

    [Fact]
    public void PlayerModels_CheckAfterStartDoesNotStackBackgroundVerifications()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        int backgroundStarts = 0;
        Action? background = null;
        Action? marshaled = null;
        void Run() => models.CheckAfterStart(log, retry: false, report: false,
            mounted: true, probe: _ => true, verify: _ => false,
            marshal: cb => marshaled = cb,
            runAsync: cb => { backgroundStarts++; background = cb; });

        Run();
        Run(); // second check while the first verification is in flight
        Assert.Equal(1, backgroundStarts);

        background!.Invoke();
        marshaled!.Invoke();
        Run(); // after completion a new verification may start
        Assert.Equal(2, backgroundStarts);
    }
    [Fact]
    public async Task AdminLog_PrunesToRetentionLimit()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), "wcs2-lows-" + Guid.NewGuid().ToString("N") + ".sqlite");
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
}
