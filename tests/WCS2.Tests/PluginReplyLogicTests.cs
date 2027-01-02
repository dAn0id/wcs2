using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Console/admin command reply planning extracted from WcsPlugin: denied
/// wording per command family, chat-vs-console channel/prefix rules for
/// async outputs, export framing, and xp-multiplier / sync-defaults
/// sequencing. A console caller answered in chat (or a player missing the
/// console copy) is the failure mode under test.
/// </summary>
public sealed class PluginReplyLogicTests
{
    [Fact]
    public void DeniedWording_PerCommandFamily()
    {
        Assert.Equal("Only Root Admins (@css/root or admin_steam_ids) can run wcs_status.",
            PluginReplyLogic.RootAdminDenied("run wcs_status"));
        Assert.Equal("Only Root Admins (@css/root or admin_steam_ids) can check for updates.",
            PluginReplyLogic.RootAdminDenied("check for updates"));
        Assert.Equal("Only Root Admins (@css/root or admin_steam_ids) can sync default configs.",
            PluginReplyLogic.RootAdminDenied("sync default configs"));
        Assert.Equal("Only WCS Admins (@wcs/admin) or the server console can run wcs_top.",
            PluginReplyLogic.WcsAdminDenied("wcs_top"));
        Assert.Equal("Only WCS Admins (@wcs/admin, @css/root or admin_steam_ids) can run wcs_dump_player.",
            PluginReplyLogic.WcsAdminDeniedWithRoot("wcs_dump_player"));
        Assert.Equal("Admin only.", PluginReplyLogic.AdminMenuDenied);
        Assert.Equal("[WCS2] WCS admin permission required.", PluginReplyLogic.WorkshopAdminDenied);
    }

    [Fact]
    public void NoticePlan_PlayerGetsChatAndConsoleReply_ConsoleGetsPrefixedLineAndLog()
    {
        var (playerLines, playerLog) = PluginReplyLogic.NoticePlan("hello", forPlayer: true, NoticeLog.Warning);
        Assert.Equal(NoticeLog.None, playerLog);
        Assert.Equal(
            [ReplyLine.Chat("hello"), ReplyLine.Reply("[WCS2] hello")],
            playerLines);

        var (consoleLines, consoleLog) = PluginReplyLogic.NoticePlan("hello", forPlayer: false, NoticeLog.Warning);
        Assert.Equal(NoticeLog.Warning, consoleLog);
        Assert.Equal([ReplyLine.Console("[WCS2] hello")], consoleLines);
    }

    [Theory]
    // Permission beats busy beats usage; usage never starts an install.
    [InlineData(false, true, false, PluginReplyLogic.UpdateInstallDecision.Denied)]
    [InlineData(false, false, true, PluginReplyLogic.UpdateInstallDecision.Denied)]
    [InlineData(true, true, false, PluginReplyLogic.UpdateInstallDecision.Busy)]
    [InlineData(true, true, true, PluginReplyLogic.UpdateInstallDecision.Busy)]
    [InlineData(true, false, false, PluginReplyLogic.UpdateInstallDecision.Usage)]
    [InlineData(true, false, true, PluginReplyLogic.UpdateInstallDecision.Start)]
    public void DecideUpdateInstall_GateOrder(
        bool allowed, bool updating, bool argsValid, PluginReplyLogic.UpdateInstallDecision expected)
        => Assert.Equal(expected, PluginReplyLogic.DecideUpdateInstall(allowed, updating, argsValid));

    [Fact]
    public void TelemetryReportLog_StartedIsInfo_FailedIsWarning()
    {
        Assert.Equal(NoticeLog.Info, PluginReplyLogic.TelemetryReportLog(started: true));
        Assert.Equal(NoticeLog.Warning, PluginReplyLogic.TelemetryReportLog(started: false));
    }

