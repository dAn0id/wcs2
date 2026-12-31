using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

/// <summary>Which surface one planned reply line goes to.</summary>
public enum ReplyChannel
{
    Chat,
    Console,
    /// <summary>CommandInfo.ReplyToCommand (player console / RCON reply).</summary>
    Reply,
}

/// <summary>One line of a planned command output, in emission order.</summary>
public readonly record struct ReplyLine(ReplyChannel Channel, string Text)
{
    public static ReplyLine Chat(string text) => new(ReplyChannel.Chat, text);
    public static ReplyLine Console(string text) => new(ReplyChannel.Console, text);
    public static ReplyLine Reply(string text) => new(ReplyChannel.Reply, text);
}

/// <summary>Log severity for a console-caller notice (None = player caller).</summary>
public enum NoticeLog
{
    None,
    Info,
    Warning,
}

/// <summary>
/// Pure reply/output planning for WcsPlugin's console and admin commands:
/// permission-denied wording per command family, which lines go to chat vs
/// the caller's console vs the server console (with or without the [WCS2]
/// prefix), export framing, and the sequencing decisions (audit / broadcast
/// / reload-before-reply) behind xp-multiplier and sync-defaults. WcsPlugin
/// only emits the planned lines through the native surfaces, so a console
/// caller can never be answered in chat (or vice versa) by accident.
/// </summary>
public static class PluginReplyLogic
{
    public static string ConsoleLine(string message) => $"[WCS2] {message}";

    // --- Permission-denied wording (exact per command family) ---

    /// <summary>Root-admin-only commands: action phrase like "run wcs_status".</summary>
    public static string RootAdminDenied(string action)
        => $"Only Root Admins (@css/root or admin_steam_ids) can {action}.";

    /// <summary>WCS-admin-or-console commands.</summary>
    public static string WcsAdminDenied(string command)
        => $"Only WCS Admins (@wcs/admin) or the server console can run {command}.";

    /// <summary>WCS-admin commands whose wording also names root/steam-id admins.</summary>
    public static string WcsAdminDeniedWithRoot(string command)
        => $"Only WCS Admins (@wcs/admin, @css/root or admin_steam_ids) can run {command}.";

    public const string AdminMenuDenied = "Admin only.";
    public const string WorkshopAdminDenied = "[WCS2] WCS admin permission required.";

    /// <summary>
    /// Notice shown to a player caller in chat and mirrored to their console
    /// reply, or logged + printed for a console caller. Used by the
    /// update/telemetry root-admin commands.
    /// </summary>
    public static (IReadOnlyList<ReplyLine> Lines, NoticeLog Log) NoticePlan(
        string message, bool forPlayer, NoticeLog consoleLog)
    {
        if (forPlayer)
            return ([ReplyLine.Chat(message), ReplyLine.Reply(ConsoleLine(message))], NoticeLog.None);
        return ([ReplyLine.Console(ConsoleLine(message))], consoleLog);
    }

    // --- wcs_update_check / wcs_update ---

    public const string UpdateCheckStarting = "Checking GitHub for WCS2 updates...";
    public const string UpdateCheckConsoleLine = "[WCS2] Checking GitHub for updates...";
    public const string UpdateBusy = "An update is already in progress.";
    public const string UpdateUsage = "Usage: wcs_update [stable]";
    public const string UpdateStarting = "Starting WCS2 update check/install...";

    public enum UpdateInstallDecision
    {
        Denied,
        Busy,
        Usage,
        Start,
    }

    /// <summary>
    /// Gate order for wcs_update: permission first, then the in-progress
    /// guard, then argument validation — a denied or busy caller never
    /// reaches the usage check, and usage never starts an install.
    /// </summary>
    public static UpdateInstallDecision DecideUpdateInstall(
        bool callerAllowed, bool isUpdating, bool argsValid)
    {
        if (!callerAllowed) return UpdateInstallDecision.Denied;
        if (isUpdating) return UpdateInstallDecision.Busy;
        if (!argsValid) return UpdateInstallDecision.Usage;
        return UpdateInstallDecision.Start;
    }

    // --- wcs_telemetry_report ---

    /// <summary>Console log severity for a manual telemetry report outcome.</summary>
    public static NoticeLog TelemetryReportLog(bool started)
        => started ? NoticeLog.Info : NoticeLog.Warning;

    // --- wcs_tracetest / wcs_status / wcs2_version ---

