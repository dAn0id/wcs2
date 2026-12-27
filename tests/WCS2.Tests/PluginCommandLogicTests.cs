using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Console/chat command argument parsing: a typo must never silently become
/// a map reload, config reload or update install.
/// </summary>
public sealed class PluginCommandLogicTests
{
    [Theory]
    [InlineData(1, null, "")]
    [InlineData(1, "ignored", "")]
    [InlineData(2, " barbarian ", "barbarian")]
    [InlineData(2, "\"barbarian\"", "barbarian")]
    [InlineData(3, "'human alliance'", "human alliance")]
    [InlineData(2, null, "")]
    public void CleanQuery_TrimAndUnquote(int argCount, string? argString, string expected)
        => Assert.Equal(expected, PluginCommandLogic.CleanQuery(argCount, argString));

    [Theory]
    [InlineData(1, null, null, WorkshopCommandAction.Status)]
    [InlineData(2, "status", null, WorkshopCommandAction.Status)]
    [InlineData(2, "FIX", null, WorkshopCommandAction.Fix)]
    [InlineData(3, "reload", "CONFIRM", WorkshopCommandAction.Reload)]
    [InlineData(3, "RELOAD", "CONFIRM", WorkshopCommandAction.Reload)]
    [InlineData(2, "reload", null, WorkshopCommandAction.Usage)]       // missing CONFIRM
    [InlineData(3, "reload", "confirm", WorkshopCommandAction.Usage)]  // CONFIRM is case-sensitive
    [InlineData(3, "status", "extra", WorkshopCommandAction.Usage)]
    [InlineData(4, "reload", "CONFIRM", WorkshopCommandAction.Usage)]
    [InlineData(2, "bogus", null, WorkshopCommandAction.Usage)]
    public void ParseWorkshop(int argCount, string? arg1, string? arg2, WorkshopCommandAction expected)
        => Assert.Equal(expected, PluginCommandLogic.ParseWorkshop(argCount, arg1, arg2));

    [Theory]
    [InlineData(1, null, ReloadCommandAction.Reload)]
    [InlineData(2, "validate", ReloadCommandAction.Validate)]
    [InlineData(2, " VALIDATE ", ReloadCommandAction.Validate)]
    [InlineData(3, "validate", ReloadCommandAction.Validate)] // extra args ignored (historical)
    [InlineData(2, "valid", ReloadCommandAction.Usage)]
    [InlineData(2, "", ReloadCommandAction.Usage)]
    public void ParseReload(int argCount, string? arg1, ReloadCommandAction expected)
        => Assert.Equal(expected, PluginCommandLogic.ParseReload(argCount, arg1));

    [Theory]
    [InlineData(1, null, true)]
    [InlineData(2, "stable", true)]
    [InlineData(2, "STABLE", true)]
    [InlineData(2, "beta", false)]
    [InlineData(2, " stable", false)] // untrimmed, historical
    [InlineData(3, "stable", false)]
    public void IsValidUpdateInstallArgs(int argCount, string? arg1, bool expected)
        => Assert.Equal(expected, PluginCommandLogic.IsValidUpdateInstallArgs(argCount, arg1));

    [Theory]
    [InlineData(2, "all", true)]
    [InlineData(2, " ALL ", true)]
    [InlineData(1, null, false)]
    [InlineData(2, "alloy", false)]
    public void IsSpendAll(int argCount, string? arg1, bool expected)
        => Assert.Equal(expected, PluginCommandLogic.IsSpendAll(argCount, arg1));

    [Fact]
    public void SkillPreviewKey_ExplicitArgWinsOverCurrentRace()
    {
        Assert.Equal("barbarian", PluginCommandLogic.SkillPreviewKey(2, "barbarian", "human_alliance"));
        Assert.Equal("human_alliance", PluginCommandLogic.SkillPreviewKey(1, null, "human_alliance"));
        Assert.Null(PluginCommandLogic.SkillPreviewKey(1, null, null));
    }

