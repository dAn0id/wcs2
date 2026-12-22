using WCS2.Menus;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class UpdateMenuTextTests
{
    private static readonly UpdateCheckResult Available = new(
        true, true, "3.0.5", "3.0.6", null, null, null, null, null, null, "", DateTimeOffset.UtcNow);

    [Fact]
    public void CheckingMasksStaleVersionUntilNewResultArrives()
    {
        Assert.Equal("Status: Not checked yet", UpdateMenuText.Status(false, false, null));
        Assert.Equal("Status: Checking GitHub...", UpdateMenuText.Status(false, true, Available));
        Assert.Equal("WCS2 Updates (Checking...)", UpdateMenuText.Label(true, Available));
        var current = Available with { LatestVersion = "3.0.5", UpdateAvailable = false };
        Assert.Equal("Latest: v3.0.5 (Up to Date)", UpdateMenuText.Status(false, false, current));
        Assert.Equal("WCS2 Updates", UpdateMenuText.Label(false, current));
    }

    [Fact]
    public void UpdateIsShownInBothMenusAndErrorsClearTheBadge()
    {
        Assert.Equal("Latest: v3.0.6 (Update Available)", UpdateMenuText.Status(false, false, Available));
        Assert.Equal("WCS2 Updates (v3.0.6 Available!)", UpdateMenuText.Label(false, Available));
        var failed = Available with { Success = false };
        Assert.Contains("Check failed", UpdateMenuText.Status(false, false, failed));
        Assert.Equal("WCS2 Updates", UpdateMenuText.Label(false, failed));
        Assert.Contains("in progress", UpdateMenuText.Status(true, true, Available));
    }
}