    public static string FormatTraceTestMessage(bool hasCandidate, float x, float y, float z, string? result)
        => !hasCandidate
            ? "[WCS2] wcs_tracetest needs a living T or CT player or bot."
            : $"[WCS2] wcs_tracetest @ ({x:F0},{y:F0},{z:F0}): {result}";

    public static string FormatStatusChatSummary(
        string version, int raceCount, int itemCount, string tracerState,
        int loadedSessions, int totalSessions)
        => $"WCS2 v{version}: {raceCount} races, {itemCount} items, tracer={tracerState}, " +
           $"sessions={loadedSessions}/{totalSessions} (details in console).";

    public static string FormatVersionChat(string version) => $"Version {version}";
    public static string FormatVersionConsole(string version) => $"[WCS2] Version {version}";

    // --- wcs_workshop ---

    public static string FormatWorkshopCheck(string key, string checkResult)
        => $"[WCS2] {key}: {checkResult}";

    public static string FormatWorkshopReload(string reloadResult) => "[WCS2] " + reloadResult;

    public static string FormatWorkshopUsage(string mapName)
        => $"[WCS2] wcs_workshop [status|fix|reload CONFIRM]. Reload ends the round on {mapName}.";

    // --- wcs_reload validate / !spendskills all / !gift ---

    public const string ReloadUsage = "Usage: wcs_reload [validate]";

    /// <summary>Chat summary for wcs_reload validate; details go to the caller's console.</summary>
    public static string FormatValidateChatSummary(string firstLine, bool isClean)
        => isClean ? firstLine : $"{firstLine} Full list printed to your console.";

    public static string FormatSpendAllReply(int spent, string summary)
        => spent > 0
            ? $"Spent {ChatColors.Green}{spent} pts{ChatColors.Default}: {summary}"
            : string.IsNullOrWhiteSpace(summary) ? "No skill points could be spent." : summary;

    public const string GiftDisabled = "Shop gifting is currently disabled on this server.";
    public const string GiftUsage = "Usage: !gift (opens menu) or !gift <teammate> <item>";

    // --- wcs_race_stats output ---

    /// <summary>Usage line when the mode argument is missing/invalid or extra args were given.</summary>
    public static string FormatRaceStatsUsage(string parseError)
        => string.IsNullOrEmpty(parseError) ? "Usage: wcs_race_stats [csv|reset]" : parseError;

    public static bool IsRaceStatsUsage(int argCount, bool modeParsed)
        => argCount > 2 || !modeParsed;

    /// <summary>
    /// Ordered output for wcs_race_stats: CSV lines are raw on every surface;
    /// the table gets a header and [WCS2]-prefixed lines, and an empty table
    /// says so explicitly (chat for a player, console for the server).
    /// </summary>
    public static IReadOnlyList<ReplyLine> RaceStatsOutput(
        bool csv, bool forPlayer, int rowCount, IReadOnlyList<string> lines)
    {
        var plan = new List<ReplyLine>();
        if (csv)
        {
            if (forPlayer)
                plan.Add(ReplyLine.Chat($"[WCS2] Race stats CSV ({rowCount} race(s)) printed to your console."));
            foreach (string line in lines)
                plan.Add(ReplyLine.Console(line));
            return plan;
        }

        if (forPlayer)
        {
            plan.Add(ReplyLine.Chat("[WCS2] Race stats (picks/kills/deaths/K-D), full table in console:"));
            foreach (string line in lines)
                plan.Add(ReplyLine.Console(ConsoleLine(line)));
            if (rowCount == 0)
                plan.Add(ReplyLine.Chat("No race stats recorded yet."));
        }
        else
        {
            plan.Add(ReplyLine.Console("[WCS2] Race stats (picks/kills/deaths/K-D):"));
            foreach (string line in lines)
                plan.Add(ReplyLine.Console(ConsoleLine(line)));
            if (rowCount == 0)
                plan.Add(ReplyLine.Console("[WCS2] No race stats recorded yet."));
        }
        return plan;
    }

    // --- wcs_admin_log output ---

    public static string AdminLogEmptyMessage(bool hasActionFilter)
        => hasActionFilter
            ? "No entries for this action. Check the action name with wcs_admin_log."
            : "No admin audit log entries recorded yet.";

