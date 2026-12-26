using System.Text.Json;
using WCS2.Config;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public sealed class SkillFeedbackTests
{
    [Theory]
    [InlineData("knife", "weapon_bayonet", true)]
    [InlineData("weapon_knife", "knife_karambit", true)]
    [InlineData("scout", "weapon_ssg08", true)]
    [InlineData("hegrenade", "hegrenade_projectile", true)]
    [InlineData("weapon_molotov", "inferno", true)]
    [InlineData("weapon_ak47", " AK47 ", true)]
    [InlineData("ak47", "WEAPON_AK47", true)]
    [InlineData("hegrenade", "inferno", false)]
    [InlineData("usp", "weapon_glock", false)]
    [InlineData("knife", null, false)]
    public void WeaponFilter_HandlesGameEventsAndLegacyAliases(string filter, string? weapon, bool matches)
    {
        var skill = new SkillDefinition { Weapons = [filter] };
        skill.PrecomputeMetadata();
        Assert.Equal(matches, skill.MatchesWeapon(weapon));
        skill.Weapons.Clear();
        skill.PrecomputeMetadata();
        Assert.True(skill.MatchesWeapon(null));
    }

    [Theory]
    [InlineData("health", "amount", 45, "add", "+45 HP")]
    [InlineData("armor", "amount", 0, "set", "0 Armor")]
    [InlineData("armor", "amount", 10, "add", "+10 Armor")]
    [InlineData("speed", "value", 1.3, "set", "+30% Speed")]
    [InlineData("speed", "value", 0.25, "add", "+25% Speed")]
    [InlineData("gravity", "value", 0.4, "subtract", "-40% Gravity")]
    [InlineData("gravity", "value", 0.7, "multiply", "70% Gravity")]
    [InlineData("invisibility", "alpha", 153, "set", "40% Invis")]
    [InlineData("invisibility", "percent", 50, "set", "50% Invis")]
    [InlineData("evasion", "chance", 20, "set", "20% Evasion")]
    [InlineData("damage_resistance", "resistance", 1.2, "set", "100% physical resistance")]
    [InlineData("damage_absorb", "absorb", 0.25, "set", "25% Absorb")]
    [InlineData("explosive_molotov", "damage", 30, "set", "30 AoE")]
    [InlineData("instant_restock", "interval", 5, "set", "5s")]
    [InlineData("player_scale", "scale", 2, "set", "2x Scale")]
    [InlineData("attack_speed", "multiplier", 1.5, "set", "+50% Fire Rate")]
    [InlineData("headshot_block", "charges", 2, "set", "HS Block x2")]
    [InlineData("decoy_teleport", "max_distance", 900, "set", "Decoy TP (Land, 900u)")]
    public void SpawnSummary_UsesCurrentSkillLevelAndCorrectUnits(
        string type, string key, double value, string mode, string expected)
    {
        var skill = new SkillDefinition
        {
            Name = "Buff",
            Actions = [new()
            {
                Type = type,
                LevelValues = { [key] = [1, value] },
                Params = { ["mode"] = JsonSerializer.SerializeToElement(mode) }
            }]
        };
        Assert.Contains($"Buff ({expected})", SkillExecutionEngine.FormatSpawnSkillSummary(skill, 2));
    }

    [Theory]
    [InlineData("burn_immunity", "freeze_immunity", "Burn Immune, Freeze Immune")]
    [InlineData("silent_footsteps", "fall_dmg_immunity", "Silent, No Fall Dmg")]
    [InlineData("ultimate_immunity", "no_recoil", "Ult Immune, No Recoil")]
    public void SpawnSummary_SkipsCosmeticsAndStopsAtTwoEffects(string first, string second, string expected)
    {
        var skill = new SkillDefinition
        {
            Name = "Passive",
            Actions = [new() { Type = "sound" }, new() { Type = first },
                new() { Type = second }, new() { Type = "headshot_block" }]
        };
        var summary = SkillExecutionEngine.FormatSpawnSkillSummary(skill, 1);
        Assert.Contains($"Passive ({expected})", summary);
        Assert.DoesNotContain("HS Block", summary);
    }
}
