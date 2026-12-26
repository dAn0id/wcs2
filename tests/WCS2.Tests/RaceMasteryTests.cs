using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-57: per-race mastery tiers. Kill counting (human-vs-human, active race)
/// happens at the call site in ProgressionService.AwardKillXp; tier math,
/// one-time rewards and config sanitizing are pure and tested here, plus the
/// DB round-trip of mastery_kills/mastery_tier through the repository.
/// </summary>
public sealed class RaceMasteryTests : IDisposable
{
    private static readonly int[] Thresholds = [100, 500, 2000];
    private static readonly int[] Rewards = [1, 3, 5];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-mastery-" + Guid.NewGuid().ToString("N"));

    public RaceMasteryTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(99, 0)]
    [InlineData(100, 1)]
    [InlineData(499, 1)]
    [InlineData(500, 2)]
    [InlineData(1999, 2)]
    [InlineData(2000, 3)]
    [InlineData(100000, 3)]
    public void TierForKills_MapsThresholds(int kills, int expected)
        => Assert.Equal(expected, MasteryTiers.TierForKills(kills, Thresholds));

    [Fact]
    public void Evaluate_PaysEachTierExactlyOnce()
    {
        var (tier1, reward1) = MasteryTiers.Evaluate(100, rewardedTier: 0, Thresholds, Rewards);
        Assert.Equal(1, tier1);
        Assert.Equal(1, reward1);

        // Same kill count again (e.g. after reconnect): nothing more.
        var (tierAgain, rewardAgain) = MasteryTiers.Evaluate(100, tier1, Thresholds, Rewards);
        Assert.Equal(1, tierAgain);
        Assert.Equal(0, rewardAgain);

        var (tier2, reward2) = MasteryTiers.Evaluate(500, tier1, Thresholds, Rewards);
        Assert.Equal(2, tier2);
        Assert.Equal(3, reward2);
    }

    [Fact]
    public void Evaluate_CrossingMultipleTiersAtOnce_SumsRewards()
    {
        // Thresholds lowered in config after kills were already banked.
        var (tier, reward) = MasteryTiers.Evaluate(2500, rewardedTier: 0, Thresholds, Rewards);
        Assert.Equal(3, tier);
        Assert.Equal(1 + 3 + 5, reward);
    }

    [Fact]
    public void Evaluate_ThresholdsRaised_KeepsRewardedTier()
    {
        var (tier, reward) = MasteryTiers.Evaluate(150, rewardedTier: 2, Thresholds, Rewards);
        Assert.Equal(2, tier);
        Assert.Equal(0, reward);
    }

    [Fact]
    public void Evaluate_EmptyThresholds_DisablesMastery()
    {
        var (tier, reward) = MasteryTiers.Evaluate(10000, rewardedTier: 0, [], []);
        Assert.Equal(0, tier);
        Assert.Equal(0, reward);
    }

    [Fact]
    public void FormatProgress_ShowsCurrentAndNextTier()
    {
        Assert.Equal("Mastery: 42/100 kills to Bronze", MasteryTiers.FormatProgress(42, Thresholds));
        Assert.Equal("Mastery: Bronze, 250/500 kills to Silver", MasteryTiers.FormatProgress(250, Thresholds));
        Assert.Equal("Mastery: Gold (2500 kills, max tier)", MasteryTiers.FormatProgress(2500, Thresholds));
    }

    [Fact]
    public void SanitizeKeepsOriginalRewardPairsAndDoesNotPayTwice()
    {
        var config = new WcsConfig
        {
            MasteryKillThresholds = [500, 0, 100, 100],
            MasteryBankRewards = [5, 9, 1, 7]
        };
        config.ValidateAndSanitize();
        var thresholds = config.MasteryKillThresholds;
        var rewards = config.MasteryBankRewards;
        Assert.Equal([100, 500], thresholds);
        Assert.Equal([1, 5], rewards);
        Assert.Equal((1, 1), MasteryTiers.Evaluate(100, 0, thresholds, rewards));
        Assert.Equal((2, 5), MasteryTiers.Evaluate(500, 1, thresholds, rewards));
        Assert.Equal((2, 0), MasteryTiers.Evaluate(500, 2, thresholds, rewards));
        var warnings = new List<string>();
        config.ValidateAndSanitize(onWarning: (key, _) => warnings.Add(key));
        Assert.Empty(warnings);
    }

    [Fact]
    public void Config_DefaultsAndSanitize()
    {
        var config = new WcsConfig();
        Assert.Equal([100, 500, 2000], config.MasteryKillThresholds);
        Assert.Equal([1, 3, 5], config.MasteryBankRewards);

        config.MasteryKillThresholds = [500, 100, 100, -5, 0];
        config.MasteryBankRewards = [-2];
        config.ValidateAndSanitize();
        Assert.Equal([100, 500], config.MasteryKillThresholds);
        Assert.Equal([0, 0], config.MasteryBankRewards);

        // Explicit empty list disables mastery and stays empty.
        config.MasteryKillThresholds = [];
        config.ValidateAndSanitize();
        Assert.Empty(config.MasteryKillThresholds);
        Assert.Empty(config.MasteryBankRewards);
    }

    [Fact]
    public async Task MasteryFields_RoundTripThroughRepository()
    {
        string dbPath = Path.Combine(_root, "wcs2.sqlite");
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();
        // Idempotent: second initialize must not fail on the new columns.
        await repo.InitializeAsync();

        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord { SteamId = 76561198000000001UL, Name = "MasteryTester", CurrentRace = "undead_scourge" },
            [new RaceRecord
            {
                SteamId = 76561198000000001UL, RaceKey = "undead_scourge",
                Level = 10, MasteryKills = 512, MasteryTier = 2,
            }],
            Array.Empty<SkillRecord>()));
        await repo.FlushAsync();

        var loaded = await repo.LoadPlayerAsync(76561198000000001UL);
        var race = Assert.Single(loaded.Races);
        Assert.Equal(512, race.MasteryKills);
        Assert.Equal(2, race.MasteryTier);
    }
}