    public static IReadOnlyList<ReplyLine> AdminLogOutput(
        bool forPlayer, string emptyMessage, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            return [forPlayer ? ReplyLine.Chat(emptyMessage) : ReplyLine.Console(ConsoleLine(emptyMessage))];

        var plan = new List<ReplyLine>
        {
            forPlayer
                ? ReplyLine.Chat($"[WCS2] Showing last {lines.Count} admin log entry(s) in your console.")
                : ReplyLine.Console($"[WCS2] Last {lines.Count} admin audit log entry(s):"),
        };
        foreach (string line in lines)
            plan.Add(ReplyLine.Console(ConsoleLine(line)));
        return plan;
    }

    // --- wcs_top / wcs_list_* output ---

    public static IReadOnlyList<ReplyLine> TopOutput(bool forPlayer, IReadOnlyList<string> lines)
    {
        var plan = lines.Select(ReplyLine.Console).ToList();
        if (forPlayer)
            plan.Add(ReplyLine.Chat("[WCS2] Leaderboard printed to your console."));
        return plan;
    }

    public static string FormatListedRaces(int activeCount, int disabledCount)
        => $"Listed {activeCount} active and {disabledCount} disabled race(s) in your console.";

    public static string FormatListedItems(int itemCount)
        => $"Listed {itemCount} loaded shop item(s) in your console.";

    // --- JSON export framing (wcs_export_player / wcs_export_race / wcs_dump_player) ---

    /// <summary>
    /// BEGIN/END-framed export lines; JSON is split per line with CR stripped
    /// so the block can be copied out of a console log verbatim.
    /// </summary>
    public static IReadOnlyList<string> ExportLines(string command, string id, string json)
    {
        var lines = new List<string> { $"[WCS2] BEGIN {command} {id}" };
        foreach (string line in json.Split('\n'))
            lines.Add(line.TrimEnd('\r'));
        lines.Add($"[WCS2] END {command} {id}");
        return lines;
    }

    public const string ExportPlayerUsage = "Usage: wcs_export_player <steamid64>";
    public const string ExportRaceUsage = "Usage: wcs_export_race <race_key> (see wcs_list_races)";
    public const string DumpPlayerUsage =
        "Usage: wcs_dump_player <name|steamid64> (online players only; offline: wcs_export_player <steamid64>)";
    public const string PlayerInfoUsage = "Usage: wcs_playerinfo <name|steamid64>";

    public static string FormatNoPlayerRecord(ulong steamId)
        => $"[WCS2] No player record found for SteamID64 {steamId}.";

    public static string FormatNoPlayerRecordPlain(ulong steamId)
        => $"No player record found for SteamID64 {steamId}.";

    public static string FormatNoSession(string? playerName, ulong steamId)
        => $"No WCS session loaded for {playerName} ({steamId}).";

    public static string FormatUnknownRaceQuery(string query)
        => $"No loaded race matches '{query}'. Run wcs_list_races to see race keys.";

    public static string FormatRaceExportCap(string raceKey, int jsonLength, int cap)
        => $"Race '{raceKey}' export is {jsonLength} chars and exceeds the {cap}-char console cap; " +
           $"not printed. Open races/{raceKey}.json on the server instead.";

    public static string FormatDumpCap(string? playerName, int jsonLength, int cap)
        => $"Dump for {playerName} is {jsonLength} chars and exceeds the {cap}-char console cap; not printed.";

    public static string FormatExportWritten(ulong steamId)
        => $"Export for {steamId} written to your console.";

    public static string FormatRaceExportWritten(string raceKey)
        => $"Export for race '{raceKey}' written to your console.";

    public static string FormatDumpWritten(string? playerName)
        => $"Dump for {playerName} written to your console.";

    // --- wcs_playerinfo offline prestige sums ---

    /// <summary>
    /// Current-race and total prestige (earned + granted) for the offline
    /// lookup, capped at int.MaxValue so legacy rows cannot overflow the
    /// display. The current race matches case-insensitively; a missing race
    /// row counts as 0.
    /// </summary>
    public static (int Current, int Total) OfflinePrestige(
        string currentRaceKey,
        IReadOnlyList<(string RaceKey, int Prestige, int PrestigeGranted)> races)
    {
        long current = 0;
        long total = 0;
        foreach (var race in races)
        {
            long sum = (long)race.Prestige + race.PrestigeGranted;
            total += sum;
            if (race.RaceKey.Equals(currentRaceKey, StringComparison.OrdinalIgnoreCase))
                current = sum;
        }
        return ((int)Math.Min(int.MaxValue, current), (int)Math.Min(int.MaxValue, total));
    }

