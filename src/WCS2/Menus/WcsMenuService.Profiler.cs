using System.Globalization;
using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Interface;
using CS2MenuManager.API.Menu;
using WCS2.Core;

namespace WCS2.Menus;

public sealed partial class WcsMenuService
{
    internal PerformanceProfiler Profiler { get; set; } = null!;

    private BaseMenu ProfilerPage(CCSPlayerController admin, string title, IMenu parent)
    {
        var menu = CreateMenu(admin, title, parent);
        if (menu is PanoramaList list)
        {
            list.RootOnly = true;
            if (Rich(admin)) list.Layout = "list";
        }
        return menu;
    }

    // Recheck every selection, including clicks on menus opened before a permission change.
    private void ProfilerRow(BaseMenu menu, string title, Action<CCSPlayerController>? click = null,
        string detail = "", string? tone = null)
    {
        void Select(CCSPlayerController p)
        {
            if (Runtime.IsRoot(_updater, p)) click?.Invoke(p);
        }

        if (menu is PanoramaList list)
        {
            Card(list, title, "stats", click == null ? null : Select, detail, tone);
            return;
        }
        var label = detail.Length == 0 ? title : $"{title} | {detail}";
        menu.AddItem(label, (a, _) => Select(a), click == null ? DisableOption.DisableShowNumber : DisableOption.None);
    }

    private static string Milliseconds(double ms) =>
        ms.ToString(ms == PerformanceProfiler.TickBudgetMs ? "0.###" : "0.##", CultureInfo.InvariantCulture) + " ms";

    private static string TimingTone(double ms) =>
        ms >= PerformanceProfiler.TickBudgetMs ? "red" : ms >= 10 ? "gold" : "blue";

    private void OpenProfiler(CCSPlayerController admin, IMenu parent)
    {
        if (!Runtime.IsRoot(_updater, admin)) return;
        var menu = ProfilerPage(admin, "Performance Profiler", parent);
        if (menu is PanoramaList list) list.Reopen = () => OpenProfiler(admin, parent);
        bool enabled = _config.PerformanceProfilerEnabled;
        ProfilerRow(menu, $"Profiler [{(enabled ? "ON" : "OFF")}]", a =>
            SaveProfilerSetting(a, parent, "performance_profiler_enabled", _config.PerformanceProfilerEnabled,
                !enabled, v => _config.PerformanceProfilerEnabled = v), enabled ? "Pause and keep results" : "Start measuring",
                enabled ? "green" : "blue");
        ProfilerRow(menu, "Warning Threshold", a => ProfilerOptions(a, menu, parent, true),
            Milliseconds(_config.PerformanceProfilerThresholdMs));
        ProfilerRow(menu, "Warning Cooldown", a => ProfilerOptions(a, menu, parent, false),
            $"{_config.PerformanceProfilerCooldownSeconds} s");
        ProfilerRow(menu, "Performance Overview", a => ProfilerOverview(a, menu));
        ProfilerRow(menu, "Recent Spikes", a => ProfilerSpikes(a, menu));
        ProfilerRow(menu, "Most Expensive Operations", a => ProfilerOperations(a, menu, false));
        ProfilerRow(menu, "Database Performance", a => ProfilerOperations(a, menu, true));
        ProfilerRow(menu, "Refresh", a => OpenProfiler(a, parent));
        ProfilerRow(menu, "Reset Statistics", a =>
        {
            var confirm = ProfilerPage(a, "Clear all profiler results?", menu);
            ProfilerRow(confirm, "Cancel", q => OpenProfiler(q, parent));
            ProfilerRow(confirm, "Confirm Reset", q =>
            {
                Profiler.Reset();
                OpenProfiler(q, parent);
            }, tone: "red");
            DisplayAdminMenu(confirm, a);
        }, tone: "red");
        DisplayAdminMenu(menu, admin);
    }

    private void SaveProfilerSetting<T>(CCSPlayerController admin, IMenu parent, string key, T previous, T next, Action<T> assign)
    {
        assign(next);
        if (_registry.SaveConfig(Path.Combine(_plugin.ModuleDirectory, "configs"), _config, key))
        {
            Profiler.ApplySettings(_config);
            AuditAdminAction(admin, "admin_setting", 0UL, $"{key}={next}");
        }
        else
        {
            assign(previous);
            _effects.PrintChat(admin, "Could not save wcs.json. Profiler settings unchanged.");
        }
        OpenProfiler(admin, parent);
    }

