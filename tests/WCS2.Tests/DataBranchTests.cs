using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

// Repository and registry edge behavior: race-stat accumulation/reset, admin
// log filtering, per-race leaderboard ordering, unknown-player queries,
// post-dispose refusal, and registry lookup/validation warnings.
public sealed class DataBranchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),
        "wcs2-data-branch-" + Guid.NewGuid().ToString("N"));

    public DataBranchTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private async Task<SqliteWcsRepository> OpenRepo(string name = "test.sqlite")
    {
        var repo = new SqliteWcsRepository(Path.Combine(_root, name), NullLogger.Instance);
        await repo.InitializeAsync();
        return repo;
    }

    private static PlayerRecord Player(ulong id, string name, int totalLevel = 0) => new()
    {
        SteamId = id, Name = name, CurrentRace = "alpha", TotalLevel = totalLevel
    };

    [Fact]
    public async Task RaceStats_AccumulateAcrossFlushesAndReset()
    {
        using var repo = await OpenRepo();
        Assert.True(repo.EnqueueRaceStats(
        [
            new RaceStatsRecord { RaceKey = "alpha", Picks = 2, Kills = 5, Deaths = 1 },
            new RaceStatsRecord { RaceKey = "beta", Picks = 1, Kills = 0, Deaths = 3 }
        ]));
        Assert.True(await repo.FlushAsync());
        Assert.True(repo.EnqueueRaceStats(
            [new RaceStatsRecord { RaceKey = "alpha", Picks = 1, Kills = 2, Deaths = 2 }]));
        Assert.True(await repo.FlushAsync());

        var stats = await repo.GetRaceStatsAsync();
        Assert.Equal(2, stats.Count);
        var alpha = stats.Single(s => s.RaceKey == "alpha");
        Assert.Equal((3L, 7L, 3L), (alpha.Picks, alpha.Kills, alpha.Deaths));
        Assert.Equal("alpha", stats[0].RaceKey); // most-picked first
        Assert.Equal(7.0 / 3.0, alpha.KdRatio, 3);

        Assert.True(repo.EnqueueResetRaceStats());
        Assert.True(await repo.FlushAsync());
        Assert.Empty(await repo.GetRaceStatsAsync());
        // Reset is idempotent on an empty table.
        Assert.True(repo.EnqueueResetRaceStats());
        Assert.True(await repo.FlushAsync());
        Assert.Empty(await repo.GetRaceStatsAsync());
    }

    [Fact]
    public async Task AdminLogs_FilterByActionAndLimitNewestFirst()
    {
        using var repo = await OpenRepo();
        for (int i = 0; i < 5; i++)
        {
            Assert.True(repo.EnqueueAdminLog(new AdminLogRecord
            {
                TimestampUtc = 1_700_000_000 + i,
                AdminSteamId = 42, AdminName = "Admin",
                Action = i % 2 == 0 ? "give_xp" : "set_level",
                TargetSteamId = 100 + (ulong)i, Details = $"entry {i}"
            }));
        }
        Assert.True(await repo.FlushAsync());

        var all = await repo.GetRecentAdminLogsAsync(limit: 3);
        Assert.Equal(3, all.Count);
        Assert.Equal("entry 4", all[0].Details); // newest first
        var filtered = await repo.GetRecentAdminLogsAsync(limit: 20, actionFilter: "give_xp");
        Assert.Equal(3, filtered.Count);
        Assert.All(filtered, e => Assert.Equal("give_xp", e.Action));
        Assert.Empty(await repo.GetRecentAdminLogsAsync(limit: 20, actionFilter: "no_such_action"));
    }

    [Fact]
    public async Task TopPlayersByRace_OrdersByPrestigeThenLevelThenXp()
    {
        using var repo = await OpenRepo();
        void Save(ulong id, string name, int prestige, int level, int xp)
            => Assert.True(repo.EnqueueSavePlayer(Player(id, name),
                [new RaceRecord { SteamId = id, RaceKey = "alpha", Prestige = prestige, Level = level, Xp = xp }],
                []));
        Save(1, "Low", prestige: 0, level: 50, xp: 999);
        Save(2, "HighPrestige", prestige: 2, level: 1, xp: 0);
        Save(3, "MidXp", prestige: 1, level: 10, xp: 500);
        Save(4, "MidLevel", prestige: 1, level: 20, xp: 0);
        Assert.True(await repo.FlushAsync());

        var top = await repo.GetTopPlayersByRaceAsync("alpha", limit: 10);
        Assert.Equal(["HighPrestige", "MidLevel", "MidXp", "Low"], top.Select(t => t.Name));
        Assert.Empty(await repo.GetTopPlayersByRaceAsync("no_such_race"));
        Assert.Equal(2, (await repo.GetTopPlayersByRaceAsync("alpha", limit: 2)).Count);
    }

    [Fact]
    public async Task UnknownPlayer_LoadRankAndCountAreEmpty()
    {
        using var repo = await OpenRepo();
        var loaded = await repo.LoadPlayerAsync(999_999);
        Assert.Null(loaded.Player);
        Assert.Empty(loaded.Races);
        Assert.Empty(loaded.Skills);
        // Unknown player ranks as a fresh level-0 player: rank 1 of (at least) 1.
        var (rank, total, level) = await repo.GetPlayerRankAsync(999_999);
        Assert.Equal((1, 1, 0), (rank, total, level));
        var counts = await repo.CountPlayerDataAsync(999_999);
        Assert.Equal(0, counts.Total);
    }

    [Fact]
    public async Task SaveAndReload_PreservesPreferencesAndAllocations()
    {
        using var repo = await OpenRepo();
        var player = Player(7, "Seven", totalLevel: 12);
        player.BankLevel = 3;
        player.RestedXp = 250;
        player.UltimateNotifications = "chat";
        player.UltimateSounds = false;
        player.FavoriteRaces = "alpha,beta";
        Assert.True(repo.EnqueueSavePlayer(player,
            [new RaceRecord { SteamId = 7, RaceKey = "alpha", Level = 12, Xp = 40, Unused = 2, Prestige = 1 }],
            [new SkillRecord { SteamId = 7, RaceKey = "alpha", SkillKey = "vigor", Level = 4 }]));
        Assert.True(await repo.FlushAsync());

        var loaded = await repo.LoadPlayerAsync(7);
        Assert.NotNull(loaded.Player);
        Assert.Equal("Seven", loaded.Player!.Name);
        Assert.Equal(3, loaded.Player.BankLevel);
        Assert.Equal(250, loaded.Player.RestedXp);
        Assert.Equal("chat", loaded.Player.UltimateNotifications);
        Assert.False(loaded.Player.UltimateSounds);
        Assert.Equal("alpha,beta", loaded.Player.FavoriteRaces);
        var race = Assert.Single(loaded.Races);
        Assert.Equal((12, 40, 2, 1), (race.Level, race.Xp, race.Unused, race.Prestige));
        Assert.Equal(4, Assert.Single(loaded.Skills).Level);

        var counts = await repo.CountPlayerDataAsync(7);
        Assert.Equal((1, 1, 1), (counts.Players, counts.Races, counts.Skills));
    }

    [Fact]
    public async Task DisposedRepository_RefusesWritesAndFlush()
    {
        var repo = await OpenRepo();
        repo.Dispose();
        Assert.False(repo.EnqueueSavePlayer(Player(1, "One"), [], []));
        Assert.False(repo.EnqueueRaceStats([new RaceStatsRecord { RaceKey = "alpha", Picks = 1 }]));
        Assert.False(repo.EnqueueResetRaceStats());
        Assert.False(repo.EnqueueAdminLog(new AdminLogRecord { Action = "x" }));
        Assert.False(await repo.FlushAsync());
        repo.Dispose(); // double dispose is safe
    }

    [Fact]
    public void RaceStats_KdRatioFloorsDeathsAtOne()
    {
        Assert.Equal(5.0, new RaceStatsRecord { Kills = 5, Deaths = 0 }.KdRatio);
        Assert.Equal(0.0, new RaceStatsRecord { Kills = 0, Deaths = 0 }.KdRatio);
    }

    // --- RaceRegistry lookups & engine validation ---

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Warnings { get; } = [];
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex,
            Func<TState, Exception?, string> formatter)
        {
            if (level >= LogLevel.Warning) Warnings.Add(formatter(state, ex));
        }
        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private string WriteConfig(string raceJson, string itemsJson = "[]")
    {
        string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "races"));
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """{"default_race":"alpha"}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), itemsJson);
        File.WriteAllText(Path.Combine(dir, "races", "alpha.json"), raceJson);
        return dir;
    }

    [Fact]
    public void Registry_LookupsTrimAndRejectBlankKeys()
    {
        string dir = WriteConfig(
            """{"key":"alpha","name":"Alpha","skills":[]}""",
            """[{"key":"boots","name":"Boots","cost":100,"actions":[]}]""");
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(dir);
        Assert.NotNull(registry.GetRace(" alpha "));
        Assert.Null(registry.GetRace(null));
        Assert.Null(registry.GetRace("  "));
        Assert.Null(registry.GetRace("missing"));
        Assert.NotNull(registry.GetItem("boots"));
        Assert.Null(registry.GetItem(null));
        Assert.Null(registry.GetItem("missing"));
        Assert.Equal("alpha", registry.GetDefaultRace("missing")!.Key); // falls back to first
        Assert.Equal("alpha", registry.GetDefaultRace("alpha")!.Key);
    }

    [Fact]
    public void Registry_ValidateAgainstEngine_WarnsOnUnknownRefs()
    {
        string dir = WriteConfig("""
        {
          "key": "alpha", "name": "Alpha", "custom_handler": "no_such_handler",
          "spawn_actions": [{ "type": "no_such_primitive", "target": "nowhere" }],
          "skills": [{
            "key": "vigor", "name": "Vigor", "max_level": 4,
            "custom_handler": "also_missing",
            "actions": [{ "type": "health", "target": "self" }]
          }]
        }
        """, """[{"key":"boots","name":"Boots","cost":100,"actions":[{"type":"bogus_item_action"}]}]""");
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        registry.LoadAll(dir);
        logger.Warnings.Clear();
        registry.ValidateAgainstEngine(["health"], ["blood_mage_phoenix"]);
        Assert.Contains(logger.Warnings, w => w.Contains("no_such_handler"));
        Assert.Contains(logger.Warnings, w => w.Contains("also_missing"));
        Assert.Contains(logger.Warnings, w => w.Contains("no_such_primitive"));
        Assert.Contains(logger.Warnings, w => w.Contains("nowhere"));
        Assert.Contains(logger.Warnings, w => w.Contains("bogus_item_action"));
    }

    [Fact]
    public void Registry_ValidateAgainstEngine_CleanConfigIsSilent()
    {
        string dir = WriteConfig("""
        {
          "key": "alpha", "name": "Alpha",
          "skills": [{
            "key": "vigor", "name": "Vigor", "max_level": 4,
            "actions": [{ "type": "health", "target": "self" }]
          }]
        }
        """);
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        registry.LoadAll(dir);
        logger.Warnings.Clear();
        registry.ValidateAgainstEngine(["health"], []);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task DisposedRepository_QueriesReturnEmptyAndForgetThrows()
    {
        var repo = await OpenRepo();
        repo.Dispose();
        Assert.Empty(await repo.GetTopPlayersAsync());
        Assert.Empty(await repo.GetTopPlayersByRaceAsync("alpha"));
        Assert.Empty(await repo.GetTopPlayersByRaceAsync("  "));
        Assert.Empty(await repo.GetRaceStatsAsync());
        Assert.Empty(await repo.GetRecentAdminLogsAsync());
        Assert.Equal((1, 1, 0), await repo.GetPlayerRankAsync(1));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => repo.ForgetPlayerAsync(1));
    }

    [Fact]
    public async Task RaceStats_BlankAndZeroDeltasAreRejected()
    {
        using var repo = await OpenRepo();
        Assert.False(repo.EnqueueRaceStats(
        [
            new RaceStatsRecord { RaceKey = "  ", Picks = 1 },
            new RaceStatsRecord { RaceKey = "alpha" } // all-zero delta
        ]));
        Assert.True(await repo.FlushAsync());
        Assert.Empty(await repo.GetRaceStatsAsync());
        Assert.Empty(await repo.GetTopPlayersByRaceAsync(""));
    }

    [Fact]
    public void XpMultiplier_StatusReportsRemainingAndExpiry()
    {
        var state = new XpMultiplierState();
        var now = DateTimeOffset.UtcNow;
        Assert.Equal((1.0f, (TimeSpan?)null), state.GetStatus(now));
        state.Set(2.0f, durationMinutes: 30, now);
        var (multiplier, remaining) = state.GetStatus(now.AddMinutes(10));
        Assert.Equal(2.0f, multiplier);
        Assert.Equal(TimeSpan.FromMinutes(20), remaining);
        // Past expiry the status collapses back to 1.0x with no remaining time.
        var (expiredMultiplier, expiredRemaining) = state.GetStatus(now.AddMinutes(31));
        Assert.Equal(1.0f, expiredMultiplier);
        Assert.Null(expiredRemaining);
    }

    [Fact]
    public void Registry_MissingDefaultsAreGracefulNoOps()
    {
        string moduleDir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(moduleDir);
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.EnsureConfigsSeeded(moduleDir); // no defaults/ dir: no-op, no throw
        Assert.False(Directory.Exists(Path.Combine(moduleDir, "configs")));
        Assert.False(registry.PatchWcsJsonWithMissingDefaults(moduleDir, "marker", out var added, out var error));
        Assert.Empty(added);
        Assert.Contains("bundled default wcs.json not found", error);
        var diff = new RaceRegistry.DefaultConfigDiff(
            "races/alpha.json", "alpha", Path.Combine(moduleDir, "missing.json"),
            Path.Combine(moduleDir, "configs", "races", "alpha.json"), IsNew: true);
        Assert.False(registry.InstallDefaultConfig(moduleDir, diff));
        Assert.Equal(0, registry.InstallAllDefaultConfigs(moduleDir));
    }

    [Fact]
    public void Registry_PatchReportsMissingLiveConfig()
    {
        string moduleDir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        string defaults = Path.Combine(moduleDir, "defaults", "configs");
        Directory.CreateDirectory(defaults);
        File.WriteAllText(Path.Combine(defaults, "wcs.json"), """{"default_race":"alpha"}""");
        var registry = new RaceRegistry(NullLogger.Instance);
        Assert.False(registry.PatchWcsJsonWithMissingDefaults(moduleDir, "marker", out _, out var error));
        Assert.Contains("live configs/wcs.json not found", error);
    }

    [Fact]
    public void ValidateConfigDirectory_WarnsOnDisabledOnlyBotExcludedAndMapRestrictions()
    {
        string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "races"));
        File.WriteAllText(Path.Combine(dir, "wcs.json"), """
        {
          "default_race": "alpha",
          "bot_excluded_races": ["ghost_race"],
          "map_race_restrictions": { "aim_": ["phantom_race"] }
        }
        """);
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(dir, "races", "alpha.json"),
            """{"key":"alpha","name":"Alpha","enabled":false,"skills":[]}""");
        var report = RaceRegistry.ValidateConfigDirectory(dir, ["health"], []);
        var lines = report.FormatLines();
        Assert.Contains(lines, l => l.Contains("disabled (enabled=false)"));
        Assert.Contains(lines, l => l.Contains("ghost_race"));
        Assert.Contains(lines, l => l.Contains("phantom_race"));
    }
}
