using System.Text.Json;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class HumanRiftTests
{
    [Fact]
    public void ExistingHumanTeleportGetsRiftWithoutChangingOtherSkills()
    {
        var action = new SkillActionConfig();
        Assert.True(HumanRift.Selected(action, "human_alliance", "teleport"));
        Assert.False(HumanRift.Selected(action, "human_alliance", "other"));
        Assert.False(HumanRift.Selected(action, "custom", "teleport"));
        action.Params["effect_preset"] = JsonSerializer.SerializeToElement("classic");
        Assert.False(HumanRift.Selected(action, "human_alliance", "teleport"));
        action.Params["effect_preset"] = JsonSerializer.SerializeToElement("human_rift");
        Assert.True(HumanRift.Selected(action, "custom", "teleport"));
        action.Params["mode"] = JsonSerializer.SerializeToElement("push");
        Assert.False(HumanRift.Selected(action, "human_alliance", "teleport"));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("13861001356", false)]
    [InlineData("123, 3861001356,456", true)]
    public void ServerMountRequiresExactItem(string? ids, bool expected) =>
        Assert.Equal(expected, HumanRift.ServerMountRequested(ids));

    [Fact]
    public void LoosePreviewRequiresAllThreeCompiledResources()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var resource in HumanRift.Resources)
            {
                Assert.False(HumanRift.HasFiles(dir.FullName));
                string path = Path.Combine(dir.FullName, resource + "_c");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "fixture");
            }
            Assert.True(HumanRift.HasFiles(dir.FullName));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void BundledHumanTeleportUsesLocalNamedSoundAndPackagedAssets()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var text = File.ReadAllText(Path.Combine(root.FullName, "src/WCS2/configs/races/human_alliance.json"));
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var teleport = doc.RootElement.GetProperty("skills").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "teleport");
        var action = teleport.GetProperty("actions")[0].Deserialize<SkillActionConfig>(
            new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        Assert.Equal("human_rift", action.GetString("effect_preset"));
        Assert.Equal(HumanRift.Sound, action.GetString("sound"));
        Assert.True(EffectsService.IsValidSoundEvent(HumanRift.Sound));
        Assert.False(EffectsService.IsSoundFile(HumanRift.Sound));
        foreach (var path in HumanRift.Resources)
            Assert.True(File.Exists(Path.Combine(root.FullName, "hud", path)));
        Assert.Contains(HumanRift.Sparks, File.ReadAllText(Path.Combine(root.FullName, "hud", HumanRift.Arrive)));
    }
}
