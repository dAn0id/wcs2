using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Remaining WcsPlugin event/lifecycle decisions: objective awards,
/// disconnect identity, HUD draw mode, CheckTransmit buffers, damage
/// recording thresholds, precache list and chat lines. Boundary values
/// (0.5 damage, slot equality, FFA) are the failure modes under test.
/// </summary>
public sealed class PluginEventDecisionsTests
{
    [Theory]
    [InlineData(true,false,false)]
    [InlineData(true,false,true)]
    [InlineData(false,true,false)]
    [InlineData(true,true,true)]
    public void LiveHudStaysDuringMenus(bool panel, bool classic, bool preview)
    {
        (HudBarMode Mode,bool HideToasts) Frame(bool match, bool alive) =>
            PluginEventDecisions.DecideHudBar(match,preview,panel,classic,true,true,alive,true,true,true,liveMenus:true);
        Assert.Equal((HudBarMode.Live,true),Frame(false,true));
        Assert.Equal((HudBarMode.Hidden,true),Frame(true,true));
        Assert.Equal((HudBarMode.None,true),Frame(false,false));
    }

    [Theory]
    [InlineData(ObjectiveKind.BombPlanted, 50, 10, 50, "planting the bomb", true)]
    [InlineData(ObjectiveKind.BombPlanted, 0, 10, 0, "planting the bomb", true)]
    [InlineData(ObjectiveKind.BombPlanted, 50, 0, 50, "planting the bomb", false)]
    [InlineData(ObjectiveKind.BombDefused, 50, 10, 50, "defusing the bomb", true)]
    [InlineData(ObjectiveKind.BombExploded, 50, 10, 50, "bomb detonation", false)]
    [InlineData(ObjectiveKind.HostageRescued, 50, 10, 50, "rescuing a hostage", false)]
    [InlineData(ObjectiveKind.HostageRescued, -5, 10, 0, "rescuing a hostage", false)]
    public void DecideObjective(ObjectiveKind kind, int xp, int questXp,
        int expectedXp, string expectedReason, bool expectedQuest)
    {
        var award = PluginEventDecisions.DecideObjective(kind, xp, questXp);
        Assert.Equal(expectedXp, award.Xp);
        Assert.Equal(expectedReason, award.Reason);
        Assert.Equal(expectedQuest, award.RecordQuest);
    }

    [Fact]
    public void DeathQuestEvents_HumanVsHumanOnly()
    {
        Assert.Equal([DailyQuestEvent.HeadshotKill, DailyQuestEvent.KnifeKill],
            PluginEventDecisions.DeathQuestEvents(10, false, false, headshot: true, knifeKill: true));
        Assert.Equal([DailyQuestEvent.KnifeKill],
            PluginEventDecisions.DeathQuestEvents(10, false, false, headshot: false, knifeKill: true));
        Assert.Empty(PluginEventDecisions.DeathQuestEvents(0, false, false, true, true));
        Assert.Empty(PluginEventDecisions.DeathQuestEvents(10, attackerIsBot: true, false, true, true));
        Assert.Empty(PluginEventDecisions.DeathQuestEvents(10, false, victimIsBot: true, true, true));
        Assert.Empty(PluginEventDecisions.DeathQuestEvents(10, false, false, false, false));
    }

    [Fact]
    public void DisconnectSteamId_SlotAndEventRulesDiffer()
    {
        // Slot fallback: session wins, controller fills in only when unknown.
        Assert.Equal(111UL, PluginEventDecisions.ResolveSlotDisconnectSteamId(111, true, 222));
        Assert.Equal(222UL, PluginEventDecisions.ResolveSlotDisconnectSteamId(0, true, 222));
        Assert.Equal(0UL, PluginEventDecisions.ResolveSlotDisconnectSteamId(0, false, 222));
        // Event disconnect: a present session is authoritative even at 0.
        Assert.Equal(0UL, PluginEventDecisions.ResolveEventDisconnectSteamId(true, 0, 222));
        Assert.Equal(111UL, PluginEventDecisions.ResolveEventDisconnectSteamId(true, 111, 222));
        Assert.Equal(222UL, PluginEventDecisions.ResolveEventDisconnectSteamId(false, 0, 222));
        Assert.True(PluginEventDecisions.ShouldClearSteamIdState(1));
        Assert.False(PluginEventDecisions.ShouldClearSteamIdState(0));
    }

    [Fact]
    public void MatchesIdentity_HumanSteamChecked_BotKindChecked()
    {
        Assert.True(PluginEventDecisions.MatchesIdentity(1, true, true, false, false, 42, 42));
        Assert.False(PluginEventDecisions.MatchesIdentity(1, true, true, false, false, 43, 42)); // slot reused
        Assert.False(PluginEventDecisions.MatchesIdentity(1, true, false, false, false, 42, 42)); // disconnected
        Assert.False(PluginEventDecisions.MatchesIdentity(1, false, true, false, false, 42, 42));
        Assert.False(PluginEventDecisions.MatchesIdentity(-1, true, true, false, false, 42, 42));
        Assert.False(PluginEventDecisions.MatchesIdentity(1, true, true, true, false, 42, 42)); // bot replaced human
        Assert.True(PluginEventDecisions.MatchesIdentity(1, true, true, true, true, 0, 999)); // bots: no steam check
    }

