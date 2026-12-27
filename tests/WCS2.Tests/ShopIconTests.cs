using System.Text.Json;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    [Fact]
    public void ShopAndEquippedBarShareAllCatalogIcons()
    {
        using var temp = new Folder();
        File.WriteAllText(Path.Combine(temp.FullName, "ui.json"), """{"uiVersion":2}""");
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        var hud = Path.GetFullPath(Path.Combine(MenuDir(), "../../../hud"));
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(hud, "menu-contract.json")));
        var icons = catalog.RootElement.GetProperty("icons").EnumerateObject()
            .Where(i => i.Name.StartsWith("shop_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(44, icons.Length);
        Assert.Equal(icons.Length, ShopIcons.ByKey.Count);
        var item = registry.GetItem("belt_of_vitality")!;
        var equipped = new PlayerSession();
        equipped.AddItemCount(item.Key);
        var styles = Path.Combine(hud, "panorama/styles/custom_game");
        foreach (var icon in icons)
        {
            var path = icon.Value.GetString()!;
            bool extra = path.StartsWith("wcs2_ui/", StringComparison.Ordinal);
            var menuCss = File.ReadAllText(Path.Combine(styles, extra ? "wcs2_menus_v2.css" : "wcs2_spend.css"));
            var barCss = File.ReadAllText(Path.Combine(styles, extra ? "wcs2_hud_v2.css" : "wcs2_hud.css"));
            var image = "s2r://panorama/images/custom_game/" + Path.ChangeExtension(path, "vsvg");
            Assert.Contains(menuCss.Split('\n'), line => line.Contains($".ListItem.{icon.Name} .ShopIcon ") && line.Contains(image));
            Assert.Contains(barCss.Split('\n'), line => line.Contains($".ItemIcon.{icon.Name} ") && line.Contains(image));
            item.Icon = icon.Name[5..];
            menus.OpenShopMenu(Player);
            Assert.Equal(icon.Name, Page.ShopIcons[Option("Belt of Vitality (")]);
            Assert.Equal(icon.Name, Assert.Single(SkillBarState.EquippedIcons(equipped, true, registry, true)));
            Assert.Equal(extra ? "shop_custom" : icon.Name,
                Assert.Single(SkillBarState.EquippedIcons(equipped, true, registry, false)));
        }
        File.WriteAllText(Path.Combine(temp.FullName, "ui.json"), """{"uiVersion":1}""");
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        item.Icon = "coin_purse";
        menus.OpenShopMenu(Player);
        Assert.Equal("shop_custom", Page.ShopIcons[Option("Belt of Vitality (")]);
    }

    [Theory]
    [InlineData(null, "shop_gem_of_life")]
    [InlineData("  ", "shop_gem_of_life")]
    [InlineData(" SHOP_COIN_PURSE ", "shop_coin_purse")]
    [InlineData("boots_of_speed", "shop_boots_of_speed")]
    [InlineData("unknown", "shop_custom")]
    [InlineData("skill_meteor", "shop_custom")]
    [InlineData("../coin_purse.svg", "shop_custom")]
    public void ShopIconUsesOnlyApprovedArtwork(string? configured, string expected)
        => Assert.Equal(expected, ShopMenuSorter.Icon("gem_of_life", configured, true));

    [Fact]
    public void ReloadRebindsEquippedIconsAndReportsUnknownKey()
    {
        using var temp = new Folder();
        string file = Path.Combine(temp.FullName, "items.json");
        var equipped = new PlayerSession();
        equipped.AddItemCount("gem_of_life");
        string ReadBar() => Assert.Single(SkillBarState.EquippedIcons(equipped, true, registry, true));
        File.WriteAllText(file, """[{"key":"gem_of_life"}]""");
        registry.LoadAll(temp.FullName);
        Assert.Equal("shop_gem_of_life", ReadBar());
        File.WriteAllText(file, """[{"key":"gem_of_life","icon":"coin_purse"}]""");
        registry.LoadAll(temp.FullName);
        Assert.Equal("shop_coin_purse", ReadBar());
        File.WriteAllText(file, """[{"key":"gem_of_life","icon":"typo"}]""");
        var report = RaceRegistry.ValidateConfigDirectory(temp.FullName, [], []);
        Assert.Contains(report.Issues, issue => issue.Severity == ConfigValidationSeverity.Warning
            && issue.File == "items.json" && issue.Field == "items['gem_of_life'].icon");
        Assert.Equal("shop_coin_purse", ReadBar());
        registry.LoadAll(temp.FullName);
        Assert.Equal("shop_custom", ReadBar());
    }
}
