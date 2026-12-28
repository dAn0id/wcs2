using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// Panorama list render/click planning, main-menu dispatch, damage-number
// plans and menu-kind routing. Native layout/entity writes stay server-only;
// everything that decides what to write or where a click goes is covered.
public partial class PanoramaListPlanTests
{
    private static T Uninit<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static void SetField(object target, string name, object? value)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField" || f.Name == $"<{name}>P");
            if (field != null) { field.SetValue(target, value); return; }
        }
        throw new MissingFieldException(target.GetType().Name, name);
    }

    private static ItemOption Option(string text, bool disabled = false,
        PostSelectAction post = PostSelectAction.Close)
        => new(text, disabled ? DisableOption.DisableShowNumber : DisableOption.None, (_, _) => { })
        { PostSelectAction = post };

    private static PanoramaList List(string title, params ItemOption[] options)
    {
        var list = Uninit<PanoramaList>();
        SetField(list, "Title", title);
        SetField(list, "ItemOptions", options.ToList());
        SetField(list, "Details", new Dictionary<ItemOption, string>());
        SetField(list, "ShopIcons", new Dictionary<ItemOption, string>());
        SetField(list, "Sent", new Dictionary<string, string>());
        return list;
    }

    private static string? TextOf(List<PanoramaMenus.RenderOp> ops, string id)
        => ops.FirstOrDefault(op => op.Id == id && op.Text != null).Text;

    private static bool? FlagOf(List<PanoramaMenus.RenderOp> ops, string id, string flag)
        => ops.Where(op => op.Id == id && op.Flag == flag)
            .Select(op => (bool?)op.On).FirstOrDefault();

    private static void Apply(PanoramaList list, List<PanoramaMenus.RenderOp> ops)
        => PanoramaMenus.ApplyRenderPlan(ops, list.Sent, (_, _) => { }, (_, _, _) => { });

    // --- List render plan ---

    [Fact]
    public void EmptyListRendersPlaceholderAndDeduplicates()
    {
        var list = List("Empty");
        var icons = new Dictionary<(int, int), string>();
        var ops = PanoramaMenus.BuildListRenderPlan(1, list, icons);
        Assert.Equal("Empty", TextOf(ops, "listTitle"));
        Assert.Equal(false, FlagOf(ops, "listWindow", "shopping"));
        Assert.Equal("No Entries Available", TextOf(ops, "listContext"));
        Assert.Equal(true, FlagOf(ops, "listPages", "absent"));
        Assert.Equal(true, FlagOf(ops, "listPrev", "blocked"));
        Assert.Equal(true, FlagOf(ops, "listNext", "blocked"));
        Assert.Equal("1 / 1", TextOf(ops, "listPage"));
        Assert.Equal(true, FlagOf(ops, "listBack", "absent"));
        for (int i = 0; i < PanoramaList.Rows; i++)
            Assert.Equal(true, FlagOf(ops, $"listPick{i}", "absent"));
        Assert.Null(TextOf(ops, "listName0"));

        Apply(list, ops);
        Assert.Empty(PanoramaMenus.BuildListRenderPlan(1, list, icons));
    }

    [Fact]
    public void PagedListRendersRowsDetailsAndClampsPage()
    {
        var options = Enumerable.Range(0, 13).Select(i => Option($"Opt {i}")).ToArray();
        options[7] = Option("Opt 7", disabled: true);
        var list = List("Pick", options);
        list.Details[options[6]] = "detail six";
        list.Page = 1;
        var icons = new Dictionary<(int, int), string>();

        var ops = PanoramaMenus.BuildListRenderPlan(1, list, icons);
        Assert.Equal("WCS2   /   13 Options", TextOf(ops, "listContext"));
        Assert.Equal(false, FlagOf(ops, "listPages", "absent"));
        Assert.Equal(false, FlagOf(ops, "listPrev", "blocked"));
        Assert.Equal(false, FlagOf(ops, "listNext", "blocked"));
        Assert.Equal("2 / 3", TextOf(ops, "listPage"));
        Assert.Equal("Opt 6", TextOf(ops, "listName0"));
        Assert.Equal("detail six", TextOf(ops, "listDetail0"));
        Assert.Equal(false, FlagOf(ops, "listPick0", "single"));
        Assert.Equal(true, FlagOf(ops, "listPick1", "single")); // no detail
        Assert.Equal(true, FlagOf(ops, "listPick1", "blocked")); // disabled
        Assert.Equal(false, FlagOf(ops, "listPick0", "blocked"));
        Assert.Equal(false, FlagOf(ops, "listPick0", "product"));
        Assert.Equal("Opt 11", TextOf(ops, "listName5"));
        Apply(list, ops);

        list.Page = 99; // clamped to the last page
        var last = PanoramaMenus.BuildListRenderPlan(1, list, icons);
        Assert.Equal(2, list.Page);
        Assert.Equal("3 / 3", TextOf(last, "listPage"));
        Assert.Equal(true, FlagOf(last, "listNext", "blocked"));
        Assert.Equal("Opt 12", TextOf(last, "listName0"));
        Assert.Equal(true, FlagOf(last, "listPick1", "absent"));
        Apply(list, last);

        list.Page = -3; // clamped to the first page
        var first = PanoramaMenus.BuildListRenderPlan(1, list, icons);
        Assert.Equal(0, list.Page);
        Assert.Equal("1 / 3", TextOf(first, "listPage"));
        Assert.Equal(true, FlagOf(first, "listPrev", "blocked"));
    }

    [Fact]
    public void AdminContextBackButtonAndBeforeRender()
    {
        var list = List("Admin", Option("Kick"));
        list.Admin = true;
        list.PrevMenu = List("Parent");
        int renders = 0;
        list.BeforeRender = () => { renders++; list.ItemOptions.Add(Option($"Added {renders}")); };

        var ops = PanoramaMenus.BuildListRenderPlan(1, list, new());
        Assert.Equal(1, renders);
        Assert.Equal("WCS2   /   Administration", TextOf(ops, "listContext"));
        Assert.Equal(false, FlagOf(ops, "listBack", "absent")); // parent list exists
        Assert.Equal("Added 1", TextOf(ops, "listName1")); // BeforeRender mutation rendered
    }

    [Fact]
    public void ShopListRendersTabsControlsAndProductIcons()
    {
        var sword = Option("Sword");
        var list = List("Shop", sword, Option("Potion"));
        list.ShopTabs = Enumerable.Range(0, 10).Select(i => $"Tab{i}").ToArray();
        list.ShopPage = 1;
        list.ShopTab = 9;
        list.AutoBuy = Option("AutoBuy on Spawn");
        list.Rebuy = Option("Rebuy", disabled: true);
        list.ShopIcons[sword] = "sword_icon";
        var icons = new Dictionary<(int, int), string>();

        var ops = PanoramaMenus.BuildListRenderPlan(3, list, icons);
        Assert.Equal(true, FlagOf(ops, "listWindow", "shopping"));
        Assert.Equal(false, FlagOf(ops, "shopAuto", "absent"));
        Assert.Equal(false, FlagOf(ops, "shopRebuy", "absent"));
        Assert.Equal(true, FlagOf(ops, "shopRebuy", "blocked"));
        Assert.Equal("AutoBuy", TextOf(ops, "shopAutoText")); // " on Spawn" stripped
        Assert.Equal("Tab8", TextOf(ops, "shopLabel0"));
        Assert.Equal("Tab9", TextOf(ops, "shopLabel1"));
        Assert.Equal(false, FlagOf(ops, "shopTab0", "selected"));
        Assert.Equal(true, FlagOf(ops, "shopTab1", "selected"));
        Assert.Equal(true, FlagOf(ops, "shopTab2", "absent"));
        Assert.Equal(false, FlagOf(ops, "shopPrev", "absent"));
        Assert.Equal(true, FlagOf(ops, "shopNext", "absent")); // 8 + 8 >= 10 tabs
        Assert.Equal("WCS2   /   Tab9", TextOf(ops, "listContext"));
        Assert.Equal(true, FlagOf(ops, "listPick0", "product"));
        Assert.Equal(true, FlagOf(ops, "listPick0", "sword_icon"));
        Assert.Equal("sword_icon", icons[(3, 0)]);
        Apply(list, ops);

        // Icon removed from the option: previous class cleared, tracking dropped.
        list.ShopIcons.Remove(sword);
        var cleared = PanoramaMenus.BuildListRenderPlan(3, list, icons);
        Assert.Equal(false, FlagOf(cleared, "listPick0", "sword_icon"));
        Assert.Equal(false, FlagOf(cleared, "listPick0", "product"));
        Assert.False(icons.ContainsKey((3, 0)));
    }

    [Fact]
    public void ShopListWithoutControlsHidesThem()
    {
        var list = List("Shop", Option("Sword"));
        list.ShopTabs = new[] { "Weapons" };
        var ops = PanoramaMenus.BuildListRenderPlan(1, list, new());
        Assert.Equal(true, FlagOf(ops, "shopAuto", "absent"));
        Assert.Equal(true, FlagOf(ops, "shopRebuy", "absent"));
        Assert.Equal(true, FlagOf(ops, "shopRebuy", "blocked")); // null counts as blocked
        Assert.Null(TextOf(ops, "shopAutoText"));
        Assert.Equal(true, FlagOf(ops, "shopPrev", "absent"));
        Assert.Equal(true, FlagOf(ops, "shopNext", "absent"));
        Assert.Equal("WCS2   /   Weapons", TextOf(ops, "listContext"));
    }

    [Fact]
    public void ListApplyCommitsSentCacheOnlyAfterSuccessfulWrite()
    {
        var list = List("Pick", Option("A"), Option("B"));
        var ops = PanoramaMenus.BuildListRenderPlan(1, list, new());
        Assert.Throws<InvalidOperationException>(() =>
            PanoramaMenus.ApplyRenderPlan(ops, list.Sent,
                (id, _) => { if (id == "listName0") throw new InvalidOperationException("native"); },
                (_, _, _) => { }));
        Assert.Equal("Pick", list.Sent["listTitle"]); // committed before failure
        Assert.False(list.Sent.ContainsKey("listName0"));

        var retry = PanoramaMenus.BuildListRenderPlan(1, list, new());
        Assert.Null(TextOf(retry, "listTitle")); // deduplicated
        Assert.Equal("A", TextOf(retry, "listName0")); // re-emitted
    }

    // --- List click planning ---

    [Fact]
    public void PlanListClickShopControlsTabsAndPaging()
    {
        var list = List("Shop", Option("Sword"));
        list.ShopTabs = Enumerable.Range(0, 10).Select(i => $"Tab{i}").ToArray();
        list.AutoBuy = Option("Auto");
        list.Rebuy = Option("Rebuy", disabled: true);

        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.ShopControl, 0),
            PanoramaMenus.PlanListClick(list, "shopAuto", false));
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopRebuy", false).Action); // disabled
        list.Rebuy = null;
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopRebuy", false).Action); // missing

        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.ShopPage, 1),
            PanoramaMenus.PlanListClick(list, "shopNext", false));
        list.ShopPage = 1;
        Assert.Equal(1, PanoramaMenus.PlanListClick(list, "shopNext", false).Index); // clamped
        Assert.Equal(0, PanoramaMenus.PlanListClick(list, "shopPrev", false).Index);
        list.ShopPage = 0;
        Assert.Equal(0, PanoramaMenus.PlanListClick(list, "shopPrev", false).Index); // clamped

        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.ShopTab, 1),
            PanoramaMenus.PlanListClick(list, "shopTab1", false));
        list.ShopPage = 1;
        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.ShopTab, 9),
            PanoramaMenus.PlanListClick(list, "shopTab1", false));
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopTab2", false).Action); // past last tab
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopTabx", false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopTab", false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopWhatever", false).Action);
        // Navigation still works on shop lists.
        Assert.Equal(PanoramaMenus.ListClickAction.Close,
            PanoramaMenus.PlanListClick(list, "listClose", false).Action);
    }

    [Fact]
    public void PlanListClickNavigationAndSelectGates()
    {
        var options = Enumerable.Range(0, 13).Select(i => Option($"Opt {i}")).ToArray();
        options[8] = Option("Opt 8", disabled: true);
        var list = List("Pick", options);
        list.Page = 1;

        Assert.Equal(PanoramaMenus.ListClickAction.Close,
            PanoramaMenus.PlanListClick(list, "listClose", false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Home,
            PanoramaMenus.PlanListClick(list, "listHome", false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Home,
            PanoramaMenus.PlanListClick(list, "listBack", false).Action); // no parent
        list.PrevMenu = List("Parent");
        Assert.Equal(PanoramaMenus.ListClickAction.BackToParent,
            PanoramaMenus.PlanListClick(list, "listBack", false).Action);
        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.Page, 0),
            PanoramaMenus.PlanListClick(list, "listPrev", false));
        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.Page, 2),
            PanoramaMenus.PlanListClick(list, "listNext", false));

        Assert.Equal(new PanoramaMenus.ListClickPlan(PanoramaMenus.ListClickAction.Select, 6),
            PanoramaMenus.PlanListClick(list, "listPick0", false));
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "listPick2", false).Action); // disabled row
        list.Page = 2;
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "listPick1", false).Action); // past last option
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "nonsense", false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "shopAuto", false).Action); // not a shop list

        list.Admin = true;
        list.Page = 0;
        Assert.Equal(PanoramaMenus.ListClickAction.Ignore,
            PanoramaMenus.PlanListClick(list, "listPick0", isAdmin: false).Action);
        Assert.Equal(PanoramaMenus.ListClickAction.Select,
            PanoramaMenus.PlanListClick(list, "listPick0", isAdmin: true).Action);
    }

    [Theory]
    [InlineData(false, PostSelectAction.Close, true, "KeepReplacement")]
    [InlineData(false, PostSelectAction.Nothing, false, "KeepReplacement")]
    [InlineData(true, PostSelectAction.Close, false, "Close")]
    [InlineData(true, PostSelectAction.Nothing, true, "Close")] // classic menu opened
    [InlineData(true, PostSelectAction.Reset, false, "ResetAndRender")]
    [InlineData(true, PostSelectAction.Nothing, false, "Render")]
    public void PlanAfterSelectOutcomes(bool sameActive, PostSelectAction post,
        bool activeMenu, string expected)
        => Assert.Equal(expected,
            PanoramaMenus.PlanAfterSelect(sameActive, post, activeMenu).ToString());

    [Theory]
    [InlineData(false, false, false, false, true, "Ignore")]
    [InlineData(true, true, false, false, true, "Ignore")] // bot
    [InlineData(true, false, true, false, true, "Ignore")] // admin list, not admin
    [InlineData(true, false, true, true, true, "Panorama")]
    [InlineData(true, false, false, false, false, "Classic")]
    [InlineData(true, false, true, true, false, "Classic")]
    public void RouteOpenListOutcomes(bool valid, bool bot, bool adminList,
        bool isAdmin, bool panorama, string expected)
        => Assert.Equal(expected, PanoramaMenus.RouteOpenList(
            valid, bot, adminList, isAdmin, panorama).ToString());

    [Theory]
    [InlineData(true, false, true, true, 0, true)]
    [InlineData(false, false, true, true, 0, false)]
    [InlineData(true, true, true, true, 0, false)] // shop lists never preserve
    [InlineData(true, false, false, true, 0, false)]
    [InlineData(true, false, true, false, 0, false)]
    [InlineData(true, false, true, true, 2, false)] // explicit page wins
    public void ShouldPreserveListPageOutcomes(bool current, bool shopTabs,
        bool sameTitle, bool sameAdmin, int page, bool expected)
        => Assert.Equal(expected, PanoramaMenus.ShouldPreserveListPage(
            current, shopTabs, sameTitle, sameAdmin, page));

    // --- Main-menu dispatch / close / render commit ---

    [Fact]
    public void ExecuteMainClickClosesBeforeDispatchExceptAnchorAndNone()
    {
        var calls = new List<string>();
        PanoramaMenus.MainHandlers Handlers() => new(
            Anchor: () => calls.Add("anchor"), Spend: () => calls.Add("spend"),
            RaceChange: () => calls.Add("race"), Skills: () => calls.Add("skills"),
            Reset: () => calls.Add("reset"), Prestige: () => calls.Add("prestige"),
            RaceInfo: () => calls.Add("info"), Shop: () => calls.Add("shop"),
            Bank: () => calls.Add("bank"), Rank: () => calls.Add("rank"),
            Top: () => calls.Add("top"), Players: () => calls.Add("players"),
            Settings: () => calls.Add("settings"), Help: () => calls.Add("help"),
            Admin: () => calls.Add("admin"));

        PanoramaMenus.ExecuteMainClick(PanoramaMenus.MainAction.Anchor,
            () => calls.Add("close"), Handlers());
        Assert.Equal(new[] { "anchor" }, calls);
        calls.Clear();
        PanoramaMenus.ExecuteMainClick(PanoramaMenus.MainAction.None,
            () => calls.Add("close"), Handlers());
        Assert.Empty(calls);
        calls.Clear();
        PanoramaMenus.ExecuteMainClick(PanoramaMenus.MainAction.CloseOnly,
            () => calls.Add("close"), Handlers());
        Assert.Equal(new[] { "close" }, calls);

        foreach (var (action, name) in new[]
        {
            (PanoramaMenus.MainAction.Spend, "spend"),
            (PanoramaMenus.MainAction.RaceChange, "race"),
            (PanoramaMenus.MainAction.Skills, "skills"),
            (PanoramaMenus.MainAction.Reset, "reset"),
            (PanoramaMenus.MainAction.Prestige, "prestige"),
            (PanoramaMenus.MainAction.RaceInfo, "info"),
            (PanoramaMenus.MainAction.Shop, "shop"),
            (PanoramaMenus.MainAction.Bank, "bank"),
            (PanoramaMenus.MainAction.Rank, "rank"),
            (PanoramaMenus.MainAction.Top, "top"),
            (PanoramaMenus.MainAction.Players, "players"),
            (PanoramaMenus.MainAction.Settings, "settings"),
            (PanoramaMenus.MainAction.Help, "help"),
            (PanoramaMenus.MainAction.Admin, "admin"),
        })
        {
            calls.Clear();
            PanoramaMenus.ExecuteMainClick(action, () => calls.Add("close"), Handlers());
            Assert.Equal(new[] { "close", name }, calls);
        }
    }

    [Fact]
    public void ReleaseViewIsolatesCursorAndHideFailures()
    {
        var calls = new List<string>();
        Assert.False(PanoramaMenus.ReleaseView(false, true,
            () => calls.Add("cursor"), () => calls.Add("hide"),
            _ => calls.Add("cursorError"), _ => calls.Add("hideError")));
        Assert.False(PanoramaMenus.ReleaseView(true, false,
            () => calls.Add("cursor"), () => calls.Add("hide"),
            _ => calls.Add("cursorError"), _ => calls.Add("hideError")));
        Assert.Empty(calls);

        Assert.True(PanoramaMenus.ReleaseView(true, true,
            () => throw new InvalidOperationException("cursor"),
            () => calls.Add("hide"),
            ex => calls.Add("cursorError:" + ex.Message),
            _ => calls.Add("hideError")));
        Assert.Equal(new[] { "cursorError:cursor", "hide" }, calls);

        calls.Clear();
        Assert.True(PanoramaMenus.ReleaseView(true, true,
            () => calls.Add("cursor"),
            () => throw new InvalidOperationException("hide"),
            _ => calls.Add("cursorError"),
            ex => calls.Add("hideError:" + ex.Message)));
        Assert.Equal(new[] { "cursor", "hideError:hide" }, calls);
    }

    [Fact]
    public void IconsForSlotAndCommitRenderPlanStaySlotLocal()
    {
        var icons = new Dictionary<(int, int), string>
        {
            [(1, 0)] = "axe", [(1, 2)] = "bow", [(2, 0)] = "staff"
        };
        Assert.Equal(new Dictionary<int, string> { [0] = "axe", [2] = "bow" },
            PanoramaMenus.IconsForSlot(icons, 1));
        Assert.Empty(PanoramaMenus.IconsForSlot(icons, 9));

        var race = new RaceDefinition { Key = "r", Name = "R" };
        race.Skills.Add(new SkillDefinition { Key = "s0", MaxLevel = 4 });
        race.Skills.Add(new SkillDefinition { Key = "s1", MaxLevel = 4 });
        var view = new PanoramaMenus.View(
            new PlayerSession { CurrentRaceKey = "r", IsLoaded = true }, race, 100f);
        var plan = (new List<PanoramaMenus.RenderOp>(), 7, 3,
            new[] { 1, 2, 3 }, new Dictionary<int, string> { [1] = "new" });
        PanoramaMenus.CommitRenderPlan(view, plan, icons, slot: 1);
        Assert.Equal(7, view.Level);
        Assert.Equal(3, view.Points);
        Assert.Equal(new[] { 1, 2 }, view.Ranks); // truncated to view size
        Assert.Equal("new", icons[(1, 1)]);
        Assert.Equal("staff", icons[(2, 0)]); // other slot untouched
    }

    // --- Damage numbers ---

    [Fact]
    public void PlanHitShieldCriticalAndDamageColors()
    {
        Assert.Null(DamageNumbers.PlanHit(0, false, false, 100));
        Assert.Null(DamageNumbers.PlanHit(-5, true, true, 100));

        var shield = DamageNumbers.PlanHit(40, shield: true, critical: true, 100)!.Value;
        Assert.Equal("-40", shield.Label);
        Assert.Equal(Color.DeepSkyBlue, shield.Color); // shield wins over critical
        Assert.Equal(100f, shield.Size);
        Assert.Equal(24f, shield.HeightOffset);

        var crit = DamageNumbers.PlanHit(40, shield: false, critical: true, 100)!.Value;
        Assert.Equal(Color.Gold, crit.Color);
        Assert.Equal(125f, crit.Size);
        Assert.Equal(0f, crit.HeightOffset);

        Assert.Equal(Color.White, DamageNumbers.PlanHit(35, false, false, 100)!.Value.Color);
        Assert.Equal(Color.Red, DamageNumbers.PlanHit(76, false, false, 100)!.Value.Color);
    }

    [Fact]
    public void ConsumeCriticalOnlyForWeaponHitsOnMarkedTick()
    {
        var numbers = new DamageNumbers();
        numbers.MarkCriticalAt(attacker: 1, victim: 2, tick: 50);
        Assert.False(numbers.ConsumeCritical(1, 2, weaponHit: false, 50)); // mark kept
        Assert.False(numbers.ConsumeCritical(1, 3, weaponHit: true, 50)); // other victim
        Assert.True(numbers.ConsumeCritical(1, 2, weaponHit: true, 50));
        Assert.False(numbers.ConsumeCritical(1, 2, weaponHit: true, 50)); // consumed

        numbers.MarkCriticalAt(1, 2, 50);
        Assert.False(numbers.ConsumeCritical(1, 2, weaponHit: true, 51)); // stale tick
        Assert.False(numbers.ConsumeCritical(1, 2, weaponHit: true, 50)); // still consumed

        numbers.MarkCriticalAt(1, 2, 60);
        numbers.Clear(slot: 1); // per-slot cleanup keeps critical marks
        Assert.True(numbers.ConsumeCritical(1, 2, weaponHit: true, 60));
        numbers.MarkCriticalAt(1, 2, 60);
        numbers.Clear(); // full cleanup drops them
        Assert.False(numbers.ConsumeCritical(1, 2, weaponHit: true, 60));
    }

    [Fact]
    public void PlanHealingPositionLabelAndEyeFallback()
    {
        Assert.Null(DamageNumbers.PlanHealing(0, 0, 0, 0, 0, 0, 64, 100));
        Assert.Null(DamageNumbers.PlanHealing(-3, 0, 0, 0, 0, 0, 64, 100));

        // Pitch 18 aims straight at the 18-degree elevation: fully forward.
        var ahead = DamageNumbers.PlanHealing(25, 10, 20, 30, pitch: 18, yawDegrees: 0,
            viewOffsetZ: 64, size: 100)!.Value;
        Assert.Equal(125f, ahead.X, 3);
        Assert.Equal(20f, ahead.Y, 3);
        Assert.Equal(94f, ahead.Z, 3);
        Assert.Equal("+25", ahead.Label);
        Assert.Equal(72f, ahead.Size, 3);

        var side = DamageNumbers.PlanHealing(25, 10, 20, 30, 18, yawDegrees: 90, 64, 100)!.Value;
        Assert.Equal(10f, side.X, 3);
        Assert.Equal(135f, side.Y, 3);

        // Missing view offset falls back to standing eye height; crouched is kept.
        Assert.Equal(94f, DamageNumbers.PlanHealing(1, 0, 0, 30, 18, 0, 0, 100)!.Value.Z, 3);
        Assert.Equal(94f, DamageNumbers.PlanHealing(1, 0, 0, 30, 18, 0, 1, 100)!.Value.Z, 3);
        Assert.Equal(78f, DamageNumbers.PlanHealing(1, 0, 0, 30, 18, 0, 48, 100)!.Value.Z, 3);

        // Looking steeply up puts the number overhead instead of ahead.
        var overhead = DamageNumbers.PlanHealing(1, 0, 0, 0, pitch: -72, 0, 64, 100)!.Value;
        Assert.Equal(0f, overhead.X, 3);
        Assert.Equal(179f, overhead.Z, 3);
    }

    [Theory]
    [InlineData(true, 0f, 0f, 10f, 20f, 30f)] // healing: exact spot
    [InlineData(false, 0f, 0f, 0f, 10f, 106f)]
    [InlineData(false, 1f, 1f, 20f, 30f, 106f)]
    [InlineData(false, 0.5f, 0.5f, 10f, 20f, 106f)]
    public void DrawPositionJittersOnlyDamageNumbers(bool healing, float jx, float jy,
        float x, float y, float z)
        => Assert.Equal((x, y, z), DamageNumbers.DrawPosition(10, 20, 30, healing, jx, jy));

    [Theory]
    [InlineData(true, 0f, true, 0f)]
    [InlineData(true, 0.5f, true, 30f)]
    [InlineData(true, 0.999f, true, 59.94f)]
    [InlineData(true, 1f, true, null)] // expired
    [InlineData(true, -0.1f, true, null)] // clock skew
    [InlineData(false, 0.5f, true, null)] // disabled
    [InlineData(true, 0.5f, false, null)] // entity gone
    public void RiseHeightBoundaries(bool enabled, float age, bool valid, float? expected)
    {
        var rise = DamageNumbers.RiseHeight(enabled, age, valid);
        if (expected == null) Assert.Null(rise);
        else Assert.Equal(expected.Value, rise!.Value, 3);
    }

    [Theory]
    [InlineData(1, 1, true, false)] // owner sees own number
    [InlineData(2, 1, true, true)]
    [InlineData(2, 1, false, false)] // already invalid: nothing to hide
    public void HideFromViewerOutcomes(int viewer, int owner, bool valid, bool expected)
        => Assert.Equal(expected, DamageNumbers.HideFromViewer(viewer, owner, valid));

    // --- Menu runtime routing ---

    private sealed class RecordingRuntime : MenuRuntime
    {
        internal MenuKind? Kind;
        internal string? Title;
        internal string? SelectKey;
        internal bool HasShow;
        internal readonly WcsDescriptionWasdMenu Menu = Uninit<WcsDescriptionWasdMenu>();

        internal override BaseMenu CreateMenu(MenuKind kind, string title, BasePlugin plugin,
            string? selectKey, Action<CCSPlayerController, PanoramaList>? show)
        {
            Kind = kind;
            Title = title;
            SelectKey = selectKey;
            HasShow = show != null;
            SetField(Menu, "ExitButton", false);
            return Menu;
        }
    }

    [Theory]
    [InlineData("chat", false, "Chat")]
    [InlineData("html", false, "Html")]
    [InlineData("centerhtml", false, "Html")]
    [InlineData("console", false, "Console")]
    [InlineData("wasd", false, "Wasd")]
    [InlineData("garbage", false, "Wasd")]
    [InlineData(null, false, "Wasd")]
    [InlineData("classic:chat", false, "Chat")]
    [InlineData("chat", true, "Panorama")] // show callback wins over style
    public void KindForRouting(string? style, bool hasShow, string expected)
        => Assert.Equal(expected, MenuRuntime.KindFor(style, hasShow).ToString());

    [Fact]
    public void CreateRoutesKindAndSetsExitButtonOnlyForClassic()
    {
        var runtime = new RecordingRuntime();
        var menu = runtime.Create("Title", null!, "chat", "E", null);
        Assert.Equal(MenuRuntime.MenuKind.Chat, runtime.Kind);
        Assert.Equal("Title", runtime.Title);
        Assert.Equal("E", runtime.SelectKey);
        Assert.False(runtime.HasShow);
        Assert.True(menu.ExitButton);

        var panorama = runtime.Create("List", null!, "chat", null, (_, _) => { });
        Assert.Equal(MenuRuntime.MenuKind.Panorama, runtime.Kind);
        Assert.True(runtime.HasShow);
        Assert.False(panorama.ExitButton); // Panorama renders its own close
    }

    // --- WASD description splice decision ---

    [Fact]
    public void SpliceDescriptionGates()
    {
        Assert.Null(WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", null, 0));

        var menu = Uninit<WcsDescriptionWasdMenu>();
        SetField(menu, "Title", "Title");
        var first = Option("First");
        var second = Option("Second");
        SetField(menu, "ItemOptions", new List<ItemOption> { first, second });
        SetField(menu, "Details", new Dictionary<ItemOption, (string?, string?)>());
        Assert.Null(WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", menu, 0));

        menu.SetDescription(second, "desc", "detail");
        Assert.Null(WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", menu, 0));
        Assert.Null(WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", menu, -1));
        Assert.Null(WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", menu, 2));

        var spliced = WcsDescriptionWasdMenuInstance.SpliceDescription("a<br>\nfooter", menu, 1);
        Assert.Equal(
            WcsDescriptionWasdMenuInstance.InsertDescription("a<br>\nfooter", "desc", "detail"),
            spliced);
    }
}

public class PanoramaClickExecutorTests
{
    private static RaceDefinition Race(int skills)
    {
        var race = new RaceDefinition { Key = "r", Name = "R" };
        for (int i = 0; i < skills; i++)
            race.Skills.Add(new SkillDefinition
            { Key = $"s{i}", Name = $"S{i}", MaxLevel = 4, RequiredLevel = 0 });
        return race;
    }

    private static PlayerSession Session(int points = 3)
    {
        var session = new PlayerSession { CurrentRaceKey = "r", IsLoaded = true };
        var progress = session.GetOrCreateRaceProgress("r");
        progress.Level = 5;
        progress.Unused = points;
        return session;
    }

    private sealed class Recorder
    {
        internal readonly List<string> Calls = new();
        internal PanoramaMenus.ClickHandlers Handlers() => new(
            Close: () => Calls.Add("close"),
            ListClick: () => Calls.Add("list"),
            MainClick: () => Calls.Add("main"),
            OpenMain: () => Calls.Add("home"),
            OpenSettings: () => Calls.Add("settings"),
            OpenRefund: () => Calls.Add("refund"),
            SpendAll: () => { Calls.Add("spendAll"); return "all summary"; },
            SpendSkill: i => { Calls.Add($"spend{i}"); return $"spent {i}"; },
            Print: msg => Calls.Add("print:" + msg),
            Render: () => Calls.Add("render"));
    }

    private static PanoramaMenus Menus()
        => new(new SkillHud(), null!, null!, null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, () => { });

    [Fact]
    public void ExecuteClickClosesStaleViewAndCloseButtonWithoutCounting()
    {
        using var menus = Menus();
        var view = new PanoramaMenus.View(Session(), Race(4), deadline: 100f);
        var rec = new Recorder();
        Assert.Equal(PanoramaMenus.ClickOutcome.Closed,
            menus.ExecuteClick(view, "spNext", 10, () => false, rec.Handlers()));
        Assert.Equal(PanoramaMenus.ClickOutcome.Closed,
            menus.ExecuteClick(view, "spClose", 10, () => true, rec.Handlers()));
        Assert.Equal(new[] { "close", "close" }, rec.Calls);
        Assert.Equal(0, menus.Clicks);
        Assert.Equal(100f, view.Deadline); // not refreshed
    }

    [Fact]
    public void ExecuteClickDebouncesThenCountsAndRefreshesDeadline()
    {
        using var menus = Menus();
        var view = new PanoramaMenus.View(Session(), Race(9), deadline: 100f)
        { NextClick = 10.18f };
        var rec = new Recorder();
        Assert.Equal(PanoramaMenus.ClickOutcome.Debounced,
            menus.ExecuteClick(view, "spNext", 10.1f, () => true, rec.Handlers()));
        Assert.Empty(rec.Calls);
        Assert.Equal(0, menus.Clicks);

        Assert.Equal(PanoramaMenus.ClickOutcome.Rendered,
            menus.ExecuteClick(view, "spNext", 10.18f, () => true, rec.Handlers()));
        Assert.Equal(1, menus.Clicks);
        Assert.Equal(1, view.Page);
        Assert.Equal(40.18f, view.Deadline, 3);
        Assert.Equal(10.36f, view.NextClick, 3);
        Assert.Equal(new[] { "render" }, rec.Calls);
    }

    [Fact]
    public void ExecuteClickRoutesListAndMainAndKeepsAdminDeadline()
    {
        using var menus = Menus();
        var rec = new Recorder();
        var list = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
        list.Admin = true;
        var listView = new PanoramaMenus.View(Session(), Race(4), float.PositiveInfinity)
        { List = list };
        Assert.Equal(PanoramaMenus.ClickOutcome.List,
            menus.ExecuteClick(listView, "listPick0", 10, () => true, rec.Handlers()));
        Assert.Equal(float.PositiveInfinity, listView.Deadline); // admin list: no refresh

        var mainView = new PanoramaMenus.View(Session(), Race(4), deadline: 5f) { Main = true };
        Assert.Equal(PanoramaMenus.ClickOutcome.Main,
            menus.ExecuteClick(mainView, "mainShop", 10, () => true, rec.Handlers()));
        Assert.Equal(40f, mainView.Deadline);
        Assert.Equal(new[] { "list", "main" }, rec.Calls);
        Assert.Equal(2, menus.Clicks);
    }

    [Fact]
    public void ExecuteClickSpendNavigationAndIgnore()
    {
        using var menus = Menus();
        var view = new PanoramaMenus.View(Session(), Race(4), deadline: 100f);
        var rec = new Recorder();
        Assert.Equal(PanoramaMenus.ClickOutcome.Ignored,
            menus.ExecuteClick(view, "nonsense", 10, () => true, rec.Handlers()));
        Assert.Equal(PanoramaMenus.ClickOutcome.Home,
            menus.ExecuteClick(view, "spHome", 11, () => true, rec.Handlers()));
        Assert.Equal(PanoramaMenus.ClickOutcome.Classic,
            menus.ExecuteClick(view, "spClassic", 12, () => true, rec.Handlers()));
        // Nothing spent yet: refund is ignored; after spending it routes.
        Assert.Equal(PanoramaMenus.ClickOutcome.Ignored,
            menus.ExecuteClick(view, "spRefund", 13, () => true, rec.Handlers()));
        view.Session.SetSkillLevel("s0", 1);
        Assert.Equal(PanoramaMenus.ClickOutcome.Refund,
            menus.ExecuteClick(view, "spRefund", 14, () => true, rec.Handlers()));
        Assert.Equal(new[] { "home", "close", "settings", "close", "refund" }, rec.Calls);
        Assert.Equal(5, menus.Clicks); // ignored clicks still count
    }

    [Fact]
    public void ExecuteClickSpendsPrintsAndRendersOrClosesWhenStale()
    {
        using var menus = Menus();
        var view = new PanoramaMenus.View(Session(points: 3), Race(4), deadline: 100f);
        var rec = new Recorder();
        Assert.Equal(PanoramaMenus.ClickOutcome.Rendered,
            menus.ExecuteClick(view, "spAdd1", 10, () => true, rec.Handlers()));
        Assert.Equal(PanoramaMenus.ClickOutcome.Rendered,
            menus.ExecuteClick(view, "spAll", 11, () => true, rec.Handlers()));
        Assert.Equal(new[] { "spend1", "print:spent 1", "render",
            "spendAll", "print:all summary", "render" }, rec.Calls);

        // View went stale during the spend: close instead of render.
        int currentCalls = 0;
        rec.Calls.Clear();
        Assert.Equal(PanoramaMenus.ClickOutcome.ClosedAfterSpend,
            menus.ExecuteClick(view, "spAdd0", 12, () => ++currentCalls == 1, rec.Handlers()));
        Assert.Equal(new[] { "spend0", "print:spent 0", "close" }, rec.Calls);

        // Ineligible row (no points) renders without spending or printing.
        var broke = new PanoramaMenus.View(Session(points: 0), Race(4), deadline: 100f);
        rec.Calls.Clear();
        Assert.Equal(PanoramaMenus.ClickOutcome.Rendered,
            menus.ExecuteClick(broke, "spAdd0", 13, () => true, rec.Handlers()));
        Assert.Equal(new[] { "render" }, rec.Calls);
    }

    [Theory]
    [InlineData(true, false, false, false, false, false, true, true, 4, "BlockedByFailure")]
    [InlineData(true, true, false, false, true, true, false, false, 0, "AlreadyOpen")]
    [InlineData(false, true, false, false, false, true, true, true, 0, "Open")] // main needs no skills
    [InlineData(false, true, false, false, false, false, true, true, 0, "CannotOpen")]
    [InlineData(false, true, false, true, false, false, true, true, 0, "Open")] // list
    [InlineData(false, true, false, false, false, false, false, true, 4, "CannotOpen")]
    [InlineData(true, true, true, true, false, false, true, true, 4, "Open")] // list reopen
    public void PlanOpenScreenOutcomes(bool existing, bool available, bool existingList,
        bool hasList, bool existingMain, bool main, bool loaded, bool raceFound,
        int skills, string expected)
        => Assert.Equal(expected, PanoramaMenus.PlanOpenScreen(existing, available,
            existingList, hasList, existingMain, main, loaded, raceFound, skills).ToString());

    [Fact]
    public void NewViewArmsDeadlineAndDebounce()
    {
        var session = Session();
        var race = Race(2);
        var spend = PanoramaMenus.NewView(session, race, main: false, list: null, now: 10);
        Assert.False(spend.Main);
        Assert.Null(spend.List);
        Assert.Equal(40f, spend.Deadline);
        Assert.Equal(10.18f, spend.NextClick, 3);
        Assert.Equal("spWindow", spend.Window);

        var admin = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
        admin.Admin = true;
        var listView = PanoramaMenus.NewView(session, race, main: false, admin, now: 10);
        Assert.Equal(float.PositiveInfinity, listView.Deadline);
        Assert.Equal("listWindow", listView.Window);
    }

    // --- List click / open executors ---

    private static void SetField(object target, string name, object? value)
    {
        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField");
            if (field != null) { field.SetValue(target, value); return; }
        }
        throw new MissingFieldException(target.GetType().Name, name);
    }

    private static PanoramaList BareList(params ItemOption[] options)
    {
        var list = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
        SetField(list, "ItemOptions", options.ToList());
        SetField(list, "Sent", new Dictionary<string, string>());
        return list;
    }

    private static ItemOption Opt(string text, PostSelectAction post = PostSelectAction.Close)
        => new(text, DisableOption.None, (_, _) => { }) { PostSelectAction = post };

    [Fact]
    public void ExecuteListClickAppliesPageTabAndNavigation()
    {
        var list = BareList(Opt("A"));
        var calls = new List<string>();
        var handlers = new PanoramaMenus.ListClickHandlers(
            ShopControl: i => calls.Add($"control{i}"),
            Render: () => calls.Add($"render page={list.Page} shop={list.ShopPage}"),
            SelectShopTab: i => calls.Add($"tab{i}"),
            Close: () => calls.Add("close"),
            Home: () => calls.Add("home"),
            BackToParent: () => calls.Add("back"),
            Select: i => { calls.Add($"select{i}"); return (true, false); });

        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Ignore, -1), list, handlers));
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.ShopControl, 1), list, handlers));
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.ShopPage, 2), list, handlers));
        Assert.Equal(2, list.ShopPage);
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Page, 3), list, handlers));
        Assert.Equal(3, list.Page);
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.ShopTab, 9), list, handlers));
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.BackToParent, -1), list, handlers));
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Home, -1), list, handlers));
        Assert.Null(PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Close, -1), list, handlers));
        Assert.Equal(new[] { "control1", "render page=0 shop=2", "render page=3 shop=2",
            "tab9", "back", "home", "close" }, calls);
    }

    [Fact]
    public void ExecuteListClickAfterSelectOutcomes()
    {
        var calls = new List<string>();
        PanoramaMenus.ListClickHandlers Handlers(bool same, bool activeMenu) => new(
            ShopControl: _ => { }, Render: () => calls.Add("render"),
            SelectShopTab: _ => { }, Close: () => calls.Add("close"),
            Home: () => { }, BackToParent: () => { },
            Select: i => { calls.Add($"select{i}"); return (same, activeMenu); });

        var closeList = BareList(Opt("A", PostSelectAction.Close));
        Assert.Equal(PanoramaMenus.AfterSelectAction.Close, PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Select, 0), closeList, Handlers(true, false)));
        Assert.Equal(new[] { "select0", "close" }, calls);

        calls.Clear();
        var resetList = BareList(Opt("A", PostSelectAction.Reset));
        resetList.Page = 2;
        Assert.Equal(PanoramaMenus.AfterSelectAction.ResetAndRender,
            PanoramaMenus.ExecuteListClick(
                new(PanoramaMenus.ListClickAction.Select, 0), resetList, Handlers(true, false)));
        Assert.Equal(0, resetList.Page);
        Assert.Equal(new[] { "select0", "render" }, calls);

        calls.Clear();
        var keepList = BareList(Opt("A", PostSelectAction.Nothing));
        Assert.Equal(PanoramaMenus.AfterSelectAction.KeepReplacement,
            PanoramaMenus.ExecuteListClick(
                new(PanoramaMenus.ListClickAction.Select, 0), keepList, Handlers(false, true)));
        Assert.Equal(new[] { "select0" }, calls); // replacement never closed/rendered

        calls.Clear();
        Assert.Equal(PanoramaMenus.AfterSelectAction.Render, PanoramaMenus.ExecuteListClick(
            new(PanoramaMenus.ListClickAction.Select, 0), keepList, Handlers(true, false)));
        Assert.Equal(new[] { "select0", "render" }, calls);
    }

    [Fact]
    public void ExecuteOpenListRoutesAndFailureFallback()
    {
        var calls = new List<string>();
        PanoramaMenus.OpenListHandlers Handlers(bool opens, bool panorama) => new(
            Classic: () => calls.Add("classic"),
            Open: () => { calls.Add("open"); return opens; },
            UsesPanorama: () => panorama,
            Unavailable: () => calls.Add("unavailable"));

        var list = BareList(Opt("A"));
        list.Sent["stale"] = "x";
        list.Page = 0;

        Assert.Equal(PanoramaMenus.OpenListOutcome.Ignored, PanoramaMenus.ExecuteOpenList(
            PanoramaMenus.OpenListRoute.Ignore, list, null, Handlers(true, true)));
        Assert.Empty(calls);
        Assert.Equal(PanoramaMenus.OpenListOutcome.Classic, PanoramaMenus.ExecuteOpenList(
            PanoramaMenus.OpenListRoute.Classic, list, null, Handlers(true, true)));
        Assert.Equal(new[] { "classic" }, calls);
        Assert.Single(list.Sent); // classic route keeps the cache

        calls.Clear();
        Assert.Equal(PanoramaMenus.OpenListOutcome.Opened, PanoramaMenus.ExecuteOpenList(
            PanoramaMenus.OpenListRoute.Panorama, list, preservedPage: 2, Handlers(true, true)));
        Assert.Equal(2, list.Page);
        Assert.Empty(list.Sent); // fresh cache for the Panorama open
        Assert.Equal(new[] { "open" }, calls);

        calls.Clear();
        Assert.Equal(PanoramaMenus.OpenListOutcome.ClassicAfterFailure,
            PanoramaMenus.ExecuteOpenList(PanoramaMenus.OpenListRoute.Panorama,
                list, null, Handlers(opens: false, panorama: false)));
        Assert.Equal(new[] { "open", "classic" }, calls);

        calls.Clear();
        Assert.Equal(PanoramaMenus.OpenListOutcome.Unavailable,
            PanoramaMenus.ExecuteOpenList(PanoramaMenus.OpenListRoute.Panorama,
                list, null, Handlers(opens: false, panorama: true)));
        Assert.Equal(new[] { "open", "unavailable" }, calls);
    }

    // --- Damage-number gates and list pruning ---

    [Theory]
    [InlineData(10, true, true, false, true, true, true)]
    [InlineData(0, true, true, false, true, true, false)]
    [InlineData(10, false, true, false, true, true, false)] // bot/invalid attacker
    [InlineData(10, true, false, false, true, true, false)]
    [InlineData(10, true, true, true, true, true, false)] // self-damage
    [InlineData(10, true, true, false, false, true, false)] // opted out
    [InlineData(10, true, true, false, true, false, false)] // no victim pawn
    public void CanShowHitGates(int damage, bool attackerOk, bool victimValid,
        bool selfHit, bool visible, bool hasOrigin, bool expected)
        => Assert.Equal(expected, DamageNumbers.CanShowHit(
            damage, attackerOk, victimValid, selfHit, visible, hasOrigin));

    [Theory]
    [InlineData(10, true, false, true, true, true)]
    [InlineData(0, true, false, true, true, false)]
    [InlineData(10, false, false, true, true, false)]
    [InlineData(10, true, true, true, true, false)] // bot
    [InlineData(10, true, false, false, true, false)] // opted out
    [InlineData(10, true, false, true, false, false)] // no pawn
    public void CanShowHealingGates(int amount, bool valid, bool bot,
        bool visible, bool hasPawn, bool expected)
        => Assert.Equal(expected, DamageNumbers.CanShowHealing(
            amount, valid, bot, visible, hasPawn));

    [Fact]
    public void PruneNumbersRisesLiveAndRemovesExpiredBackToFront()
    {
        var active = new List<string> { "old", "rising", "gone", "fresh" };
        var calls = new List<string>();
        DamageNumbers.PruneNumbers(active,
            n => n switch { "rising" => 30f, "fresh" => 0f, _ => null },
            (n, rise) => calls.Add($"rise {n} {rise}"),
            n => calls.Add($"remove {n}"));
        Assert.Equal(new[] { "rise fresh 0", "remove gone", "rise rising 30", "remove old" }, calls);
        Assert.Equal(new[] { "rising", "fresh" }, active);
    }

    [Fact]
    public void RemoveNumbersKeepsOtherOwners()
    {
        var active = new List<(int Owner, string Name)>
            { (1, "a"), (2, "b"), (1, "c") };
        var removed = new List<string>();
        DamageNumbers.RemoveNumbers(active, n => n.Owner == 1, n => removed.Add(n.Name));
        Assert.Equal(new[] { "c", "a" }, removed); // back-to-front
        Assert.Equal(new[] { (2, "b") }, active);
        DamageNumbers.RemoveNumbers(active, _ => true, n => removed.Add(n.Name));
        Assert.Empty(active);
    }
}
