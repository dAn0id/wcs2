using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public partial class MenuCoverageTests
{
    private void StartProfilerMenu(PerformanceProfiler profiler, bool dashboard)
    {
        menus.Profiler = profiler;
        profiler.Configure(config, NullLogger.Instance);
        panorama = dashboard;
        if (dashboard) InstallStockMenus();
        else screen.RenderMode = Mode.Classic;
        OpenAdmin(root: true);
        if (dashboard) Click("Maintenance");
        Click("Performance Profiler");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ProfilerSettingsPersistImmediatelyAndKeepResults(bool dashboard)
    {
        var clock = new PerformanceProfilerTests.Clock();
        int tick = 400;
        var profiler = new PerformanceProfiler(() => tick, clock, () => "de_test");
        string path = Path.Combine(moduleDir, "configs", "wcs.json");
        File.WriteAllText(path, "{\n  \"log_level\": \"info\" // keep this\n}\n");
        StartProfilerMenu(profiler, dashboard);
        if (dashboard) Assert.True(Panel.RootOnly);
        Click("Profiler [OFF]");
        Click("Warning Threshold");
        Click("2 ms");
        Click("Warning Cooldown");
        Click("30 s");
        var json = File.ReadAllText(path);
        Assert.Contains("// keep this", json);
        var saved = JsonSerializer.Deserialize<WcsConfig>(json, new JsonSerializerOptions
            { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        Assert.True(saved.PerformanceProfilerEnabled);
        Assert.Equal(2, saved.PerformanceProfilerThresholdMs);
        Assert.Equal(30, saved.PerformanceProfilerCooldownSeconds);
        Assert.Equal(0, reloads);
        using (profiler.Game("Trace.Hull")) clock.Advance(3);
        tick++;
        using (profiler.Database("Backup")) clock.Advance(7);
        profiler.Game("Tick").Dispose();
        Click("Profiler [ON]");
        Assert.False(config.PerformanceProfilerEnabled);
        var home = Page;
        Click("Performance Overview");
        Option("Critical ticks");
        Click("Refresh");
        Option("P95");
        screen.Current = home;
        Click("Recent Spikes");
        var spike = Page.ItemOptions.Single(o => o.Text.Contains("3 ms"));
        spike.OnSelect!(Player, spike);
        Assert.Equal("Tick 400", Page.Title);
        Option("de_test");
        Option("Trace.Hull");
        screen.Current = home;
        Click("Most Expensive Operations");
        Click("Trace.Hull");
        Option("Peak");
        screen.Current = home;
        Click("Database Performance");
        Click("Backup");
        Option("Average per call");
        screen.Current = home;
        Click("Reset Statistics");
        Click("Cancel");
        Assert.Single(profiler.RecentSpikes());
        Click("Reset Statistics");
        Click("Confirm Reset");
        Assert.Empty(profiler.RecentSpikes());
        Assert.Empty(profiler.Operations(true));
        Assert.False(config.PerformanceProfilerEnabled);
    }

    [Fact]
    public void ProfilerRejectsStaleRootActionsAndFailedWrites()
    {
        var profiler = new PerformanceProfiler(() => 123);
        StartProfilerMenu(profiler, true);
        var panel = Panel;
        var toggle = Option("Profiler [OFF]");
        screen.Root = false;
        Assert.False(menus.CanViewAdminList(Player, panel));
        toggle.OnSelect!(Player, toggle);
        Assert.False(config.PerformanceProfilerEnabled);
        Assert.Same(panel, Page);
        screen.Root = true;
        Directory.CreateDirectory(Path.Combine(moduleDir, "configs", "wcs.json"));
        Click("Profiler [OFF]");
        Assert.False(config.PerformanceProfilerEnabled);
        Assert.Contains(Messages, m => m.Contains("Profiler settings unchanged"));
        Assert.Empty(repo.Audit);
    }
}
