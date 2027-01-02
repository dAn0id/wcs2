using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class AutomaticDefaultsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("wcs-defaults-").FullName;
    private string Live(string name) => Path.Combine(root, "configs", name);
    private string Bundled(string name) => Path.Combine(root, "defaults", "configs", name);
    private const string Race = "races/trickster.json";
    private const string Shop = "items.json";
    private const string Original = "{\"key\":\"trickster\",\n\"name\":\"Old\"}";
    private const string New = "{\"key\":\"trickster\",\"name\":\"New\"}";
    private const string Prices = "[{\"key\":\"belt\",\"price\":10}]";
    private const string Updated = "[{\"key\":\"belt\",\"price\":20}]";

    public AutomaticDefaultsTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Bundled(Race))!);
        File.WriteAllText(Bundled(Race), Original);
        File.WriteAllText(Bundled(Shop), Prices);
    }

    private void Load(string version)
    {
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.EnsureConfigsSeeded(root);
        registry.RefreshUnmodifiedDefaults(root, version);
    }

    [Fact]
    public void BuiltInUpdateComparesWorkingFilesBeforeInstallAndAgainAfterReload()
    {
        Load("4.0.10");
        File.WriteAllText(Live(Shop), Prices.Replace("10", "77"));
        RaceRegistry.CaptureStockConfigs(root, "4.0.10", NullLogger.Instance);
        // A customized file was excluded before install, even if subsequently restored.
        File.WriteAllText(Live(Shop), Prices);
        File.WriteAllText(Live(Race), Original + " // late edit");
        File.WriteAllText(Bundled(Race), New);
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.11");
        Assert.Equal(Prices, File.ReadAllText(Live(Shop)));
        Assert.Equal(Original + " // late edit", File.ReadAllText(Live(Race)));
    }

    [Fact]
    public void UpgradeWithoutFingerprintsShowsMissingShopHealthKeyUntilPatched()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Live(Race))!);
        File.WriteAllText(Live(Race), Original);
        File.WriteAllText(Live(Shop), Prices);
        File.WriteAllText(Bundled(Race), """{"key":"trickster","name":"New","total_max_health":150}""");
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.11");
        Assert.Equal(Original, File.ReadAllText(Live(Race)));
        Assert.Equal(Prices, File.ReadAllText(Live(Shop)));
        var registry = new RaceRegistry(NullLogger.Instance);
        var diff = registry.GetDefaultConfigDiffs(root).Single(x => x.DisplayName.Contains("trickster"));
        Assert.Contains(GameplayConfigPatcher.Preview(diff), x => x.ToString().Contains("[Patch] total_max_health"));
        Assert.Equal(1, registry.PatchDefaults(root, "4.0.11", "races").Changed);
        Assert.Contains("150", File.ReadAllText(Live(Race)));
        Assert.Contains("Old", File.ReadAllText(Live(Race)));
        Assert.Equal(Prices, File.ReadAllText(Live(Shop)));
    }

    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public void UpdatesStockRaceAndShopIndependentlyAndKeepsLocalFiles()
    {
        const string custom = "races/mine.json", edited = "races/archon.json";
        File.WriteAllText(Bundled(edited), """{"key":"archon"}""");
        Load("4.0.10");
        File.WriteAllText(Live(edited), """{"key":"archon","enabled":false}""");
        File.WriteAllText(Live(custom), "custom");
        File.WriteAllText(Live("wcs.json"), "local settings");
        File.WriteAllText(Live(Race + ".bak"), "manual backup");
        File.WriteAllText(Live(Race), Original.Replace("\n", "\r\n"));
        RaceRegistry.CaptureStockConfigs(root, "4.0.10", NullLogger.Instance);
        File.WriteAllText(Bundled(edited), """{"key":"archon","name":"Changed"}""");
        File.WriteAllText(Bundled(Race), New);
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.12");
        Assert.Equal(New, File.ReadAllText(Live(Race)));
        Assert.Equal(Updated, File.ReadAllText(Live(Shop)));
        Assert.Equal(Prices, File.ReadAllText(Live(Shop + ".pre-update.bak")));
        Assert.Equal(Original.Replace("\n", "\r\n"), File.ReadAllText(Live(Race + ".pre-update.bak")));
        Assert.Equal("manual backup", File.ReadAllText(Live(Race + ".bak")));
        Assert.Equal("custom", File.ReadAllText(Live(custom)));
        Assert.Equal("local settings", File.ReadAllText(Live("wcs.json")));
        Assert.Equal("""{"key":"archon","enabled":false}""", File.ReadAllText(Live(edited)));
        Assert.Equal("archon.json", Path.GetFileName(Assert.Single(new RaceRegistry(NullLogger.Instance).GetDefaultConfigDiffs(root)).TargetPath));
    }

    [Fact]
    public void CustomShopSurvivesMultipleUpdatesAndManualSyncOptsBackIn()
    {
        Load("4.0.10");
        var custom = Prices.Replace("10", "77");
        File.WriteAllText(Live(Shop), custom);
        File.WriteAllText(Bundled(Shop), Updated);
        File.WriteAllText(Bundled(Race), New);
        Load("4.0.11");
        Assert.Equal(New, File.ReadAllText(Live(Race)));
        Assert.Equal(custom, File.ReadAllText(Live(Shop)));
        File.WriteAllText(Bundled(Shop), Prices);
        Load("4.0.12");
        Assert.Equal(custom, File.ReadAllText(Live(Shop)));
        Assert.False(File.Exists(Live(Shop + ".pre-update.bak")));
        var registry = new RaceRegistry(NullLogger.Instance);
        Assert.True(registry.InstallDefaultConfig(root, Assert.Single(registry.GetDefaultConfigDiffs(root))));
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.13");
        Assert.Equal(Updated, File.ReadAllText(Live(Shop)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("broken")]
    [InlineData("{}")]
    public void NoReliableBaselineNeverAssumesLiveIsStock(string? contents)
    {
        Load("4.0.10");
        if (contents == null) File.Delete(Live(RaceRegistry.DefaultStamp));
        else File.WriteAllText(Live(RaceRegistry.DefaultStamp), contents);
        File.WriteAllText(Bundled(Race), New);
        Load("4.0.11");
        Assert.Equal(Original, File.ReadAllText(Live(Race)));
        File.WriteAllText(Bundled(Race), New + "\n");
        Load("4.0.12");
        Assert.Equal(Original, File.ReadAllText(Live(Race)));
    }

    [Fact]
    public void SameVersionAndDowngradeDoNotOverwrite()
    {
        Load("4.0.10");
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.10");
        Load("4.0.9");
        Assert.Equal(Prices, File.ReadAllText(Live(Shop)));
    }

    [Fact]
    public void RejectsBrokenTemplateButUpdatesOtherFiles()
    {
        Load("4.0.10");
        File.WriteAllText(Bundled(Race), "{");
        File.WriteAllText(Bundled(Shop), Updated);
        Load("4.0.11");
        Assert.Equal(Original, File.ReadAllText(Live(Race)));
        Assert.Equal(Updated, File.ReadAllText(Live(Shop)));
    }
}
