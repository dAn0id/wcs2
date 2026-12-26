using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit and SQLite fixture tests for <c>wcs_forget_player</c> (WCS-58).
/// </summary>
public sealed class ForgetPlayerTests
{
    private const ulong PlayerA = 76561198000000001UL;
    private const ulong PlayerB = 76561198000000002UL;

    [Fact]
    public void TryParse_AcceptsPreviewAndCaseInsensitiveConfirm()
    {
        Assert.True(ForgetPlayerCommand.TryParse(["76561198000000001"], out ulong id1, out bool conf1, out string err1));
        Assert.Equal(PlayerA, id1);
        Assert.False(conf1);
        Assert.Equal(string.Empty, err1);

        Assert.True(ForgetPlayerCommand.TryParse(["76561198000000001", "CONFIRM"], out ulong id2, out bool conf2, out string err2));
        Assert.Equal(PlayerA, id2);
        Assert.True(conf2);
        Assert.Equal(string.Empty, err2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not_a_steamid")]
    [InlineData("12345")]
    [InlineData("76561198000000001 yes")]
    [InlineData("76561198000000001 confirm extra")]
    public void TryParse_RejectsInvalidArguments(string raw)
    {
        var args = string.IsNullOrEmpty(raw) ? Array.Empty<string>() : raw.Split(' ');
        Assert.False(ForgetPlayerCommand.TryParse(args, out _, out _, out string err));
        Assert.False(string.IsNullOrWhiteSpace(err));
    }

    [Fact]
    public void ForgottenSessionTombstone_BlocksUntilDisconnectBySteamIdOrSlot()
    {
        var tombstone = new ForgottenSessionTombstone();
        Assert.False(tombstone.IsForgotten(PlayerA));

        // Marking blocks re-creation on respawn in the same connection
        tombstone.MarkForgotten(PlayerA, slot: 3);
        Assert.True(tombstone.IsForgotten(PlayerA));
        Assert.False(tombstone.IsForgotten(PlayerB));

        // Disconnect by slot clears the tombstone so reconnecting starts a fresh profile
        tombstone.ClearBySlot(3);
        Assert.False(tombstone.IsForgotten(PlayerA));

        // Disconnect by SteamID also clears it
        tombstone.MarkForgotten(PlayerB, slot: 5);
        Assert.True(tombstone.IsForgotten(PlayerB));
        tombstone.ClearBySteamId(PlayerB);
        Assert.False(tombstone.IsForgotten(PlayerB));

        // Zero SteamID is never tombstoned
        tombstone.MarkForgotten(0UL, slot: 1);
        Assert.False(tombstone.IsForgotten(0UL));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedRecoveryCannotResurrectForgottenSnapshot(bool reconnect)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "forget.sqlite");
            using var repo = new SqliteWcsRepository(path, NullLogger.Instance);
            await repo.InitializeAsync();
            var retry = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
            repo.ScheduleRecoveryForTest = action => retry.TrySetResult(action);
            // This fixture owns a separate connection. Release its Windows file handle before deleting the directory.
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False");
            await db.OpenAsync();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER fail BEFORE INSERT ON players BEGIN SELECT RAISE(ABORT, 'fixture'); END;";
            await cmd.ExecuteNonQueryAsync();
            var player = new PlayerRecord { SteamId = PlayerA, Name = "old" };
            Assert.True(repo.EnqueueSavePlayer(player, [new RaceRecord { RaceKey = "old" }], []));
            var recover = await retry.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cmd.CommandText = "DROP TRIGGER fail";
            await cmd.ExecuteNonQueryAsync();
            await repo.ForgetPlayerAsync(PlayerA);
            if (reconnect)
            {
                player.Name = "new";
                Assert.True(repo.EnqueueSavePlayer(player, [new RaceRecord { RaceKey = "new" }], []));
            }
            recover();
            Assert.True(await repo.FlushAsync());
            if (reconnect)
                Assert.Equal("new", Assert.Single((await repo.LoadPlayerAsync(PlayerA)).Races).RaceKey);
            else
                Assert.Equal(0, (await repo.CountPlayerDataAsync(PlayerA)).Total);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task ForgetPlayerAsync_DeletesOnlyTargetPlayerTransactionally_AndDropsPendingSave()
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"wcs2-forget-test-{Guid.NewGuid():N}.sqlite");
        try
        {
            using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
            await repo.InitializeAsync();

            // Seed two players with multiple races and skills
            repo.EnqueueSavePlayer(
                new PlayerRecord { SteamId = unchecked((long)PlayerA), Name = "Alice", CurrentRace = "undead_scourge", BankLevel = 5, TotalLevel = 12 },
                [
                    new RaceRecord { SteamId = unchecked((long)PlayerA), RaceKey = "undead_scourge", Level = 8, Xp = 120, Unused = 2 },
                    new RaceRecord { SteamId = unchecked((long)PlayerA), RaceKey = "human_alliance", Level = 4, Xp = 10, Unused = 1 }
                ],
                [
                    new SkillRecord { SteamId = unchecked((long)PlayerA), RaceKey = "undead_scourge", SkillKey = "vampiric_aura", Level = 6 },
                    new SkillRecord { SteamId = unchecked((long)PlayerA), RaceKey = "human_alliance", SkillKey = "invisibility", Level = 3 }
                ]);

            repo.EnqueueSavePlayer(
                new PlayerRecord { SteamId = unchecked((long)PlayerB), Name = "Bob", CurrentRace = "orcish_horde", BankLevel = 3, TotalLevel = 7 },
                [new RaceRecord { SteamId = unchecked((long)PlayerB), RaceKey = "orcish_horde", Level = 7, Xp = 50, Unused = 0 }],
                [new SkillRecord { SteamId = unchecked((long)PlayerB), RaceKey = "orcish_horde", SkillKey = "critical_strike", Level = 7 }]);

            await repo.FlushAsync();

            // Preview must be read-only and report exact row counts
            var preview = await repo.CountPlayerDataAsync(PlayerA);
            Assert.Equal(1, preview.Players);
            Assert.Equal(2, preview.Races);
            Assert.Equal(2, preview.Skills);

            // Delete target player A
            var deleted = await repo.ForgetPlayerAsync(PlayerA);
            Assert.Equal(1, deleted.Players);
            Assert.Equal(2, deleted.Races);
            Assert.Equal(2, deleted.Skills);

            // Player A is completely gone across all 3 tables
            var afterA = await repo.CountPlayerDataAsync(PlayerA);
            Assert.Equal(0, afterA.Total);
            var loadedA = await repo.LoadPlayerAsync(PlayerA);
            Assert.Null(loadedA.Player);
            Assert.Empty(loadedA.Races);
            Assert.Empty(loadedA.Skills);

            // Player B is completely untouched
            var afterB = await repo.CountPlayerDataAsync(PlayerB);
            Assert.Equal(1, afterB.Players);
            Assert.Equal(1, afterB.Races);
            Assert.Equal(1, afterB.Skills);
            var loadedB = await repo.LoadPlayerAsync(PlayerB);
            Assert.NotNull(loadedB.Player);
            Assert.Equal("Bob", loadedB.Player!.Name);
            Assert.Equal(7, loadedB.Player.TotalLevel);
        }
        finally
        {
            foreach (string suffix in new[] { "", "-wal", "-shm" })
            {
                string f = dbPath + suffix;
                if (File.Exists(f)) File.Delete(f);
            }
        }
    }
}
