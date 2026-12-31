using System.Globalization;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Data;

namespace WCS2.Core;

/// <summary>Parsed action for <c>wcs_workshop [status|fix|reload CONFIRM]</c>.</summary>
public enum WorkshopCommandAction
{
    Status,
    Fix,
    Reload,
    Usage,
}

/// <summary>Parsed action for <c>!gift [teammate item]</c>.</summary>
public enum GiftCommandAction
{
    Disabled,
    OpenMenu,
    Usage,
    Shortcut,
}

/// <summary>Parsed action for <c>wcs_reload [validate]</c>.</summary>
public enum ReloadCommandAction
{
    Reload,
    Validate,
    Usage,
}

/// <summary>
/// Pure argument parsing for the plugin's console/chat commands that do not
/// already have a dedicated Core parser (admin grants, bank, gift, ...).
/// WcsPlugin passes CommandInfo's arg count/values in; the exact acceptance
/// rules (case sensitivity, trimming, CONFIRM token, numeric ranges) live
/// here so a typo can never silently turn into a reload/update/map change.
/// </summary>
public static class PluginCommandLogic
{
    /// <summary>
    /// Chat-command query text: everything after the command name, trimmed
    /// and unquoted; empty when the command was typed without arguments.
    /// </summary>
    public static string CleanQuery(int argCount, string? argString)
        => argCount > 1 ? (argString ?? string.Empty).Trim().Trim('"', '\'') : string.Empty;

    /// <summary>
    /// wcs_workshop: no argument means status; status/fix take no further
    /// argument; reload needs the exact uppercase CONFIRM token as its only
    /// extra argument (it ends the round). Everything else is usage.
    /// </summary>
    public static WorkshopCommandAction ParseWorkshop(int argCount, string? arg1, string? arg2)
    {
        string action = argCount == 1 ? "status" : (arg1 ?? string.Empty).ToLowerInvariant();
        if (argCount <= 2 && action is "status" or "fix")
            return action == "fix" ? WorkshopCommandAction.Fix : WorkshopCommandAction.Status;
        if (action == "reload" && argCount == 3 && arg2 == "CONFIRM")
            return WorkshopCommandAction.Reload;
        return WorkshopCommandAction.Usage;
    }

    /// <summary>
    /// wcs_reload: no argument reloads; a first argument of "validate"
    /// (trimmed, case-insensitive) dry-runs; anything else is usage and must
    /// not reload. Extra arguments after "validate" are ignored, matching
    /// the historical handler.
    /// </summary>
    public static ReloadCommandAction ParseReload(int argCount, string? arg1)
    {
        if (argCount <= 1)
            return ReloadCommandAction.Reload;
        return (arg1 ?? string.Empty).Trim().Equals("validate", StringComparison.OrdinalIgnoreCase)
            ? ReloadCommandAction.Validate
            : ReloadCommandAction.Usage;
    }

    /// <summary>
    /// wcs_update / wcs_update_install accept at most one argument, the
    /// literal channel name "stable" (case-insensitive, untrimmed).
    /// </summary>
    public static bool IsValidUpdateInstallArgs(int argCount, string? arg1)
        => argCount <= 2
           && (argCount != 2 || (arg1 ?? string.Empty).Equals("stable", StringComparison.OrdinalIgnoreCase));

