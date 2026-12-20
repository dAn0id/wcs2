using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

public sealed class DailyQuestTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "wcs2-quest-" + Guid.NewGuid().ToString("N"));

    public DailyQuestTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void AllFourObjectivesRequiredForCompletion_AndPaysStrictlyOncePerUtcDay()
    {
        var day1 = new DateTime(2026, 12, 20, 14, 0, 0, DateTimeKind.Utc);
        var q = new DailyQuestProgress();

        for (int i = 0; i < 5; i++)
        {
            var (changed, done) = q.RecordEvent(DailyQuestEvent.HeadshotKill, day1);
            Assert.True(changed);
            Assert.False(done);
        }
        // Extra headshots beyond target do not change state
        Assert.Equal((false, false), q.RecordEvent(DailyQuestEvent.HeadshotKill, day1));

        Assert.Equal((true, false), q.RecordEvent(DailyQuestEvent.ObjectivePlantOrDefuse, day1));

        for (int i = 0; i < 5; i++)
            Assert.Equal((true, false), q.RecordEvent(DailyQuestEvent.Assist, day1));

        // Final objective completes the quest
        Assert.Equal((true, true), q.RecordEvent(DailyQuestEvent.KnifeKill, day1));
        Assert.True(q.Completed);

        // Further events on the same day cannot complete again
        Assert.Equal((false, false), q.RecordEvent(DailyQuestEvent.KnifeKill, day1.AddHours(2)));

        // Next UTC day resets all counters and allows completion again
        var day2 = day1.AddDays(1);
        Assert.Equal((true, false), q.RecordEvent(DailyQuestEvent.KnifeKill, day2));
        Assert.False(q.Completed);
        Assert.Equal(0, q.Headshots);
        Assert.Equal(1, q.KnifeKills);
        Assert.Equal("2026-12-21", q.Date);
    }

    [Fact]
    public void RoundStartToastHtml_ShowsOnlyOpenObjectives_AndNullWhenCompleted()
    {
        var day = new DateTime(2026, 12, 20, 14, 0, 0, DateTimeKind.Utc);
        var q = new DailyQuestProgress();
        q.RecordEvent(DailyQuestEvent.ObjectivePlantOrDefuse, day);
        q.RecordEvent(DailyQuestEvent.HeadshotKill, day);

        string? html = q.FormatRoundStartToastHtml(rewardXp: 100, day);
        Assert.NotNull(html);
        Assert.Contains("Headshots 1/5", html!);
        Assert.DoesNotContain("Plant/Defuse", html!);
        Assert.Contains("Assists 0/5", html!);
        Assert.Contains("Knife 0/1", html!);

        // Complete remaining objectives -> toast becomes null
        for (int i = 0; i < 4; i++) q.RecordEvent(DailyQuestEvent.HeadshotKill, day);
        for (int i = 0; i < 5; i++) q.RecordEvent(DailyQuestEvent.Assist, day);
        q.RecordEvent(DailyQuestEvent.KnifeKill, day);
        Assert.Null(q.FormatRoundStartToastHtml(rewardXp: 100, day));
    }

    [Fact]
    public async Task SqlitePersistence_RoundTripsQuestDateAndProgressAcrossReconnect()
    {
        string dbPath = Path.Combine(_tempDir, "wcs2.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        var day = new DateTime(2026, 12, 20, 14, 0, 0, DateTimeKind.Utc);
        var q = new DailyQuestProgress();
        q.RecordEvent(DailyQuestEvent.HeadshotKill, day);
        q.RecordEvent(DailyQuestEvent.ObjectivePlantOrDefuse, day);

        const ulong sid = 76561198000000099UL;
        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord
            {
                SteamId = sid,
                Name = "QuestPlayer",
                CurrentRace = "undead_scourge",
                QuestDate = q.Date,
                QuestProgress = q.SerializeProgress()
            },
            Array.Empty<RaceRecord>(),
            Array.Empty<SkillRecord>()));
        await repo.FlushAsync();

        var loaded = await repo.LoadPlayerAsync(sid);
        Assert.NotNull(loaded.Player);
        var restored = DailyQuestProgress.Parse(loaded.Player!.QuestDate, loaded.Player.QuestProgress);
        Assert.Equal("2026-12-20", restored.Date);
        Assert.Equal(1, restored.Headshots);
        Assert.Equal(1, restored.Objectives);
        Assert.Equal(0, restored.Assists);
        Assert.Equal(0, restored.KnifeKills);
        Assert.False(restored.Completed);
    }

    [Fact]
    public void WcsConfig_DailyQuestXpDefaultsToZeroAndClamps()
    {
        var defaults = new WcsConfig();
        Assert.Equal(0, defaults.DailyQuestXp);

        var warnings = new List<string>();
        var high = new WcsConfig { DailyQuestXp = 5000 };
        high.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(DailyQuestProgress.MaxDailyQuestXp, high.DailyQuestXp);
        Assert.Contains("daily_quest_xp", warnings);
    }
}
