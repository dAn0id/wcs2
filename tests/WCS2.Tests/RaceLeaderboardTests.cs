using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit and SQLite fixture tests for per-race <c>!wcstop &lt;race&gt;</c> leaderboard (WCS-64).
/// </summary>
public sealed class RaceLeaderboardTests
{
    private static RaceDefinition MakeRace(string key, string name) => new() { Key = key, Name = name };

    [Fact]
    public void ResolveRace_MatchesExactPrefixSubstringAndReportsAmbiguousOrUnknown()
    {
        var races = new[]
        {
            MakeRace("undead_scourge", "Undead Scourge"),
            MakeRace("human_alliance", "Human Alliance"),
            MakeRace("blood_mage", "Blood Mage"),
            MakeRace("archmage_proudmoore", "Archmage Proudmoore"),
            MakeRace("chronomancer", "Chronomancer")
        };

        // Exact key & exact name
        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "chronomancer", out var m1, out _));
        Assert.Equal("chronomancer", m1!.Key);

        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "Blood Mage", out var m2, out _));
        Assert.Equal("blood_mage", m2!.Key);

        // Unique prefix
        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "undead", out var m3, out _));
        Assert.Equal("undead_scourge", m3!.Key);

        // Unique substring
        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "proudmoore", out var m4, out _));
        Assert.Equal("archmage_proudmoore", m4!.Key);

        // Ambiguous substring ("mage" matches Blood Mage + Archmage Proudmoore)
        Assert.False(RaceLeaderboardHelper.ResolveRace(races, "mage", out var m5, out var ambig));
        Assert.Null(m5);
        Assert.Equal(2, ambig.Count);

        // Unknown
        Assert.False(RaceLeaderboardHelper.ResolveRace(races, "nonexistent", out var m6, out var ambig2));
        Assert.Null(m6);
        Assert.Empty(ambig2);
    }

    [Fact]
    public async Task GetTopPlayersByRaceAsync_OrdersByPrestigeThenLevelThenXp_AndExcludesZeroAndOtherRaces()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"wcs2-racetop-test-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
            await repo.InitializeAsync();

            void Seed(ulong id, string name, string raceKey, int prestige, int level, int xp)
            {
                repo.EnqueueSavePlayer(
                    new PlayerRecord { SteamId = id, Name = name, CurrentRace = raceKey, TotalLevel = level + prestige * 32 },
                    [new RaceRecord { SteamId = id, RaceKey = raceKey, Prestige = prestige, Level = level, Xp = xp }],
                    []);
            }

            Seed(76561198000000011UL, "PrestigedLowLvl", "chronomancer", prestige: 2, level: 5, xp: 10);
            Seed(76561198000000012UL, "HighLvlNoPrestige", "chronomancer", prestige: 0, level: 32, xp: 500);
            Seed(76561198000000013UL, "SamePrestigeMoreXp", "chronomancer", prestige: 1, level: 12, xp: 400);
            Seed(76561198000000014UL, "SamePrestigeLessXp", "chronomancer", prestige: 1, level: 12, xp: 100);
            Seed(76561198000000015UL, "ZeroProgress", "chronomancer", prestige: 0, level: 0, xp: 0);
            Seed(76561198000000016UL, "OtherRaceTop", "undead_scourge", prestige: 5, level: 32, xp: 999);

            await repo.FlushAsync();

            var top = await repo.GetTopPlayersByRaceAsync("chronomancer", limit: 10);
            Assert.Equal(4, top.Count);
            Assert.Equal(
                ["PrestigedLowLvl", "SamePrestigeMoreXp", "SamePrestigeLessXp", "HighLvlNoPrestige"],
                top.Select(e => e.Name).ToArray());

            // Limit is respected
            var top2 = await repo.GetTopPlayersByRaceAsync("chronomancer", limit: 2);
            Assert.Equal(2, top2.Count);
            Assert.Equal("PrestigedLowLvl", top2[0].Name);
            Assert.Equal("SamePrestigeMoreXp", top2[1].Name);
        }
        finally
        {
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                string f = dbPath + suffix;
                if (File.Exists(f)) File.Delete(f);
            }
        }
    }
}
