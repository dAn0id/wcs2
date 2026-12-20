using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class TeamDiversityBonusHelperTests
{
    private static TeamDiversityBonusHelper.Entry Human(ulong id, int team, string race, bool enabled = true)
        => new(id, team, race, IsBot: false, RaceEnabled: enabled);

    [Fact]
    public void TeamReachingThreshold_PaysAllItsHumanPlayersOnce()
    {
        var entries = new[]
        {
            Human(1, 2, "undead_scourge"),
            Human(2, 2, "human_alliance"),
            Human(3, 2, "orcish_horde"),
            Human(4, 2, "night_elves"),
            Human(4, 2, "night_elves"), // duplicate entry must not double-pay
        };

        var (eligible, distinct) = TeamDiversityBonusHelper.Evaluate(entries, minRaces: 4);

        Assert.Equal(new ulong[] { 1, 2, 3, 4 }, eligible.OrderBy(id => id));
        Assert.Equal(4, distinct[2]);
    }

    [Fact]
    public void BelowThreshold_PaysNobody()
    {
        var entries = new[]
        {
            Human(1, 3, "undead_scourge"),
            Human(2, 3, "undead_scourge"),
            Human(3, 3, "human_alliance"),
            Human(4, 3, "orcish_horde"),
        };

        var (eligible, distinct) = TeamDiversityBonusHelper.Evaluate(entries, minRaces: 4);

        Assert.Empty(eligible);
        Assert.Empty(distinct);
    }

    [Fact]
    public void BotsAndDisabledRaces_DoNotCountTowardThreshold()
    {
        var entries = new[]
        {
            Human(1, 2, "undead_scourge"),
            Human(2, 2, "human_alliance"),
            Human(3, 2, "orcish_horde"),
            new TeamDiversityBonusHelper.Entry(4, 2, "night_elves", IsBot: true, RaceEnabled: true),
            Human(5, 2, "blood_mage", enabled: false),
        };

        var (eligible, _) = TeamDiversityBonusHelper.Evaluate(entries, minRaces: 4);

        Assert.Empty(eligible);
    }

    [Fact]
    public void TeamsAreEvaluatedIndependently_AndRaceKeysAreCaseInsensitive()
    {
        var entries = new[]
        {
            Human(1, 2, "Undead_Scourge"),
            Human(2, 2, "undead_scourge"),
            Human(3, 2, "human_alliance"),
            Human(4, 3, "orcish_horde"),
            Human(5, 3, "night_elves"),
        };

        var (eligible, distinct) = TeamDiversityBonusHelper.Evaluate(entries, minRaces: 2);

        Assert.Equal(new ulong[] { 1, 2, 3, 4, 5 }, eligible.OrderBy(id => id));
        Assert.Equal(2, distinct[2]);
        Assert.Equal(2, distinct[3]);
    }

    [Fact]
    public void InvalidEntries_AreIgnored()
    {
        var entries = new[]
        {
            Human(0, 2, "undead_scourge"),
            Human(1, 1, "human_alliance"), // spectator team
            Human(2, 2, "  "),
            Human(3, 2, "orcish_horde"),
        };

        var (eligible, _) = TeamDiversityBonusHelper.Evaluate(entries, minRaces: 2);

        Assert.Empty(eligible);
    }

    [Fact]
    public void Config_DefaultsToDisabled_AndClampsValues()
    {
        var cfg = new WcsConfig();
        Assert.False(cfg.TeamDiversityBonus);
        Assert.Equal(10, cfg.TeamDiversityBonusXp);
        Assert.Equal(4, cfg.TeamDiversityMinRaces);

        cfg.TeamDiversityBonusXp = 9999;
        cfg.TeamDiversityMinRaces = 1;
        var warnings = new List<string>();
        cfg.ValidateAndSanitize(onWarning: (key, _) => warnings.Add(key));

        Assert.Equal(TeamDiversityBonusHelper.MaxBonusXp, cfg.TeamDiversityBonusXp);
        Assert.Equal(TeamDiversityBonusHelper.MinRacesFloor, cfg.TeamDiversityMinRaces);
        Assert.Contains("team_diversity_bonus_xp", warnings);
        Assert.Contains("team_diversity_min_races", warnings);
    }
}
