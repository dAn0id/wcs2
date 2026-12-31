using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using Xunit;

namespace WCS2.Tests;

// Split from PR #116 (crash/gamebreaking audit 2026-12-31).
// Audit M5: config particle/model validation and precache collection.
public sealed class AuditM5ResourceValidationTests
{
    private sealed class FakeEntity
    {
        public bool Valid = true;
    }

    [Fact]
    public void WcsConfig_NormalValuesUnchangedAndUnsafeModelsFallBack()
    {
        var cfg = new WcsConfig
        {
            KillXp = 20,
            DatabaseBackupKeep = 5,
            RestedXpGainedPercent = 0.01f,
            DefaultBarrelModel = "../../etc/passwd",
            DefaultTAgentModel = "characters/models/tm_phoenix/tm_phoenix.vmdl",
        };
        cfg.ValidateAndSanitize();
        Assert.Equal(20, cfg.KillXp);
        Assert.Equal(5, cfg.DatabaseBackupKeep);
        Assert.Equal(0.01f, cfg.RestedXpGainedPercent);
        Assert.Equal("models/props/containers/barrels/steel_drum_barrel_01a.vmdl",
            cfg.DefaultBarrelModel);
        Assert.Equal("characters/models/tm_phoenix/tm_phoenix.vmdl", cfg.DefaultTAgentModel);
    }

    [Theory]
    [InlineData("particles/ui/ui_electric_exp_glow.vpcf", ".vpcf", true)]
    [InlineData("models/chicken/chicken.vmdl", ".vmdl", true)]
    [InlineData("characters/models/tm_phoenix/tm_phoenix.vmdl", ".vmdl", true)]
    [InlineData("../secret.vmdl", ".vmdl", false)]
    [InlineData("models/../../secret.vmdl", ".vmdl", false)]
    [InlineData("/abs/path/model.vmdl", ".vmdl", false)]
    [InlineData("models/model.vpcf", ".vmdl", false)]
    [InlineData("models/mo del.vmdl", ".vmdl", false)]
    [InlineData("models/model.vmdl;quit", ".vmdl", false)]
    [InlineData("", ".vmdl", false)]
    [InlineData(null, ".vmdl", false)]
    public void IsSafeResourcePath_OnlyPlainRelativePaths(string? path, string ext, bool expected)
        => Assert.Equal(expected, EffectsService.IsSafeResourcePath(path, ext));

    [Fact]
    public void CollectConfigResources_FindsSafeParticleAndModelParamsOnly()
    {
        static SkillActionConfig Action(string json) => new()
        {
            Params = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!,
        };
        var race = new RaceDefinition
        {
            Key = "r",
            Skills =
            [
                new SkillDefinition
                {
                    Key = "s",
                    Actions =
                    [
                        Action("""{"particle":"particles/custom/fx.vpcf","model":"models/custom/prop.vmdl"}"""),
                        Action("""{"trail_particle":"../../evil.vpcf","fireball_model":"models/weapons/w.vmdl","sound":"x.vpcf"}"""),
                    ],
                },
            ],
        };
        var item = new ItemDefinition
        {
            Key = "i",
            Actions = [Action("""{"impact_particle_1":"particles/custom/fx.vpcf"}""")],
        };

        var resources = EffectsService.CollectConfigResources([race], [item]);
        Assert.Equal(
            ["particles/custom/fx.vpcf", "models/custom/prop.vmdl", "models/weapons/w.vmdl"],
            resources);
    }

    [Fact]
    public void ExecuteSpawnParticle_UnresolvedParticleIsRemovedWithoutCleanup()
    {
        var calls = new List<string>();
        bool ok = EffectsService.ExecuteSpawnParticle(
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            spawn: _ => calls.Add("spawn"),
            scheduleCleanup: _ => calls.Add("cleanup"),
            readState: _ => (false, 0UL),
            remove: _ => calls.Add("remove"));
        Assert.False(ok);
        Assert.Equal(["spawn", "remove"], calls);
    }

    [Fact]
    public void ExecuteSpawnParticle_SpawnExceptionIsContainedAndRemoved()
    {
        var calls = new List<string>();
        bool ok = EffectsService.ExecuteSpawnParticle(
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            spawn: _ => throw new InvalidOperationException("engine"),
            scheduleCleanup: _ => calls.Add("cleanup"),
            readState: _ => (true, 1UL),
            remove: _ => calls.Add("remove"),
            log: ex => calls.Add("log:" + ex.Message));
        Assert.False(ok);
        Assert.Equal(["log:engine", "remove"], calls);
    }
}
