using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-24: Favorite races for !changerace (persistent) and the session
/// recently-played list (max 3).
/// </summary>
public sealed class RaceFavoritesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-favorites-" + Guid.NewGuid().ToString("N"));

    public RaceFavoritesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Fact]
    public void ToggleFavoriteRace_AddsAndRemovesCaseInsensitively()
    {
        var session = new PlayerSession();
        Assert.True(session.ToggleFavoriteRace("undead_scourge"));
        Assert.True(session.ToggleFavoriteRace("human_alliance"));
        Assert.True(session.IsFavoriteRace("UNDEAD_SCOURGE"));
        Assert.Equal("undead_scourge,human_alliance", session.SerializeFavoriteRaceKeys());

        Assert.False(session.ToggleFavoriteRace("Undead_Scourge"));
        Assert.False(session.IsFavoriteRace("undead_scourge"));
        Assert.Equal(new[] { "human_alliance" }, session.FavoriteRaceKeys);
    }

    [Fact]
    public void ParseFavoriteRaceKeys_DropsBlanksAndDuplicates()
    {
        Assert.Empty(PlayerSession.ParseFavoriteRaceKeys(null));
        Assert.Empty(PlayerSession.ParseFavoriteRaceKeys(""));
        Assert.Equal(
            new[] { "orcish_horde", "chronomancer" },
            PlayerSession.ParseFavoriteRaceKeys(" orcish_horde,,ORCISH_HORDE, chronomancer "));
    }

    [Fact]
    public void RecordRecentRace_KeepsDistinctMostRecentThree()
    {
        var session = new PlayerSession();
        session.RecordRecentRace("undead_scourge");
        session.RecordRecentRace("human_alliance");
        session.RecordRecentRace("orcish_horde");
        session.RecordRecentRace("chronomancer");
        Assert.Equal(new[] { "chronomancer", "orcish_horde", "human_alliance" }, session.RecentRaceKeys);

        // Re-playing a race moves it to the front without duplicating it
        session.RecordRecentRace("human_alliance");
        Assert.Equal(new[] { "human_alliance", "chronomancer", "orcish_horde" }, session.RecentRaceKeys);
    }

    [Fact]
    public async Task FavoriteRaces_MigrateLegacyDbAndPersistAcrossReconnect()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");

        // Simulate a v6 database created before favorite_races existed
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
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
                    total_level INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO players (steamid, name) VALUES (76561198000000024, 'LegacyPlayer');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            var loaded = await repo.LoadPlayerAsync(76561198000000024UL);
            Assert.NotNull(loaded.Player);
            Assert.Equal(string.Empty, loaded.Player!.FavoriteRaces);

            loaded.Player.FavoriteRaces = "undead_scourge,chronomancer";
            Assert.True(repo.EnqueueSavePlayer(loaded.Player, Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            await repo.FlushAsync();
        }

        using (var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo2.InitializeAsync(); // idempotent re-run
            var reloaded = await repo2.LoadPlayerAsync(76561198000000024UL);
            Assert.NotNull(reloaded.Player);
            Assert.Equal("undead_scourge,chronomancer", reloaded.Player!.FavoriteRaces);
        }
    }
}
