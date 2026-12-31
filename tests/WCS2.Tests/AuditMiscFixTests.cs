using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using Xunit;

namespace WCS2.Tests;

// Crash-audit strand E (M4/M5/M10/M14/M15/M16 + lows): config caps, safe
// resource paths, verified particle/prop spawns, handler guards, menu query
// rate limiting, and bounded growth/file handling.
public sealed class AuditMiscFixTests
{
    // --- M10: WcsConfig caps ---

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
    public void WcsConfig_NormalValuesUnchangedAndUnsafeModelsFallBack()
    {
        var cfg = new WcsConfig
        {
            KillXp = 20,
            DatabaseBackupKeep = 5,
            RestedXpGainedPercent = 0.01f,
            DefaultBarrelModel = "../../etc/passwd",
            DefaultTAgentModel = "characters/models/tm_phoenix/tm_phoenix.vmdl",
        };
        cfg.ValidateAndSanitize();
        Assert.Equal(20, cfg.KillXp);
        Assert.Equal(5, cfg.DatabaseBackupKeep);
        Assert.Equal(0.01f, cfg.RestedXpGainedPercent);
        Assert.Equal("models/props/containers/barrels/steel_drum_barrel_01a.vmdl",
            cfg.DefaultBarrelModel);
        Assert.Equal("characters/models/tm_phoenix/tm_phoenix.vmdl", cfg.DefaultTAgentModel);
    }

    // --- M10: race/item caps + safe accessors ---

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
    public void AdminGivePrestige_NoArgumentsReportsUsage()
    {
        Assert.False(AdminGivePrestigeCommand.TryParse([], out _, out _, out string error));
        Assert.Contains("Usage:", error);
        Assert.True(AdminGivePrestigeCommand.TryParse(
            ["76561197960265728", "2"], out string query, out int value, out _));
        Assert.Equal("76561197960265728", query);
        Assert.Equal(2, value);
    }

    // --- M5: safe resource paths + precache collection ---

    [Theory]
    [InlineData("particles/ui/ui_electric_exp_glow.vpcf", ".vpcf", true)]
    [InlineData("models/chicken/chicken.vmdl", ".vmdl", true)]
    [InlineData("characters/models/tm_phoenix/tm_phoenix.vmdl", ".vmdl", true)]
    [InlineData("../secret.vmdl", ".vmdl", false)]
    [InlineData("models/../../secret.vmdl", ".vmdl", false)]
    [InlineData("/abs/path/model.vmdl", ".vmdl", false)]
    [InlineData("models/model.vpcf", ".vmdl", false)]
    [InlineData("models/mo del.vmdl", ".vmdl", false)]
    [InlineData("models/model.vmdl;quit", ".vmdl", false)]
    [InlineData("", ".vmdl", false)]
    [InlineData(null, ".vmdl", false)]
    public void IsSafeResourcePath_OnlyPlainRelativePaths(string? path, string ext, bool expected)
        => Assert.Equal(expected, EffectsService.IsSafeResourcePath(path, ext));

    [Fact]
    public void CollectConfigResources_FindsSafeParticleAndModelParamsOnly()
    {
        static SkillActionConfig Action(string json) => new()
        {
            Params = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!,
        };
        var race = new RaceDefinition
        {
            Key = "r",
            Skills =
            [
                new SkillDefinition
                {
                    Key = "s",
                    Actions =
                    [
                        Action("""{"particle":"particles/custom/fx.vpcf","model":"models/custom/prop.vmdl"}"""),
                        Action("""{"trail_particle":"../../evil.vpcf","fireball_model":"models/weapons/w.vmdl","sound":"x.vpcf"}"""),
                    ],
                },
            ],
        };
        var item = new ItemDefinition
        {
            Key = "i",
            Actions = [Action("""{"impact_particle_1":"particles/custom/fx.vpcf"}""")],
        };

        var resources = EffectsService.CollectConfigResources([race], [item]);
        Assert.Equal(
            ["particles/custom/fx.vpcf", "models/custom/prop.vmdl", "models/weapons/w.vmdl"],
            resources);
    }

    // --- M4/M5: verified particle/prop spawn lifecycles ---

    private sealed class FakeEntity
    {
        public bool Valid = true;
    }

