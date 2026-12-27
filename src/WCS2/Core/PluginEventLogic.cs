using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

/// <summary>Which weapon restriction a race applies on spawn/race-change/skill-reset.</summary>
public enum WeaponRestrictionMode
{
    None,
    Allowlist,
    Blocklist,
}

/// <summary>Per-player round-end XP decisions (win, survival, comeback eligibility).</summary>
public readonly record struct RoundEndAward(bool WinXp, bool SurvivalXp, bool ComebackEligible);

/// <summary>
/// Pure gating decisions for WcsPlugin's game-event handlers: who earns
/// kill/assist/recap/round-end credit, who sees round-start quest toasts and
/// multikill announcements, and what CheckTransmit hides from whom. The
/// plugin gathers live player/config state; the rules that decide whether
/// XP, chat or visibility changes happen live here. FFA handling is explicit
/// in every gate: team comparisons are bypassed only when FFA is enabled.
/// </summary>
public static class PluginEventLogic
{
    public static bool IsPlayingTeam(CsTeam team)
        => team is CsTeam.Terrorist or CsTeam.CounterTerrorist;

    /// <summary>Allowlist wins over blocklist when a race defines both.</summary>
    public static WeaponRestrictionMode RestrictionMode(int allowedWeaponCount, int restrictedWeaponCount)
        => allowedWeaponCount > 0 ? WeaponRestrictionMode.Allowlist
            : restrictedWeaponCount > 0 ? WeaponRestrictionMode.Blocklist
            : WeaponRestrictionMode.None;

    /// <summary>
    /// Killer credit gate (kill XP, on-kill triggers, race stats): valid,
    /// distinct attacker/victim on opposing teams (or anyone under FFA).
    /// Suicides and world deaths never pass.
    /// </summary>
    public static bool ShouldCreditKill(
        bool attackerValid, bool victimValid,
        int attackerSlot, int victimSlot,
        bool ffaEnabled, CsTeam attackerTeam, CsTeam victimTeam)
        => attackerValid && victimValid && attackerSlot != victimSlot
           && (ffaEnabled || attackerTeam != victimTeam);

    /// <summary>Assist XP gate: like kill credit, plus assist XP must be configured.</summary>
    public static bool ShouldAwardAssist(
        bool assisterValid, bool victimValid,
        int assisterSlot, int victimSlot, int assistXp,
        bool ffaEnabled, CsTeam assisterTeam, CsTeam victimTeam)
        => assisterValid && victimValid && assisterSlot != victimSlot && assistXp > 0
           && (ffaEnabled || assisterTeam != victimTeam);

    /// <summary>
    /// Daily-quest assist gate: stricter than assist XP — human assister and
    /// victim only, and only while daily quests award XP.
    /// </summary>
    public static bool ShouldRecordDailyQuestAssist(
        int dailyQuestXp,
        bool assisterValid, bool assisterIsBot,
        bool victimValid, bool victimIsBot,
        int assisterSlot, int victimSlot,
        bool ffaEnabled, CsTeam assisterTeam, CsTeam victimTeam)
        => dailyQuestXp > 0
           && assisterValid && !assisterIsBot
           && victimValid && !victimIsBot
           && assisterSlot != victimSlot
           && (ffaEnabled || assisterTeam != victimTeam);

    /// <summary>
    /// Kill-recap toast gate: feature and per-player opt-in on, human victim,
    /// and a real (distinct, valid) attacker to blame.
    /// </summary>
    public static bool ShouldScheduleKillRecap(
        bool recapEnabled, bool hasVictimSession, bool sessionRecapEnabled,
        bool victimIsBot, bool attackerValid,
        int attackerSlot, int victimSlot)
        => recapEnabled && hasVictimSession && sessionRecapEnabled
           && !victimIsBot && attackerValid && attackerSlot != victimSlot;

    /// <summary>
    /// Round-end awards for one player. Win XP goes to the winning playing
    /// team (HLTV excluded, amount must be configured); survival XP is the
    /// else-branch for alive losers on a playing team; comeback eligibility
    /// is human players on the comeback team while a comeback award is
    /// active (the once-per-round SteamID dedupe stays with the caller).
    /// </summary>
    public static RoundEndAward DecideRoundEndAward(
        CsTeam team, CsTeam winner, bool pawnAlive, bool isBot, bool isHltv,
        int roundWinXp, int roundSurvivalXp,
        bool comebackActive, int comebackTeam)
    {
        bool winXp = TraceProbePolicy.EarnsWinXp(team, winner) && !isHltv && roundWinXp > 0;
        bool survivalXp = !winXp
                          && pawnAlive && team != winner && IsPlayingTeam(team)
                          && roundSurvivalXp > 0;
        bool comeback = comebackActive && !isBot && !isHltv && (int)team == comebackTeam;
        return new RoundEndAward(winXp, survivalXp, comeback);
    }

    /// <summary>
    /// Round-start Daily Quest toast audience: connected humans on a playing
    /// team without a menu open (the toast must not fight the menu).
    /// </summary>
    public static bool ShouldShowRoundStartQuestToast(
        bool isValid, bool isBot, bool isHltv, bool connected, CsTeam team, bool menuOpen)
        => isValid && !isBot && !isHltv && connected && IsPlayingTeam(team) && !menuOpen;

