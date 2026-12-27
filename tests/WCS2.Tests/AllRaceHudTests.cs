using System.Text.Json;
using System.Text.Json.Serialization;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class AllRaceHudTests
{
    [Fact]
    public void EverySkillMotifSupportsAllFourPalettesWithEitherTrigger()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "hud/menu-contract.json")))
            root = root.Parent;
        var hud = Path.Combine(root!.FullName, "hud");
        using var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(hud, "menu-contract.json")));
        var builder = File.ReadAllText(Path.Combine(root.FullName, "src/WCS2/configs/races/wcs2-race-builder.html"));
        var styles = Path.Combine(hud, "panorama/styles/custom_game");
        var bar = File.ReadAllText(Path.Combine(styles, "wcs2_hud.css")) + File.ReadAllText(Path.Combine(styles, "wcs2_hud_v2.css"));
        var spend = File.ReadAllText(Path.Combine(styles, "wcs2_spend.css")) + File.ReadAllText(Path.Combine(styles, "wcs2_menus_v2.css"));
        var icons = contract.RootElement.GetProperty("icons").EnumerateObject().Where(i => i.Name.StartsWith("skill_")).ToArray();
        Assert.True(icons.Length >= 88);
        foreach (var icon in icons)
        {
            string key = icon.Name[6..];
            string path = icon.Value.GetString()!;
            var svg = File.ReadAllText(Path.Combine(hud, "panorama/images/custom_game", path)).ReplaceLineEndings("\n");
            Assert.Contains($"\"{key}\": \"{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg))}\"", builder);
            Assert.Contains(".Art." + key + " ", bar);
            Assert.Contains(".Glyph." + key + " ", spend);
            Assert.Equal(path.StartsWith("wcs2_ui/") ? "star" : key, SkillVisual.ForLayout(key, false));
            foreach (var color in new[] { "red", "blue", "brown", "gold" })
            foreach (bool ultimate in new[] { true, false })
            {
                var skill = new SkillDefinition { Key = "custom", Icon = key, IconColor = color,
                    Trigger = ultimate ? SkillTrigger.PlayerUltimate : SkillTrigger.PlayerAttacker };
                var slot = SkillSlot.Create(skill, 1, 0);
                Assert.Equal(key, SkillVisual.ForLayout(slot.Icon, true));
                Assert.Equal(key, PanoramaMenus.Icon(skill));
                Assert.Equal(color, slot.IconColor);
                Assert.Equal(ultimate, slot.Ultimate);
            }
        }
    }

    [Fact]
    public void ServerDefinedSkillsKeepNamesAndUseEffectsAndTriggers()
    {
        var race = new RaceDefinition { Key = "third_party", Name = "Example", Skills = [
            new() { Key = "custom_run", Name = "Speed", Actions = [new() { Type = "speed" }] },
            new() { Key = "custom_jump", Name = "Jump", Actions = [new() { Type = "gravity" }] },
            new() { Key = "custom_construct", Name = "Build Barrel", Trigger = SkillTrigger.PlayerUltimate,
                Actions = [new() { Type = "message" }] }
        ] };
        var session = new PlayerSession { CurrentRaceKey = race.Key };
        session.SetSkillLevel("custom_jump", 2);
        var bar = Assert.IsType<SkillBarState>(SkillBarState.Capture(session, race, 80));
        Assert.Equal(new[] { "Speed", "Jump", "Build Barrel" }, bar.Slots.Select(s => s.Name));
        Assert.Equal(new[] { "dash", "arrow", "message" }, bar.Slots.Select(s => s.Icon));
        Assert.Equal(new[] { 0, 2, 0 }, bar.Slots.Select(s => s.Level));
        Assert.True(bar.Slots[2].Ultimate);
        Assert.Equal(12, SkillBarState.Demo(race, 12).Slots[2].SecondsLeft);
        Assert.Equal(0, session.GetSkillLevel("custom_construct"));
    }

    [Fact]
    public void FiveSlotsKeepAbilityAndUltimateTimersSeparate()
    {
        float now = 100;
        var race = new RaceDefinition { Key = "five", Skills = [
            new() { Key = "one" }, new() { Key = "two" }, new() { Key = "three" },
            new() { Key = "four", Trigger = SkillTrigger.PlayerAbility },
            new() { Key = "five", Trigger = SkillTrigger.PlayerUltimate }
        ] };
        var session = new PlayerSession { CurrentRaceKey = race.Key, CooldownClock = () => now };
        session.SetSkillLevel("four", 1);
        session.SetSkillLevel("five", 1);
        session.SetCooldown("four", 3.2f);
        session.SetCooldown("five", 10);
        var slots = SkillBarState.Capture(session, race, 80)!.Slots;
        Assert.Equal(5, slots.Count);
        Assert.True(slots[3].Ability);
        Assert.False(slots[3].Ultimate);
        Assert.Equal(4, slots[3].SecondsLeft);
        Assert.Equal(10, slots[4].SecondsLeft);
        now += 4;
        slots = SkillBarState.Capture(session, race, 80)!.Slots;
        Assert.Equal(0, slots[3].SecondsLeft);
        Assert.Equal(6, slots[4].SecondsLeft);
    }

    [Theory]
    [InlineData("flame", "flame")]
    [InlineData(" ARMOR ", "armor")]
    [InlineData("../bad", "spark")]
    [InlineData(null, "spark")]
    public void IconsUsePackagedArtworkOrAutomaticFallback(string? choice, string expected)
    {
        var skill = new SkillDefinition { Key = "custom", Name = "Example", Trigger = SkillTrigger.PlayerAbility, Icon = choice };
        Assert.Equal(expected, SkillSlot.Create(skill, 1, 0).Icon);
        Assert.Equal(expected, PanoramaMenus.Icon(skill));
    }

    [Theory]
    [InlineData(null, "beam_ring")]
    [InlineData("invalid", "beam_ring")]
    [InlineData("hammer", "hammer")]
    public void ManualArtworkOverridesFirstRecognizedPrimitive(string? choice, string expected)
    {
        var skill = new SkillDefinition { Key = "custom", Icon = choice,
            Actions = [new() { Type = "unknown" }, new() { Type = "Beam_Ring" }, new() { Type = "speed" }] };
        Assert.Equal(expected, SkillSlot.Create(skill, 1, 0).Icon);
        Assert.Equal(expected, PanoramaMenus.Icon(skill));
    }

    [Theory]
    [InlineData("red", true, "red")]
    [InlineData("gold", false, "gold")]
    [InlineData("brown", true, "brown")]
    [InlineData("Blue", false, "blue")]
    [InlineData("invalid", true, "gold")]
    [InlineData(null, false, "red")]
    public void ColorIsIndependentOfMotifAndUltimateBehavior(string? color, bool ultimate, string expected)
    {
        var skill = new SkillDefinition { Key = "custom", Icon = "heart", IconColor = color,
            Trigger = ultimate ? SkillTrigger.PlayerUltimate : SkillTrigger.PlayerAttacker,
            Actions = [new() { Type = "speed", Target = "victim" }] };
        var slot = SkillSlot.Create(skill, 1, 0);
        Assert.Equal(expected, slot.IconColor);
        Assert.Equal("heart", slot.Icon);
        Assert.Equal(ultimate, slot.Ultimate);
    }

    [Theory]
    [InlineData("wcs2")]
    [InlineData("wcs2_shop")]
    public void PanoramaIconsUseStraightPathSegments(string folder)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "hud", SkillHud.Layout))) root = root.Parent;
        Assert.NotNull(root);
        var icons = Directory.GetFiles(Path.Combine(root.FullName, "hud/panorama/images/custom_game", folder), "*.svg");
        Assert.NotEmpty(icons);
        // CS2 skipped curved segments even when the SVG compiled and rendered in a browser.
        foreach (var icon in icons)
        {
            var svg = System.Xml.Linq.XDocument.Load(icon);
            foreach (var path in svg.Descendants().Where(e => e.Name.LocalName == "path"))
            {
                var data = path.Attribute("d")?.Value ?? "";
                Assert.False(data.AsSpan().ContainsAny("AaCcQqSsTt"),
                    $"Flatten SVG curves and arcs before publishing {folder}/{Path.GetFileName(icon)}");
            }
        }
    }

    [Fact]
    public void AllBundledSkillsResolveToPackagedArtworkInBothViews()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs"))) root = root.Parent;
        Assert.NotNull(root);
        var hud = Path.Combine(root.FullName, "hud/panorama");
        var layout = File.ReadAllText(Path.Combine(root.FullName, "hud", SkillHud.Layout));
        Assert.Contains("panorama/styles/custom_game/wcs2_hud.vcss_c", layout);
        var barCss = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_hud.css"));
        var menuCss = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_spend.css"));
        var builder = File.ReadAllText(Path.Combine(root.FullName, "src/WCS2/configs/races/wcs2-race-builder.html"));
        foreach (var svg in Directory.GetFiles(Path.Combine(hud, "images/custom_game/wcs2"), "*.svg"))
        {
            string key = Path.GetFileNameWithoutExtension(svg);
            Assert.Contains("\"" + key + "\": \"" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(svg).ReplaceLineEndings("\n"))) + "\"", builder);
            Assert.Equal(key, SkillVisual.Resolve(new SkillDefinition { Key = "test", Icon = key }).Icon);
            Assert.Contains(".Art." + key + " ", barCss);
            Assert.Contains(".Glyph." + key + " ", menuCss);
        }
        var options = new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var files = Directory.GetFiles(Path.Combine(root.FullName, "src/WCS2/configs/races"), "*.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(file), options)!;
            var sample = SkillBarState.Demo(race, 9);
            Assert.Equal(race.Skills.Select(s => s.Key), sample.Slots.Select(s => s.Key));
            Assert.Single(sample.Slots, slot => slot.Ultimate);
            Assert.All(sample.Slots, slot => Assert.Equal(slot.Ultimate, slot.IconColor == "gold"));
            foreach (var skill in race.Skills)
            {
                Assert.False(string.IsNullOrEmpty(skill.Icon), skill.Key);
                Assert.Contains(skill.IconColor, new[] { "red", "blue", "gold", "brown" });
                Assert.Equal(skill.IconColor, SkillVisual.IconColor(skill));
                Assert.Equal(skill.Icon, SkillVisual.Resolve(skill).Icon);
                Assert.Equal(skill.Icon, PanoramaMenus.Icon(skill));
            }
            foreach (var slot in sample.Slots)
            {
                if (slot.Ability) Assert.Equal(9, slot.SecondsLeft);
                Assert.False(string.IsNullOrWhiteSpace(slot.Name));
                Assert.True(File.Exists(Path.Combine(hud, "images/custom_game/wcs2", slot.Icon + ".svg")), slot.Key);
                Assert.Contains(".Art." + slot.Icon + " ", barCss);
                Assert.Contains(".Glyph." + slot.Icon + " ", menuCss);
            }
        }
    }

    [Theory]
    [InlineData(3, 10, 0)]
    [InlineData(5, 6, 0)]
    [InlineData(6, 12, 0)]
    [InlineData(7, 6, 6)]
    [InlineData(7, 12, 0)]
    [InlineData(13, 12, 12)]
    public void CustomOverflowCyclesWithoutWidening(int count, float time, int start)
        => Assert.Equal(start, SkillHud.PageStart(count, time));
}