    [Fact]
    public void ExecuteSpawnParticle_UnresolvedParticleIsRemovedWithoutCleanup()
    {
        var calls = new List<string>();
        bool ok = EffectsService.ExecuteSpawnParticle(
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            spawn: _ => calls.Add("spawn"),
            scheduleCleanup: _ => calls.Add("cleanup"),
            readState: _ => (false, 0UL),
            remove: _ => calls.Add("remove"));
        Assert.False(ok);
        Assert.Equal(["spawn", "remove"], calls);
    }

    [Fact]
    public void ExecuteSpawnParticle_SpawnExceptionIsContainedAndRemoved()
    {
        var calls = new List<string>();
        bool ok = EffectsService.ExecuteSpawnParticle(
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            spawn: _ => throw new InvalidOperationException("engine"),
            scheduleCleanup: _ => calls.Add("cleanup"),
            readState: _ => (true, 1UL),
            remove: _ => calls.Add("remove"),
            log: ex => calls.Add("log:" + ex.Message));
        Assert.False(ok);
        Assert.Equal(["log:engine", "remove"], calls);
    }

    [Fact]
    public void ExecuteSpawnProp_FailureRemovesHalfSpawnedProp()
    {
        var calls = new List<string>();
        var prop = EffectsService.ExecuteSpawnProp(
            "models/barrel.vmdl", explosive: false, 0f, 0f, hasOwner: false, lifetime: 30f,
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            teleport: _ => calls.Add("teleport"),
            setExplosion: (_, _, _) => calls.Add("explode"),
            dispatchSpawn: _ => throw new InvalidOperationException("spawn"),
            setHealth: (_, _) => calls.Add("health"),
            bindOwner: _ => calls.Add("owner"),
            scheduleRemoval: (_, _) => calls.Add("schedule"),
            remove: _ => calls.Add("remove"),
            log: ex => calls.Add("log:" + ex.Message));
        Assert.Null(prop);
        Assert.Equal(["log:spawn", "remove"], calls);
    }

    [Fact]
    public void BarrelCaps_ClampConfigValues()
    {
        Assert.Equal(1, DefiladedDestructorHandler.ClampMaxBarrels(0));
        Assert.Equal(10, DefiladedDestructorHandler.ClampMaxBarrels(10));
        Assert.Equal(DefiladedDestructorHandler.MaxBarrelsPerOwnerCap,
            DefiladedDestructorHandler.ClampMaxBarrels(int.MaxValue));
        Assert.Equal(60f, DefiladedDestructorHandler.ClampBarrelLifetime(0f));
        Assert.Equal(60f, DefiladedDestructorHandler.ClampBarrelLifetime(float.NaN));
        Assert.Equal(DefiladedDestructorHandler.MaxBarrelLifetimeSeconds,
            DefiladedDestructorHandler.ClampBarrelLifetime(1e9f));
        Assert.Equal(30f, DefiladedDestructorHandler.ClampBarrelLifetime(30f));
    }

    // --- M14: handler guard ---

    [Fact]
    public void HandlerGuard_ContainsExceptionsAndThrottlesRepeatLogs()
    {
        var log = new CapturingHttpLogger();
        long now = 0;
        var previousClock = HandlerGuard.ClockMs;
        HandlerGuard.ClockMs = () => now;
        HandlerGuard.ResetForTests();
        try
        {
            Assert.True(HandlerGuard.Run("ok", () => { }, log));
            Assert.False(HandlerGuard.Run("boom",
                () => throw new InvalidOperationException("x"), log));
            // Repeats within a minute are suppressed, then summarized.
            for (int i = 0; i < 5; i++)
                HandlerGuard.Run("boom", () => throw new InvalidOperationException("x"), log);
            Assert.Single(log.Entries);
            now += HandlerGuard.LogThrottleMs + 1;
            HandlerGuard.Run("boom", () => throw new InvalidOperationException("x"), log);
            Assert.Equal(2, log.Entries.Count);
            Assert.Contains("5 further failures suppressed", log.Entries[1].Message);

            Assert.Equal(HookFallback.Continue, HandlerGuard.Run("value",
                () => throw new InvalidOperationException("x"), log, HookFallback.Continue));
        }
        finally
        {
            HandlerGuard.ClockMs = previousClock;
            HandlerGuard.ResetForTests();
        }
    }

    private enum HookFallback { Continue }

    // --- M16: query rate limiter ---

