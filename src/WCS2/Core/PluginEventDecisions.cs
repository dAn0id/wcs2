using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

/// <summary>Objective events that award XP (and sometimes Daily Quest progress).</summary>
public enum ObjectiveKind
{
    BombPlanted,
    BombExploded,
    BombDefused,
    HostageRescued,
}

/// <summary>Planned objective award: XP amount/reason plus Daily Quest recording.</summary>
public readonly record struct ObjectiveAward(int Xp, string Reason, bool RecordQuest);

/// <summary>How the damage pipeline resolves the attacker entity.</summary>
public enum AttackerEntityKind
{
    Unknown,
    Pawn,
    Controller,
    PlayerDesigner,
    ControllerDesigner,
}

/// <summary>Which weapon's ArmorRatio estimates post-armor damage.</summary>
public enum ArmorRatioSource
{
    None,
    AbilityWeapon,
    ActiveWeapon,
}

/// <summary>Skill-HUD bar mode for one viewer on one draw tick.</summary>
public enum HudBarMode
{
    /// <summary>Match panel or a menu is open: draw no bar, hide toasts.</summary>
    Hidden,
    Demo,
    Live,
    None,
}

/// <summary>css_skillpreview start outcome.</summary>
public enum SkillPreviewOutcome
{
    HudUnavailable,
    UnknownRace,
    Start,
}

/// <summary>OnCanAcquire outcome.</summary>
public enum AcquireDecision
{
    Continue,
    Block,
}

/// <summary>sv_tags merge log shape.</summary>
public enum ServerTagLogKind
{
    AddedAndRemoved,
    Added,
    Stripped,
}

/// <summary>
/// Remaining pure decisions from WcsPlugin's event/command/lifecycle
/// handlers that <see cref="PluginEventLogic"/> does not cover yet:
/// objective awards, disconnect identity resolution, HUD draw mode,
/// CheckTransmit buffer building, damage-recording thresholds, precache
/// resource list, and the exact chat lines those handlers emit. The plugin
/// gathers live state and applies effects; ordering-sensitive gates
/// (trigger-mode dedup, RNG-free checks) keep their historical order here.
/// </summary>
public static class PluginEventDecisions
{
    // --- Objective XP ---

    public static ObjectiveAward DecideObjective(ObjectiveKind kind, int configuredXp, int dailyQuestXp)
    {
        string reason = kind switch
        {
            ObjectiveKind.BombPlanted => "planting the bomb",
            ObjectiveKind.BombExploded => "bomb detonation",
            ObjectiveKind.BombDefused => "defusing the bomb",
            _ => "rescuing a hostage",
        };
        bool recordQuest = dailyQuestXp > 0
                           && kind is ObjectiveKind.BombPlanted or ObjectiveKind.BombDefused;
        return new ObjectiveAward(configuredXp > 0 ? configuredXp : 0, reason, recordQuest);
    }

    /// <summary>Daily Quest events from a kill: human-vs-human only, feature must award XP.</summary>
    public static IReadOnlyList<DailyQuestEvent> DeathQuestEvents(
        int dailyQuestXp, bool attackerIsBot, bool victimIsBot, bool headshot, bool knifeKill)
    {
        var events = new List<DailyQuestEvent>(2);
        if (dailyQuestXp <= 0 || attackerIsBot || victimIsBot)
            return events;
        if (headshot) events.Add(DailyQuestEvent.HeadshotKill);
        if (knifeKill) events.Add(DailyQuestEvent.KnifeKill);
        return events;
    }

    // --- Disconnect / identity resolution ---

    /// <summary>
    /// Slot-disconnect fallback: the session's SteamID wins; the (possibly
    /// already invalid) controller only fills in when no session was known.
    /// </summary>
    public static ulong ResolveSlotDisconnectSteamId(ulong sessionSteamId, bool playerValid, ulong playerSteamId)
        => sessionSteamId != 0UL ? sessionSteamId : playerValid ? playerSteamId : 0UL;

    /// <summary>
    /// Event-disconnect: a present session's SteamID is authoritative even
    /// when it is 0 (bot/unloaded); only a missing session falls back.
    /// </summary>
    public static ulong ResolveEventDisconnectSteamId(bool hasSession, ulong sessionSteamId, ulong playerSteamId)
        => hasSession ? sessionSteamId : playerSteamId;

