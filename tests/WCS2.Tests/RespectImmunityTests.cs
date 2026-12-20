using System.Text.Json;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

public sealed class RespectImmunityTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static SkillActionConfig CreateAction(bool? respectImmunity = null)
    {
        var action = new SkillActionConfig();
        if (respectImmunity.HasValue)
        {
            using var doc = JsonDocument.Parse(respectImmunity.Value ? "true" : "false");
            action.Params["respect_immunity"] = doc.RootElement.Clone();
        }
        return action;
    }

    [Theory]
    [InlineData(SkillTrigger.PlayerUltimate, true)]
    [InlineData(SkillTrigger.PlayerAbility, true)]
    [InlineData(SkillTrigger.PlayerSpawn, false)]
    [InlineData(SkillTrigger.PlayerAttacker, false)]
    [InlineData(SkillTrigger.PlayerVictim, false)]
    [InlineData(SkillTrigger.PlayerKill, false)]
    [InlineData(SkillTrigger.PlayerDeath, false)]
    public void ShouldRespectImmunity_DefaultsByTriggerWhenParamOmitted(SkillTrigger trigger, bool expected)
    {
        var action = CreateAction();
        Assert.Equal(expected, SkillHelpers.ShouldRespectImmunity(trigger, action));
    }

    [Theory]
    [InlineData(SkillTrigger.PlayerUltimate, false)]
    [InlineData(SkillTrigger.PlayerAbility, false)]
    [InlineData(SkillTrigger.PlayerSpawn, true)]
    [InlineData(SkillTrigger.PlayerAttacker, true)]
    public void ShouldRespectImmunity_HonorsExplicitOverride(SkillTrigger trigger, bool explicitValue)
    {
        var action = CreateAction(respectImmunity: explicitValue);
        Assert.Equal(explicitValue, SkillHelpers.ShouldRespectImmunity(trigger, action));
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    public void ShouldBlockByUltimateImmunity_EvaluatesAllGuards(
        bool respectImmunity,
        bool targetIsImmune,
        bool targetIsSelf,
        bool isBeneficial,
        bool expected)
    {
        Assert.Equal(
            expected,
            SkillHelpers.ShouldBlockByUltimateImmunity(respectImmunity, targetIsImmune, targetIsSelf, isBeneficial));
    }

    [Theory]
    [InlineData("human_alliance.json", "bash", "freeze", false)]
    [InlineData("crypt_lord.json", "impale", "push", false)]
    [InlineData("cryomancer.json", "permafrost_aura", "aura", false)]
    [InlineData("cyclone_strike_monk.json", "cyclone_strike", "vortex", true)]
    public void BundledStandardRaces_PreserveExpectedImmunityBehavior(
        string raceFile,
        string skillKey,
        string actionType,
        bool expectedRespectImmunity)
    {
        string racesDir = FindBundledRacesDir();
        string json = File.ReadAllText(Path.Combine(racesDir, raceFile));
        var race = JsonSerializer.Deserialize<RaceDefinition>(json, JsonOpts);
        Assert.NotNull(race);

        var skill = Assert.Single(race!.Skills, s => s.Key.Equals(skillKey, StringComparison.OrdinalIgnoreCase));
        var action = Assert.Single(skill.Actions, a => a.Type.Equals(actionType, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expectedRespectImmunity, SkillHelpers.ShouldRespectImmunity(skill.Trigger, action));
    }

    private static string FindBundledRacesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "configs", "races");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/WCS2/configs/races from test base directory.");
    }
}
