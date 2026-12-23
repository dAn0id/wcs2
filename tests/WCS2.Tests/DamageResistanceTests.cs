using WCS2.Config;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class DamageResistanceTests
{
    [Fact]
    public void StrongestWinsAndWeakerProtectionReturnsAtExpiry()
    {
        var grants = new DamageResistances();
        grants.Add("poison", .25f, 0, 0);
        grants.Add("poison", 1f, 5, 2);
        grants.Add("poison", .5f, 8, 3);
        Assert.Equal(0f, grants.Reduce("poison", 20, 6));
        Assert.Equal(20f, grants.Reduce("fire", 20, 6));
        Assert.Equal(10f, grants.Reduce("poison", 20, 7));
        Assert.Equal(15f, grants.Reduce("poison", 20, 11));
    }

    [Fact]
    public void RefreshExtendsProtectionWithoutStacking()
    {
        var grants = new DamageResistances();
        grants.Add("fire", .5f, 10, 0);
        grants.Add("fire", .5f, 10, 5);
        Assert.Equal(4f, grants.Reduce("fire", 8, 6));
        Assert.Equal(4f, grants.Reduce("fire", 8, 14));
        Assert.Equal(8f, grants.Reduce("fire", 8, 15));
    }

    [Fact]
    public void InvalidDurationDoesNotBecomePermanent()
    {
        var grants = new DamageResistances();
        grants.Add("ice", 1, -1, 0);
        grants.Add("ice", float.NaN, 0, 0);
        Assert.Equal(5f, grants.Reduce("ice", 5, 1));
    }

    [Theory]
    [InlineData("poison_smoke", "poison")]
    [InlineData("chain_lightning", "lightning")]
    [InlineData("burn_dot", "fire")]
    [InlineData("explosive_molotov", "explosion")]
    [InlineData("reflect_damage", "reflection")]
    [InlineData("aoe_freeze", "ice")]
    [InlineData("soul_harvest", "soul")]
    public void ResistanceUsesResolvedTypeEvenWhenArmorIsOverridden(string primitive, string type)
    {
        var hit = new SkillActionConfig { Type = primitive };
        hit.Params["ignore_armor"] = System.Text.Json.JsonSerializer.SerializeToElement(!hit.IgnoresArmor());
        var grants = new DamageResistances();
        grants.Add(type, .3f, 0, 0);
        Assert.Equal(7f, grants.Reduce(hit.ResolveDamageType(), 10, 1));
    }
}
