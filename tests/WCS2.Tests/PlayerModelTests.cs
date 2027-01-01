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
    [InlineData("cryomancer", PlayerModels.Cryomancer)]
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

    [Theory]
    [InlineData("models/test.vmdl", 42, true)]
    [InlineData("models/error.vmdl", 42, false)]
    [InlineData("models/other.vmdl", 42, false)]
    [InlineData("models/test.vmdl", 0, false)]
    [InlineData(null, 42, false)]
    public void ProbeRequiresBothResourceAndExpectedPath(string? resolved, int handle, bool ok)
    {
        Assert.Equal(ok, PlayerModels.Matches("models/test.vmdl", resolved, (ulong)handle));
    }

    [Theory]
    [InlineData(false, false, false, false, false, "mm_extra_addons")]
    [InlineData(true, true, false, false, false, "download")]
    [InlineData(true, false, true, false, false, "Change map")]
    [InlineData(true, false, false, true, false, "Restart")]
    [InlineData(true, false, false, false, true, "entity limit")]
    [InlineData(true, false, false, false, false, "passed")]
    public void ModelAdviceSeparatesRecoverySteps(bool mount, bool missing, bool late, bool failed, bool error, string expected)
    {
        Assert.Contains(expected, PlayerModels.AdviceFor(mount, true, missing, late, failed, error));
    }

    [Fact]
    public void ManifestAloneNeverMakesAModelReady()
    {
        var models = new PlayerModels();
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var paths = new List<string>();
        models.RegisterModels(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk"), paths.Add, log);
        models.CheckEngine(_ => throw new InvalidOperationException(), log);
        Assert.Empty(paths);
        Assert.False(models.Ready);
        Assert.Contains("download", models.Advice);
        if (Environment.GetEnvironmentVariable("WCS2_TEAMS_VPK") is not string file) return;
        models.Reset();
        models.RegisterModels(file, paths.Add, log);
        bool hasCryomancer = PlayerModels.Verify(file, PlayerModels.Cryomancer);
        int expected = hasCryomancer ? 7 : 6;
        Assert.Equal(2 * expected, paths.Distinct().Count());
        Assert.False(models.Ready);
        var probed = new List<string>();
        models.CheckEngine(path => { probed.Add(path); return false; }, log);
        Assert.Equal(paths.Order(), probed.Order());
        Assert.False(models.Ready);
        Assert.Contains(hasCryomancer ? "Restart" : "download", models.Advice);
        models.CheckEngine(p => !p.EndsWith("archon_sorcerer_ct.vmdl"), log);
        Assert.Contains($"ready=False models={expected - 1}/7", models.Status);
        Assert.Contains("archon_sorcerer=failed:CT", models.Detail);
        models.CheckEngine(_ => true, log);
        Assert.Contains($"ready={hasCryomancer} models={expected}/7", models.Status);
        Assert.Contains(hasCryomancer ? "passed" : "download", models.Advice);
        models.Reset();
        Assert.False(models.Ready);
        Assert.Contains("Waiting", models.Advice);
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
