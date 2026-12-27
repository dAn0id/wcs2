using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Stateful custom-handler behavior driven through PrimitiveScenario: Phoenix
// pool/FFA revive, Succubus skull economy, Serpent Ward charges/ticks,
// Defiladed barrel spawn safety, Archmage toggle and Warden heal brackets.
public sealed class CustomHandlerBranchTests
{
    private static PrimitiveScenario Game()
    {
        var game = new PrimitiveScenario();
        game.Session.SteamId = 101;
        return game;
    }

    private static SkillContext Ctx(PrimitiveScenario game, SkillTrigger trigger,
        string? skillKey = null, int level = 1, float[]? chances = null,
        SkillActionConfig? action = null, bool damageInfo = false)
    {
        SkillDefinition? skill = null;
        if (skillKey != null)
        {
            skill = new SkillDefinition { Key = skillKey, Name = skillKey, Trigger = trigger };
            if (chances != null) skill.Chances = [.. chances];
            if (action != null) skill.Actions = [action];
        }
        return new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, Skill = skill, SkillLevel = level, Trigger = trigger,
            Attacker = game.Victim, Victim = game.Victim, DamageDealt = 40,
            DamageInfo = damageInfo
                ? (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo)) : null
        };
    }

    private static SkillActionConfig Action(object parameters)
    {
        var action = new SkillActionConfig { Type = "custom" };
        action.Params = JsonSerializer.SerializeToElement(parameters)
            .Deserialize<Dictionary<string, JsonElement>>()!;
        return action;
    }

    // --- Blood Mage Phoenix ---

    [Fact]
    public void Phoenix_NonSpawnTriggerRefuses()
    {
        var game = Game();
        var handler = new BloodMagePhoenixHandler(new RoundTracker()) { World = game };
        var ctx = Ctx(game, SkillTrigger.PlayerUltimate, "phoenix");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Calls);
    }

    [Fact]
    public void Phoenix_TeamRollAddsChargeOncePerRound()
    {
        var game = Game();
        var handler = new BloodMagePhoenixHandler(new RoundTracker()) { World = game };
        var ctx = Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]);
        handler.Execute(ctx);
        Assert.True(ctx.Activated);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("1 revival charge(s)"));
        var again = Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]);
        handler.Execute(again);
        Assert.False(again.Activated); // once per round per mage
        handler.OnRoundStart();
        var nextRound = Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]);
        handler.Execute(nextRound);
        Assert.True(nextRound.Activated);
    }

    [Fact]
    public void Phoenix_FailedRollAddsNoCharge()
    {
        var game = Game();
        var handler = new BloodMagePhoenixHandler(new RoundTracker()) { World = game };
        var ctx = Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [0f]);
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("PrintChat"));
    }

    [Fact]
    public void Phoenix_TeamChargeRevivesDeadTeammateAfterCountdown()
    {
        var game = Game();
        var tracker = new RoundTracker();
        var handler = new BloodMagePhoenixHandler(tracker) { World = game };
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]));
        game.Dead = true;
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("resurrected in 3 seconds"));
        var timers = game.Invocations("AddTimer").ToList();
        Assert.Equal(3, timers.Count);
        ((Action)timers[0][1]!)();
        ((Action)timers[1][1]!)();
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("revival in 2..."));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("revival in 1..."));
        ((Action)timers[2][1]!)();
        Assert.Single(game.Invocations("RespawnPlayer"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Resurrected by Phoenix!"));
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Phoenix);
        // Pool is empty now: a second death queues nothing.
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Equal(3, game.Invocations("AddTimer").Count());
    }

    [Fact]
    public void Phoenix_PendingRespawnDoesNotWasteCharge()
    {
        var game = Game();
        var tracker = new RoundTracker();
        var handler = new BloodMagePhoenixHandler(tracker) { World = game };
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]));
        tracker.MarkPendingRespawn(1);
        game.Dead = true;
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Empty(game.Invocations("AddTimer"));
    }

    [Fact]
    public void Phoenix_FfaSelfReviveFlagAndDeathSpotRespawn()
    {
        var game = Game();
        game.FreeForAll = true;
        var handler = new BloodMagePhoenixHandler(new RoundTracker()) { World = game };
        // Chance 0: flag cleared, no activation.
        var failed = Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [0f]);
        handler.Execute(failed);
        Assert.False(failed.Activated);
        Assert.Equal(false, game.Data[(1, SkillStateKeys.PhoenixFfa)]);
        // Death without flag queues nothing.
        game.Dead = true;
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Empty(game.Invocations("AddTimer"));
        // With flag: countdown with death-origin pillar, then respawn.
        game.Data[(1, SkillStateKeys.PhoenixFfa)] = true;
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Equal(false, game.Data[(1, SkillStateKeys.PhoenixFfa)]);
        Assert.Single(game.Invocations("DrawPillar"));
        var timers = game.Invocations("AddTimer").ToList();
        ((Action)timers[2][1]!)();
        var respawn = Assert.Single(game.Invocations("RespawnPlayer"));
        Assert.NotNull(respawn[1]); // death origin passed through
    }

    [Fact]
    public void Phoenix_CountdownAbortsWhenPlayerRevivedMeanwhile()
    {
        var game = Game();
        var handler = new BloodMagePhoenixHandler(new RoundTracker()) { World = game };
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "phoenix", chances: [100f]));
        game.Dead = true;
        handler.TryConsumeTeamPhoenix(Ctx(game, SkillTrigger.PlayerDeath));
        game.Dead = false; // revived by something else
        var timers = game.Invocations("AddTimer").ToList();
        ((Action)timers[2][1]!)();
        Assert.Empty(game.Invocations("RespawnPlayer"));
    }

    // --- Succubus skulls ---

    private static (PrimitiveScenario Game, SuccubusSkullsHandler Handler) Succubus()
    {
        var game = Game();
        return (game, new SuccubusSkullsHandler(new RoundTracker(), game.Sessions) { World = game });
    }

    private static void CollectSkulls(PrimitiveScenario game, SuccubusSkullsHandler handler, int count)
    {
        for (int i = 0; i < count; i++)
            handler.Execute(Ctx(game, SkillTrigger.PlayerAttacker, "head_hunter", chances: [100f]));
    }

    [Fact]
    public void Succubus_HeadHunterCollectsSkullsUpToCap()
    {
        var (game, handler) = Succubus();
        CollectSkulls(game, handler, 7);
        Assert.Equal(7, game.Invocations("DealDamage").Count());
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Collected a skull! (5 / 5)"));
        Assert.Equal(5, game.Invocations("PrintChat")
            .Count(a => ((string)a[1]!).Contains("Collected a skull")));
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn)); // race spawn report
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("collected 5 / 5 skulls"));
    }

    [Fact]
    public void Succubus_HeadHunterFailedRollAndDamagePreFolding()
    {
        var (game, handler) = Succubus();
        var failed = Ctx(game, SkillTrigger.PlayerAttacker, "head_hunter", chances: [0f]);
        handler.Execute(failed);
        Assert.False(failed.Activated);
        Assert.Empty(game.Invocations("DealDamage"));

        var folded = Ctx(game, SkillTrigger.PlayerAttacker, "head_hunter",
            chances: [100f], damageInfo: true);
        handler.Execute(folded);
        Assert.True(folded.BonusDamage is >= 9 and <= 15);
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Succubus_IncantationConvertsSkullsOncePerRound()
    {
        var (game, handler) = Succubus();
        var noSkulls = Ctx(game, SkillTrigger.PlayerSpawn, "incantation", chances: [100f]);
        handler.Execute(noSkulls);
        Assert.False(noSkulls.Activated);

        CollectSkulls(game, handler, 2);
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "incantation", chances: [100f]));
        Assert.Equal(80, Assert.Single(game.Invocations("SetHealth"))[1]); // 60 + 2*10
        Assert.Equal(300, Assert.Single(game.Invocations("SetCash"))[1]);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Incantation granted +$300 and +20 HP"));
        var second = Ctx(game, SkillTrigger.PlayerSpawn, "incantation", chances: [100f]);
        handler.Execute(second);
        Assert.False(second.Activated); // once per round
        handler.OnRoundStart();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "incantation", chances: [100f]));
        Assert.Equal(2, game.Invocations("SetCash").Count());
    }

    [Fact]
    public void Succubus_TransformationSpendsSkullForBuffs()
    {
        var (game, handler) = Succubus();
        var broke = Ctx(game, SkillTrigger.PlayerUltimate, "transformation");
        handler.Execute(broke);
        Assert.False(broke.Activated);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("no skulls"));

        CollectSkulls(game, handler, 1);
        var ctx = Ctx(game, SkillTrigger.PlayerUltimate, "transformation");
        handler.Execute(ctx);
        Assert.True(ctx.Activated);
        Assert.Equal(0.5f, Assert.Single(game.Invocations("SetGravity"))[1]);
        Assert.Equal(85, Assert.Single(game.Invocations("SetHealth"))[1]); // 60 + 25
        Assert.Equal(0.25f, Assert.Single(game.Invocations("SetSpeed"))[1]);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Wings);
    }

    [Fact]
    public void Succubus_TransformationCapsHealthAndSpeed()
    {
        var (game, handler) = Succubus();
        CollectSkulls(game, handler, 2);
        game.Health = 190;
        handler.Execute(Ctx(game, SkillTrigger.PlayerUltimate, "transformation",
            action: Action(new { bonus_hp = 50, health_cap = 200, bonus_speed = 0.8, speed_cap = 1.5 })));
        Assert.Equal(200, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("health cap reached (200 HP)"));
        Assert.Equal(0.5f, Assert.Single(game.Invocations("SetSpeed"))[1]); // capped at 1.5x total
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("speed cap reached"));
        // Second transformation at full HP: no heal write, cap message only.
        game.Health = 200;
        handler.Execute(Ctx(game, SkillTrigger.PlayerUltimate, "transformation",
            action: Action(new { health_cap = 200 })));
        Assert.Single(game.Invocations("SetHealth"));
    }

    [Fact]
    public void Succubus_CleanupWipesSkullsOnDisconnectOrRaceChange()
    {
        var (game, handler) = Succubus();
        CollectSkulls(game, handler, 3);
        handler.OnCleanup(game.Owner, game.Session); // race "test" does not use handler
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn));
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("collected 0 / 5 skulls"));
    }

    [Fact]
    public void Succubus_InvalidOwnerRefuses()
    {
        var (game, handler) = Succubus();
        game.Disconnected = true;
        var ctx = Ctx(game, SkillTrigger.PlayerAttacker, "head_hunter", chances: [100f]);
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
    }

    // --- Shadow Hunter ward ---

    private static (PrimitiveScenario Game, ShadowHunterWardHandler Handler, RoundTracker Tracker) Ward()
    {
        var game = Game();
        var tracker = new RoundTracker();
        return (game, new ShadowHunterWardHandler(tracker, game.Sessions) { World = game }, tracker);
    }

    [Fact]
    public void Ward_ResolveConfiguredCharges()
    {
        var game = Game();
        Assert.Equal(3, ShadowHunterWardHandler.ResolveConfiguredCharges(game.Race, game.Session));
        var skill = new SkillDefinition { Key = "ward", CustomHandler = "shadow_hunter_ward" };
        skill.Actions = [Action(new { charges = 7 })];
        game.Race.Skills.Add(skill);
        game.Session.SetSkillLevel("ward", 1);
        Assert.Equal(7, ShadowHunterWardHandler.ResolveConfiguredCharges(game.Race, game.Session));
    }

    [Fact]
    public void Ward_PlacementConsumesChargeAndTicksSlowAndDamage()
    {
        var (game, handler, _) = Ward();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "serpent_ward"));
        Assert.Equal(3, game.Data[(1, SkillStateKeys.WardCharges)]);
        var placed = Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward");
        handler.Execute(placed);
        Assert.True(placed.Activated);
        Assert.Equal(2, game.Data[(1, SkillStateKeys.WardCharges)]);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Serpent Ward placed! (2 remaining"));

        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("AddTimer"))[1]);
        tick(); tick(); tick();
        Assert.Equal(6, game.Invocations("SetSpeedMultiplier").Count()); // 2 enemies x 3 ticks
        Assert.Empty(game.Invocations("DealDamage")); // damage only every 4th tick
        tick();
        Assert.Equal(2, game.Invocations("DealDamage").Count());
        Assert.All(game.Invocations("DealDamage"), a => Assert.Equal(10f, a[2]));
    }

    [Fact]
    public void Ward_NoChargesRefusesPlacement()
    {
        var (game, handler, _) = Ward();
        handler.InitializeSpawnCharges(game.Owner, game, charges: 1);
        handler.Execute(Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward"));
        var refused = Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward");
        handler.Execute(refused);
        Assert.False(refused.Activated);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("no Serpent Wards remaining"));
        // Mid-round respawn does not refill charges.
        handler.InitializeSpawnCharges(game.Owner, game, charges: 3);
        Assert.Equal(0, game.Data[(1, SkillStateKeys.WardCharges)]);
    }

    [Fact]
    public void Ward_TickAfterRoundEndDestroysWard()
    {
        var (game, handler, tracker) = Ward();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "serpent_ward"));
        handler.Execute(Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward"));
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("AddTimer"))[1]);
        tracker.MarkRoundEnd();
        tick();
        Assert.Empty(game.Invocations("SetSpeedMultiplier"));
        handler.OnRoundEnd();
        handler.OnRoundStart();
    }

    [Fact]
    public void Ward_CleanupOnDisconnectDestroysWards()
    {
        var (game, handler, _) = Ward();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "serpent_ward"));
        handler.Execute(Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward"));
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("AddTimer"))[1]);
        handler.OnCleanup(game.Owner, game.Session, isDisconnect: true);
        tick(); // ward destroyed: tick is inert via owner/round checks or removal
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Ward_DeadOrSpectatorPlacementRefuses()
    {
        var (game, handler, _) = Ward();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn, "serpent_ward"));
        game.OwnerTeam = CsTeam.Spectator;
        var ctx = Ctx(game, SkillTrigger.PlayerAbility, "serpent_ward");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("AddTimer"));
    }

    // --- Defiladed destructor ---

    private static (PrimitiveScenario Game, DefiladedDestructorHandler Handler) Destructor()
    {
        var game = Game();
        return (game, new DefiladedDestructorHandler(new RoundTracker(), game.Sessions) { World = game });
    }

    [Fact]
    public void Destructor_SpawnDisguiseLoadoutAndDelayedP250()
    {
        var (game, handler) = Destructor();
        game.Health = 100;
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn));
        Assert.Single(game.Invocations("SetPropDisguise"));
        Assert.Single(game.Invocations("RestrictAllExcept"));
        Assert.Single(game.Invocations("StripWeapons"));
        Assert.Equal(40, Assert.Single(game.Invocations("SetHealth"))[1]); // -60 HP penalty
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("You are now a Barrel!"));
        game.TimerFor("dd_give_p250")();
        Assert.Contains(game.Invocations("GiveWeapon"), a => Equals(a[1], "weapon_p250"));
        game.TimerFor("dd_p250_clip")();
        var clip = Assert.Single(game.Invocations("SetClipAndAmmo"));
        Assert.Equal(250, clip[2]);
        Assert.Equal(0, clip[3]);
    }

    [Fact]
    public void Destructor_SpawnTimersAbortAfterRaceChange()
    {
        var (game, handler) = Destructor();
        handler.Execute(Ctx(game, SkillTrigger.PlayerSpawn));
        game.Session.CurrentRaceKey = "other";
        game.TimerFor("dd_give_p250")();
        game.TimerFor("dd_p250_clip")();
        Assert.Empty(game.Invocations("GiveWeapon"));
        Assert.Empty(game.Invocations("SetClipAndAmmo"));
    }

    [Fact]
    public void Destructor_BarrelTooCloseToWallRefuses()
    {
        var (game, handler) = Destructor();
        game.AimDistance = 20; // obstacle 20u ahead
        var ctx = Ctx(game, SkillTrigger.PlayerUltimate, "build_barrel");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Too close to a wall"));
        Assert.Empty(game.Invocations("SpawnPhysicsProp"));
    }

    [Fact]
    public void Destructor_BarrelSpawnFailureRefunds()
    {
        var (game, handler) = Destructor();
        game.AimDistance = 200; // clear ahead; recorder prop spawn returns null
        var ctx = Ctx(game, SkillTrigger.PlayerUltimate, "build_barrel");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Single(game.Invocations("SpawnPhysicsProp"));
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Could not spawn barrel"));
    }

    [Fact]
    public void Destructor_BarrelPullsBackFromMidRangeObstacle()
    {
        var (game, handler) = Destructor();
        game.AimDistance = 60; // obstacle between 42 and 85: spawn pulled to 36u
        handler.Execute(Ctx(game, SkillTrigger.PlayerUltimate, "build_barrel"));
        var spawn = Assert.Single(game.Invocations("SpawnPhysicsProp"));
        var pos = Assert.IsType<Vector>(spawn[0]);
        Assert.Equal(36f, pos.X, 1);
    }

    [Fact]
    public void Destructor_DeadUltimateRefusesAndCleanupIsSafe()
    {
        var (game, handler) = Destructor();
        game.Dead = true;
        var ctx = Ctx(game, SkillTrigger.PlayerUltimate, "build_barrel");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        handler.OnCleanup(game.Owner, game.Session, isDisconnect: true);
        handler.OnRoundStart();
        handler.OnRoundEnd();
    }

    // --- Archmage lift off ---

    [Fact]
    public void Archmage_ToggleOnGrantsFlightAndBonusHp_ToggleOffLands()
    {
        var game = Game();
        var handler = new ArchmageLiftOffHandler { World = game };
        var on = Ctx(game, SkillTrigger.PlayerUltimate, "lift_off", level: 3);
        handler.Execute(on);
        Assert.False(on.Activated); // cooldown refunded while flying
        Assert.Equal(true, game.Data[(1, SkillStateKeys.ArchmageFlying)]);
        Assert.Equal(12, game.Data[(1, SkillStateKeys.ArchmageBonusHp)]); // level 3 default
        Assert.Equal(72, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Contains(game.Invocations("SetJetpack"), a => Equals(a[1], true));

        var off = Ctx(game, SkillTrigger.PlayerUltimate, "lift_off", level: 3);
        handler.Execute(off);
        Assert.True(off.Activated);
        Assert.Equal(false, game.Data[(1, SkillStateKeys.ArchmageFlying)]);
        Assert.Equal(48, game.Invocations("SetHealth").Last()[1]); // 60 - 12 stored bonus
        Assert.Contains(game.Invocations("SetJetpack"), a => Equals(a[1], false));
    }

    [Fact]
    public void Archmage_BotAndDeadRefuse_CustomBonusHp()
    {
        var game = Game();
        var handler = new ArchmageLiftOffHandler { World = game };
        game.Session.IsBot = true;
        var bot = Ctx(game, SkillTrigger.PlayerUltimate, "lift_off");
        handler.Execute(bot);
        Assert.False(bot.Activated);
        game.Session.IsBot = false;
        handler.Execute(Ctx(game, SkillTrigger.PlayerUltimate, "lift_off",
            action: Action(new { bonus_hp = 30 })));
        Assert.Equal(90, Assert.Single(game.Invocations("SetHealth"))[1]);
        handler.OnCleanup(game.Owner, game.Session, isDisconnect: true);
    }

    // --- Warden restoration ---

    [Theory]
    [InlineData(175, false)]
    [InlineData(200, false)]
    [InlineData(60, true)]
    [InlineData(5, true)]
    public void Warden_HealBracketsAndThreshold(int hp, bool activated)
    {
        var game = Game();
        game.Health = hp;
        var handler = new WardenRestorationHandler { World = game };
        var ctx = Ctx(game, SkillTrigger.PlayerAbility, "restoration");
        handler.Execute(ctx);
        Assert.Equal(activated, ctx.Activated);
        if (!activated)
        {
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("at or above 175 HP"));
            Assert.Empty(game.Invocations("SetHealth"));
        }
        else
        {
            int newHp = (int)Assert.Single(game.Invocations("SetHealth"))[1]!;
            Assert.True(newHp > hp);
            if (hp < 10) Assert.True(newHp <= 100); // low tier capped at 100
            Assert.Single(game.Invocations("ShowHealing"));
        }
    }

    [Fact]
    public void Warden_DeadRefuses()
    {
        var game = Game();
        game.Dead = true;
        var handler = new WardenRestorationHandler { World = game };
        var ctx = Ctx(game, SkillTrigger.PlayerAbility, "restoration");
        handler.Execute(ctx);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Calls);
    }
}
