using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-60: legacy-schema migration fixtures for <see cref="SqliteWcsRepository.InitializeAsync"/>.
///
/// The legacy schema below is derived from the idempotent ALTER chain in
/// <c>InitializeAsync</c>: an old database is missing exactly the columns that
/// chain adds later — on <c>players</c>: <c>ultimate_notifications</c>,
/// <c>ultimate_sounds</c>, <c>menu_select_key</c>, <c>kill_recap_enabled</c>,
/// <c>shop_auto_buy</c>, <c>spawn_text_enabled</c>, <c>spectator_info_enabled</c>,
/// <c>favorite_races</c> and <c>total_level</c>; on <c>races</c>: <c>prestige</c>.
/// Everything else (including <c>bank_level</c>, <c>rested_xp</c>,
/// <c>menu_type</c> and <c>inspect_ultimate</c>) already existed, because no
/// migration adds it. A second fixture covers the intermediate state where
/// <c>races.prestige</c> already exists but <c>players.total_level</c> does not,
/// so the backfill's <c>level + prestige * 32</c> formula is exercised with
/// non-zero prestige (in the oldest schema prestige can only default to 0).
/// </summary>
public sealed class LegacySchemaMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-legacy-migration-" + Guid.NewGuid().ToString("N"));

    public LegacySchemaMigrationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private static void Execute(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static List<string> Columns(string dbPath, string table)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}');";
        using var reader = cmd.ExecuteReader();
        var cols = new List<string>();
        while (reader.Read())
            cols.Add(reader.GetString(0));
        return cols;
    }

    private static List<string> Rows(string dbPath, string sql)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            var cells = new string[reader.FieldCount];
            for (int i = 0; i < reader.FieldCount; i++)
                cells[i] = reader.IsDBNull(i) ? "<null>" : Convert.ToString(reader.GetValue(i)) ?? string.Empty;
            rows.Add(string.Join("|", cells));
        }
        return rows;
    }

    private static string Scalar(string dbPath, string sql) => Rows(dbPath, sql).Single();

    [Fact]
    public async Task InitializeAsync_OldestLegacySchema_AddsColumnsPreservesDataAndIsIdempotent()
    {
        string dbPath = Path.Combine(_root, "legacy-oldest.sqlite");
        Execute(dbPath, """
            CREATE TABLE players (
                steamid INTEGER PRIMARY KEY,
                name TEXT NOT NULL DEFAULT '',
                current_race TEXT NOT NULL DEFAULT 'undead_scourge',
                lastconnect INTEGER NOT NULL DEFAULT 0,
                bank_level INTEGER NOT NULL DEFAULT 0,
                rested_xp INTEGER NOT NULL DEFAULT 0,
                menu_type TEXT NOT NULL DEFAULT 'wasd',
                inspect_ultimate INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE races (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                xp INTEGER NOT NULL DEFAULT 0,
                level INTEGER NOT NULL DEFAULT 0,
                unused INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key)
            );
            CREATE TABLE skills (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                skill_key TEXT NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key, skill_key)
            );
            INSERT INTO players VALUES
                (76561198000000001, 'Alice', 'night_elves', 1700000001, 7, 123, 'wasd', 1),
                (76561198000000002, 'Bob', 'undead_scourge', 1700000002, 0, 0, 'chat', 0);
            INSERT INTO races VALUES
                (76561198000000001, 'night_elves', 40, 12, 2),
                (76561198000000001, 'undead_scourge', 5, 3, 0);
            INSERT INTO skills VALUES
                (76561198000000001, 'night_elves', 'thorns', 4),
                (76561198000000001, 'night_elves', 'evasion', 2),
                (76561198000000001, 'undead_scourge', 'vampiric_aura', 1);
            """);

        var playersBefore = Rows(dbPath,
            "SELECT steamid, name, current_race, lastconnect, bank_level, rested_xp, menu_type, inspect_ultimate FROM players ORDER BY steamid;");
        var racesBefore = Rows(dbPath,
            "SELECT steamid, race_key, xp, level, unused FROM races ORDER BY steamid, race_key;");
        var skillsBefore = Rows(dbPath,
            "SELECT steamid, race_key, skill_key, level FROM skills ORDER BY steamid, race_key, skill_key;");

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        // Every migrated column now exists.
        var playerCols = Columns(dbPath, "players");
        foreach (string col in new[]
        {
            "ultimate_notifications", "ultimate_sounds", "menu_select_key",
            "kill_recap_enabled", "shop_auto_buy", "spawn_text_enabled",
            "spectator_info_enabled", "favorite_races", "total_level"
        })
            Assert.Contains(col, playerCols);
        Assert.Contains("prestige", Columns(dbPath, "races"));

        // Pre-existing data is byte-for-byte the same in the original columns.
        Assert.Equal(playersBefore, Rows(dbPath,
            "SELECT steamid, name, current_race, lastconnect, bank_level, rested_xp, menu_type, inspect_ultimate FROM players ORDER BY steamid;"));
        Assert.Equal(racesBefore, Rows(dbPath,
            "SELECT steamid, race_key, xp, level, unused FROM races ORDER BY steamid, race_key;"));
        Assert.Equal(skillsBefore, Rows(dbPath,
            "SELECT steamid, race_key, skill_key, level FROM skills ORDER BY steamid, race_key, skill_key;"));

        // New columns carry their documented defaults; prestige defaults to 0.
        Assert.Equal("1|1|F|1|0|1|1||15", Scalar(dbPath,
            "SELECT ultimate_notifications = '', ultimate_sounds, menu_select_key, kill_recap_enabled, " +
            "shop_auto_buy, spawn_text_enabled, spectator_info_enabled, favorite_races, total_level " +
            "FROM players WHERE steamid = 76561198000000001;"));
        Assert.Equal("0", Scalar(dbPath, "SELECT COALESCE(SUM(prestige), -1) FROM races;"));
        // WCS-57 mastery columns default to 0 on migrated rows.
        Assert.Equal("0|0", Scalar(dbPath,
            "SELECT COALESCE(SUM(mastery_kills), -1) || '|' || COALESCE(SUM(mastery_tier), -1) FROM races;"));

        // total_level backfill: Alice 12 + 3 (prestige 0), Bob has no races -> 0.
        Assert.Equal("15", Scalar(dbPath,
            "SELECT total_level FROM players WHERE steamid = 76561198000000001;"));
        Assert.Equal("0", Scalar(dbPath,
            "SELECT total_level FROM players WHERE steamid = 76561198000000002;"));

        // Tables added by the current schema and the version stamp exist.
        Assert.Equal("13", Scalar(dbPath,
            "SELECT value FROM settings WHERE setting = 'schema_version';"));
        Assert.Contains("quest_date", playerCols);
        Assert.Contains("quest_progress", playerCols);
        foreach (string table in new[] { "settings", "race_stats", "admin_log" })
            Assert.NotEmpty(Columns(dbPath, table));

        // The migrated profile loads through the normal read path.
        var loaded = await repo.LoadPlayerAsync(76561198000000001UL);
        Assert.NotNull(loaded.Player);
        Assert.Equal("Alice", loaded.Player!.Name);
        Assert.Equal(2, loaded.Races.Count);
        Assert.Equal(3, loaded.Skills.Count);

        // Second run is idempotent: no column errors, data and backfill unchanged.
        var snapshot = Rows(dbPath, "SELECT * FROM players ORDER BY steamid;")
            .Concat(Rows(dbPath, "SELECT * FROM races ORDER BY steamid, race_key;"))
            .Concat(Rows(dbPath, "SELECT * FROM skills ORDER BY steamid, race_key, skill_key;"))
            .ToList();
        await repo.InitializeAsync();
        var afterSecond = Rows(dbPath, "SELECT * FROM players ORDER BY steamid;")
            .Concat(Rows(dbPath, "SELECT * FROM races ORDER BY steamid, race_key;"))
            .Concat(Rows(dbPath, "SELECT * FROM skills ORDER BY steamid, race_key, skill_key;"))
            .ToList();
        Assert.Equal(snapshot, afterSecond);
    }

    [Fact]
    public async Task PrestigeCreditSurvivesMigrationAndLaterResets()
    {
        string path = Path.Combine(_root, "credit.sqlite");
        using (var initial = new SqliteWcsRepository(path, NullLogger.Instance))
            await initial.InitializeAsync();
        Execute(path, """
            ALTER TABLE races DROP COLUMN prestige_levels;
            INSERT INTO players (steamid, name, total_level) VALUES (42, 'Test', 2420);
            INSERT INTO races (steamid, race_key, prestige, prestige_granted)
                VALUES (42,'human_alliance',2,5),(42,'custom',1,0);
            """);
        using var repo = new SqliteWcsRepository(path, NullLogger.Instance, k => k == "custom" ? 20 : 32);
        await repo.InitializeAsync();
        Assert.Equal(84, Assert.Single(await repo.GetTopPlayersAsync()).TotalLevel);
        var session = new WCS2.Core.PlayerSession { SteamId = 43, CurrentRaceKey = "human_alliance" };
        foreach (int level in new[] { 32, 32, 40 })
        {
            session.CurrentProgress.Level = level;
            int before = session.TotalLevel;
            session.CurrentProgress.CompletePrestige();
            Assert.Equal(before, session.TotalLevel);
        }
        var snapshot = session.ToDbRecords();
        Assert.True(repo.EnqueueSavePlayer(snapshot.Player, snapshot.Races, snapshot.Skills));
        Assert.True(await repo.FlushAsync());
        await repo.InitializeAsync();
        Assert.Equal(104, Assert.Single((await repo.LoadPlayerAsync(43)).Races).PrestigeLevels);
    }

    [Fact]
    public async Task InitializeAsync_IntermediateSchemaWithPrestige_BackfillsTotalLevelWithPrestigeBonus()
    {
        string dbPath = Path.Combine(_root, "legacy-intermediate.sqlite");
        Execute(dbPath, """
            CREATE TABLE players (
                steamid INTEGER PRIMARY KEY,
                name TEXT NOT NULL DEFAULT '',
                current_race TEXT NOT NULL DEFAULT 'undead_scourge',
                lastconnect INTEGER NOT NULL DEFAULT 0,
                bank_level INTEGER NOT NULL DEFAULT 0,
                rested_xp INTEGER NOT NULL DEFAULT 0,
                menu_type TEXT NOT NULL DEFAULT 'wasd',
                menu_select_key TEXT NOT NULL DEFAULT 'F',
                inspect_ultimate INTEGER NOT NULL DEFAULT 0,
                ultimate_notifications TEXT NOT NULL DEFAULT '',
                ultimate_sounds INTEGER NOT NULL DEFAULT 1,
                kill_recap_enabled INTEGER NOT NULL DEFAULT 1,
                shop_auto_buy INTEGER NOT NULL DEFAULT 0,
                spawn_text_enabled INTEGER NOT NULL DEFAULT 1,
                spectator_info_enabled INTEGER NOT NULL DEFAULT 1,
                favorite_races TEXT NOT NULL DEFAULT ''
            );
            CREATE TABLE races (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                xp INTEGER NOT NULL DEFAULT 0,
                level INTEGER NOT NULL DEFAULT 0,
                unused INTEGER NOT NULL DEFAULT 0,
                prestige INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key)
            );
            CREATE TABLE skills (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                skill_key TEXT NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key, skill_key)
            );
            INSERT INTO players (steamid, name, current_race, favorite_races)
                VALUES (76561198000000003, 'Carol', 'chronomancer', 'chronomancer,night_elves');
            INSERT INTO races VALUES
                (76561198000000003, 'chronomancer', 10, 20, 1, 2),
                (76561198000000003, 'night_elves', 0, 5, 0, 1);
            """);

        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        Assert.Contains("total_level", Columns(dbPath, "players"));
        // (20 + 2*32) + (5 + 1*32) = 84 + 37 = 121; existing settings survive.
        Assert.Equal("121|chronomancer,night_elves", Scalar(dbPath,
            "SELECT total_level, favorite_races FROM players WHERE steamid = 76561198000000003;"));
        Assert.Equal("2|1", Scalar(dbPath,
            "SELECT (SELECT prestige FROM races WHERE race_key = 'chronomancer'), " +
            "(SELECT prestige FROM races WHERE race_key = 'night_elves');"));

        await repo.InitializeAsync();
        Assert.Equal("121", Scalar(dbPath,
            "SELECT total_level FROM players WHERE steamid = 76561198000000003;"));
    }
}
