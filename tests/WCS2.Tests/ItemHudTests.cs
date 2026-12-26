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
