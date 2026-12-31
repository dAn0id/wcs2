using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using Xunit;

namespace WCS2.Tests;

// Split from PR #116 (crash/gamebreaking audit 2026-12-31).
// Audit M10: extreme config values, config file size caps, private file permissions.
public sealed class AuditM10ConfigCapsTests
{
    [Fact]
    public void WcsConfig_ExtremeValuesAreClamped()
    {
        var cfg = new WcsConfig
        {
            KillXp = int.MaxValue,
            KnifeXp = -5,
            RoundWinXp = 999_999,
            BombDefuseXp = int.MaxValue,
            BonusXpPerLevelDiff = int.MaxValue,
            BonusXpLevelCap = int.MaxValue,
            XpInterval = int.MaxValue,
            DatabaseBackupKeep = int.MaxValue,
            NewPlayerBankBonus = int.MaxValue,
            PrestigeBankBonus = int.MaxValue,
            TopAnnouncementLimit = int.MaxValue,
            RestedXpGainedPercent = float.PositiveInfinity,
            AdminSteamIds = [0UL, 76561197960265728UL, 76561197960265728UL, 0UL],
        };
        cfg.ValidateAndSanitize();

        Assert.Equal(WcsConfig.MaxXpAward, cfg.KillXp);
        Assert.Equal(0, cfg.KnifeXp);
        Assert.Equal(WcsConfig.MaxXpAward, cfg.RoundWinXp);
        Assert.Equal(WcsConfig.MaxXpAward, cfg.BombDefuseXp);
        // Product stays far from int overflow in CalculateKillXp.
        Assert.True((long)cfg.BonusXpPerLevelDiff * cfg.BonusXpLevelCap < int.MaxValue);
        Assert.Equal(WcsConfig.MaxXpInterval, cfg.XpInterval);
        Assert.Equal(WcsConfig.MaxDatabaseBackupKeep, cfg.DatabaseBackupKeep);
        Assert.Equal(WcsConfig.MaxBankBonus, cfg.NewPlayerBankBonus);
        Assert.Equal(WcsConfig.MaxBankBonus, cfg.PrestigeBankBonus);
        Assert.Equal(WcsConfig.MaxTopAnnouncementLimit, cfg.TopAnnouncementLimit);
        Assert.True(float.IsFinite(cfg.RestedXpGainedPercent));
        // SteamID 0 never counts as admin; duplicates collapse.
        Assert.Equal([76561197960265728UL], cfg.AdminSteamIds);
    }

    [Fact]
    public void Race_ExtremeLevelsCooldownsAndChancesAreClamped()
    {
        var race = new RaceDefinition
        {
            Key = "test",
            RequiredLevel = int.MaxValue,
            MaxLevel = int.MaxValue,
            TeamLimit = 10_000,
            Skills =
            [
                new SkillDefinition
                {
                    Key = "a",
                    MaxLevel = int.MaxValue,
                    RequiredLevel = int.MaxValue,
                    Cooldowns = [-1f, float.NaN, float.PositiveInfinity, 30f],
                    Chances = [-5f, float.NaN, 250f, 50f],
                },
                null!,
            ],
        };
        race.ValidateAndSanitize();

        Assert.Equal(RaceDefinition.MaxRequiredLevel, race.RequiredLevel);
        Assert.Equal(RaceDefinition.MaxRaceLevel, race.MaxLevel);
        Assert.Equal(RaceDefinition.MaxTeamLimit, race.TeamLimit);
        var skill = Assert.Single(race.Skills); // null skill dropped
        Assert.Equal(RaceDefinition.MaxSkillLevel, skill.MaxLevel);
        Assert.Equal([0f, 0f, RaceDefinition.MaxCooldownSeconds, 30f], skill.Cooldowns);
        Assert.Equal([0f, 100f, 100f, 50f], skill.Chances);
        Assert.True(race.GetEffectiveMaxLevel() > 0);
    }

