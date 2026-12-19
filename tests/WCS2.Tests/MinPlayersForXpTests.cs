using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for <c>min_players_for_xp</c> config sanitization and match XP gating (WCS-61).
/// </summary>
public sealed class MinPlayersForXpTests
{
    [Fact]
    public void DefaultZero_AlwaysAllowsMatchXp()
    {
        var cfg = new WcsConfig();
        Assert.Equal(0, cfg.MinPlayersForXp);
        Assert.True(ProgressionService.ShouldAwardMatchXp(minPlayersForXp: 0, connectedHumans: 0));
        Assert.True(ProgressionService.ShouldAwardMatchXp(minPlayersForXp: 0, connectedHumans: 1));
    }

    [Theory]
    [InlineData(4, 0, false)]
    [InlineData(4, 3, false)]
    [InlineData(4, 4, true)]
    [InlineData(4, 5, true)]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, true)]
    public void ShouldAwardMatchXp_EnforcesThresholdBoundary(int threshold, int humans, bool expected)
    {
        Assert.Equal(expected, ProgressionService.ShouldAwardMatchXp(threshold, humans, enforceMinPlayers: true));
    }

    [Fact]
    public void BypassFlag_AllowsAdminAndSkillXpEvenBelowThreshold()
    {
        Assert.True(ProgressionService.ShouldAwardMatchXp(minPlayersForXp: 6, connectedHumans: 1, enforceMinPlayers: false));
        Assert.True(ProgressionService.ShouldAwardMatchXp(minPlayersForXp: 6, connectedHumans: 0, enforceMinPlayers: false));
    }

    [Fact]
    public void ConfigSanitize_ClampsNegativeToZero_AndPreservesZeroOrPositive()
    {
        var warnings = new List<string>();
        var cfg = new WcsConfig { MinPlayersForXp = -3 };
        cfg.ValidateAndSanitize(onWarning: (field, _) => warnings.Add(field));
        Assert.Equal(0, cfg.MinPlayersForXp);
        Assert.Contains("min_players_for_xp", warnings);

        warnings.Clear();
        cfg.MinPlayersForXp = 4;
        cfg.ValidateAndSanitize(onWarning: (field, _) => warnings.Add(field));
        Assert.Equal(4, cfg.MinPlayersForXp);
        Assert.DoesNotContain("min_players_for_xp", warnings);
    }
}
