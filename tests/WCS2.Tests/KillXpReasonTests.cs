using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public class KillXpReasonTests
{
    [Fact]
    public void LevelBonusIsPartOfKillReward()
    {
        Assert.Equal("a kill (level bonus: +4 base XP)", ProgressionService.KillXpReason(["a kill"], 4));
        Assert.Equal("a kill", ProgressionService.KillXpReason(["a kill"], 0));
        Assert.Equal("a kill + headshot + nemesis revenge (level bonus: +4 base XP)",
            ProgressionService.KillXpReason(["a kill", "headshot", "nemesis revenge"], 4));
    }
}
