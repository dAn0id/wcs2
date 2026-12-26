using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using Xunit;
using static WCS2.Menus.WcsMenuService;

namespace WCS2.Tests;

public sealed class SkillPreviewTests
{
    // One representative runtime parameter per scalable primitive. Expected
    // strings are deliberately independent of the menu's formatting helpers.
    public static TheoryData<string, string, double, double, string, string> Scaled => new()
    {
        { "aim_explosion", "damage", 30, 40, "Dmg 0 → 30", "Dmg 30 → 40" },
        { "air_dash", "force", 650, 750, "Force 0 → 650", "Force 650 → 750" },
        { "aoe_damage", "radius", 120, 150, "Radius 0 → 120u", "Radius 120 → 150u" },
        { "aoe_freeze", "duration", 1, 2, "0s → 1s", "1s → 2s" },
        { "archon", "damage_multiplier", 1.2, 1.3, "Dmg +0% → +20%", "Dmg +20% → +30%" },
        { "armor", "amount", 10, 20, "+10 Armor", "+10 Armor → +20 Armor" },
        { "attack_speed", "multiplier", 1.1, 1.2, "RoF +0% → +10%", "RoF +10% → +20%" },
        { "aura", "value", 4, 8, "Dmg 0 → 4", "Dmg 4 → 8" },
        { "beam", "duration", 1, 2, "0s → 1s", "1s → 2s" },
        { "beam_ring", "radius", 120, 150, "Radius 0 → 120u", "Radius 120 → 150u" },
        { "bonus_damage", "damage", 5, 10, "Dmg 0 → 5", "Dmg 5 → 10" },
        { "bounty_contract", "multiplier", 2, 3, "Reward 1x → 2x", "Reward 2x → 3x" },
        { "burn_dot", "damage_per_tick", 2, 4, "Burn 0 → 2/t", "Burn 2 → 4/t" },
        { "cash_to_health", "cost", 500, 400, "Cost $0 → $500", "Cost $500 → $400" },
        { "chain_lightning", "max_jumps", 2, 3, "Jumps 0 → 2", "Jumps 2 → 3" },
        { "cheat_death", "survive_hp", 10, 20, "Survive 0 → 10 HP", "Survive 10 → 20 HP" },
        { "damage_absorb", "absorb", 0.1, 0.25, "Absorb 0% → 10%", "Absorb 10% → 25%" },
        { "damage_resistance", "resistance", 0.1, 0.25, "physical resistance 0% → 10%", "physical resistance 10% → 25%" },
        { "decoy_teleport", "max_distance", 900, 1100, "Decoy TP 900u", "Decoy TP 900 → 1100u" },
        { "elemental_weapon", "damage", 5, 8, "Dmg 0 → 5", "Dmg 5 → 8" },
        { "energy_shield", "capacity", 40, 60, "Shield 0 → 40 HP", "Shield 40 → 60 HP" },
        { "evasion", "chance", 5, 10, "Evasion 0% → 5%", "Evasion 5% → 10%" },
        { "explosive_molotov", "damage", 35, 40, "Dmg 0 → 35", "Dmg 35 → 40" },
        { "fade", "duration", 1, 2, "0s → 1s", "1s → 2s" },
        { "freeze", "duration", 1, 2, "0s → 1s", "1s → 2s" },
        { "give_levels", "levels", 1, 2, "Levels 0 → 1", "Levels 1 → 2" },
        { "give_xp", "amount", 50, 100, "XP +0 → +50", "XP +50 → +100" },
        { "gravity", "value", 0.9, 0.8, "Gravity 100% → 90%", "Gravity 90% → 80%" },
        { "ground_slam", "shake_duration", 0.4, 0.5, "Shake 0s → 0.4s", "Shake 0.4s → 0.5s" },
        { "headshot_block", "charges", 1, 2, "HS Block 0 → 1", "HS Block 1 → 2" },
        { "health", "amount", 10, 25, "HP 0 → 10", "HP 10 → 25" },
        { "hex_chicken", "duration", 1.2, 1.5, "Hex 1.2s", "Hex 1.2s → 1.5s" },
        { "infinite_ammo", "chance", 50, 75, "Chance 0% → 50%", "Chance 50% → 75%" },
        { "instant_restock", "interval", 14, 12, "Interval 14s", "Interval 14s → 12s" },
        { "invisibility", "alpha", 204, 153, "Invis 0% → 20%", "Invis 20% → 40%" },
        { "longjump", "multiplier", 0.5, 0.9, "Jump 1x → 1.5x", "Jump 1.5x → 1.9x" },
        { "no_recoil", "duration", 1, 2, "No Recoil 0s → 1s", "No Recoil 1s → 2s" },
        { "pickpocket", "amount", 50, 100, "Steal $0 → $50", "Steal $50 → $100" },
        { "player_scale", "scale", 1.1, 1.2, "Scale 1x → 1.1x", "Scale 1.1x → 1.2x" },
        { "poison_smoke", "damage", 2, 4, "2 dmg/0.5s (150u)", "Poison 2 → 4 dmg/0.5s" },
        { "push", "outward", 100, 200, "Force 0 → 100", "Force 100 → 200" },
        { "random_enemy_drain", "heal", 5, 10, "Heal 0 → 5 HP", "Heal 5 → 10 HP" },
        { "reflect_damage", "damage", 3, 6, "Dmg 0 → 3", "Dmg 3 → 6" },
        { "regen", "amount", 2, 4, "HP 0 → 2", "HP 2 → 4" },
        { "respawn", "delay", 3, 2, "Delay 0s → 3s", "Delay 3s → 2s" },
        { "revive_teammate", "health", 40, 50, "Revive 0 → 40 HP", "Revive 40 → 50 HP" },
        { "rewind", "seconds", 2, 3, "Rewind 0s → 2s", "Rewind 2s → 3s" },
        { "set_clip_ammo", "clip_multiplier", 1.2, 1.5, "Magazine 1x → 1.2x", "Magazine 1.2x → 1.5x" },
        { "set_ultimate_cooldown", "seconds", 10, 8, "CD 10s", "CD 10s → 8s" },
        { "shadow_step", "max_distance", 500, 600, "Max Dist 0 → 500u", "Max Dist 500 → 600u" },
        { "shake", "duration", 1, 2, "0s → 1s", "1s → 2s" },
        { "soul_harvest", "max_stacks", 3, 4, "Max 3 Souls", "Souls 3 → 4" },
        { "speed", "value", 1.1, 1.2, "Speed +0% → +10%", "Speed +10% → +20%" },
        { "spirit_walk", "speed_multiplier", 1.2, 1.3, "Speed +20%", "Speed +20% → +30%" },
        { "splash_damage", "percent", 25, 35, "Splash 0% → 25%", "Splash 25% → 35%" },
        { "steal_cash", "amount", 50, 75, "Steal $0 → $50", "Steal $50 → $75" },
        { "swap_position", "range", 750, 850, "Swap Range 0 → 750u", "Swap Range 750 → 850u" },
        { "teleport", "range", 2000, 2500, "Range 0 → 2000u", "Range 2000 → 2500u" },
        { "teleport_dash", "force", 600, 700, "Force 0 → 600", "Force 600 → 700" },
        { "vampiric", "percent", 0.15, 0.25, "Lifesteal 0% → 15%", "Lifesteal 15% → 25%" },
        { "vortex", "damage", 2, 3, "Dmg 0 → 2", "Dmg 2 → 3" },
    };

