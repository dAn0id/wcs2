using CounterStrikeSharp.API;
using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public class PanoramaListTests
{
    [Fact]
    public void CancelOnlyMatchesTheCancelButton()
    {
        Assert.False(PanoramaMenus.CancelPressed(0));
        Assert.False(PanoramaMenus.CancelPressed(PlayerButtons.Inspect | PlayerButtons.Use));
        Assert.True(PanoramaMenus.CancelPressed(PlayerButtons.Cancel | PlayerButtons.Forward));
    }

    [Fact]
    public void AnchorPreviewExpiresAndRestartsOnlyInMainMenu()
    {
        float deadline = 10 + PanoramaMenus.PreviewSeconds;
        Assert.True(PanoramaMenus.PreviewVisible(true, deadline, 10));
        Assert.False(PanoramaMenus.PreviewVisible(false, deadline, 10));
        Assert.True(PanoramaMenus.PreviewVisible(true, deadline, 11.49f));
        Assert.False(PanoramaMenus.PreviewVisible(true, deadline, 11.5f));
        float newDeadline = 11 + PanoramaMenus.PreviewSeconds;
        Assert.True(PanoramaMenus.PreviewVisible(true, newDeadline, deadline));
        Assert.False(PanoramaMenus.PreviewVisible(true, newDeadline, 12.5f));
    }

    [Theory]
    [InlineData("wasd", "wasd")]
    [InlineData("CHAT", "chat")]
    [InlineData("centerhtml", "html")]
    [InlineData("console", "console")]
    [InlineData(null, "wasd")]
    [InlineData("classic:html", "html")]
    [InlineData("panorama:chat", "chat")]
    public void ExistingPreferencesOnlySupplyFallbackStyle(string? original, string expected)
        => Assert.Equal(expected, MenuPreference.Legacy(original));

    [Theory]
    [InlineData("classic:wasd")]
    [InlineData("panorama:wasd")]
    public void CycleChangesOnlyClassicStyle(string stored)
    {
        foreach (var style in new[] { "html", "chat", "console", "wasd" })
        {
            stored = MenuPreference.Cycle(stored);
            Assert.Equal(style, stored);
        }
    }

    [Fact]
    public void FailureIsIsolatedUntilDisconnectOrMapChange()
    {
        var health = new MenuHealth();
        health.Fail(1);
        Assert.False(health.Available(1));
        Assert.True(health.Available(2));
        health.Forget(1);
        Assert.True(health.Available(1));
        health.Fail(2);
        health.Reset();
        Assert.True(health.Available(2));
    }

    [Theory]
    [InlineData("listPick0", 0, 0, -1)]
    [InlineData("listPick0", 0, 1, 0)]
    [InlineData("listPick5", 0, 6, 5)]
    [InlineData("listPick6", 0, 15, -1)]
    [InlineData("listPick0", 1, 7, 6)]
    [InlineData("listPick1", 1, 7, -1)]
    [InlineData("listPick2", 3, 21, 20)]
    [InlineData("listPick0", -1, 7, -1)]
    [InlineData("listPick0", int.MaxValue, 7, -1)]
    [InlineData("listPick9", 0, 50, -1)]
    [InlineData("listPick00", 0, 7, -1)]
    [InlineData("mainAdmin", 0, 7, -1)]
    public void ResolvesOnlyVisibleListRows(string id, int page, int count, int index)
        => Assert.Equal(index, PanoramaMenus.ListIndex(id, page, count));
}
