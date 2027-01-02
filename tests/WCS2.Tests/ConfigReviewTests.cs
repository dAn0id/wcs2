using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuCoverageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyncConfigs_MultiplePagesHaveUniqueActionsAndBoundedParents(bool rich)
    {
        if (rich)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src/WCS2/WcsPlugin.cs"))) dir = dir.Parent;
            Assert.True(menus.InstallMenus(MenuCatalog.Load(Path.Combine(dir!.FullName, "src/WCS2/configs"))));
        }
        for (int i = 0; i < 21; i++)
            WriteDefault($"races/r{i}.json", "{\"key\":\"r" + i + "\",\"total_max_health\":150}", "{\"key\":\"r" + i + "\"}");
        OpenAdmin(root: true);
        var home = Page;
        Click(rich ? "Configs" : "Compare Default Configs");
        Option("Patch Only Missing Config Keys");
        Option("Replace All Pending (21)");
        Assert.Equal(Page.ItemOptions.Count, Page.ItemOptions.Select(x => x.Text).Distinct().Count());
        Click("[UPDATED] r0.json");
        Click("Reject");
        Click("Yes - Reject");
        var pending = Page;
        Assert.Same(home, pending.PrevMenu);
        Click("Reviewed Changes (1)");
        Assert.Same(pending, Page.PrevMenu);
        Click("[Reject] r0.json");
        Click("View Changes");
        Option("[Patch] total_max_health");
        Click("Back to decision");
        Click("Patch");
        Click("Cancel");
        Click("Cancel");
        Assert.Same(pending, Page.PrevMenu);
        Click("[Reject] r0.json");
        Click("Replace");
        Click("Yes - Replace");
        Assert.Same(home, Page.PrevMenu);
        Assert.Contains("20 Pending", Page.Title);
    }

    private const string LocalShop = """[{"key":"belt","cost":900}]""";
    private const string StockShop = """[{"key":"belt","cost":1800,"required_level":0}]""";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyncConfigs_ReviewRejectThenPatchAndReplace(bool rich)
    {
        if (rich)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src/WCS2/WcsPlugin.cs"))) dir = dir.Parent;
            Assert.True(menus.InstallMenus(MenuCatalog.Load(Path.Combine(dir!.FullName, "src/WCS2/configs"))));
        }
        WriteDefault("items.json", StockShop, LocalShop);
        string path = Path.Combine(moduleDir, "configs/items.json");
        OpenAdmin(root: true);
        Click(rich ? "Configs" : "Compare Default Configs");
        Click("[UPDATED] items.json");
        Option("Patch");
        Option("Replace");
        Click("View Changes (2)");
        Option("[Patch] belt.required_level");
        Option("[Replace] belt.cost");
        Click("Back to decision");
        Click("Reject");
        screen.Root = false;
        ClickStale("Yes - Reject");
        Assert.Single(registry.GetDefaultConfigDiffs(moduleDir));
        screen.Root = true;
        Click("Yes - Reject");
        Assert.Equal(LocalShop, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
        Assert.Equal(0, reloads);
        var fresh = new RaceRegistry(NullLogger.Instance);
        Assert.Empty(fresh.GetDefaultConfigDiffs(moduleDir));
        Assert.Equal(0, fresh.InstallAllDefaultConfigs(moduleDir));
        Assert.Equal(0, fresh.PatchDefaults(moduleDir, "4.1", "all").Changed);
        Assert.Equal(LocalShop, File.ReadAllText(path));
        Click("Reviewed Changes (1)");
        Click("[Reject] items.json");
        Click("Patch");
        Click("Yes - Patch");
        Assert.Contains("900", File.ReadAllText(path));
        Assert.Contains("required_level", File.ReadAllText(path));
        Assert.Empty(fresh.GetDefaultConfigDiffs(moduleDir));
        Click("[Patch] items.json");
        Click("Replace");
        Click("Yes - Replace");
        Assert.Equal(StockShop, File.ReadAllText(path));
        Assert.Empty(fresh.ReadChanges(moduleDir));
    }

    [Fact]
    public void SyncConfigs_StaleReviewCannotRejectEditedFileAndNewTemplateResurfaces()
    {
        WriteDefault("items.json", StockShop, LocalShop);
        var current = Assert.Single(registry.ReadChanges(moduleDir));
        Assert.True(registry.RejectDefault(moduleDir, current));
        Assert.False(registry.RejectDefault(moduleDir, current));
        File.WriteAllText(current.TargetPath, LocalShop.Replace("900", "800"));
        Assert.False(registry.RejectDefault(moduleDir, current));
        Assert.True(registry.RejectDefault(moduleDir, Assert.Single(registry.GetDefaultConfigDiffs(moduleDir))));
        File.WriteAllText(current.SourcePath, StockShop.Replace("1800", "1900"));
        Assert.Single(registry.GetDefaultConfigDiffs(moduleDir));
    }

    [Fact]
    public void SyncConfigs_PreviewUsesKeysAndCapsOutput()
    {
        string json = "[" + string.Join(",", Enumerable.Range(1, 15).Select(n => $"{{\"key\":\"a{n}\",\"cost\":7}}")) + "]";
        WriteDefault("items.json", json, json.Replace(":7", ":1"));
        var file = Assert.Single(registry.GetDefaultConfigDiffs(moduleDir));
        var lines = GameplayConfigPatcher.PreviewLines(file).ToList();
        Assert.Equal(13, lines.Count);
        Assert.Contains("a1.cost: 1 → 7", lines[0]);
        Assert.Contains("+ 3 more", lines[^1]);
        var result = registry.PatchDefaults(moduleDir, "4.0.10", "items");
        Assert.Empty(result.Errors);
        Assert.Equal(0, result.Added);
        Assert.Empty(registry.GetDefaultConfigDiffs(moduleDir));
        var reviewed = Assert.Single(registry.ReadChanges(moduleDir));
        Assert.Equal("Patch", reviewed.Review);
        Assert.True(registry.RejectDefault(moduleDir, reviewed));
        Assert.Equal("Reject", Assert.Single(registry.ReadChanges(moduleDir)).Review);
    }
}