    [Fact]
    public void TraceTestAndStatusAndVersionWording()
    {
        Assert.Equal("[WCS2] wcs_tracetest needs a living T or CT player or bot.",
            PluginReplyLogic.FormatTraceTestMessage(false, 1, 2, 3, null));
        Assert.Equal("[WCS2] wcs_tracetest @ (10,-20,64): ok",
            PluginReplyLogic.FormatTraceTestMessage(true, 10.4f, -20.4f, 64f, "ok"));
        Assert.Equal("WCS2 v3.6.11: 40 races, 20 items, tracer=on, sessions=3/5 (details in console).",
            PluginReplyLogic.FormatStatusChatSummary("3.6.11", 40, 20, "on", 3, 5));
        Assert.Equal("Version 3.6.11", PluginReplyLogic.FormatVersionChat("3.6.11"));
        Assert.Equal("[WCS2] Version 3.6.11", PluginReplyLogic.FormatVersionConsole("3.6.11"));
    }

    [Fact]
    public void WorkshopAndReloadAndSpendAndGiftWording()
    {
        Assert.Equal("[WCS2] key: ok", PluginReplyLogic.FormatWorkshopCheck("key", "ok"));
        Assert.Equal("[WCS2] reloaded", PluginReplyLogic.FormatWorkshopReload("reloaded"));
        Assert.Equal("[WCS2] wcs_workshop [status|fix|reload CONFIRM]. Reload ends the round on de_dust2.",
            PluginReplyLogic.FormatWorkshopUsage("de_dust2"));
        Assert.Equal("Usage: wcs_reload [validate]", PluginReplyLogic.ReloadUsage);
        Assert.Equal("clean", PluginReplyLogic.FormatValidateChatSummary("clean", isClean: true));
        Assert.Equal("2 problems. Full list printed to your console.",
            PluginReplyLogic.FormatValidateChatSummary("2 problems.", isClean: false));
        Assert.Contains("Spent ", PluginReplyLogic.FormatSpendAllReply(5, "summary"));
        Assert.Contains("5 pts", PluginReplyLogic.FormatSpendAllReply(5, "summary"));
        Assert.Equal("No skill points could be spent.", PluginReplyLogic.FormatSpendAllReply(0, "  "));
        Assert.Equal("already maxed", PluginReplyLogic.FormatSpendAllReply(0, "already maxed"));
        Assert.Equal("Shop gifting is currently disabled on this server.", PluginReplyLogic.GiftDisabled);
        Assert.Equal("Usage: !gift (opens menu) or !gift <teammate> <item>", PluginReplyLogic.GiftUsage);
    }

    [Fact]
    public void RaceStatsUsage_ParseErrorWins_ExtraArgsAreUsage()
    {
        Assert.Equal("Usage: wcs_race_stats [csv|reset]", PluginReplyLogic.FormatRaceStatsUsage(""));
        Assert.Equal("bad mode", PluginReplyLogic.FormatRaceStatsUsage("bad mode"));
        Assert.True(PluginReplyLogic.IsRaceStatsUsage(argCount: 3, modeParsed: true));
        Assert.True(PluginReplyLogic.IsRaceStatsUsage(argCount: 2, modeParsed: false));
        Assert.False(PluginReplyLogic.IsRaceStatsUsage(argCount: 2, modeParsed: true));
        Assert.False(PluginReplyLogic.IsRaceStatsUsage(argCount: 1, modeParsed: true));
    }