    [Fact]
    public void QueryRateLimiter_DedupCooldownAndGlobalCap()
    {
        var limiter = new QueryRateLimiter();
        Assert.True(limiter.TryAcquire(111, "top", nowSeconds: 100));
        Assert.False(limiter.TryAcquire(111, "top", nowSeconds: 100)); // in-flight dedup
        Assert.True(limiter.TryAcquire(111, "rank", nowSeconds: 100)); // other kind ok
        limiter.Complete(111, "top");
        Assert.False(limiter.TryAcquire(111, "top", nowSeconds: 101)); // cooldown
        Assert.True(limiter.TryAcquire(111, "top",
            nowSeconds: 100 + QueryRateLimiter.CooldownSeconds));
        Assert.False(limiter.TryAcquire(0, "top", nowSeconds: 200)); // no steam id

        var global = new QueryRateLimiter();
        for (int i = 0; i < QueryRateLimiter.MaxGlobalInFlight; i++)
            Assert.True(global.TryAcquire((ulong)(1000 + i), "top", nowSeconds: 0));
        Assert.False(global.TryAcquire(9999, "top", nowSeconds: 0)); // global cap
        global.Complete(1000, "top");
        Assert.True(global.TryAcquire(9999, "top", nowSeconds: 0));
    }

    // --- Lows: file caps, permissions, growth bounds ---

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

    [Fact]
    public void DamageNumbers_HiddenSetIsCappedAndForgottenOnDisconnect()
    {
        var numbers = new DamageNumbers();
        Assert.False(numbers.Toggle(42, slot: 1));
        Assert.False(numbers.Visible(42));
        numbers.Forget(42);
        Assert.True(numbers.Visible(42));

        for (ulong id = 1; id <= DamageNumbers.MaxHiddenPlayers + 10; id++)
            numbers.Toggle(id, slot: 1);
        Assert.True(numbers.HiddenCount <= DamageNumbers.MaxHiddenPlayers);
    }

    [Fact]
    public void SetFov_ClampsToSchemaRange()
    {
        Assert.Equal(30u, PlayerStateManager.ClampFov(0));
        Assert.Equal(90u, PlayerStateManager.ClampFov(90));
        Assert.Equal(160u, PlayerStateManager.ClampFov(uint.MaxValue));
    }

    [Fact]
    public void Gamedata_NullsNormalizeToDefaults()
    {
        var cfg = JsonSerializer.Deserialize<GamedataConfig>(
            """{"resolution_mode":null,"dynamic":{"trace_shape_vprof_string":null},"linux_signatures":{"trace_shape":null,"game_trace_manager":{"pattern":null,"rip_offset":999999,"instr_size":-1}}}""")!;
        cfg.Normalize();
        Assert.Equal("auto", cfg.ResolutionMode);
        Assert.Equal("Physics/TraceShape (Server)", cfg.Dynamic.TraceShapeVprofString);
        Assert.NotNull(cfg.LinuxSignatures.TraceShape);
        Assert.Equal("", cfg.LinuxSignatures.GameTraceManager.Pattern);
        Assert.Equal(4096, cfg.LinuxSignatures.GameTraceManager.RipOffset);
        Assert.Equal(0, cfg.LinuxSignatures.GameTraceManager.InstrSize);
    }

    [Fact]
    public void ElfReadModuleBytes_ReadsExactContent()
    {
        string file = Path.Combine(Path.GetTempPath(), $"wcs2-audit-{Guid.NewGuid():N}.so");
        File.WriteAllBytes(file, [0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 2, 3]);
        try
        {
            Assert.Equal(
                [0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 2, 3],
                ElfSymbolResolver.ReadModuleBytes(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void PlayerModels_VerifyAllMissingPackageVerifiesNothing()
    {
        var results = PlayerModels.VerifyAll(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk"));
        Assert.Equal(PlayerModels.Models.Count, results.Count);
        Assert.All(results.Values, Assert.False);
    }

    [Fact]
    public void PlayerModels_CheckAfterStartDoesNotStackBackgroundVerifications()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        int backgroundStarts = 0;
        Action? background = null;
        Action? marshaled = null;
        void Run() => models.CheckAfterStart(log, retry: false, report: false,
            mounted: true, probe: _ => true, verify: _ => false,
            marshal: cb => marshaled = cb,
            runAsync: cb => { backgroundStarts++; background = cb; });

        Run();
        Run(); // second check while the first verification is in flight
        Assert.Equal(1, backgroundStarts);

        background!.Invoke();
        marshaled!.Invoke();
        Run(); // after completion a new verification may start
        Assert.Equal(2, backgroundStarts);
    }
}
