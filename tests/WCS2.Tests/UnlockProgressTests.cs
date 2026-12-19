using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-36: Locked races in the changerace menu show the player's own total level
/// next to the unlock requirement.
/// </summary>
public sealed class UnlockProgressTests
{
    [Fact]
    public void FormatLockedRaceStatus_ShowsRequirementAndOwnLevel()
    {
        Assert.Equal("[Req 50, you: 37]", WcsMenuService.FormatLockedRaceStatus(50, 37));
        Assert.Equal("[Req 75, you: 0]", WcsMenuService.FormatLockedRaceStatus(75, 0));
    }

    [Fact]
    public void FormatLockedRaceStatus_ClampsNegativeTotalLevel()
    {
        Assert.Equal("[Req 50, you: 0]", WcsMenuService.FormatLockedRaceStatus(50, -3));
    }
}