    [Fact]
    public void RaceStatsOutput_CsvRaw_TablePrefixed_EmptyExplicit()
    {
        var csvPlayer = PluginReplyLogic.RaceStatsOutput(
            csv: true, forPlayer: true, rowCount: 2, lines: ["a,1", "b,2"]);
        Assert.Equal(
            [ReplyLine.Chat("[WCS2] Race stats CSV (2 race(s)) printed to your console."),
             ReplyLine.Console("a,1"), ReplyLine.Console("b,2")],
            csvPlayer);

        var csvConsole = PluginReplyLogic.RaceStatsOutput(
            csv: true, forPlayer: false, rowCount: 1, lines: ["a,1"]);
        Assert.Equal([ReplyLine.Console("a,1")], csvConsole);

        var tablePlayer = PluginReplyLogic.RaceStatsOutput(
            csv: false, forPlayer: true, rowCount: 1, lines: ["orc 1"]);
        Assert.Equal(
            [ReplyLine.Chat("[WCS2] Race stats (picks/kills/deaths/K-D), full table in console:"),
             ReplyLine.Console("[WCS2] orc 1")],
            tablePlayer);

        var emptyPlayer = PluginReplyLogic.RaceStatsOutput(
            csv: false, forPlayer: true, rowCount: 0, lines: []);
        Assert.Equal(ReplyLine.Chat("No race stats recorded yet."), emptyPlayer[^1]);

        var emptyConsole = PluginReplyLogic.RaceStatsOutput(
            csv: false, forPlayer: false, rowCount: 0, lines: []);
        Assert.Equal(
            [ReplyLine.Console("[WCS2] Race stats (picks/kills/deaths/K-D):"),
             ReplyLine.Console("[WCS2] No race stats recorded yet.")],
            emptyConsole);
    }

    [Fact]
    public void AdminLogOutput_EmptyAndFilled_PerSurface()
    {
        Assert.Equal("No admin audit log entries recorded yet.",
            PluginReplyLogic.AdminLogEmptyMessage(hasActionFilter: false));
        Assert.Equal("No entries for this action. Check the action name with wcs_admin_log.",
            PluginReplyLogic.AdminLogEmptyMessage(hasActionFilter: true));

        Assert.Equal([ReplyLine.Chat("empty")],
            PluginReplyLogic.AdminLogOutput(forPlayer: true, "empty", []));
        Assert.Equal([ReplyLine.Console("[WCS2] empty")],
            PluginReplyLogic.AdminLogOutput(forPlayer: false, "empty", []));

        Assert.Equal(
            [ReplyLine.Chat("[WCS2] Showing last 2 admin log entry(s) in your console."),
             ReplyLine.Console("[WCS2] one"), ReplyLine.Console("[WCS2] two")],
            PluginReplyLogic.AdminLogOutput(forPlayer: true, "empty", ["one", "two"]));
        Assert.Equal(
            [ReplyLine.Console("[WCS2] Last 1 admin audit log entry(s):"),
             ReplyLine.Console("[WCS2] one")],
            PluginReplyLogic.AdminLogOutput(forPlayer: false, "empty", ["one"]));
    }

    [Fact]
    public void TopAndListOutput()
    {
        Assert.Equal(
            [ReplyLine.Console("1. a"), ReplyLine.Chat("[WCS2] Leaderboard printed to your console.")],
            PluginReplyLogic.TopOutput(forPlayer: true, ["1. a"]));
        Assert.Equal([ReplyLine.Console("1. a")],
            PluginReplyLogic.TopOutput(forPlayer: false, ["1. a"]));
        Assert.Equal("Listed 40 active and 3 disabled race(s) in your console.",
            PluginReplyLogic.FormatListedRaces(40, 3));
        Assert.Equal("Listed 20 loaded shop item(s) in your console.",
            PluginReplyLogic.FormatListedItems(20));
    }

    [Fact]
    public void ExportLines_FramingAndCrStripping()
    {
        var lines = PluginReplyLogic.ExportLines("wcs_export_player", "123", "{\r\n  \"a\": 1\r\n}");
        Assert.Equal(
            ["[WCS2] BEGIN wcs_export_player 123", "{", "  \"a\": 1", "}",
             "[WCS2] END wcs_export_player 123"],
            lines);
        // Empty JSON still frames (one empty line between markers).
        Assert.Equal(
            ["[WCS2] BEGIN wcs_dump_player 9", "", "[WCS2] END wcs_dump_player 9"],
            PluginReplyLogic.ExportLines("wcs_dump_player", "9", ""));
    }

