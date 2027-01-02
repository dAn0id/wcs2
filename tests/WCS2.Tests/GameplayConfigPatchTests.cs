using System.Text.Json;
using WCS2.Core;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuCoverageTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyncConfigs_PatchBothMenusWithCancelAndRootRecheck(bool rich)
    {
        if (rich)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src/WCS2/WcsPlugin.cs"))) dir = dir.Parent;
            Assert.True(menus.InstallMenus(MenuCatalog.Load(Path.Combine(dir!.FullName, "src/WCS2/configs"))));
        }
        WriteDefault("races/trickster.json", """{"key":"trickster","name":"Stock","icon":"portal"}""",
            """{"key":"trickster","name":"Mine"}""");
        string path = Path.Combine(moduleDir, "configs/races/trickster.json");
        OpenAdmin(root: true);
        Click(rich ? "Configs" : "Compare Default Configs");
        if (rich) Assert.Equal("admin_sync", Panel.Layout);
        Click("Patch Only Missing Config Keys");
        Assert.Equal("Patch Only Missing Config Keys", Page.Title);
        Option("All Configs");
        Option("wcs.json");
        Option("All Races");
        Option("Shop Items");
        Click("trickster.json");
        if (rich) Assert.Equal("admin_confirm", Panel.Layout);
        Click("Cancel");
        Click("trickster.json");
        screen.Root = false;
        ClickStale("Yes — Patch");
        Assert.Equal(0, reloads);
        Assert.False(File.Exists(path + ".bak"));
        screen.Root = true;
        Click("Yes — Patch");
        Assert.Equal(1, reloads);
        Assert.Contains("Mine", File.ReadAllText(path));
        Assert.Contains("portal", File.ReadAllText(path));
        Assert.DoesNotContain("portal", File.ReadAllText(path + ".bak"));
        Click("Patch Only Missing Config Keys");
        Click("All Races");
        Click("Yes — Patch");
        Assert.Equal(1, reloads);
    }

    [Fact]
    public void SyncConfigs_BundledRacesAndShopRoundTripWithoutAnyEdits()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src/WCS2/WcsPlugin.cs"))) dir = dir.Parent;
        string folder = Path.Combine(dir!.FullName, "src/WCS2/configs");
        var races = Directory.GetFiles(Path.Combine(folder, "races"), "*.json");
        Assert.NotEmpty(races);
        foreach (var path in races.Append(Path.Combine(folder, "items.json")))
        {
            string text = File.ReadAllText(path);
            bool shop = Path.GetFileName(path) == "items.json";
            Assert.Equal((text, 0), GameplayConfigPatcher.Merge(text, text, shop));
            string field = shop ? "cost" : "icon";
            string edited = text.Replace("\"" + field + "\"", "\"custom_" + field + "\"");
            var result = GameplayConfigPatcher.Merge(edited, text, shop);
            Assert.True(result.Added > 0, path);
            Assert.Equal((result.Text, 0), GameplayConfigPatcher.Merge(result.Text, text, shop));
        }
    }

    [Fact]
    public void SyncConfigs_PatchAllPreservesCustomPricesAndDeletedEntries()
    {
        WriteDefault("items.json",
            """[{"key":"b","cost":9},{"key":"a","cost":4,"max_count":3},{"key":"removed"}]""",
            """[{"key":"a","cost":77},{"key":"custom"},{"key":"b"}]""");
        WriteDefault("wcs.json", """{"kill_xp":2,"damage_numbers_enabled":true}""", """{"kill_xp":7}""");
        WriteDefault("races/a.json", """{"key":"a","name":"Default"}""", """{"key":"a"}""");
        WriteDefault("races/missing.json", """{"key":"missing"}""");
        var result = registry.PatchDefaults(moduleDir, "4.0.10", "all");
        Assert.Equal(3, result.Changed);
        Assert.Single(result.Errors);
        string live = Path.Combine(moduleDir, "configs");
        Assert.False(File.Exists(Path.Combine(live, "races/missing.json")));
        Assert.Contains("damage_numbers_enabled", File.ReadAllText(Path.Combine(live, "wcs.json")));
        using var shop = JsonDocument.Parse(File.ReadAllText(Path.Combine(live, "items.json")));
        Assert.Equal(3, shop.RootElement.GetArrayLength());
        Assert.Equal(77, shop.RootElement[0].GetProperty("cost").GetInt32());
        Assert.Equal(3, shop.RootElement[0].GetProperty("max_count").GetInt32());
        Assert.Equal(9, shop.RootElement[2].GetProperty("cost").GetInt32());
        Assert.False(shop.RootElement[1].TryGetProperty("cost", out _));
    }

    [Fact]
    public void SyncConfigs_RejectsInvalidInputsWithoutWrites()
    {
        WriteDefault("items.json", """[{"key":"a","cost":3}]""", """[{"key":"a"},{"key":"A"}]""");
        WriteDefault("races/a.json", """{"key":"b","name":"Wrong"}""", """{"key":"a"}""");
        WriteDefault("races/b.json", """{"key":"b","name":"Stock"}""", "{");
        foreach (var target in new[] { "items", "a", "b", "../items", "unknown" })
            Assert.Single(registry.PatchDefaults(moduleDir, "4.0.10", target).Errors);
        Assert.Empty(Directory.GetFiles(moduleDir, "*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public void SyncConfigs_LevelDefaultsCannotShadowFixedAmounts()
    {
        const string live = """[{"key":"a","actions":[{"type":"regen","params":{"amount":9}}]}]""";
        const string stock = """[{"key":"a","actions":[{"type":"regen","level_values":{"amount":[3],"interval":[1]}}]}]""";
        var patch = GameplayConfigPatcher.Merge(live, stock, true);
        using var doc = JsonDocument.Parse(patch.Text);
        var action = doc.RootElement[0].GetProperty("actions")[0];
        Assert.Equal(9, action.GetProperty("params").GetProperty("amount").GetInt32());
        Assert.False(action.GetProperty("level_values").TryGetProperty("amount", out _));
        Assert.Equal(1, action.GetProperty("level_values").GetProperty("interval")[0].GetInt32());
        Assert.Equal((patch.Text, 0), GameplayConfigPatcher.Merge(patch.Text, stock, true));
    }

    [Fact]
    public void SyncConfigs_KeyedSkillMergeKeepsJsoncAndSkipsAmbiguousActions()
    {
        string live = """
            { // Grüße }
              "key":"a", "NAME":"Mine", "skills":[
                {"key":"two","actions":[{"type":"speed"},{"type":"speed"}]},
                {"key":"one","actions":[{"type":"sound"},{"type":"regen","params":{"amount":9,}}]},
                {"key":"custom"}
              ], // local
            }
            """;
        string template = """
            {"key":"a","name":"Default","skills":[
              {"key":"one","icon":"a","actions":[{"type":"regen","params":{"amount":1,"interval":2}}]},
              {"key":"two","icon":"b","actions":[{"type":"speed","delay":5}]},
              {"key":"missing"}]}
            """;
        var patch = GameplayConfigPatcher.Merge(live, template, false);
        Assert.Equal(3, patch.Added);
        Assert.Contains("// Grüße }", patch.Text);
        Assert.Contains("// local", patch.Text);
        Assert.DoesNotContain("Default", patch.Text);
        Assert.DoesNotContain("missing", patch.Text);
        Assert.DoesNotContain("delay", patch.Text);
        using var doc = JsonDocument.Parse(patch.Text, new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var skills = doc.RootElement.GetProperty("skills");
        Assert.Equal("b", skills[0].GetProperty("icon").GetString());
        var parameters = skills[1].GetProperty("actions")[1].GetProperty("params");
        Assert.Equal(9, parameters.GetProperty("amount").GetInt32());
        Assert.Equal(2, parameters.GetProperty("interval").GetInt32());
        Assert.Equal((patch.Text, 0), GameplayConfigPatcher.Merge(patch.Text, template, false));
    }
}
