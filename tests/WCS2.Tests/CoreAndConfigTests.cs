using System.Numerics;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using WCS2.Services;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

public sealed class CoreAndConfigTests : IDisposable
{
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
        string dir = Path.Combine(Path.GetTempPath(), $"wcs2-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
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

        throw new DirectoryNotFoundException("Could not locate bundled src/WCS2/configs directory from test base directory.");
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }

        public IEnumerable<(LogLevel Level, string Message)> ErrorsAndWarnings
            => Entries.Where(e => e.Level >= LogLevel.Warning);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    // --- 1. Bundled Configs & Race JSONs ---

    [Fact]
    public void BundledConfigs_ParseCleanlyWithZeroWarningsOrErrors()
    {
        string configDir = FindBundledConfigDir();
        string racesDir = Path.Combine(configDir, "races");
        int raceFileCount = Directory.GetFiles(racesDir, "*.json").Length;
        Assert.True(raceFileCount >= 16, $"Expected at least 16 bundled race JSON files, found {raceFileCount}.");

        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);

        WcsConfig config = registry.LoadConfig(configDir);
        Assert.NotNull(config);
        Assert.Empty(config.AdminSteamIds);
        Assert.False(string.IsNullOrWhiteSpace(config.DefaultRace));
        Assert.True(config.XpInterval >= 1);

        registry.LoadAll(configDir);
        Assert.Equal(raceFileCount, registry.Races.Count);
        Assert.True(registry.Races.Count >= 16);
        Assert.NotEmpty(registry.Items);
        Assert.NotNull(registry.GetRace(config.DefaultRace));

        foreach (var race in registry.Races)
        {
            Assert.False(string.IsNullOrWhiteSpace(race.Key));
            Assert.False(string.IsNullOrWhiteSpace(race.Name));
            Assert.NotEmpty(race.Skills);
            Assert.True(race.GetEffectiveMaxLevel() > 0);
        }

        GamedataConfig gamedata = GamedataConfig.Load(configDir, logger);
        Assert.NotNull(gamedata);
        Assert.False(string.IsNullOrWhiteSpace(gamedata.ResolutionMode));
        Assert.NotNull(gamedata.Dynamic);
        Assert.NotNull(gamedata.LinuxSignatures);