    [Fact]
    public void ExportAndPlayerInfoWording()
    {
        Assert.Equal("Usage: wcs_export_player <steamid64>", PluginReplyLogic.ExportPlayerUsage);
        Assert.Equal("Usage: wcs_export_race <race_key> (see wcs_list_races)", PluginReplyLogic.ExportRaceUsage);
        Assert.StartsWith("Usage: wcs_dump_player", PluginReplyLogic.DumpPlayerUsage);
        Assert.Equal("Usage: wcs_playerinfo <name|steamid64>", PluginReplyLogic.PlayerInfoUsage);
        Assert.Equal("[WCS2] No player record found for SteamID64 42.",
            PluginReplyLogic.FormatNoPlayerRecord(42));
        Assert.Equal("No player record found for SteamID64 42.",
            PluginReplyLogic.FormatNoPlayerRecordPlain(42));
        Assert.Equal("No WCS session loaded for Bob (42).", PluginReplyLogic.FormatNoSession("Bob", 42));
        Assert.Equal("No loaded race matches 'x'. Run wcs_list_races to see race keys.",
            PluginReplyLogic.FormatUnknownRaceQuery("x"));
        Assert.Contains("exceeds the 100-char console cap; not printed. Open races/orc.json",
            PluginReplyLogic.FormatRaceExportCap("orc", 5000, 100));
        Assert.Equal("Dump for Bob is 5000 chars and exceeds the 100-char console cap; not printed.",
            PluginReplyLogic.FormatDumpCap("Bob", 5000, 100));
        Assert.Equal("Export for 42 written to your console.", PluginReplyLogic.FormatExportWritten(42));
        Assert.Equal("Export for race 'orc' written to your console.",
            PluginReplyLogic.FormatRaceExportWritten("orc"));
        Assert.Equal("Dump for Bob written to your console.", PluginReplyLogic.FormatDumpWritten("Bob"));
    }

    [Fact]
    public void OfflinePrestige_CurrentRaceCaseInsensitive_TotalCapped()
    {
        var races = new List<(string, int, int)>
        {
            ("orc", 2, 1),
            ("human", 5, 0),
        };
        Assert.Equal((3, 8), PluginReplyLogic.OfflinePrestige("ORC", races));
        Assert.Equal((0, 8), PluginReplyLogic.OfflinePrestige("missing", races));
        Assert.Equal((0, 0), PluginReplyLogic.OfflinePrestige("orc", []));

        var huge = new List<(string, int, int)> { ("orc", int.MaxValue, int.MaxValue) };
        Assert.Equal((int.MaxValue, int.MaxValue), PluginReplyLogic.OfflinePrestige("orc", huge));
    }

    [Fact]
    public void ForgetAndAdminWording()
    {
        Assert.Equal("[WCS2] Failed to inspect stored data for 42: boom",
            PluginReplyLogic.FormatForgetPreviewFailed(42, "boom"));
        Assert.Equal("[WCS2] Failed to delete stored data for 42: boom",
            PluginReplyLogic.FormatForgetDeleteFailed(42, "boom"));
        Assert.Equal("Deleted stored data (online=True): players=1, races=2, skills=3",
            PluginReplyLogic.FormatForgetAuditDetails(true, 1, 2, 3));
        Assert.Equal("Bob's WCS data is not loaded yet; try again in a moment.",
            PluginReplyLogic.FormatTargetNotLoaded("Bob"));
        Assert.Equal("Unknown or disabled race key 'x'.", PluginReplyLogic.FormatUnknownRaceKey("x"));
        Assert.Equal("Failed to set Bob's race to Orc: nope",
            PluginReplyLogic.FormatSetRaceFailed("Bob", "Orc", "nope"));
        Assert.Equal("Failed to set Bob's level (unknown active race?).",
            PluginReplyLogic.FormatSetLevelFailed("Bob"));
        Assert.Equal("No active race progress found.", PluginReplyLogic.NoActiveRaceProgress);
        Assert.Equal("An admin changed your race: done", PluginReplyLogic.FormatSetRaceTargetNotice("done"));
    }