    /// <summary>Whether disconnect cleanup should clear per-SteamID menu/shop state.</summary>
    public static bool ShouldClearSteamIdState(ulong steamId) => steamId > 0UL;

    /// <summary>
    /// Identity re-validation for deferred work (poison cloud owner, admin
    /// replies): same slot occupant, connected, same bot/human kind, and
    /// for humans the same SteamID. Bots have no stable SteamID to check.
    /// </summary>
    public static bool MatchesIdentity(
        int slot, bool candidateValid, bool connected,
        bool candidateIsBot, bool isBot, ulong candidateSteamId, ulong steamId)
        => slot >= 0 && candidateValid && connected
           && candidateIsBot == isBot
           && (isBot || candidateSteamId == steamId);

    /// <summary>Synthetic skill-kill attribution: the pending attacker must still be that player.</summary>
    public static bool MatchesPendingAttacker(
        bool attackerValid, bool attackerIsBot, bool pendingIsBot,
        ulong attackerSteamId, ulong pendingSteamId)
        => attackerValid && attackerIsBot == pendingIsBot
           && (pendingIsBot || attackerSteamId == pendingSteamId);

    /// <summary>Root-admin update notice is armed when a human joins a playing team.</summary>
    public static bool ShouldArmRootAdminNotice(bool isBot, int team)
        => !isBot && (team == (int)CsTeam.Terrorist || team == (int)CsTeam.CounterTerrorist);

    /// <summary>Deferred root-admin notice recheck: still the same human in that slot.</summary>
    public static bool ShouldNotifyRootAdmin(bool playerValid, bool isBot, ulong playerSteamId, ulong steamId)
        => playerValid && !isBot && playerSteamId == steamId;

    // --- Spawn / round lifecycle gates ---

    public static bool ShouldMarkSpawnedBeforeDbLoad(bool isBot, bool isLoaded)
        => !isBot && !isLoaded;

    public static bool ShouldRecordRacePick(bool isBot) => !isBot;

    public static bool ShouldRecordDiversity(bool isBot, bool teamDiversityBonus)
        => !isBot && teamDiversityBonus;

    /// <summary>Multikill roster join on spawn: humans on a playing team (checked by caller).</summary>
    public static bool ShouldJoinMultikillOnSpawn(bool isBot, bool isHltv)
        => !isBot && !isHltv;

    public static bool ShouldJoinMultikillOnRoundStart(bool isValid, bool isBot, bool isHltv, CsTeam team)
        => isValid && !isBot && !isHltv && PluginEventLogic.IsPlayingTeam(team);

    public static bool ShouldResetHudOnConnect(bool isValid, bool isBot)
        => isValid && !isBot;

    /// <summary>Auto-buy recheck on the delayed timer: every spawn-time condition re-validated live.</summary>
    public static bool ShouldAutoBuyRecheck(
        bool unloaded, bool sameRound, bool sameHuman, bool pawnAlive, CsTeam team,
        bool hasSession, bool isLoaded, bool shopAutoBuyEnabled, int lastPurchasedItemCount)
        => !unloaded && sameRound && sameHuman && pawnAlive
           && PluginEventLogic.IsPlayingTeam(team)
           && hasSession && isLoaded && shopAutoBuyEnabled && lastPurchasedItemCount > 0;

    /// <summary>Comeback award is active only when a streak ended and XP is configured.</summary>
    public static bool IsComebackAwardActive(bool streakRecorded, int comebackXp)
        => streakRecorded && comebackXp > 0;

    public static string FormatComebackReason(int comebackStreak)
        => $"comeback bonus ({comebackStreak}L streak)";

    public static string FormatMultikillAnnounce(string? attackerName, string label)
        => $"{attackerName}: {label}!";

    public static string FormatSpawnText(string raceName, int raceLevel)
        => $"Playing {ChatColors.Green}{raceName}{ChatColors.Default} (Lvl {raceLevel}). " +
           $"Type {ChatColors.Yellow}!wcs{ChatColors.Default} for menu.";

    // --- Prediction hint on death ---