    [Fact]
    public void Race_EffectiveMaxLevelNeverOverflows()
    {
        var race = new RaceDefinition
        {
            Key = "huge",
            Skills = Enumerable.Range(0, 100)
                .Select(i => new SkillDefinition { Key = $"s{i}", MaxLevel = int.MaxValue })
                .ToList(),
        };
        int effective = race.GetEffectiveMaxLevel();
        Assert.InRange(effective, 1, RaceDefinition.MaxEffectiveLevel);
    }

    [Fact]
    public void SkillAction_AccessorsSurviveNullsAndExtremeNumbers()
    {
        var action = new SkillActionConfig
        {
            LevelValues = new Dictionary<string, List<double>>
            {
                ["amount"] = null!,
                ["rate"] = [double.PositiveInfinity],
            },
            Params = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                """{"flag":1.5,"big":99999999999999999999,"off":0,"huge":1e999}""")!,
        };
        Assert.Equal(7.0, action.GetLevelDouble("amount", 1, 7.0));
        Assert.Equal(3.0, action.GetLevelDouble("rate", 1, 3.0));
        Assert.True(action.GetBool("flag"));   // 1.5 must not throw
        Assert.True(action.GetBool("big"));    // > int.MaxValue must not throw
        Assert.False(action.GetBool("off"));
        Assert.Equal(1.0, action.GetLevelDouble("huge", 1, 1.0)); // 1e999 -> default
        Assert.Equal(int.MaxValue, new SkillActionConfig
        {
            LevelValues = new() { ["x"] = [1e300] },
        }.GetLevelInt("x", 1));

        var nulls = new SkillActionConfig { LevelValues = null!, Params = null! };
        Assert.Equal(2.0, nulls.GetLevelDouble("x", 1, 2.0));
        Assert.Equal("", nulls.GetString("x"));
        Assert.False(nulls.GetBool("x"));
        Assert.Empty(nulls.GetStringList("x"));
    }

    [Fact]
    public void Item_ExtremeValuesAreClamped()
    {
        var item = new ItemDefinition
        {
            Key = "x",
            Cost = int.MaxValue,
            RequiredLevel = int.MaxValue,
            MaxCount = int.MaxValue,
            MaxPerRound = int.MaxValue,
            Actions = [null!],
        };
        item.ValidateAndSanitize();
        Assert.Equal(ItemDefinition.MaxCost, item.Cost);
        Assert.Equal(RaceDefinition.MaxRequiredLevel, item.RequiredLevel);
        Assert.Equal(ItemDefinition.MaxCountCap, item.MaxCount);
        Assert.Equal(ItemDefinition.MaxPerRoundCap, item.MaxPerRound);
        Assert.Empty(item.Actions);
    }

    [Fact]
    public void ConfigFileReader_EnforcesSizeCap()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wcs2-audit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string small = Path.Combine(dir, "small.json");
            File.WriteAllText(small, "{\"a\":1}");
            Assert.Equal("{\"a\":1}", ConfigFileReader.ReadAllTextCapped(small, 1024));

            string big = Path.Combine(dir, "big.json");
            File.WriteAllText(big, new string('x', 4096));
            Assert.Throws<InvalidDataException>(
                () => ConfigFileReader.ReadAllTextCapped(big, 1024));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void PrivateFilePermissions_RestrictsToOwnerOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;
        string file = Path.Combine(Path.GetTempPath(), $"wcs2-audit-{Guid.NewGuid():N}.sqlite");
        File.WriteAllText(file, "data");
        try
        {
            File.SetUnixFileMode(file,
                UnixFileMode.UserRead | UnixFileMode.UserWrite
                | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Assert.True(PrivateFilePermissions.TryRestrict(file));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(file));
            Assert.False(PrivateFilePermissions.TryRestrict(file + ".missing"));
        }
        finally { File.Delete(file); }
    }
}
