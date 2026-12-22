using System.Text.Json;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public sealed class TelemetryMigrationTests
{
    private const string Defaults = """{"telemetry_enabled":true}""";

    [Theory]
    [InlineData("""{"telemetry":{"enabled":false}}""", false)]
    [InlineData("""{"telemetry":{"enabled":false},"telemetry_enabled":true}""", false)]
    [InlineData("""{"telemetry_enabled":false,"telemetry":{"enabled":true},}""", false)]
    [InlineData("""{"telemetry":{"enabled":true,"endpoint":"other","interval_seconds":1}}""", true)]
    [InlineData("""{"telemetry_enabled":false}""", false)]
    [InlineData("""{}""", true)]
    public void UpgradeRespectsOptOut(string original, bool expected)
    {
        var patch = WcsJsonPatcher.TryAddMissingKeys(original, Defaults, "3.1.0");
        Assert.True(patch.Success, patch.Error);
        var config = JsonSerializer.Deserialize<WcsConfig>(patch.PatchedText!, new JsonSerializerOptions
            { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip });
        Assert.Equal(expected, config!.TelemetryEnabled);
        Assert.DoesNotContain("\"telemetry\"", patch.PatchedText);
        Assert.Equal(patch.PatchedText, WcsJsonPatcher.TryAddMissingKeys(patch.PatchedText!, Defaults, "3.1.0").PatchedText);
    }

    [Fact]
    public void PreviewDowngradeAndReturnPreserveOptOutAndRollBackFailedInstall()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string live = Path.Combine(dir.CreateSubdirectory("configs").FullName, "wcs.json");
            string defaults = Path.Combine(dir.CreateSubdirectory("defaults/configs").FullName, "wcs.json");
            const string original = """{"telemetry_enabled": false, /* keep */ "custom": 9}""";
            File.WriteAllText(live, original);
            File.WriteAllText(defaults, Defaults);
            Assert.Null(UpdateService.StageLegacyConfig(dir.FullName, dir.FullName, dir.FullName));
            File.WriteAllText(defaults, """{"telemetry":{"enabled":true}}""");
            var change = UpdateService.StageLegacyConfig(dir.FullName, dir.FullName, dir.FullName)!;
            var install = (change.SrcFile, change.DestPath);
            Assert.Throws<FileNotFoundException>(() => UpdateService.ApplyFilesWithRollback(
                [install, (Path.Combine(dir.FullName, "missing"), Path.Combine(dir.FullName, "WCS2.dll"))], null, change));
            Assert.Equal(original, File.ReadAllText(live));
            UpdateService.ApplyFilesWithRollback([install], null, change);
            string legacy = File.ReadAllText(live);
            Assert.Contains("\"telemetry\": { \"enabled\": false }", legacy);
            Assert.Equal(original, ConfigText.ConvertTelemetry(legacy));
        }
        finally { dir.Delete(true); }
    }
}
