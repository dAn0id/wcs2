using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public class MultikillTests
{
    private readonly MultikillTracker _tracker = new();

    public MultikillTests()
    {
        _tracker.Join(0, CsTeam.Terrorist);
        for (int i = 1; i <= 5; i++) _tracker.Join(i, CsTeam.CounterTerrorist);
    }

    private (int Xp, string? Label) Kill(int victim, float time, bool enemy = true, bool bots = false)
        => _tracker.Death(victim, 0, enemy, victim > 5, false, time, 10, 4, bots);

    [Fact]
    public void RollingWindowAndBotOptIn()
    {
        Assert.Equal(0, Kill(1, 0).Xp);
        Assert.Equal(0, Kill(6, 1).Xp);
        Assert.Equal(10, Kill(6, 2, bots: true).Xp);
        Assert.Equal(20, Kill(2, 4).Xp);
        Assert.Equal(20, Kill(3, 5).Xp);
        Assert.Equal(0, Kill(4, 10).Xp);
    }

    [Fact]
    public void AceRequiresDistinctHumansAndDoesNotRepeat()
    {
        for (int i = 1; i <= 4; i++) Assert.Equal((i - 1) * 10, Kill(i, 0).Xp);
        Assert.NotEqual("Ace", Kill(1, 1).Label);
        Assert.Equal((50, "Ace"), Kill(5, 1));
        Assert.Equal(50, Kill(1, 1).Xp);
        Assert.NotEqual("Ace", Kill(5, 1).Label);
    }

    [Fact]
    public void TeamKillDeathDisconnectAndRoundResetBreakStreak()
    {
        Kill(1, 1);
        Kill(2, 1, enemy: false);
        Assert.Equal(0, Kill(3, 2).Xp);
        Kill(0, 2);
        Assert.Equal(0, Kill(1, 2).Xp);
        _tracker.Leave(0);
        _tracker.Join(0, CsTeam.Terrorist);
        Assert.Equal(0, Kill(2, 2).Xp);
        _tracker.Reset();
        _tracker.Join(0, CsTeam.Terrorist);
        Assert.Equal(0, Kill(3, 2).Xp);
    }

    [Fact]
    public void DisabledByDefaultAndBounded()
    {
        var config = new WcsConfig();
        Assert.Equal(0, config.MultikillXp);
        Assert.False(config.MultikillCountBots);
        Assert.Equal(4, config.MultikillWindowSeconds);
        config.MultikillXp = 500;
        config.MultikillWindowSeconds = 0;
        config.ValidateAndSanitize();
        Assert.Equal(200, config.MultikillXp);
        Assert.Equal(1, config.MultikillWindowSeconds);
    }
}