    // --- wcs_forget_player failures ---

    public static string FormatForgetPreviewFailed(ulong steamId, string error)
        => $"[WCS2] Failed to inspect stored data for {steamId}: {error}";

    public static string FormatForgetDeleteFailed(ulong steamId, string error)
        => $"[WCS2] Failed to delete stored data for {steamId}: {error}";

    public static string FormatForgetAuditDetails(bool onlineUnloaded, long players, long races, long skills)
        => $"Deleted stored data (online={onlineUnloaded}): players={players}, races={races}, skills={skills}";

    // --- Admin command failures + audit details ---

    public static string FormatTargetNotLoaded(string? targetName)
        => $"{targetName}'s WCS data is not loaded yet; try again in a moment.";

    public static string FormatUnknownRaceKey(string raceKey)
        => $"Unknown or disabled race key '{raceKey}'.";

    public static string FormatSetRaceFailed(string? targetName, string raceName, string feedback)
        => $"Failed to set {targetName}'s race to {raceName}: {feedback}";

    public static string FormatSetLevelFailed(string? targetName)
        => $"Failed to set {targetName}'s level (unknown active race?).";

    public const string NoActiveRaceProgress = "No active race progress found.";
    public const string ResetSkillsTargetNotice = "An admin reset your skills; spend your points with !spendskills.";

    public static string FormatSetRaceTargetNotice(string feedback)
        => $"An admin changed your race: {feedback}";

    public static string AuditGiveBank(int amount, string? targetName, int bankLevel, string commandName)
        => $"+{amount} bank levels to {targetName} (now {bankLevel}) via {commandName}";

    public static string AuditGiveXp(int awarded, string? targetName, string commandName, int requested)
        => $"+{awarded} XP to {targetName} via {commandName} (requested +{requested} XP)";

    public static string AuditSetRace(string? targetName, string raceKey)
        => $"{targetName} -> {raceKey} via wcs_set_race";

    public static string AuditResetSkills(string? targetName)
        => $"reset skills for {targetName} via wcs_reset_skills";

    public static string AuditSetLevel(
        string? targetName, string raceName, int oldLevel, int newLevel, string clampNote, string trimNote)
        => $"{targetName} {raceName} level {oldLevel} -> {newLevel}{clampNote}{trimNote} via wcs_set_level";

    public static string AuditGivePrestige(string? targetName, string raceKey, int previous, int granted)
        => $"{targetName} {raceKey} granted prestige {previous} -> {granted}";

    public static string AuditSetBank(string? targetName, int oldBank, int levels)
        => $"{targetName} bank {oldBank} -> {levels} via wcs_set_bank";

    public static string AuditDbBackup(int keep) => $"wcs_db_backup keep={keep}";
    public static string AuditDbRestore(string? backupFileName)
        => $"wcs_db_restore {(string.IsNullOrWhiteSpace(backupFileName) ? "<newest>" : backupFileName.Trim())}";
    public const string AuditRaceStatsReset = "wcs_race_stats reset";
    public const string AuditReload = "wcs_reload";
    public const string AuditXpReset = "reset to 1x";

    // --- wcs_xp_multiplier outcome sequencing ---

    /// <summary>
    /// Which surfaces an xp-multiplier outcome touches. Broadcast outcomes
    /// (set, reset-while-active) do not also reply in chat to a player
    /// caller — the broadcast already told them — but a console caller still
    /// gets the plain line on the server console.
    /// </summary>
    public readonly record struct XpOutcomePlan(
        bool LogInfo,
        bool Audit,
        string? AuditDetails,
        bool Broadcast,
        string? BroadcastMessage,
        bool ReplyToCaller,
        string Message);

    public static XpOutcomePlan XpStatusPlan(string status)
        => new(false, false, null, false, null, true, status);

    public static XpOutcomePlan XpResetPlan(bool wasActive, bool callerIsConsole, string chatPrefix)
    {
        string message = PluginCommandLogic.FormatXpResetMessage(wasActive);
        return wasActive
            ? new XpOutcomePlan(true, true, AuditXpReset, true,
                PluginCommandLogic.FormatXpResetChatAll(chatPrefix), callerIsConsole, message)
            : new XpOutcomePlan(true, false, null, false, null, true, message);
    }

