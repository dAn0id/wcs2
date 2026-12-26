using WCS2.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class ModelChangeWindowTests
{
    [Fact]
    public void OnlyTheSamePawnWithTheExactOldTransparencyNeedsCleanup()
    {
        var old = System.Drawing.Color.FromArgb(32, 255, 255, 255);
        var pending = (7u, old.ToArgb());
        Assert.True(PlayerStateManager.MatchesOldRender(pending, 7, old));
        Assert.False(PlayerStateManager.MatchesOldRender(null, 7, old));
        Assert.False(PlayerStateManager.MatchesOldRender(pending, 8, old));
        Assert.False(PlayerStateManager.MatchesOldRender(pending, 7, System.Drawing.Color.FromArgb(64, old)));
        Assert.False(PlayerStateManager.MatchesOldRender(pending, 7, System.Drawing.Color.FromArgb(32, 10, 10, 10)));
        Assert.False(PlayerStateManager.MatchesOldRender(pending, 7, System.Drawing.Color.White));
    }

    [Fact]
    public void SpawnWaitsEvenIfThePawnHandleIsReused()
    {
        var life = new ModelChangeWindow(7, CsTeam.Terrorist, 20f);
        Assert.False(life.TryChange("base", "a", 20.999f));
        Assert.True(life.TryChange("base", "a", 21f));
        Assert.False(life.TryChange("base", "A", 21.5f));
        var next = new ModelChangeWindow(7, CsTeam.Terrorist, 25f);
        Assert.False(next.TryChange("base", "a", 25f));
        Assert.True(next.TryChange("base", "a", 26f));
    }

    [Fact]
    public void DifferentPawnOrTeamRequiresANewWindow()
    {
        var life = new ModelChangeWindow(1, CsTeam.Terrorist, 1f);
        Assert.True(life.Matches(1, CsTeam.Terrorist));
        Assert.False(life.Matches(2, CsTeam.Terrorist));
        Assert.False(life.Matches(1, CsTeam.CounterTerrorist));
    }

    [Fact]
    public void DifferentRaceAndExplicitReenableAllowFreshChanges()
    {
        var life = new ModelChangeWindow(1, CsTeam.CounterTerrorist, 1f);
        Assert.False(life.TryChange("BASE","base",2f));
        Assert.True(life.TryChange("base","a",2f));
        Assert.True(life.TryChange("a","b",2.5f));
        Assert.False(life.TryChange("base","b",3f));
        life.ClearTarget();
        Assert.True(life.TryChange("base","b",3.5f));
    }
}
