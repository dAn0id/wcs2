using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-15: Unit tests for wcs_race_stats reset (via single-writer queue, idempotent)
/// and CSV export formatting (key,picks,kills,deaths,kd).
/// </summary>
public sealed class RaceStatsResetCsvTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-rstats-" + Guid.NewGuid().ToString("N"));

    public RaceStatsResetCsvTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Fact]
    public void TryParseMode_HandlesTableCsvResetAndInvalid()
    {
        Assert.True(RaceStatsService.TryParseMode("", out string m1, out _));
        Assert.Equal("table", m1);

        Assert.True(RaceStatsService.TryParseMode("CSV", out string m2, out _));
        Assert.Equal("csv", m2);

        Assert.True(RaceStatsService.TryParseMode("reset", out string m3, out _));
        Assert.Equal("reset", m3);

        Assert.False(RaceStatsService.TryParseMode("json", out _, out string err));
        Assert.Contains("Usage:", err);
    }

    [Fact]
    public void FormatCsv_ProducesStableHeaderSortingAndInvariantDecimals()
    {
        var rows = new[]
        {
            new RaceStatsRecord { RaceKey = "orcish_horde", Picks = 5, Kills = 10, Deaths = 4 },
            new RaceStatsRecord { RaceKey = "undead_scourge", Picks = 12, Kills = 9, Deaths = 0 },
            new RaceStatsRecord { RaceKey = "custom,race", Picks = 1, Kills = 1, Deaths = 3 }
        };

        List<string> csv = RaceStatsService.FormatCsv(rows);
        Assert.Equal(4, csv.Count);
        Assert.Equal("key,picks,kills,deaths,kd", csv[0]);
        Assert.Equal("undead_scourge,12,9,0,9.00", csv[1]);
        Assert.Equal("orcish_horde,5,10,4,2.50", csv[2]);
        Assert.Equal("\"custom,race\",1,1,3,0.33", csv[3]);
    }

    [Fact]
    public void FormatCsv_EmptyRows_ReturnsHeaderOnly()
    {
        List<string> csv = RaceStatsService.FormatCsv(Array.Empty<RaceStatsRecord>());
        Assert.Single(csv);
        Assert.Equal("key,picks,kills,deaths,kd", csv[0]);
    }

    [Fact]
    public async Task Reset_ClearsDatabaseAndBufferedCountsIdempotently()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        var stats = new RaceStatsService(repo);
        stats.RecordPick("undead_scourge");
        stats.RecordKill("undead_scourge");
        stats.RecordDeath("human_alliance");
        stats.Flush();
        await repo.FlushAsync();

        Assert.Equal(2, (await repo.GetRaceStatsAsync()).Count);

        // Add unflushed in-memory delta right before reset — must also be cleared
        stats.RecordPick("chronomancer");

        Assert.True(stats.Reset());
        await repo.FlushAsync();
        Assert.Empty(stats.PendingSnapshot());
        Assert.Empty(await repo.GetRaceStatsAsync());

        // Idempotent second reset
        Assert.True(stats.Reset());
        await repo.FlushAsync();
        Assert.Empty(await repo.GetRaceStatsAsync());

        // Subsequent counts still persist cleanly after reset
        stats.RecordPick("trickster");
        stats.Flush();
        await repo.FlushAsync();
        var after = await repo.GetRaceStatsAsync();
        Assert.Single(after);
        Assert.Equal("trickster", after[0].RaceKey);
        Assert.Equal(1, after[0].Picks);
    }
}