    public static XpOutcomePlan XpSetPlan(
        float multiplier, int durationMinutes, bool callerIsConsole, string chatPrefix)
        => new(
            true, true,
            PluginCommandLogic.FormatXpSetAuditDetails(multiplier, durationMinutes),
            true,
            PluginCommandLogic.FormatXpSetChatAll(chatPrefix, multiplier, durationMinutes),
            callerIsConsole,
            PluginCommandLogic.FormatXpSetMessage(multiplier, durationMinutes));

    // --- wcs_sync_defaults outcome sequencing ---

    /// <summary>One sync-defaults outcome: reload before replying, warning flag, message.</summary>
    public readonly record struct SyncOutcome(bool ReloadFirst, string Message, bool IsWarning);

    /// <summary>List action replies: up-to-date, or header + pending lines + footer.</summary>
    public static IReadOnlyList<string> SyncListReplies(
        int diffCount, string header, IReadOnlyList<string> pendingLines, string footer)
    {
        if (diffCount == 0)
            return ["All default configs are up to date."];
        var replies = new List<string> { header };
        replies.AddRange(pendingLines);
        replies.Add(footer);
        return replies;
    }

    public static SyncOutcome SyncPatchOutcome(
        bool patchOk, string failedMessage, int addedCount, string successMessage)
    {
        if (!patchOk) return new SyncOutcome(false, failedMessage, true);
        if (addedCount == 0)
            return new SyncOutcome(false,
                "All default keys are present. Checked inline help for missing comments.", false);
        return new SyncOutcome(true, successMessage, false);
    }

    /// <summary>Install-all pre-check: a reply when nothing is pending, else null to proceed.</summary>
    public static SyncOutcome? SyncInstallAllPreCheck(int diffCount)
        => diffCount == 0
            ? new SyncOutcome(false, "All default configs are up to date.", false)
            : null;

    public static SyncOutcome SyncInstallAllOutcome(int installed, string successMessage)
        => installed == 0
            ? new SyncOutcome(false, "Failed to install default configs (check server logs).", true)
            : new SyncOutcome(true, successMessage, false);

    public static SyncOutcome SyncInstallOneOutcome(bool installOk, string failedMessage, string successMessage)
        => installOk
            ? new SyncOutcome(true, successMessage, false)
            : new SyncOutcome(false, failedMessage, true);

    // --- wcs_hud_status lines ---

    /// <summary>Diagnostic lines for wcs_hud_status, in reply order.</summary>
    public static IReadOnlyList<string> HudStatusLines(
        string? selectedRaceLine,
        bool skillFxPrecached,
        bool riftPrecached,
        int hudRaceCount,
        int skillCount,
        bool panoramaReady,
        int panoramaOpenCount,
        int panoramaClicks,
        int demoRequests,
        int demoFrames,
        bool hudFailed,
        bool customModelsEnabled,
        string modelsStatus,
        string modelsDetail,
        string? modelsAdvice,
        bool skillHudReady,
        string skillHudLayout)
    {
        var lines = new List<string>();
        if (selectedRaceLine != null)
            lines.Add(selectedRaceLine);
        lines.Add($"[WCS2] Skill effects precache requested={skillFxPrecached}");
        lines.Add($"[WCS2] Human Rift precache requested={riftPrecached}");
        lines.Add($"[WCS2] HUD races={hudRaceCount} skills={skillCount}");
        lines.Add($"[WCS2] Skills ready={panoramaReady} open={panoramaOpenCount} clicks={panoramaClicks}");
        lines.Add($"[WCS2] Requests={demoRequests} frames={demoFrames} failed={hudFailed}");
        lines.Add($"[WCS2] Custom player models enabled={customModelsEnabled} {modelsStatus}");
        lines.Add($"[WCS2] {modelsDetail}");
        if (customModelsEnabled && modelsAdvice != null)
            lines.Add($"[WCS2] {modelsAdvice}");
        lines.Add($"[WCS2] Skill HUD ready={skillHudReady}, layout={skillHudLayout}");
        return lines;
    }

    public static string FormatHudDemoLine(string raceName, IEnumerable<(string Name, string Icon)> slots)
        => $"[WCS2] {raceName}: " + string.Join(", ", slots.Select(x => $"{x.Name} ({x.Icon})"));
}