    /// <summary>
    /// Prediction hint timing: suppressed for bots/disabled XP; delayed past
    /// the kill-recap toast when one will show, immediate otherwise.
    /// </summary>
    public static (bool Hint, bool Delayed, float Delay) DecidePredictionHint(
        int predictionXp, bool victimIsBot, bool waitForRecap, int recapDurationSeconds)
    {
        if (predictionXp <= 0 || victimIsBot)
            return (false, false, 0f);
        return waitForRecap
            ? (true, true, recapDurationSeconds + 0.5f)
            : (true, false, 0f);
    }

    /// <summary>Whether the death hint waits for an active kill recap.</summary>
    public static bool ShouldWaitForRecap(bool killRecapEnabled, bool sessionRecapEnabled)
        => killRecapEnabled && sessionRecapEnabled;

    // --- Round-start quest toast ---

    /// <summary>
    /// Splits the plain-text quest toast into title/body for the Panorama
    /// toast; anything that does not split in two falls back to center HTML.
    /// </summary>
    public static (bool UseToast, string Title, string Body) PlanQuestToast(string plainText)
    {
        var lines = plainText.Split('\n', 2);
        return lines.Length == 2
            ? (true, lines[0].Replace("DAILY QUEST", "Daily Quest"), lines[1])
            : (false, string.Empty, string.Empty);
    }

    // --- Item equip / pickup ---

    /// <summary>Equipped weapon name: event item wins, active weapon is the fallback.</summary>
    public static string EquippedWeaponName(string? eventItem, string? activeWeaponDesigner)
        => !string.IsNullOrEmpty(eventItem) ? eventItem : activeWeaponDesigner ?? string.Empty;

    /// <summary>Hex knife-only: equipping anything but a knife forces the knife slot.</summary>
    public static bool ShouldForceKnifeSlot(bool hexKnifeOnly, bool equippedIsKnife)
        => hexKnifeOnly && !equippedIsKnife;

    public static bool ShouldForceKnifeSlotRecheck(
        bool playerValid, bool isBot, bool pawnAlive, bool stillHexKnifeOnly)
        => playerValid && !isBot && pawnAlive && stillHexKnifeOnly;

    public static bool ShouldSnapshotWeaponsOnPickup(bool hasSession, bool pawnAlive)
        => hasSession && pawnAlive;

    // --- Damage pipeline leftovers ---

    public static AttackerEntityKind ClassifyAttackerEntity(
        bool isPawn, bool isController, string? designerName)
    {
        if (isPawn) return AttackerEntityKind.Pawn;
        if (isController) return AttackerEntityKind.Controller;
        if (designerName == "player") return AttackerEntityKind.PlayerDesigner;
        if (designerName == "cs_player_controller") return AttackerEntityKind.ControllerDesigner;
        return AttackerEntityKind.Unknown;
    }

    /// <summary>Weapon-name fallback chain: ability, then inflictor, then active weapon.</summary>
    public static string WeaponNameFallback(string? ability, string? inflictor, string? activeWeapon)
        => ability ?? inflictor ?? activeWeapon ?? string.Empty;

    public static bool IsWeaponDesignerName(string? designerName)
        => designerName?.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ?? false;

    /// <summary>
    /// ArmorRatio source for the post-armor estimate: the ability weapon when
    /// it really is a weapon entity, else the attacker's active weapon.
    /// </summary>
    public static ArmorRatioSource DecideArmorRatioSource(
        bool abilityValid, bool abilityHandleNonZero, string? abilityDesigner, bool activeWeaponValid)
    {
        if (abilityValid && abilityHandleNonZero && IsWeaponDesignerName(abilityDesigner))
            return ArmorRatioSource.AbilityWeapon;
        return activeWeaponValid ? ArmorRatioSource.ActiveWeapon : ArmorRatioSource.None;
    }

    /// <summary>Total-damage recap recording threshold (sub-0.5 chip damage is noise).</summary>
    public static bool ShouldRecordTotalDamage(
        bool attackerValid, int attackerSlot, int victimSlot, float damage)
        => attackerValid && attackerSlot != victimSlot && damage > 0.5f;

    public static bool ShouldRecordWcsDamage(float wcsBonusDamage, bool attackerValid)
        => wcsBonusDamage > 0.5f && attackerValid;

    public static string WcsDamageSourceLabel(string? raceName)
        => !string.IsNullOrWhiteSpace(raceName) ? $"{raceName} Bonus" : "WCS Bonus";