    // These actions don't read numeric level values. They can still use
    // the enclosing skill's chance or cooldown.
    public static TheoryData<string> Fixed => new()
    {
        "burn_immunity", "cleanse", "drop_weapon", "fall_dmg_immunity", "freeze_immunity",
        "give_weapon", "message", "silent_footsteps", "skill_fx", "sound", "ultimate_immunity"
    };

    [Fact]
    public void EveryRegisteredPrimitiveHasOnePreviewCase()
    {
        var engine = new SkillExecutionEngine(new StrictConfigValidationTests.StubSkillServices());
        var tested = Scaled.Select(row => (string)row[0]).Concat((IEnumerable<string>)Fixed);
        Assert.Equal(engine.RegisteredPrimitives.Order(StringComparer.Ordinal), tested.Order(StringComparer.Ordinal));
    }

    private static SkillDefinition Skill(string type) => new()
    {
        Name = "Example", MaxLevel = 2, Actions = [new() { Type = type }]
    };

    [Theory, MemberData(nameof(Scaled))]
    public void ScaledEffect(string type, string key, double first, double second, string initial, string upgrade)
    {
        var skill = Skill(type);
        skill.Actions[0].LevelValues[key] = [first, second];
        Assert.Equal("Lvl 1: " + initial, FormatNextLevelEffect(skill, 0));
        Assert.Equal("Lvl 2: " + upgrade, FormatNextLevelEffect(skill, 1));
        Assert.Null(FormatNextLevelEffect(skill, 2));
    }

    [Theory, MemberData(nameof(Fixed))]
    public void FixedEffectUsesSkillModifiersWithoutInventingValues(string type)
    {
        var skill = Skill(type);
        Assert.Equal("Lvl 1: Upgrades Example", FormatNextLevelEffect(skill, 0));
        skill.Chances = [25, 50];
        skill.Cooldowns = [10, 8];
        Assert.Equal("Lvl 1: Chance 0% → 25% | CD 10s", FormatNextLevelEffect(skill, 0));
        Assert.Equal("Lvl 2: Chance 25% → 50% | CD 10s → 8s", FormatNextLevelEffect(skill, 1));
        Assert.Null(FormatNextLevelEffect(skill, 2));
    }

