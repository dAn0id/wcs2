using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

public sealed class TopConsoleFormatterTests
{
    [Fact]
    public void ParseArgs_CoversGlobalLimitRaceAndRacePlusLimit()
    {
        Assert.Equal((null, 10), TopConsoleFormatter.ParseArgs(Array.Empty<string>()));
        Assert.Equal((null, 10), TopConsoleFormatter.ParseArgs(null));
        Assert.Equal((null, 20), TopConsoleFormatter.ParseArgs(new[] { "20" }));
        Assert.Equal(("undead_scourge", 10), TopConsoleFormatter.ParseArgs(new[] { "undead_scourge" }));
        Assert.Equal(("undead_scourge", 5), TopConsoleFormatter.ParseArgs(new[] { "undead_scourge", "5" }));
        // Display names with spaces, with and without trailing limit.
        Assert.Equal(("undead scourge", 10), TopConsoleFormatter.ParseArgs(new[] { "undead", "scourge" }));
        Assert.Equal(("undead scourge", 5), TopConsoleFormatter.ParseArgs(new[] { "undead", "scourge", "5" }));
    }

    [Fact]
    public void ParseArgs_ClampsLimitToOneToFifty()
    {
        Assert.Equal((null, 1), TopConsoleFormatter.ParseArgs(new[] { "0" }));
        Assert.Equal((null, 1), TopConsoleFormatter.ParseArgs(new[] { "-3" }));
        Assert.Equal((null, 50), TopConsoleFormatter.ParseArgs(new[] { "999" }));
        Assert.Equal(("orcish_horde", 50), TopConsoleFormatter.ParseArgs(new[] { "orcish_horde", "999" }));
    }

    [Fact]
    public void FormatGlobalLines_RanksEntriesAndOmitsSteamId()
    {
        var entries = new[]
        {
            new TopPlayerEntry { SteamId = 76561198000000001UL, Name = "Alice", CurrentRace = "undead_scourge", TotalLevel = 320, TotalPrestige = 2 },
            new TopPlayerEntry { SteamId = 76561198000000002UL, Name = "Bob", CurrentRace = "orcish_horde", TotalLevel = 300, TotalPrestige = 0 }
        };

        var lines = TopConsoleFormatter.FormatGlobalLines(entries, key => key == "undead_scourge" ? "Undead Scourge" : null);

        Assert.Equal(3, lines.Count);
        Assert.Equal("[WCS2] Top 2 players (global):", lines[0]);
        Assert.Equal("[WCS2]   #1 Alice | total_level=320 prestige=2 | race=Undead Scourge", lines[1]);
        Assert.Equal("[WCS2]   #2 Bob | total_level=300 | race=orcish_horde", lines[2]);
        Assert.DoesNotContain(lines, l => l.Contains("76561198"));
    }

    [Fact]
    public void FormatRaceLines_RanksEntriesAndHandlesEmpty()
    {
        var entries = new[]
        {
            new RaceTopPlayerEntry { SteamId = 76561198000000001UL, Name = "Alice", Prestige = 1, Level = 40, Xp = 120 }
        };

        var lines = TopConsoleFormatter.FormatRaceLines(entries, "Undead Scourge");
        Assert.Equal("[WCS2] Top 1 players (Undead Scourge):", lines[0]);
        Assert.Equal("[WCS2]   #1 Alice | level=40 prestige=1 | xp=120", lines[1]);
        Assert.DoesNotContain(lines, l => l.Contains("76561198"));

        Assert.Equal(
            new[] { "[WCS2] No ranked players recorded for Undead Scourge yet." },
            TopConsoleFormatter.FormatRaceLines(Array.Empty<RaceTopPlayerEntry>(), "Undead Scourge"));
        Assert.Equal(
            new[] { "[WCS2] No ranked players recorded yet." },
            TopConsoleFormatter.FormatGlobalLines(null));
    }
}
