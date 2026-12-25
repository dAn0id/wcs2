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

    [Fact]
    public void MissingPackageUsesAgent() =>
        Assert.False(PlayerModels.Verify(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk")));

    [Fact]
    public void CheckLocalWorkshopPackagesWhenProvided()
    {
        if (Environment.GetEnvironmentVariable("WCS2_MODEL_VPK") is string current)
            Assert.True(PlayerModels.Verify(current));
        if (Environment.GetEnvironmentVariable("WCS2_LEGACY_VPK") is string legacy)
            Assert.False(PlayerModels.Verify(legacy));
    }
}