    [Fact]
    public void AdminAuditDetails_ExactWording()
    {
        Assert.Equal("+5 bank levels to Bob (now 9) via wcs_give_bank",
            PluginReplyLogic.AuditGiveBank(5, "Bob", 9, "wcs_give_bank"));
        Assert.Equal("+50 XP to Bob via wcs_give_xp (requested +100 XP)",
            PluginReplyLogic.AuditGiveXp(50, "Bob", "wcs_give_xp", 100));
        Assert.Equal("Bob -> orc via wcs_set_race", PluginReplyLogic.AuditSetRace("Bob", "orc"));
        Assert.Equal("reset skills for Bob via wcs_reset_skills", PluginReplyLogic.AuditResetSkills("Bob"));
        Assert.Equal("Bob Orc level 10 -> 5 (clamped from 3), 2 skill point(s) removed via wcs_set_level",
            PluginReplyLogic.AuditSetLevel("Bob", "Orc", 10, 5, " (clamped from 3)", ", 2 skill point(s) removed"));
        Assert.Equal("Bob orc granted prestige 1 -> 3", PluginReplyLogic.AuditGivePrestige("Bob", "orc", 1, 3));
        Assert.Equal("Bob bank 4 -> 9 via wcs_set_bank", PluginReplyLogic.AuditSetBank("Bob", 4, 9));
        Assert.Equal("wcs_db_backup keep=7", PluginReplyLogic.AuditDbBackup(7));
        Assert.Equal("wcs_race_stats reset", PluginReplyLogic.AuditRaceStatsReset);
        Assert.Equal("wcs_reload", PluginReplyLogic.AuditReload);
    }

    [Fact]
    public void XpOutcomePlans_BroadcastVsReplyPerCaller()
    {
        var status = PluginReplyLogic.XpStatusPlan("1x");
        Assert.True(status.ReplyToCaller);
        Assert.False(status.Broadcast);
        Assert.False(status.Audit);
        Assert.False(status.LogInfo);

        // Reset while active: broadcast + audit; player caller gets no extra
        // chat reply, console caller still gets the plain console line.
        var resetPlayer = PluginReplyLogic.XpResetPlan(wasActive: true, callerIsConsole: false, "[WCS]");
        Assert.True(resetPlayer.Broadcast);
        Assert.True(resetPlayer.Audit);
        Assert.Equal("reset to 1x", resetPlayer.AuditDetails);
        Assert.False(resetPlayer.ReplyToCaller);
        Assert.True(resetPlayer.LogInfo);

        var resetConsole = PluginReplyLogic.XpResetPlan(wasActive: true, callerIsConsole: true, "[WCS]");
        Assert.True(resetConsole.ReplyToCaller);

        // Reset while inactive: plain reply, no broadcast/audit.
        var inactive = PluginReplyLogic.XpResetPlan(wasActive: false, callerIsConsole: false, "[WCS]");
        Assert.False(inactive.Broadcast);
        Assert.False(inactive.Audit);
        Assert.True(inactive.ReplyToCaller);
        Assert.Equal("XP multiplier is already 1x.", inactive.Message);

        var set = PluginReplyLogic.XpSetPlan(2f, 30, callerIsConsole: false, "[WCS]");
        Assert.True(set.Broadcast);
        Assert.True(set.Audit);
        Assert.False(set.ReplyToCaller);
        Assert.Contains("XP event active:", set.Message);
        Assert.True(PluginReplyLogic.XpSetPlan(2f, 0, callerIsConsole: true, "[WCS]").ReplyToCaller);
    }