    /// <summary>!spendskills all spends every point evenly instead of opening the menu.</summary>
    public static bool IsSpendAll(int argCount, string? arg1)
        => argCount > 1
           && (arg1 ?? string.Empty).Trim().Equals("all", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// css_skillpreview race key: explicit argument wins, otherwise the
    /// caller's current race; null/blank means no preview is started.
    /// </summary>
    public static string? SkillPreviewKey(int argCount, string? arg1, string? currentRaceKey)
        => argCount > 1 ? arg1 : currentRaceKey;

    /// <summary>
    /// !rifttest vortex [seconds]: comma decimal separator accepted, range
    /// 0.25-5 seconds, plain decimal notation only (no sign/exponent).
    /// </summary>
    public static bool TryParseVortexSeconds(string raw, out float seconds)
    {
        return float.TryParse(
                   raw.Replace(',', '.'),
                   NumberStyles.AllowDecimalPoint,
                   CultureInfo.InvariantCulture,
                   out seconds)
               && float.IsFinite(seconds)
               && seconds >= 0.25f
               && seconds <= 5f;
    }

    /// <summary>
    /// Whether the target of an admin action gets their own notification:
    /// always for console/RCON callers, and for in-game admins unless they
    /// targeted themselves (the reply already told them).
    /// </summary>
    public static bool ShouldNotifyAdminTarget(int? callerSlot, int targetSlot)
        => callerSlot == null || targetSlot != callerSlot.Value;

    /// <summary>
    /// Builds the best-effort admin audit record; console/RCON callers are
    /// recorded as CONSOLE with SteamID 0.
    /// </summary>
    public static AdminLogRecord BuildAuditRecord(
        ulong? callerSteamId, string? callerName,
        string action, ulong targetSteamId, string details, long timestampUtc)
        => new()
        {
            TimestampUtc = timestampUtc,
            AdminSteamId = callerSteamId ?? 0UL,
            AdminName = callerSteamId == null ? "CONSOLE" : callerName ?? string.Empty,
            Action = action,
            TargetSteamId = targetSteamId,
            Details = details,
        };

    /// <summary>One-line wcs_reload result summary for chat/log.</summary>
    public static string FormatReloadSummary(
        int raceCount, int itemCount, string logLevel,
        bool useNativeTrace, string gamedataMode, bool tracerAvailable)
        => $"Reloaded WCS: {raceCount} races, {itemCount} items " +
           $"(log_level={logLevel}, use_native_trace={useNativeTrace}, " +
           $"gamedata_mode={gamedataMode}, tracer_available={tracerAvailable}).";

    /// <summary>
    /// !gift routing: disabled feature first, bare !gift opens the menu, a
    /// shortcut argument that does not split into teammate+item is usage.
    /// </summary>
    public static GiftCommandAction ClassifyGift(bool giftEnabled, string rawQuery, bool? splitSucceeded)
    {
        if (!giftEnabled) return GiftCommandAction.Disabled;
        if (string.IsNullOrEmpty(rawQuery)) return GiftCommandAction.OpenMenu;
        return splitSucceeded == true ? GiftCommandAction.Shortcut : GiftCommandAction.Usage;
    }

    // --- wcs_xp_multiplier outcome wording ---

    public static string FormatXpResetMessage(bool wasActive)
        => wasActive
            ? "XP event ended — XP multiplier reset to 1x."
            : "XP multiplier is already 1x.";

    public static string FormatXpResetChatAll(string chatPrefix)
        => $" {ChatColors.Green}{chatPrefix} {ChatColors.Default}XP event ended — XP multiplier reset to {ChatColors.Yellow}1x{ChatColors.Default}.";

    public static string FormatXpDurationPart(int durationMinutes)
        => durationMinutes > 0
            ? $" for {XpMultiplierState.FormatRemaining(TimeSpan.FromMinutes(durationMinutes))}"
            : " (until reset or server restart)";

    public static string FormatXpSetMessage(float multiplier, int durationMinutes)
        => $"XP event active: {XpMultiplierState.FormatMultiplier(multiplier)} XP{FormatXpDurationPart(durationMinutes)}!";

    public static string FormatXpSetChatAll(string chatPrefix, float multiplier, int durationMinutes)
        => $" {ChatColors.Green}{chatPrefix} {ChatColors.Default}XP event active: " +
           $"{ChatColors.Yellow}{XpMultiplierState.FormatMultiplier(multiplier)} XP{ChatColors.Default}" +
           $"{FormatXpDurationPart(durationMinutes)}!";

    public static string FormatXpSetAuditDetails(float multiplier, int durationMinutes)
        => $"set {XpMultiplierState.FormatMultiplier(multiplier)} duration={durationMinutes}m";

    // --- Admin command outcome wording (reply + target notice) ---

    public static string FormatGiveBankReply(int amount, string? targetName, int bankLevel)
        => $"Gave +{amount} bank levels to {targetName} (now {bankLevel}).";

    public static string FormatGiveBankTargetNotice(int amount, int bankLevel)
        => $"An admin gave you {ChatColors.Green}+{amount} bank levels{ChatColors.Default} (Bank: {bankLevel} — use !wcsbank).";

    public static string FormatSetRaceReply(string? targetName, string raceName, string raceKey)
        => $"Set {targetName}'s race to {raceName} ({raceKey}).";

    public static string FormatResetSkillsReply(string? targetName)
        => $"Reset skills for {targetName}.";

    public static string FormatLevelClampNote(int requestedLevel, int newLevel)
        => newLevel != requestedLevel ? $" (clamped from {requestedLevel})" : string.Empty;

    public static string FormatLevelTrimNote(int removedPoints)
        => removedPoints > 0 ? $", {removedPoints} skill point(s) removed" : string.Empty;

    public static string FormatSetLevelReply(
        string? targetName, string raceName, int newLevel, int oldLevel,
        string clampNote, string trimNote)
        => $"Set {targetName}'s {raceName} level to {newLevel} (was {oldLevel}){clampNote}{trimNote}.";

    public static string FormatSetLevelTargetNotice(
        string raceName, int newLevel, int oldLevel, string trimNote)
        => $"An admin set your {raceName} level to {ChatColors.Green}{newLevel}{ChatColors.Default} " +
           $"(was {oldLevel}){trimNote}. Spend points with !spendskills.";

    public static string FormatGivePrestigeReply(
        string? targetName, string raceKey, int granted, int previous, int displayPrestige)
        => $"Set {targetName}'s {raceKey} granted prestige to {granted} (was {previous}, total ★{displayPrestige}).";

    public static string FormatGivePrestigeTargetNotice(
        string raceKey, int granted, int previous, int displayPrestige)
        => $"An admin set your {raceKey} granted prestige to {granted} (was {previous}, total ★{displayPrestige}).";

    public static string FormatSetBankReply(string? targetName, int levels, int oldBank)
        => $"Set {targetName}'s bank to {levels} (was {oldBank}).";

    public static string FormatSetBankTargetNotice(int levels, int oldBank)
        => $"An admin set your level bank to {ChatColors.Green}{levels}{ChatColors.Default} (was {oldBank} — use !wcsbank).";

    // --- Root-admin maintenance command outcome wording ---

    public static string FormatRaceStatsResetMessage(bool queued)
        => queued
            ? "Race statistics reset (all picks/kills/deaths cleared)."
            : "Race statistics reset could not be queued (repository shutting down).";

    public static string FormatDbBackupSuccess(string path, long sizeBytes, int prunedCount, int keep)
        => $"Database backup written: {path} ({sizeBytes} bytes, {prunedCount} old backup(s) pruned, keeping {keep}).";

    public static string FormatDbBackupFailure(string errorMessage)
        => $"Database backup failed: {errorMessage} (see server log).";

    public static string FormatDbRestoreStaged(string sourcePath)
        => $"Database restore staged from {sourcePath}. It takes effect on the next plugin " +
           "load/server restart; the current database will be quarantined as .pre-restore-* " +
           "at that point (nothing is deleted). Restart now to apply it.";

    public static string FormatDbRestoreFailure(string errorMessage)
        => $"Database restore failed: {errorMessage} (see server log).";

    public static string FormatForgetPreview(
        ulong steamId, bool isOnline, long players, long races, long skills, long total)
        => $"[WCS2] Preview for {steamId}{(isOnline ? " [ONLINE - live session will be unloaded]" : string.Empty)}: " +
           $"players={players}, races={races}, skills={skills} (total {total} rows). " +
           $"Run 'wcs_forget_player {steamId} confirm' to permanently delete.";

    public static string FormatForgetDeleted(
        ulong steamId, long players, long races, long skills, bool onlineUnloaded)
        => $"[WCS2] Forgotten {steamId}: deleted players={players}, races={races}, skills={skills} " +
           $"(online_unloaded={onlineUnloaded}).";

    /// <summary>wcs_top rejection message for an unknown or ambiguous race query.</summary>
    public static string FormatTopRaceError(string raceQuery, IReadOnlyList<string> ambiguousRaceNames)
        => ambiguousRaceNames.Count > 1
            ? $"[WCS2] Ambiguous race '{raceQuery}' matches {ambiguousRaceNames.Count} races: " +
              $"{string.Join(", ", ambiguousRaceNames.Take(5))}. Use wcs_list_races for exact keys."
            : $"[WCS2] Unknown race '{raceQuery}'. Use wcs_list_races for exact keys.";
}
