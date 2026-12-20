using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>wcs_list_races</c> formatting, sorting, categories, and disabled races (WCS-74).
/// </summary>
public sealed class RaceListFormatterTests
{
    private static RaceDefinition MakeRace(
        string key,
        string name,
        int reqLevel,
        int skillCount,
        string[]? categories = null,
        bool enabled = true)
    {
        var r = new RaceDefinition
        {
            Key = key,
            Name = name,
            RequiredLevel = reqLevel,
            Enabled = enabled,
            Categories = categories?.ToList() ?? new List<string>()
        };
        for (int i = 0; i < skillCount; i++)
            r.Skills.Add(new SkillDefinition { Key = $"s{i}", Name = $"Skill {i}" });
        return r;
    }

    [Fact]
    public void FormatLines_ReturnsClearMessageWhenEmpty()
    {
        var lines = RaceListFormatter.FormatLines([], []);
        Assert.Single(lines);
        Assert.Contains("No races loaded", lines[0]);
    }

    [Fact]
    public void FormatLines_SortsByRequiredLevelThenName_IncludesCategoriesAndDisabledRaces()
    {
        var active = new[]
        {
            MakeRace("chronomancer", "Chronomancer", reqLevel: 65, skillCount: 4, categories: ["Standard races", "All races"]),
            MakeRace("undead_scourge", "Undead Scourge", reqLevel: 0, skillCount: 4, categories: ["Standard races"]),
            MakeRace("archmage_proudmoore", "Archmage Proudmoore", reqLevel: 0, skillCount: 4)
        };
        var disabled = new[]
        {
            MakeRace("barbarian", "Barbarian", reqLevel: 40, skillCount: 4, categories: ["Standard races"], enabled: false)
        };

        var lines = RaceListFormatter.FormatLines(active, disabled);
        Assert.Equal(5, lines.Count);
        Assert.Contains("3 active, 1 disabled", lines[0]);
        Assert.Contains("archmage_proudmoore | Archmage Proudmoore | req=0 | skills=4 | categories=Standard", lines[1]);
        Assert.Contains("undead_scourge | Undead Scourge | req=0 | skills=4 | categories=Standard races", lines[2]);
        Assert.Contains("chronomancer | Chronomancer | req=65 | skills=4 | categories=Standard races, All races", lines[3]);
        Assert.Contains("barbarian | Barbarian | req=40 | skills=4 | categories=Standard races [DISABLED]", lines[4]);
    }

    [Fact]
    public void FormatLines_DoesNotTruncateLargeRaceLists()
    {
        var many = Enumerable.Range(1, 35)
            .Select(i => MakeRace($"race_{i:D2}", $"Race {i:D2}", reqLevel: i, skillCount: 4, categories: ["Custom"]))
            .ToList();

        var lines = RaceListFormatter.FormatLines(many);
        Assert.Equal(36, lines.Count); // 1 header + all 35 races
        Assert.Contains("race_35", lines[^1]);
    }
}
