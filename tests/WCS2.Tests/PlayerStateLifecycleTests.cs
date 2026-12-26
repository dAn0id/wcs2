using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class PlayerStateLifecycleTests
{
    private readonly PlayerStateManager states = new(null!, null!);

    [Fact]
    public void SlotReuse_RemovesOutgoingAndIncomingDamageButKeepsOtherPlayers()
    {
        states.RecordWcsDamageDealt(1, 2, 3, "fire");
        states.RecordTotalDamageDealt(2, 1, 70);
        states.RecordWcsDamageDealt(3, 2, 4, "ice");
        states.IncrementRoundProcCount(1, "hit");
        states.ResetTransientStateBySlot(1);
        Assert.Equal(0, states.GetRoundProcCount(1, "hit"));
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(1, 2).TotalWcsDamage);
        Assert.Equal(0, states.GetAndClearWcsDamageRecap(2, 1).TotalDamage);
        Assert.Equal("ice", states.GetAndClearWcsDamageRecap(3, 2).LastSource);
    }

    [Fact]
    public void RoundAndMapResets_ClearCountersAcrossSlots()
    {
        states.IncrementRoundProcCount(1, "hit");
        Assert.Equal(2, states.IncrementRoundProcCount(1, "hit"));
        states.IncrementRoundProcCount(2, "hit");
        states.ClearAllRoundProcCounts();
        Assert.Equal(0, states.GetRoundProcCount(1, "hit"));
        Assert.Equal(0, states.GetRoundProcCount(2, "hit"));
        states.IncrementRoundProcCount(1, "hit");
        states.RecordWcsDamageDealt(2, 1, 8, "burn");
        states.ResetAllOnMapChange();
        Assert.Equal(0, states.GetRoundProcCount(1, "hit"));
        Assert.Null(states.GetAndClearWcsDamageRecap(2, 1).LastSource);
    }
}
