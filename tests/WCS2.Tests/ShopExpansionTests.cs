using CounterStrikeSharp.API.Modules.Utils;
using System.Text.Json;
using System.Xml.Linq;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

public sealed class ShopExpansionTests
{
    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    public void SameLifeShopShieldRetainsDamageAndRegenClock(int damage)
    {
        var items = new Dictionary<string, int> { ["barrier"] = 1 };
        var shield = new EnergyShield(40, 5, 10, 0, 0) { ItemKey = "barrier" };
        shield.Absorb(damage, 0);
        var restored = shield.ForSameLife(items)!.ForSameLife(items)!;
        Assert.Equal(40 - damage, restored.Value(4));
        Assert.Equal(50 - damage, restored.Value(6));
        var ultimate = new EnergyShield(40, 5, 10, 0, 6);
        Assert.Null(ultimate.ForSameLife(items));
        items.Clear();
        Assert.Null(shield.ForSameLife(items));
    }

    private static string Source(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, name);
    }

    [Theory]
    [InlineData(300, 1, 2, 1000, 300)]
    [InlineData(600, 0.5f, 2, 1000, 300)]
    [InlineData(1500, 1, 2, 75, 75)]
    [InlineData(300, 0, 2, 1000, 0)]
    [InlineData(300, 1, 1, 1000, 0)]
    [InlineData(300, 1, 2, 0, 0)]
    public void ContractPaysOnlyExtraWeaponCash(int award, float factor, float multiplier, int room, int expected)
        => Assert.Equal(expected, BountyContractPrimitive.Bonus(award, factor, multiplier, room));

    [Fact]
    public void TheftLimitsAreSharedByVictimAndCooldownIsSharedAcrossTargets()
    {
        var p = new PickpocketPrimitive();
        Assert.Equal(0, p.Transfer(1, 2, 1, 200, 0));
        Assert.Equal(0, p.Transfer(1, 2, 1, 0, 200));
        Assert.Equal(35, p.Transfer(1, 2, 1, 35, 200));
        Assert.Equal(0, p.Transfer(1, 3, 2, 500, 500));
        Assert.Equal(100, p.Transfer(1, 2, 3, 500, 500));
        Assert.Equal(100, p.Transfer(4, 2, 3, 500, 500));
        Assert.Equal(65, p.Transfer(5, 2, 3, 500, 500));
        Assert.Equal(0, p.Transfer(6, 2, 8, 500, 500));
        p.Reset();
        Assert.Equal(23, p.Transfer(1, 2, 4, 500, 23));
    }

    [Fact]
    public void ResistancesHaveIdenticalPriceAndStrength()
    {
        using var items = JsonDocument.Parse(File.ReadAllText(Source("src/WCS2/configs/items.json")));
        var all = items.RootElement.EnumerateArray().ToArray();
        Assert.Equal(27, all.Select(i => i.GetProperty("key").GetString()).Distinct().Count());
        Assert.Equal(8, all.Select(i => i.GetProperty("category").GetString()).Distinct().Count());
        var resists = all.Where(i => i.GetProperty("category").GetString() == "Resistances").ToArray();
        Assert.Equal(3, resists.Length);
        var types = new List<string>();
        foreach (var item in resists)
        {
            Assert.Equal(1500, item.GetProperty("cost").GetInt32());
            Assert.Equal("PlayerSpawn", item.GetProperty("trigger").GetString());
            var action = item.GetProperty("actions")[0];
            Assert.Equal("damage_resistance", action.GetProperty("type").GetString());
            var parameters = action.GetProperty("params");
            Assert.Equal(.3f, parameters.GetProperty("resistance").GetSingle());
            types.Add(parameters.GetProperty("damage_type").GetString()!);
        }
        Assert.Equal(new[] { "fire", "lightning", "poison" }, types.Order());
    }

    [Fact]
    public void CustomCategoriesAreTrimmedAndMergedWithoutLosingTheirOrder()
    {
        var tabs = ShopMenuSorter.Categories(new[] { " Extra ", "Other", "extra", "Defensive", "Offensive", "" }
            .Select(c => new ItemDefinition { Category = c }));
        Assert.Equal(new[] { "All Items", "Offensive", "Defensive", "Extra", "Other", "Shop" }, tabs);
    }

    [Fact]
    public void LayoutContainsShopNavigationAndShield()
    {
        var shop = XDocument.Load(Source("hud/panorama/layout/custom_game/wcs2_spend.xml"));
        var hud = XDocument.Load(Source("hud/panorama/layout/custom_game/wcs2_hud.xml"));
        for (int i = 0; i < WCS2.Menus.PanoramaList.TabsPerPage; i++)
        {
            Assert.Single(shop.Descendants("Button"), e => (string?)e.Attribute("id") == $"shopTab{i}");
            Assert.Single(shop.Descendants("Label"), e => (string?)e.Attribute("id") == $"shopLabel{i}");
        }
        Assert.Contains(hud.Descendants("Panel"), e => (string?)e.Attribute("id") == "wcsShield");
    }

    [Fact]
    public void ShieldAbsorbsOnlyAvailablePointsAndRestartsDelayOnHit()
    {
        var shield = new EnergyShield(40, 5, 10, 0, 0);
        Assert.Equal(30, shield.Absorb(30, 2));
        Assert.Equal(10, shield.Value(7));
        Assert.Equal(20, shield.Value(8));
        Assert.Equal(20, shield.Absorb(50, 8));
        Assert.Equal(0, shield.Absorb(1, 12));
        Assert.Equal(0, shield.Value(17));
        Assert.Equal(10, shield.Value(18));
        Assert.Equal(40, shield.Value(30));
    }

    [Fact]
    public void TemporaryShieldExpiresAndDoesNotRegenerateWithoutRate()
    {
        var shield = new EnergyShield(20, 0, 0, 10, 5);
        Assert.Equal(0, shield.Absorb(float.NaN, 5));
        Assert.Equal(5, shield.Absorb(5, 6));
        Assert.Equal(15, shield.Value(14));
        Assert.Equal(0, shield.Absorb(20, 15));
        Assert.False(shield.Active(15));
    }

    [Fact]
    public void OnlyFfaPickpocketAllowsSameTeamPairs()
    {
        const CsTeam t = CsTeam.Terrorist;
        const CsTeam ct = CsTeam.CounterTerrorist;
        Assert.False(ShopEconomy.ValidPair(1, t, 2, t)); // Bounty Contract
        Assert.False(ShopEconomy.ValidPair(1, t, 2, t, allowSameTeam: false));
        Assert.True(ShopEconomy.ValidPair(1, t, 2, t, allowSameTeam: true));
        Assert.True(ShopEconomy.ValidPair(1, t, 2, ct));
        Assert.False(ShopEconomy.ValidPair(1, t, 1, t, allowSameTeam: true));
        Assert.False(ShopEconomy.ValidPair(1, t, 2, CsTeam.Spectator, allowSameTeam: true));
    }
}
