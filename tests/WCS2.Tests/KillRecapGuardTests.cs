using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-55: the deferred Kill Recap toast shows only while the victim is still dead,
/// connected (same SteamID on the slot), menu-free, and in the same round.
/// </summary>
public sealed class KillRecapGuardTests
{
    [Fact]
    public void Shows_WhenVictimStillDeadConnectedMenuFreeSameRound()
    {
        Assert.True(KillRecapGuard.ShouldShow(
            pluginUnloaded: false,
            victimStillValid: true,
            sameSteamId: true,
            victimPawnAlive: false,
            menuOpen: false,
            sameRound: true));
    }

    [Theory]
    // plugin unloaded
    [InlineData(true, true, true, false, false, true)]
    // victim disconnected / slot invalid
    [InlineData(false, false, false, false, false, true)]
    // slot reused by another player
    [InlineData(false, true, false, false, false, true)]
    // instant respawn (Phoenix / Scroll of Respawn)
    [InlineData(false, true, true, true, false, true)]
    // menu opened in the meantime
    [InlineData(false, true, true, false, true, true)]
    // round changed
    [InlineData(false, true, true, false, false, false)]
    public void Suppresses_WhenAnyGuardFails(
        bool unloaded, bool valid, bool sameSteamId, bool pawnAlive, bool menuOpen, bool sameRound)
    {
        Assert.False(KillRecapGuard.ShouldShow(unloaded, valid, sameSteamId, pawnAlive, menuOpen, sameRound));
    }
}
