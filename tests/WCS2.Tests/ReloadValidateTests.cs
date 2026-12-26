using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ReloadValidateTests : IDisposable
{
    [Fact]
    public void MapRulesUseLongestPrefixAndRespectAdminOverride()
    {
        var config = new WCS2.Config.WcsConfig();
        Assert.False(ProgressionService.IsMapRestricted(config.MapRaceRestrictions, "aim_a", "elf"));
        Assert.False(ProgressionService.IsMapRestricted(null, "aim_a", "elf"));
        config.MapRaceRestrictions = new()
        {
            [" AIM_ "] = ["Elf"],
            ["aim_small"] = ["Mage"],
            ["aim_small_free"] = []
        };
        config.ValidateAndSanitize();
        var rules = config.MapRaceRestrictions;
        Assert.True(ProgressionService.IsMapRestricted(rules, "aim_a", "ELF"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "aim_a", "elf", forceAdmin: true));
        Assert.False(ProgressionService.IsMapRestricted(rules, "aim_small", "elf"));
        Assert.True(ProgressionService.IsMapRestricted(rules, "AIM_SMALL_2", "mage"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "aim_small_free", "mage"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "de_aim_a", "elf"));
    }

    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wcs2-validate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [Fact]
    public void ValidateConfigDirectory_CleanConfigs_ReturnsOkWithCounts()
    {
        string dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "races"));
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"alpha","xp_interval":80}""");
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), """
        [
          {
            "key": "boots",
            "name": "Boots",
            "cost": 1000,
            "actions": [{ "type": "speed", "target": "self" }]
          }
        ]
        """);
        File.WriteAllText(Path.Combine(dir, "races", "alpha.json"), """
        {
          "key": "alpha",
          "name": "Alpha",
          "skills": [
            {
              "key": "vigor",
              "name": "Vigor",
              "max_level": 4,
              "actions": [{ "type": "health", "target": "self" }]
            }
          ]
        }
        """);

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: ["health", "speed"],
            knownHandlers: ["blood_mage_phoenix"]);

        Assert.True(report.IsClean);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(0, report.SkippedRaceFiles);
        Assert.Equal(1, report.RaceCount);
        Assert.Equal(1, report.CategoryCount);
        Assert.Equal(1, report.ItemCount);
        Assert.Contains("Validation OK: 1 races (1 categories), 1 items", report.FormatSummary());
        Assert.Single(report.FormatLines());
    }

    [Fact]
    public void ValidateConfigDirectory_ReportsSkippedFilesUnknownRefsAndClampsWithFileAndField()
    {
        string dir = CreateTempDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);

        File.WriteAllText(Path.Combine(dir, "wcs.json"), """
        {
          "default_race": "ok_race",
          "xp_interval": 0,
          "mastery_kill_thresholds": [500, 100],
          "mastery_bank_rewards": [5, 1],
          "rested_xp_pool_cap": -25,
          "telemetry_enabled": false
        }
        """);
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), "{ not valid json");
        File.WriteAllText(Path.Combine(dir, "items.json"), """
        [
          {
            "key": "bad_item",
            "name": "Bad Item",
            "cost": -50,
            "buy_mode": 99,
            "actions": [
              { "type": "no_such_primitive", "target": "bogus_target", "delay": -1 }
            ]
          },
          { "key": "" }
        ]
        """);
        File.WriteAllText(Path.Combine(racesDir, "01_ok.json"), """
        {
          "key": "ok_race",
          "name": "OK",
          "required_level": -5,
          "custom_handler": "missing_race_handler",
          "skills": [
            {
              "key": "s1",
              "name": "S1",
              "max_level": 0,
              "custom_handler": "missing_skill_handler",
              "actions": [{ "type": "health", "target": "self" }]
            },
            {
              "key": "s1",
              "name": "Duplicate S1",
              "max_level": 2,
              "actions": [{ "type": "health", "target": "self" }]
            }
          ]
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "02_dup.json"), """
        {
          "key": "ok_race",
          "name": "Duplicate Race",
          "skills": []
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "03_missing_key.json"), """{"name":"No Key"}""");
        File.WriteAllText(Path.Combine(racesDir, "04_broken.json"), "{ broken");

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: ["health"],
            knownHandlers: ["blood_mage_phoenix"]);

        Assert.False(report.IsClean);
        Assert.Equal(2, report.SkippedRaceFiles);
        Assert.Equal(1, report.RaceCount);
        Assert.Equal(1, report.ItemCount);

        // Errors with file + field
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Error && i.File == "gamedata.json" && i.Field == "<json>");
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Error && i.File == "races/03_missing_key.json" && i.Field == "key");
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Error && i.File == "races/04_broken.json" && i.Field == "<json>");

        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Warning && i.Field == "mastery_kill_thresholds");
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Warning && i.Field == "mastery_bank_rewards");

        // Clamped wcs.json fields
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Warning && i.File == "wcs.json" && i.Field == "xp_interval");
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Warning && i.File == "wcs.json" && i.Field == "rested_xp_pool_cap");

        // Race clamps & duplicates
        Assert.Contains(report.Issues, i => i.File == "races/01_ok.json" && i.Field == "required_level");
        Assert.Contains(report.Issues, i => i.File == "races/01_ok.json" && i.Field == "skills[0].max_level");
        Assert.Contains(report.Issues, i => i.File == "races/01_ok.json" && i.Field == "skills[1].key");
        Assert.Contains(report.Issues, i => i.File == "races/02_dup.json" && i.Field == "key");

        // Item clamps, delay, empty key, unknown primitive & target
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "items['bad_item'].cost");
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "items['bad_item'].buy_mode");
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "[0].actions[0].delay");
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "[1].key");
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "items['bad_item'].actions[0].type");
        Assert.Contains(report.Issues, i => i.File == "items.json" && i.Field == "items['bad_item'].actions[0].target");

        // FormatLines truncation check
        IReadOnlyList<string> truncated = report.FormatLines(maxIssues: 2);
        Assert.Equal(4, truncated.Count); // summary + 2 issues + "... and N more"
        Assert.Contains("more issue(s)", truncated[^1]);
    }

    [Fact]
    public void ValidateConfigDirectory_DoesNotMutateLiveRegistryOrSeedFiles()
    {
        string dir = CreateTempDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(racesDir, "live.json"), """
        {
          "key": "live_race",
          "name": "Original Name",
          "skills": []
        }
        """);
        File.WriteAllText(Path.Combine(dir, "items.json"), """
        [{ "key": "live_item", "name": "Original Item", "cost": 500, "actions": [] }]
        """);

        var liveRegistry = new RaceRegistry(NullLogger.Instance);
        liveRegistry.LoadAll(dir);
        Assert.Equal("Original Name", liveRegistry.GetRace("live_race")?.Name);
        Assert.Equal(500, liveRegistry.GetItem("live_item")?.Cost);

        // Mutate files on disk and introduce a second race + unknown primitive
        File.WriteAllText(Path.Combine(racesDir, "live.json"), """
        {
          "key": "live_race",
          "name": "Modified Name",
          "custom_handler": "unknown_handler",
          "skills": [
            {
              "key": "sk",
              "name": "Sk",
              "max_level": 1,
              "actions": [{ "type": "unknown_prim", "target": "self" }]
            }
          ]
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "extra.json"), """{"key":"extra","name":"Extra","skills":[]}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "{ invalid");

        string[] filesBefore = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: ["health"],
            knownHandlers: Array.Empty<string>());

        // Report reflects the disk changes
        Assert.Equal(2, report.RaceCount);
        Assert.Equal(0, report.ItemCount);
        Assert.Contains(report.Issues, i => i.File == "races/live.json" && i.Field == "custom_handler");
        Assert.Contains(report.Issues, i => i.File == "races/live.json" && i.Field == "skills[0].actions[0].type");
        Assert.Contains(report.Issues, i => i.Severity == ConfigValidationSeverity.Error && i.File == "items.json");

        // Live registry is completely untouched
        Assert.Single(liveRegistry.Races);
        Assert.Equal("Original Name", liveRegistry.GetRace("live_race")?.Name);
        Assert.Null(liveRegistry.GetRace("extra"));
        Assert.Single(liveRegistry.Items);
        Assert.Equal(500, liveRegistry.GetItem("live_item")?.Cost);

        // No files were seeded or created on disk
        string[] filesAfter = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
        Assert.Equal(filesBefore.OrderBy(x => x), filesAfter.OrderBy(x => x));
    }

    [Fact]
    public void ValidateConfigDirectory_MissingDefaultRace_WarnsWithFileAndField()
    {
        string dir = CreateTempDir();
        Directory.CreateDirectory(Path.Combine(dir, "races"));
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"no_such_race","xp_interval":80}""");
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(dir, "races", "alpha.json"), """
        {
          "key": "alpha",
          "name": "Alpha",
          "skills": [
            {
              "key": "vigor",
              "name": "Vigor",
              "max_level": 4,
              "actions": [{ "type": "health", "target": "self" }]
            }
          ]
        }
        """);

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: ["health"],
            knownHandlers: Array.Empty<string>());

        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Contains(report.Issues, i =>
            i.Severity == ConfigValidationSeverity.Warning
            && i.File == "wcs.json"
            && i.Field == "default_race"
            && i.Message.Contains("no_such_race"));
    }

    // WCS-46: allowed_weapons takes precedence, so restricted_weapons next to
    // it is silently ignored and must warn; either list alone stays clean.
    [Fact]
    public void ValidateConfigDirectory_BothWeaponLists_WarnsRestrictedIgnored()
    {
        string dir = CreateTempDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"both","xp_interval":80}""");
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(racesDir, "both.json"), """
        {
          "key": "both",
          "name": "Both",
          "allowed_weapons": ["weapon_knife"],
          "restricted_weapons": ["weapon_awp"],
          "skills": []
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "allowed_only.json"), """
        {
          "key": "allowed_only",
          "name": "AllowedOnly",
          "allowed_weapons": ["weapon_knife"],
          "skills": []
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "restricted_only.json"), """
        {
          "key": "restricted_only",
          "name": "RestrictedOnly",
          "restricted_weapons": ["weapon_awp"],
          "skills": []
        }
        """);

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: Array.Empty<string>(),
            knownHandlers: Array.Empty<string>());

        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Contains(report.Issues, i =>
            i.Severity == ConfigValidationSeverity.Warning
            && i.File == "races/both.json"
            && i.Field == "restricted_weapons"
            && i.Message.Contains("allowed_weapons takes precedence"));
    }

    // WCS-48: per-race enabled flag (default true); disabled races are skipped without error,
    // hidden from registry/menus, and warned on if default_race itself is disabled.
    [Fact]
    public void LoadAll_AndValidate_RespectPerRaceEnabledFlag()
    {
        string dir = CreateTempDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"alpha","xp_interval":80}""");
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        // Missing "enabled" must default to true (backwards-compatible)
        File.WriteAllText(Path.Combine(racesDir, "alpha.json"), """
        {
          "key": "alpha",
          "name": "Alpha",
          "skills": []
        }
        """);
        File.WriteAllText(Path.Combine(racesDir, "disabled_race.json"), """
        {
          "key": "disabled_race",
          "name": "Disabled Race",
          "enabled": false,
          "skills": []
        }
        """);

        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(dir);
        Assert.Single(registry.Races);
        Assert.NotNull(registry.GetRace("alpha"));
        Assert.Null(registry.GetRace("disabled_race"));

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: Array.Empty<string>(),
            knownHandlers: Array.Empty<string>());
        Assert.True(report.IsClean);
        Assert.Equal(1, report.RaceCount);
        Assert.Equal(0, report.SkippedRaceFiles);
        Assert.Equal(1, report.DisabledRaceCount);
        Assert.Contains("1 disabled", report.FormatSummary());

        // Disabling default_race itself triggers the default_race warning
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"disabled_race","xp_interval":80}""");
        ConfigValidationReport defaultDisabled = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: Array.Empty<string>(),
            knownHandlers: Array.Empty<string>());
        Assert.Equal(0, defaultDisabled.ErrorCount);
        Assert.Equal(1, defaultDisabled.WarningCount);
        Assert.Contains(defaultDisabled.Issues, i => i.File == "wcs.json" && i.Field == "default_race");

        // Disabling ALL races preserves previously loaded live races on hot-reload
        File.WriteAllText(Path.Combine(racesDir, "alpha.json"), """
        {
          "key": "alpha",
          "name": "Alpha",
          "enabled": false,
          "skills": []
        }
        """);
        registry.LoadAll(dir);
        Assert.Single(registry.Races);
        Assert.NotNull(registry.GetRace("alpha"));
    }

    [Fact]
    public void ValidateConfigDirectory_UnknownBotExcludedRace_WarnsWithFileAndField()
    {
        string dir = CreateTempDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """
        {
          "default_race": "alpha",
          "xp_interval": 80,
          "map_race_restrictions": {"aim_": ["ALPHA", "missing"]},
          "bot_excluded_races": ["alpha", "typo_race"]
        }
        """);
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(racesDir, "alpha.json"), """
        {
          "key": "alpha",
          "name": "Alpha",
          "skills": []
        }
        """);

        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            dir,
            knownPrimitives: Array.Empty<string>(),
            knownHandlers: Array.Empty<string>());

        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(2, report.WarningCount);
        Assert.Contains(report.Issues, i => i.Field == "map_race_restrictions" && i.Message.Contains("missing"));
        Assert.Contains(report.Issues, i =>
            i.Severity == ConfigValidationSeverity.Warning
            && i.File == "wcs.json"
            && i.Field == "bot_excluded_races"
            && i.Message.Contains("typo_race"));
    }
}
