using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ConfigUpgradeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wcs-upgrade-").FullName;
    private readonly RaceRegistry _registry = new(NullLogger.Instance);
    private string Live => Path.Combine(_root, "configs", "wcs.json");
    private string Defaults => Path.Combine(_root, "defaults", "configs", "wcs.json");

    public ConfigUpgradeTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Live)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Defaults)!);
        File.WriteAllText(Defaults, """{"kill_xp":20,"damage_numbers_enabled":true,"kill_recap_enabled":true}""");
    }

    [Fact]
    public void BundledTemplateRestoresMissingDamageNumbersWithoutResettingCustomPricesOrXp()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/configs/wcs.json")))
            root = root.Parent;
        Assert.NotNull(root);
        File.Copy(Path.Combine(root.FullName, "src/WCS2/configs/wcs.json"), Defaults, true);
        File.WriteAllText(Live, "{\n // server XP\n \"kill_xp\": 43\n}");
        string items = Path.Combine(_root, "configs", "items.json");
        File.WriteAllText(items, "[{\"cost\":1234}]");
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        string result = File.ReadAllText(Live);
        Assert.Contains("// server XP", result);
        Assert.Contains("\"kill_xp\": 43", result);
        Assert.Contains("\"damage_numbers_enabled\": true", result);
        Assert.Contains("\"damage_numbers_size\": 100, // Damage number font size", result);
        Assert.Contains("\"telemetry_enabled\": true, // Send server statistics", result);
        foreach (var line in File.ReadLines(Defaults).Where(line => line.TrimStart().StartsWith('"')))
            Assert.Contains(" // ", line);
        Assert.Equal("[{\"cost\":1234}]", File.ReadAllText(items));
    }

    [Fact]
    public void HelpOnlyPatchPreservesAdminNotesAndIsIdempotent()
    {
        const string defaults = """
            {
              "kill_xp": 20, // Reward.
              "damage_numbers_size": 100, // Font size.
              "telemetry": { // Statistics.
                "endpoint": "https://example.com" // Destination.
              }
            }
            """;
        const string live = """
            {
              "kill_xp": 70, // my XP override
              "damage_numbers_size": 44,
              "telemetry": {
                "endpoint": "https://custom/über//test"
              }
            }
            """;
        File.WriteAllText(Defaults, defaults);
        File.WriteAllText(Live, live);
        _registry.PatchConfigOnVersionChange(_root, "3.0.6");
        var patched = File.ReadAllText(Live);
        Assert.Equal(live, File.ReadAllText(Live + ".bak"));
        Assert.Contains("70, // my XP override", patched);
        Assert.Contains("44, // Font size.", patched);
        Assert.Contains("{ // Statistics.", patched);
        Assert.Contains("https://custom/über//test\" // Destination.", patched);
        Assert.True(_registry.PatchWcsJsonWithMissingDefaults(_root, "again", out var keys, out _));
        Assert.Empty(keys);
        Assert.Equal(patched, File.ReadAllText(Live));
        Assert.Equal(live, File.ReadAllText(Live + ".bak"));
    }

    [Fact]
    public void AdminEditOnlyChangesRequestedValue()
    {
        const string live = """
            {
              // Personal notes: café
              "unknown_custom_key": "https://server//path",
              "kill_xp": 88,
              "damage_numbers_size": 42 // Keep this note
            }
            """;
        File.WriteAllText(Live, live, new UTF8Encoding(true));
        Assert.True(_registry.SaveConfig(Path.GetDirectoryName(Live)!,
            new WCS2.Config.WcsConfig { DamageNumbersSize = 125 }, "damage_numbers_size"));
        Assert.Equal(live.Replace("42", "125"), File.ReadAllText(Live));
        Assert.Equal(live, File.ReadAllText(Live + ".bak"));
        Assert.True(File.ReadAllBytes(Live).AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UpgradePreservesCommentsValuesAndExactBackup(bool bom)
    {
        const string custom = "{\r\n  // keep me\r\n  \"kill_xp\": 37, /* custom */\r\n  \"kill_recap_enabled\": false,\r\n}";
        File.WriteAllText(Live, custom, new UTF8Encoding(bom));
        var original = File.ReadAllBytes(Live);
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        var patched = File.ReadAllText(Live);
        Assert.StartsWith(custom[..^1], patched);
        Assert.Contains("\"damage_numbers_enabled\": true", patched);
        Assert.Equal(bom, File.ReadAllBytes(Live).AsSpan().StartsWith(Encoding.UTF8.Preamble));
        Assert.Equal(original, File.ReadAllBytes(Live + ".bak"));
        Assert.False(_registry.LoadConfig(Path.GetDirectoryName(Live)!).KillRecapEnabled);

        File.WriteAllText(Live, custom);
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        Assert.Equal(custom, File.ReadAllText(Live));
        _registry.PatchConfigOnVersionChange(_root, "3.2.0");
        Assert.Contains("\"damage_numbers_enabled\": true", File.ReadAllText(Live));
    }

    [Fact]
    public void InvalidJsonOrFailedBackupDoesNotMarkVersionComplete()
    {
        File.WriteAllText(Live, "{bad");
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        Assert.Equal("{bad", File.ReadAllText(Live));
        File.WriteAllText(Live, "{}");
        Directory.CreateDirectory(Live + ".bak");
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        Assert.Equal("{}", File.ReadAllText(Live));
        Directory.Delete(Live + ".bak");
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        Assert.Contains("damage_numbers_enabled", File.ReadAllText(Live));
    }

    [Fact]
    public void CompleteConfigLeavesPreviousBackupAlone()
    {
        File.Copy(Defaults, Live);
        File.WriteAllText(Live + ".bak", "previous");
        _registry.PatchConfigOnVersionChange(_root, "3.0.4");
        Assert.Equal(File.ReadAllText(Defaults), File.ReadAllText(Live));
        Assert.Equal("previous", File.ReadAllText(Live + ".bak"));
    }
}
