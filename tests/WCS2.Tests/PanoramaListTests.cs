using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public class PanoramaListTests
{
    [Theory]
    [InlineData("wasd", "wasd")]
    [InlineData("CHAT", "chat")]
    [InlineData("centerhtml", "html")]
    [InlineData("console", "console")]
    [InlineData(null, "wasd")]
    public void ClassicOptOutKeepsSettingsModernAndRemembersStyle(string? original, string expected)
    {
        Assert.True(MenuPreference.UsesPanorama(original));
        var stored = MenuPreference.Toggle(original);
        Assert.False(MenuPreference.UsesPanorama(stored));
        Assert.True(MenuPreference.UsesPanorama(stored, settings: true));
        Assert.Equal(expected, MenuPreference.Legacy(stored));
        var modern = MenuPreference.Toggle(stored);
        Assert.True(MenuPreference.UsesPanorama(modern));
        Assert.Equal(expected, MenuPreference.Legacy(modern));
    }

    [Theory]
    [InlineData("classic:wasd", false)]
    [InlineData("panorama:wasd", true)]
    public void CycleChangesOnlyClassicStyle(string stored, bool modern)
    {
        foreach (var style in new[] { "html", "chat", "console", "wasd" })
        {
            stored = MenuPreference.Cycle(stored);
            Assert.Equal(modern, MenuPreference.UsesPanorama(stored));
            Assert.Equal(style, MenuPreference.Legacy(stored));
            Assert.True(MenuPreference.UsesPanorama(stored, settings: true));
        }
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
