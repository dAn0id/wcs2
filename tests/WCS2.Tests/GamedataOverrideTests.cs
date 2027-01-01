using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

// Manual gamedata override (gamedata.override.json): admin-owned values that
// always win over gamedata.json and the ABI gate, degrade safely when invalid,
// and survive WCS2 updates / defaults seeding untouched.
public sealed class GamedataOverrideTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "wcs2-override-" + Guid.NewGuid().ToString("N"));

    public GamedataOverrideTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
    }

    private const string ValidOverride = """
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
    public void Load_ValidOverride_WinsOverGamedataAndDefaultsToManualMode()
    {
        Write("gamedata.json", """{ "resolution_mode": "dynamic" }""");
        Write(GamedataConfig.OverrideFileName, ValidOverride);

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.True(loaded.ManualOverrideActive);
        Assert.False(loaded.ManualOverrideInvalid);
        Assert.Equal("manual", loaded.ResolutionMode);
        Assert.StartsWith("55 48 8D 05", loaded.LinuxSignatures.TraceShape.Pattern);
        Assert.EndsWith("41 56", loaded.LinuxSignatures.TraceShape.Pattern);
    }

    [Fact]
    public void Load_OverrideWithExplicitMode_KeepsThatMode()
    {
        Write(GamedataConfig.OverrideFileName,
            ValidOverride.Replace("{", """{ "resolution_mode": "auto",""", StringComparison.Ordinal));

        GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);

        Assert.True(loaded.ManualOverrideActive);
        Assert.Equal("auto", loaded.ResolutionMode);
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

        Assert.False(loaded.ManualOverrideActive);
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
        Assert.False(loaded.ManualOverrideActive);
        Assert.False(loaded.ManualOverrideInvalid);
    }

    [Fact]
    public void Load_OldGamedataWithoutAbiGate_KeepsShippedVerifiedBuildOnly()
    {
        // Upgrade path: a pre-gate gamedata.json has no abi_gate section. The
        // shipped verified build must keep passing, nothing else may.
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
    public void Override_SurvivesDefaultsSeedingAndIsNeverSeeded()
    {
        string module = Path.Combine(dir, "module");
        string defaults = Path.Combine(module, "defaults", "configs");
        string configs = Path.Combine(module, "configs");
        Directory.CreateDirectory(defaults);
        Directory.CreateDirectory(configs);
        // Even a (hypothetical future) bundled override template must not be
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
    public void Override_NotCreatedBySeedingWhenAdminHasNone()
    {
        string module = Path.Combine(dir, "module2");
        string defaults = Path.Combine(module, "defaults", "configs");
        Directory.CreateDirectory(defaults);
        File.WriteAllText(Path.Combine(defaults, GamedataConfig.OverrideFileName), "bundled template");

        new RaceRegistry(NullLogger.Instance).EnsureConfigsSeeded(module);

        Assert.False(File.Exists(Path.Combine(module, "configs", GamedataConfig.OverrideFileName)));
    }
}
