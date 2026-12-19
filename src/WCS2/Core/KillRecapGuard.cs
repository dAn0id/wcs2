namespace WCS2.Core;

/// <summary>
/// Pure guard for the deferred Kill Recap toast (WCS-55). The toast HTML is built on
/// the death tick but shown ~0.4s later so death-tick center messages (death-trigger
/// skill hints, deathcam transition) cannot overwrite it; by then the victim may have
/// respawned (Phoenix / Scroll of Respawn), disconnected, opened a menu, or a new
/// round may have started — in all those cases the toast must be suppressed.
/// </summary>
public static class KillRecapGuard
{
    public static bool ShouldShow(
        bool pluginUnloaded,
        bool victimStillValid,
        bool sameSteamId,
        bool victimPawnAlive,
        bool menuOpen,
        bool sameRound)
    {
        return !pluginUnloaded
            && victimStillValid
            && sameSteamId
            && !victimPawnAlive
            && !menuOpen
            && sameRound;
    }
}