    [Theory]
    [InlineData("2", true, 2f)]
    [InlineData("0.25", true, 0.25f)]
    [InlineData("5", true, 5f)]
    [InlineData("1,5", true, 1.5f)] // comma decimal separator
    [InlineData("0.24", false, 0f)]
    [InlineData("5.01", false, 0f)]
    [InlineData("-1", false, 0f)]   // sign not allowed
    [InlineData("1e2", false, 0f)]  // exponent not allowed
    [InlineData("abc", false, 0f)]
    [InlineData("", false, 0f)]
    public void TryParseVortexSeconds(string raw, bool expectedOk, float expected)
    {
        bool ok = PluginCommandLogic.TryParseVortexSeconds(raw, out float seconds);
        Assert.Equal(expectedOk, ok);
        if (ok) Assert.Equal(expected, seconds);
    }

    [Fact]
    public void FormatTopRaceError_UnknownAndAmbiguous()
    {
        Assert.Equal("[WCS2] Unknown race 'xyz'. Use wcs_list_races for exact keys.",
            PluginCommandLogic.FormatTopRaceError("xyz", []));
        Assert.Equal(
            "[WCS2] Ambiguous race 'mage' matches 3 races: Archmage, Battle Mage, Frost Mage. Use wcs_list_races for exact keys.",
            PluginCommandLogic.FormatTopRaceError("mage", ["Archmage", "Battle Mage", "Frost Mage"]));
        // Name list capped at five, count stays exact.
        string capped = PluginCommandLogic.FormatTopRaceError("a",
            ["A1", "A2", "A3", "A4", "A5", "A6", "A7"]);
        Assert.Contains("matches 7 races: A1, A2, A3, A4, A5.", capped);
        Assert.DoesNotContain("A6", capped);
    }

    [Fact]
    public void ShouldNotifyAdminTarget_ConsoleAlwaysSelfNever()
    {
        Assert.True(PluginCommandLogic.ShouldNotifyAdminTarget(null, 3));
        Assert.True(PluginCommandLogic.ShouldNotifyAdminTarget(1, 3));
        Assert.False(PluginCommandLogic.ShouldNotifyAdminTarget(3, 3));
    }

    [Fact]
    public void BuildAuditRecord_ConsoleAndPlayerCallers()
    {
        var console = PluginCommandLogic.BuildAuditRecord(null, null, "reload", 0UL, "wcs_reload", 42);
        Assert.Equal(0UL, console.AdminSteamId);
        Assert.Equal("CONSOLE", console.AdminName);
        Assert.Equal("reload", console.Action);
        Assert.Equal(42, console.TimestampUtc);

        var player = PluginCommandLogic.BuildAuditRecord(123UL, "Admin", "give_xp", 456UL, "+10 XP", 43);
        Assert.Equal(123UL, player.AdminSteamId);
        Assert.Equal("Admin", player.AdminName);
        Assert.Equal(456UL, player.TargetSteamId);
        Assert.Equal("+10 XP", player.Details);

        var unnamed = PluginCommandLogic.BuildAuditRecord(123UL, null, "set_bank", 456UL, "bank 0 -> 1", 44);
        Assert.Equal(string.Empty, unnamed.AdminName);
    }

    [Fact]
    public void FormatReloadSummary_ExactWording()
    {
        Assert.Equal(
            "Reloaded WCS: 21 races, 34 items (log_level=info, use_native_trace=True, gamedata_mode=auto, tracer_available=False).",
            PluginCommandLogic.FormatReloadSummary(21, 34, "info", true, "auto", false));
    }

    [Theory]
    [InlineData(false, "", null, GiftCommandAction.Disabled)]
    [InlineData(false, "Bob boots", true, GiftCommandAction.Disabled)]
    [InlineData(true, "", false, GiftCommandAction.OpenMenu)]
    [InlineData(true, "Bob", false, GiftCommandAction.Usage)]
    [InlineData(true, "Bob boots", true, GiftCommandAction.Shortcut)]
    public void ClassifyGift(bool enabled, string raw, bool? splitOk, GiftCommandAction expected)
        => Assert.Equal(expected, PluginCommandLogic.ClassifyGift(enabled, raw, splitOk));

    [Fact]
    public void XpMultiplierMessages_ExactWording()
    {
        Assert.Equal("XP event ended — XP multiplier reset to 1x.",
            PluginCommandLogic.FormatXpResetMessage(true));
        Assert.Equal("XP multiplier is already 1x.", PluginCommandLogic.FormatXpResetMessage(false));
        Assert.Contains("XP event ended", PluginCommandLogic.FormatXpResetChatAll("[WCS]"));
        Assert.Equal(" (until reset or server restart)", PluginCommandLogic.FormatXpDurationPart(0));
        Assert.Equal("XP event active: 2x XP (until reset or server restart)!",
            PluginCommandLogic.FormatXpSetMessage(2f, 0));
        Assert.StartsWith("XP event active: 1.5x XP for ",
            PluginCommandLogic.FormatXpSetMessage(1.5f, 30));
        Assert.Contains("XP event active:", PluginCommandLogic.FormatXpSetChatAll("[WCS]", 2f, 0));
        Assert.Equal("set 2x duration=30m", PluginCommandLogic.FormatXpSetAuditDetails(2f, 30));
    }

