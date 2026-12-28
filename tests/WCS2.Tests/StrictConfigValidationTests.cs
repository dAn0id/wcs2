using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CounterStrikeSharp.API.Modules.Timers;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using Xunit;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

[Trait("Category", "ConfigValidation")]
public sealed class StrictConfigValidationTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonDocumentOptions JsonDocOpts = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Lazy<EngineMetadata> Engine = new(LoadEngineMetadata);
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    // --- 1. Bundled Config Validation ---

    [Fact]
    public void RaceBuilder_HtmlIsValidUtf8()
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "wcs2-race-builder.html");
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        string html = utf8.GetString(File.ReadAllBytes(path));
        Assert.DoesNotContain("\uFFFD", html);
    }

    [Fact]
    public void BundledConfigs_PassStrictValidationWithZeroWarningsOrErrors()
    {
        string configDir = FindBundledConfigDir();
        EngineMetadata meta = Engine.Value;
        var validator = new StrictConfigValidator(meta);

        List<string> errors = validator.ValidateConfigDirectory(configDir);

        Assert.True(
            errors.Count == 0,
            $"Strict validation failed with {errors.Count} error(s):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
    }

    [Fact]
    public void BundledRacesAndBuilderDocumentEveryGlobalSetting()
    {
        var dir = Path.Combine(FindBundledConfigDir(), "races");
        var builder = File.ReadAllText(Path.Combine(dir, "wcs2-race-builder.html"));
        const string marker = "const RACE_HELP = ";
        int start = builder.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += marker.Length;
        using var help = JsonDocument.Parse(builder[start..builder.IndexOf("};", start, StringComparison.Ordinal)] + "}");
        var fields = typeof(RaceDefinition).GetProperties()
            .Select(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonPropertyNameAttribute>()?.Name)
            .OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(fields, help.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            var text = File.ReadAllText(file).ReplaceLineEndings("\n");
            using var doc = JsonDocument.Parse(text, JsonDocOpts);
            var race = doc.RootElement;
            Assert.Equal(0, race.GetProperty("max_level").GetInt32());
            Assert.True(race.GetProperty("enabled").GetBoolean());
            foreach (var name in fields)
            {
                Assert.True(race.TryGetProperty(name, out _), $"{file} lacks {name}");
                var note = help.RootElement.GetProperty(name).GetString();
                var line = Assert.Single(text.Split('\n'), l => l.StartsWith($"  \"{name}\":", StringComparison.Ordinal));
                Assert.EndsWith($"  // {note}", line);
            }
        }
    }

    [Fact]
    public void FatGuy_UnlocksAt100WithSeparateAbilityAndUltimate()
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "fat_guy.json");
        var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(path), JsonOpts)!;
        Assert.Equal(100, race.RequiredLevel);
        Assert.Equal(40, race.GetEffectiveMaxLevel());
        Assert.Equal(5, race.Skills.Count);
        Assert.All(race.Skills, skill => Assert.Equal(8, skill.MaxLevel));
        var snack = Assert.Single(race.Skills, s => s.Trigger == SkillTrigger.PlayerAbility);
        Assert.Equal(300, snack.Actions.Single().GetLevelInt("cost", 1));
        Assert.True(snack.Actions.Single().GetBool("cap_at_max_health"));
        var stomp = Assert.Single(race.Skills, s => s.Trigger == SkillTrigger.PlayerUltimate);
        Assert.Equal(8, stomp.RequiredLevel);
        var impact = Assert.Single(stomp.Actions);
        Assert.Equal("ground_slam", impact.Type);
        Assert.False(impact.IgnoresArmor());
        Assert.Equal(8, stomp.Cooldowns.Count);
        Assert.Equal(30f, stomp.Cooldowns.First());
        Assert.Equal(18f, stomp.Cooldowns.Last());
        Assert.Equal(250f, impact.GetLevelFloat("radius", 1));
        Assert.Equal(450f, impact.GetLevelFloat("radius", 8));
        Assert.Equal(65f, impact.GetLevelFloat("damage", 8));
    }

    [Theory]
    [InlineData(1, "soul_harvest", SkillTrigger.PlayerAbility, 0, "skull", "red")]
    [InlineData(3, "hex", SkillTrigger.PlayerUltimate, 8, "mask", "gold")]
    public void WitchDoctor_ActiveSkillSlots(int index, string key, SkillTrigger trigger, int level, string icon, string color)
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "witch_doctor.json");
        var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(path), JsonOpts)!;
        var skill = race.Skills[index];
        Assert.Equal(key, skill.Key);
        Assert.Equal(trigger, skill.Trigger);
        Assert.Equal(level, skill.RequiredLevel);
        Assert.Equal(icon, skill.Icon);
        Assert.Equal(color, skill.IconColor);
    }

    [Fact]
    public void WitchDoctor_SpiritWalkSpeedByRank()
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "witch_doctor.json");
        var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(path), JsonOpts)!;
        var skill = Assert.Single(race.Skills, skill => skill.Key == "spirit_walk");
        var walk = Assert.Single(skill.Actions, action => action.Type == "spirit_walk");
        Assert.Equal(new[] { 1.20f, 1.27f, 1.34f, 1.41f, 1.49f, 1.56f, 1.63f, 1.70f },
            Enumerable.Range(1, skill.MaxLevel).Select(rank => walk.GetLevelFloat("speed_multiplier", rank)));
    }

    [Fact]
    public void WitchDoctor_ToxicCloudDamageAndRadiusByRank()
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "witch_doctor.json");
        var race = JsonSerializer.Deserialize<RaceDefinition>(File.ReadAllText(path), JsonOpts)!;
        var cloud = Assert.Single(race.Skills, skill => skill.Key == "toxic_cloud");
        var smoke = Assert.Single(cloud.Actions, action => action.Type == "poison_smoke");
        Assert.Equal(0.5f, smoke.GetLevelFloat("interval", 1));
        Assert.Equal(new[] { 130f, 145f, 155f, 170f, 185f, 200f, 210f, 225f },
            Enumerable.Range(1, cloud.MaxLevel).Select(rank => smoke.GetLevelFloat("radius", rank)));
        Assert.Equal(new[] { 3f, 3.75f, 4.5f, 5.25f, 6f, 6.75f, 7.5f, 9f },
            Enumerable.Range(1, cloud.MaxLevel).Select(rank => smoke.GetLevelFloat("damage", rank)));
    }

    [Fact]
    public void RaceBuilder_EffectPickerMatchesPlugin()
    {
        using var catalog = ParseRaceBuilderCatalog(Path.Combine(FindBundledConfigDir(), "races", "wcs2-race-builder.html"));
        var effect = catalog.RootElement.GetProperty("primitives").EnumerateArray()
            .Single(p => p.GetProperty("key").GetString() == "skill_fx");
        var choices = effect.GetProperty("fields")[0].GetProperty("choices").EnumerateArray()
            .Select(c => c.GetString()).Order(StringComparer.Ordinal);
        Assert.Equal(Enum.GetNames<SkillFx>().Select(s => s.ToLowerInvariant()).Order(StringComparer.Ordinal), choices);
    }

    // --- 2. Race Builder Parity & Recommended Presets ---

    [Fact]
    public void RaceWizard_UsesDistinctRecommendedSkillsAndKnownIcons()
    {
        string path = Path.Combine(FindBundledConfigDir(), "races", "wcs2-race-builder.html");
        string html = File.ReadAllText(path);
        using var catalog = ParseRaceBuilderCatalog(path);
        var presets = catalog.RootElement.GetProperty("recommended");

        JsonDocument ReadConstant(string name)
        {
            string marker = $"const {name} = ";
            int start = html.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(start >= 0, $"Missing {name}");
            start += marker.Length;
            return JsonDocument.Parse(html[start..html.IndexOf(';', start)], JsonDocOpts);
        }

        using var groups = ReadConstant("WIZARD_GROUPS");
        using var icons = ReadConstant("SKILL_ICONS");
        using var mappings = ReadConstant("PRIMITIVE_ICONS");
        using var colors = ReadConstant("PRIMITIVE_COLORS");
        var artwork = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var primitive in catalog.RootElement.GetProperty("primitives").EnumerateArray())
        {
            var key = primitive.GetProperty("key").GetString()!;
            var icon = mappings.RootElement.GetProperty(key).GetString()!;
            Assert.True(artwork.Add(icon), $"Duplicate artwork for {key}");
            Assert.True(icons.RootElement.TryGetProperty(icon, out _), key);
            var skill = new SkillDefinition { Key = "custom", Actions = [new() { Type = key }] };
            var slot = WCS2.Hud.SkillSlot.Create(skill, 1, 0);
            Assert.Equal(icon, slot.Icon);
            Assert.Equal(colors.RootElement.GetProperty(key).GetString(), slot.IconColor);
            Assert.Equal(icon, WCS2.Hud.PanoramaMenus.Icon(skill));
        }
        Assert.Equal(artwork.Count, mappings.RootElement.EnumerateObject().Count());

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(5, groups.RootElement.GetArrayLength());
        int index = 0;
        foreach (var group in groups.RootElement.EnumerateArray())
        {
            var choices = group[1];
            Assert.Equal(index == 3, choices.TryGetProperty("", out _));
            Assert.Contains(choices.EnumerateObject(), option => option.Name.Length > 0);
            foreach (var option in choices.EnumerateObject())
            {
                Assert.True(icons.RootElement.TryGetProperty(option.Value.GetString()!, out _), option.Name);
                if (option.Name.Length == 0) continue;
                var skill = presets.GetProperty(option.Name);
                Assert.True(keys.Add(skill.GetProperty("skill_key").GetString()!), option.Name);
                var trigger = skill.GetProperty("trigger").GetString();
                Assert.Equal(index == 3, trigger == "PlayerAbility");
                Assert.Equal(index == 4, trigger == "PlayerUltimate");
            }
            index++;
        }
    }

    [Fact]
    public void RaceBuilderCatalog_HasBidirectionalParityWithEngine()
    {
        string htmlPath = Path.Combine(FindBundledConfigDir(), "races", "wcs2-race-builder.html");
        using JsonDocument catalogDoc = ParseRaceBuilderCatalog(htmlPath);
        JsonElement root = catalogDoc.RootElement;
        EngineMetadata meta = Engine.Value;
        var errors = new List<string>();

        var builderPrimitives = ReadUniqueKeySet(root, "primitives", "wcs2-race-builder.html", errors);
        var builderHandlers = ReadUniqueKeySet(root, "handlers", "wcs2-race-builder.html", errors);
        var builderTargets = ReadUniqueKeySet(root, "targets", "wcs2-race-builder.html", errors);
        var builderTriggers = ReadUniqueKeySet(root, "triggers", "wcs2-race-builder.html", errors);

        foreach (string prim in meta.Primitives.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!builderPrimitives.Contains(prim))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'primitives': missing engine primitive '{prim}'.");
        }

        foreach (string prim in builderPrimitives.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (!meta.Primitives.Contains(prim))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'primitives': unknown primitive '{prim}' not registered in SkillExecutionEngine.");
        }

        foreach (string handler in meta.Handlers.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
        {
            if (!builderHandlers.Contains(handler))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'handlers': missing engine custom handler '{handler}'.");
        }

        foreach (string handler in builderHandlers.OrderBy(h => h, StringComparer.OrdinalIgnoreCase))
        {
            if (!meta.Handlers.Contains(handler))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'handlers': unknown custom handler '{handler}' not registered in SkillExecutionEngine.");
        }

        foreach (string target in builderTargets.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
        {
            if (!meta.Targets.Contains(target))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'targets': unknown target selector '{target}'.");
        }

        foreach (string trigger in builderTriggers.OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<SkillTrigger>(trigger, ignoreCase: true, out SkillTrigger parsed) || !Enum.IsDefined(parsed))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'triggers': invalid trigger '{trigger}'.");
        }

        Assert.NotEmpty(builderPrimitives);
        Assert.NotEmpty(builderHandlers);
        Assert.True(
            errors.Count == 0,
            $"Race Builder parity failed with {errors.Count} error(s):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
    }

    [Fact]
    public void RaceBuilderRecommendedPresets_ExportValidRacesPassingStrictValidation()
    {
        string htmlPath = Path.Combine(FindBundledConfigDir(), "races", "wcs2-race-builder.html");
        using JsonDocument catalogDoc = ParseRaceBuilderCatalog(htmlPath);
        JsonElement root = catalogDoc.RootElement;

        var primitiveSpecs = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement prim in root.GetProperty("primitives").EnumerateArray())
        {
            string? key = prim.GetProperty("key").GetString();
            if (!string.IsNullOrWhiteSpace(key))
                primitiveSpecs[key] = prim;
        }

        JsonElement recommended = root.GetProperty("recommended");
        Assert.Equal(JsonValueKind.Object, recommended.ValueKind);

        var errors = new List<string>();
        var presetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validator = new StrictConfigValidator(Engine.Value);

        string tempDir = CreateTempDir();
        string racesDir = Path.Combine(tempDir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(tempDir, "items.json"), "[]");

        foreach (JsonProperty prop in recommended.EnumerateObject())
        {
            string presetKey = prop.Name;
            presetKeys.Add(presetKey);
            string virtualFile = $"races/wcs2-race-builder.html#recommended/{presetKey}";

            primitiveSpecs.TryGetValue(presetKey, out JsonElement spec);
            string exportedJson = SynthesizeRaceJsonFromPreset(
                presetKey,
                prop.Value,
                spec.ValueKind == JsonValueKind.Object ? spec : null,
                maxLevel: 8,
                virtualFile,
                errors);

            validator.ValidateRaceJson(exportedJson, virtualFile, new HashSet<string>(StringComparer.OrdinalIgnoreCase), errors);
            File.WriteAllText(Path.Combine(racesDir, $"preset_{presetKey}.json"), exportedJson);
        }

        Assert.NotEmpty(presetKeys);

        foreach (string prim in primitiveSpecs.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            if (!presetKeys.Contains(prim))
                errors.Add($"[races/wcs2-race-builder.html] catalog field 'recommended': missing recommended preset for primitive '{prim}'.");
        }

        // Also verify all synthesized presets load cleanly together through RaceRegistry + ValidateAgainstEngine
        var logger = new CapturingLogger();
        var registry = new RaceRegistry(logger);
        registry.LoadAll(tempDir);
        registry.ValidateAgainstEngine(Engine.Value.Primitives, Engine.Value.Handlers);

        foreach (var (level, message) in logger.ErrorsAndWarnings)
            errors.Add($"[races/wcs2-race-builder.html#recommended] registry {level.ToString().ToLowerInvariant()}: {message}");

        Assert.True(
            errors.Count == 0,
            $"Race Builder recommended preset validation failed with {errors.Count} error(s):{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
    }

    // --- 3. Negative Unit Tests ---

    [Fact]
    public void StrictValidator_RejectsUnknownPrimitive()
    {
        const string json = """
            {
              "key": "bad_prim_race",
              "name": "Bad Prim Race",
              "skills": [
                {
                  "key": "vampiric_aura",
                  "name": "Vampiric Aura",
                  "trigger": "PlayerAttacker",
                  "max_level": 4,
                  "actions": [
                    { "type": "totally_fake_primitive", "target": "self" }
                  ]
                }
              ]
            }
            """;

        List<string> errors = ValidateSingleRace(json, "races/bad_prim_race.json");

        Assert.Contains(errors, e =>
            e.Contains("races/bad_prim_race.json", StringComparison.Ordinal) &&
            e.Contains("skill 'vampiric_aura'", StringComparison.Ordinal) &&
            e.Contains("field 'actions[0].type'", StringComparison.Ordinal) &&
            e.Contains("totally_fake_primitive", StringComparison.Ordinal));
    }

    [Fact]
    public void StrictValidator_RejectsUnknownCustomHandler()
    {
        const string json = """
            {
              "key": "bad_handler_race",
              "name": "Bad Handler Race",
              "custom_handler": "missing_race_handler",
              "skills": [
                {
                  "key": "phoenix_strike",
                  "name": "Phoenix Strike",
                  "trigger": "PlayerDeath",
                  "max_level": 4,
                  "custom_handler": "missing_skill_handler",
                  "actions": []
                }
              ]
            }
            """;

        List<string> errors = ValidateSingleRace(json, "races/bad_handler_race.json");

        Assert.Contains(errors, e =>
            e.Contains("races/bad_handler_race.json", StringComparison.Ordinal) &&
            e.Contains("race 'bad_handler_race'", StringComparison.Ordinal) &&
            e.Contains("field 'custom_handler'", StringComparison.Ordinal) &&
            e.Contains("missing_race_handler", StringComparison.Ordinal));

        Assert.Contains(errors, e =>
            e.Contains("races/bad_handler_race.json", StringComparison.Ordinal) &&
            e.Contains("skill 'phoenix_strike'", StringComparison.Ordinal) &&
            e.Contains("field 'custom_handler'", StringComparison.Ordinal) &&
            e.Contains("missing_skill_handler", StringComparison.Ordinal));
    }

    [Fact]
    public void StrictValidator_RejectsUnknownTargetSelector()
    {
        const string json = """
            {
              "key": "bad_target_race",
              "name": "Bad Target Race",
              "skills": [
                {
                  "key": "frost_nova",
                  "name": "Frost Nova",
                  "trigger": "PlayerUltimate",
                  "max_level": 4,
                  "actions": [
                    { "type": "health", "target": "mars_orbit" }
                  ]
                }
              ]
            }
            """;

        List<string> errors = ValidateSingleRace(json, "races/bad_target_race.json");

        Assert.Contains(errors, e =>
            e.Contains("races/bad_target_race.json", StringComparison.Ordinal) &&
            e.Contains("skill 'frost_nova'", StringComparison.Ordinal) &&
            e.Contains("field 'actions[0].target'", StringComparison.Ordinal) &&
            e.Contains("mars_orbit", StringComparison.Ordinal));
    }

    [Fact]
    public void StrictValidator_RejectsInvalidEnumValues()
    {
        const string itemsJson = """
            [
              {
                "key": "cursed_ring",
                "name": "Cursed Ring",
                "category": "Shop",
                "cost": 500,
                "buy_mode": 99,
                "duration": -5,
                "trigger": 777,
                "actions": [
                  { "type": "health", "target": "self" }
                ]
              }
            ]
            """;

        List<string> itemErrors = ValidateItemsJson(itemsJson, "items.json");

        Assert.Contains(itemErrors, e =>
            e.Contains("items.json", StringComparison.Ordinal) &&
            e.Contains("item 'cursed_ring'", StringComparison.Ordinal) &&
            e.Contains("field 'buy_mode'", StringComparison.Ordinal));

        Assert.Contains(itemErrors, e =>
            e.Contains("items.json", StringComparison.Ordinal) &&
            e.Contains("item 'cursed_ring'", StringComparison.Ordinal) &&
            e.Contains("field 'duration'", StringComparison.Ordinal));

        Assert.Contains(itemErrors, e =>
            e.Contains("items.json", StringComparison.Ordinal) &&
            e.Contains("item 'cursed_ring'", StringComparison.Ordinal) &&
            e.Contains("field 'trigger'", StringComparison.Ordinal));

        const string raceIntTriggerJson = """
            {
              "key": "bad_enum_race",
              "name": "Bad Enum Race",
              "skills": [
                {
                  "key": "broken_trigger",
                  "name": "Broken Trigger",
                  "trigger": 999,
                  "max_level": 4,
                  "actions": []
                }
              ]
            }
            """;

        List<string> raceIntErrors = ValidateSingleRace(raceIntTriggerJson, "races/bad_enum_race.json");
        Assert.Contains(raceIntErrors, e =>
            e.Contains("races/bad_enum_race.json", StringComparison.Ordinal) &&
            e.Contains("skill 'broken_trigger'", StringComparison.Ordinal) &&
            e.Contains("field 'trigger'", StringComparison.Ordinal));

        const string raceStrTriggerJson = """
            {
              "key": "bad_str_enum_race",
              "name": "Bad Str Enum Race",
              "skills": [
                {
                  "key": "broken_str_trigger",
                  "name": "Broken Str Trigger",
                  "trigger": "OnMoonLanding",
                  "max_level": 4,
                  "actions": []
                }
              ]
            }
            """;

        List<string> raceStrErrors = ValidateSingleRace(raceStrTriggerJson, "races/bad_str_enum_race.json");
        Assert.Contains(raceStrErrors, e =>
            e.Contains("races/bad_str_enum_race.json", StringComparison.Ordinal) &&
            e.Contains("skill 'broken_str_trigger'", StringComparison.Ordinal) &&
            e.Contains("field 'trigger'", StringComparison.Ordinal));
    }

    [Fact]
    public void StrictValidator_RejectsNegativeClampedNullAndDuplicateValues()
    {
        const string raceJson = """
            {
              "key": "clamped_race",
              "name": "Clamped Race",
              "required_level": -1,
              "max_level": -5,
              "team_limit": -2,
              "restrict_team": 4,
              "skills": [
                {
                  "key": "dup_skill",
                  "name": "First",
                  "trigger": "PlayerSpawn",
                  "max_level": 0,
                  "required_level": -3,
                  "cooldowns": [-1.5],
                  "chances": [150],
                  "actions": [
                    { "type": "health", "target": "self", "delay": -0.5 }
                  ]
                },
                {
                  "key": "DUP_SKILL",
                  "name": "Duplicate",
                  "trigger": "PlayerSpawn",
                  "max_level": 4,
                  "actions": []
                }
              ]
            }
            """;

        List<string> raceErrors = ValidateSingleRace(raceJson, "races/clamped_race.json");
        Assert.Contains(raceErrors, e => e.Contains("races/clamped_race.json") && e.Contains("field 'required_level'"));
        Assert.Contains(raceErrors, e => e.Contains("races/clamped_race.json") && e.Contains("field 'max_level'"));
        Assert.Contains(raceErrors, e => e.Contains("races/clamped_race.json") && e.Contains("field 'team_limit'"));
        Assert.Contains(raceErrors, e => e.Contains("races/clamped_race.json") && e.Contains("field 'restrict_team'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'dup_skill'") && e.Contains("field 'max_level'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'dup_skill'") && e.Contains("field 'required_level'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'dup_skill'") && e.Contains("field 'cooldowns[0]'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'dup_skill'") && e.Contains("field 'chances[0]'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'dup_skill'") && e.Contains("field 'actions[0].delay'"));
        Assert.Contains(raceErrors, e => e.Contains("skill 'DUP_SKILL'") && e.Contains("field 'key'"));

        const string itemsJson = """
            [
              {
                "key": "bad_item",
                "name": null,
                "category": "Shop",
                "cost": -100,
                "required_level": -2,
                "max_count": -1,
                "max_per_round": -3,
                "buy_mode": 1,
                "duration": 1,
                "trigger": "PlayerSpawn",
                "chance": -10,
                "actions": []
              }
            ]
            """;

        List<string> itemErrors = ValidateItemsJson(itemsJson, "items.json");
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'name'"));
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'cost'"));
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'required_level'"));
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'max_count'"));
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'max_per_round'"));
        Assert.Contains(itemErrors, e => e.Contains("item 'bad_item'") && e.Contains("field 'chance'"));

        const string wcsJson = """
            {
              "default_race": null,
              "database_file": "",
              "chat_prefix": null,
              "xp_interval": 5,
              "bot_ability_chance": 1.5,
              "prestige_bank_bonus": -1,
              "top_announcement_limit": 0,
              "default_menu_type": "",
              "telemetry_enabled": true
            }
            """;

        var wcsErrors = new List<string>();
        new StrictConfigValidator(Engine.Value).ValidateWcsConfigJson(wcsJson, "wcs.json", wcsErrors);
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'default_race'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'database_file'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'chat_prefix'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'xp_interval'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'bot_ability_chance'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'prestige_bank_bonus'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'top_announcement_limit'"));
        Assert.Contains(wcsErrors, e => e.Contains("wcs.json") && e.Contains("field 'default_menu_type'"));
    }

    [Fact]
    public void StrictValidator_RejectsDuplicateRaceKeysAcrossFilesAndCapturesRegistryWarnings()
    {
        string tempDir = CreateTempDir();
        string racesDir = Path.Combine(tempDir, "races");
        Directory.CreateDirectory(racesDir);

        const string raceJson = """
            {
              "key": "undead_scourge",
              "name": "Undead Scourge",
              "skills": [
                {
                  "key": "vampiric_aura",
                  "name": "Vampiric Aura",
                  "trigger": "PlayerSpawn",
                  "max_level": 4,
                  "actions": [{ "type": "health", "target": "self" }]
                }
              ]
            }
            """;

        File.WriteAllText(Path.Combine(racesDir, "a_undead.json"), raceJson);
        File.WriteAllText(Path.Combine(racesDir, "b_undead.json"), raceJson);
        File.WriteAllText(Path.Combine(tempDir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(tempDir, "wcs.json"), """{"default_race":"undead_scourge"}""");
        File.WriteAllText(Path.Combine(tempDir, "gamedata.json"), File.ReadAllText(Path.Combine(FindBundledConfigDir(), "gamedata.json")));

        List<string> errors = new StrictConfigValidator(Engine.Value).ValidateConfigDirectory(tempDir);

        Assert.Contains(errors, e =>
            e.Contains("races/b_undead.json", StringComparison.Ordinal) &&
            e.Contains("race 'undead_scourge'", StringComparison.Ordinal) &&
            e.Contains("field 'key'", StringComparison.Ordinal));
    }

    [Fact]
    public void RaceBuilderRecommendedPresets_RejectNonTupleLevelValuesAndInvalidDecimals()
    {
        const string presetJson = """
            {
              "trigger": "PlayerUltimate",
              "target": "self",
              "skill_key": "bad_preset",
              "skill_name": "Bad Preset",
              "cooldowns": [20, 10, 0],
              "level_values": {
                "valid_field": [1.5, 3.5, 1],
                "literal_array": [10, 20, 30, 40, 50, 60],
                "short_tuple": [100, 200],
                "negative_decimals": [10, 50, -1],
                "huge_decimals": [10, 50, 7],
                "fractional_decimals": [10, 50, 1.5],
                "bad_start": ["10", 50, 0]
              }
            }
            """;

        const string fileLabel = "races/wcs2-race-builder.html#recommended/bad_preset";
        using JsonDocument doc = JsonDocument.Parse(presetJson);
        var errors = new List<string>();

        SynthesizeRaceJsonFromPreset("health", doc.RootElement, spec: null, maxLevel: 8, fileLabel, errors);

        Assert.DoesNotContain(errors, e => e.Contains("level_values.valid_field", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.literal_array'", StringComparison.Ordinal) &&
            e.Contains("3-element [start, end, decimals] tuple", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.short_tuple'", StringComparison.Ordinal) &&
            e.Contains("3-element [start, end, decimals] tuple", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.negative_decimals'", StringComparison.Ordinal) &&
            e.Contains("decimals", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.huge_decimals'", StringComparison.Ordinal) &&
            e.Contains("decimals", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.fractional_decimals'", StringComparison.Ordinal) &&
            e.Contains("decimals", StringComparison.Ordinal));
        Assert.Contains(errors, e =>
            e.Contains(fileLabel, StringComparison.Ordinal) &&
            e.Contains("preset 'health'", StringComparison.Ordinal) &&
            e.Contains("field 'level_values.bad_start'", StringComparison.Ordinal) &&
            e.Contains("start", StringComparison.Ordinal));
    }

    // --- Helpers ---

    private List<string> ValidateSingleRace(string json, string fileLabel)
    {
        var errors = new List<string>();
        new StrictConfigValidator(Engine.Value).ValidateRaceJson(json, fileLabel, new HashSet<string>(StringComparer.OrdinalIgnoreCase), errors);
        return errors;
    }

    private List<string> ValidateItemsJson(string json, string fileLabel)
    {
        var errors = new List<string>();
        new StrictConfigValidator(Engine.Value).ValidateItemsJson(json, fileLabel, errors);
        return errors;
    }

    private string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wcs2-strict-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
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

        throw new DirectoryNotFoundException("Could not locate bundled src/WCS2/configs directory from test base directory.");
    }

    private static EngineMetadata LoadEngineMetadata()
    {
        var engine = new SkillExecutionEngine(new StubSkillServices());
        var primitives = new HashSet<string>(engine.RegisteredPrimitives, StringComparer.OrdinalIgnoreCase);
        var handlers = new HashSet<string>(engine.RegisteredHandlers, StringComparer.OrdinalIgnoreCase);

        FieldInfo? targetsField = typeof(RaceRegistry).GetField("KnownTargetSelectors", BindingFlags.NonPublic | BindingFlags.Static);
        if (targetsField?.GetValue(null) is not HashSet<string> knownTargets)
            throw new InvalidOperationException("Could not read RaceRegistry.KnownTargetSelectors via reflection.");

        return new EngineMetadata(primitives, handlers, new HashSet<string>(knownTargets, StringComparer.OrdinalIgnoreCase));
    }

    private static JsonDocument ParseRaceBuilderCatalog(string htmlPath)
    {
        string html = File.ReadAllText(htmlPath, Encoding.UTF8);
        const string marker = "const CATALOG = ";
        int markerIdx = html.IndexOf(marker, StringComparison.Ordinal);
        if (markerIdx < 0)
            throw new InvalidOperationException($"Marker '{marker}' not found in {htmlPath}.");

        int start = html.IndexOf('{', markerIdx + marker.Length);
        if (start < 0)
            throw new InvalidOperationException($"Opening brace for CATALOG not found in {htmlPath}.");

        int depth = 0;
        bool inString = false;
        bool escaped = false;
        int end = -1;

        for (int i = start; i < html.Length; i++)
        {
            char c = html[i];
            if (inString)
            {
                if (escaped)
                    escaped = false;
                else if (c == '\\')
                    escaped = true;
                else if (c == '"')
                    inString = false;
                continue;
            }

            if (c == '"')
                inString = true;
            else if (c == '{')
                depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    end = i;
                    break;
                }
            }
        }

        if (end < 0)
            throw new InvalidOperationException($"Closing brace for CATALOG not found in {htmlPath}.");

        return JsonDocument.Parse(html.AsSpan(start, end - start + 1).ToString());
    }

    private static HashSet<string> ReadUniqueKeySet(JsonElement root, string arrayProp, string fileLabel, List<string> errors)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty(arrayProp, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"[races/{fileLabel}] catalog field '{arrayProp}': expected JSON array.");
            return keys;
        }

        int idx = 0;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string? key = item.TryGetProperty("key", out JsonElement keyEl) && keyEl.ValueKind == JsonValueKind.String
                ? keyEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(key))
                errors.Add($"[races/{fileLabel}] catalog field '{arrayProp}[{idx}].key': missing or empty key.");
            else if (!keys.Add(key))
                errors.Add($"[races/{fileLabel}] catalog field '{arrayProp}[{idx}].key': duplicate key '{key}'.");
            idx++;
        }

        return keys;
    }

    private static string SynthesizeRaceJsonFromPreset(
        string primKey,
        JsonElement preset,
        JsonElement? spec,
        int maxLevel,
        string fileLabel,
        List<string> errors)
    {
        int ml = Math.Clamp(maxLevel, 1, 16);
        string trigger = GetStringOrDefault(preset, "trigger",
            spec.HasValue && spec.Value.TryGetProperty("recommended_triggers", out JsonElement rts) && rts.GetArrayLength() > 0
                ? rts[0].GetString() ?? "PlayerSpawn"
                : "PlayerSpawn");
        string target = GetStringOrDefault(preset, "target",
            spec.HasValue ? GetStringOrDefault(spec.Value, "default_target", "self") : "self");

        var levelValues = new JsonObject();
        if (preset.TryGetProperty("level_values", out JsonElement lvEl))
        {
            if (lvEl.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"[{fileLabel}] preset '{primKey}' field 'level_values': expected JSON object.");
            }
            else
            {
                foreach (JsonProperty kv in lvEl.EnumerateObject())
                {
                    if (TryInterpolateScaledTuple(kv.Value, ml, fileLabel, primKey, $"level_values.{kv.Name}", errors, out JsonArray? interpolated))
                        levelValues[kv.Name] = interpolated;
                }
            }
        }

        var @params = new JsonObject();
        if (preset.TryGetProperty("params", out JsonElement pmEl) && pmEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty kv in pmEl.EnumerateObject())
                @params[kv.Name] = JsonNode.Parse(kv.Value.GetRawText());
        }

        // Mirror createActionForPrimitive: populate any required field not already set by the preset
        if (spec.HasValue && spec.Value.TryGetProperty("fields", out JsonElement fieldsEl) && fieldsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement f in fieldsEl.EnumerateArray())
            {
                bool required = f.TryGetProperty("required", out JsonElement reqEl) && reqEl.ValueKind == JsonValueKind.True;
                if (!required) continue;

                string? fname = f.TryGetProperty("name", out JsonElement fnEl) ? fnEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(fname)) continue;
                if (levelValues.ContainsKey(fname) || @params.ContainsKey(fname)) continue;

                string storage = GetStringOrDefault(f, "storage", "params");
                string kind = GetStringOrDefault(f, "kind", "str");
                if (string.Equals(storage, "level_values", StringComparison.OrdinalIgnoreCase)
                    && ml > 1
                    && f.TryGetProperty("suggested_start", out JsonElement ss) && ss.ValueKind == JsonValueKind.Number
                    && f.TryGetProperty("suggested_end", out JsonElement se) && se.ValueKind == JsonValueKind.Number)
                {
                    int decimals = string.Equals(kind, "int", StringComparison.OrdinalIgnoreCase) ? 0 : 3;
                    levelValues[fname] = InterpolateScaled(ss.GetDouble(), se.GetDouble(), ml, decimals);
                }
                else if (f.TryGetProperty("default", out JsonElement defEl))
                {
                    @params[fname] = JsonNode.Parse(defEl.GetRawText());
                }
            }
        }

        var action = new JsonObject
        {
            ["type"] = primKey,
            ["target"] = target
        };

        if (preset.TryGetProperty("delay", out JsonElement delayEl) && delayEl.ValueKind == JsonValueKind.Number && delayEl.GetDouble() != 0)
            action["delay"] = delayEl.GetDouble();
        if (levelValues.Count > 0)
            action["level_values"] = levelValues;
        if (@params.Count > 0)
            action["params"] = @params;

        string skillKey = GetStringOrDefault(preset, "skill_key", primKey);
        string skillName = GetStringOrDefault(preset, "skill_name", primKey);
        string description = GetStringOrDefault(preset, "description",
            spec.HasValue ? GetStringOrDefault(spec.Value, "summary", string.Empty) : string.Empty);

        var skill = new JsonObject
        {
            ["key"] = skillKey,
            ["name"] = skillName,
            ["description"] = description,
            ["trigger"] = trigger,
            ["max_level"] = ml,
            ["required_level"] = string.Equals(trigger, "PlayerUltimate", StringComparison.OrdinalIgnoreCase) ? 8 : 0,
            ["actions"] = new JsonArray(action)
        };

        if (preset.TryGetProperty("cooldowns", out JsonElement cdEl) && cdEl.ValueKind != JsonValueKind.Null)
        {
            if (TryInterpolateScaledTuple(cdEl, ml, fileLabel, primKey, "cooldowns", errors, out JsonArray? cdArr))
                skill["cooldowns"] = cdArr;
        }
        if (preset.TryGetProperty("chances", out JsonElement chEl) && chEl.ValueKind != JsonValueKind.Null)
        {
            if (TryInterpolateScaledTuple(chEl, ml, fileLabel, primKey, "chances", errors, out JsonArray? chArr))
                skill["chances"] = chArr;
        }

        var race = new JsonObject
        {
            ["key"] = $"preset_{primKey}",
            ["name"] = $"Preset {skillName}",
            ["author"] = "WCS2 Race Builder",
            ["description"] = $"Synthesized test race for recommended preset '{primKey}'.",
            ["required_level"] = 0,
            ["max_level"] = 0,
            ["team_limit"] = 0,
            ["restrict_team"] = 0,
            ["categories"] = new JsonArray("Custom races", "All races"),
            ["skills"] = new JsonArray(skill)
        };

        return race.ToJsonString();
    }

    private static bool TryInterpolateScaledTuple(
        JsonElement rangeArr,
        int count,
        string fileLabel,
        string presetKey,
        string fieldPath,
        List<string> errors,
        out JsonArray? result)
    {
        result = null;
        if (rangeArr.ValueKind != JsonValueKind.Array || rangeArr.GetArrayLength() != 3)
        {
            string actual = rangeArr.ValueKind == JsonValueKind.Array
                ? $"array of length {rangeArr.GetArrayLength()}"
                : rangeArr.ValueKind.ToString();
            errors.Add($"[{fileLabel}] preset '{presetKey}' field '{fieldPath}': expected a 3-element [start, end, decimals] tuple (found {actual}).");
            return false;
        }

        if (rangeArr[0].ValueKind != JsonValueKind.Number || !rangeArr[0].TryGetDouble(out double start) || !double.IsFinite(start))
        {
            errors.Add($"[{fileLabel}] preset '{presetKey}' field '{fieldPath}': tuple start value must be a finite number (found {rangeArr[0].GetRawText()}).");
            return false;
        }

        if (rangeArr[1].ValueKind != JsonValueKind.Number || !rangeArr[1].TryGetDouble(out double end) || !double.IsFinite(end))
        {
            errors.Add($"[{fileLabel}] preset '{presetKey}' field '{fieldPath}': tuple end value must be a finite number (found {rangeArr[1].GetRawText()}).");
            return false;
        }

        if (rangeArr[2].ValueKind != JsonValueKind.Number || !rangeArr[2].TryGetInt32(out int decimals) || decimals is < 0 or > 6)
        {
            errors.Add($"[{fileLabel}] preset '{presetKey}' field '{fieldPath}': tuple decimals must be an integer between 0 and 6 (found {rangeArr[2].GetRawText()}).");
            return false;
        }

        result = InterpolateScaled(start, end, count, decimals);
        return true;
    }

    private static JsonArray InterpolateScaled(double start, double end, int count, int decimals)
    {
        var arr = new JsonArray();
        for (int i = 0; i < count; i++)
        {
            double raw = count == 1 ? start : start + (end - start) * ((double)i / (count - 1));
            double rounded = decimals == 0
                ? Math.Round(raw, MidpointRounding.AwayFromZero)
                : Math.Round(raw, decimals, MidpointRounding.AwayFromZero);
            arr.Add(rounded);
        }
        return arr;
    }

    private static string GetStringOrDefault(JsonElement obj, string prop, string fallback)
        => obj.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? fallback
            : fallback;

    private sealed record EngineMetadata(
        HashSet<string> Primitives,
        HashSet<string> Handlers,
        HashSet<string> Targets);

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        public IEnumerable<(LogLevel Level, string Message)> ErrorsAndWarnings
            => Entries.Where(e => e.Level >= LogLevel.Warning);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    internal sealed class StubSkillServices : ISkillServices
    {
        public WcsConfig Config { get; } = new();
        public IPlayerStateManager State => null!;
        public ICombatService Combat => null!;
        public IWeaponService Weapons => null!;
        public IEffectsService Effects => null!;
        public ITeleportService Teleport => null!;
        public ISessionProvider Sessions => null!;
        public Random Rng => Random.Shared;
        public Timer AddTimer(float delaySeconds, Action callback, TimerFlags? flags = null) => throw new NotSupportedException();
        public void RunNextFrame(Action action) => throw new NotSupportedException();
    }

    private sealed class StrictConfigValidator
    {
        private static readonly HashSet<string> ValidGamedataModes = new(StringComparer.OrdinalIgnoreCase)
        {
            "auto",
            "dynamic",
            "gamedata"
        };

        private readonly EngineMetadata _meta;

        public StrictConfigValidator(EngineMetadata meta)
        {
            _meta = meta;
        }

        public List<string> ValidateConfigDirectory(string configDir)
        {
            var errors = new List<string>();
            var logger = new CapturingLogger();
            var registry = new RaceRegistry(logger);

            string wcsPath = Path.Combine(configDir, "wcs.json");
            WcsConfig? wcsConfig = null;
            if (!File.Exists(wcsPath))
            {
                errors.Add("[wcs.json] config field '<file>': file is missing.");
            }
            else
            {
                wcsConfig = ValidateWcsConfigJson(File.ReadAllText(wcsPath), "wcs.json", errors);
                registry.LoadConfig(configDir);
                DrainLoggerWarnings(logger, "wcs.json", errors);
            }

            string gamedataPath = Path.Combine(configDir, "gamedata.json");
            if (!File.Exists(gamedataPath))
            {
                errors.Add("[gamedata.json] config field '<file>': file is missing.");
            }
            else
            {
                GamedataConfig gamedata = GamedataConfig.Load(configDir, logger);
                DrainLoggerWarnings(logger, "gamedata.json", errors);
                if (string.IsNullOrWhiteSpace(gamedata.ResolutionMode) || !ValidGamedataModes.Contains(gamedata.ResolutionMode))
                    errors.Add($"[gamedata.json] config field 'resolution_mode': invalid value '{gamedata.ResolutionMode ?? "<null>"}'.");
                if (gamedata.Dynamic == null)
                    errors.Add("[gamedata.json] config field 'dynamic': must not be null.");
                if (gamedata.LinuxSignatures == null)
                    errors.Add("[gamedata.json] config field 'linux_signatures': must not be null.");
            }

            string racesDir = Path.Combine(configDir, "races");
            var seenRaceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Directory.Exists(racesDir))
            {
                errors.Add("[races] config field '<dir>': directory is missing.");
            }
            else
            {
                string[] raceFiles = Directory.GetFiles(racesDir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
                if (raceFiles.Length == 0)
                    errors.Add("[races] config field '<dir>': no race JSON files found.");

                foreach (string file in raceFiles)
                {
                    string rel = $"races/{Path.GetFileName(file)}";
                    ValidateRaceJson(File.ReadAllText(file), rel, seenRaceKeys, errors);
                }
            }

            string itemsPath = Path.Combine(configDir, "items.json");
            if (!File.Exists(itemsPath))
            {
                errors.Add("[items.json] config field '<file>': file is missing.");
            }
            else
            {
                ValidateItemsJson(File.ReadAllText(itemsPath), "items.json", errors);
            }

            registry.LoadAll(configDir);
            registry.ValidateAgainstEngine(_meta.Primitives, _meta.Handlers);
            DrainLoggerWarnings(logger, "registry", errors);

            if (wcsConfig != null && !string.IsNullOrWhiteSpace(wcsConfig.DefaultRace) && registry.GetRace(wcsConfig.DefaultRace) == null)
                errors.Add($"[wcs.json] config field 'default_race': references unknown race '{wcsConfig.DefaultRace}'.");

            return errors;
        }

        public WcsConfig? ValidateWcsConfigJson(string json, string fileLabel, List<string> errors)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, JsonDocOpts);
            }
            catch (JsonException ex)
            {
                errors.Add($"[{fileLabel}] config field '{FormatJsonPath(ex.Path)}': invalid JSON ({ex.Message}).");
                return null;
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"[{fileLabel}] config field '$': expected JSON object.");
                    return null;
                }

                if (TryGetPropertyCaseInsensitive(root, "telemetry_enabled", out JsonElement telEl) && telEl.ValueKind == JsonValueKind.Null)
                    errors.Add($"[{fileLabel}] config field 'telemetry_enabled': must not be null.");
            }

            WcsConfig? raw;
            try
            {
                raw = JsonSerializer.Deserialize<WcsConfig>(json, JsonOpts);
            }
            catch (JsonException ex)
            {
                errors.Add($"[{fileLabel}] config field '{FormatJsonPath(ex.Path)}': failed to deserialize ({ex.Message}).");
                return null;
            }

            if (raw == null)
            {
                errors.Add($"[{fileLabel}] config field '$': deserialized to null.");
                return null;
            }

            CheckRequiredString(raw.DefaultRace, fileLabel, "config", "default_race", errors);
            CheckRequiredString(raw.DatabaseFile, fileLabel, "config", "database_file", errors);
            if (raw.ChatPrefix == null) errors.Add($"[{fileLabel}] config field 'chat_prefix': must not be null.");
            if (raw.ServerTag == null) errors.Add($"[{fileLabel}] config field 'server_tag': must not be null.");
            CheckRequiredString(raw.GitHubRepo, fileLabel, "config", "github_repo", errors);
            if (raw.GitHubToken == null) errors.Add($"[{fileLabel}] config field 'github_token': must not be null.");
            CheckRequiredString(raw.DefaultMenuType, fileLabel, "config", "default_menu_type", errors);
            CheckRequiredString(raw.UltimateNotifications, fileLabel, "config", "ultimate_notifications", errors);
            if (raw.AdminSteamIds == null) errors.Add($"[{fileLabel}] config field 'admin_steam_ids': must not be null.");
            CheckRequiredString(raw.DefaultBarrelModel, fileLabel, "config", "default_barrel_model", errors);
            CheckRequiredString(raw.DefaultTAgentModel, fileLabel, "config", "default_t_agent_model", errors);
            CheckRequiredString(raw.DefaultCtAgentModel, fileLabel, "config", "default_ct_agent_model", errors);

            if (raw.XpInterval < WcsConfig.MinXpInterval) errors.Add($"[{fileLabel}] config field 'xp_interval': value {raw.XpInterval} must be >= {WcsConfig.MinXpInterval}.");
            if (raw.PrestigeBankBonus < 0) errors.Add($"[{fileLabel}] config field 'prestige_bank_bonus': value {raw.PrestigeBankBonus} must be >= 0.");
            if (raw.PrestigeMax < 0) errors.Add($"[{fileLabel}] config field 'prestige_max': value {raw.PrestigeMax} must be >= 0.");
            if (raw.NewPlayerBankBonus < 0) errors.Add($"[{fileLabel}] config field 'new_player_bank_bonus': value {raw.NewPlayerBankBonus} must be >= 0.");
            if (!float.IsFinite(raw.BotAbilityChance) || raw.BotAbilityChance < 0f || raw.BotAbilityChance > 1f)
                errors.Add($"[{fileLabel}] config field 'bot_ability_chance': value {raw.BotAbilityChance.ToString(CultureInfo.InvariantCulture)} must be within [0, 1].");
            if (raw.RestedXpOnlineIntervalSeconds < 0) errors.Add($"[{fileLabel}] config field 'rested_xp_online_interval_seconds': value {raw.RestedXpOnlineIntervalSeconds} must be >= 0.");
            if (raw.RestedXpOfflineIntervalSeconds < 0) errors.Add($"[{fileLabel}] config field 'rested_xp_offline_interval_seconds': value {raw.RestedXpOfflineIntervalSeconds} must be >= 0.");
            if (raw.RestedXpOfflineMaxSeconds < 0) errors.Add($"[{fileLabel}] config field 'rested_xp_offline_max_seconds': value {raw.RestedXpOfflineMaxSeconds} must be >= 0.");
            if (raw.RestedXpPoolCap < 0) errors.Add($"[{fileLabel}] config field 'rested_xp_pool_cap': value {raw.RestedXpPoolCap} must be >= 0.");
            if (raw.TopAnnouncementLimit < 1) errors.Add($"[{fileLabel}] config field 'top_announcement_limit': value {raw.TopAnnouncementLimit} must be >= 1.");

            var logger = new CapturingLogger();
            int beforeCount = errors.Count;
            string beforeSnapshot = JsonSerializer.Serialize(raw);
            raw.ValidateAndSanitize(logger);
            string afterSnapshot = JsonSerializer.Serialize(raw);

            if (errors.Count == beforeCount)
            {
                DrainLoggerWarnings(logger, fileLabel, errors);
                if (!string.Equals(beforeSnapshot, afterSnapshot, StringComparison.Ordinal))
                    errors.Add($"[{fileLabel}] config field '<sanitized>': ValidateAndSanitize modified raw config values.");
            }

            return raw;
        }

        public void ValidateRaceJson(string json, string fileLabel, HashSet<string> seenRaceKeys, List<string> errors)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, JsonDocOpts);
            }
            catch (JsonException ex)
            {
                errors.Add($"[{fileLabel}] race '<unknown>' field '{FormatJsonPath(ex.Path)}': invalid JSON ({ex.Message}).");
                return;
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    errors.Add($"[{fileLabel}] race '<unknown>' field '$': expected JSON object.");
                    return;
                }

                string rawRaceKey = TryGetString(root, "key") ?? "<missing>";

                // Pre-check skill triggers on raw JSON so invalid string/integer enums report exact skill & field
                if (TryGetPropertyCaseInsensitive(root, "skills", out JsonElement rawSkills) && rawSkills.ValueKind == JsonValueKind.Array)
                {
                    int idx = 0;
                    foreach (JsonElement skEl in rawSkills.EnumerateArray())
                    {
                        if (skEl.ValueKind == JsonValueKind.Null)
                        {
                            errors.Add($"[{fileLabel}] skill '<null>' field 'skills[{idx}]': skill entry must not be null.");
                        }
                        else if (skEl.ValueKind == JsonValueKind.Object && TryGetPropertyCaseInsensitive(skEl, "trigger", out JsonElement trigEl))
                        {
                            string skKey = TryGetString(skEl, "key") ?? $"skills[{idx}]";
                            ValidateRawEnum<SkillTrigger>(trigEl, fileLabel, $"skill '{skKey}'", "trigger", allowString: true, errors);
                        }
                        idx++;
                    }
                }
                else if (TryGetPropertyCaseInsensitive(root, "skills", out JsonElement nullSkills) && nullSkills.ValueKind == JsonValueKind.Null)
                {
                    errors.Add($"[{fileLabel}] race '{rawRaceKey}' field 'skills': must not be null.");
                }
            }

            RaceDefinition? race;
            try
            {
                race = JsonSerializer.Deserialize<RaceDefinition>(json, JsonOpts);
            }
            catch (JsonException ex)
            {
                // Avoid double-reporting if raw enum pre-check already captured it
                if (!errors.Any(e => e.Contains($"[{fileLabel}]", StringComparison.Ordinal) && e.Contains("field 'trigger'", StringComparison.Ordinal)))
                    errors.Add($"[{fileLabel}] race '<unknown>' field '{FormatJsonPath(ex.Path)}': failed to deserialize ({ex.Message}).");
                return;
            }

            if (race == null)
            {
                errors.Add($"[{fileLabel}] race '<unknown>' field '$': deserialized to null.");
                return;
            }

            string raceScope = $"race '{(string.IsNullOrWhiteSpace(race.Key) ? "<missing>" : race.Key)}'";
            CheckRequiredString(race.Key, fileLabel, raceScope, "key", errors);
            CheckRequiredString(race.Name, fileLabel, raceScope, "name", errors);

            if (!string.IsNullOrWhiteSpace(race.Key))
            {
                string normalized = race.Key.Trim().ToLowerInvariant();
                if (!seenRaceKeys.Add(normalized))
                    errors.Add($"[{fileLabel}] {raceScope} field 'key': duplicate race key '{normalized}'.");
            }

            if (race.RequiredLevel < 0) errors.Add($"[{fileLabel}] {raceScope} field 'required_level': value {race.RequiredLevel} must be >= 0.");
            if (race.MaxLevel < 0) errors.Add($"[{fileLabel}] {raceScope} field 'max_level': value {race.MaxLevel} must be >= 0.");
            if (race.TeamLimit < 0) errors.Add($"[{fileLabel}] {raceScope} field 'team_limit': value {race.TeamLimit} must be >= 0.");
            if (race.RestrictTeam < 0 || race.RestrictTeam > 3)
                errors.Add($"[{fileLabel}] {raceScope} field 'restrict_team': value {race.RestrictTeam} must be within [0, 3].");

            if (!string.IsNullOrWhiteSpace(race.CustomHandler) && !_meta.Handlers.Contains(race.CustomHandler.Trim()))
                errors.Add($"[{fileLabel}] {raceScope} field 'custom_handler': unknown custom handler '{race.CustomHandler}'.");

            ValidateActionList(race.SpawnActions, fileLabel, raceScope, "spawn_actions", errors);
            ValidateActionList(race.DeathActions, fileLabel, raceScope, "death_actions", errors);
            ValidateActionList(race.RoundStartActions, fileLabel, raceScope, "round_start_actions", errors);
            ValidateActionList(race.RoundEndActions, fileLabel, raceScope, "round_end_actions", errors);

            if (race.Skills != null)
            {
                var seenSkillKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < race.Skills.Count; i++)
                {
                    SkillDefinition? skill = race.Skills[i];
                    if (skill == null) continue;

                    string skillScope = $"skill '{(string.IsNullOrWhiteSpace(skill.Key) ? $"skills[{i}]" : skill.Key)}'";
                    CheckRequiredString(skill.Key, fileLabel, skillScope, "key", errors);
                    CheckRequiredString(skill.Name, fileLabel, skillScope, "name", errors);

                    if (!string.IsNullOrWhiteSpace(skill.Key) && !seenSkillKeys.Add(skill.Key.Trim()))
                        errors.Add($"[{fileLabel}] {skillScope} field 'key': duplicate skill key '{skill.Key}'.");

                    if (!Enum.IsDefined(skill.Trigger))
                    {
                        string msg = $"[{fileLabel}] {skillScope} field 'trigger': invalid SkillTrigger value '{(int)skill.Trigger}'.";
                        if (!errors.Contains(msg))
                            errors.Add(msg);
                    }

                    if (skill.MaxLevel < 1)
                        errors.Add($"[{fileLabel}] {skillScope} field 'max_level': value {skill.MaxLevel} must be >= 1.");
                    if (skill.RequiredLevel < 0)
                        errors.Add($"[{fileLabel}] {skillScope} field 'required_level': value {skill.RequiredLevel} must be >= 0.");

                    if (skill.Cooldowns != null)
                    {
                        for (int c = 0; c < skill.Cooldowns.Count; c++)
                        {
                            float cd = skill.Cooldowns[c];
                            if (!float.IsFinite(cd) || cd < 0f)
                                errors.Add($"[{fileLabel}] {skillScope} field 'cooldowns[{c}]': value {cd.ToString(CultureInfo.InvariantCulture)} must be finite and >= 0.");
                        }
                    }

                    if (skill.Chances != null)
                    {
                        for (int c = 0; c < skill.Chances.Count; c++)
                        {
                            float ch = skill.Chances[c];
                            if (!float.IsFinite(ch) || ch < 0f || ch > 100f)
                                errors.Add($"[{fileLabel}] {skillScope} field 'chances[{c}]': value {ch.ToString(CultureInfo.InvariantCulture)} must be within [0, 100].");
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(skill.CustomHandler) && !_meta.Handlers.Contains(skill.CustomHandler.Trim()))
                        errors.Add($"[{fileLabel}] {skillScope} field 'custom_handler': unknown custom handler '{skill.CustomHandler}'.");

                    if (skill.Actions == null)
                        errors.Add($"[{fileLabel}] {skillScope} field 'actions': must not be null.");
                    else
                        ValidateActionList(skill.Actions, fileLabel, skillScope, "actions", errors);
                }
            }

            var logger = new CapturingLogger();
            int beforeCount = errors.Count;
            string beforeSnapshot = JsonSerializer.Serialize(race);
            race.ValidateAndSanitize(logger);
            string afterSnapshot = JsonSerializer.Serialize(race);

            if (errors.Count == beforeCount)
            {
                DrainLoggerWarnings(logger, fileLabel, errors);
                if (!string.Equals(beforeSnapshot, afterSnapshot, StringComparison.Ordinal))
                    errors.Add($"[{fileLabel}] {raceScope} field '<sanitized>': ValidateAndSanitize modified raw race values.");
            }
        }

        public void ValidateItemsJson(string json, string fileLabel, List<string> errors)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json, JsonDocOpts);
            }
            catch (JsonException ex)
            {
                errors.Add($"[{fileLabel}] item '<unknown>' field '{FormatJsonPath(ex.Path)}': invalid JSON ({ex.Message}).");
                return;
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    errors.Add($"[{fileLabel}] item '<unknown>' field '$': expected JSON array.");
                    return;
                }

                int idx = 0;
                foreach (JsonElement itemEl in doc.RootElement.EnumerateArray())
                {
                    if (itemEl.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"[{fileLabel}] item 'items[{idx}]' field 'items[{idx}]': expected JSON object.");
                        idx++;
                        continue;
                    }

                    string itemScope = $"item '{TryGetString(itemEl, "key") ?? $"items[{idx}]"}'";
                    if (TryGetPropertyCaseInsensitive(itemEl, "buy_mode", out JsonElement bmEl))
                        ValidateRawEnum<ItemBuyMode>(bmEl, fileLabel, itemScope, "buy_mode", allowString: false, errors);
                    if (TryGetPropertyCaseInsensitive(itemEl, "duration", out JsonElement durEl))
                        ValidateRawEnum<ItemDuration>(durEl, fileLabel, itemScope, "duration", allowString: false, errors);
                    if (TryGetPropertyCaseInsensitive(itemEl, "trigger", out JsonElement trigEl))
                        ValidateRawEnum<SkillTrigger>(trigEl, fileLabel, itemScope, "trigger", allowString: true, errors);
                    idx++;
                }
            }

            List<ItemDefinition?>? items;
            try
            {
                items = JsonSerializer.Deserialize<List<ItemDefinition?>>(json, JsonOpts);
            }
            catch (JsonException ex)
            {
                if (!errors.Any(e => e.Contains($"[{fileLabel}]", StringComparison.Ordinal)))
                    errors.Add($"[{fileLabel}] item '<unknown>' field '{FormatJsonPath(ex.Path)}': failed to deserialize ({ex.Message}).");
                return;
            }

            if (items == null)
            {
                errors.Add($"[{fileLabel}] item '<unknown>' field '$': deserialized to null.");
                return;
            }

            var seenItemKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < items.Count; i++)
            {
                ItemDefinition? item = items[i];
                if (item == null) continue;

                string itemScope = $"item '{(string.IsNullOrWhiteSpace(item.Key) ? $"items[{i}]" : item.Key)}'";
                CheckRequiredString(item.Key, fileLabel, itemScope, "key", errors);
                CheckRequiredString(item.Name, fileLabel, itemScope, "name", errors);
                CheckRequiredString(item.Category, fileLabel, itemScope, "category", errors);

                if (!string.IsNullOrWhiteSpace(item.Key))
                {
                    string normalized = item.Key.Trim().ToLowerInvariant();
                    if (!seenItemKeys.Add(normalized))
                        errors.Add($"[{fileLabel}] {itemScope} field 'key': duplicate shop item key '{normalized}'.");
                }

                if (item.Cost < 0) errors.Add($"[{fileLabel}] {itemScope} field 'cost': value {item.Cost} must be >= 0.");
                if (item.RequiredLevel < 0) errors.Add($"[{fileLabel}] {itemScope} field 'required_level': value {item.RequiredLevel} must be >= 0.");
                if (item.MaxCount < 0) errors.Add($"[{fileLabel}] {itemScope} field 'max_count': value {item.MaxCount} must be >= 0.");
                if (item.MaxPerRound < 0) errors.Add($"[{fileLabel}] {itemScope} field 'max_per_round': value {item.MaxPerRound} must be >= 0.");
                if (!float.IsFinite(item.Chance) || item.Chance < 0f || item.Chance > 100f)
                    errors.Add($"[{fileLabel}] {itemScope} field 'chance': value {item.Chance.ToString(CultureInfo.InvariantCulture)} must be within [0, 100].");

                if (item.Actions == null)
                    errors.Add($"[{fileLabel}] {itemScope} field 'actions': must not be null.");
                else
                    ValidateActionList(item.Actions, fileLabel, itemScope, "actions", errors);

                var logger = new CapturingLogger();
                int beforeCount = errors.Count;
                string beforeSnapshot = JsonSerializer.Serialize(item);
                item.ValidateAndSanitize(logger);
                string afterSnapshot = JsonSerializer.Serialize(item);

                if (errors.Count == beforeCount)
                {
                    DrainLoggerWarnings(logger, fileLabel, errors);
                    if (!string.Equals(beforeSnapshot, afterSnapshot, StringComparison.Ordinal))
                        errors.Add($"[{fileLabel}] {itemScope} field '<sanitized>': ValidateAndSanitize modified raw item values.");
                }
            }
        }

        private void ValidateActionList(List<SkillActionConfig>? actions, string fileLabel, string scope, string fieldPrefix, List<string> errors)
        {
            if (actions == null) return;
            for (int i = 0; i < actions.Count; i++)
            {
                SkillActionConfig? action = actions[i];
                if (action == null)
                {
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}]': action entry must not be null.");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(action.Type))
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].type': primitive type must not be null or empty.");
                else if (!_meta.Primitives.Contains(action.Type.Trim()))
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].type': unknown primitive '{action.Type}'.");

                if (string.IsNullOrWhiteSpace(action.Target))
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].target': target selector must not be null or empty.");
                else if (!_meta.Targets.Contains(action.Target.Trim()))
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].target': unknown target selector '{action.Target}'.");

                if (!float.IsFinite(action.Delay) || action.Delay < 0f)
                    errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].delay': value {action.Delay.ToString(CultureInfo.InvariantCulture)} must be finite and >= 0.");

                if (action.LevelValues != null)
                {
                    foreach (var (key, values) in action.LevelValues)
                    {
                        if (values == null)
                        {
                            errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].level_values.{key}': must not be null.");
                            continue;
                        }
                        for (int v = 0; v < values.Count; v++)
                        {
                            if (!double.IsFinite(values[v]))
                                errors.Add($"[{fileLabel}] {scope} field '{fieldPrefix}[{i}].level_values.{key}[{v}]': value must be finite.");
                        }
                    }
                }
            }
        }

        private static void ValidateRawEnum<TEnum>(JsonElement el, string fileLabel, string scope, string field, bool allowString, List<string> errors)
            where TEnum : struct, Enum
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int intVal))
            {
                if (!Enum.IsDefined(typeof(TEnum), intVal))
                    errors.Add($"[{fileLabel}] {scope} field '{field}': invalid {typeof(TEnum).Name} value '{intVal}'.");
                return;
            }

            if (allowString && el.ValueKind == JsonValueKind.String)
            {
                string? strVal = el.GetString();
                if (string.IsNullOrWhiteSpace(strVal) || !Enum.TryParse<TEnum>(strVal, ignoreCase: true, out TEnum parsed) || !Enum.IsDefined(parsed))
                    errors.Add($"[{fileLabel}] {scope} field '{field}': invalid {typeof(TEnum).Name} value '{strVal ?? "<null>"}'.");
                return;
            }

            errors.Add($"[{fileLabel}] {scope} field '{field}': invalid {typeof(TEnum).Name} token '{el.GetRawText()}'.");
        }

        private static void CheckRequiredString(string? value, string fileLabel, string scope, string field, List<string> errors)
        {
            if (string.IsNullOrWhiteSpace(value))
                errors.Add($"[{fileLabel}] {scope} field '{field}': must not be null or empty.");
        }

        private static void DrainLoggerWarnings(CapturingLogger logger, string fileLabel, List<string> errors)
        {
            foreach (var (level, message) in logger.ErrorsAndWarnings)
                errors.Add($"[{fileLabel}] logger {level.ToString().ToLowerInvariant()} field '<log>': {message}");
            logger.Entries.Clear();
        }

        private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
        {
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static string? TryGetString(JsonElement obj, string name)
            => TryGetPropertyCaseInsensitive(obj, name, out JsonElement el) && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;

        private static string FormatJsonPath(string? path)
            => string.IsNullOrWhiteSpace(path) ? "$" : path.TrimStart('$', '.');
    }
}