    public static string HelmBlockedLine
        => $"{ChatColors.Gold}Helm of Excellence{ChatColors.Default} blocked a headshot!";

    public static string SpiritWalkEndedLine
        => $"{ChatColors.LightBlue}Spirit Walk{ChatColors.Default} ended!";

    // --- Kill recap attacker snapshot ---

    public static int KillRecapAttackerHp(bool pawnAlive, bool pawnValid, int health)
        => pawnAlive && pawnValid ? Math.Max(0, health) : 0;

    public static string KillRecapRaceName(string? raceName, string? sessionRaceKey)
        => raceName ?? sessionRaceKey ?? "Unknown";

    // --- Skill HUD draw / preview / models ---

    public static bool IsHudViewer(bool isValid, bool isBot, bool isHltv, bool connected)
        => isValid && !isBot && !isHltv && connected;

    /// <summary>
    /// Per-viewer HUD decision: match panel and ordinary menu mode hide the bar and
    /// toasts; a running demo preview wins over the live bar (but never
    /// while Panorama previewing); the live bar needs a loaded session and
    /// a known race. Toasts hide while previewing or off Panorama.
    /// </summary>
    public static (HudBarMode Mode, bool HideToasts) DecideHudBar(
        bool matchPanelVisible, bool previewing, bool panoramaOpen, bool classicMenuOpen,
        bool demoActive, bool demoRaceFound,
        bool pawnAlive, bool hasLoadedSession, bool raceFound,
        bool usesPanorama, bool liveMenus = false)
    {
        // Keep gameplay values and suppress only transient notifications during interaction.
        if (liveMenus && !matchPanelVisible && (panoramaOpen || classicMenuOpen))
            return (pawnAlive && hasLoadedSession && raceFound ? HudBarMode.Live : HudBarMode.None, true);
        if (matchPanelVisible || (!previewing && panoramaOpen) || classicMenuOpen)
            return (HudBarMode.Hidden, true);
        bool hideToasts = previewing || !usesPanorama;
        if (!previewing && demoActive && demoRaceFound)
            return (HudBarMode.Demo, hideToasts);
        bool showLive = !matchPanelVisible && (pawnAlive || previewing);
        if (showLive && hasLoadedSession && raceFound)
            return (HudBarMode.Live, hideToasts);
        return (HudBarMode.None, hideToasts);
    }

    public static SkillPreviewOutcome DecideSkillPreview(bool hudFailed, bool raceFound, int skillCount)
    {
        if (hudFailed) return SkillPreviewOutcome.HudUnavailable;
        if (!raceFound || skillCount == 0) return SkillPreviewOutcome.UnknownRace;
        return SkillPreviewOutcome.Start;
    }

    public const string PreviewHudUnavailable = "[WCS2] HUD unavailable. See server logs.";
    public const string PreviewUnknownRace = "[WCS2] Unknown race or no skills. Use !skillpreview <race_key>.";
    public const string PreviewHudError = "[WCS2] HUD error.";

    public static string FormatPreviewStarted(string raceName)
        => $"[WCS2] {raceName} HUD preview started (15s).";

    /// <summary>Custom-model refresh audience: alive, loaded (or bot) players only.</summary>
    public static bool ShouldRefreshModel(
        bool isValid, bool pawnAlive, bool isHltv, bool hasSession, bool isBot, bool isLoaded)
        => isValid && pawnAlive && !isHltv && hasSession && (isBot || isLoaded);

    /// <summary>Rewind history recording: race skill or any owned rewind item enables it.</summary>
    public static bool NeedsRewindTracking(
        bool raceHasRewind, bool hasActiveItems,
        IReadOnlyList<(int Count, bool ItemHasRewind)> items)
    {
        if (raceHasRewind) return true;
        if (!hasActiveItems) return false;
        foreach (var (count, itemHasRewind) in items)
        {
            if (count > 0 && itemHasRewind)
                return true;
        }
        return false;
    }

    // --- Precache / model-check schedule ---

