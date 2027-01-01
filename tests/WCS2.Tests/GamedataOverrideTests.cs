using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

// Manual gamedata override (gamedata.override.json): admin-owned, signatures-only
// values that stay separate from gamedata.json, report invalid settings
// (including conflicting auto/dynamic modes and numeric addresses), and survive
// WCS2 updates / defaults seeding untouched while being revalidated per module.
public sealed class GamedataOverrideTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "wcs2-override-" + Guid.NewGuid().ToString("N"));

    public GamedataOverrideTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
    }

    internal const string ValidOverride = """
        {
          "linux_signatures": {
            "trace_shape": { "pattern": "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89 F7 41 56" },
            "game_trace_manager": { "pattern": "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", "rip_offset": 3, "instr_size": 7 },
            "trace_filter_vtable": { "pattern": "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF 48 B8", "rip_offset": 3, "instr_size": 7 }
          }
        }
        """;

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(dir, name), content);

    [Fact]
    public void Load_ValidOverride_PreservesPrimaryModeAndPatterns()
    {
        Write("gamedata.json", """{ "resolution_mode": "dynamic" }""");
        Write(GamedataConfig.OverrideFileName, ValidOverride);

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.NotNull(loaded.ManualFallback);
        Assert.False(loaded.ManualOverrideInvalid);
        Assert.Equal("dynamic", loaded.ResolutionMode);
        Assert.Equal(new GamedataConfig().LinuxSignatures.TraceShape.Pattern, loaded.LinuxSignatures.TraceShape.Pattern);
        Assert.StartsWith("55 48 8D 05", loaded.ManualFallback.TraceShape.Pattern);
        Assert.EndsWith("41 56", loaded.ManualFallback.TraceShape.Pattern);
    }

    [Fact]
    public void Load_OverrideWithExplicitManualMode_LeavesAutoEnabled()
    {
        Write(GamedataConfig.OverrideFileName,
            ValidOverride.Replace("{", """{ "resolution_mode": "gamedata",""", StringComparison.Ordinal));

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.NotNull(loaded.ManualFallback);
        Assert.Equal("auto", loaded.ResolutionMode);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("dynamic")]
    public void Load_OverrideWithConflictingMode_IsInvalid(string mode)
    {
        // Signatures-only: auto/dynamic would bypass the admin patterns entirely
        // (zero manual lookups), so validation and loading reject the conflict.
        Write(GamedataConfig.OverrideFileName,
            ValidOverride.Replace("{", $$"""{ "resolution_mode": "{{mode}}",""", StringComparison.Ordinal));

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.Null(loaded.ManualFallback);
        Assert.True(loaded.ManualOverrideInvalid);
        Assert.Contains("conflicting resolution_mode", loaded.ManualOverrideInvalidReason);
        Assert.Contains("signatures-only", loaded.ManualOverrideInvalidReason);
    }

    [Theory]
    [InlineData("""{ "linux_signatures": { "trace_shape": { "pattern": "0x171aa00" }, "game_trace_manager": { "pattern": "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", "rip_offset": 3, "instr_size": 7 }, "trace_filter_vtable": { "pattern": "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF", "rip_offset": 3, "instr_size": 7 } } }""")]
    [InlineData("""{ "linux_signatures": { "trace_shape": { "pattern": "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89", "address": 15123456 }, "game_trace_manager": { "pattern": "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", "rip_offset": 3, "instr_size": 7 }, "trace_filter_vtable": { "pattern": "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF", "rip_offset": 3, "instr_size": 7 } } }""")]
    [InlineData("""{ "linux_signatures": { "trace_shape": { "pattern": "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89", "offset": 15123456 }, "game_trace_manager": { "pattern": "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", "rip_offset": 3, "instr_size": 7 }, "trace_filter_vtable": { "pattern": "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF", "rip_offset": 3, "instr_size": 7 } } }""")]
    public void Load_OverrideWithNumericAddress_IsInvalid(string content)
    {
        // Patterns + RIP metadata only; no direct numeric addresses.
        Write(GamedataConfig.OverrideFileName, content);

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.Null(loaded.ManualFallback);
        Assert.True(loaded.ManualOverrideInvalid);
        Assert.Contains("direct numeric addresses", loaded.ManualOverrideInvalidReason);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "resolution_mode": "manual" }""")] // no linux_signatures
    [InlineData("""{ "linux_signatures": { "trace_shape": { "pattern": "55 48 8D 05 ? ? ? ? 48 89 E5 41 57" } } }""")] // partial
    [InlineData("""{ "resolution_mode": "bogus", "linux_signatures": { "trace_shape": { "pattern": "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89" }, "game_trace_manager": { "pattern": "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", "rip_offset": 3, "instr_size": 7 }, "trace_filter_vtable": { "pattern": "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF", "rip_offset": 3, "instr_size": 7 } } }""")]
    public void Load_InvalidOverride_IsFlaggedInvalidNotSilentlyIgnored(string content)
    {
        Write(GamedataConfig.OverrideFileName, content);

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.Null(loaded.ManualFallback);
        Assert.True(loaded.ManualOverrideInvalid);
        Assert.False(string.IsNullOrWhiteSpace(loaded.ManualOverrideInvalidReason));
    }

    [Fact]
    public void Load_WeakManualPattern_IsInvalid()
    {
        Write(GamedataConfig.OverrideFileName, ValidOverride.Replace(
            "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89 F7 41 56", "55 48 89 E5", StringComparison.Ordinal));

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.True(loaded.ManualOverrideInvalid);
        Assert.Contains("trace_shape", loaded.ManualOverrideInvalidReason);
    }

    [Fact]
    public void Load_NoOverride_NoManualFlags()
    {
        Write("gamedata.json", """{ "resolution_mode": "auto" }""");
        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);
        Assert.Null(loaded.ManualFallback);
        Assert.False(loaded.ManualOverrideInvalid);
    }

    [Fact]
    public void Load_OldGamedataWithoutAbiGate_KeepsShippedVerifiedBuildOnly()
    {
        // Upgrade path: a gamedata.json without abi_gate has no verified-build
        // record. The shipped build stays verified; others revalidate.
        Write("gamedata.json", """{ "resolution_mode": "auto", "linux_signatures": {} }""");

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.Equal([AbiGateConfig.ShippedVerifiedBuildId], loaded.AbiGate.VerifiedBuildIds);
        Assert.Equal([AbiGateConfig.ShippedVerifiedSha256], loaded.AbiGate.VerifiedSha256);
        Assert.False(loaded.AbiGate.AllowUnverifiedBuild);
    }

    [Fact]
    public void Load_ExplicitEmptyVerifiedLists_ReplaceShippedDefaults()
    {
        Write("gamedata.json", """{ "abi_gate": { "verified_build_ids": [], "verified_sha256": [] } }""");

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.Empty(loaded.AbiGate.VerifiedBuildIds);
        Assert.Empty(loaded.AbiGate.VerifiedSha256);
    }

    [Fact]
    public void Module_ReleaseUpdateReplacesPrimaryWithoutTouchingLocalFiles()
    {
        string defaults = Directory.CreateDirectory(Path.Combine(dir, "defaults", "configs")).FullName;
        string live = Directory.CreateDirectory(Path.Combine(dir, "configs")).FullName;
        string primary = Path.Combine(defaults, "gamedata.json");
        string legacy = Path.Combine(live, "gamedata.json");
        string admin = Path.Combine(live, GamedataConfig.OverrideFileName);
        var registry = new RaceRegistry(NullLogger.Instance);
        File.WriteAllText(primary, """{"resolution_mode":"auto"}""");
        File.WriteAllText(Path.Combine(defaults, GamedataConfig.OverrideFileName), """{"enabled":false}""");
        registry.EnsureConfigsSeeded(dir);
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(admin));

        const string old = """{"resolution_mode":"dynamic","abi_gate":{"allow_unverified_build":true}}""";
        File.WriteAllText(legacy, old);
        File.WriteAllText(admin, ValidOverride);
        var before = GamedataConfig.LoadForModule(dir, NullLogger.Instance);
        Assert.Equal("auto", before.ResolutionMode);
        Assert.False(before.AbiGate.AllowUnverifiedBuild);
        Assert.NotNull(before.ManualFallback);

        File.WriteAllText(primary, ValidOverride);
        registry.EnsureConfigsSeeded(dir);
        var after = GamedataConfig.LoadForModule(dir, NullLogger.Instance);
        Assert.NotEqual(before.LinuxSignatures.TraceShape.Pattern, after.LinuxSignatures.TraceShape.Pattern);
        Assert.Equal(before.ManualFallback.TraceShape.Pattern, after.LinuxSignatures.TraceShape.Pattern);
        Assert.NotNull(after.ManualFallback);
        Assert.Equal(old, File.ReadAllText(legacy));
        Assert.Equal(ValidOverride, File.ReadAllText(admin));
        Assert.DoesNotContain(DefaultConfigSync.EnumerateSyncable(dir),
            c => c.RelativePath.StartsWith("gamedata", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Module_MissingOrBrokenBundleUsesBuiltInsAndKeepsAdminSet(bool broken)
    {
        string live = Directory.CreateDirectory(Path.Combine(dir, "configs")).FullName;
        File.WriteAllText(Path.Combine(live, "gamedata.json"), """{"resolution_mode":"dynamic"}""");
        File.WriteAllText(Path.Combine(live, GamedataConfig.OverrideFileName), ValidOverride);
        if (broken)
        {
            Directory.CreateDirectory(Path.Combine(dir, "defaults", "configs"));
            File.WriteAllText(Path.Combine(dir, GamedataConfig.BundledPath), "{broken");
        }
        var config = GamedataConfig.LoadForModule(dir, NullLogger.Instance);
        Assert.Equal("auto", config.ResolutionMode);
        Assert.NotNull(config.ManualFallback);
        Assert.Equal(new GamedataConfig().LinuxSignatures.TraceShape.Pattern, config.LinuxSignatures.TraceShape.Pattern);
    }

    [Fact]
    public void Module_ValidationChecksOnlyBundledPrimaryAndLiveOverride()
    {
        string live = Directory.CreateDirectory(Path.Combine(dir, "configs")).FullName;
        Directory.CreateDirectory(Path.Combine(live, "races"));
        Directory.CreateDirectory(Path.Combine(dir, "defaults", "configs"));
        File.WriteAllText(Path.Combine(live, "gamedata.json"), "{bad legacy");
        File.WriteAllText(Path.Combine(dir, "defaults", "configs", GamedataConfig.OverrideFileName), "{bad template");
        File.WriteAllText(Path.Combine(dir, GamedataConfig.BundledPath), "{}");
        var report = RaceRegistry.ValidateModule(dir, [], []);
        Assert.DoesNotContain(report.Issues, i => i.File.Contains("gamedata"));
        Assert.False(File.Exists(Path.Combine(live, GamedataConfig.OverrideFileName)));

        File.WriteAllText(Path.Combine(dir, GamedataConfig.BundledPath), "{bad primary");
        File.WriteAllText(Path.Combine(live, GamedataConfig.OverrideFileName), "{bad override");
        report = RaceRegistry.ValidateModule(dir, [], []);
        Assert.Contains(report.Issues, i => i.File == GamedataConfig.BundledPath);
        Assert.Contains(report.Issues, i => i.File == GamedataConfig.OverrideFileName);
    }

    [Fact]
    public void Override_SurvivesDefaultsSeedingAndIsNeverSynced()
    {
        string module = Path.Combine(dir, "module");
        string defaults = Path.Combine(module, "defaults", "configs");
        string configs = Path.Combine(module, "configs");
        Directory.CreateDirectory(defaults);
        Directory.CreateDirectory(configs);
        // The bundled override template must not be
        // seeded over / next to the admin's file.
        File.WriteAllText(Path.Combine(defaults, GamedataConfig.OverrideFileName), "bundled template");
        File.WriteAllText(Path.Combine(defaults, "gamedata.json"), "bundled gamedata");
        string adminOverride = Path.Combine(configs, GamedataConfig.OverrideFileName);
        File.WriteAllText(adminOverride, ValidOverride);

        var registry = new RaceRegistry(NullLogger.Instance);
        registry.EnsureConfigsSeeded(module);
        registry.EnsureConfigsSeeded(module);

        Assert.Equal(ValidOverride, File.ReadAllText(adminOverride));
        // Defaults sync only ever offers items/races, never the override.
        Assert.DoesNotContain(DefaultConfigSync.EnumerateSyncable(module),
            c => c.RelativePath.Contains("override", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Override_SeedsDisabledTemplateAndRecreatesMissingFile()
    {
        var registry = new RaceRegistry(NullLogger.Instance);
        string defaults = Directory.CreateDirectory(Path.Combine(dir, "defaults", "configs")).FullName;
        string name = GamedataConfig.OverrideFileName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "defaults", "configs", name), Path.Combine(defaults, name));
        string live = Path.Combine(dir, "configs", name);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            registry.EnsureConfigsSeeded(dir);
            string text = File.ReadAllText(live);
            Assert.Contains("wcs_reload validate", text);
            Assert.Contains("wcs_tracetest", text);
            Assert.Contains("\"mode\": \"fallback\"", text);
            Assert.True(GamedataConfig.TryParseManualOverride(live, out var manual, out var reason), reason);
            Assert.Null(manual);
            File.Delete(live);
        }
    }

    [Theory]
    [InlineData("fallback", false)]
    [InlineData("override", true)]
    public void Override_PriorityIsIndependentOfPrimaryMode(string mode, bool preferred)
    {
        Write(GamedataConfig.OverrideFileName, "{\"enabled\":true,\"mode\":\"" + mode + "\"," + ValidOverride[1..]);
        var config = GamedataConfig.Load(dir, NullLogger.Instance);
        Assert.NotNull(config.ManualFallback);
        Assert.Equal(preferred, config.PreferManualSignatures);
        Assert.Equal("auto", config.ResolutionMode);
    }

    [Theory]
    [InlineData("""{ "enabled": "true" }""")]
    [InlineData("""{ "enabled": true, "mode": "bad" }""")]
    [InlineData("""{ "mode": "override" }""")]
    [InlineData("""{ "enabled": true, "mode": "fallback", "linux_signatures": {} }""")]
    public void Override_InvalidSwitchesOrIncompleteSetDoNotActivate(string input)
    {
        Write(GamedataConfig.OverrideFileName, input);
        var config = GamedataConfig.Load(dir, NullLogger.Instance);
        Assert.True(config.ManualOverrideInvalid);
        Assert.Null(config.ManualFallback);
        Assert.False(config.PreferManualSignatures);
    }
}