    private void ProfilerOptions(CCSPlayerController admin, IMenu menu, IMenu parent, bool threshold)
    {
        var options = ProfilerPage(admin, threshold ? "Warning Threshold" : "Warning Cooldown", menu);
        if (threshold)
        {
            foreach (double ms in new[] { 0.5, 1, 2, 5, 10, PerformanceProfiler.TickBudgetMs, 20, 50 })
                ProfilerRow(options, Milliseconds(ms), a =>
                    SaveProfilerSetting(a, parent, "performance_profiler_threshold_ms", _config.PerformanceProfilerThresholdMs,
                        ms, v => _config.PerformanceProfilerThresholdMs = v));
        }
        else
        {
            foreach (int seconds in new[] { 1, 5, 10, 30, 60, 120 })
                ProfilerRow(options, $"{seconds} s", a =>
                    SaveProfilerSetting(a, parent, "performance_profiler_cooldown_seconds", _config.PerformanceProfilerCooldownSeconds,
                        seconds, v => _config.PerformanceProfilerCooldownSeconds = v));
        }
        DisplayAdminMenu(options, admin);
    }

    private void ProfilerOverview(CCSPlayerController admin, IMenu parent)
    {
        var menu = ProfilerPage(admin, "Performance Overview", parent);
        var s = Profiler.Overview();
        ProfilerRow(menu, "Refresh", a => ProfilerOverview(a, parent));
        ProfilerRow(menu, "Active time", detail: $"{(long)s.Duration.TotalHours:D2}:{s.Duration.Minutes:D2}:{s.Duration.Seconds:D2}");
        ProfilerRow(menu, "Measured ticks", detail: s.Ticks.Count.ToString(CultureInfo.InvariantCulture));
        ProfilerRow(menu, "Average", detail: Milliseconds(s.Ticks.Average), tone: TimingTone(s.Ticks.Average));
        ProfilerRow(menu, "Peak", detail: Milliseconds(s.Ticks.Peak), tone: TimingTone(s.Ticks.Peak));
        ProfilerRow(menu, "P95", detail: Milliseconds(s.Ticks.P95));
        ProfilerRow(menu, "Slow ticks", detail: $"{s.Slow}");
        ProfilerRow(menu, "Critical ticks", detail: $"{s.Critical} at or above 15.625 ms", tone: s.Critical > 0 ? "red" : null);
        DisplayAdminMenu(menu, admin);
    }

    private void ProfilerSpikes(CCSPlayerController admin, IMenu parent)
    {
        var menu = ProfilerPage(admin, "Recent Spikes", parent);
        ProfilerRow(menu, "Refresh", a => ProfilerSpikes(a, parent));
        var spikes = Profiler.RecentSpikes();
        if (spikes.Length == 0) ProfilerRow(menu, "No slow ticks recorded");
        foreach (var spike in spikes)
        {
            ProfilerRow(menu, $"{spike.Time:HH:mm:ss} - {Milliseconds(spike.Total)}", a =>
            {
                var details = ProfilerPage(a, $"Tick {spike.Tick}", menu);
                ProfilerRow(details, spike.Map, detail: $"{spike.Time:yyyy-MM-dd HH:mm:ss}");
                ProfilerRow(details, "Measured WCS2 time", detail: Milliseconds(spike.Total));
                foreach (var section in spike.Sections)
                    ProfilerRow(details, section.Name, detail: $"{Milliseconds(section.Total)} / {section.Calls}x / max {Milliseconds(section.Max)}");
                ProfilerRow(details, "Return to list", q => DisplayAdminMenu(menu, q));
                DisplayAdminMenu(details, a);
            }, $"{spike.Map} / tick {spike.Tick}", TimingTone(spike.Total));
        }
        DisplayAdminMenu(menu, admin);
    }

    private void ProfilerOperations(CCSPlayerController admin, IMenu parent, bool database)
    {
        var menu = ProfilerPage(admin, database ? "Database Performance" : "Most Expensive Operations", parent);
        ProfilerRow(menu, "Refresh", a => ProfilerOperations(a, parent, database));
        var entries = Profiler.Operations(database);
        if (entries.Length == 0) ProfilerRow(menu, "No measurements recorded");
        foreach (var op in entries)
        {
            var times = op.Times;
            ProfilerRow(menu, op.Name, a =>
            {
                var details = ProfilerPage(a, op.Name, menu);
                ProfilerRow(details, "Calls", detail: $"{times.Calls}");
                if (!database) ProfilerRow(details, "Ticks with activity", detail: $"{times.Count}");
                ProfilerRow(details, database ? "Average per call" : "Average per active tick", detail: Milliseconds(times.Average));
                ProfilerRow(details, "P95", detail: Milliseconds(times.P95));
                ProfilerRow(details, "Peak", detail: Milliseconds(times.Peak));
                ProfilerRow(details, "Return to list", q => DisplayAdminMenu(menu, q));
                DisplayAdminMenu(details, a);
            }, $"Peak {Milliseconds(times.Peak)} / {times.Calls}x");
        }
        DisplayAdminMenu(menu, admin);
    }
}