    [Fact]
    public void SyncOutcomes_ReloadOnlyOnSuccess_WarningsOnFailure()
    {
        Assert.Equal(["No pending changes. Use 'wcs_sync_defaults reviewed' for reviewed differences."],
            PluginReplyLogic.SyncListReplies(0, "header", [], "footer"));
        Assert.Equal(["header", "a", "b", "footer"],
            PluginReplyLogic.SyncListReplies(2, "header", ["a", "b"], "footer"));

        var patchFail = PluginReplyLogic.SyncPatchOutcome(false, "failed", 0, "ok");
        Assert.False(patchFail.ReloadFirst);
        Assert.True(patchFail.IsWarning);
        Assert.Equal("failed", patchFail.Message);

        var patchNoKeys = PluginReplyLogic.SyncPatchOutcome(true, "failed", 0, "ok");
        Assert.False(patchNoKeys.ReloadFirst);
        Assert.False(patchNoKeys.IsWarning);
        Assert.Contains("All default keys are present.", patchNoKeys.Message);

        var patchOk = PluginReplyLogic.SyncPatchOutcome(true, "failed", 3, "ok");
        Assert.True(patchOk.ReloadFirst);
        Assert.Equal("ok", patchOk.Message);

        Assert.NotNull(PluginReplyLogic.SyncInstallAllPreCheck(0));
        Assert.Null(PluginReplyLogic.SyncInstallAllPreCheck(2));
        Assert.True(PluginReplyLogic.SyncInstallAllOutcome(0, "ok").IsWarning);
        Assert.False(PluginReplyLogic.SyncInstallAllOutcome(0, "ok").ReloadFirst);
        Assert.True(PluginReplyLogic.SyncInstallAllOutcome(4, "ok").ReloadFirst);
        Assert.True(PluginReplyLogic.SyncInstallOneOutcome(false, "no", "ok").IsWarning);
        Assert.True(PluginReplyLogic.SyncInstallOneOutcome(true, "no", "ok").ReloadFirst);
    }

    [Fact]
    public void HudStatusLines_OrderAndAdviceGate()
    {
        var lines = PluginReplyLogic.HudStatusLines(
            selectedRaceLine: "[WCS2] Orc: Bash (icon)",
            skillFxPrecached: true, riftPrecached: false,
            hudRaceCount: 40, skillCount: 200,
            panoramaReady: true, panoramaOpenCount: 1, panoramaClicks: 9,
            demoRequests: 2, demoFrames: 30, hudFailed: false,
            customModelsEnabled: true, modelsStatus: "ok", modelsDetail: "detail",
            modelsAdvice: "advice", skillHudReady: true, skillHudLayout: "v2");
        Assert.Equal("[WCS2] Orc: Bash (icon)", lines[0]);
        Assert.Equal("[WCS2] Skill effects precache requested=True", lines[1]);
        Assert.Equal("[WCS2] Human Rift precache requested=False", lines[2]);
        Assert.Equal("[WCS2] HUD races=40 skills=200", lines[3]);
        Assert.Equal("[WCS2] Skills ready=True open=1 clicks=9", lines[4]);
        Assert.Equal("[WCS2] Requests=2 frames=30 failed=False", lines[5]);
        Assert.Equal("[WCS2] Custom player models enabled=True ok", lines[6]);
        Assert.Equal("[WCS2] detail", lines[7]);
        Assert.Equal("[WCS2] advice", lines[8]);
        Assert.Equal("[WCS2] Skill HUD ready=True, layout=v2", lines[9]);

        var noAdvice = PluginReplyLogic.HudStatusLines(
            null, false, false, 0, 0, false, 0, 0, 0, 0, true,
            customModelsEnabled: false, "off", "detail", "advice", false, "v2");
        Assert.DoesNotContain("[WCS2] advice", noAdvice);
        Assert.Equal(8, noAdvice.Count);

        Assert.Equal("[WCS2] Orc: Bash (b), Charge (c)",
            PluginReplyLogic.FormatHudDemoLine("Orc", [("Bash", "b"), ("Charge", "c")]));
    }
}
