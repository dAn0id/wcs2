using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-49: bot_excluded_races config option. The filter runs before team/level
/// selection in BotRaceService.SetupBotOnSpawn; an empty result means the bot
/// keeps its current race instead of crashing on an empty random pick.
/// </summary>
public sealed class BotExcludedRacesTests
{
    private static RaceDefinition Race(string key) => new() { Key = key, Name = key };

    private static List<RaceDefinition> Pool() =>
        new() { Race("undead_scourge"), Race("chronomancer"), Race("trickster") };

    [Fact]
    public void Filter_RemovesExcludedRaces_CaseInsensitiveAndTrimmed()
    {
        var result = BotRaceService.FilterExcludedRaces(
            Pool(), new[] { " Chronomancer ", "TRICKSTER" });

        Assert.Equal(new[] { "undead_scourge" }, result.Select(r => r.Key));
    }

    [Fact]
    public void Filter_EmptyOrNullExclusions_ReturnPoolUnchanged()
    {
        Assert.Equal(3, BotRaceService.FilterExcludedRaces(Pool(), Array.Empty<string>()).Count);
        Assert.Equal(3, BotRaceService.FilterExcludedRaces(Pool(), null).Count);
        Assert.Equal(3, BotRaceService.FilterExcludedRaces(Pool(), new[] { "", "  " }).Count);
    }

    [Fact]
    public void Filter_AllRacesExcluded_ReturnsEmptyPool()
    {
        var result = BotRaceService.FilterExcludedRaces(
            Pool(), new[] { "undead_scourge", "chronomancer", "trickster", "unknown_race" });

        Assert.Empty(result);
    }

    [Fact]
    public void Config_DefaultIsEmpty_AndSanitizeCoalescesNull()
    {
        Assert.Empty(new WcsConfig().BotExcludedRaces);

        var config = new WcsConfig { BotExcludedRaces = null! };
        config.ValidateAndSanitize();
        Assert.NotNull(config.BotExcludedRaces);
        Assert.Empty(config.BotExcludedRaces);
    }

    [Fact]
    public void Config_SanitizeTrimsDropsBlanksAndDedupesCaseInsensitive()
    {
        var config = new WcsConfig
        {
            BotExcludedRaces = new List<string> { " chronomancer ", "", "  ", "Chronomancer", "trickster" }
        };
        config.ValidateAndSanitize();

        Assert.Equal(new[] { "chronomancer", "trickster" }, config.BotExcludedRaces);
    }
}