        Assert.Empty(logger.ErrorsAndWarnings);
    }

    [Fact]
    public void ValidateAgainstEngine_FlagsUnknownPrimitiveHandlerAndTarget()
    {
        string tempDir = CreateTempDir();
        string racesDir = Path.Combine(tempDir, "races");
        Directory.CreateDirectory(racesDir);

        File.WriteAllText(
            Path.Combine(racesDir, "test_race.json"),
            """
            {
              "key": "test_race",
              "name": "Test Race",
              "custom_handler": "missing_race_handler",
              "skills": [
                {
                  "key": "bad_skill",
                  "name": "Bad Skill",
                  "max_level": 4,
                  "custom_handler": "missing_skill_handler",
                  "actions": [
                    { "type": "nonexistent_primitive", "target": "bogus_target" }
                  ]
                }
              ]
            }
            """);
        File.WriteAllText(Path.Combine(tempDir, "items.json"), "[]");

        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        registry.LoadAll(tempDir);
        logger.Entries.Clear();

        registry.ValidateAgainstEngine(["health", "speed"], ["blood_mage_phoenix"]);

        Assert.Contains(logger.ErrorsAndWarnings, e => e.Message.Contains("missing_race_handler", StringComparison.Ordinal));
        Assert.Contains(logger.ErrorsAndWarnings, e => e.Message.Contains("missing_skill_handler", StringComparison.Ordinal));
        Assert.Contains(logger.ErrorsAndWarnings, e => e.Message.Contains("nonexistent_primitive", StringComparison.Ordinal));
        Assert.Contains(logger.ErrorsAndWarnings, e => e.Message.Contains("bogus_target", StringComparison.Ordinal));
    }

    // --- 2. Config Validation & Clamping ---

    [Fact]
    public void ItemDefinition_ValidateAndSanitize_ClampsNegativeCostAndInvalidEnums()
    {
        var logger = new CapturingLogger();
        var item = new ItemDefinition
        {
            Key = "cursed_orb",
            Cost = -250,
            RequiredLevel = -10,
            MaxCount = -3,
            MaxPerRound = -2,
            BuyMode = (ItemBuyMode)999,
            Duration = (ItemDuration)(-42),
            Chance = 250f
        };

        item.ValidateAndSanitize(logger);

        Assert.Equal(0, item.Cost);
        Assert.Equal(0, item.RequiredLevel);
        Assert.Equal(0, item.MaxCount);
        Assert.Equal(0, item.MaxPerRound);
        Assert.Equal(ItemBuyMode.AliveOnly, item.BuyMode);
        Assert.Equal(ItemDuration.UntilDeath, item.Duration);
        Assert.Equal(100f, item.Chance);
        Assert.NotEmpty(logger.ErrorsAndWarnings);
    }

    [Fact]
    public void RaceDefinition_ValidateAndSanitize_ClampsZeroSkillMaxLevelToOne()
    {
        var logger = new CapturingLogger();
        var race = new RaceDefinition
        {
            Key = "custom_zero",
            Name = "Custom Zero",
            RequiredLevel = -5,
            MaxLevel = -10,
            TeamLimit = -2,
            RestrictTeam = 99,
            Skills =
            {
                new SkillDefinition { Key = "s1", Name = "Skill 1", MaxLevel = 0, RequiredLevel = -3 },
                new SkillDefinition { Key = "s2", Name = "Skill 2", MaxLevel = -4, RequiredLevel = 0 }
            }
        };

        race.ValidateAndSanitize(logger);

        Assert.Equal(0, race.RequiredLevel);
        Assert.Equal(0, race.MaxLevel);
        Assert.Equal(0, race.TeamLimit);
        Assert.Equal(0, race.RestrictTeam);
        Assert.Equal(1, race.Skills[0].MaxLevel);
        Assert.Equal(0, race.Skills[0].RequiredLevel);
        Assert.Equal(1, race.Skills[1].MaxLevel);
        Assert.NotEmpty(logger.ErrorsAndWarnings);
    }

    [Fact]
    public void WcsConfig_ValidateAndSanitize_CoalescesNullStringsAndClampsBotAbilityChance()
    {
        var logger = new CapturingLogger();
        var cfg = new WcsConfig
        {
            DefaultRace = null!,
            DatabaseFile = null!,
            ChatPrefix = null!,
            ServerTag = null!,
            GitHubRepo = null!,
            GitHubToken = null!,
            DefaultMenuType = null!,
            UltimateNotifications = null!,
            AdminSteamIds = null!,
            DefaultBarrelModel = null!,
            DefaultTAgentModel = null!,
            DefaultCtAgentModel = null!,
            XpInterval = 0,
            PrestigeBankBonus = -5,
            PrestigeMax = -1,
            NewPlayerBankBonus = -20,
            BotAbilityChance = 2.5f
        };

        cfg.ValidateAndSanitize(logger);

        Assert.Equal("undead_scourge", cfg.DefaultRace);
        Assert.Equal("wcs2.sqlite", cfg.DatabaseFile);
        Assert.Equal("[WCS]", cfg.ChatPrefix);
        Assert.Equal(string.Empty, cfg.ServerTag);
        Assert.Equal("dAn0id/wcs2", cfg.GitHubRepo);
        Assert.Equal(string.Empty, cfg.GitHubToken);
        Assert.Equal("wasd", cfg.DefaultMenuType);
        Assert.Equal("infobox", cfg.UltimateNotifications);
        Assert.NotNull(cfg.AdminSteamIds);
        Assert.False(string.IsNullOrWhiteSpace(cfg.DefaultBarrelModel));
        Assert.False(string.IsNullOrWhiteSpace(cfg.DefaultTAgentModel));
        Assert.False(string.IsNullOrWhiteSpace(cfg.DefaultCtAgentModel));
        Assert.Equal(1, cfg.XpInterval);
        Assert.Equal(0, cfg.PrestigeBankBonus);
        Assert.Equal(0, cfg.PrestigeMax);
        Assert.Equal(0, cfg.NewPlayerBankBonus);
        Assert.Equal(1f, cfg.BotAbilityChance);

        cfg.BotAbilityChance = -0.25f;
        cfg.ValidateAndSanitize(logger);
        Assert.Equal(0f, cfg.BotAbilityChance);

        cfg.BotAbilityChance = float.NaN;
        cfg.ValidateAndSanitize(logger);
        Assert.Equal(0.15f, cfg.BotAbilityChance);
    }

    // --- 3. PlayerSession + TotalLevel + Prestige Math ---

    [Fact]
    public void PlayerSession_PrestigePreservesTotalLevelForNon32MaxLevelRaces()
    {
        var compactRace = new RaceDefinition
        {
            Key = "compact_race",
            Name = "Compact Race",
            MaxLevel = 0,
            Skills =
            {
                new SkillDefinition { Key = "a", MaxLevel = 5 },
                new SkillDefinition { Key = "b", MaxLevel = 5 },
                new SkillDefinition { Key = "c", MaxLevel = 5 },
                new SkillDefinition { Key = "d", MaxLevel = 5 }
            }
        };
        var epicRace = new RaceDefinition
        {
            Key = "epic_race",
            Name = "Epic Race",
            MaxLevel = 45,
            Skills =
            {
                new SkillDefinition { Key = "a", MaxLevel = 10 },
                new SkillDefinition { Key = "b", MaxLevel = 10 },
                new SkillDefinition { Key = "c", MaxLevel = 10 },
                new SkillDefinition { Key = "d", MaxLevel = 10 }
            }
        };

        Assert.Equal(20, compactRace.GetEffectiveMaxLevel());
        Assert.Equal(45, epicRace.GetEffectiveMaxLevel());

        var raceLookup = new Dictionary<string, RaceDefinition>(StringComparer.OrdinalIgnoreCase)
        {
            [compactRace.Key] = compactRace,
            [epicRace.Key] = epicRace
        };

        var session = new PlayerSession
        {
            SteamId = 76561198000000001UL,
            PlayerName = "PrestigeTester",
            CurrentRaceKey = compactRace.Key,
            IsLoaded = true
        };
        session.RecalculateTotalLevel(key => raceLookup.TryGetValue(key, out var r) ? r.GetEffectiveMaxLevel() : 32);

        var compactProg = session.GetOrCreateRaceProgress(compactRace.Key, initializeAtLevelOne: false);
        compactProg.Level = 20;
        compactProg.Prestige = 0;

        var epicProg = session.GetOrCreateRaceProgress(epicRace.Key, initializeAtLevelOne: false);
        epicProg.Level = 15;
        epicProg.Prestige = 0;

        int totalBeforePrestige = session.TotalLevel;
        Assert.Equal(35, totalBeforePrestige);

        // Prestige compact_race (effective max level = 20, != 32): TotalLevel must not regress
        compactProg.Prestige += 1;
        compactProg.Level = 0;
        compactProg.Xp = 0;
        compactProg.Unused = 0;

        Assert.Equal(totalBeforePrestige, session.TotalLevel);
        Assert.Equal(1, session.TotalPrestige);

        // Level compact_race back up by 6 -> TotalLevel increases by 6
        compactProg.Level = 6;
        Assert.Equal(41, session.TotalLevel);

        // Prestige epic_race (effective max level = 45, != 32) from level 45 -> TotalLevel preserved
        epicProg.Level = 45;
        int totalBeforeEpicPrestige = session.TotalLevel;
        Assert.Equal(71, totalBeforeEpicPrestige);

        epicProg.Prestige += 1;
        epicProg.Level = 0;
        Assert.Equal(totalBeforeEpicPrestige, session.TotalLevel);
        Assert.Equal(2, session.TotalPrestige);

        var (playerRec, _, _) = session.ToDbRecords();
        Assert.Equal(71, playerRec.TotalLevel);
    }

    // --- 4. SqliteWcsRepository End-to-End ---

    [Fact]
    public async Task SqliteWcsRepository_RoundTripsPlayerDataAndClampsLeaderboardLimit()
    {
        string tempDir = CreateTempDir();
        string dbPath = Path.Combine(tempDir, "wcs2_test.sqlite");
        var logger = new CapturingLogger();

        using var repo = new SqliteWcsRepository(dbPath, logger);
        await repo.InitializeAsync();
        Assert.Empty(logger.ErrorsAndWarnings);

        var customRace = new RaceDefinition
        {
            Key = "custom_20",
            Name = "Custom 20",
            Skills =
            {
                new SkillDefinition { Key = "alpha", MaxLevel = 10 },
                new SkillDefinition { Key = "beta", MaxLevel = 10 }
            }
        };
        Assert.Equal(20, customRace.GetEffectiveMaxLevel());

        // Player 1: non-32 race with prestige=2, level=4 => TotalLevel = 44
        var session1 = new PlayerSession
        {
            SteamId = 76561198000000101UL,
            PlayerName = "MidPlayer",
            CurrentRaceKey = customRace.Key,
            BankLevel = 12,
            RestedXp = 350,
            KillRecapEnabled = false,
            IsLoaded = true
        };
        session1.RecalculateTotalLevel(k => k.Equals(customRace.Key, StringComparison.OrdinalIgnoreCase) ? customRace.GetEffectiveMaxLevel() : 32);
        var p1Race = session1.GetOrCreateRaceProgress(customRace.Key, initializeAtLevelOne: false);
        p1Race.Level = 4;
        p1Race.Xp = 55;
        p1Race.Unused = 1;
        p1Race.Prestige = 2;
        session1.SetSkillLevel("alpha", 5);
        session1.SetSkillLevel("beta", 3);

        var (p1Rec, r1Recs, s1Recs) = session1.ToDbRecords();
        Assert.Equal(44, p1Rec.TotalLevel);
        Assert.True(repo.EnqueueSavePlayer(p1Rec, r1Recs, s1Recs));

        // Player 2: top player (TotalLevel = 95)
        var p2Rec = new PlayerRecord
        {
            SteamId = 76561198000000102UL,
            Name = "TopPlayer",
            CurrentRace = "undead_scourge",
            LastConnect = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            BankLevel = 5,
            TotalLevel = 95,
            KillRecapEnabled = true
        };
        var r2Recs = new List<RaceRecord>
        {
            new() { SteamId = p2Rec.SteamId, RaceKey = "undead_scourge", Level = 31, Prestige = 2 }
        };
        Assert.True(repo.EnqueueSavePlayer(p2Rec, r2Recs, Array.Empty<SkillRecord>()));

        // Player 3: low player (TotalLevel = 8)
        var p3Rec = new PlayerRecord
        {
            SteamId = 76561198000000103UL,
            Name = "NewPlayer",
            CurrentRace = "human_alliance",
            LastConnect = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            BankLevel = 15,
            TotalLevel = 8,
            KillRecapEnabled = true
        };
        var r3Recs = new List<RaceRecord>
        {
            new() { SteamId = p3Rec.SteamId, RaceKey = "human_alliance", Level = 8, Prestige = 0 }
        };
        Assert.True(repo.EnqueueSavePlayer(p3Rec, r3Recs, Array.Empty<SkillRecord>()));

        await repo.FlushAsync();

        // Round-trip verification for Player 1
        LoadedPlayerData loaded1 = await repo.LoadPlayerAsync(session1.SteamId);
        Assert.NotNull(loaded1.Player);
        Assert.Equal("MidPlayer", loaded1.Player!.Name);
        Assert.Equal(12, loaded1.Player.BankLevel);
        Assert.Equal(350, loaded1.Player.RestedXp);
        Assert.Equal(44, loaded1.Player.TotalLevel);
        Assert.False(loaded1.Player.KillRecapEnabled);

        RaceRecord loadedRace1 = Assert.Single(loaded1.Races);
        Assert.Equal(customRace.Key, loadedRace1.RaceKey);
        Assert.Equal(4, loadedRace1.Level);
        Assert.Equal(55, loadedRace1.Xp);
        Assert.Equal(1, loadedRace1.Unused);
        Assert.Equal(2, loadedRace1.Prestige);

        var skillMap = loaded1.Skills.ToDictionary(s => s.SkillKey, s => s.Level, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(2, skillMap.Count);
        Assert.Equal(5, skillMap["alpha"]);
        Assert.Equal(3, skillMap["beta"]);

        // Top players ordering & TotalLevel consistency
        List<TopPlayerEntry> topAll = await repo.GetTopPlayersAsync(10);
        Assert.Equal(3, topAll.Count);
        Assert.Equal(p2Rec.SteamId, topAll[0].SteamId);
        Assert.Equal(95, topAll[0].TotalLevel);
        Assert.Equal(session1.SteamId, topAll[1].SteamId);
        Assert.Equal(44, topAll[1].TotalLevel);
        Assert.Equal(2, topAll[1].TotalPrestige);
        Assert.Equal(p3Rec.SteamId, topAll[2].SteamId);
        Assert.Equal(8, topAll[2].TotalLevel);

        // Limit clamping: negative/zero clamped to 1; excessive limit clamped to 100
        List<TopPlayerEntry> negativeLimit = await repo.GetTopPlayersAsync(-10);
        Assert.Single(negativeLimit);
        Assert.Equal(p2Rec.SteamId, negativeLimit[0].SteamId);

        List<TopPlayerEntry> zeroLimit = await repo.GetTopPlayersAsync(0);
        Assert.Single(zeroLimit);
        Assert.Equal(p2Rec.SteamId, zeroLimit[0].SteamId);

        List<TopPlayerEntry> excessiveLimit = await repo.GetTopPlayersAsync(99999);
        Assert.Equal(3, excessiveLimit.Count);

        // Rank query matches persisted TotalLevel
        var (rank, totalPlayers, totalLevel) = await repo.GetPlayerRankAsync(session1.SteamId);
        Assert.Equal(2, rank);
        Assert.Equal(3, totalPlayers);
        Assert.Equal(44, totalLevel);
    }

    // --- 5. Telemetry Challenge Tag Validation ---

    [Theory]
    [InlineData("wcs2v-0123456789ab", true)]
    [InlineData("wcs2v-abcdef012345", true)]
    [InlineData("wcs2v-0123456789ab; quit", false)]
    [InlineData("wcs2v-0123456789ab\" ; rcon_password pwned", false)]
    [InlineData("wcs2v-0123456789ab\nquit", false)]
    [InlineData("wcs2v-0123456789AB", false)]
    [InlineData("wcs2v-012345", false)]
    [InlineData("wcs2v-0123456789abc", false)]
    [InlineData("other-0123456789ab", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TelemetryService_IsValidChallengeTag_AcceptsValidAndRejectsInjection(string? tag, bool expected)
    {
        Assert.Equal(expected, TelemetryService.IsValidChallengeTag(tag));
    }

    // --- 6. Armor Primitive Resolution ---

    [Theory]
    [InlineData(100, 75, "add", 175, 175)]   // Stoneform Plate on full kevlar hits its cap exactly
    [InlineData(0, 75, "add", 175, 75)]      // no kevlar bought: bonus pool only
    [InlineData(160, 75, "add", 175, 175)]   // re-applying on respawn does not stack past the cap
    [InlineData(200, 75, "add", 175, 200)]   // adding does not lower armor already above max_cap
    [InlineData(100, 50, "add", 0, 150)]     // uncapped bonus pool above vanilla 100
    [InlineData(100, 200, "add", 0, 250)]    // engine clamp
    [InlineData(100, 30, "set", 0, 30)]      // set replaces current armor
    [InlineData(100, 300, "set", 200, 200)]  // set respects max_cap
    [InlineData(50, -80, "add", 0, 0)]       // negative amount floors at zero
    public void ArmorPrimitive_ResolveArmor_AddSetAndCaps(int current, int amount, string mode, int maxCap, int expected)
    {
        Assert.Equal(expected, ArmorPrimitive.ResolveArmor(current, amount, mode, maxCap));
    }

    // --- 7. Source2TraceEngine Probe Sanity Validation ---

    private static TraceHitResult ValidFloorLineHit() => new()
    {
        StartPos = new Vector3(0f, 0f, 64f),
        EndPos = new Vector3(0f, 0f, 0f),
        Normal = new Vector3(0f, 0f, 1f),
        HitPosition = new Vector3(0f, 0f, 0f),
        Fraction = 0.2f,
        StartInSolid = false
    };

    private static TraceHitResult ValidClearHullHit() => new()
    {
        StartPos = new Vector3(0f, 0f, 4f),
        EndPos = new Vector3(0f, 0f, 4.25f),
        Normal = Vector3.Zero,
        HitPosition = new Vector3(0f, 0f, 4.25f),
        Fraction = 1.0f,
        StartInSolid = false
    };

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_AcceptsValidFloorHitAndClearHull()
    {
        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: true,
            lineHit: ValidFloorLineHit(),
            hullOk: true,
            hullHit: ValidClearHullHit(),
            out string reason);

        Assert.True(sane);
        Assert.Equal("ok", reason);
    }

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_RejectsMissedFloor()
    {
        var missedFloor = ValidFloorLineHit() with { Fraction = 1.0f };

        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: true,
            lineHit: missedFloor,
            hullOk: true,
            hullHit: ValidClearHullHit(),
            out string reason);

        Assert.False(sane);
        Assert.Contains("fraction", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_RejectsNaNEndPos()
    {
        var nanEndPos = ValidFloorLineHit() with { EndPos = new Vector3(0f, float.NaN, 0f) };

        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: true,
            lineHit: nanEndPos,
            hullOk: true,
            hullHit: ValidClearHullHit(),
            out string reason);

        Assert.False(sane);
        Assert.Contains("EndPos", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_RejectsNonFloorNormal()
    {
        var wallNormal = ValidFloorLineHit() with { Normal = new Vector3(0.98f, 0f, 0.2f) };

        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: true,
            lineHit: wallNormal,
            hullOk: true,
            hullHit: ValidClearHullHit(),
            out string reason);

        Assert.False(sane);
        Assert.Contains("normal", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_RejectsHullStartInSolid()
    {
        var solidHull = ValidClearHullHit() with { StartInSolid = true };

        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: true,
            lineHit: ValidFloorLineHit(),
            hullOk: true,
            hullHit: solidHull,
            out string reason);

        Assert.False(sane);
        Assert.Contains("solid", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Source2TraceEngine_IsProbeResultSane_RejectsFailedTraceCall(bool lineOk, bool hullOk)
    {
        bool sane = Source2TraceEngine.IsProbeResultSane(
            lineOk: lineOk,
            lineHit: ValidFloorLineHit(),
            hullOk: hullOk,
            hullHit: ValidClearHullHit(),
            out string reason);

        Assert.False(sane);
        Assert.Contains("failed", reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Source2TraceEngine_IsProbeResultSane_RejectsLineStartInSolidAndNonFiniteHullFraction()
    {
        var solidLine = ValidFloorLineHit() with { StartInSolid = true };
        Assert.False(Source2TraceEngine.IsProbeResultSane(true, solidLine, true, ValidClearHullHit(), out _));

        var tinyFractionLine = ValidFloorLineHit() with { Fraction = 0.0005f };
        Assert.False(Source2TraceEngine.IsProbeResultSane(true, tinyFractionLine, true, ValidClearHullHit(), out _));

        var nanHullFraction = ValidClearHullHit() with { Fraction = float.NaN };
        Assert.False(Source2TraceEngine.IsProbeResultSane(true, ValidFloorLineHit(), true, nanHullFraction, out _));
    }

    // --- 5. Race statistics (WCS-5) ---

    [Fact]
    public async Task RaceStats_AggregatesFlushesAndPersistsAcrossRepositoryInstances()
    {
        string tempDir = CreateTempDir();
        string dbPath = Path.Combine(tempDir, "wcs2_race_stats.sqlite");
        var logger = new CapturingLogger();

        using (var repo = new SqliteWcsRepository(dbPath, logger))
        {
            await repo.InitializeAsync();
            // Idempotent migration: initializing again must neither fail nor wipe data
            await repo.InitializeAsync();

            var stats = new RaceStatsService(repo);
            stats.RecordPick("undead_scourge");
            stats.RecordPick("undead_scourge");
            stats.RecordPick("orcish_horde");
            stats.RecordKill("undead_scourge");
            stats.RecordKill("undead_scourge");
            stats.RecordKill("undead_scourge");
            stats.RecordDeath("orcish_horde");
            stats.RecordDeath("orcish_horde");
            stats.RecordPick(null);
            stats.RecordKill("");
            stats.RecordDeath("   ");

            var pending = stats.PendingSnapshot();
            Assert.Equal(2, pending.Count);
            Assert.Equal("undead_scourge", pending[0].RaceKey);
            Assert.Equal(2, pending[0].Picks);
            Assert.Equal(3, pending[0].Kills);
            Assert.Equal(0, pending[0].Deaths);
            Assert.Equal(3.0, pending[0].KdRatio);

            stats.Flush();
            Assert.Empty(stats.PendingSnapshot());

            // Second flush accumulates on top of stored rows instead of overwriting
            stats.RecordPick("orcish_horde");
            stats.RecordKill("orcish_horde");
            stats.RecordDeath("undead_scourge");
            stats.Flush();
            await repo.FlushAsync();

            var rows = await repo.GetRaceStatsAsync();
            Assert.Equal(2, rows.Count);
            // Tie on picks (2 each) breaks by kills, so undead_scourge stays first
            Assert.Equal("undead_scourge", rows[0].RaceKey);
            Assert.Equal(2, rows[0].Picks);
            Assert.Equal(3, rows[0].Kills);
            Assert.Equal(1, rows[0].Deaths);
            Assert.Equal(3.0, rows[0].KdRatio);
            Assert.Equal("orcish_horde", rows[1].RaceKey);
            Assert.Equal(2, rows[1].Picks);
            Assert.Equal(1, rows[1].Kills);
            Assert.Equal(2, rows[1].Deaths);
            Assert.Equal(0.5, rows[1].KdRatio);
        }

        // Rows survive a fresh repository instance on the same database file
        using (var repo = new SqliteWcsRepository(dbPath, logger))
        {
            await repo.InitializeAsync();
            var rows = await repo.GetRaceStatsAsync();
            Assert.Equal(2, rows.Count);
            Assert.Equal(4, rows.Sum(r => r.Picks));
            Assert.Equal(4, rows.Sum(r => r.Kills));
            Assert.Equal(3, rows.Sum(r => r.Deaths));
        }

        Assert.Empty(logger.ErrorsAndWarnings);
    }

    [Fact]
    public void RaceStats_FormatTableSortsByPicksAndHandlesEmpty()
    {
        var lines = RaceStatsService.FormatTable(new[]
        {
            new RaceStatsRecord { RaceKey = "orcish_horde", Picks = 2, Kills = 1, Deaths = 2 },
            new RaceStatsRecord { RaceKey = "undead_scourge", Picks = 10, Kills = 7, Deaths = 5 }
        });

        Assert.Equal(3, lines.Count);
        Assert.Contains("race", lines[0]);
        Assert.Contains("K/D", lines[0]);
        Assert.StartsWith("undead_scourge", lines[1]);
        Assert.Contains("1.40", lines[1]);
        Assert.StartsWith("orcish_horde", lines[2]);
        Assert.Contains("0.50", lines[2]);

        var empty = RaceStatsService.FormatTable(Array.Empty<RaceStatsRecord>());
        Assert.Single(empty);
    }
}
