using WCS2.Config;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    [Fact]
    public void SidebarUsesProgressEvenAtZeroAndResetsPageOnFilterChange()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        Assert.True(menus.OpenHome(Player));
        var home = Page;
        var knife = registry.GetRace("flame_predator")!;
        session.GetOrCreateRaceProgress(knife.Key, false).Level = 0;
        int entries = session.AllRaces.Count;
        Click("Change Race");
        Assert.Equal("sidebar", Page.Layout);
        Assert.DoesNotContain("Custom", Page.ShopTabs!);
        Page.Page = 2;
        void Select(string name) => Page.SelectShopTab!(Array.IndexOf(Page.ShopTabs!, name));
        Select("Knife-Only");
        Assert.Equal(0, Page.Page);
        Assert.Same(home, Page.PrevMenu);
        Assert.Equal(knife.Name, Assert.Single(Page.ItemOptions).Text);
        Select("Already Played");
        Assert.Contains(Page.ItemOptions, o => o.Text == knife.Name);
        Select("Not Played");
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == knife.Name || o.Text == "Human Alliance");
        Assert.Equal(entries, session.AllRaces.Count);
    }

    [Fact]
    public void SidebarMergesAliasesAndSkipsEmptyGroups()
    {
        RaceDefinition a = new() { Key = "a", Name = "Adept" };
        RaceDefinition b = new() { Key = "b", Name = "Bard" };
        var categories = new Dictionary<string, List<RaceDefinition>>
        {
            ["All races"] = [a,b], ["Standard races"] = [a], ["Knife races"] = [b],
            ["knife-only"] = [b], ["CUSTOM"] = [b], ["Empty"] = []
        };
        var tabs = RaceSidebar.Build([b,a], categories, _ => false);
        Assert.Equal(new[] { "All Races", "Standard", "Knife-Only", "Custom", "Not Played", "A – H" },
            tabs.Select(t => t.Label));
        Assert.Same(b, Assert.Single(tabs[2].Races));
        Assert.Same(a, tabs.Last().Races[0]);
        for (int i = 0; i < 10; i++) categories[$"Server {i}"] = [a];
        tabs = RaceSidebar.Build([a,b], categories, _ => true);
        Assert.DoesNotContain(tabs, t => t.Label == "Not Played");
        Assert.Equal(16, tabs.Count);
    }
}
