using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-33: Unit tests for the spectator race/level info line (default on, !settings opt-out,
/// formatting, gate) and SQLite migration/persistence of spectator_info_enabled.
/// </summary>
public sealed class SpectatorInfoTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-spectator-" + Guid.NewGuid().ToString("N"));

    public SpectatorInfoTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Theory]
    [InlineData(true, false, false, false, true)]   // Default on, human spectating human, no menu
    [InlineData(false, false, false, false, false)] // Player opted out in !settings
    [InlineData(true, true, false, false, false)]   // Spectator is a bot
    [InlineData(true, false, true, false, false)]   // Target is a bot
    [InlineData(true, false, false, true, false)]   // Menu open -> suppressed
    public void ShouldShowSpectatorInfo_RespectsOptOutBotsAndMenu(
        bool playerEnabled, bool spectatorIsBot, bool targetIsBot, bool menuOpen, bool expected)
    {
        Assert.Equal(expected,
            ProgressionService.ShouldShowSpectatorInfo(playerEnabled, spectatorIsBot, targetIsBot, menuOpen));
    }

    [Fact]
    public void FormatSpectatorInfo_ShowsNameRaceLevelAndPrestigeOnlyWhenPresent()
    {
        Assert.Equal("Spectating Anna — Orcish Horde Lv. 12",
            ProgressionService.FormatSpectatorInfo("Anna", "Orcish Horde", 12, 0));
        Assert.Equal("Spectating Anna — Orcish Horde Lv. 12 ★2",
            ProgressionService.FormatSpectatorInfo("Anna", "Orcish Horde", 12, 2));
        Assert.Equal("Spectating Bo — Trickster Lv. 0",
            ProgressionService.FormatSpectatorInfo("Bo", "Trickster", -3, 0));
    }

    [Fact]
    public async Task SpectatorInfoEnabled_MigratesLegacyDbWithDefaultTrueAndPersistsOptOut()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");

        // Simulate a pre-WCS-33 database without spectator_info_enabled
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
                    favorite_races TEXT NOT NULL DEFAULT '',
                    total_level INTEGER NOT NULL DEFAULT 0
                );
                INSERT INTO players (steamid, name) VALUES (76561198000000033, 'LegacyPlayer');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // First boot migrates idempotently; legacy player defaults to SpectatorInfoEnabled = true
        using (var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo.InitializeAsync();
            var loaded = await repo.LoadPlayerAsync(76561198000000033UL);
            Assert.NotNull(loaded.Player);
            Assert.True(loaded.Player!.SpectatorInfoEnabled);

            loaded.Player.SpectatorInfoEnabled = false;
            Assert.True(repo.EnqueueSavePlayer(loaded.Player, Array.Empty<RaceRecord>(), Array.Empty<SkillRecord>()));
            await repo.FlushAsync();
        }

        using (var repo2 = new SqliteWcsRepository(dbPath, NullLogger.Instance))
        {
            await repo2.InitializeAsync(); // idempotent re-run
            var reloaded = await repo2.LoadPlayerAsync(76561198000000033UL);
            Assert.NotNull(reloaded.Player);
            Assert.False(reloaded.Player!.SpectatorInfoEnabled);
        }
    }
}
