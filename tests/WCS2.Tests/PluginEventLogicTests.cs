using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Game-event gating: kill/assist/recap credit, round-end awards, quest
/// toast and multikill audiences, CheckTransmit visibility and weapon
/// restriction mode. FFA must bypass team checks exactly where intended.
/// </summary>
public sealed class PluginEventLogicTests
{
    [Theory]
    [InlineData(CsTeam.Terrorist, true)]
    [InlineData(CsTeam.CounterTerrorist, true)]
    [InlineData(CsTeam.Spectator, false)]
    [InlineData(CsTeam.None, false)]
    public void IsPlayingTeam(CsTeam team, bool expected)
        => Assert.Equal(expected, PluginEventLogic.IsPlayingTeam(team));

    [Theory]
    [InlineData(3, 2, WeaponRestrictionMode.Allowlist)] // allowlist wins
    [InlineData(0, 2, WeaponRestrictionMode.Blocklist)]
    [InlineData(0, 0, WeaponRestrictionMode.None)]
    public void RestrictionMode(int allowed, int restricted, WeaponRestrictionMode expected)
        => Assert.Equal(expected, PluginEventLogic.RestrictionMode(allowed, restricted));

    [Fact]
    public void ShouldCreditKill_EnemyOnlyUnlessFfa()
    {
        Assert.True(PluginEventLogic.ShouldCreditKill(
            true, true, 1, 2, false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventLogic.ShouldCreditKill(
            true, true, 1, 2, false, CsTeam.Terrorist, CsTeam.Terrorist)); // teamkill, no FFA
        Assert.True(PluginEventLogic.ShouldCreditKill(
            true, true, 1, 2, true, CsTeam.Terrorist, CsTeam.Terrorist));  // FFA
        Assert.False(PluginEventLogic.ShouldCreditKill(
            true, true, 1, 1, true, CsTeam.Terrorist, CsTeam.Terrorist));  // suicide
        Assert.False(PluginEventLogic.ShouldCreditKill(
            false, true, 1, 2, true, CsTeam.Terrorist, CsTeam.CounterTerrorist)); // world death
    }

    [Fact]
    public void ShouldAwardAssist_RequiresConfiguredXpAndEnemy()
    {
        Assert.True(PluginEventLogic.ShouldAwardAssist(
            true, true, 3, 2, 10, false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventLogic.ShouldAwardAssist(
            true, true, 3, 2, 0, false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventLogic.ShouldAwardAssist(
            true, true, 3, 2, 10, false, CsTeam.Terrorist, CsTeam.Terrorist));
        Assert.True(PluginEventLogic.ShouldAwardAssist(
            true, true, 3, 2, 10, true, CsTeam.Terrorist, CsTeam.Terrorist));
    }

    [Fact]
    public void ShouldRecordDailyQuestAssist_HumansOnly()
    {
        Assert.True(PluginEventLogic.ShouldRecordDailyQuestAssist(
            50, true, false, true, false, 3, 2, false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventLogic.ShouldRecordDailyQuestAssist(
            0, true, false, true, false, 3, 2, false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventLogic.ShouldRecordDailyQuestAssist(
            50, true, true, true, false, 3, 2, false, CsTeam.Terrorist, CsTeam.CounterTerrorist)); // bot assister
        Assert.False(PluginEventLogic.ShouldRecordDailyQuestAssist(
            50, true, false, true, true, 3, 2, false, CsTeam.Terrorist, CsTeam.CounterTerrorist)); // bot victim
    }

    [Fact]
    public void ShouldScheduleKillRecap_OptInsAndRealAttacker()
    {
        Assert.True(PluginEventLogic.ShouldScheduleKillRecap(true, true, true, false, true, 1, 2));
        Assert.False(PluginEventLogic.ShouldScheduleKillRecap(false, true, true, false, true, 1, 2));
        Assert.False(PluginEventLogic.ShouldScheduleKillRecap(true, false, false, false, true, 1, 2));
        Assert.False(PluginEventLogic.ShouldScheduleKillRecap(true, true, false, false, true, 1, 2));
        Assert.False(PluginEventLogic.ShouldScheduleKillRecap(true, true, true, true, true, 1, 2)); // bot victim
        Assert.False(PluginEventLogic.ShouldScheduleKillRecap(true, true, true, false, true, 2, 2)); // suicide
    }

    [Fact]
    public void DecideRoundEndAward_WinSurvivalComeback()
    {
        // Winner on playing team.
        var win = PluginEventLogic.DecideRoundEndAward(
            CsTeam.Terrorist, CsTeam.Terrorist, pawnAlive: false, isBot: false, isHltv: false,
            roundWinXp: 25, roundSurvivalXp: 10, comebackActive: false, comebackTeam: -1);
        Assert.True(win.WinXp);
        Assert.False(win.SurvivalXp);

        // Alive loser gets survival, dead loser gets nothing.
        var survived = PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, true, false, false, 25, 10, false, -1);
        Assert.False(survived.WinXp);
        Assert.True(survived.SurvivalXp);
        var dead = PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, false, false, false, 25, 10, false, -1);
        Assert.False(dead.WinXp);
        Assert.False(dead.SurvivalXp);

        // Spectator alive at round end: no survival XP.
        var spectator = PluginEventLogic.DecideRoundEndAward(
            CsTeam.Spectator, CsTeam.Terrorist, true, false, false, 25, 10, false, -1);
        Assert.False(spectator.SurvivalXp);

        // HLTV on the winning team earns no win XP; unconfigured amounts pay nothing.
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.Terrorist, CsTeam.Terrorist, true, false, true, 25, 10, false, -1).WinXp);
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.Terrorist, CsTeam.Terrorist, true, false, false, 0, 10, false, -1).WinXp);
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, true, false, false, 25, 0, false, -1).SurvivalXp);

        // Comeback: humans on the comeback team only, while active.
        Assert.True(PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, false, false, false,
            25, 10, comebackActive: true, comebackTeam: (int)CsTeam.CounterTerrorist).ComebackEligible);
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, false, true, false,
            25, 10, true, (int)CsTeam.CounterTerrorist).ComebackEligible); // bot
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.Terrorist, CsTeam.Terrorist, false, false, false,
            25, 10, true, (int)CsTeam.CounterTerrorist).ComebackEligible); // wrong team
        Assert.False(PluginEventLogic.DecideRoundEndAward(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, false, false, false,
            25, 10, false, (int)CsTeam.CounterTerrorist).ComebackEligible); // inactive
    }

    [Fact]
    public void ShouldShowRoundStartQuestToast_Audience()
    {
        Assert.True(PluginEventLogic.ShouldShowRoundStartQuestToast(
            true, false, false, true, CsTeam.Terrorist, menuOpen: false));
        Assert.False(PluginEventLogic.ShouldShowRoundStartQuestToast(
            true, false, false, true, CsTeam.Terrorist, menuOpen: true));
        Assert.False(PluginEventLogic.ShouldShowRoundStartQuestToast(
            true, true, false, true, CsTeam.Terrorist, false)); // bot
        Assert.False(PluginEventLogic.ShouldShowRoundStartQuestToast(
            true, false, false, false, CsTeam.Terrorist, false)); // not connected
        Assert.False(PluginEventLogic.ShouldShowRoundStartQuestToast(
            true, false, false, true, CsTeam.Spectator, false));
    }

    [Fact]
    public void ShouldAnnounceMultikill_AttackerAndTeammatesUnlessFfa()
    {
        // Attacker themselves.
        Assert.True(PluginEventLogic.ShouldAnnounceMultikill(
            true, false, false, 1, 1, false, CsTeam.Terrorist, CsTeam.Terrorist));
        // Teammate outside FFA.
        Assert.True(PluginEventLogic.ShouldAnnounceMultikill(
            true, false, false, 3, 1, false, CsTeam.Terrorist, CsTeam.Terrorist));
        // Enemy never; teammate not under FFA.
        Assert.False(PluginEventLogic.ShouldAnnounceMultikill(
            true, false, false, 2, 1, false, CsTeam.CounterTerrorist, CsTeam.Terrorist));
        Assert.False(PluginEventLogic.ShouldAnnounceMultikill(
            true, false, false, 3, 1, true, CsTeam.Terrorist, CsTeam.Terrorist));
        // Bots/HLTV excluded even on the team.
        Assert.False(PluginEventLogic.ShouldAnnounceMultikill(
            true, true, false, 3, 1, false, CsTeam.Terrorist, CsTeam.Terrorist));
    }

    [Fact]
    public void TransmitVisibility_HiddenFromEnemiesOnly()
    {
        Assert.True(PluginEventLogic.ShouldHideFromViewer(
            1, CsTeam.Terrorist, 2, CsTeam.CounterTerrorist, ffaEnabled: false));
        Assert.False(PluginEventLogic.ShouldHideFromViewer(
            1, CsTeam.Terrorist, 3, CsTeam.Terrorist, ffaEnabled: false)); // teammate sees
        Assert.True(PluginEventLogic.ShouldHideFromViewer(
            1, CsTeam.Terrorist, 3, CsTeam.Terrorist, ffaEnabled: true));  // FFA: everyone is enemy
        Assert.False(PluginEventLogic.ShouldHideFromViewer(
            1, CsTeam.Terrorist, 1, CsTeam.Terrorist, ffaEnabled: true));  // never hide from self

        Assert.True(PluginEventLogic.ShouldHideDisguiseProp(1, 1));
        Assert.False(PluginEventLogic.ShouldHideDisguiseProp(1, 2));
    }

    [Fact]
    public void ShouldAutoBuyOnSpawn_LoadedHumanWithHistory()
    {
        Assert.True(PluginEventLogic.ShouldAutoBuyOnSpawn(false, true, true, 2));
        Assert.False(PluginEventLogic.ShouldAutoBuyOnSpawn(true, true, true, 2));
        Assert.False(PluginEventLogic.ShouldAutoBuyOnSpawn(false, false, true, 2));
        Assert.False(PluginEventLogic.ShouldAutoBuyOnSpawn(false, true, false, 2));
        Assert.False(PluginEventLogic.ShouldAutoBuyOnSpawn(false, true, true, 0));
    }

    [Fact]
    public void IsSameHuman_SlotReuseNeverMatches()
    {
        var world = new FakeSkillWorld();
        Assert.True(world.IsSameHuman(world.Owner, 101));
        Assert.False(world.IsSameHuman(world.Victim, 101));
        Assert.False(world.IsSameHuman(null, 101));
    }

    [Fact]
    public void IsSameHuman_DoesNotReadSteamIdForInvalidPlayersOrBots()
    {
        var world = new FakeSkillWorld();
        world.Steam.Clear(); // Any SteamId read now throws.
        world.Bot[1] = true;
        Assert.False(world.IsSameHuman(world.Owner, 101));
        Assert.False(world.IsSameHuman(world.Stranger, 103));
    }

    [Fact]
    public void SpectatorInfo_ClearVersusDefer()
    {
        Assert.True(PluginEventLogic.ShouldClearSpectatorInfo(true, false, true, true));   // bot viewer
        Assert.True(PluginEventLogic.ShouldClearSpectatorInfo(false, true, true, true));   // alive viewer
        Assert.True(PluginEventLogic.ShouldClearSpectatorInfo(false, false, false, false)); // no session
        Assert.True(PluginEventLogic.ShouldClearSpectatorInfo(false, false, true, false));  // opted out
        Assert.False(PluginEventLogic.ShouldClearSpectatorInfo(false, false, true, true));

        Assert.Equal(true, PluginEventLogic.SpectatorInfoClearOrDefer(false, false, false)); // no target: clear
        Assert.Equal(false, PluginEventLogic.SpectatorInfoClearOrDefer(true, true, false));  // bot target: defer
        Assert.Equal(false, PluginEventLogic.SpectatorInfoClearOrDefer(true, false, true));  // menu open: defer
        Assert.Null(PluginEventLogic.SpectatorInfoClearOrDefer(true, false, false));         // show

        Assert.Equal("3|barbarian|12|2", PluginEventLogic.SpectatorSignature(3, "barbarian", 12, 2));
    }

    [Fact]
    public void IsGiftTeammateCandidate_AliveHumanTeammateOnly()
    {
        Assert.True(PluginEventLogic.IsGiftTeammateCandidate(
            true, false, false, true, 2, 1, CsTeam.Terrorist, CsTeam.Terrorist, true));
        Assert.False(PluginEventLogic.IsGiftTeammateCandidate(
            true, false, false, true, 1, 1, CsTeam.Terrorist, CsTeam.Terrorist, true)); // self
        Assert.False(PluginEventLogic.IsGiftTeammateCandidate(
            true, false, false, true, 2, 1, CsTeam.CounterTerrorist, CsTeam.Terrorist, true)); // enemy
        Assert.False(PluginEventLogic.IsGiftTeammateCandidate(
            true, true, false, true, 2, 1, CsTeam.Terrorist, CsTeam.Terrorist, true)); // bot
        Assert.False(PluginEventLogic.IsGiftTeammateCandidate(
            true, false, false, true, 2, 1, CsTeam.Terrorist, CsTeam.Terrorist, false)); // dead
        Assert.False(PluginEventLogic.IsGiftTeammateCandidate(
            true, false, false, false, 2, 1, CsTeam.Terrorist, CsTeam.Terrorist, true)); // disconnected
    }

    [Fact]
    public void ShouldTrackMultikill_OutsideWarmupOnly()
    {
        Assert.True(PluginEventLogic.ShouldTrackMultikill(true, false));
        Assert.False(PluginEventLogic.ShouldTrackMultikill(true, true));
        Assert.False(PluginEventLogic.ShouldTrackMultikill(true, null)); // no game rules
        Assert.False(PluginEventLogic.ShouldTrackMultikill(false, false));
    }

    [Fact]
    public void SelectTraceCandidateIndices_EligibleLivingDedupedByOrigin()
    {
        var candidates = new List<(bool, bool, int, System.Numerics.Vector3?)>
        {
            (true, true, 100, new System.Numerics.Vector3(10, 0, 0)),
            (true, true, 100, new System.Numerics.Vector3(10, 0, 0)), // stacked spawn: dedupe
            (false, true, 100, new System.Numerics.Vector3(20, 0, 0)), // ineligible team/bot
            (true, false, 0, null),                                     // no pawn
            (true, true, 0, new System.Numerics.Vector3(30, 0, 0)),    // dead
            (true, true, 50, System.Numerics.Vector3.Zero),             // invalid origin
            (true, true, 50, new System.Numerics.Vector3(40, 0, 0)),
        };
        Assert.Equal([0, 6], PluginEventLogic.SelectTraceCandidateIndices(candidates));
    }
}
