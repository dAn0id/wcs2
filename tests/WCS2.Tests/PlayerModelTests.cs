using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class PlayerModelTests
{
    [Theory]
    [InlineData("fat_guy", null, true)]
    [InlineData("fat_guy", "", false)]
    [InlineData("fat_guy", "other.vmdl", false)]
    [InlineData("custom", null, false)]
    [InlineData("custom", PlayerModels.FatGuy, true)]
    public void OnlyVerifiedEnabledModelsAreSelectable(string key, string? model, bool selected)
    {
        var race = new RaceDefinition { Key = key, PlayerModel = model };
        Assert.Equal(selected ? PlayerModels.FatGuy : null, PlayerModels.Select(race, true, true));
        Assert.Null(PlayerModels.Select(race, false, true));
        Assert.Null(PlayerModels.Select(race, true, false));
    }

    [Theory]
    [InlineData("human_alliance", null)]
    [InlineData("field_medic", null)]
    [InlineData("custom", PlayerModels.MetroCop)]
    public void MetroCopRespectsOverrides(string key, string? model)
    {
        var race = new RaceDefinition { Key = key, PlayerModel = model };
        Assert.Equal(PlayerModels.MetroCop, PlayerModels.Select(race, true, true));
        Assert.Null(PlayerModels.Select(race, false, true));
        Assert.Null(PlayerModels.Select(race, true, false));
        race.PlayerModel = "";
        Assert.Null(PlayerModels.Select(race, true, true));
    }

    [Fact]
    public void PyromancerSupportsLegacyFilesAndOptOut()
    {
        var race = new RaceDefinition { Key = "pyromancer" };
        Assert.Equal(PlayerModels.Pyromancer, PlayerModels.Select(race, true, true));
        Assert.Null(PlayerModels.Select(race, true, false));
        Assert.Null(PlayerModels.Select(race, false, true));
        race.PlayerModel = "";
        Assert.Null(PlayerModels.Select(race, true, true));
        race.Key = "custom";
        race.PlayerModel = PlayerModels.Pyromancer;
        Assert.Equal(PlayerModels.Pyromancer, PlayerModels.Select(race, true, true));
    }

    [Theory]
    [InlineData(PlayerModels.FatGuy, "fat_guy")]
    [InlineData(PlayerModels.MetroCop, "metro_cop")]
    [InlineData(PlayerModels.Pyromancer, "pyromancer")]
    [InlineData(PlayerModels.Undead, "undead_scourge")]
    public void TeamVariantsUseSeparatePaths(string model, string name)
    {
        Assert.Equal($"models/wcs2/teams/{name}_t.vmdl", PlayerModels.TeamModel(model, CsTeam.Terrorist));
        Assert.Equal($"models/wcs2/teams/{name}_ct.vmdl", PlayerModels.TeamModel(model, CsTeam.CounterTerrorist));
        Assert.Null(PlayerModels.TeamModel(model, CsTeam.Spectator));
        Assert.Null(PlayerModels.TeamModel("other.vmdl", CsTeam.Terrorist));
    }

    [Fact]
    public void UndeadScourgeUsesSkeletonUnlessDisabled()
    {
        var race = new RaceDefinition { Key = "undead_scourge" };
        Assert.Equal(PlayerModels.Undead, PlayerModels.Select(race, true, true));
        Assert.Null(PlayerModels.Select(race, false, true));
        Assert.Null(PlayerModels.Select(race, true, false));
        race.PlayerModel = "";
        Assert.Null(PlayerModels.Select(race, true, true));
    }

    [Theory]
    [InlineData("barbarian", PlayerModels.Barbarian)]
    [InlineData("archon_sorcerer", PlayerModels.ArchonSorcerer)]
    public void NewModelsRespectOverridesAndTeam(string key, string model)
    {
        var race = new RaceDefinition { Key = key };
        Assert.Equal(model, PlayerModels.Select(race, true, true));
        Assert.Null(PlayerModels.Select(race, true, false));
        Assert.Null(PlayerModels.Select(race, false, true));
        Assert.Equal($"models/wcs2/{key}/{key}_t.vmdl", PlayerModels.TeamModel(model, CsTeam.Terrorist));
        Assert.Equal($"models/wcs2/{key}/{key}_ct.vmdl", PlayerModels.TeamModel(model, CsTeam.CounterTerrorist));
        Assert.Null(PlayerModels.TeamModel(model, CsTeam.Spectator));
        race.PlayerModel = "";
        Assert.Null(PlayerModels.Select(race, true, true));
    }

    [Fact]
    public void MissingPackageUsesAgent() =>
        Assert.False(PlayerModels.Verify(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk")));

    [Fact]
    public void CheckLocalWorkshopPackagesWhenProvided()
    {
        foreach (var key in new[] { "WCS2_MODEL_VPK", "WCS2_METRO_VPK", "WCS2_PYRO_VPK", "WCS2_UNDEAD_VPK", "WCS2_LEGACY_VPK", "WCS2_TEAMS_VPK" })
        {
            if (Environment.GetEnvironmentVariable(key) is not string path) continue;
            Assert.True(File.Exists(path), path);
            foreach (var model in new[] { PlayerModels.FatGuy, PlayerModels.MetroCop, PlayerModels.Pyromancer, PlayerModels.Undead, PlayerModels.Barbarian, PlayerModels.ArchonSorcerer })
                Assert.Equal(key == "WCS2_TEAMS_VPK", PlayerModels.Verify(path, model));
        }
    }
}
