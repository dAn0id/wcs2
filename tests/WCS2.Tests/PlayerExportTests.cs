using System.Text.Json;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>Unit tests for the <c>wcs_export_player</c> JSON serializer (WCS-70).</summary>
public sealed class PlayerExportTests
{
    private static LoadedPlayerData Fixture() => new()
    {
        Player = new PlayerRecord
        {
            SteamId = 76561198000000001UL,
            Name = "Fixture",
            CurrentRace = "orcish_horde",
            LastConnect = 1797724003,
            BankLevel = 7,
            RestedXp = 42,
            TotalLevel = 55,
            FavoriteRaces = "orcish_horde,warden",
        },
        Races =
        {
            new RaceRecord { SteamId = 76561198000000001UL, RaceKey = "warden", Xp = 10, Level = 5, Unused = 1, Prestige = 0 },
            new RaceRecord { SteamId = 76561198000000001UL, RaceKey = "orcish_horde", Xp = 900, Level = 50, Unused = 2, Prestige = 1 },
        },
        Skills =
        {
            new SkillRecord { SteamId = 76561198000000001UL, RaceKey = "orcish_horde", SkillKey = "reincarnation", Level = 8 },
            new SkillRecord { SteamId = 76561198000000001UL, RaceKey = "orcish_horde", SkillKey = "critical_strike", Level = 8 },
        },
    };

    [Fact]
    public void Serialize_EmitsSteamIdAsString_AndSortsRacesAndSkills()
    {
        string json = PlayerExport.Serialize(Fixture(), DateTimeOffset.FromUnixTimeSeconds(1797724003));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("2026-12-19T23:46:43Z", root.GetProperty("exported_at").GetString());

        var player = root.GetProperty("player");
        Assert.Equal(JsonValueKind.String, player.GetProperty("steam_id").ValueKind);
        Assert.Equal("76561198000000001", player.GetProperty("steam_id").GetString());
        Assert.Equal("Fixture", player.GetProperty("name").GetString());
        Assert.Equal(7, player.GetProperty("bank_level").GetInt32());
        Assert.Equal("orcish_horde,warden", player.GetProperty("favorite_races").GetString());

        var races = root.GetProperty("races");
        Assert.Equal(2, races.GetArrayLength());
        Assert.Equal("orcish_horde", races[0].GetProperty("race_key").GetString());
        Assert.Equal(1, races[0].GetProperty("prestige").GetInt32());
        Assert.Equal("warden", races[1].GetProperty("race_key").GetString());

        var skills = root.GetProperty("skills");
        Assert.Equal("critical_strike", skills[0].GetProperty("skill_key").GetString());
        Assert.Equal("reincarnation", skills[1].GetProperty("skill_key").GetString());

        // Indented output keeps every line short for console/RCON line limits.
        Assert.All(json.Split('\n'), line => Assert.True(line.Length < 200, line));
    }

    [Fact]
    public void Serialize_WithoutPlayerRecord_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            PlayerExport.Serialize(new LoadedPlayerData(), DateTimeOffset.UtcNow));
    }
}