    [Fact]
    public void AdminOutcomeMessages_ExactWording()
    {
        Assert.Equal("Gave +3 bank levels to Alice (now 7).",
            PluginCommandLogic.FormatGiveBankReply(3, "Alice", 7));
        Assert.Contains("+3 bank levels", PluginCommandLogic.FormatGiveBankTargetNotice(3, 7));
        Assert.Equal("Set Alice's race to Barbarian (barbarian).",
            PluginCommandLogic.FormatSetRaceReply("Alice", "Barbarian", "barbarian"));
        Assert.Equal("Reset skills for Alice.", PluginCommandLogic.FormatResetSkillsReply("Alice"));
        Assert.Equal(" (clamped from 99)", PluginCommandLogic.FormatLevelClampNote(99, 40));
        Assert.Equal(string.Empty, PluginCommandLogic.FormatLevelClampNote(40, 40));
        Assert.Equal(", 5 skill point(s) removed", PluginCommandLogic.FormatLevelTrimNote(5));
        Assert.Equal(string.Empty, PluginCommandLogic.FormatLevelTrimNote(0));
        Assert.Equal("Set Alice's Barbarian level to 40 (was 10) (clamped from 99), 5 skill point(s) removed.",
            PluginCommandLogic.FormatSetLevelReply("Alice", "Barbarian", 40, 10,
                " (clamped from 99)", ", 5 skill point(s) removed"));
        Assert.Contains("An admin set your Barbarian level to",
            PluginCommandLogic.FormatSetLevelTargetNotice("Barbarian", 40, 10, ""));
        Assert.Equal("Set Alice's barbarian granted prestige to 2 (was 1, total ★3).",
            PluginCommandLogic.FormatGivePrestigeReply("Alice", "barbarian", 2, 1, 3));
        Assert.Equal("An admin set your barbarian granted prestige to 2 (was 1, total ★3).",
            PluginCommandLogic.FormatGivePrestigeTargetNotice("barbarian", 2, 1, 3));
        Assert.Equal("Set Alice's bank to 5 (was 2).",
            PluginCommandLogic.FormatSetBankReply("Alice", 5, 2));
        Assert.Contains("An admin set your level bank to",
            PluginCommandLogic.FormatSetBankTargetNotice(5, 2));
    }

    [Fact]
    public void MaintenanceOutcomeMessages_ExactWording()
    {
        Assert.Equal("Race statistics reset (all picks/kills/deaths cleared).",
            PluginCommandLogic.FormatRaceStatsResetMessage(true));
        Assert.Equal("Race statistics reset could not be queued (repository shutting down).",
            PluginCommandLogic.FormatRaceStatsResetMessage(false));
        Assert.Equal("Database backup written: /tmp/b.db (4096 bytes, 2 old backup(s) pruned, keeping 5).",
            PluginCommandLogic.FormatDbBackupSuccess("/tmp/b.db", 4096, 2, 5));
        Assert.Equal("Database backup failed: disk full (see server log).",
            PluginCommandLogic.FormatDbBackupFailure("disk full"));
        Assert.Equal(
            "[WCS2] Preview for 76561198000000001 [ONLINE - live session will be unloaded]: players=1, races=2, skills=3 (total 6 rows). Run 'wcs_forget_player 76561198000000001 confirm' to permanently delete.",
            PluginCommandLogic.FormatForgetPreview(76561198000000001UL, true, 1, 2, 3, 6));
        Assert.DoesNotContain("ONLINE",
            PluginCommandLogic.FormatForgetPreview(76561198000000001UL, false, 1, 2, 3, 6));
        Assert.Equal(
            "[WCS2] Forgotten 76561198000000001: deleted players=1, races=2, skills=3 (online_unloaded=True).",
            PluginCommandLogic.FormatForgetDeleted(76561198000000001UL, 1, 2, 3, true));
    }
}
