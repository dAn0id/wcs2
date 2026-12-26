using System.Xml.Linq;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

public class ItemHudTests
{
    [Theory]
    [InlineData(-1, 1)]
    [InlineData(12, 12)]
    [InlineData(99, WcsConfig.ItemHudCapacity)]
    public void ConfigUsesWorkshopCapacity(int requested, int expected)
    {
        var config = System.Text.Json.JsonSerializer.Deserialize<WcsConfig>(
            $$"""{ "shop_max_items": {{requested}}, "item_hud_enabled": false }""")!;
        config.ValidateAndSanitize();
        Assert.Equal(expected, config.ShopMaxItems);
        Assert.False(config.ItemHudEnabled);
    }

    [Theory]
    [InlineData("rune_of_wisdom", 9000, 10000)]
    [InlineData("rune_of_wisdom", 12000, 12000)]
    [InlineData("other", 9000, 9000)]
    public void MigrateOnlyOldRuneDefault(string key, int price, int expected)
    {
        var item = new ItemDefinition { Key = key, Cost = price };
        item.ValidateAndSanitize();
        Assert.Equal(expected, item.Cost);
    }

    [Fact]
    public void DefaultShopAndEquippedBarUseTheSameDistinctIcons()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "hud", SkillHud.Layout))) root = root.Parent;
        Assert.NotNull(root);
        var hud = Path.Combine(root.FullName, "hud/panorama");
        var shop = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_spend.css"));
        var bar = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_hud.css"));
        var json = File.ReadAllText(Path.Combine(root.FullName, "src/WCS2/configs/items.json"));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var items = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(10000, items.Single(i => i.GetProperty("key").GetString() == "rune_of_wisdom").GetProperty("cost").GetInt32());
        var drawings = new HashSet<string>();
        foreach (var item in items)
        {
            string key = item.GetProperty("key").GetString()!;
            string icon = ShopMenuSorter.Icon(key);
            Assert.Equal("shop_" + key, icon);
            string image = $"s2r://panorama/images/custom_game/wcs2_shop/{icon}.vsvg";
            Assert.Contains(shop.Split('\n'), line => line.Contains($".ListItem.{icon} .ShopIcon ") && line.Contains(image));
            Assert.Contains(bar.Split('\n'), line => line.Contains($".ItemIcon.{icon} ") && line.Contains(image));
            var svg = XDocument.Load(Path.Combine(hud, "images/custom_game/wcs2_shop", icon + ".svg"));
            Assert.NotEmpty(svg.Root!.Elements());
            Assert.True(drawings.Add(svg.ToString()), key);
            if (item.GetProperty("duration").GetInt32() == 0) continue;
            var session = new PlayerSession();
            session.AddItemCount(key);
            Assert.Equal(icon, Assert.Single(SkillBarState.EquippedIcons(session, true)));
        }
    }

    [Fact]
    public void EquippedCopiesRespectBothSettingsAndExpiry()
    {
        var s = new PlayerSession();
        Assert.Empty(SkillBarState.EquippedIcons(s, true));
        s.AddItemCount("gem_of_life", 2);
        s.AddItemCount("modded");
        Assert.Equal(3, s.EquippedCount);
        Assert.Equal(new[] { "shop_gem_of_life", "shop_gem_of_life", "shop_custom" }, SkillBarState.EquippedIcons(s, true));
        Assert.Empty(SkillBarState.EquippedIcons(s, false));
        s.ItemHudEnabled = false;
        Assert.Empty(SkillBarState.EquippedIcons(s, true));
        s.ItemHudEnabled = true;
        s.ClearItems();
        Assert.Empty(SkillBarState.EquippedIcons(s, true));
    }

    [Fact]
    public void FullInventoryStillAllowsInstantItemsAndRebuyChargesOnlyFreeSlots()
    {
        var config = new WcsConfig();
        Assert.True(config.ItemHudEnabled);
        Assert.Equal(8, config.ShopMaxItems);
        var shop = new ShopService(null!, null!, null!);
        var s = new PlayerSession();
        var item = new ItemDefinition { Key = "stack", Duration = ItemDuration.Round, MaxCount = 0, Cost = 20 };
        s.AddItemCount(item.Key, 7);
        Assert.False(shop.InventoryFull(s, item));
        var plan = ShopService.PlanRebuy(["stack", "stack"], _ => item, 200, 1, true,
            s.GetItemCount, s.GetRoundPurchaseCount, shop.MaxItems - s.EquippedCount);
        Assert.Single(plan.ToBuy);
        Assert.Single(plan.Skipped);
        Assert.Equal(20, plan.TotalCost);
        s.AddItemCount(item.Key);
        Assert.True(shop.InventoryFull(s, item));
        Assert.False(shop.InventoryFull(s, new ItemDefinition { Duration = ItemDuration.Instant }));
        shop.MaxItems = 12;
        Assert.False(shop.InventoryFull(s, item));
        s.AddItemCount(item.Key, 4);
        Assert.Equal(12, SkillBarState.EquippedIcons(s, true).Count);
        shop.MaxItems = 8;
        Assert.True(shop.InventoryFull(s, item));
        Assert.Equal(12, SkillBarState.EquippedIcons(s, true).Count);
    }

    [Fact]
    public void AllSupportedCountsFitOneRowInBothPositions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "hud", SkillHud.Layout))) root = root.Parent;
        Assert.NotNull(root);
        var hud = Path.Combine(root.FullName, "hud/panorama");
        var bar = XDocument.Load(Path.Combine(root.FullName, "hud", SkillHud.Layout))
            .Descendants("Panel").Single(e => (string?)e.Attribute("id") == "wcsBar");
        var row = bar.Descendants("Panel").Single(e => (string?)e.Attribute("id") == "wcsItemRow");
        var css = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_hud.css"));
        Assert.Equal(WcsConfig.ItemHudCapacity, row.Elements().Count());
        foreach (var svg in Directory.GetFiles(Path.Combine(hud, "images/custom_game/wcs2_shop"), "*.svg"))
            Assert.Contains(".ItemIcon." + Path.GetFileNameWithoutExtension(svg) + " ", css);
        for (int n = 1; n <= WcsConfig.ItemHudCapacity; n++)
        {
            Assert.Equal($"wcsItem{n-1}", (string?)row.Elements().ElementAt(n-1).Attribute("id"));
            foreach (bool centered in new[] { true, false })
            {
                int step = SkillHud.ItemStep(n, centered);
                Assert.InRange(n * step, 1, centered ? 304 : 272);
                Assert.Contains($".ItemRow.step{step} .ItemIcon {{ width: {step}px;", css);
            }
        }
    }
}
