using System.Text.Json;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

/// <summary>Unit tests for <c>wcs_export_race</c> / <c>wcs_dump_player</c> serializers (WCS-102).</summary>
public sealed class RaceExportTests
{
    private static RaceDefinition FixtureRace() => new()
    {
        Key = "fixture_race",
        Name = "Fixture Race",
        RequiredLevel = 10,
        MaxLevel = 32,
        Skills =
        {
            new SkillDefinition
            {
                Key = "fixture_skill",
                Name = "Fixture Skill",
                Trigger = SkillTrigger.PlayerAttacker,
                MaxLevel = 8,
                Actions =
                {
                    new SkillActionConfig
                    {
                        Type = "bonus_damage",
                        Target = "victim",
                        LevelValues = { ["amount"] = new List<double> { 2, 4, 6 } },
                    },
                },
            },
        },
    };

    [Fact]
    public void SerializeRace_EmitsValidJsonWithSkillsAndActions_WithoutRuntimeMetadata()
    {
        string json = RaceExport.SerializeRace(
            FixtureRace(), DateTimeOffset.FromUnixTimeSeconds(1797724003));

        using var doc = JsonDocument.Parse(json);
        var race = doc.RootElement.GetProperty("race");
        Assert.Equal("fixture_race", race.GetProperty("key").GetString());
        Assert.Equal(10, race.GetProperty("required_level").GetInt32());

        var skill = race.GetProperty("skills")[0];
        Assert.Equal("fixture_skill", skill.GetProperty("key").GetString());
        Assert.Equal("PlayerAttacker", skill.GetProperty("trigger").GetString());
        var action = skill.GetProperty("actions")[0];
        Assert.Equal("bonus_damage", action.GetProperty("type").GetString());
        Assert.Equal(6, action.GetProperty("level_values").GetProperty("amount")[2].GetInt32());

        // Runtime-only metadata must not leak into the export.
        Assert.DoesNotContain("computed_max_level", json);
        Assert.DoesNotContain("normalized_weapons", json);
        Assert.DoesNotContain("has_cheat_death", json);
        Assert.False(RaceExport.ExceedsOutputCap(json));
    }

    [Fact]
    public void ExceedsOutputCap_FlagsOversizedOutputInsteadOfTruncating()
    {
        Assert.False(RaceExport.ExceedsOutputCap(new string('x', RaceExport.MaxOutputChars)));
        Assert.True(RaceExport.ExceedsOutputCap(new string('x', RaceExport.MaxOutputChars + 1)));
    }

    [Fact]
    public void SerializePlayerDump_ShowsInvestedSkillsActiveItemsAndStaleEntries()
    {
        var race = FixtureRace();
        var session = new PlayerSession
        {
            SteamId = 76561198000000001UL,
            PlayerName = "Fixture",
            IsLoaded = true,
            CurrentRaceKey = "fixture_race",
            BankLevel = 3,
        };
        var progress = session.GetOrCreateRaceProgress("fixture_race");
        progress.Level = 20;
        progress.Xp = 123;
        progress.Unused = 2;
        progress.Skills["fixture_skill"] = 5;
        progress.Skills["stale_skill"] = 1;
        session.AddItemCount("fixture_item", 2);
        session.AddItemCount("unknown_item", 1);

        var item = new ItemDefinition
        {
            Key = "fixture_item",
            Name = "Fixture Item",
            Duration = ItemDuration.UntilDeath,
            Trigger = SkillTrigger.PlayerSpawn,
            Actions = { new SkillActionConfig { Type = "health" } },
        };

        string json = RaceExport.SerializePlayerDump(
            session, race,
            key => string.Equals(key, "fixture_item", StringComparison.OrdinalIgnoreCase) ? item : null,
            DateTimeOffset.FromUnixTimeSeconds(1797724003));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("76561198000000001", root.GetProperty("player").GetProperty("steam_id").GetString());

        var currentRace = root.GetProperty("current_race");
        Assert.Equal("fixture_race", currentRace.GetProperty("race_key").GetString());
        Assert.Equal(20, currentRace.GetProperty("level").GetInt32());

        var skills = currentRace.GetProperty("skills");
        Assert.Equal(2, skills.GetArrayLength());
        Assert.Equal("fixture_skill", skills[0].GetProperty("skill_key").GetString());
        Assert.Equal(5, skills[0].GetProperty("invested_level").GetInt32());
        Assert.Equal("bonus_damage",
            skills[0].GetProperty("definition").GetProperty("actions")[0].GetProperty("type").GetString());
        // Stale invested skill stays visible with an explicit note.
        Assert.Equal("stale_skill", skills[1].GetProperty("skill_key").GetString());
        Assert.Equal(JsonValueKind.Null, skills[1].GetProperty("definition").ValueKind);

        var items = root.GetProperty("active_items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("fixture_item", items[0].GetProperty("item_key").GetString());
        Assert.Equal(2, items[0].GetProperty("count").GetInt32());
        Assert.Equal("UntilDeath",
            items[0].GetProperty("definition").GetProperty("duration").GetString());
        Assert.Equal("unknown_item", items[1].GetProperty("item_key").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("definition").ValueKind);
    }
}
