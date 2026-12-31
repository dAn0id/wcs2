using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M13: default-sync/tool overwrites keep a .bak; a corrupt
/// wcs.json is quarantined before SaveConfig overwrites it. Plus the
/// corrupt weekly-active.json low (quarantine + fresh draw).
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class ConfigOverwriteBackupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public ConfigOverwriteBackupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private string ConfigDir()
    {
        string dir = Path.Combine(_root, "configs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string FindBundledConfigDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "configs");
            if (File.Exists(Path.Combine(candidate, "wcs.json")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate bundled src/WCS2/configs directory.");
    }    [Fact]
    public void SaveConfig_CorruptExisting_QuarantinesCopyAndPreservesValidBackup()
    {
        string dir = ConfigDir();
        File.WriteAllText(Path.Combine(dir, "wcs.json"), "{ broken !!!");
        File.WriteAllText(Path.Combine(dir, "wcs.json.bak"), """{"kill_xp": 55}""");

        Assert.True(new RaceRegistry(NullLogger.Instance).SaveConfig(dir, new WcsConfig { KillXp = 77 }));

        Assert.Equal("""{"kill_xp": 55}""", File.ReadAllText(Path.Combine(dir, "wcs.json.bak")));
        string quarantined = Assert.Single(Directory.EnumerateFiles(dir, "wcs.json.corrupt-*"));
        Assert.Equal("{ broken !!!", File.ReadAllText(quarantined));
        Assert.Contains("\"kill_xp\": 77", File.ReadAllText(Path.Combine(dir, "wcs.json")));
    }


    [Fact]
    public void InstallDefaultConfig_BacksUpCustomizedFileFirst()
    {
        string moduleDir = Path.Combine(_root, "module");
        string defaultsRaces = Path.Combine(moduleDir, "defaults", "configs", "races");
        string liveRaces = Path.Combine(moduleDir, "configs", "races");
        Directory.CreateDirectory(defaultsRaces);
        Directory.CreateDirectory(liveRaces);
        File.WriteAllText(Path.Combine(defaultsRaces, "test_race.json"),
            """{"key":"test_race","name":"Default","skills":[]}""");
        File.WriteAllText(Path.Combine(liveRaces, "test_race.json"),
            """{"key":"test_race","name":"Customized","skills":[]}""");

        var registry = new RaceRegistry(NullLogger.Instance);
        var diff = Assert.Single(registry.GetDefaultConfigDiffs(moduleDir));
        Assert.True(registry.InstallDefaultConfig(moduleDir, diff));

        Assert.Contains("Default", File.ReadAllText(Path.Combine(liveRaces, "test_race.json")));
        Assert.Contains("Customized", File.ReadAllText(Path.Combine(liveRaces, "test_race.json.bak")));
    }


    [Fact]
    public void CorruptWeeklyActive_QuarantinedAndFreshDrawSaved()
    {
        string bundled = FindBundledConfigDir();
        string moduleDir = Path.Combine(_root, "weekly-module");
        string configDir = Path.Combine(moduleDir, "configs");
        string dataDir = Path.Combine(moduleDir, "data");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(dataDir);
        File.Copy(Path.Combine(bundled, "weekly.json"), Path.Combine(configDir, "weekly.json"));
        var objectives = Path.Combine(bundled, "weekly-objectives.json");
        if (File.Exists(objectives))
            File.Copy(objectives, Path.Combine(configDir, "weekly-objectives.json"));
        File.WriteAllText(Path.Combine(dataDir, "weekly-active.json"), "{ corrupt draw !!!");

        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(bundled);
        var warnings = new List<string>();
        var calendar = new WeeklyCalendar(moduleDir, () => registry.Races, warnings.Add);
        calendar.Reload();

        Assert.NotNull(calendar.Current);
        Assert.Single(Directory.EnumerateFiles(dataDir, "weekly-active.json.corrupt-*"));
        Assert.Contains(warnings, w => w.Contains("quarantined", StringComparison.OrdinalIgnoreCase));
        // Fresh draw persisted in place of the corrupt file.
        Assert.True(File.Exists(Path.Combine(dataDir, "weekly-active.json")));
    }


}
