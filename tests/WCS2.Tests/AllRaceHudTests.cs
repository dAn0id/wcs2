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
        Assert.Equal(new[] { "dash", "arrow", "blitz" }, bar.Slots.Select(s => s.Icon));
        Assert.Equal(new[] { 0, 2, 0 }, bar.Slots.Select(s => s.Level));
        Assert.True(bar.Slots[2].Ultimate);
        Assert.Equal(12, SkillBarState.Demo(race, 12).Slots[2].SecondsLeft);
        Assert.Equal(0, session.GetSkillLevel("custom_construct"));
    }

    [Fact]
    public void AllBundledSkillsResolveToPackagedArtworkInBothViews()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs"))) root = root.Parent;
        Assert.NotNull(root);
        var hud = Path.Combine(root.FullName, "hud/panorama");
        var barCss = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_orc.css"));
        var menuCss = File.ReadAllText(Path.Combine(hud, "styles/custom_game/wcs2_spend.css"));
        var options = new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        options.Converters.Add(new JsonStringEnumConverter());
        var files = Directory.GetFiles(Path.Combine(root.FullName, "src/WCS2/configs/races"), "*.json");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(file), options)!;
            var sample = SkillBarState.Demo(race, 9);
            Assert.Equal(race.Skills.Select(s => s.Key), sample.Slots.Select(s => s.Key));
            foreach (var slot in sample.Slots)
            {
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