    [Fact]
    public void PendingAttackerAndRootAdminNoticeGates()
    {
        Assert.True(PluginEventDecisions.MatchesPendingAttacker(true, false, false, 42, 42));
        Assert.False(PluginEventDecisions.MatchesPendingAttacker(true, false, false, 43, 42));
        Assert.True(PluginEventDecisions.MatchesPendingAttacker(true, true, true, 0, 42));
        Assert.False(PluginEventDecisions.MatchesPendingAttacker(false, false, false, 42, 42));
        Assert.False(PluginEventDecisions.MatchesPendingAttacker(true, true, false, 42, 42));

        Assert.True(PluginEventDecisions.ShouldArmRootAdminNotice(false, (int)CsTeam.Terrorist));
        Assert.True(PluginEventDecisions.ShouldArmRootAdminNotice(false, (int)CsTeam.CounterTerrorist));
        Assert.False(PluginEventDecisions.ShouldArmRootAdminNotice(false, (int)CsTeam.Spectator));
        Assert.False(PluginEventDecisions.ShouldArmRootAdminNotice(true, (int)CsTeam.Terrorist));
        Assert.True(PluginEventDecisions.ShouldNotifyRootAdmin(true, false, 42, 42));
        Assert.False(PluginEventDecisions.ShouldNotifyRootAdmin(true, false, 43, 42));
        Assert.False(PluginEventDecisions.ShouldNotifyRootAdmin(true, true, 42, 42));
    }

    [Fact]
    public void SpawnAndRoundGates()
    {
        Assert.True(PluginEventDecisions.ShouldMarkSpawnedBeforeDbLoad(false, false));
        Assert.False(PluginEventDecisions.ShouldMarkSpawnedBeforeDbLoad(false, true));
        Assert.False(PluginEventDecisions.ShouldMarkSpawnedBeforeDbLoad(true, false));
        Assert.True(PluginEventDecisions.ShouldRecordRacePick(false));
        Assert.False(PluginEventDecisions.ShouldRecordRacePick(true));
        Assert.True(PluginEventDecisions.ShouldRecordDiversity(false, true));
        Assert.False(PluginEventDecisions.ShouldRecordDiversity(false, false));
        Assert.True(PluginEventDecisions.ShouldJoinMultikillOnSpawn(false, false));
        Assert.False(PluginEventDecisions.ShouldJoinMultikillOnSpawn(false, true));
        Assert.True(PluginEventDecisions.ShouldJoinMultikillOnRoundStart(true, false, false, CsTeam.Terrorist));
        Assert.False(PluginEventDecisions.ShouldJoinMultikillOnRoundStart(true, false, false, CsTeam.Spectator));
        Assert.True(PluginEventDecisions.ShouldResetHudOnConnect(true, false));
        Assert.False(PluginEventDecisions.ShouldResetHudOnConnect(true, true));
        Assert.True(PluginEventDecisions.IsComebackAwardActive(true, 10));
        Assert.False(PluginEventDecisions.IsComebackAwardActive(true, 0));
        Assert.False(PluginEventDecisions.IsComebackAwardActive(false, 10));
        Assert.Equal("comeback bonus (3L streak)", PluginEventDecisions.FormatComebackReason(3));
        Assert.Equal("Bob: Double Kill!", PluginEventDecisions.FormatMultikillAnnounce("Bob", "Double Kill"));
        Assert.Contains("Playing ", PluginEventDecisions.FormatSpawnText("Orc", 5));
        Assert.Contains("(Lvl 5)", PluginEventDecisions.FormatSpawnText("Orc", 5));
    }

