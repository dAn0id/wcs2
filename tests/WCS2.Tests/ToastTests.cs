using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

public class ToastTests
{
    [Fact]
    public void RecapCycleAndInvalidPreference()
    {
        int seconds = 7;
        foreach (var expected in new[] { 10, 15, 3, 5, 7 })
        {
            seconds = ToastState.NextDuration(seconds);
            Assert.Equal(expected, seconds);
        }
        Assert.Equal(7, ToastState.Duration(-1));
        Assert.Equal(7, ToastState.Duration(999));
    }

    [Fact]
    public void RecapEndsOnRespawnAndNoticesExpire()
    {
        var item = new ToastState("Title", "Text", 15);
        Assert.True(item.Visible(14, true, false));
        Assert.False(item.Visible(14, true, true));
        Assert.True(item.Visible(14, false, true));
        Assert.False(item.Visible(15, false, true));
        Assert.False(item.Visible(15, true, false));
    }

    [Fact]
    public void PreserveEncodedPlayerNamesAndLines()
    {
        Assert.Equal("<b>A & B</b>\nHP: 10", ToastState.Plain(
            "<b>&lt;b&gt;A &amp; B&lt;/b&gt;</b><br><font color='#ffffff'>HP: 10</font>"));
    }
}
