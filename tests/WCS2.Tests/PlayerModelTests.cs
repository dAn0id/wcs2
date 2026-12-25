using System.Drawing;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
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
    [InlineData(0)]
    [InlineData(85)]
    [InlineData(255)]
    public void TintKeepsAlphaAndRespectsSkillColors(int alpha)
    {
        var white = Color.FromArgb(alpha, 255, 255, 255);
        var red = PlayerStateManager.ModelColor(white, CsTeam.Terrorist);
        var blue = PlayerStateManager.ModelColor(white, CsTeam.CounterTerrorist);
        Assert.True(red.R > red.B && blue.B > blue.R);
        Assert.Equal(alpha, red.A);
        Assert.Equal(alpha, blue.A);
        Assert.Equal(white, PlayerStateManager.ModelColor(white, CsTeam.None));
        var skill = Color.FromArgb(alpha, 127, 255, 0);
        Assert.Equal(skill, PlayerStateManager.ModelColor(skill, CsTeam.CounterTerrorist));
    }

    [Fact]
    public void MissingPackageUsesAgent() =>
        Assert.False(PlayerModels.Verify(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk")));

    [Fact]
    public void CheckLocalWorkshopPackagesWhenProvided()
    {
        if (Environment.GetEnvironmentVariable("WCS2_MODEL_VPK") is string current)
        {
            Assert.True(PlayerModels.Verify(current));
            Assert.False(PlayerModels.Verify(current, PlayerModels.MetroCop));
        }
        if (Environment.GetEnvironmentVariable("WCS2_METRO_VPK") is string combined)
        {
            Assert.True(PlayerModels.Verify(combined));
            Assert.True(PlayerModels.Verify(combined, PlayerModels.MetroCop));
            Assert.False(PlayerModels.Verify(combined, PlayerModels.Pyromancer));
        }
        if (Environment.GetEnvironmentVariable("WCS2_PYRO_VPK") is string pyro)
        {
            foreach (var model in new[] { PlayerModels.FatGuy, PlayerModels.MetroCop, PlayerModels.Pyromancer })
                Assert.True(PlayerModels.Verify(pyro, model));
        }
        if (Environment.GetEnvironmentVariable("WCS2_LEGACY_VPK") is string legacy)
            Assert.False(PlayerModels.Verify(legacy));
    }
}
