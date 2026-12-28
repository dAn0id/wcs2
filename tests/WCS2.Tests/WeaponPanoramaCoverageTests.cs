using System.Runtime.CompilerServices;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// Planning/routing logic extracted from the native weapon and Panorama menu
// paths: restriction rules, inventory strip/drop/clip plans, menu click
// routing and the render plan applied to the layout entity.
public sealed class WeaponPlanningTests
{
    private static readonly string?[] Inventory =
        { "weapon_ak47", "weapon_knife_karambit", "weapon_c4", null, "", "weapon_deagle", "weapon_hegrenade" };

    [Theory]
    [InlineData("weapon_ak47", true)]
    [InlineData("weapon_ssg08", true)]
    [InlineData("weapon_deagle", false)]
    [InlineData("weapon_knife", false)]
    [InlineData("weapon_bayonet", false)]
    [InlineData("item_kevlar", false)]
    [InlineData("weapon_hegrenade", false)]
    [InlineData("weapon_taser", false)]
    [InlineData("weapon_c4", false)]
    [InlineData("", false)]
    public void PrimaryClassification(string name, bool expected)
        => Assert.Equal(expected, WeaponService.IsPrimaryWeapon(name));

    [Theory]
    [InlineData("weapon_deagle", true)]
    [InlineData("weapon_usp_silencer", true)]
    [InlineData("weapon_ak47", false)]
    [InlineData("weapon_knife", false)]
    public void SecondaryClassification(string name, bool expected)
        => Assert.Equal(expected, WeaponService.IsSecondaryWeapon(name));

    [Theory]
    [InlineData("weapon_knife_karambit", "weapon_knife")]
    [InlineData("weapon_bayonet", "weapon_knife")]
    [InlineData("weapon_ak47", "weapon_ak47")]
    [InlineData("", "")]
    public void RuleKeyCollapsesKnifeVariants(string name, string expected)
        => Assert.Equal(expected, WeaponService.NormalizeRuleKey(name));

