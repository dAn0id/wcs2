using System.Text.Json;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class SkillArmorTests
{
    [Theory]
    [InlineData("poison", true)]
    [InlineData("fire", true)]
    [InlineData("lightning", true)]
    [InlineData("life_drain", true)]
    [InlineData("soul", true)]
    [InlineData("shadow", true)]
    [InlineData("ice", false)]
    [InlineData("critical", false)]
    [InlineData("roots", false)]
    [InlineData("physical", false)]
    [InlineData("explosion", false)]
    [InlineData("reflection", false)]
    public void TypeWinsOverPrimitiveAndExplicitBooleanWinsOverType(string type, bool bypass)
    {
        var action = new SkillActionConfig { Type = bypass ? "aoe_damage" : "burn_dot" };
        action.Params["damage_type"] = JsonSerializer.SerializeToElement(type);
        Assert.Equal(bypass, action.IgnoresArmor());
        action.Params["ignore_armor"] = JsonSerializer.SerializeToElement(!bypass);
        Assert.Equal(!bypass, action.IgnoresArmor());
    }

    [Theory]
    [InlineData("poison_smoke", true)]
    [InlineData("burn_dot", true)]
    [InlineData("chain_lightning", true)]
    [InlineData("soul_harvest", true)]
    [InlineData("random_enemy_drain", true)]
    [InlineData("reflect_damage", false)]
    [InlineData("aoe_freeze", false)]
    [InlineData("bonus_damage", false)]
    [InlineData("explosive_molotov", false)]
    public void AutomaticTypeFollowsPrimitive(string type, bool bypass)
        => Assert.Equal(bypass, new SkillActionConfig { Type = type }.IgnoresArmor());

    [Theory]
    [InlineData("burn", true)]
    [InlineData("poison", true)]
    [InlineData("slow", false)]
    public void AuraFollowsEffect(string effect, bool bypass)
    {
        var action = new SkillActionConfig { Type = "aura" };
        action.Params["effect"] = JsonSerializer.SerializeToElement(effect);
        Assert.Equal(bypass, action.IgnoresArmor());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-40)]
    [InlineData(60)]
    public void HealingStartsInUpperThird(float pitch)
    {
        var (forward, up) = DamageNumbers.HealingOffset(pitch);
        double angle = Math.Atan2(up, forward) + pitch * Math.PI / 180;
        double screenY = 0.5 - Math.Tan(angle) / (2 * Math.Tan(37 * Math.PI / 180));
        Assert.InRange(screenY, 0.27, 0.30);
    }
}
