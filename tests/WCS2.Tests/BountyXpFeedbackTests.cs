using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

// WCS-81 rework: the bounty announcement must only claim XP that GiveXp
// actually awarded. GiveXp returns 0 when nothing was granted (min_players_for_xp
// not met, unloaded session, or race at max level).
public sealed class BountyXpFeedbackTests
{
    [Fact]
    public void NoXpAwarded_MessageMakesNoXpClaim()
    {
        string message = ProgressionService.FormatBountyClaimedMessage(
            "[WCS]", "Alice", "Bob", victimStreak: 7, awardedXp: 0);

        Assert.Contains("Bounty claimed!", message);
        Assert.Contains("7-kill streak!", message);
        Assert.DoesNotContain("XP", message);
    }

    [Fact]
    public void XpAwarded_MessageClaimsExactlyTheAwardedAmount()
    {
        string message = ProgressionService.FormatBountyClaimedMessage(
            "[WCS]", "Alice", "Bob", victimStreak: 7, awardedXp: 50);

        Assert.Contains("7-kill streak (+50 XP)!", message);
    }
}
