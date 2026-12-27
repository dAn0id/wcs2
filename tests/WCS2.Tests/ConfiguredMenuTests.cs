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
    public void UpgradeSeedsMissingPagesOnlyAndOptInLocalizesHome()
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
        Assert.False(menus.OpenHome(Player));
        var settings = Path.Combine(dir, "ui.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("\"uiVersion\": 1", "\"uiVersion\": 2"));
        PutPage(dir, "profile", new MenuButton("back", "Custom", "back"));
        registry.EnsureConfigsSeeded(temp.FullName);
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