    /// <summary>
    /// Multikill announcement audience: the attacker and (outside FFA) their
    /// human teammates; under FFA only the attacker is told.
    /// </summary>
    public static bool ShouldAnnounceMultikill(
        bool recipientValid, bool recipientIsBot, bool recipientIsHltv,
        int recipientSlot, int attackerSlot,
        bool ffaEnabled, CsTeam recipientTeam, CsTeam attackerTeam)
        => recipientValid && !recipientIsBot && !recipientIsHltv
           && (recipientSlot == attackerSlot || (!ffaEnabled && recipientTeam == attackerTeam));

    /// <summary>
    /// CheckTransmit invisibility: an alpha==0 player (and their weapons/
    /// wearables) is hidden from enemies — everyone except themselves and,
    /// outside FFA, their own team.
    /// </summary>
    public static bool ShouldHideFromViewer(
        int hiddenSlot, CsTeam hiddenTeam,
        int viewerSlot, CsTeam viewerTeam, bool ffaEnabled)
        => hiddenSlot != viewerSlot && (ffaEnabled || hiddenTeam != viewerTeam);

    /// <summary>Disguise props are hidden from their own wearer (first-person clarity).</summary>
    public static bool ShouldHideDisguiseProp(int ownerSlot, int viewerSlot)
        => ownerSlot == viewerSlot;

    /// <summary>
    /// Identity re-check for deferred/async replies: the player now occupying
    /// the captured slot must still be the same valid human (slot reuse after
    /// disconnect must never deliver another player's data or feedback).
    /// </summary>
    public static bool IsSameHuman(
        ulong expectedSteamId, bool livePresent, bool liveValid, bool liveIsBot, ulong liveSteamId)
        => livePresent && liveValid && !liveIsBot && liveSteamId == expectedSteamId;

    /// <summary>
    /// Spectator-info viewer gate: bots and alive players clear their shown
    /// signature; a missing session or opt-out clears it too. Only a dead/
    /// spectating human with the feature on proceeds to target checks.
    /// </summary>
    public static bool ShouldClearSpectatorInfo(
        bool viewerIsBot, bool viewerPawnAlive, bool hasSession, bool spectatorInfoEnabled)
        => viewerIsBot || viewerPawnAlive || !hasSession || !spectatorInfoEnabled;

    /// <summary>
    /// Spectator-info target gate: an invalid/self/dead target clears the
    /// signature, while a bot target or open menu merely defers (the
    /// signature is only recorded when actually shown, so deferring does not
    /// eat the one-time display). Returns null for "show it".
    /// </summary>
    public static bool? SpectatorInfoClearOrDefer(bool hasValidTarget, bool targetIsBot, bool menuOpen)
    {
        if (!hasValidTarget) return true;
        if (targetIsBot || menuOpen) return false;
        return null;
    }

    /// <summary>Dedupe signature for the spectator info line: target, race, level, prestige.</summary>
    public static string SpectatorSignature(int targetSlot, string raceKey, int raceLevel, int prestige)
        => $"{targetSlot}|{raceKey}|{raceLevel}|{prestige}";

    /// <summary>
    /// !gift shortcut recipient candidates: alive, connected human teammates
    /// other than the gifter themselves.
    /// </summary>
    public static bool IsGiftTeammateCandidate(
        bool isValid, bool isBot, bool isHltv, bool connected,
        int candidateSlot, int playerSlot,
        CsTeam candidateTeam, CsTeam playerTeam, bool pawnAlive)
        => isValid && !isBot && !isHltv && connected
           && candidateSlot != playerSlot && candidateTeam == playerTeam && pawnAlive;

    /// <summary>
    /// Multikill tracking only runs outside warmup; a missing game-rules
    /// entity (warmup unknown) also suppresses it.
    /// </summary>
    public static bool ShouldTrackMultikill(bool hasTracker, bool? warmupPeriod)
        => hasTracker && warmupPeriod == false;

    /// <summary>
    /// Trace-probe candidate selection: eligible living players with a valid
    /// origin, de-duplicated by origin (stacked spawns probe once), order
    /// preserved. Returns indices into the snapshot list.
    /// </summary>
    public static List<int> SelectTraceCandidateIndices(
        IReadOnlyList<(bool Eligible, bool HasAlivePawn, int Health, Vector3? Origin)> candidates)
    {
        var seen = new HashSet<Vector3>();
        var selected = new List<int>();
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.Eligible || !candidate.HasAlivePawn || candidate.Health <= 0)
                continue;
            if (candidate.Origin is not { } origin)
                continue;
            if (TraceProbePolicy.ValidPosition(origin) && seen.Add(origin))
                selected.Add(i);
        }
        return selected;
    }

    /// <summary>Shop auto-buy on spawn: loaded humans with the setting on and a purchase history.</summary>
    public static bool ShouldAutoBuyOnSpawn(
        bool isBot, bool isLoaded, bool shopAutoBuyEnabled, int lastPurchasedItemCount)
        => !isBot && isLoaded && shopAutoBuyEnabled && lastPurchasedItemCount > 0;
}
