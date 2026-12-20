using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class MvpXpHelperTests
{
    [Fact]
    public void ShouldAward_RequiresEnabledNonWarmupAndValidPlayer()
    {
        Assert.True(MvpXpHelper.ShouldAward(mvpXp: 15, isWarmup: false, hasValidPlayer: true));

        // Disabled (default) never awards, so existing balance is unchanged.
        Assert.False(MvpXpHelper.ShouldAward(mvpXp: 0, isWarmup: false, hasValidPlayer: true));
        Assert.False(MvpXpHelper.ShouldAward(mvpXp: -5, isWarmup: false, hasValidPlayer: true));

        // Warmup MVPs and missing/invalid controllers are ignored.
        Assert.False(MvpXpHelper.ShouldAward(mvpXp: 15, isWarmup: true, hasValidPlayer: true));
        Assert.False(MvpXpHelper.ShouldAward(mvpXp: 15, isWarmup: false, hasValidPlayer: false));
    }

    [Fact]
    public void WcsConfig_MvpXpDefaultsToDisabledAndSanitizeClamps()
    {
        Assert.Equal(0, new WcsConfig().MvpXp);

        var warnings = new List<string>();
        var tooHigh = new WcsConfig { MvpXp = 500 };
        tooHigh.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(MvpXpHelper.MaxMvpXp, tooHigh.MvpXp);
        Assert.Contains("mvp_xp", warnings);

        var negative = new WcsConfig { MvpXp = -10 };
        negative.ValidateAndSanitize();
        Assert.Equal(0, negative.MvpXp);

        var inRange = new WcsConfig { MvpXp = 15 };
        inRange.ValidateAndSanitize();
        Assert.Equal(15, inRange.MvpXp);
    }
}