    [Fact]
    public void AutoBuyRecheck_AllConditionsRevalidated()
    {
        Assert.True(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, true, CsTeam.Terrorist, true, true, true, 2));
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            true, true, true, true, CsTeam.Terrorist, true, true, true, 2)); // unloaded
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, false, true, true, CsTeam.Terrorist, true, true, true, 2)); // round changed
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, false, true, CsTeam.Terrorist, true, true, true, 2)); // slot reused
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, false, CsTeam.Terrorist, true, true, true, 2)); // died
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, true, CsTeam.Spectator, true, true, true, 2));
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, true, CsTeam.Terrorist, false, true, true, 2)); // no session
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, true, CsTeam.Terrorist, true, true, false, 2)); // opt-out
        Assert.False(PluginEventDecisions.ShouldAutoBuyRecheck(
            false, true, true, true, CsTeam.Terrorist, true, true, true, 0)); // nothing bought
    }

    [Fact]
    public void PredictionHint_DelayedPastRecapOnly()
    {
        Assert.Equal((false, false, 0f),
            PluginEventDecisions.DecidePredictionHint(0, false, true, 7));
        Assert.Equal((false, false, 0f),
            PluginEventDecisions.DecidePredictionHint(10, victimIsBot: true, true, 7));
        Assert.Equal((true, false, 0f),
            PluginEventDecisions.DecidePredictionHint(10, false, waitForRecap: false, 7));
        Assert.Equal((true, true, 7.5f),
            PluginEventDecisions.DecidePredictionHint(10, false, waitForRecap: true, 7));
        Assert.True(PluginEventDecisions.ShouldWaitForRecap(true, true));
        Assert.False(PluginEventDecisions.ShouldWaitForRecap(true, false));
        Assert.False(PluginEventDecisions.ShouldWaitForRecap(false, true));
    }

    [Fact]
    public void PlanQuestToast_SplitOrFallback()
    {
        var (useToast, title, body) = PluginEventDecisions.PlanQuestToast("DAILY QUEST\nKill 5");
        Assert.True(useToast);
        Assert.Equal("Daily Quest", title);
        Assert.Equal("Kill 5", body);
        // Extra newlines stay in the body (split into two only).
        var multi = PluginEventDecisions.PlanQuestToast("DAILY QUEST\nline1\nline2");
        Assert.Equal("line1\nline2", multi.Body);
        Assert.False(PluginEventDecisions.PlanQuestToast("no newline").UseToast);
    }

    [Fact]
    public void ItemEquipAndPickupGates()
    {
        Assert.Equal("weapon_ak47", PluginEventDecisions.EquippedWeaponName("weapon_ak47", "weapon_knife"));
        Assert.Equal("weapon_knife", PluginEventDecisions.EquippedWeaponName("", "weapon_knife"));
        Assert.Equal("weapon_knife", PluginEventDecisions.EquippedWeaponName(null, "weapon_knife"));
        Assert.Equal("", PluginEventDecisions.EquippedWeaponName(null, null));
        Assert.True(PluginEventDecisions.ShouldForceKnifeSlot(true, equippedIsKnife: false));
        Assert.False(PluginEventDecisions.ShouldForceKnifeSlot(true, equippedIsKnife: true));
        Assert.False(PluginEventDecisions.ShouldForceKnifeSlot(false, equippedIsKnife: false));
        Assert.True(PluginEventDecisions.ShouldForceKnifeSlotRecheck(true, false, true, true));
        Assert.False(PluginEventDecisions.ShouldForceKnifeSlotRecheck(true, true, true, true));
        Assert.False(PluginEventDecisions.ShouldForceKnifeSlotRecheck(true, false, true, false));
        Assert.True(PluginEventDecisions.ShouldSnapshotWeaponsOnPickup(true, true));
        Assert.False(PluginEventDecisions.ShouldSnapshotWeaponsOnPickup(false, true));
    }

    [Fact]
    public void DamagePipelineLeftovers()
    {
        Assert.Equal(AttackerEntityKind.Pawn,
            PluginEventDecisions.ClassifyAttackerEntity(true, false, "player"));
        Assert.Equal(AttackerEntityKind.Controller,
            PluginEventDecisions.ClassifyAttackerEntity(false, true, "cs_player_controller"));
        Assert.Equal(AttackerEntityKind.PlayerDesigner,
            PluginEventDecisions.ClassifyAttackerEntity(false, false, "player"));
        Assert.Equal(AttackerEntityKind.ControllerDesigner,
            PluginEventDecisions.ClassifyAttackerEntity(false, false, "cs_player_controller"));
        Assert.Equal(AttackerEntityKind.Unknown,
            PluginEventDecisions.ClassifyAttackerEntity(false, false, "worldspawn"));
        Assert.Equal(AttackerEntityKind.Unknown,
            PluginEventDecisions.ClassifyAttackerEntity(false, false, null));

        Assert.Equal("a", PluginEventDecisions.WeaponNameFallback("a", "b", "c"));
        Assert.Equal("", PluginEventDecisions.WeaponNameFallback("", "b", "c")); // empty ability wins (?? chain)
        Assert.Equal("b", PluginEventDecisions.WeaponNameFallback(null, "b", "c"));
        Assert.Equal("c", PluginEventDecisions.WeaponNameFallback(null, null, "c"));
        Assert.Equal("", PluginEventDecisions.WeaponNameFallback(null, null, null));

        Assert.True(PluginEventDecisions.IsWeaponDesignerName("weapon_ak47"));
        Assert.True(PluginEventDecisions.IsWeaponDesignerName("WEAPON_AK47"));
        Assert.False(PluginEventDecisions.IsWeaponDesignerName("molotov_projectile"));
        Assert.False(PluginEventDecisions.IsWeaponDesignerName(null));

        Assert.Equal(ArmorRatioSource.AbilityWeapon,
            PluginEventDecisions.DecideArmorRatioSource(true, true, "weapon_awp", true));
        Assert.Equal(ArmorRatioSource.ActiveWeapon,
            PluginEventDecisions.DecideArmorRatioSource(true, false, "weapon_awp", true));
        Assert.Equal(ArmorRatioSource.ActiveWeapon,
            PluginEventDecisions.DecideArmorRatioSource(true, true, "inferno", true));
        Assert.Equal(ArmorRatioSource.None,
            PluginEventDecisions.DecideArmorRatioSource(false, false, null, false));

        Assert.True(PluginEventDecisions.ShouldRecordTotalDamage(true, 1, 2, 0.6f));
        Assert.False(PluginEventDecisions.ShouldRecordTotalDamage(true, 1, 2, 0.5f)); // threshold exclusive
        Assert.False(PluginEventDecisions.ShouldRecordTotalDamage(true, 1, 1, 10f)); // self
        Assert.False(PluginEventDecisions.ShouldRecordTotalDamage(false, 1, 2, 10f));
        Assert.True(PluginEventDecisions.ShouldRecordWcsDamage(0.6f, true));
        Assert.False(PluginEventDecisions.ShouldRecordWcsDamage(0.5f, true));
        Assert.Equal("Orc Bonus", PluginEventDecisions.WcsDamageSourceLabel("Orc"));
        Assert.Equal("WCS Bonus", PluginEventDecisions.WcsDamageSourceLabel("  "));
        Assert.Equal("WCS Bonus", PluginEventDecisions.WcsDamageSourceLabel(null));
        Assert.Contains("Helm of Excellence", PluginEventDecisions.HelmBlockedLine);
        Assert.Contains("blocked a headshot!", PluginEventDecisions.HelmBlockedLine);
        Assert.Contains("Spirit Walk", PluginEventDecisions.SpiritWalkEndedLine);
    }

    [Fact]
    public void KillRecapSnapshot()
    {
        Assert.Equal(42, PluginEventDecisions.KillRecapAttackerHp(true, true, 42));
        Assert.Equal(0, PluginEventDecisions.KillRecapAttackerHp(true, true, -5));
        Assert.Equal(0, PluginEventDecisions.KillRecapAttackerHp(false, true, 42));
        Assert.Equal(0, PluginEventDecisions.KillRecapAttackerHp(true, false, 42));
        Assert.Equal("Orc", PluginEventDecisions.KillRecapRaceName("Orc", "orc"));
        Assert.Equal("orc", PluginEventDecisions.KillRecapRaceName(null, "orc"));
        Assert.Equal("Unknown", PluginEventDecisions.KillRecapRaceName(null, null));
    }

    [Fact]
    public void HudBarDecision_HiddenDemoLiveNone()
    {
        // Match panel hides everything.
        Assert.Equal((HudBarMode.Hidden, true), PluginEventDecisions.DecideHudBar(
            true, false, false, false, true, true, true, true, true, true));
        // Panorama menu open (not previewing) hides; while previewing it does not.
        Assert.Equal(HudBarMode.Hidden, PluginEventDecisions.DecideHudBar(
            false, false, true, false, false, false, true, true, true, true).Mode);
        Assert.Equal(HudBarMode.Live, PluginEventDecisions.DecideHudBar(
            false, true, true, false, false, false, true, true, true, true).Mode);
        // Classic menu always hides.
        Assert.Equal(HudBarMode.Hidden, PluginEventDecisions.DecideHudBar(
            false, true, false, true, false, false, true, true, true, true).Mode);
        // Demo wins over live, but not while Panorama-previewing.
        Assert.Equal(HudBarMode.Demo, PluginEventDecisions.DecideHudBar(
            false, false, false, false, true, true, true, true, true, true).Mode);
        Assert.Equal(HudBarMode.Live, PluginEventDecisions.DecideHudBar(
            false, true, false, false, true, true, true, true, true, true).Mode);
        // Demo race gone falls through to live.
        Assert.Equal(HudBarMode.Live, PluginEventDecisions.DecideHudBar(
            false, false, false, false, true, false, true, true, true, true).Mode);
        // Dead without preview: no bar. Dead with preview: live bar.
        Assert.Equal(HudBarMode.None, PluginEventDecisions.DecideHudBar(
            false, false, false, false, false, false, false, true, true, true).Mode);
        Assert.Equal(HudBarMode.Live, PluginEventDecisions.DecideHudBar(
            false, true, false, false, false, false, false, true, true, true).Mode);
        // Unloaded session / unknown race: no bar.
        Assert.Equal(HudBarMode.None, PluginEventDecisions.DecideHudBar(
            false, false, false, false, false, false, true, false, true, true).Mode);
        Assert.Equal(HudBarMode.None, PluginEventDecisions.DecideHudBar(
            false, false, false, false, false, false, true, true, false, true).Mode);
        // Toast hiding: previewing or off-Panorama.
        Assert.True(PluginEventDecisions.DecideHudBar(
            false, true, false, false, false, false, true, true, true, true).HideToasts);
        Assert.True(PluginEventDecisions.DecideHudBar(
            false, false, false, false, false, false, true, true, true, false).HideToasts);
        Assert.False(PluginEventDecisions.DecideHudBar(
            false, false, false, false, false, false, true, true, true, true).HideToasts);

        Assert.True(PluginEventDecisions.IsHudViewer(true, false, false, true));
        Assert.False(PluginEventDecisions.IsHudViewer(true, true, false, true));
        Assert.False(PluginEventDecisions.IsHudViewer(true, false, true, true));
        Assert.False(PluginEventDecisions.IsHudViewer(true, false, false, false));
    }

    [Fact]
    public void SkillPreviewAndModelAndRewindGates()
    {
        Assert.Equal(SkillPreviewOutcome.HudUnavailable,
            PluginEventDecisions.DecideSkillPreview(true, true, 5));
        Assert.Equal(SkillPreviewOutcome.UnknownRace,
            PluginEventDecisions.DecideSkillPreview(false, false, 5));
        Assert.Equal(SkillPreviewOutcome.UnknownRace,
            PluginEventDecisions.DecideSkillPreview(false, true, 0));
        Assert.Equal(SkillPreviewOutcome.Start,
            PluginEventDecisions.DecideSkillPreview(false, true, 1));
        Assert.Equal("[WCS2] Orc HUD preview started (15s).",
            PluginEventDecisions.FormatPreviewStarted("Orc"));

        Assert.True(PluginEventDecisions.ShouldRefreshModel(true, true, false, true, false, true));
        Assert.True(PluginEventDecisions.ShouldRefreshModel(true, true, false, true, true, false)); // bot unloaded ok
        Assert.False(PluginEventDecisions.ShouldRefreshModel(true, true, false, true, false, false));
        Assert.False(PluginEventDecisions.ShouldRefreshModel(true, false, false, true, false, true));
        Assert.False(PluginEventDecisions.ShouldRefreshModel(true, true, true, true, false, true));
        Assert.False(PluginEventDecisions.ShouldRefreshModel(true, true, false, false, false, true));

        Assert.True(PluginEventDecisions.NeedsRewindTracking(true, false, []));
        Assert.True(PluginEventDecisions.NeedsRewindTracking(false, true, [(1, true)]));
        Assert.False(PluginEventDecisions.NeedsRewindTracking(false, true, [(0, true)])); // not owned
        Assert.False(PluginEventDecisions.NeedsRewindTracking(false, true, [(1, false)]));
        Assert.False(PluginEventDecisions.NeedsRewindTracking(false, false, [(1, true)]));
    }

    [Fact]
    public void PrecacheResources_BlankModelsSkipped_OrderFixed()
    {
        var all = PluginEventDecisions.BuildPrecacheResources(
            "barrel.vmdl", "t.vmdl", "ct.vmdl", "glow.vpcf");
        Assert.Equal(
            ["barrel.vmdl", "t.vmdl", "ct.vmdl",
             "models/chicken/chicken.vmdl", "models/weapons/w_muzzlefireshape.vmdl",
             "particles/inferno_fx/molotov_fire01.vpcf",
             "particles/survival_fx/gas_cannister_impact.vpcf", "glow.vpcf",
             "particles/explosions_fx/explosion_smokegrenade_distort.vpcf",
             "particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf"],
            all);
        var blanks = PluginEventDecisions.BuildPrecacheResources(" ", null, "", "glow.vpcf");
        Assert.Equal(7, blanks.Count);
        Assert.Equal("models/chicken/chicken.vmdl", blanks[0]);

        Assert.Equal(
            [(2f, false, false), (10f, true, true), (30f, false, true), (90f, false, true)],
            PluginEventDecisions.ModelCheckSchedule);
    }

    [Fact]
    public void HiddenEntryBuilder_ContiguousEntries_SkipsInvalid()
    {
        var entries = new List<(int, CsTeam, int, int)> { (99, CsTeam.None, 0, 1) };
        var indices = new List<int> { 12345 };
        var builder = new PluginEventDecisions.HiddenEntryBuilder(entries, indices);
        Assert.Empty(entries); // buffers cleared, not reallocated
        Assert.Empty(indices);

        Assert.True(builder.BeginPlayer(1, CsTeam.Terrorist, true, true, true, 100));
        builder.AddEntityIndex(101);
        builder.AddEntityIndex(102);
        builder.EndPlayer();
        Assert.False(builder.BeginPlayer(2, CsTeam.CounterTerrorist, true, false, true, 200)); // dead
        builder.AddEntityIndex(201); // ignored: no open entry
        builder.EndPlayer();
        Assert.True(builder.BeginPlayer(3, CsTeam.CounterTerrorist, true, true, true, 300));
        builder.EndPlayer();

        Assert.Equal([(1, CsTeam.Terrorist, 0, 3), (3, CsTeam.CounterTerrorist, 3, 1)], entries);
        Assert.Equal([100, 101, 102, 300], indices);
    }

    [Fact]
    public void CollectTransmitRemovals_EnemiesAndOwnDisguiseOnly()
    {
        var entries = new List<(int, CsTeam, int, int)>
        {
            (1, CsTeam.Terrorist, 0, 2),
            (2, CsTeam.CounterTerrorist, 2, 1),
        };
        var indices = new List<int> { 100, 101, 200 };
        var disguises = new List<(int, int)> { (5, 900), (6, 901) };
        var removals = new List<int> { -1 };

        // CT viewer (slot 5): hidden T removed, hidden CT teammate kept, own disguise removed.
        PluginEventDecisions.CollectTransmitRemovals(
            entries, indices, disguises, viewerSlot: 5, CsTeam.CounterTerrorist,
            ffaEnabled: false, removals);
        Assert.Equal([100, 101, 900], removals);

        // FFA: everyone else hidden, including the teammate.
        PluginEventDecisions.CollectTransmitRemovals(
            entries, indices, disguises, viewerSlot: 5, CsTeam.CounterTerrorist,
            ffaEnabled: true, removals);
        Assert.Equal([100, 101, 200, 900], removals);

        // The hidden player themselves never loses their own entities.
        PluginEventDecisions.CollectTransmitRemovals(
            entries, indices, disguises, viewerSlot: 1, CsTeam.Terrorist,
            ffaEnabled: true, removals);
        Assert.Equal([200], removals);
    }

    [Fact]
    public void DecideAcquire_GateOrder()
    {
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            false, false, false, false, false, null, false));
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            true, false, true, true, true, "weapon_awp", false));
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            true, true, true, false, true, "weapon_awp", false));
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            true, true, true, true, false, "weapon_awp", false));
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            true, true, true, true, true, "", false));
        Assert.Equal(AcquireDecision.Continue, PluginEventDecisions.DecideAcquire(
            true, true, true, true, true, "weapon_awp", true));
        Assert.Equal(AcquireDecision.Block, PluginEventDecisions.DecideAcquire(
            true, true, true, true, true, "weapon_awp", false));
    }

    [Fact]
    public void ProjectileGates()
    {
        Assert.True(PluginEventDecisions.IsSmokeProjectile("smokegrenade_projectile"));
        Assert.False(PluginEventDecisions.IsSmokeProjectile("SMOKEGRENADE_PROJECTILE")); // ordinal
        Assert.False(PluginEventDecisions.IsSmokeProjectile(null));
        Assert.True(PluginEventDecisions.IsDecoyProjectile("DECOY_PROJECTILE")); // ignore-case
        Assert.Equal("Decoy is too far to teleport (max 500 units).",
            PluginEventDecisions.FormatDecoyTooFar(500f));
        Assert.True(PluginEventDecisions.ShouldRemoveDecoy(true, true, "decoy_projectile"));
        Assert.False(PluginEventDecisions.ShouldRemoveDecoy(false, true, "decoy_projectile"));
        Assert.False(PluginEventDecisions.ShouldRemoveDecoy(true, true, "smokegrenade_projectile"));

        Assert.True(PluginEventDecisions.IsPoisonCloudExpired(false, 10f, 10f));
        Assert.False(PluginEventDecisions.IsPoisonCloudExpired(false, 9.9f, 10f));
        Assert.True(PluginEventDecisions.IsPoisonCloudExpired(true, 0f, 10f));
        Assert.Equal(0.65f, PluginEventDecisions.PoisonSlowDuration(0.5f), precision: 5);

        Assert.True(PluginEventDecisions.ShouldDamageFireballEnemy(
            CsTeam.CounterTerrorist, CsTeam.Terrorist, false));
        Assert.False(PluginEventDecisions.ShouldDamageFireballEnemy(
            CsTeam.Terrorist, CsTeam.Terrorist, false));
        Assert.True(PluginEventDecisions.ShouldDamageFireballEnemy(
            CsTeam.Terrorist, CsTeam.Terrorist, true));
        Assert.False(PluginEventDecisions.ShouldDamageFireballEnemy(
            CsTeam.Spectator, CsTeam.Terrorist, true));
        Assert.Equal(5f, PluginEventDecisions.Distance3D(
            new Vector3(3, 4, 0), Vector3.Zero), precision: 5);
    }

    [Fact]
    public void PrestigeChatAndFootstepGates()
    {
        Assert.True(PluginEventDecisions.IsPrestigeChatIndexValid(1, 64));
        Assert.True(PluginEventDecisions.IsPrestigeChatIndexValid(64, 64));
        Assert.False(PluginEventDecisions.IsPrestigeChatIndexValid(0, 64));
        Assert.False(PluginEventDecisions.IsPrestigeChatIndexValid(65, 64));

        Assert.True(PluginEventDecisions.ShouldRewritePrestigeName(true, false, true, true, 42, 42));
        Assert.False(PluginEventDecisions.ShouldRewritePrestigeName(true, true, true, true, 42, 42));
        Assert.False(PluginEventDecisions.ShouldRewritePrestigeName(true, false, true, false, 42, 42));
        Assert.False(PluginEventDecisions.ShouldRewritePrestigeName(true, false, true, true, 43, 42));

        Assert.True(PluginEventDecisions.IsSilentFootstepSource(10, true));
        Assert.False(PluginEventDecisions.IsSilentFootstepSource(0, true));
        Assert.False(PluginEventDecisions.IsSilentFootstepSource(10, false));
        Assert.True(PluginEventDecisions.ShouldDropFootstep(true, true, true));
        Assert.False(PluginEventDecisions.ShouldDropFootstep(false, true, true));
        Assert.False(PluginEventDecisions.ShouldDropFootstep(true, true, false));

        // Hash table integrity: known footstep hash present, no duplicates
        // possible in a set, size matches the extracted table.
        Assert.Contains(3109879199u, PluginEventDecisions.FootstepSoundEvents);
        Assert.Contains(3257325156u, PluginEventDecisions.FootstepSoundEvents);
        Assert.DoesNotContain(12345u, PluginEventDecisions.FootstepSoundEvents);
        Assert.Equal(107, PluginEventDecisions.FootstepSoundEvents.Count);
    }

    [Fact]
    public void ServerTagTimerReloadGates()
    {
        Assert.Equal(ServerTagLogKind.AddedAndRemoved, PluginEventDecisions.DecideServerTagLog(1, 1));
        Assert.Equal(ServerTagLogKind.Added, PluginEventDecisions.DecideServerTagLog(2, 0));
        Assert.Equal(ServerTagLogKind.Stripped, PluginEventDecisions.DecideServerTagLog(0, 2));
        Assert.Equal("sv_tags \"wcs,wcs2\"", PluginEventDecisions.FormatSvTagsCommand("wcs,wcs2"));
        Assert.True(PluginEventDecisions.ShouldRunRestedXpTimer(true, 60));
        Assert.False(PluginEventDecisions.ShouldRunRestedXpTimer(true, 0));
        Assert.False(PluginEventDecisions.ShouldRunRestedXpTimer(false, 60));
        Assert.True(PluginEventDecisions.ShouldAnnounceDashTeleport(true, false));
        Assert.False(PluginEventDecisions.ShouldAnnounceDashTeleport(true, true));
        Assert.False(PluginEventDecisions.ShouldAnnounceDashTeleport(false, false));
        Assert.Contains("Dash-Teleport", PluginEventDecisions.FormatDashTeleportAnnounce("[WCS]"));
        Assert.Contains("returned to", PluginEventDecisions.FormatXpExpiredChatAll("[WCS]"));
        Assert.Equal(40, PluginEventDecisions.MaxSkillPointsForRace(40, 30));
        Assert.Equal(30, PluginEventDecisions.MaxSkillPointsForRace(null, 30));
        Assert.Equal(32, PluginEventDecisions.MaxSkillPointsForRace(null, null));
        Assert.Equal("wcs2v-abc", PluginEventDecisions.ValidChallengeTagOrNull("wcs2v-abc", true));
        Assert.Null(PluginEventDecisions.ValidChallengeTagOrNull("bad tag!", false));
        Assert.True(PluginEventDecisions.ShouldWarnMissingSvTags(1));
        Assert.False(PluginEventDecisions.ShouldWarnMissingSvTags(0));
    }

    [Fact]
    public void SmallCommandRouting()
    {
        Assert.Null(PluginEventDecisions.NullIfEmptyQuery(""));
        Assert.Equal("orc", PluginEventDecisions.NullIfEmptyQuery("orc"));
        Assert.True(PluginEventDecisions.ShopOpensMenu(""));
        Assert.False(PluginEventDecisions.ShopOpensMenu("boots"));
        Assert.True(PluginEventDecisions.ShouldNotifyGiftRecipient(true, "gift!"));
        Assert.False(PluginEventDecisions.ShouldNotifyGiftRecipient(true, ""));
        Assert.False(PluginEventDecisions.ShouldNotifyGiftRecipient(true, null));
        Assert.False(PluginEventDecisions.ShouldNotifyGiftRecipient(false, "gift!"));
        Assert.True(PluginEventDecisions.ShouldTriggerBind(true, true));
        Assert.False(PluginEventDecisions.ShouldTriggerBind(true, false));
        Assert.True(PluginEventDecisions.IsValidHuman(true, false));
        Assert.False(PluginEventDecisions.IsValidHuman(true, true));
    }

    [Fact]
    public void InspectSpectatorMultikillGates()
    {
        Assert.True(PluginEventDecisions.IsInspectUltimateEligible(
            true, true, false, true, true, true, 42, 42));
        Assert.False(PluginEventDecisions.IsInspectUltimateEligible(
            true, true, false, false, true, true, 42, 42)); // opt-out
        Assert.False(PluginEventDecisions.IsInspectUltimateEligible(
            true, true, true, true, true, true, 42, 42)); // bot session
        Assert.False(PluginEventDecisions.IsInspectUltimateEligible(
            true, true, false, true, true, false, 42, 42)); // dead
        Assert.False(PluginEventDecisions.IsInspectUltimateEligible(
            true, true, false, true, true, true, 43, 42)); // slot reused

        Assert.True(PluginEventDecisions.IsValidSpectatorTarget(true, 5, 1, true));
        Assert.False(PluginEventDecisions.IsValidSpectatorTarget(true, 1, 1, true)); // self
        Assert.False(PluginEventDecisions.IsValidSpectatorTarget(true, 5, 1, false)); // dead target

        Assert.True(PluginEventDecisions.IsValidMultikillAttacker(true, false, false));
        Assert.False(PluginEventDecisions.IsValidMultikillAttacker(true, true, false));
        Assert.False(PluginEventDecisions.IsValidMultikillAttacker(true, false, true));
        Assert.True(PluginEventDecisions.IsMultikillEnemyKill(false, CsTeam.Terrorist, CsTeam.CounterTerrorist));
        Assert.False(PluginEventDecisions.IsMultikillEnemyKill(false, CsTeam.Terrorist, CsTeam.Terrorist));
        Assert.True(PluginEventDecisions.IsMultikillEnemyKill(true, CsTeam.Terrorist, CsTeam.Terrorist));
    }

    [Fact]
    public void RefundSkipsNativeReadsAfterFailedGuards()
    {
        var weapon = new object();
        object? Check(double roll, bool valid, bool excluded, int clip, float chance = 50f)
            => PluginEventDecisions.RefundTarget(chance, roll, weapon,
                w => chance > 0 && roll < 0.5 ? w : throw new InvalidOperationException(),
                _ => valid, _ => valid ? excluded : throw new InvalidOperationException(),
                _ => !excluded ? 30 : throw new InvalidOperationException(),
                _ => !excluded ? clip : throw new InvalidOperationException());

        Assert.Same(weapon, Check(0.4, true, false, 29));
        Assert.Null(Check(0.6, true, false, 29));
        Assert.Null(Check(0.4, true, true, 29));
        Assert.Null(Check(0.4, true, false, 30));
        Assert.Null(Check(0.4, false, false, 29));
        Assert.Null(Check(0.0, true, false, 29, 0f));
    }

    [Fact]
    public void StagingAndLethalSaveGates()
    {
        Assert.Equal(64f, PluginEventDecisions.FireballEyeHeight(null));
        Assert.Equal(64f, PluginEventDecisions.FireballEyeHeight(0f));
        Assert.Equal(72f, PluginEventDecisions.FireballEyeHeight(72f));
        Assert.True(PluginEventDecisions.ShouldOverrideFireballLaunch(800f, true));
        Assert.False(PluginEventDecisions.ShouldOverrideFireballLaunch(0f, true));
        Assert.False(PluginEventDecisions.ShouldOverrideFireballLaunch(800f, false));
        Assert.Equal(220f, PluginEventDecisions.PoisonShockwaveRadius(300f));
        Assert.Equal(150f, PluginEventDecisions.PoisonShockwaveRadius(150f));
        Assert.Equal(32f, PluginEventDecisions.PoisonCloudExpiresAt(10f, 22f));
        Assert.Equal(1f, PluginEventDecisions.FireballSplashRadius(0.5f));
        Assert.Equal(200f, PluginEventDecisions.FireballSplashRadius(200f));

        Assert.True(PluginEventDecisions.ShouldTryHeadshotBlock(true, 10f));
        Assert.False(PluginEventDecisions.ShouldTryHeadshotBlock(true, 0f));
        Assert.False(PluginEventDecisions.ShouldTryHeadshotBlock(false, 10f));
        Assert.True(PluginEventDecisions.ShouldRunLethalSave(true, 100f, 90f, 90));
        Assert.False(PluginEventDecisions.ShouldRunLethalSave(true, 100f, 89f, 90)); // armor saves
        Assert.False(PluginEventDecisions.ShouldRunLethalSave(true, 89f, 100f, 90));
        Assert.False(PluginEventDecisions.ShouldRunLethalSave(false, 100f, 100f, 90));

        Assert.Equal("Featured Race of the Week (+50% XP)",
            PluginEventDecisions.FeaturedRaceNote(true, "+50%"));
        Assert.Null(PluginEventDecisions.FeaturedRaceNote(false, "+50%"));
        Assert.Equal("<b>Killed by</b> Bob",
            PluginEventDecisions.KillRecapToastHtml("<b>KILLED BY</b> Bob"));
    }
}
