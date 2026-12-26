using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-17: Unit tests for per-player SpawnTextEnabled opt-out gate and SQLite migration/persistence.
/// </summary>
public sealed class SpawnTextSettingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-spawntext-" + Guid.NewGuid().ToString("N"));

    public SpawnTextSettingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Theory]
    [InlineData(true, true, 0, 20, true)]    // Default: global on, player on, below threshold
    [InlineData(true, true, 19, 20, true)]   // Just below threshold
    [InlineData(true, true, 20, 20, false)]  // At threshold -> hidden
    [InlineData(true, true, 35, 20, false)]  // Above threshold -> hidden
    [InlineData(true, false, 0, 20, false)]  // Player opted out in !settings -> hidden
    [InlineData(false, true, 0, 20, false)]  // Global master switch off -> hidden
    [InlineData(false, false, 0, 20, false)] // Both off -> hidden
    public void ShouldShowSpawnText_RespectsGlobalPlayerAndLevelThreshold(
        bool globalEnabled,
        bool playerEnabled,
        int totalLevel,
        int disableLevel,
        bool expected)
    {
        Assert.Equal(expected, ProgressionService.ShouldShowSpawnText(globalEnabled, playerEnabled, totalLevel, disableLevel));
    }

    [Fact]
    public async Task PlayerPreferences_MigrateLegacyDbAndPersistSpawnAndSoundSettings()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");

        // Simulate a v5 database created before spawn_text_enabled existed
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
                    total_level INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO players (steamid, name) VALUES (76561198000000017, 'LegacyPlayer');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // First boot migrates schema idempotently; legacy player defaults to SpawnTextEnabled = true
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            var loaded = await repo.LoadPlayerAsync(76561198000000017UL);
            Assert.NotNull(loaded.Player);
            Assert.True(loaded.Player!.ItemHudEnabled);
            Assert.True(loaded.Player!.SpawnTextEnabled);

            // Player explicitly opts out in !settings
            Assert.True(loaded.Player.SkillSounds);
            Assert.Null(loaded.Player.SkillSoundVolume);
            Assert.Equal(3, loaded.Player.EffectQuality);
            loaded.Player.EffectQuality = 1;
            loaded.Player.SkillSounds = false;
            loaded.Player.SkillSoundVolume = 40;
            loaded.Player.UltimateSounds = false;
            loaded.Player.ItemHudEnabled = false;
            loaded.Player.SpawnTextEnabled = false;
            Assert.True(repo.EnqueueSavePlayer(loaded.Player, Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            await repo.FlushAsync();
        }

        // Fresh repository instance (reconnect / restart) preserves opt-out
        using (var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo2.InitializeAsync(); // idempotent re-run
            var reloaded = await repo2.LoadPlayerAsync(76561198000000017UL);
            Assert.NotNull(reloaded.Player);
            Assert.False(reloaded.Player!.SkillSounds);
            Assert.Equal(1, reloaded.Player.EffectQuality);
            Assert.Equal(40, reloaded.Player.SkillSoundVolume);
            Assert.False(reloaded.Player.UltimateSounds);
            Assert.False(reloaded.Player!.ItemHudEnabled);
            Assert.False(reloaded.Player!.SpawnTextEnabled);

            reloaded.Player.SkillSoundVolume = null;
            Assert.True(repo2.EnqueueSavePlayer(reloaded.Player, Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            await repo2.FlushAsync();
            var inherited = await repo2.LoadPlayerAsync(76561198000000017UL);
            Assert.NotNull(inherited.Player);
            Assert.Null(inherited.Player.SkillSoundVolume);
        }
    }
}
