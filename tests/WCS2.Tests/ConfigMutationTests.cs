using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Deterministic, seeded mutation tests (WCS-119) verifying that malformed or corrupted
/// <c>wcs.json</c>, <c>items.json</c>, and <c>races/*.json</c> files never cause unhandled
/// exceptions during <see cref="RaceRegistry.LoadConfig"/>, <see cref="RaceRegistry.LoadAll"/>,
/// or <see cref="RaceRegistry.ValidateConfigDirectory"/>.
///
/// Reproducibility: uses fixed <see cref="Seed"/> (20261222) and a fixed mutation table.
/// Every failure message reports Seed, File, and Mutation name for exact reproduction.
/// Note: covers the documented mutation operators below; does not claim exhaustive proof
/// over all arbitrary JSON inputs.
/// </summary>
public sealed class ConfigMutationTests : IDisposable
{
    public const int Seed = 20261222;

    private static readonly string[] SampleRaceFiles =
    [
        "undead_scourge.json",
        "flame_predator.json",
        "witch_doctor.json",
        "archon_sorcerer.json"
    ];

    private static readonly IReadOnlyCollection<string> KnownPrimitives =
        ["health", "armor", "speed", "gravity", "bonus_damage", "aoe_damage", "teleport", "freeze"];

    private static readonly IReadOnlyCollection<string> KnownHandlers =
        ["phoenix_handler", "warden_vengeance"];

    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "wcs2-mut-" + Guid.NewGuid().ToString("N"));

    public ConfigMutationTests() => Directory.CreateDirectory(_tempRoot);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    [Fact]
    public void WcsJson_DefinedAndSeededMutations_NeverCrashLoadOrValidate()
    {
        string bundledDir = FindBundledConfigDir();
        string original = File.ReadAllText(Path.Combine(bundledDir, "wcs.json"));

        foreach (var (name, mutated) in BuildMutations("wcs.json", original, isArrayRoot: false, includeActionMutation: false))
        {
            string workDir = CreateMinimalConfigDir(bundledDir, "wcs-" + name);
            File.WriteAllText(Path.Combine(workDir, "wcs.json"), mutated);

            AssertNoCrash("wcs.json", name, () =>
            {
                var registry = new RaceRegistry(NullLogger.Instance);
                var fallback = new WcsConfig { KillXp = 37 };

                WcsConfig loadedNoFallback = registry.LoadConfig(workDir);
                Assert.NotNull(loadedNoFallback);

                WcsConfig loadedWithFallback = registry.LoadConfig(workDir, fallback);
                Assert.NotNull(loadedWithFallback);

                ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(workDir, KnownPrimitives, KnownHandlers);
                Assert.NotNull(report);
                Assert.NotEmpty(report.FormatLines());
            });
        }
    }

    [Fact]
    public void ItemsJson_DefinedAndSeededMutations_NeverCrashLoadOrValidate()
    {
        string bundledDir = FindBundledConfigDir();
        string original = File.ReadAllText(Path.Combine(bundledDir, "items.json"));

        foreach (var (name, mutated) in BuildMutations("items.json", original, isArrayRoot: true, includeActionMutation: true))
        {
            string workDir = CreateMinimalConfigDir(bundledDir, "items-" + name);
            File.WriteAllText(Path.Combine(workDir, "items.json"), mutated);

            AssertNoCrash("items.json", name, () =>
            {
                var registry = new RaceRegistry(NullLogger.Instance);
                registry.LoadAll(workDir);
                Assert.NotNull(registry.Items);

                ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(workDir, KnownPrimitives, KnownHandlers);
                Assert.NotNull(report);
                Assert.NotEmpty(report.FormatLines());
            });
        }
    }

    [Fact]
    public void RaceJson_DefinedAndSeededMutations_NeverCrashLoadOrValidate()
    {
        string bundledDir = FindBundledConfigDir();
        string racesDir = Path.Combine(bundledDir, "races");

        foreach (string raceFile in SampleRaceFiles)
        {
            string original = File.ReadAllText(Path.Combine(racesDir, raceFile));
            foreach (var (name, mutated) in BuildMutations(raceFile, original, isArrayRoot: false, includeActionMutation: true))
            {
                string workDir = CreateMinimalConfigDir(bundledDir, $"race-{Path.GetFileNameWithoutExtension(raceFile)}-{name}");
                File.WriteAllText(Path.Combine(workDir, "races", raceFile), mutated);

                AssertNoCrash($"races/{raceFile}", name, () =>
                {
                    var registry = new RaceRegistry(NullLogger.Instance);
                    registry.LoadAll(workDir);
                    Assert.NotNull(registry.Races);

                    ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(workDir, KnownPrimitives, KnownHandlers);
                    Assert.NotNull(report);
                    Assert.NotEmpty(report.FormatLines());
                });
            }
        }
    }

    private static IReadOnlyList<(string Name, string Content)> BuildMutations(
        string fileLabel,
        string original,
        bool isArrayRoot,
        bool includeActionMutation)
    {
        var list = new List<(string Name, string Content)>
        {
            ("empty_file", string.Empty),
            ("whitespace_only", "   \r\n\t  "),
            ("truncated_25pct", original[..Math.Max(1, original.Length / 4)]),
            ("truncated_50pct", original[..Math.Max(1, original.Length / 2)]),
            ("truncated_75pct", original[..Math.Max(1, (original.Length * 3) / 4)]),
            ("root_null", "null"),
            ("root_wrong_type", isArrayRoot ? "{}" : "[]"),
            ("root_primitive", "42"),
            ("string_instead_of_number", ReplaceFirstNumericValue(original, "\"not_a_number\"")),
            ("negative_number", ReplaceFirstNumericValue(original, "-999999999")),
            ("huge_number", ReplaceFirstNumericValue(original, "99999999999999999999")),
            ("null_instead_of_array", ReplaceFirstArrayWithNull(original)),
            ("duplicate_property_key", DuplicateFirstProperty(original))
        };

        if (includeActionMutation)
        {
            list.Add(("unknown_primitive_broken_params", InjectBrokenAction(original, isArrayRoot)));
        }

        // Deterministic seeded character-level corruptions (5 per file) using process-stable FNV-1a seed derivation
        var rng = new Random(DeriveDeterministicSeed(Seed, fileLabel));
        for (int i = 0; i < 5; i++)
        {
            int pos = rng.Next(0, Math.Max(1, original.Length));
            char[] chars = original.ToCharArray();
            chars[pos] = (i % 3) switch
            {
                0 => '{',
                1 => '"',
                _ => '\0'
            };
            list.Add(($"seeded_corrupt_{i}_at_{pos}", new string(chars)));
        }

        return list;
    }

    [Fact]
    public void DeriveDeterministicSeed_IsProcessStableAndReproducible()
    {
        int s1 = DeriveDeterministicSeed(Seed, "wcs.json");
        int s2 = DeriveDeterministicSeed(Seed, "wcs.json");
        int sItems = DeriveDeterministicSeed(Seed, "items.json");

        Assert.Equal(s1, s2);
        Assert.NotEqual(s1, sItems);

        // Verify identical RNG sequence from derived seed
        var rngA = new Random(s1);
        var rngB = new Random(s2);
        for (int i = 0; i < 5; i++)
            Assert.Equal(rngA.Next(0, 10000), rngB.Next(0, 10000));
    }

    internal static int DeriveDeterministicSeed(int baseSeed, string fileLabel)
    {
        unchecked
        {
            uint hash = 2166136261u ^ (uint)baseSeed;
            foreach (char ch in fileLabel)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return (int)hash;
        }
    }

    private static readonly Regex NumericValueRegex = new(@"(:\s*)(-?\d+(?:\.\d+)?)", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private static string ReplaceFirstNumericValue(string json, string replacement)
        => NumericValueRegex.Replace(json, m => m.Groups[1].Value + replacement, count: 1);

    private static string ReplaceFirstArrayWithNull(string json)
    {
        int propIdx = json.IndexOf("\": [", StringComparison.Ordinal);
        if (propIdx < 0) return json;
        int open = json.IndexOf('[', propIdx);
        int depth = 0;
        for (int i = open; i < json.Length; i++)
        {
            if (json[i] == '[') depth++;
            else if (json[i] == ']')
            {
                depth--;
                if (depth == 0)
                    return json[..open] + "null" + json[(i + 1)..];
            }
        }
        return json;
    }

    private static string DuplicateFirstProperty(string json)
    {
        var m = Regex.Match(json, @"""([a-zA-Z0-9_]+)""\s*:\s*(""[^""]*""|-?\d+(?:\.\d+)?|true|false)");
        if (!m.Success) return json;
        return json.Insert(m.Index + m.Length, ", " + m.Value);
    }

    private static string InjectBrokenAction(string json, bool isArrayRoot)
    {
        const string brokenAction = """{"type":"nonexistent_mutated_primitive","target":null,"params":{"bad":[1,null,{"nested":true}]}}""";
        int actionsIdx = json.IndexOf("\"actions\"", StringComparison.Ordinal);
        if (actionsIdx >= 0)
        {
            int bracket = json.IndexOf('[', actionsIdx);
            if (bracket >= 0)
                return json.Insert(bracket + 1, brokenAction + ",");
        }
        return isArrayRoot
            ? $"[{{\"key\":\"mut_item\",\"name\":\"Mut\",\"actions\":[{brokenAction}]}}]"
            : $"{{\"key\":\"mut_race\",\"name\":\"Mut\",\"skills\":[{{\"key\":\"s1\",\"actions\":[{brokenAction}]}}]}}";
    }

    private string CreateMinimalConfigDir(string bundledDir, string suffix)
    {
        string dir = Path.Combine(_tempRoot, suffix + "-" + Guid.NewGuid().ToString("N")[..8]);
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.Copy(Path.Combine(bundledDir, "wcs.json"), Path.Combine(dir, "wcs.json"));
        File.Copy(Path.Combine(bundledDir, "items.json"), Path.Combine(dir, "items.json"));
        File.Copy(Path.Combine(bundledDir, "gamedata.json"), Path.Combine(dir, "gamedata.json"));
        File.Copy(Path.Combine(bundledDir, "races", "undead_scourge.json"), Path.Combine(racesDir, "undead_scourge.json"));
        return dir;
    }

    private static void AssertNoCrash(string file, string mutation, Action act)
    {
        try
        {
            act();
        }
        catch (Exception ex)
        {
            Assert.Fail($"Unhandled exception for Seed={Seed}, File='{file}', Mutation='{mutation}': {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static string FindBundledConfigDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "configs");
            if (File.Exists(Path.Combine(candidate, "wcs.json")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/WCS2/configs from test base directory.");
    }
}
