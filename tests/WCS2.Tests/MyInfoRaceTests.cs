using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>!myinfo &lt;race&gt;</c> (WCS-76): read-only peek (inspecting an
/// unplayed race must not create a session/DB entry or mark anything dirty),
/// race matching incl. ambiguity, and the pure format helper.
/// </summary>
public sealed class MyInfoRaceTests
{
    private static RaceDefinition MakeRace(string key, string name, int maxLevel = 32)
    {
        var race = new RaceDefinition { Key = key, Name = name, MaxLevel = maxLevel };
        race.Skills.Add(new SkillDefinition { Key = "skill_a", Name = "Skill A", MaxLevel = 8 });
        race.Skills.Add(new SkillDefinition { Key = "skill_b", Name = "Skill B", MaxLevel = 4 });
        return race;
    }

    [Fact]
    public void GetOrPeekRaceProgress_UnplayedRace_ShowsLevelZeroWithoutCreatingEntryOrDirtyFlag()
    {
        var session = new PlayerSession { IsLoaded = true, IsBot = false };
        session.GetOrCreateRaceProgress("undead_scourge");
        session.ClearDirtyRaces();
        session.IsDirty = false;
        int storedBefore = session.AllRaces.Count;

        var peeked = session.GetOrPeekRaceProgress("chronomancer");

        Assert.Equal(0, peeked.Level);
        Assert.Equal(0, peeked.Xp);
        Assert.Equal(0, peeked.Unused);
        Assert.Equal(0, peeked.Prestige);
        Assert.Empty(peeked.Skills);
        // The whole point: looking must not store or dirty anything.
        Assert.Equal(storedBefore, session.AllRaces.Count);
        Assert.False(session.AllRaces.ContainsKey("chronomancer"));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void GetOrPeekRaceProgress_PlayedRace_ReturnsStoredProgress()
    {
        var session = new PlayerSession { IsLoaded = true };
        var stored = session.GetOrCreateRaceProgress("chronomancer");
        stored.Level = 12;
        stored.Xp = 340;
        stored.Unused = 2;
        stored.Prestige = 1;
        stored.Skills["skill_a"] = 5;

        var peeked = session.GetOrPeekRaceProgress("CHRONOMANCER");

        Assert.Same(stored, peeked);
        Assert.Equal(12, peeked.Level);
        Assert.Equal(5, peeked.Skills["skill_a"]);
    }

    [Fact]
    public void FormatLines_RendersStoredProgressWithPrestigeAndInvestedSkills()
    {
        var race = MakeRace("chronomancer", "Chronomancer");
        var progress = new RaceProgress
        {
            RaceKey = "chronomancer",
            Level = 12,
            Xp = 340,
            Unused = 2,
            Prestige = 1
        };
        progress.Skills["skill_a"] = 5;

        var lines = MyInfoFormatter.FormatLines(race, progress, requiredXp: 1200, totalLevel: 44);

        Assert.Equal(3, lines.Count);
        Assert.Contains("Chronomancer ★1", lines[0]);
        Assert.Contains("Lvl", lines[0]);
        Assert.Contains("12/32", lines[0]);
        Assert.Contains("XP: 340/1200", lines[0]);
        Assert.Contains("Unused: 2", lines[0]);
        Assert.Contains("Total Lvl: 44", lines[0]);
        Assert.Contains("Skill A", lines[1]);
        Assert.Contains("5/8", lines[1]);
        Assert.Contains("Skill B", lines[2]);
        Assert.Contains("0/4", lines[2]);
    }

    [Fact]
    public void FormatLines_UnplayedRace_RendersLevelZero()
    {
        var race = MakeRace("chronomancer", "Chronomancer");
        var peeked = new PlayerSession { IsLoaded = true }.GetOrPeekRaceProgress("chronomancer");

        var lines = MyInfoFormatter.FormatLines(race, peeked, requiredXp: 100, totalLevel: 7);

        Assert.Contains("0/32", lines[0]);
        Assert.Contains("XP: 0/100", lines[0]);
        Assert.Contains("Unused: 0", lines[0]);
        Assert.DoesNotContain("★", lines[0]);
        Assert.Contains("0/8", lines[1]);
    }

    [Fact]
    public void ResolveRace_ExactUniqueAmbiguousAndUnknown()
    {
        var races = new[]
        {
            MakeRace("blood_elf", "Blood Elf"),
            MakeRace("night_elf", "Night Elf"),
            MakeRace("chronomancer", "Chronomancer")
        };

        // Exact key wins
        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "chronomancer", out var exact, out _));
        Assert.Equal("chronomancer", exact!.Key);

        // Unique substring
        Assert.True(RaceLeaderboardHelper.ResolveRace(races, "chrono", out var unique, out _));
        Assert.Equal("chronomancer", unique!.Key);

        // Ambiguous substring (the 'elf' case) is reported, not guessed
        Assert.False(RaceLeaderboardHelper.ResolveRace(races, "elf", out var none, out var ambiguous));
        Assert.Null(none);
        Assert.Equal(2, ambiguous.Count);

        // Unknown race
        Assert.False(RaceLeaderboardHelper.ResolveRace(races, "does_not_exist", out _, out var noMatches));
        Assert.Empty(noMatches);
    }
}
