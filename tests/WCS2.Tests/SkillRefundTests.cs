using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Unit tests for single-skill-point refund logic and next-round/pending-reset guards (WCS-42).
/// </summary>
public sealed class SkillRefundTests
{
    [Fact]
    public void TryRefundSingleSkillPoint_DecrementsSkillAndIncrementsUnused_PreservingInvariant()
    {
        var prog = new RaceProgress
        {
            RaceKey = "undead_scourge",
            Level = 10,
            Xp = 45,
            Unused = 2,
            Prestige = 3
        };
        prog.Skills["vampiric_aura"] = 5;
        prog.Skills["unholy_aura"] = 3;

        Assert.True(ProgressionService.TryRefundSingleSkillPoint(prog, "vampiric_aura", out int newLevel, out int newUnused));
        Assert.Equal(4, newLevel);
        Assert.Equal(3, newUnused);
        Assert.Equal(4, prog.Skills["vampiric_aura"]);
        Assert.Equal(3, prog.Skills["unholy_aura"]);
        Assert.Equal(10, prog.Level);
        Assert.Equal(45, prog.Xp);
        Assert.Equal(3, prog.Prestige);
        Assert.Equal(prog.Level, prog.Unused + prog.Skills.Values.Sum());
    }

    [Fact]
    public void TryRefundSingleSkillPoint_AtLevelOne_RemovesSkillKey_AndRejectsZero()
    {
        var prog = new RaceProgress
        {
            RaceKey = "undead_scourge",
            Level = 1,
            Unused = 0
        };
        prog.Skills["levitation"] = 1;

        Assert.True(ProgressionService.TryRefundSingleSkillPoint(prog, "levitation", out int newLevel, out int newUnused));
        Assert.Equal(0, newLevel);
        Assert.Equal(1, newUnused);
        Assert.False(prog.Skills.ContainsKey("levitation"));
        Assert.Equal(prog.Level, prog.Unused + prog.Skills.Values.Sum());

        // Second refund on level 0 must fail without altering Unused
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, "levitation", out _, out _));
        Assert.Equal(1, prog.Unused);
    }

    [Fact]
    public void TryRefundSingleSkillPoint_RejectsMissingOrEmptySkillKey()
    {
        var prog = new RaceProgress { RaceKey = "undead_scourge", Level = 4, Unused = 4 };
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, "", out _, out _));
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, "unknown_skill", out _, out _));
        Assert.Equal(4, prog.Unused);
    }

    [Theory]
    [InlineData(true, false, true, false, true)]   // loaded, dead, resetskills_next_round=true -> allowed
    [InlineData(true, false, false, true, true)]   // loaded, alive, resetskills_next_round=false -> allowed
    [InlineData(false, false, false, false, false)] // unloaded session -> rejected
    [InlineData(true, true, false, false, false)]  // pending full skill reset -> rejected
    [InlineData(true, false, true, true, false)]   // alive with resetskills_next_round=true -> rejected
    public void CanRefundSkillNow_EnforcesSessionPendingAndNextRoundGuards(
        bool sessionLoaded,
        bool pendingSkillReset,
        bool resetskillsNextRound,
        bool pawnIsAlive,
        bool expectedAllowed)
    {
        bool allowed = ProgressionService.CanRefundSkillNow(
            sessionLoaded, pendingSkillReset, resetskillsNextRound, pawnIsAlive, out string reason);

        Assert.Equal(expectedAllowed, allowed);
        if (expectedAllowed)
            Assert.Equal(string.Empty, reason);
        else
            Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}