    [Fact]
    public void BundledSkills_PreviewEveryAvailableLevelAndStopAtMax()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(Path.Combine(root.FullName, "src/WCS2/configs"));
        Assert.NotEmpty(registry.Races);
        foreach (var race in registry.Races.Concat(registry.DisabledRaces))
        foreach (var skill in race.Skills)
        {
            for (int level = 0; level < skill.MaxLevel; level++)
            {
                string preview = Assert.IsType<string>(FormatNextLevelEffect(skill, level));
                Assert.StartsWith($"Lvl {level + 1}: ", preview);
                Assert.InRange(preview.Split(" | ").Length, 1, 3);
                Assert.DoesNotContain("NaN", preview);
                Assert.DoesNotContain("+-", preview);
                Assert.DoesNotContain("_", preview);
            }
            Assert.Null(FormatNextLevelEffect(skill, skill.MaxLevel));
        }
    }

    [Theory]
    [InlineData("hex_chicken", "Hex 2.5s (+20% Dmg)")]
    [InlineData("spirit_walk", "Spirit 2.5s (+45% Spd)")]
    [InlineData("soul_harvest", "Harvest up to 5 Souls (400u)")]
    [InlineData("decoy_teleport", "Decoy TP (Land, 2500u)")]
    [InlineData("poison_smoke", "5 dmg/0.5s (150u)")]
    public void DefaultsAppearOnlyOnUnlock(string type, string expected)
    {
        var skill = Skill(type);
        Assert.Equal("Lvl 1: " + expected, FormatNextLevelEffect(skill, 0));
        Assert.Equal("Lvl 2: Upgrades Example", FormatNextLevelEffect(skill, 1));
    }

    [Theory]
    [InlineData("heal", "Heal 1 → 2 HP")]
    [InlineData("freeze", "Freeze 1s → 2s")]
    [InlineData("poison", "Dmg 1 → 2")]
    public void AuraUsesEffectSpecificUnits(string effect, string expected)
    {
        var skill = Skill("aura");
        skill.Actions[0].Params["effect"] = JsonSerializer.SerializeToElement(effect);
        skill.Actions[0].LevelValues["value"] = [1, 2];
        Assert.Equal("Lvl 2: " + expected, FormatNextLevelEffect(skill, 1));
    }

    [Theory]
    [InlineData("chain_lightning", "damage_decay", 0.7, 0.85, "Damage retained 70% → 85%")]
    [InlineData("poison_smoke", "max_cloud_duration", 10, 14, "Cloud 10s → 14s")]
    [InlineData("spirit_walk", "alpha", 153, 51, "Invis 40% → 80%")]
    [InlineData("soul_harvest", "duration", 5, 6, "Buff 5s → 6s")]
    [InlineData("soul_harvest", "speed_bonus_per_stack", 0.01, 0.02, "Spd/soul +1% → +2%")]
    [InlineData("energy_shield", "regen_per_second", 5, 10, "Regen 5 → 10 HP/s")]
    [InlineData("give_levels", "bonus_levels", 2, 3, "Bonus levels 2 → 3")]
    [InlineData("give_levels", "bonus_chance", 25, 33, "Bonus chance 25% → 33%")]
    [InlineData("pickpocket", "victim_limit", 300, 400, "Limit $300 → $400")]
    [InlineData("set_clip_ammo", "clip", 10, 20, "Magazine 10 → 20 rounds")]
    [InlineData("set_clip_ammo", "reserve", 30, 60, "Reserve 30 → 60 rounds")]
    [InlineData("aoe_damage", "max_targets", 2, 4, "Targets 2 → 4")]
    [InlineData("longjump", "multiplier", 2.4, 2.7, "Jump 3.4x → 3.5x")]
    [InlineData("speed", "value", 0.85, 0.75, "Speed 85% → 75%")]
    [InlineData("message", "custom_value", 1, 2, "custom value 1 → 2")]
    public void SecondaryParameters(string type, string key, double first, double second, string expected)
    {
        var skill = Skill(type);
        skill.Actions[0].LevelValues[key] = [first, second];
        Assert.Equal("Lvl 2: " + expected, FormatNextLevelEffect(skill, 1));
    }

    [Fact]
    public void ExplicitArmorSetAllowsZeroAndKeepsHelmet()
    {
        var skill = Skill("armor");
        var action = skill.Actions[0];
        action.Params["mode"] = JsonSerializer.SerializeToElement("set");
        action.Params["helmet"] = JsonSerializer.SerializeToElement(true);
        action.Params["amount"] = JsonSerializer.SerializeToElement(0);
        Assert.Equal("Lvl 1: 0 Armor (+Helmet)", FormatNextLevelEffect(skill, 0));
        action.LevelValues["amount"] = [0, 40];
        Assert.Equal("Lvl 2: 0 Armor → 40 Armor (+Helmet)", FormatNextLevelEffect(skill, 1));
    }

    [Fact]
    public void DamageRangesStayPairedAndDoNotCrowdOutCooldown()
    {
        var skill = Skill("bonus_damage");
        skill.Chances = [25, 35];
        skill.Cooldowns = [10, 7];
        var values = skill.Actions[0].LevelValues;
        values["min_damage"] = [3, 5];
        values["max_damage"] = [8, 10];
        Assert.Equal("Lvl 1: Chance 0% → 25% | Dmg 0 → 3-8 | CD 10s", FormatNextLevelEffect(skill, 0));
        Assert.Equal("Lvl 2: Chance 25% → 35% | Dmg 3-8 → 5-10 | CD 10s → 7s", FormatNextLevelEffect(skill, 1));
    }
}
