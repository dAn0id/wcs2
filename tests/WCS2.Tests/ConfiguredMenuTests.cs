using System.Xml.Linq;
using System.Text.Json;
using WCS2.Menus;
using WCS2.Core;
using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    private sealed class Folder : IDisposable
    {
        public string FullName { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(FullName, true);
    }

    private static string MenuDir()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        return Path.Combine(root!.FullName, "src/WCS2/configs");
    }

    private static void PutPage(string root, string id, params MenuButton[] entries)
    {
        Directory.CreateDirectory(Path.Combine(root, "menus"));
        File.WriteAllText(Path.Combine(root, "menus", id + ".json"),
            JsonSerializer.Serialize(new MenuPage(1, id, id, entries), JsonSerializerOptions.Web));
    }

    [Fact]
    public void CardSummariesFitWithoutSplittingWordsOrUnicode()
    {
        Assert.Empty(WcsMenuService.CardSummary(null, 72));
        Assert.Equal("Extra health", WcsMenuService.CardSummary(" Extra\n health ", 72));
        Assert.Equal("Extra health\u2026", WcsMenuService.CardSummary("Extra health on spawn", 15));
        Assert.Equal("abc\U0001F600\u2026", WcsMenuService.CardSummary("abc\U0001F600def", 5));
    }

    [Theory]
    [InlineData("Change Race", "sidebar")]
    [InlineData("Skills", "hero_4")]
    [InlineData("Shop", "sidebar")]
    [InlineData("Prestige", "hero_2")]
    [InlineData("Player Profile", "banner")]
    [InlineData("Level Bank", "banner")]
    [InlineData("Settings & Commands", "hero_3")]
    public void DashboardOpensRealPanels(string label, string layout)
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        Assert.True(menus.OpenHome(Player));
        var home = Page;
        PanoramaMenus.BuildListRenderPlan(1, home, new());
        Click(label);
        Assert.Same(home, Page.PrevMenu);
        Assert.Equal(layout, Page.Layout);
        var plan = PanoramaMenus.BuildListRenderPlan(1, Page, new());
        Assert.NotEmpty(Page.ItemOptions);
        if (label == "Change Race")
        {
            Assert.Equal("All Races", Page.ShopTabs![0]);
            Assert.Equal("CURRENT", Page.Cards[Option("Human Alliance")].Badge);
            Assert.Null(Page.AutoBuy);
            Assert.Null(Page.Rebuy);
            Assert.Contains(plan, op => op.Id == "shopLabel0" && op.Text == "All Races");
        }
        if (layout == "hero_4")
        {
            var race = registry.GetRace(session.CurrentRaceKey)!;
            var option = Option(race.Skills[0].Name);
            var expected = race.Skills[0].Description;
            Assert.False(string.IsNullOrWhiteSpace(expected));
            int slot = Page.ItemOptions.IndexOf(option);
            Assert.Contains(plan, op => op.Id == $"listSummary{slot}" && op.Text == expected);
            Assert.Contains(($"listPick{slot}", "ui_summary"), PanoramaMenus.MenuClasses(Page, menus.Catalog.Settings));
        }
        var flags = PanoramaMenus.MenuClasses(Page, menus.Catalog.Settings);
        Assert.Contains(("listWindow", "ui_" + layout), flags);
        Assert.DoesNotContain(("listWindow", "ui_no_footer"), flags);
        if (label == "Player Profile")
        {
            Click("Human Alliance");
            Assert.Equal("dashboard", Page.Layout);
            Assert.Equal(6, Page.ItemOptions.Count);
        }
        if (label == "Settings & Commands")
        {
            Click("Settings");
            Assert.Equal("split", Page.Layout);
        }
    }

    [Fact]
    public async Task StatisticsReadOnlyViewsUseDatabaseRowsAndActualRank()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        async Task<StatsView> Loaded(string layout)
        {
            Assert.Equal(layout, Page.Layout);
            Assert.Empty(Page.ItemOptions);
            for (int i = 0; i < 200 && Page.BeforeRender != null; i++)
            {
                await Task.Delay(5);
                Page.BeforeRender?.Invoke();
            }
            Assert.Null(Page.BeforeRender);
            Assert.DoesNotContain("unavailable", Page.Context!);
            return Assert.IsType<StatsView>(Page.Stats);
        }
        menus.ShowTopPlayers(Player);
        Assert.Empty((await Loaded("stats_top")).Lines);
        saves.Overall.Add(new() { Name = "Leader", TotalLevel = 100 });
        saves.Overall.Add(new() { Name = "Tester", SteamId = session.SteamId, TotalLevel = 50 });
        menus.QueryLimiter.Reset(); // simulate the M16 cooldown having elapsed
        menus.ShowTopPlayers(Player);
        var overall = await Loaded("stats_top");
        Assert.True(overall.Lines[1].Self);
        Assert.Equal(50, overall.Lines[1].Percent);
        saves.ByRace.Add(new() { Name = "Tester", SteamId = session.SteamId, Level = 0, Prestige = 2 });
        menus.QueryLimiter.Reset(); // simulate the M16 cooldown having elapsed
        menus.ShowTopPlayersByRace(Player,session.CurrentRaceKey);
        Assert.Equal(0, Assert.Single((await Loaded("stats_top")).Lines).Percent);
        menus.ShowMyRank(Player);
        var rank = await Loaded("stats_rank");
        Assert.Equal("#4", rank.Metrics[0].Value);
        Assert.Equal(6, rank.Lines.Length);
        Assert.All(rank.Lines, line => Assert.Empty(line.Note));
    }

    [Fact]
    public void SessionViewRendersLiveBarsAndClearsEmptySlots()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        progression.OnRoundStart(true);
        Assert.Empty(session.MapSession.Samples());
        progression.OnRoundStart();
        session.MapSession.RecordXpAward(123,1);
        menus.SessionView(Player);
        Assert.Equal("stats_session", Page.Layout);
        var ops = PanoramaMenus.BuildListRenderPlan(1, Page, new());
        Assert.Contains(ops, op => op.Id == "chartValue0" && op.Text == "123");
        Assert.Contains(ops, op => op.Id == "chartSlot1" && op.Flag == "absent" && op.On);
        Assert.Contains(("chartBar0", "ui_pct_100"), PanoramaMenus.MenuClasses(Page, menus.Catalog.Settings));
        Assert.Empty(Page.ItemOptions);
    }

    [Fact]
    public void DashboardRoutesAdminAndProtectsRootTools()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Assert.Equal("admin_hub", Page.Layout);
        Assert.NotEqual(CS2MenuManager.API.Enum.DisableOption.None, Option("Updates").DisableOption);
        Click("Players");
        Assert.Equal("admin_roster", Page.Layout);
        Click("All Online Players");
        Assert.Equal("admin_grants", Page.Layout);
        Click("Give +1 Level");
        Assert.Equal("admin_confirm", Page.Layout);
        Click("Cancel");
        Assert.Equal("admin_grants", Page.Layout);
        menus.OpenAdminMenu(Player);
        Click("Players");
        Click("Player1");
        Assert.Equal("admin_player", Page.Layout);
        Click("Bank & Money");
        foreach (var amount in AdminGrantCommand.MoneyPresets)
            Assert.Single(Page.ItemOptions, option => option.Text == $"Give ${amount}");
        menus.OpenAdminMenu(Player);
        Click("Players");
        Click("Player1");
        Click("Reset Skills");
        Assert.Equal("admin_confirm", Page.Layout);
        screen.Admin = false;
        Assert.NotEqual(PanoramaMenus.ListClickAction.Select, PanoramaMenus.PlanListClick(Page,"listPick2",false).Action);
    }

    [Fact]
    public void SessionChartIncludesCurrentRoundAndResets()
    {
        var stats = new MapSessionStats();
        for (int i = 1; i <= 14; i++)
        {
            stats.StartRound();
            stats.RecordXpAward(i, 0);
        }
        Assert.Equal(Enumerable.Range(3,12).Select(i => (i,i)), stats.Samples());
        stats.Reset();
        Assert.Empty(stats.Samples());
        Assert.Equal(0, StatsView.Percent(1,0));
    }

    [Fact]
    public void TwoRefundsThenBackRestoreSkillsAndReleaseTileLayout()
    {
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 35;
        session.CurrentProgress.Unused = 3;
        foreach (var skill in race.Skills) session.SetSkillLevel(skill.Key, skill.MaxLevel);
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        Assert.True(menus.OpenHome(Player));
        var active = new HashSet<(string Id, string Name)>();
        void Render(string layout)
        {
            PanoramaMenus.BuildListRenderPlan(1, Page, new());
            var target = PanoramaMenus.MenuClasses(Page, menus.Catalog.Settings);
            PanoramaMenus.SyncClasses(active, target, (_, _, _) => { });
            Assert.Contains(("listWindow", "ui_" + layout), active);
            if (layout != "tiles") Assert.DoesNotContain(("listWindow", "ui_tiles"), active);
        }

        Click("Skills");
        Render("hero_4");
        Click("Refund a Skill Point");
        Render("tiles");
        Click(race.Skills[0].Name);
        Click(race.Skills[0].Name);
        Render("tiles");
        Assert.Equal(PanoramaMenus.ListClickAction.BackToParent,
            PanoramaMenus.PlanListClick(Page, "listBack", false).Action);
        Assert.IsType<PanoramaList>(Page.PrevMenu).Reopen!();
        Render("hero_4");
        Assert.Equal("6 / 8", Page.Details[Option(race.Skills[0].Name)]);
        Assert.Equal(2, session.CurrentProgress.SpendablePoints(race));
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Render("admin_hub");
        Assert.True(menus.OpenHome(Player));
        Render("hero_3");
        Assert.Contains("30 / 32", Page.Details[Option("Skills")]);
    }

    [Fact]
    public void MaxedHumanKeepsSurplusAndUsesPanorama()
    {
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 35;
        session.CurrentProgress.Unused = 3;
        foreach (var skill in race.Skills) session.SetSkillLevel(skill.Key, skill.MaxLevel);
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        Assert.True(menus.OpenHome(Player));
        var home = Page;
        PanoramaMenus.BuildListRenderPlan(1, home, new());
        Assert.Equal("hero_3", home.Layout);
        Assert.True(home.HideFooter);
        Assert.Equal("32 / 32  ·  MAX", home.Details[Option("Skills")]);
        Assert.Equal(6, PanoramaMenus.ListIndex("listPick6",0,home.ItemOptions.Count,home.Capacity));
        Click("Skills");
        Assert.Equal("hero_4",Page.Layout);
        Assert.All(Page.ItemOptions.Take(5), o =>
            Assert.NotEqual(CS2MenuManager.API.Enum.DisableOption.None, o.DisableOption));
        Assert.True(menus.OpenHome(Player));
        home = Page;
        Click("Settings & Commands");
        Assert.Same(home, Page.PrevMenu);
        Click("Skills");
        Click("Spend Skills");
        Assert.Equal("hero_4",Page.Layout);

        var plan = PanoramaMenus.BuildRenderPlan(race, session, false, 0, new Dictionary<int, string>(), false, false, false);
        Assert.Equal(0, plan.Points);
        Assert.Contains(plan.Ops, x => x.Id == "spAll" && x.Flag == "blocked" && x.On);
        Assert.False(PanoramaMenus.PlanSpendClick("spAll", 0, race, session).SpendAll);
        Assert.Equal(-1, PanoramaMenus.PlanSpendClick("spAdd0", 0, race, session).SkillIndex);
        Assert.Equal(PanoramaMenus.SpendAction.Refund, PanoramaMenus.PlanSpendClick("spRefund", 0, race, session).Action);
        Assert.Equal(3, session.UnusedPoints);

        Assert.True(progression.TryRefundSkill(Player, race.Skills[0].Key, out _));
        Assert.Equal(4, session.UnusedPoints);
        Assert.Equal(1, session.CurrentProgress.SpendablePoints(race));
        Assert.False(PanoramaMenus.PlanSpendClick("spAll", 0, race, session).SpendAll);
        Assert.Equal(0, PanoramaMenus.PlanSpendClick("spAdd0", 0, race, session).SkillIndex);
    }

    [Fact]
    public void PlayerInfoUsesRealListAndNavigation()
    {
        var pages = MenuCatalog.Load(MenuDir());
        Assert.Empty(pages.Issues);
        Assert.True(menus.InstallMenus(pages));
        menus.OpenPlayerInfoMenu(Player);
        Click("Player information");
        var first = Page;
        Click("More statistics");
        Assert.Same(first, Page.PrevMenu);
        Assert.Equal("Statistics", Page.Title);
        Click("Back");
        Assert.Same(first, Page);
    }

    [Fact]
    public void ReloadRebindsRowsAndKeepsLastGoodPages()
    {
        using var temp = new Folder();
        var dir = temp.FullName;
        var link = new MenuButton("more","More","open_menu","stats");
        var rank = new MenuButton("rank","Rank","show_rank");
        PutPage(dir,"root",rank,link);
        PutPage(dir,"stats",new MenuButton("back","Back","back"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        Assert.True(menus.OpenConfigured(Player,"root"));
        var stale = Option("More");
        PutPage(dir,"root",link with { Target = "next", Label = "Next" },rank);
        var invalid = MenuCatalog.Load(dir);
        Assert.Contains(invalid.Issues, x => x.File == "menus/root.json" && x.Field == "entries[0]");
        Assert.False(menus.InstallMenus(invalid));
        Click("More");
        Assert.Equal("stats",Page.Title);
        PutPage(dir,"next",new MenuButton("back","Back","back"));
        var report = RaceRegistry.ValidateConfigDirectory(dir, [], []);
        Assert.DoesNotContain(report.Issues, issue => issue.File.StartsWith("menus/"));
        Assert.False(menus.Catalog.Pages.ContainsKey("next"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        Assert.True(menus.OpenConfigured(Player,"root"));
        stale.OnSelect!(Player,stale);
        Assert.Equal("root",Page.Title);
        Assert.Equal("Next",Page.ItemOptions[0].Text);
        Click("Next");
        Assert.Equal("next",Page.Title);
        Click("Back");
        Assert.Equal("root",Page.Title);
    }

    [Fact]
    public void RejectsCyclesAndUnregisteredActions()
    {
        using var temp = new Folder();
        var dir = temp.FullName;
        PutPage(dir,"root",new MenuButton("x","X","open_menu","root"));
        Assert.False(MenuCatalog.Load(dir).Valid);
        PutPage(dir,"root",new MenuButton("x","X","quit"));
        Assert.False(MenuCatalog.Load(dir).Valid);
        Assert.False(menus.OpenConfigured(Player,"root"));
    }

    private static void Enable(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "ui.json"), """{"uiVersion":2,"main":"root"}""");
    }

    [Fact]
    public void UpgradeSeedsMissingPagesOnlyAndDefaultLocalizesHome()
    {
        using var temp = new Folder();
        var defaults = Path.Combine(temp.FullName, "defaults/configs");
        Directory.CreateDirectory(Path.Combine(defaults, "menus"));
        foreach (var file in Directory.GetFiles(Path.Combine(MenuDir(), "menus")))
            File.Copy(file, Path.Combine(defaults, "menus", Path.GetFileName(file)));
        File.Copy(Path.Combine(MenuDir(), "ui.json"), Path.Combine(defaults, "ui.json"));
        registry.EnsureConfigsSeeded(temp.FullName);
        var dir = Path.Combine(temp.FullName, "configs");
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        Assert.Equal(2, menus.Catalog.Settings.UiVersion);
        Assert.True(menus.OpenHome(Player));
        PutPage(dir, "profile", new MenuButton("back", "Custom", "back"));
        registry.EnsureConfigsSeeded(temp.FullName);
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        var ui = Path.Combine(dir, "ui.json");
        File.WriteAllText(ui, File.ReadAllText(ui).Replace("\"dashboard\": true", "\"dashboard\": false"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        screen.Locale = "de";
        Assert.True(menus.OpenHome(Player));
        Assert.Contains("Player1", Page.Title);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Administration");
        Click("Spielerinfos");
        Click("Profil");
        Click("Custom");
        Assert.Equal("Spielerinfos", Page.Title);
    }

    [Fact]
    public void StaleDisabledAndUnauthorizedEntriesCannotDispatch()
    {
        using var temp = new Folder();
        var dir = temp.FullName;
        var link = new MenuButton("one","One","open_menu","next");
        PutPage(dir,"root",link with { AdminOnly = true },
            link with { Id = "disabled", Label = "Disabled", Disabled = true },
            link with { Id = "hidden", Visible = false });
        PutPage(dir,"next",new MenuButton("back","Back","back"));
        screen.Admin = true;
        Assert.True(menus.InstallMenus(MenuCatalog.Load(dir)));
        Assert.True(menus.OpenConfigured(Player,"root"));
        Assert.Equal(2,Page.ItemOptions.Count);
        var disabled = Option("Disabled");
        disabled.OnSelect!(Player,disabled);
        screen.Admin = false;
        Click("One");
        Assert.Equal("root",Page.Title);
        screen.Admin = true;
        Click("One");
        Click("Back");
        Click("One");
        Assert.Equal("root",Page.Title);
        game.Now += 1;
        menus.ForgetMenu(1);
        Click("One");
        Assert.Equal("root",Page.Title);
    }

    [Fact]
    public void PagesResetAllVisualsAndClickBindingsIndependently()
    {
        using var temp = new Folder();
        Enable(temp.FullName);
        var entries = Enumerable.Range(0,7).Select(i => new MenuButton("item"+i,"Item"+i,"open_menu","next")).ToArray();
        entries[0] = entries[0] with { Icon = "unknown", Active = true, Selected = true, Progress = 65, Color = "red" };
        PutPage(temp.FullName,"root",entries);
        PutPage(temp.FullName,"next",new MenuButton("back","Back","back"));
        var catalog = MenuCatalog.Load(temp.FullName);
        Assert.Single(catalog.Issues);
        Assert.True(menus.InstallMenus(catalog));
        Assert.True(menus.OpenHome(Player));
        var ui = catalog.Settings;
        var flags = PanoramaMenus.MenuClasses(Page,ui);
        Assert.Contains(("listPick0","ui_step_6"),flags);
        var other = PanoramaMenus.MenuClasses(Page,ui);
        var icons = new Dictionary<(int,int),string>();
        var plan = PanoramaMenus.BuildListRenderPlan(1,Page,icons);
        Assert.Contains(plan, op => op.Flag == "ui_icon_info" && op.On);
        PanoramaMenus.BuildListRenderPlan(2,Page,icons);
        Page.Page = 1;
        Click("Item0");
        Assert.Equal("root",Page.Title);
        var writes = new List<string>();
        var next = PanoramaMenus.MenuClasses(Page,ui);
        PanoramaMenus.SyncClasses(flags,next,(_,name,on) => { if (!on) writes.Add(name); });
        Assert.Contains("ui_selected",writes);
        Assert.Contains("ui_active",writes);
        Assert.Contains("ui_red",writes);
        Assert.Contains(("listPick0","ui_red"),other);
        PanoramaMenus.SyncClasses(flags,next,(_,_,_) => Assert.Fail("Unchanged state"));
        plan = PanoramaMenus.BuildListRenderPlan(1,Page,icons);
        Assert.Contains(plan, op => op.Flag == "ui_icon_info" && !op.On);
        Assert.Equal("ui_icon_info",icons[(2,0)]);
        Assert.Contains(plan, op => op.Id == "listName1" && op.Text == "");
        Click("Item6");
        Assert.Equal("next",Page.Title);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("""{"schemaVersion":1,"id":"x","title":"X","entries":[null]}""")]
    [InlineData("""{"schemaVersion":1,"id":"x","title":"X","entries":[{"id":"a","label":"A","action":"help","command":"quit"}]}""")]
    [InlineData("""{"schemaVersion":1,"id":"x","title":"X","entries":[{"id":"a","label":"{invalid}","action":"help"}]}""")]
    public void ValidationReportsFileWithoutChangingIt(string json)
    {
        using var temp = new Folder();
        var dir = Directory.CreateDirectory(Path.Combine(temp.FullName, "menus"));
        var file = Path.Combine(dir.FullName,"invalid.json");
        File.WriteAllText(file,json);
        var result = RaceRegistry.ValidateConfigDirectory(temp.FullName,[],[]);
        Assert.Contains(result.Issues,i => i.File == "menus/invalid.json" && i.Severity == ConfigValidationSeverity.Error);
        Assert.Equal(json,File.ReadAllText(file));
    }

    [Fact]
    public void TwoSessionsAndReusedSlotCannotShareCallbacks()
    {
        using var temp = new Folder();
        PutPage(temp.FullName, "root", new MenuButton("info", "{player.name}", "open_menu", "next"));
        PutPage(temp.FullName, "next", new MenuButton("back", "Back", "back"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        progression.AttachSession(2, 102, false, "Two", false, s => s.IsLoaded = true);
        Assert.True(menus.OpenConfigured(Player, "root"));
        var first = Option("Player1");
        Assert.True(menus.OpenConfigured(game.Victim, "root"));
        var second = Option("Player2");
        first.OnSelect!(game.Victim, first);
        Assert.Equal("root", Page.Title);
        game.Replaced = true;
        second.OnSelect!(game.Victim, second);
        Assert.Equal("root", Page.Title);
        first.OnSelect!(Player, first);
        Assert.Equal("next", Page.Title);
    }

    [Fact]
    public void OfflineRaceBuilderEmbedsEveryMenuPortrait()
    {
        var root = Path.GetFullPath(Path.Combine(MenuDir(), "../../.."));
        var html = File.ReadAllText(Path.Combine(root, "src/WCS2/configs/races/wcs2-race-builder.html"));
        const string prefix = "const RACE_ICONS = ";
        int start = html.IndexOf(prefix, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += prefix.Length;
        using var portraits = JsonDocument.Parse(html[start..html.IndexOf("};", start, StringComparison.Ordinal)] + "}");
        var keys = MenuIcons.Keys.Where(k => k.StartsWith("race_", StringComparison.Ordinal)).ToArray();
        Assert.Contains("race_custom", keys);
        Assert.Equal(keys.Length, portraits.RootElement.EnumerateObject().Count());
        foreach (var key in keys)
        {
            var svg = File.ReadAllBytes(Path.Combine(root, "hud/panorama/images/custom_game/wcs2_ui", key + ".svg"));
            Assert.Equal(svg, portraits.RootElement.GetProperty(key).GetBytesFromBase64());
        }
    }

    [Fact]
    public void PreparedWorkshopLayoutsFitWithoutOverlappingOrChangingDefaultCapacity()
    {
        var hud = Path.GetFullPath(Path.Combine(MenuDir(), "../../../hud"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(hud, "menu-contract.json")));
        var xml = XDocument.Load(Path.Combine(hud, "panorama/layout/custom_game/wcs2_menus_v2.xml"));
        var css = File.ReadAllText(Path.Combine(hud, "panorama/styles/custom_game/wcs2_menus_v2.css"));
        var layouts = doc.RootElement.GetProperty("preparedLayouts");
        Assert.Equal(20, layouts.EnumerateObject().Count());
        Assert.DoesNotContain("right-wrap", css);
        Assert.Contains(".ListWindow .Rows { flow-children: none;", css);
        for (int i = 0; i < 6; i++)
        {
            Assert.Contains($".ui_tiles .Slot{i} {{ margin-left: {347*(i%2)}px; margin-top: {138*(i/2)}px;", css);
            Assert.Contains($".ListWindow .Slot{i} {{ margin-left: 0px; margin-top: {72*i}px;", css);
        }
        Assert.Equal(12, layouts.EnumerateObject().Count(p => p.Name.StartsWith("admin_", StringComparison.Ordinal)));
        Assert.Contains(".ListItem.Slot6, .ListItem .SlotBadge { visibility: collapse;", css);
        Assert.Contains(".ui_hero_3 .Slot6.ui_extra { visibility: visible;", css);
        foreach (var layout in layouts.EnumerateObject())
        {
            Assert.Contains(".ui_" + layout.Name + " ", css);
            int capacity = PanoramaList.CapacityFor(layout.Name);
            Assert.Equal(layout.Value.GetArrayLength(), capacity);
            for (int i = 0; i < capacity; ++i)
                Assert.Equal(capacity + i, PanoramaMenus.ListIndex($"listPick{i}", 1, 2 * capacity, capacity));
            Assert.Equal(-1, PanoramaMenus.ListIndex($"listPick{capacity}", 0, capacity + 1, capacity));
            var boxes = new List<(int X, int Y, int Right, int Bottom)>();
            foreach (var rect in layout.Value.EnumerateArray())
            {
                int i = boxes.Count;
                var button = xml.Descendants("Button").Single(b => (string?)b.Attribute("id") == $"listPick{i}");
                Assert.Equal($"ListItem Slot{i}", (string?)button.Attribute("class"));
                foreach (var field in new[] { "Name", "Detail", "Badge" })
                    Assert.Contains(button.Elements("Label"), e => (string?)e.Attribute("id") == $"list{field}{i}"
                        && (string?)e.Attribute("text") == "{s:text}");
                int x = rect[0].GetInt32(), y = rect[1].GetInt32(), w = rect[2].GetInt32(), h = rect[3].GetInt32();
                Assert.InRange(w, 1, 694);
                Assert.InRange(h, 1, 426);
                Assert.InRange(x, 0, 694 - w);
                Assert.InRange(y, 0, 426 - h);
                Assert.DoesNotContain(boxes, b => x < b.Right && x + w > b.X && y < b.Bottom && y + h > b.Y);
                if (layout.Name != "sidebar")
                    Assert.Contains($".ui_{layout.Name} .Slot{i} {{ margin-left: {x}px; margin-top: {y}px; width: {w}px; height: {h}px;", css);
                boxes.Add((x, y, x + w, y + h));
            }
            Assert.Equal(capacity, boxes.Count);
            for (int i = capacity; i < PanoramaList.Rows; i++)
                Assert.Contains($".ui_{layout.Name} .Slot{i} {{ visibility: collapse;", css);
            if (layout.Name.StartsWith("admin_", StringComparison.Ordinal))
                Assert.DoesNotContain(layout.Name, MenuCatalog.Layouts);
        }
    }

    [Fact]
    public void StatisticsAreOptInAndExposeReadOnlyRowsAndChartValues()
    {
        var hud = Path.GetFullPath(Path.Combine(MenuDir(), "../../../hud"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(hud, "menu-contract.json")));
        var stats = doc.RootElement.GetProperty("statistics");
        var xml = XDocument.Load(Path.Combine(hud, "panorama/layout/custom_game/wcs2_menus_v2.xml"));
        var css = File.ReadAllText(Path.Combine(hud, "panorama/styles/custom_game/wcs2_menus_v2.css"));
        var panel = xml.Descendants("Panel").Single(e => (string?)e.Attribute("class") == "Stats");
        Assert.All(panel.DescendantsAndSelf(), e => Assert.Equal("false", (string?)e.Attribute("hittest")));
        Assert.All(panel.Descendants("Label"), e => Assert.Equal("{s:text}", (string?)e.Attribute("text")));
        Assert.Contains(".Stats { visibility: collapse;", css);
        foreach (var mode in stats.GetProperty("modes").EnumerateArray())
        {
            Assert.Contains($".ui_{mode} .Rows {{ visibility: collapse;", css);
            Assert.Contains($".ui_{mode} .Stats {{ visibility: visible;", css);
        }
        var ids = panel.Descendants().Attributes("id").Select(a => a.Value).ToHashSet();
        Assert.Equal(10, stats.GetProperty("rows").GetInt32());
        Assert.Equal(12, stats.GetProperty("columns").GetInt32());
        for (int i = 0; i < 10; i++)
            foreach (string field in new[] { "Row", "Index", "Name", "Note", "Value", "Fill" })
                Assert.Contains($"stat{field}{i}", ids);
        for (int i = 0; i < 12; i++)
            foreach (string field in new[] { "Slot", "Bar", "Key", "Value" })
                Assert.Contains($"chart{field}{i}", ids);
        for (int i = 0; i <= 100; i++)
        {
            Assert.Contains($".ListItem.ui_pct_{i} .UiMeter {{ width: {i}%; }}", css);
            Assert.Contains($".StatFill.ui_pct_{i} {{ width: {i}%; }}", css);
            Assert.Contains($".ChartBar.ui_pct_{i} {{ height: {i}%; }}", css);
        }
    }

    [Fact]
    public void CompiledContractMatchesServerAndSource()
    {
        var hud = Path.GetFullPath(Path.Combine(MenuDir(),"../../../hud"));
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(hud,"menu-contract.json")));
        var contract = doc.RootElement;
        var xml = System.Xml.Linq.XDocument.Load(Path.Combine(hud,"panorama/layout/custom_game/wcs2_menus_v2.xml"));
        var ids = xml.Descendants().Attributes("id").ToDictionary(a => a.Value,a => a.Parent!);
        var css = File.ReadAllText(Path.Combine(hud,"panorama/styles/custom_game/wcs2_menus_v2.css"));
        Assert.Equal(PanoramaList.Rows,contract.GetProperty("rows").GetInt32());
        Assert.Equal(PanoramaList.TabsPerPage,contract.GetProperty("tabs").GetInt32());
        Assert.Equal(MenuCatalog.Layouts,contract.GetProperty("layouts").EnumerateArray().Select(e => e.GetString()));
        foreach (var id in contract.GetProperty("controls").EnumerateArray()) Assert.True(ids.ContainsKey(id.GetString()!));
        foreach (var slot in contract.GetProperty("slots").EnumerateArray())
        {
            Assert.True(ids.ContainsKey(slot.GetProperty("button").GetString()!));
            foreach (var field in new[]{"label","detail"})
                Assert.Equal("{s:text}",ids[slot.GetProperty(field).GetString()!].Attribute("text")?.Value);
        }
        foreach (var name in contract.GetProperty("classes").EnumerateArray()) Assert.Contains("."+name.GetString(),css);
        var icons = contract.GetProperty("icons").EnumerateObject().ToArray();
        Assert.Equal(MenuIcons.Keys.Count,icons.Length);
        foreach (var icon in icons)
        {
            Assert.Contains(icon.Name,MenuIcons.Keys);
            Assert.Contains(".ui_icon_"+icon.Name+" ",css);
            var svg = XDocument.Load(Path.Combine(hud, "panorama/images/custom_game", icon.Value.GetString()!));
            var paths = svg.Descendants().Where(node => node.Name.LocalName == "path").ToArray();
            Assert.NotEmpty(paths);
            foreach (var path in paths)
                Assert.Matches(@"^\s*(M[\d. ,\s-]+(L[\d. ,\s-]+){2,}Z\s*)+$", path.Attribute("d")!.Value);
        }
    }
}