    [Fact]
    public void RestrictAllExceptBySlotAllowsListedC4AndGearOnly()
    {
        var weapons = new WeaponService();
        var rule = weapons.RestrictAllExceptBySlot(3, new[] { "scout", "knife_karambit", "", "  " });
        Assert.True(rule.RestrictAllExceptAllowed);
        Assert.True(weapons.HasRestrictions(3));
        Assert.True(weapons.HasAnyRestrictions);
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_ssg08"));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_knife_butterfly"));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_c4"));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "item_defuser"));
        Assert.False(weapons.IsWeaponAllowedBySlot(3, "weapon_ak47"));
        Assert.False(weapons.IsWeaponAllowedBySlot(3, "weapon_deagle"));
        // Other slots stay unrestricted.
        Assert.True(weapons.IsWeaponAllowedBySlot(4, "weapon_ak47"));

        // Blocking a previously allowed weapon (and gear) wins over the allow list.
        weapons.RestrictWeaponsBySlot(3, new[] { "ssg08", "item_defuser" });
        Assert.False(weapons.IsWeaponAllowedBySlot(3, "weapon_ssg08"));
        Assert.False(weapons.IsWeaponAllowedBySlot(3, "item_defuser"));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_c4"));

        // Unrestricting under RestrictAllExcept puts the weapon back on the allow list.
        Assert.True(weapons.UnrestrictWeaponBySlot(3, "weapon_ssg08"));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_ssg08"));
        Assert.False(weapons.UnrestrictWeaponBySlot(3, ""));
        Assert.False(weapons.UnrestrictWeaponBySlot(99, "weapon_ak47"));

        weapons.ClearRestrictionsBySlot(3);
        Assert.False(weapons.HasRestrictions(3));
        Assert.True(weapons.IsWeaponAllowedBySlot(3, "weapon_ak47"));
    }

    [Fact]
    public void RestrictWeaponsBySlotBlocksOnlyListedWeapons()
    {
        var weapons = new WeaponService();
        var rule = weapons.RestrictWeaponsBySlot(1, new[] { "AK47", "weapon_ak47", "knife_t", "" });
        Assert.False(rule.RestrictAllExceptAllowed);
        Assert.Equal(2, rule.Blocked.Count); // duplicates/case collapse, empty skipped
        Assert.False(weapons.IsWeaponAllowedBySlot(1, "weapon_ak47"));
        Assert.False(weapons.IsWeaponAllowedBySlot(1, "weapon_knife_karambit"));
        Assert.True(weapons.IsWeaponAllowedBySlot(1, "weapon_deagle"));
        Assert.True(weapons.IsWeaponAllowedBySlot(1, ""));
        Assert.True(weapons.IsWeaponAllowedBySlot(1, null));

        Assert.True(weapons.UnrestrictWeaponBySlot(1, "ak47"));
        Assert.True(weapons.IsWeaponAllowedBySlot(1, "weapon_ak47"));

        weapons.RestrictWeaponsBySlot(2, new[] { "deagle" });
        weapons.ClearAllRestrictions();
        Assert.False(weapons.HasAnyRestrictions);
        Assert.True(weapons.IsWeaponAllowedBySlot(2, "weapon_deagle"));
    }

    [Fact]
    public void AllowedByRuleEdgeCases()
    {
        Assert.True(WeaponService.IsAllowedByRule(null, "weapon_ak47"));
        var rule = new WeaponService.RestrictionRule();
        rule.Blocked.Add("weapon_c4");
        // C4 is allowed even when explicitly blocked: bomb gameplay never breaks.
        Assert.True(WeaponService.IsAllowedByRule(rule, "weapon_c4"));
        rule.Blocked.Add("item_kevlar");
        Assert.False(WeaponService.IsAllowedByRule(rule, "item_kevlar"));
        Assert.True(WeaponService.IsAllowedByRule(rule, "item_defuser"));
    }

    [Fact]
    public void PlanGiveNormalizesAndHonorsRestrictions()
    {
        var weapons = new WeaponService();
        Assert.Equal("weapon_ssg08", weapons.PlanGive(1, "scout"));
        Assert.Null(weapons.PlanGive(1, ""));
        Assert.Null(weapons.PlanGive(1, "   "));
        weapons.RestrictWeaponsBySlot(1, new[] { "ak47" });
        Assert.Null(weapons.PlanGive(1, "weapon_ak47"));
        Assert.Equal("weapon_deagle", weapons.PlanGive(1, "deagle"));
    }

    [Fact]
    public void PlanStripKeepCombinations()
    {
        var keepBoth = WeaponService.PlanStrip(Inventory, keepKnife: true, keepC4: true);
        Assert.False(keepBoth.RemoveAll);
        Assert.True(keepBoth.HadC4);
        Assert.Equal(new[] { "weapon_ak47", "weapon_deagle", "weapon_hegrenade" }, keepBoth.Remove);

        var keepKnife = WeaponService.PlanStrip(Inventory, keepKnife: true, keepC4: false);
        Assert.False(keepKnife.HadC4);
        Assert.Contains("weapon_c4", keepKnife.Remove);
        Assert.DoesNotContain("weapon_knife_karambit", keepKnife.Remove);

        var keepC4 = WeaponService.PlanStrip(Inventory, keepKnife: false, keepC4: true);
        Assert.True(keepC4.HadC4);
        Assert.Contains("weapon_knife_karambit", keepC4.Remove);
        Assert.DoesNotContain("weapon_c4", keepC4.Remove);

        var keepNeither = WeaponService.PlanStrip(Inventory, keepKnife: false, keepC4: false);
        Assert.True(keepNeither.RemoveAll);
        Assert.Empty(keepNeither.Remove);
        Assert.False(keepNeither.HadC4);

        // No C4 carried, duplicate designer names are removed per entry.
        var noC4 = WeaponService.PlanStrip(
            new string?[] { "weapon_ak47", "weapon_ak47", "Weapon_C4" }, true, false);
        Assert.False(noC4.HadC4);
        Assert.Equal(new[] { "weapon_ak47", "weapon_ak47", "Weapon_C4" }, noC4.Remove);
        var casedC4 = WeaponService.PlanStrip(new string?[] { "Weapon_C4" }, true, true);
        Assert.True(casedC4.HadC4);
        Assert.Empty(casedC4.Remove);
    }

    [Theory]
    [InlineData(true, false, true, true, false, true, true)]
    [InlineData(true, true, true, true, true, false, false)]
    [InlineData(false, false, false, false, false, false, false)]
    [InlineData(true, false, true, false, false, true, false)] // never had C4: no re-grant
    [InlineData(true, true, false, true, false, false, false)]
    public void PlanRegrantDecisions(bool keepKnife, bool knifeAfter, bool keepC4, bool hadC4,
        bool c4After, bool expectKnife, bool expectC4)
        => Assert.Equal((expectKnife, expectC4),
            WeaponService.PlanRegrant(keepKnife, knifeAfter, keepC4, hadC4, c4After));

    [Fact]
    public void PlanStripSlotsSelectsBySlotClass()
    {
        Assert.Equal(new[] { "weapon_ak47" },
            WeaponService.PlanStripSlots(Inventory, stripPrimary: true, stripSecondary: false));
        Assert.Equal(new[] { "weapon_deagle" },
            WeaponService.PlanStripSlots(Inventory, stripPrimary: false, stripSecondary: true));
        Assert.Equal(new[] { "weapon_ak47", "weapon_deagle" },
            WeaponService.PlanStripSlots(Inventory, stripPrimary: true, stripSecondary: true));
        Assert.Empty(WeaponService.PlanStripSlots(Inventory, false, false));
        // Legacy designer names classify through normalization.
        Assert.Equal(new[] { "scout", "usp" },
            WeaponService.PlanStripSlots(new string?[] { "scout", "usp", "item_kevlar" }, true, true));
    }

    [Fact]
    public void PrimaryWeaponIndexFindsFirstPrimary()
    {
        Assert.Equal(3, WeaponService.PrimaryWeaponIndex(
            new string?[] { null, "weapon_knife", "weapon_deagle", "weapon_m4a1", "weapon_ak47" }));
        Assert.Equal(-1, WeaponService.PrimaryWeaponIndex(
            new string?[] { "weapon_knife", "weapon_c4", null, "" }));
        Assert.Equal(-1, WeaponService.PrimaryWeaponIndex(Array.Empty<string?>()));
    }

    [Fact]
    public void PlanDisallowedRemovesEverythingNotAllowed()
    {
        var weapons = new WeaponService();
        var rule = weapons.RestrictAllExceptBySlot(1, new[] { "deagle" });
        Assert.Equal(new[] { "weapon_ak47", "weapon_knife_karambit", "weapon_hegrenade" },
            WeaponService.PlanDisallowed(Inventory, rule));

        var blocked = weapons.RestrictWeaponsBySlot(2, new[] { "ak47" });
        Assert.Equal(new[] { "weapon_ak47" }, WeaponService.PlanDisallowed(Inventory, blocked));
    }

    [Fact]
    public void ClipTargetIndexResolvesSlotKeywordsAndNames()
    {
        string?[] names = { null, "weapon_knife", "weapon_deagle", "weapon_ssg08" };
        Assert.Equal(3, WeaponService.ClipTargetIndex(names, "primary"));
        Assert.Equal(3, WeaponService.ClipTargetIndex(names, " 1ST "));
        Assert.Equal(2, WeaponService.ClipTargetIndex(names, "secondary"));
        Assert.Equal(2, WeaponService.ClipTargetIndex(names, "2nd"));
        Assert.Equal(3, WeaponService.ClipTargetIndex(names, "scout")); // legacy alias
        Assert.Equal(2, WeaponService.ClipTargetIndex(names, "weapon_deagle"));
        Assert.Equal(1, WeaponService.ClipTargetIndex(names, "knife"));
        Assert.Equal(-1, WeaponService.ClipTargetIndex(names, "ak47"));
        Assert.Equal(-1, WeaponService.ClipTargetIndex(Array.Empty<string?>(), "primary"));
        Assert.True(WeaponService.IsActiveSlotKey(" Active "));
        Assert.False(WeaponService.IsActiveSlotKey("primary"));
    }

    [Fact]
    public void PlanAmmoUpdateClampsNegativesAndKeepsNulls()
    {
        Assert.Equal(((int?)10, (int?)0), WeaponService.PlanAmmoUpdate(10, -5));
        Assert.Equal(((int?)0, (int?)null), WeaponService.PlanAmmoUpdate(-1, null));
        Assert.Equal(((int?)null, (int?)null), WeaponService.PlanAmmoUpdate(null, null));
    }

    [Theory]
    [InlineData(1.5f, true)]
    [InlineData(1.002f, true)]
    [InlineData(1.001f, false)]
    [InlineData(1.0f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    public void ClipMultiplierGate(float multiplier, bool expected)
        => Assert.Equal(expected, WeaponService.IsClipMultiplierActive(multiplier));

    [Fact]
    public void ClipMultiplierIndicesSelectMatchingFirearms()
    {
        string?[] names = { "weapon_ak47", "weapon_deagle", "weapon_knife", "weapon_hegrenade", null };
        Assert.Equal(new[] { 0 }, WeaponService.ClipMultiplierIndices(names, "primary"));
        Assert.Equal(new[] { 1 }, WeaponService.ClipMultiplierIndices(names, "2nd"));
        Assert.Equal(new[] { 0, 1 }, WeaponService.ClipMultiplierIndices(names, "both"));
        Assert.Equal(new[] { 0, 1 }, WeaponService.ClipMultiplierIndices(names, "all"));
        Assert.Equal(new[] { 0, 1 }, WeaponService.ClipMultiplierIndices(names, null));
        Assert.Equal(new[] { 3 }, WeaponService.ClipMultiplierIndices(names, "hegrenade"));
        Assert.Empty(WeaponService.ClipMultiplierIndices(names, "awp"));
    }

    [Fact]
    public void PlanBoostedClipOnlyExtendsFullClips()
    {
        Assert.Equal(45, WeaponService.PlanBoostedClip(30, 30, 1.5f));
        Assert.Null(WeaponService.PlanBoostedClip(29, 30, 1.5f));
        Assert.Null(WeaponService.PlanBoostedClip(45, 30, 1.5f));
        Assert.Null(WeaponService.PlanBoostedClip(0, 0, 1.5f));
        Assert.Null(WeaponService.PlanBoostedClip(30, 30, 1.0f));
    }

    [Fact]
    public void SnapshotNamesFiltersKnifeC4AndGear()
    {
        Assert.Equal(new[] { "weapon_ak47", "weapon_deagle", "weapon_hegrenade", "weapon_ssg08" },
            WeaponService.SnapshotNames(
                new string?[] { "weapon_ak47", "weapon_knife_karambit", "weapon_c4", "item_kevlar",
                    null, "", "weapon_deagle", "weapon_hegrenade", "scout" }));
    }

    [Fact]
    public void PlanRestoreFiltersAndHonorsRestrictions()
    {
        var weapons = new WeaponService();
        Assert.Equal(new[] { "weapon_ak47", "weapon_ssg08", "weapon_ak47" },
            weapons.PlanRestore(1, new[] { "ak47", "knife", "c4", "item_kevlar", "", "scout", "weapon_ak47" }));
        weapons.RestrictWeaponsBySlot(1, new[] { "ak47" });
        Assert.Equal(new[] { "weapon_deagle" },
            weapons.PlanRestore(1, new[] { "ak47", "deagle" }));
    }
}

public sealed class PanoramaPlanningTests
{
    private static T Uninit<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static RaceDefinition Race(int skills = 6)
    {
        var race = new RaceDefinition { Key = "test_race", Name = "Test Race" };
        for (int i = 0; i < skills; i++)
            race.Skills.Add(new SkillDefinition
            {
                Key = $"skill{i}", Name = $"Skill {i}", Description = $"Desc {i}",
                MaxLevel = 4, RequiredLevel = 0
            });
        return race;
    }

    private static PlayerSession Session(int level = 5, int points = 3)
    {
        var session = new PlayerSession { CurrentRaceKey = "test_race", IsLoaded = true };
        var progress = session.GetOrCreateRaceProgress("test_race");
        progress.Level = level;
        progress.Unused = points;
        return session;
    }

    [Theory]
    [InlineData(true, true, "ClassicList")]
    [InlineData(true, false, "ClassicList")]
    [InlineData(false, true, "MainMenu")]
    [InlineData(false, false, "SpendMenu")]
    public void RouteFallbackTargets(bool hasList, bool main, string expected)
        => Assert.Equal(expected, PanoramaMenus.RouteFallback(hasList, main).ToString());

    [Fact]
    public void ViewWindowAndRanksFollowScreenKind()
    {
        var view = new PanoramaMenus.View(Session(), Race(2), deadline: 123f);
        Assert.Equal("spWindow", view.Window);
        Assert.Equal(123f, view.Deadline);
        Assert.Equal(2, view.Ranks.Length);
        view.Main = true;
        Assert.Equal("mainWindow", view.Window);
        view.List = Uninit<PanoramaList>();
        Assert.Equal("listWindow", view.Window);
    }

    [Theory]
    // no existing view: always proceed
    [InlineData(false, false, false, false, false, false, "Proceed")]
    // close failed to release the cursor: blocked
    [InlineData(true, false, false, false, true, true, "BlockedByFailure")]
    // same screen again: toggle closed
    [InlineData(true, true, false, false, false, false, "AlreadyOpen")]
    [InlineData(true, true, false, false, true, true, "AlreadyOpen")]
    // switching screens proceeds
    [InlineData(true, true, false, false, true, false, "Proceed")]
    [InlineData(true, true, false, true, false, false, "Proceed")]
    // lists never toggle: reopening a list proceeds
    [InlineData(true, true, true, true, false, false, "Proceed")]
    public void ExistingViewActionOutcomes(bool hasExisting, bool available, bool existingList,
        bool hasList, bool existingMain, bool main, string expected)
        => Assert.Equal(expected, PanoramaMenus.ExistingViewAction(
            hasExisting, available, existingList, hasList, existingMain, main).ToString());

    [Theory]
    [InlineData(true, true, false, false, 3, true)]
    [InlineData(true, true, false, false, 0, false)] // spend screen needs skills
    [InlineData(true, true, false, true, 0, true)]
    [InlineData(true, true, true, false, 0, true)]
    [InlineData(false, true, false, true, 3, false)]
    [InlineData(true, false, false, true, 3, false)]
    public void CanOpenScreenGates(bool loaded, bool raceFound, bool hasList, bool main,
        int skills, bool expected)
        => Assert.Equal(expected, PanoramaMenus.CanOpenScreen(loaded, raceFound, hasList, main, skills));

    [Fact]
    public void OpenDeadlineAdminListsNeverExpire()
    {
        Assert.Equal(float.PositiveInfinity, PanoramaMenus.OpenDeadline(true, 10f));
        Assert.Equal(40f, PanoramaMenus.OpenDeadline(false, 10f));
        Assert.Equal(99f, PanoramaMenus.RefreshDeadline(true, 10f, 99f));
        Assert.Equal(40f, PanoramaMenus.RefreshDeadline(false, 10f, 99f));
    }

    [Fact]
    public void IsViewCurrentRequiresEveryGate()
    {
        bool Current(bool adminList = false, bool isAdmin = false, float now = 10f, float deadline = 40f,
            bool loaded = true, bool sameSession = true, bool sameRace = true,
            int ranks = 6, int skills = 6, bool activeMenu = false)
            => PanoramaMenus.IsViewCurrent(adminList, isAdmin, now, deadline, loaded,
                sameSession, sameRace, ranks, skills, activeMenu);

        Assert.True(Current());
        Assert.True(Current(adminList: true, isAdmin: true));
        Assert.False(Current(adminList: true, isAdmin: false));
        Assert.False(Current(now: 40f)); // deadline reached
        Assert.False(Current(loaded: false));
        Assert.False(Current(sameSession: false));
        Assert.False(Current(sameRace: false));
        Assert.False(Current(ranks: 5));
        Assert.False(Current(activeMenu: true));
    }

    [Theory]
    [InlineData(false, false, false, true, true, "Close")]
    [InlineData(true, false, false, true, true, "FallbackLayoutLost")]
    [InlineData(true, true, false, true, true, "FallbackCaptureLost")]
    [InlineData(true, true, true, true, false, "RenderList")]
    [InlineData(true, true, true, false, true, "Render")]
    [InlineData(true, true, true, false, false, "Idle")]
    public void TickActionPrecedence(bool current, bool ready, bool capture, bool hasList,
        bool changed, string expected)
        => Assert.Equal(expected, PanoramaMenus.TickAction(current, ready, capture, hasList, changed).ToString());

    [Fact]
    public void ViewStateChangedDetectsLevelPointsAndRanks()
    {
        var race = Race(2);
        var session = Session(level: 5, points: 3);
        session.SetSkillLevel("skill0", 2);
        Assert.False(PanoramaMenus.ViewStateChanged(5, 3, new[] { 2, 0 }, session, race));
        Assert.True(PanoramaMenus.ViewStateChanged(4, 3, new[] { 2, 0 }, session, race));
        Assert.True(PanoramaMenus.ViewStateChanged(5, 2, new[] { 2, 0 }, session, race));
        Assert.True(PanoramaMenus.ViewStateChanged(5, 3, new[] { 1, 0 }, session, race));
    }

    [Theory]
    [InlineData(true, false, "listClose")]
    [InlineData(false, true, "mainClose")]
    [InlineData(false, false, "spClose")]
    public void CloseButtonPerScreen(bool hasList, bool main, string expected)
    {
        Assert.Equal(expected, PanoramaMenus.CloseButton(hasList, main));
        Assert.True(PanoramaMenus.ShouldCloseOnClick(true, expected, hasList, main));
        Assert.True(PanoramaMenus.ShouldCloseOnClick(false, "spNext", hasList, main));
        Assert.False(PanoramaMenus.ShouldCloseOnClick(true, "spNext", hasList, main));
    }

    [Fact]
    public void PlanSpendClickRoutingAndPaging()
    {
        var race = Race(9);
        var session = Session();
        Assert.Equal(PanoramaMenus.SpendAction.Home,
            PanoramaMenus.PlanSpendClick("spHome", 0, race, session).Action);
        Assert.Equal(PanoramaMenus.SpendAction.Classic,
            PanoramaMenus.PlanSpendClick("spClassic", 0, race, session).Action);
        // Refund only when something is spent.
        Assert.Equal(PanoramaMenus.SpendAction.Ignore,
            PanoramaMenus.PlanSpendClick("spRefund", 0, race, session).Action);
        session.SetSkillLevel("skill0", 1);
        Assert.Equal(PanoramaMenus.SpendAction.Refund,
            PanoramaMenus.PlanSpendClick("spRefund", 0, race, session).Action);

        Assert.Equal(1, PanoramaMenus.PlanSpendClick("spNext", 0, race, session).Page);
        Assert.Equal(2, PanoramaMenus.PlanSpendClick("spNext", 2, race, session).Page); // clamped
        Assert.Equal(0, PanoramaMenus.PlanSpendClick("spPrev", 0, race, session).Page); // clamped
        Assert.Equal(1, PanoramaMenus.PlanSpendClick("spPrev", 2, race, session).Page);

        Assert.True(PanoramaMenus.PlanSpendClick("spAll", 0, race, session).SpendAll);
        var broke = Session(points: 1);
        Assert.False(PanoramaMenus.PlanSpendClick("spAll", 0, race, broke).SpendAll);

        Assert.Equal(PanoramaMenus.SpendAction.Ignore,
            PanoramaMenus.PlanSpendClick("nonsense", 0, race, session).Action);
        Assert.Equal(PanoramaMenus.SpendAction.Ignore,
            PanoramaMenus.PlanSpendClick("spAdd1", 2, race, session).Action); // past last skill
    }

    [Fact]
    public void PlanSpendClickSkillEligibility()
    {
        var race = Race(4);
        race.Skills[1].RequiredLevel = 10;
        var session = Session(level: 5, points: 2);
        session.SetSkillLevel("skill2", 4); // maxed

        var eligible = PanoramaMenus.PlanSpendClick("spAdd0", 0, race, session);
        Assert.Equal(PanoramaMenus.SpendAction.Render, eligible.Action);
        Assert.Equal(0, eligible.SkillIndex);
        // Level-gated and maxed rows render without spending.
        Assert.Equal(-1, PanoramaMenus.PlanSpendClick("spAdd1", 0, race, session).SkillIndex);
        Assert.Equal(-1, PanoramaMenus.PlanSpendClick("spAdd2", 0, race, session).SkillIndex);
        // No points: nothing to spend.
        var broke = Session(level: 5, points: 0);
        Assert.Equal(-1, PanoramaMenus.PlanSpendClick("spAdd0", 0, race, broke).SkillIndex);
    }

    [Theory]
    [InlineData("mainAnchor", false, "Anchor")]
    [InlineData("spNext", false, "None")]
    [InlineData("", false, "None")]
    [InlineData("mainSpend", false, "Spend")]
    [InlineData("mainRaceChange", false, "RaceChange")]
    [InlineData("mainSkills", false, "Skills")]
    [InlineData("mainReset", false, "Reset")]
    [InlineData("mainPrestige", false, "Prestige")]
    [InlineData("mainRaceInfo", false, "RaceInfo")]
    [InlineData("mainShop", false, "Shop")]
    [InlineData("mainBank", false, "Bank")]
    [InlineData("mainRank", false, "Rank")]
    [InlineData("mainTop", false, "Top")]
    [InlineData("mainPlayers", false, "Players")]
    [InlineData("mainSettings", false, "Settings")]
    [InlineData("mainHelp", false, "Help")]
    [InlineData("mainAdmin", true, "Admin")]
    [InlineData("mainAdmin", false, "CloseOnly")]
    [InlineData("mainWhatever", true, "CloseOnly")]
    public void RouteMainClickMapping(string button, bool isAdmin, string expected)
        => Assert.Equal(expected, PanoramaMenus.RouteMainClick(button, isAdmin).ToString());

    private static string? TextOf(List<PanoramaMenus.RenderOp> ops, string id)
        => ops.FirstOrDefault(op => op.Id == id && op.Text != null).Text;

    private static bool? FlagOf(List<PanoramaMenus.RenderOp> ops, string id, string flag)
        => ops.Where(op => op.Id == id && op.Flag == flag)
            .Select(op => (bool?)op.On).FirstOrDefault();

    [Fact]
    public void BuildRenderPlanMainScreen()
    {
        var session = Session(level: 7, points: 1);
        session.BankLevel = 3;
        session.GetOrCreateRaceProgress("test_race").Prestige = 2;
        session.SetSkillLevel("skill0", 2);

        var plan = PanoramaMenus.BuildRenderPlan(Race(2), session, main: true, page: 0,
            new Dictionary<int, string>(), prestigeReady: true, centered: true, isAdmin: false);

        Assert.Equal(7, plan.Level);
        Assert.Equal(1, plan.Points);
        Assert.Equal(new[] { 2, 0 }, plan.Ranks);
        Assert.Empty(plan.Icons);
        Assert.Equal("Test Race   /   Level 7", TextOf(plan.Ops, "spRace"));
        Assert.Equal("1 Skill Point", TextOf(plan.Ops, "spPoints")); // singular
        Assert.Equal("Test Race \u26052   /   Level 7", TextOf(plan.Ops, "mainRace"));
        Assert.Equal("1 Available", TextOf(plan.Ops, "mainPoints"));
        Assert.Equal("Level Bank (3)", TextOf(plan.Ops, "titleBank"));
        Assert.Equal("Prestige Ready", TextOf(plan.Ops, "titlePrestige"));
        Assert.Equal("Skillbar: Bottom Center", TextOf(plan.Ops, "anchorLabel"));
        Assert.Equal(true, FlagOf(plan.Ops, "mainAdmin", "absent"));

        var plain = PanoramaMenus.BuildRenderPlan(Race(2), Session(level: 7, points: 0),
            main: true, page: 0, new Dictionary<int, string>(),
            prestigeReady: false, centered: false, isAdmin: true);
        Assert.Equal("0 Skill Points", TextOf(plain.Ops, "spPoints"));
        Assert.Equal("Test Race   /   Level 7", TextOf(plain.Ops, "mainRace")); // no badge
        Assert.Equal("Prestige Race", TextOf(plain.Ops, "titlePrestige"));
        Assert.Equal("Skillbar: Bottom Right", TextOf(plain.Ops, "anchorLabel"));
        Assert.Equal(false, FlagOf(plain.Ops, "mainAdmin", "absent"));
        session.SkillHudPosition = 3;
        var off = PanoramaMenus.BuildRenderPlan(Race(2), session, true, 0,
            new Dictionary<int, string>(), false, false, false, true);
        Assert.Equal("Skillbar: Off", TextOf(off.Ops, "anchorLabel"));
    }

    [Fact]
    public void BuildRenderPlanSpendScreenRowsIconsAndLabels()
    {
        var race = Race(6);
        race.Skills[0].Icon = "axe";
        race.Skills[0].IconColor = "gold";
        race.Skills[1].IconColor = "red";
        var session = Session(level: 5, points: 3);
        session.SetSkillLevel("skill1", 4); // maxed

        var previous = new Dictionary<int, string> { [0] = "oldicon", [1] = PanoramaMenus.Icon(race.Skills[1]) };
        var plan = PanoramaMenus.BuildRenderPlan(race, session, main: false, page: 0,
            previous, prestigeReady: false, centered: false, isAdmin: false);

        Assert.Equal("3 Skill Points", TextOf(plan.Ops, "spPoints"));
        Assert.Equal("1 / 2", TextOf(plan.Ops, "spPage"));
        Assert.Equal(false, FlagOf(plan.Ops, "spPages", "absent"));
        Assert.Equal(true, FlagOf(plan.Ops, "spPrev", "blocked"));
        Assert.Equal(false, FlagOf(plan.Ops, "spNext", "blocked"));
        Assert.Equal(false, FlagOf(plan.Ops, "spAll", "blocked"));
        Assert.Equal(false, FlagOf(plan.Ops, "spRefund", "blocked"));

        // Changed icon: previous class removed before the new one is set;
        // unchanged icon (row 1) gets no removal op.
        Assert.Equal(false, FlagOf(plan.Ops, "spArt0", "oldicon"));
        Assert.Equal(true, FlagOf(plan.Ops, "spArt0", "axe"));
        Assert.Equal("axe", plan.Icons[0]);
        Assert.DoesNotContain(plan.Ops, op => op.Id == "spArt1" && op.On == false);
        Assert.Equal(true, FlagOf(plan.Ops, "spRow0", "IconGold"));
        Assert.Equal(false, FlagOf(plan.Ops, "spRow0", "IconRed"));
        Assert.Equal(true, FlagOf(plan.Ops, "spRow1", "IconRed"));

        Assert.Equal("Skill 0", TextOf(plan.Ops, "spName0"));
        Assert.Equal("Desc 0", TextOf(plan.Ops, "spDesc0"));
        Assert.Equal("0 / 4", TextOf(plan.Ops, "spRank0"));
        Assert.Equal("+ 1", TextOf(plan.Ops, "spCost0"));
        Assert.Equal(false, FlagOf(plan.Ops, "spAdd0", "blocked"));
        Assert.Equal("Max", TextOf(plan.Ops, "spCost1"));
        Assert.Equal(true, FlagOf(plan.Ops, "spAdd1", "blocked"));
        Assert.Equal(4, plan.Icons.Count);
    }

    [Fact]
    public void BuildRenderPlanSpendLastPageAbsentRows()
    {
        var race = Race(6);
        var session = Session(level: 5, points: 1); // spAll blocked, nothing spent
        var plan = PanoramaMenus.BuildRenderPlan(race, session, main: false, page: 1,
            new Dictionary<int, string>(), prestigeReady: false, centered: false, isAdmin: false);

        Assert.Equal("2 / 2", TextOf(plan.Ops, "spPage"));
        Assert.Equal(false, FlagOf(plan.Ops, "spPrev", "blocked"));
        Assert.Equal(true, FlagOf(plan.Ops, "spNext", "blocked"));
        Assert.Equal(true, FlagOf(plan.Ops, "spAll", "blocked"));
        Assert.Equal(true, FlagOf(plan.Ops, "spRefund", "blocked"));
        Assert.Equal(false, FlagOf(plan.Ops, "spRow0", "absent"));
        Assert.Equal(false, FlagOf(plan.Ops, "spRow1", "absent"));
        Assert.Equal(true, FlagOf(plan.Ops, "spRow2", "absent"));
        Assert.Equal(true, FlagOf(plan.Ops, "spRow3", "absent"));
        Assert.Null(TextOf(plan.Ops, "spName2"));
        Assert.Equal(2, plan.Icons.Count);

        // Single page hides the pager.
        var single = PanoramaMenus.BuildRenderPlan(Race(3), session, main: false, page: 0,
            new Dictionary<int, string>(), prestigeReady: false, centered: false, isAdmin: false);
        Assert.Equal(true, FlagOf(single.Ops, "spPages", "absent"));
        Assert.Equal("1 / 1", TextOf(single.Ops, "spPage"));
    }
}

public sealed class WeaponPanoramaSeamTests
{
    private sealed record FakeWeapon(bool Valid, string? Name);

    [Fact]
    public void MapDesignerNamesKeepsAlignmentWithNullsForInvalid()
    {
        var names = WeaponService.MapDesignerNames(
            new FakeWeapon?[] { new(true, "weapon_ak47"), null, new(false, "weapon_deagle"), new(true, null) },
            w => w.Valid, w => w.Name);
        Assert.Equal(new string?[] { "weapon_ak47", null, null, null }, names);
    }

    [Fact]
    public void ResolveBaseMaxClipToleratesUnavailableVData()
    {
        Assert.Equal(30, WeaponService.ResolveBaseMaxClip(() => 30));
        Assert.Equal(0, WeaponService.ResolveBaseMaxClip(() => 0));
        Assert.Equal(0, WeaponService.ResolveBaseMaxClip(() => -5));
        Assert.Equal(0, WeaponService.ResolveBaseMaxClip(
            () => throw new InvalidOperationException("no vdata")));
    }

    [Fact]
    public void HasKnifeAndC4ScanDesignerNames()
    {
        Assert.True(WeaponService.HasKnife(new string?[] { null, "weapon_bayonet" }));
        Assert.False(WeaponService.HasKnife(new string?[] { "weapon_ak47", null }));
        Assert.True(WeaponService.HasC4(new string?[] { "Weapon_C4" }));
        Assert.False(WeaponService.HasC4(new string?[] { "weapon_ak47", "" }));
    }

    [Fact]
    public void ExecuteStripRemoveAllSkipsPerNameRemoval()
    {
        var removed = new List<string>();
        int removeAllCalls = 0;
        var plan = WeaponService.PlanStrip(
            new string?[] { "weapon_ak47", "weapon_knife" }, keepKnife: false, keepC4: false);
        Assert.True(WeaponService.ExecuteStrip(plan, () => removeAllCalls++, removed.Add));
        Assert.Equal(1, removeAllCalls);
        Assert.Empty(removed);

        var partial = WeaponService.PlanStrip(
            new string?[] { "weapon_ak47", "weapon_knife", "weapon_deagle" }, true, true);
        Assert.False(WeaponService.ExecuteStrip(partial, () => removeAllCalls++, removed.Add));
        Assert.Equal(1, removeAllCalls);
        Assert.Equal(new[] { "weapon_ak47", "weapon_deagle" }, removed);
    }

    [Fact]
    public void ApplyAmmoUpdateDispatchesOnlyPresentValues()
    {
        var calls = new List<string>();
        WeaponService.ApplyAmmoUpdate(WeaponService.PlanAmmoUpdate(10, -1),
            clip => calls.Add($"clip={clip}"), reserve => calls.Add($"reserve={reserve}"));
        Assert.Equal(new[] { "clip=10", "reserve=0" }, calls);
        calls.Clear();
        WeaponService.ApplyAmmoUpdate(WeaponService.PlanAmmoUpdate(null, 5),
            clip => calls.Add($"clip={clip}"), reserve => calls.Add($"reserve={reserve}"));
        Assert.Equal(new[] { "reserve=5" }, calls);
    }

    [Fact]
    public void ApplyRenderPlanDispatchesTextAndFlagsInOrder()
    {
        var ops = new List<PanoramaMenus.RenderOp>
        {
            PanoramaMenus.RenderOp.TextOp("spRace", "Race"),
            PanoramaMenus.RenderOp.FlagOp("spRow0", "absent", false),
            PanoramaMenus.RenderOp.FlagOp("spArt0", "axe", true),
            PanoramaMenus.RenderOp.TextOp("spName0", "Skill")
        };
        var calls = new List<string>();
        PanoramaMenus.ApplyRenderPlan(ops,
            (id, value) => calls.Add($"text {id}={value}"),
            (id, flag, on) => calls.Add($"flag {id}.{flag}={on}"));
        Assert.Equal(new[]
        {
            "text spRace=Race", "flag spRow0.absent=False",
            "flag spArt0.axe=True", "text spName0=Skill"
        }, calls);
    }

    [Fact]
    public void TryReleaseStepIsolatesFailures()
    {
        var errors = new List<string>();
        bool secondRan = false;
        Assert.False(PanoramaMenus.TryReleaseStep(
            () => throw new InvalidOperationException("cursor"),
            ex => errors.Add(ex.Message)));
        Assert.True(PanoramaMenus.TryReleaseStep(() => secondRan = true,
            ex => errors.Add(ex.Message)));
        Assert.True(secondRan);
        Assert.Equal(new[] { "cursor" }, errors);
        Assert.True(PanoramaMenus.ShouldReleaseLayout(true, true));
        Assert.False(PanoramaMenus.ShouldReleaseLayout(false, true));
        Assert.False(PanoramaMenus.ShouldReleaseLayout(true, false));
    }

    [Fact]
    public void GuardedReturnsFalseAndReportsOnError()
    {
        var errors = new List<string>();
        Assert.True(PanoramaMenus.Guarded(() => true, ex => errors.Add(ex.Message)));
        Assert.False(PanoramaMenus.Guarded(
            () => throw new InvalidOperationException("open"), ex => errors.Add(ex.Message)));
        Assert.Equal(new[] { "open" }, errors);
    }

    [Theory]
    [InlineData(true, true, true, true, true, true)]
    [InlineData(false, true, true, true, true, false)]
    [InlineData(true, false, true, true, true, false)]
    [InlineData(true, true, false, true, true, false)]
    [InlineData(true, true, true, false, true, false)]
    [InlineData(true, true, true, true, false, false)]
    public void ClickAcceptedRequiresEveryGate(bool player, bool ready, bool layoutValid,
        bool layoutMatches, bool hasView, bool expected)
        => Assert.Equal(expected, PanoramaMenus.ClickAccepted(
            player, ready, layoutValid, layoutMatches, hasView));

    [Fact]
    public void ViewStoreLifecycleWithoutNativeLayout()
    {
        using var hud = new SkillHud();
        using var menus = new PanoramaMenus(hud, null!, null!, null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, () => { });
        var race = new RaceDefinition { Key = "r", Name = "R" };
        race.Skills.Add(new SkillDefinition { Key = "s", MaxLevel = 4 });
        var session = new PlayerSession { CurrentRaceKey = "r", IsLoaded = true };
        var view = new PanoramaMenus.View(session, race, deadline: 100f)
            { Main = true, PreviewUntil = 12f };

        menus.RegisterView(4, view);
        Assert.True(menus.IsOpen(4));
        Assert.Equal(1, menus.OpenCount);
        Assert.Equal(new[] { 4 }, menus.OpenSlots());
        Assert.True(menus.Previewing(4, now: 11f));
        Assert.False(menus.Previewing(4, now: 12f));
        Assert.False(menus.Previewing(9, now: 11f));

        menus.MarkFailed(4);
        Assert.False(menus.Available(4));
        menus.ForgetState(4);
        Assert.False(menus.IsOpen(4));
        Assert.True(menus.Available(4)); // slot reuse clears the failure mark

        menus.RegisterView(5, view);
        menus.MarkFailed(5);
        Assert.True(menus.TryRemoveView(5, out var removed));
        Assert.Same(view, removed);
        Assert.False(menus.TryRemoveView(5, out var missing));
        Assert.Null(missing);

        menus.RegisterView(6, view);
        menus.ClearState();
        Assert.Equal(0, menus.OpenCount);
        Assert.True(menus.Available(5));
        Assert.True(menus.Available(6));
    }
}