    /// <summary>
    /// Fixed precache resources after the player-model paths: configured
    /// barrel/agent models (blank ones skipped), stock props/particles and
    /// the Human Rift glow. Workshop particle sets are added separately by
    /// the caller so its precached flags flip in the historical order.
    /// </summary>
    public static IReadOnlyList<string> BuildPrecacheResources(
        string? barrelModel, string? tAgentModel, string? ctAgentModel,
        string riftDepartureGlow)
    {
        var resources = new List<string>();
        if (!string.IsNullOrWhiteSpace(barrelModel)) resources.Add(barrelModel);
        if (!string.IsNullOrWhiteSpace(tAgentModel)) resources.Add(tAgentModel);
        if (!string.IsNullOrWhiteSpace(ctAgentModel)) resources.Add(ctAgentModel);
        resources.Add("models/chicken/chicken.vmdl");
        resources.Add("models/weapons/w_muzzlefireshape.vmdl");
        resources.Add("particles/inferno_fx/molotov_fire01.vpcf");
        resources.Add("particles/survival_fx/gas_cannister_impact.vpcf");
        resources.Add(riftDepartureGlow);
        resources.Add("particles/explosions_fx/explosion_smokegrenade_distort.vpcf");
        resources.Add("particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf");
        return resources;
    }

    /// <summary>Post-map-start custom-model checks: delay, retry flag, report flag.</summary>
    public static IReadOnlyList<(float Delay, bool Retry, bool Report)> ModelCheckSchedule { get; } =
        [(2f, false, false), (10f, true, true), (30f, false, true), (90f, false, true)];

    // --- CheckTransmit buffers ---

    /// <summary>
    /// Allocation-free builder for the reusable CheckTransmit buffers: one
    /// entry per alive hidden player with their pawn + weapon + wearable
    /// entity indices contiguous in the index buffer. The caller feeds
    /// native weapon/wearable indices between BeginPlayer/EndPlayer; dead
    /// or invalid players never start an entry.
    /// </summary>
    public ref struct HiddenEntryBuilder
    {
        private readonly List<(int Slot, CsTeam Team, int StartIdx, int Count)> _entries;
        private readonly List<int> _entityIndices;
        private int _slot;
        private CsTeam _team;
        private int _start;
        private bool _open;

        public HiddenEntryBuilder(
            List<(int Slot, CsTeam Team, int StartIdx, int Count)> entries,
            List<int> entityIndices)
        {
            _entries = entries;
            _entityIndices = entityIndices;
            _entries.Clear();
            _entityIndices.Clear();
            _slot = 0;
            _team = default;
            _start = 0;
            _open = false;
        }

        /// <summary>Starts an entry for an alive hidden player; false = skip this player.</summary>
        public bool BeginPlayer(
            int slot, CsTeam team, bool playerValid, bool pawnAlive, bool pawnValid, int pawnIndex)
        {
            _open = false;
            if (!playerValid || !pawnAlive || !pawnValid)
                return false;
            _slot = slot;
            _team = team;
            _start = _entityIndices.Count;
            _entityIndices.Add(pawnIndex);
            _open = true;
            return true;
        }

        public void AddEntityIndex(int entityIndex)
        {
            if (_open)
                _entityIndices.Add(entityIndex);
        }

        public void EndPlayer()
        {
            if (!_open) return;
            _entries.Add((_slot, _team, _start, _entityIndices.Count - _start));
            _open = false;
        }
    }

    /// <summary>
    /// Collects every entity index to remove from one viewer's transmit set
    /// into a reusable buffer: hidden enemies' entities plus the viewer's
    /// own disguise props.
    /// </summary>
    public static void CollectTransmitRemovals(
        IReadOnlyList<(int Slot, CsTeam Team, int StartIdx, int Count)> hiddenEntries,
        IReadOnlyList<int> hiddenEntityIndices,
        IReadOnlyList<(int OwnerSlot, int PropIndex)> disguiseProps,
        int viewerSlot, CsTeam viewerTeam, bool ffaEnabled,
        List<int> removals)
    {
        removals.Clear();
        for (int h = 0; h < hiddenEntries.Count; h++)
        {
            var (hiddenSlot, hiddenTeam, start, count) = hiddenEntries[h];
            if (!PluginEventLogic.ShouldHideFromViewer(
                    hiddenSlot, hiddenTeam, viewerSlot, viewerTeam, ffaEnabled))
                continue;
            int end = start + count;
            for (int idx = start; idx < end; idx++)
                removals.Add(hiddenEntityIndices[idx]);
        }

        for (int d = 0; d < disguiseProps.Count; d++)
        {
            var (ownerSlot, propIndex) = disguiseProps[d];
            if (PluginEventLogic.ShouldHideDisguiseProp(ownerSlot, viewerSlot))
                removals.Add(propIndex);
        }
    }

