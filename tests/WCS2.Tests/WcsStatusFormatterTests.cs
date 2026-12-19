using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for the <c>wcs_status</c> diagnostic formatter and safe DB stat helper (WCS-41).
/// </summary>
public sealed class WcsStatusFormatterTests
{
    [Fact]
    public void FormatLines_IncludesAllCoreDiagnosticFields()
    {
        var snapshot = new WcsStatusSnapshot(
            Version: "1.8.0",
            RaceCount: 20,
            CategoryCount: 3,
            ItemCount: 16,
            DefaultRaceKey: "undead_scourge",
            DefaultRacePresent: true,
            DatabaseFileName: "wcs2.db",
            DatabaseSizeBytes: 512 * 1024,
            NativeTraceEnabled: true,
            NativeTraceAvailable: true,
            LoadedSessions: 6,
            TotalSessions: 8);

        var lines = WcsStatusFormatter.FormatLines(snapshot);

        Assert.Equal(4, lines.Count);
        Assert.Contains("v1.8.0", lines[0]);
        Assert.Contains("20 races (3 categories), 16 items", lines[1]);
        Assert.Contains("default_race=undead_scourge (ok)", lines[1]);
        Assert.Contains("wcs2.db (512.0 KB)", lines[2]);
        Assert.Contains("Tracer: active", lines[3]);
        Assert.Contains("Sessions: 6/8 loaded", lines[3]);
    }

    [Fact]
    public void FormatLines_HandlesMissingDefaultRace_UnknownDb_AndDegradedOrDisabledTracer()
    {
        var degraded = new WcsStatusSnapshot(
            Version: "1.8.0",
            RaceCount: 10,
            CategoryCount: 2,
            ItemCount: 5,
            DefaultRaceKey: "missing_race",
            DefaultRacePresent: false,
            DatabaseFileName: "",
            DatabaseSizeBytes: null,
            NativeTraceEnabled: true,
            NativeTraceAvailable: false,
            LoadedSessions: 0,
            TotalSessions: 0);

        var lines = WcsStatusFormatter.FormatLines(degraded);
        Assert.Contains("default_race=missing_race (MISSING)", lines[1]);
        Assert.Contains("Database: unknown (unknown)", lines[2]);
        Assert.Contains("Tracer: degraded", lines[3]);

        Assert.Equal("disabled", WcsStatusFormatter.FormatTracerState(enabled: false, available: false));
        Assert.Equal("disabled", WcsStatusFormatter.FormatTracerState(enabled: false, available: true));
    }

    [Fact]
    public void TryStatFileSize_ReturnsNullForMissingOrInvalidPath_AndExactBytesForExistingFile()
    {
        Assert.Null(WcsStatusFormatter.TryStatFileSize(null));
        Assert.Null(WcsStatusFormatter.TryStatFileSize(""));
        Assert.Null(WcsStatusFormatter.TryStatFileSize(Path.Combine(Path.GetTempPath(), $"wcs2-nonexistent-{Guid.NewGuid():N}.db")));
        Assert.Equal("unknown", WcsStatusFormatter.FormatSize(null));
        Assert.Equal("unknown", WcsStatusFormatter.SafeDatabaseFileName(null));

        string tempFile = Path.Combine(Path.GetTempPath(), $"wcs2-status-test-{Guid.NewGuid():N}.db");
        try
        {
            File.WriteAllBytes(tempFile, new byte[2048]);
            long? size = WcsStatusFormatter.TryStatFileSize(tempFile);
            Assert.Equal(2048L, size);
            Assert.Equal("2.0 KB", WcsStatusFormatter.FormatSize(size));
            Assert.Equal(Path.GetFileName(tempFile), WcsStatusFormatter.SafeDatabaseFileName(tempFile));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(512L, "512 B")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(2L * 1024 * 1024, "2.00 MB")]
    public void FormatSize_FormatsUnitsConsistently(long bytes, string expected)
    {
        Assert.Equal(expected, WcsStatusFormatter.FormatSize(bytes));
    }
}
