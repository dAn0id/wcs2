using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class FeaturedRaceHelperTests
{
    private static RaceDefinition Race(string key, int requiredLevel = 0, bool enabled = true) => new()
    {
        Key = key,
        Name = key,
        RequiredLevel = requiredLevel,
        Enabled = enabled
    };

    [Fact]
    public void SelectFeaturedRaceKey_IsDeterministicWithinSameIsoWeek_AndOrderIndependent()
    {
        var racesA = new[] { Race("undead_scourge"), Race("human_alliance"), Race("orcish_horde"), Race("night_elves") };
        var racesB = racesA.Reverse().ToArray();

        // Monday and Sunday of the same ISO week (2026-W51)
        var monday = new DateTime(2026, 12, 14, 0, 1, 0, DateTimeKind.Utc);
        var sunday = new DateTime(2026, 12, 20, 23, 59, 0, DateTimeKind.Utc);

        string? pickMon = FeaturedRaceHelper.SelectFeaturedRaceKey(racesA, monday);
        string? pickSun = FeaturedRaceHelper.SelectFeaturedRaceKey(racesB, sunday);

        Assert.NotNull(pickMon);
        Assert.Equal(pickMon, pickSun);
    }

    [Fact]
    public void SelectFeaturedRaceKey_RotatesAcrossConsecutiveIsoWeeks()
    {
        var races = new[] { Race("alpha"), Race("beta"), Race("gamma"), Race("delta") };
        var picks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var start = new DateTime(2026, 1, 5, 12, 0, 0, DateTimeKind.Utc); // ISO week 2
        for (int w = 0; w < 4; w++)
        {
            string? pick = FeaturedRaceHelper.SelectFeaturedRaceKey(races, start.AddDays(w * 7));
            Assert.NotNull(pick);
            picks.Add(pick!);
        }

        Assert.Equal(4, picks.Count);
    }

    [Fact]
    public void SelectFeaturedRaceKey_HandlesEmptySingleDisabledAndMaxRequiredLevel()
    {
        var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

        Assert.Null(FeaturedRaceHelper.SelectFeaturedRaceKey(Array.Empty<RaceDefinition>(), now));
        Assert.Null(FeaturedRaceHelper.SelectFeaturedRaceKey(new[] { Race("disabled_only", enabled: false) }, now));

        var single = new[] { Race("solo_race", requiredLevel: 10) };
        Assert.Equal("solo_race", FeaturedRaceHelper.SelectFeaturedRaceKey(single, now, maxRequiredLevel: 60));

        // High-level races excluded when maxRequiredLevel == 60, included when 0 (uncapped)
        var mixed = new[]
        {
            Race("flame_predator", requiredLevel: 300),
            Race("archon_sorcerer", requiredLevel: 80),
            Race("undead_scourge", requiredLevel: 0)
        };
        Assert.Equal("undead_scourge", FeaturedRaceHelper.SelectFeaturedRaceKey(mixed, now, maxRequiredLevel: 60));

        var highOnly = new[] { Race("flame_predator", requiredLevel: 300) };
        Assert.Null(FeaturedRaceHelper.SelectFeaturedRaceKey(highOnly, now, maxRequiredLevel: 60));
        Assert.Equal("flame_predator", FeaturedRaceHelper.SelectFeaturedRaceKey(highOnly, now, maxRequiredLevel: 0));
    }

    [Fact]
    public void ScaleXp_AppliesOnlyWhenEnabledAndOnFeaturedRace_AndCapsCombinedMultiplierAt3x()
    {
        // Disabled -> identical to XpMultiplierState.Apply
        var disabled = FeaturedRaceHelper.ScaleXp(100, eventMultiplier: 1.5f, isFeaturedRace: true, featuredEnabled: false, featuredFactor: 1.25f);
        Assert.Equal(XpMultiplierState.Apply(100, 1.5f), disabled.ScaledXp);
        Assert.False(disabled.FeaturedApplied);

        // Non-featured race -> untouched
        var otherRace = FeaturedRaceHelper.ScaleXp(100, eventMultiplier: 1.0f, isFeaturedRace: false, featuredEnabled: true, featuredFactor: 1.25f);
        Assert.Equal(100, otherRace.ScaledXp);
        Assert.False(otherRace.FeaturedApplied);

        // Featured race without event -> +25%
        var featuredOnly = FeaturedRaceHelper.ScaleXp(100, eventMultiplier: 1.0f, isFeaturedRace: true, featuredEnabled: true, featuredFactor: 1.25f);
        Assert.Equal(125, featuredOnly.ScaledXp);
        Assert.True(featuredOnly.FeaturedApplied);

        // Featured race + 2.0x event -> 2.5x (under 3.0x cap)
        var stacked = FeaturedRaceHelper.ScaleXp(100, eventMultiplier: 2.0f, isFeaturedRace: true, featuredEnabled: true, featuredFactor: 1.25f);
        Assert.Equal(250, stacked.ScaledXp);
        Assert.Equal(2.5f, stacked.EffectiveMultiplier, precision: 3);
        Assert.True(stacked.FeaturedApplied);

        // Featured race + 3.0x event -> capped at 3.0x (300 XP, not 375 XP)
        var capped = FeaturedRaceHelper.ScaleXp(100, eventMultiplier: 3.0f, isFeaturedRace: true, featuredEnabled: true, featuredFactor: 1.25f);
        Assert.Equal(300, capped.ScaledXp);
        Assert.Equal(3.0f, capped.EffectiveMultiplier, precision: 3);
        Assert.True(capped.FeaturedApplied);
    }

    [Fact]
    public void WcsConfig_FeaturedRaceDefaultsAndSanitizeClamp()
    {
        var defaults = new WcsConfig();
        Assert.False(defaults.FeaturedRaceEnabled);
        Assert.Equal(1.25f, defaults.FeaturedRaceXpFactor);
        Assert.Equal(60, defaults.FeaturedRaceMaxRequiredLevel);

        var warnings = new List<string>();
        var bad = new WcsConfig
        {
            FeaturedRaceXpFactor = 5.0f,
            FeaturedRaceMaxRequiredLevel = -10
        };
        bad.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(2.0f, bad.FeaturedRaceXpFactor);
        Assert.Equal(0, bad.FeaturedRaceMaxRequiredLevel);
        Assert.Contains("featured_race_xp_factor", warnings);
        Assert.Contains("featured_race_max_required_level", warnings);
    }
}