    // --- Weapon acquisition ---

    /// <summary>
    /// CanAcquire gate order: no restrictions anywhere, missing native
    /// params, invalid player, unrestricted player and unknown weapon data
    /// all let the acquire through; only a known disallowed weapon blocks.
    /// </summary>
    public static AcquireDecision DecideAcquire(
        bool hasAnyRestrictions, bool hasItemServices, bool hasEconView,
        bool playerValid, bool playerRestricted, string? weaponName, bool weaponAllowed)
    {
        if (!hasAnyRestrictions) return AcquireDecision.Continue;
        if (!hasItemServices || !hasEconView) return AcquireDecision.Continue;
        if (!playerValid) return AcquireDecision.Continue;
        if (!playerRestricted) return AcquireDecision.Continue;
        if (string.IsNullOrEmpty(weaponName)) return AcquireDecision.Continue;
        return weaponAllowed ? AcquireDecision.Continue : AcquireDecision.Block;
    }

    // --- Projectile handlers ---

    public static bool IsSmokeProjectile(string? designerName)
        => string.Equals(designerName, "smokegrenade_projectile", StringComparison.Ordinal);

    public static bool IsDecoyProjectile(string? designerName)
        => string.Equals(designerName, "decoy_projectile", StringComparison.OrdinalIgnoreCase);

    public static string FormatDecoyTooFar(float maxDistance)
        => $"Decoy is too far to teleport (max {maxDistance:F0} units).";

    public static bool ShouldRemoveDecoy(bool removeDecoy, bool entityValid, string? designerName)
        => removeDecoy && entityValid && IsDecoyProjectile(designerName);

    /// <summary>Poison cloud tick expiry: unloaded plugin or past the cloud lifetime stops it.</summary>
    public static bool IsPoisonCloudExpired(bool unloaded, float now, float expiresAt)
        => unloaded || now >= expiresAt;

    /// <summary>Slow refresh duration: one tick interval plus a small overlap margin.</summary>
    public static float PoisonSlowDuration(float interval) => interval + 0.15f;

    /// <summary>Fireball splash audience: playing teams, allies only under FFA.</summary>
    public static bool ShouldDamageFireballEnemy(CsTeam enemyTeam, CsTeam playerTeam, bool ffaEnabled)
        => PluginEventLogic.IsPlayingTeam(enemyTeam) && (ffaEnabled || enemyTeam != playerTeam);

