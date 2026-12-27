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
}
