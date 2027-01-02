using System.Text.Json;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class ShopHealthLimitTests
{
    private static ItemDefinition Gem(int amount = 50, float delay = 0, string mode = "add") => new()
    {
        Key = "gem", Trigger = SkillTrigger.PlayerSpawn,
        Actions = [new SkillActionConfig { Type = "health", Delay = delay,
            Params = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                JsonSerializer.Serialize(new { amount, mode, message = "Bonus {amount}" }))! }]
    };

    [Theory]
    [InlineData(100, 200, 150)]
    [InlineData(175, 200, 200)]
    [InlineData(200, 200, 0)]
    [InlineData(225, 200, 0)]
    [InlineData(225, 0, 275)]
    public void ShopOnly(int hp, int cap, int expected)
    {
        var g = new PrimitiveScenario { Health = hp };
        g.Race.TotalMaxHealth = cap;
        g.Engine.ExecuteItemActions(g.Owner, g.Session, Gem());
        if (expected == 0) Assert.Empty(g.Invocations("SetHealth"));
        else
        {
            Assert.Equal(expected, Assert.Single(g.Invocations("SetHealth"))[1]);
            Assert.Contains(g.Invocations("PrintChat"), args => args[1]!.ToString()!.Contains($"Bonus {expected-hp}"));
        }
        g.Cast("health", new { amount = 200 }, trigger: SkillTrigger.PlayerSpawn);
        Assert.Equal(hp + 200, g.Invocations("SetHealth").Last()[1]);
    }

    [Fact]
    public void DelayedBonusReservesRoomAndChecksLiveHp()
    {
        var g = new PrimitiveScenario { Health = 160 };
        g.Race.TotalMaxHealth = 200;
        var gem = Gem(delay: 0.2f);
        Assert.True(ShopHealthLimit.IsHealthPurchase(gem));
        g.Engine.ExecuteItemActions(g.Owner, g.Session, gem, suppressChat: true);
        Assert.True(g.Session.ShopHealth.Full(160, 200, g.Now));
        g.Health = 175;
        g.TimerFor("action_race_health")();
        Assert.Equal(200, Assert.Single(g.Invocations("SetHealth"))[1]);
        Assert.Contains("Bonus 25", Assert.Single(g.Invocations("PrintChat"))[1]!.ToString());
        Assert.False(g.Session.ShopHealth.Full(160, 200, g.Now));
    }

    [Fact]
    public void SetAndStackedBonuses()
    {
        var g = new PrimitiveScenario { Health = 125 };
        g.Race.TotalMaxHealth = 180;
        g.Engine.ExecuteItemActions(g.Owner, g.Session, Gem());
        g.Health = (int)Assert.Single(g.Invocations("SetHealth"))[1]!;
        g.Engine.ExecuteItemActions(g.Owner, g.Session, Gem(300, mode: "set"));
        Assert.Equal(180, g.Invocations("SetHealth").Last()[1]);
        Assert.False(ShopHealthLimit.IsHealthPurchase(Gem(-5)));
    }

    [Theory]
    [InlineData("[WCS]", "[WCS2]")]
    [InlineData("[Community]", "[Community]")]
    [InlineData("", "")]
    public void PrefixMigration(string configured, string expected)
    {
        var config = new WcsConfig { ChatPrefix = configured };
        config.ValidateAndSanitize();
        Assert.Equal(expected, config.ChatPrefix);
    }

    [Fact]
    public void ValidateLimits()
    {
        var r = new RaceDefinition();
        Assert.Equal(0, r.TotalMaxHealth);
        r.TotalMaxHealth = -1;
        Assert.Throws<JsonException>(() => r.ValidateAndSanitize());
        r.TotalMaxHealth = 999;
        bool warned = false;
        r.ValidateAndSanitize(onWarning: (key, _) => warned |= key == "total_max_health");
        Assert.True(warned);
        Assert.Equal(500, r.TotalMaxHealth);
    }
}