    public static float Distance3D(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // --- Prestige chat / footstep audio gates ---

    /// <summary>SayText2 sender index must address a real player slot.</summary>
    public static bool IsPrestigeChatIndexValid(int index, int maxPlayers)
        => index > 0 && index <= maxPlayers;

    public static bool ShouldRewritePrestigeName(
        bool playerValid, bool isBot, bool hasSession, bool sessionLoaded,
        ulong sessionSteamId, ulong playerSteamId)
        => playerValid && !isBot && hasSession && sessionLoaded && sessionSteamId == playerSteamId;

    /// <summary>Footstep source must be a silent-footsteps entity with a positive index.</summary>
    public static bool IsSilentFootstepSource(int entityIndex, bool isSilentEntity)
        => entityIndex > 0 && isSilentEntity;

    public static bool ShouldDropFootstep(
        bool pawnValid, bool controllerValid, bool controllerSilent)
        => pawnValid && controllerValid && controllerSilent;

    /// <summary>CS2 footstep/movement soundevent hashes (UserMessage 208).</summary>
    public static IReadOnlySet<uint> FootstepSoundEvents { get; } = new HashSet<uint>
    {
        3109879199, 70939233, 1342713723, 2722081556, 1909915699, 3193435079, 2300993891, 3847761506,
        4084367249, 2026488395, 2745524735, 2684452812, 2265091453, 1269567645, 520432428, 3266483468,
        1346129716, 2061955732, 2240518199, 2829617974, 1194677450, 1803111098, 3749333696, 29217150,
        1692050905, 2207486967, 2633527058, 3342414459, 988265811, 540697918, 1763490157, 3755338324,
        3161194970, 3753692454, 3166948458, 3997353267, 809738584, 3368720745, 3295206520, 3184465677,
        123085364, 3123711576, 737696412, 1403457606, 1770765328, 892882552, 3023174225, 4163677892,
        3952104171, 4082928848, 1019414932, 1485322532, 1161855519, 1557420499, 1163426340, 2708661994,
        2479376962, 1404198078, 1194093029, 1253503839, 2189706910, 1218015996, 96240187, 1116700262,
        84876002, 1598540856, 2231399653,
        2551626319, 765706800, 2860219006, 2162652424, 117596568, 740474905, 1661204257, 3009312615,
        1506215040, 115843229, 3299941720, 1016523349, 2067683805, 4160462271, 1543118744, 585390608,
        3802757032, 2302139631, 2546391140, 144629619, 4152012084, 4113422219, 1627020521, 2899365092,
        819435812, 3218103073, 961838155, 1535891875, 1826799645, 3460445620, 1818046345, 3666896632,
        3099536373, 1440734007, 1409986305, 1939055066, 782454593, 4074593561, 1540837791, 3257325156
    };

    // --- Server tags / timers / reload ---

    public static ServerTagLogKind DecideServerTagLog(int addedCount, int removedCount)
        => addedCount > 0 && removedCount > 0 ? ServerTagLogKind.AddedAndRemoved
            : addedCount > 0 ? ServerTagLogKind.Added
            : ServerTagLogKind.Stripped;

    public static string FormatSvTagsCommand(string tags) => $"sv_tags \"{tags}\"";

    public static bool ShouldRunRestedXpTimer(bool enabled, int intervalSeconds)
        => enabled && intervalSeconds > 0;

    /// <summary>Dash-teleport announcement when a reload loses the native tracer.</summary>
    public static bool ShouldAnnounceDashTeleport(bool wasNative, bool tracerAvailable)
        => wasNative && !tracerAvailable;

    public static string FormatDashTeleportAnnounce(string chatPrefix)
        => $" {ChatColors.Green}{chatPrefix} {ChatColors.Default}Teleport has switched to " +
           $"{ChatColors.Yellow}Dash-Teleport{ChatColors.Default} for all players.";

    public static string FormatXpExpiredChatAll(string chatPrefix)
        => $" {ChatColors.Green}{chatPrefix} {ChatColors.Default}XP event ended — XP multiplier " +
           $"returned to {ChatColors.Yellow}1x{ChatColors.Default}.";

    /// <summary>
    /// Repository skill-point cap for a race key: loaded race first, then a
    /// disabled race with that key, else the historical default of 32.
    /// </summary>
    public static int MaxSkillPointsForRace(int? loadedRaceSkillMaxSum, int? disabledRaceSkillMaxSum)
        => loadedRaceSkillMaxSum ?? disabledRaceSkillMaxSum ?? 32;

    // --- Small command routing ---

    /// <summary>Empty chat query means "no filter" for race/category menus.</summary>
    public static string? NullIfEmptyQuery(string query)
        => string.IsNullOrEmpty(query) ? null : query;

    /// <summary>!shop routing: bare command opens the menu, a query quick-buys.</summary>
    public static bool ShopOpensMenu(string query) => string.IsNullOrEmpty(query);

    /// <summary>Gift recipient notice only on success with a non-empty message.</summary>
    public static bool ShouldNotifyGiftRecipient(bool success, string? recipientMessage)
        => success && !string.IsNullOrEmpty(recipientMessage);

    /// <summary>Ultimate/ability binds need a valid player with a session.</summary>
    public static bool ShouldTriggerBind(bool playerValid, bool hasSession)
        => playerValid && hasSession;

    // --- Player/command eligibility ---

    /// <summary>Chat-command caller gate: a valid human player.</summary>
    public static bool IsValidHuman(bool isValid, bool isBot) => isValid && !isBot;

    /// <summary>
    /// Inspect-ultimate bind audience: loaded human session with the opt-in
    /// on, still the same alive player in that slot.
    /// </summary>
    public static bool IsInspectUltimateEligible(
        bool hasSession, bool isLoaded, bool isBot, bool inspectUltimate,
        bool playerValid, bool pawnAlive, ulong playerSteamId, ulong sessionSteamId)
        => hasSession && isLoaded && !isBot && inspectUltimate
           && playerValid && pawnAlive && playerSteamId == sessionSteamId;

    /// <summary>Spectator target: another alive valid player.</summary>
    public static bool IsValidSpectatorTarget(
        bool targetValid, int targetSlot, int viewerSlot, bool targetPawnAlive)
        => targetValid && targetSlot != viewerSlot && targetPawnAlive;

    // --- Multikill tracking inputs ---

    public static bool IsValidMultikillAttacker(bool isValid, bool isBot, bool isHltv)
        => isValid && !isBot && !isHltv;

    /// <summary>Multikill kill credit: enemy team, or anyone under FFA.</summary>
    public static bool IsMultikillEnemyKill(bool ffaEnabled, CsTeam attackerTeam, CsTeam victimTeam)
        => ffaEnabled || attackerTeam != victimTeam;

    // --- Weapon-fire clip refund ---

    /// <summary>
    /// Infinite-ammo refund sequence. The caller rolls first (RNG order is
    /// historical: the roll is consumed even for excluded/full weapons);
    /// this decides whether the refund lands.
    /// </summary>
    public static TWeapon? RefundTarget<TPawn, TWeapon>(
        float chancePercent, double roll, TPawn pawn, Func<TPawn, TWeapon?> activeWeapon,
        Func<TWeapon, bool> valid, Func<TWeapon, bool> excluded,
        Func<TWeapon, int> maxClip, Func<TWeapon, int> clip) where TWeapon : class
    {
        // Read native fields only after each preceding guard succeeds.
        if (!(chancePercent > 0f) || !InfiniteAmmoLogic.RollRefund(chancePercent, roll)) return null;
        var weapon = activeWeapon(pawn);
        if (weapon == null || !valid(weapon) || excluded(weapon)) return null;
        return InfiniteAmmoLogic.ShouldRefundClip(maxClip(weapon), clip(weapon)) ? weapon : null;
    }

    // --- Fireball launch / poison cloud staging ---

    /// <summary>Eye height for the fireball launch origin, defaulting to 64.</summary>
    public static float FireballEyeHeight(float? viewOffsetZ)
        => viewOffsetZ > 0f ? viewOffsetZ.Value : 64f;

    public static bool ShouldOverrideFireballLaunch(float launchSpeed, bool hasPawnOrigin)
        => launchSpeed > 0f && hasPawnOrigin;

    /// <summary>Poison cloud shockwave radius cap.</summary>
    public static float PoisonShockwaveRadius(float radius) => MathF.Min(radius, 220f);

    public static float PoisonCloudExpiresAt(float now, float maxCloudDuration)
        => now + maxCloudDuration;

    /// <summary>Fireball splash radius floor.</summary>
    public static float FireballSplashRadius(float radius) => MathF.Max(1f, radius);

    // --- Damage pipeline gates ---

    /// <summary>Finite headshot-block charges only consume on damaging headshots.</summary>
    public static bool ShouldTryHeadshotBlock(bool isHeadshot, float damage)
        => isHeadshot && damage > 0f;

    /// <summary>
    /// Lethal-save phase gate: cheat-death available and both the raw and
    /// estimated post-armor damage would kill.
    /// </summary>
    public static bool ShouldRunLethalSave(
        bool canLethalSave, float damage, float estimatedHpDamage, int health)
        => canLethalSave && damage >= health && estimatedHpDamage >= health;

    // --- Spawn summary / kill recap text ---

    public static string? FeaturedRaceNote(bool isFeaturedRace, string bonusPercent)
        => isFeaturedRace ? $"Featured Race of the Week ({bonusPercent} XP)" : null;

    /// <summary>Kill-recap toast body: HTML heading softened for plain text.</summary>
    public static string KillRecapToastHtml(string html)
        => html.Replace("KILLED BY</b>", "Killed by</b>");

    // --- Server tags ---

    /// <summary>An invalid telemetry challenge tag is dropped, never merged.</summary>
    public static string? ValidChallengeTagOrNull(string? tag, bool isValid)
        => isValid ? tag : null;

    public static bool ShouldWarnMissingSvTags(int desiredTagCount) => desiredTagCount > 0;
}
