using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Branch coverage for CombatPrimitives: guards, refunds, messages, falloff,
// immunity, deferred reflection and timer cancellation paths that the
// one-effect-per-primitive scenario in PrimitiveExecutionTests cannot reach.
public sealed class CombatPrimitiveBranchTests
{
    private static SkillContext ManualCtx(PrimitiveScenario game, string type, object? parameters = null,
        string target = "self", bool withDamageInfo = false, bool skillDamage = false)
    {
        var action = new SkillActionConfig { Type = type, Target = target };
        if (parameters != null)
            action.Params = JsonSerializer.SerializeToElement(parameters).Deserialize<Dictionary<string, JsonElement>>()!;
        var ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, Skill = new() { Key = type, Name = type }, SkillLevel = 1,
            Trigger = SkillTrigger.PlayerAttacker, Attacker = game.Victim, Victim = game.Victim,
            DamageDealt = 40, WeaponName = "ak47", IsSkillDamage = skillDamage,
            DamageInfo = withDamageInfo
                ? (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo)) : null
        };
        game.Engine.GetPrimitive(type).Execute(ctx, action);
        return ctx;
    }

    // --- bonus_damage ---

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void BonusDamage_NonPositiveDamage_DoesNothing(int damage)
    {
        var game = new PrimitiveScenario();
        game.Cast("bonus_damage", new { damage });
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void BonusDamage_DeadOwner_DoesNothing()
    {
        var game = new PrimitiveScenario { Dead = true };
        game.Cast("bonus_damage", new { damage = 10 });
        Assert.Empty(game.Calls);
    }

    [Fact]
    public void BonusDamage_RolledRangeAndMessages_ReportRoundedDamage()
    {
        var game = new PrimitiveScenario();
        game.Cast("bonus_damage", new
        {
            min_damage = 12, max_damage = 12,
            center_message = "Crit {value}", victim_message = "Ouch {value}"
        });
        Assert.Equal(12f, Assert.Single(game.Invocations("DealDamage"))[2]);
        Assert.Contains("Crit 12", (string)Assert.Single(game.Invocations("PrintCenter"))[1]!);
        var chat = Assert.Single(game.Invocations("PrintChat"));
        Assert.Same(game.Victim, chat[0]);
        Assert.Contains("Ouch 12", (string)chat[1]!);
    }

    [Theory]
    [InlineData("critical_strike", SkillFx.Critical)]
    [InlineData("critical_grenade", SkillFx.Grenade)]
    [InlineData("arcane_bolts", SkillFx.Bolt)]
    public void BonusDamage_CriticalSkills_PlayTheirFx(string skillKey, SkillFx fx)
    {
        var game = new PrimitiveScenario();
        game.Cast("bonus_damage", new { damage = 10 }, skillKey: skillKey);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == fx);
        Assert.Equal(skillKey != "arcane_bolts", game.Invocations("MarkCritical").Any());
    }

    [Fact]
    public void BonusDamage_BlockedHit_SuppressesPulse()
    {
        var game = new PrimitiveScenario { Blocked = true };
        var ctx = game.Cast("bonus_damage", new { damage = 10 }, skillKey: "critical_strike");
        Assert.True(ctx.SuppressPulse);
        Assert.Empty(game.Invocations("PlaySkillFx"));
    }

    [Fact]
    public void BonusDamage_InsideDamagePre_FoldsIntoBonusDamageInsteadOfDealing()
    {
        var game = new PrimitiveScenario();
        var ctx = ManualCtx(game, "bonus_damage", new { damage = 15 }, withDamageInfo: true);
        Assert.Equal(15f, ctx.BonusDamage);
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Single(game.Invocations("ReduceSkillDamage"));
    }

    [Fact]
    public void BonusDamage_InsideDamagePre_IgnoreArmorDealsSeparately()
    {
        var game = new PrimitiveScenario();
        var ctx = ManualCtx(game, "bonus_damage", new { damage = 15, ignore_armor = true }, withDamageInfo: true);
        Assert.Equal(0f, ctx.BonusDamage);
        Assert.Single(game.Invocations("DealDamage"));
    }

    // --- reflect_damage ---

    [Fact]
    public void Reflect_SelfTargetAndZeroDamage_DoNothing()
    {
        var game = new PrimitiveScenario();
        game.Cast("reflect_damage", new { damage = 10 }, target: "owner");
        game.Cast("reflect_damage", new { damage = 0 });
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Reflect_MessagesAndThornsFx()
    {
        var game = new PrimitiveScenario();
        game.Cast("reflect_damage", new { damage = 9, center_message = "Reflected {value}", attacker_message = "Thorns {value}" });
        Assert.Equal(9f, Assert.Single(game.Invocations("DealDamage"))[2]);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Thorns);
        var centers = game.Invocations("PrintCenter").Select(a => (string)a[1]!).ToList();
        Assert.Contains(centers, m => m.Contains("Reflected 9"));
        Assert.Contains(centers, m => m.Contains("Thorns 9"));
    }

    [Fact]
    public void Reflect_InsideDamagePre_IsDeferredToNextFrame()
    {
        var game = new PrimitiveScenario();
        ManualCtx(game, "reflect_damage",
            new { damage = 11, center_message = "Back {value}", attacker_message = "Hit {value}" },
            withDamageInfo: true);
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Victim, hit[0]);
        Assert.Equal(11f, hit[2]);
        Assert.Equal(2, game.Invocations("PrintCenter").Count());
    }

    [Fact]
    public void Reflect_DeferredAcrossRoundEnd_IsDropped()
    {
        var game = new PrimitiveScenario();
        ManualCtx(game, "reflect_damage", new { damage = 11 }, withDamageInfo: true);
        game.Engine.OnRoundEnd();
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Reflect_DeferredWhenAttackerDied_IsDropped()
    {
        var game = new PrimitiveScenario();
        ManualCtx(game, "reflect_damage", new { damage = 11 }, withDamageInfo: true);
        game.Dead = true;
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        Assert.Empty(game.Invocations("DealDamage"));
    }

    // --- vampiric ---

    [Fact]
    public void Vampiric_WeaponOnlyIgnoresSkillDamage()
    {
        var game = new PrimitiveScenario();
        ManualCtx(game, "vampiric", new { percent = 0.5, weapon_only = true }, skillDamage: true);
        Assert.Empty(game.Invocations("SetHealth"));
    }

    [Fact]
    public void Vampiric_AtCap_ReportsCapAndDoesNotHeal()
    {
        var game = new PrimitiveScenario { Health = 260 };
        game.Cast("vampiric", new { percent = 0.5, cap_message = "Full at {value}" });
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Contains("Full at 260", (string)Assert.Single(game.Invocations("PrintCenter"))[1]!);
    }

    [Fact]
    public void Vampiric_DamageCapLimitsPercentHeal()
    {
        var game = new PrimitiveScenario();
        game.Cast("vampiric", new { percent = 1.0, damage_cap = 10, center_message = "+{value}" });
        Assert.Equal(70, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Contains("+10", (string)Assert.Single(game.Invocations("PrintCenter"))[1]!);
        Assert.Equal(10, Assert.Single(game.Invocations("ShowHealing"))[1]);
    }

    [Fact]
    public void Vampiric_RolledAndFlatAmounts()
    {
        var game = new PrimitiveScenario();
        game.Cast("vampiric", new { min_heal = 8, max_heal = 8 });
        Assert.Equal(68, Assert.Single(game.Invocations("SetHealth"))[1]);
        game.Cast("vampiric", new { amount = 5 });
        Assert.Equal(65, game.Invocations("SetHealth").Last()[1]);
        game.Cast("vampiric", new { amount = 0 });
        Assert.Equal(2, game.Invocations("SetHealth").Count());
    }

    [Fact]
    public void Vampiric_ZeroDamageDealt_HealsNothing()
    {
        var game = new PrimitiveScenario();
        game.Cast("vampiric", new { percent = 0.5 }, damageDealt: 0);
        Assert.Empty(game.Invocations("SetHealth"));
    }

    // --- aoe_damage ---

    [Theory]
    [InlineData("origin")]
    [InlineData("radius")]
    [InlineData("spectator")]
    [InlineData("empty")]
    public void AoE_NoValidCast_RefundsUltimate(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { damage = 10 };
        switch (reason)
        {
            case "origin": game.OriginMissing = true; break;
            case "radius": parameters = new { damage = 10, radius = 0 }; break;
            case "spectator": game.OwnerTeam = CounterStrikeSharp.API.Modules.Utils.CsTeam.Spectator; break;
            case "empty": game.NoEnemies = true; break;
        }
        var ctx = game.Cast("aoe_damage", parameters, trigger: SkillTrigger.PlayerUltimate);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("DealDamage"));
        if (reason == "empty")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("No enemies within range"));
    }

    [Fact]
    public void AoE_PassiveTriggerWithoutRefundParam_KeepsActivation()
    {
        var game = new PrimitiveScenario { NoEnemies = true };
        var ctx = game.Cast("aoe_damage", new { damage = 10 }, trigger: SkillTrigger.PlayerSpawn);
        Assert.True(ctx.Activated);
        Assert.Empty(game.Invocations("PrintChat"));
    }

    [Fact]
    public void AoE_CenteredOnVictim_SkipsPrimaryVictim()
    {
        var game = new PrimitiveScenario();
        game.Cast("aoe_damage", new { damage = 10, center = "victim" });
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Second, hit[0]);
    }

    [Fact]
    public void AoE_NearestFirstUpToMaxTargets_WithBeamsSoundAndMessages()
    {
        var game = new PrimitiveScenario();
        game.Cast("aoe_damage", new
        {
            damage = 10, max_targets = 1, draw_beams = true, sound = "Boom",
            target_message = "Hit {value}", center_message = "Struck {count} for {damage}"
        });
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Victim, hit[0]); // 100 units away vs Second at 150
        Assert.Single(game.Invocations("DrawBeamPoints"));
        Assert.Single(game.Invocations("DrawBeamRing"));
        Assert.Single(game.Invocations("DrawShockwave"));
        Assert.Single(game.Invocations("SpawnParticle"));
        Assert.Equal(2, game.Invocations("PlaySound").Count()); // target + caster
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Struck 1 for 10"));
    }

    [Fact]
    public void AoE_AllImmune_RefundsAndReports()
    {
        var game = new PrimitiveScenario { Immune = true };
        var ctx = game.Cast("aoe_damage", new { damage = 10 }, trigger: SkillTrigger.PlayerUltimate);
        Assert.False(ctx.Activated);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("immune to ultimates"));
    }

    [Fact]
    public void AoE_UltimateDefaultMessageAndBurstFx()
    {
        var game = new PrimitiveScenario();
        game.Cast("aoe_damage", new { damage = 10, draw_rings = false },
            trigger: SkillTrigger.PlayerUltimate, skillKey: "fan_of_knives");
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Knives);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("struck 2 enemy(s)"));
        Assert.Empty(game.Invocations("DrawShockwave"));
    }

    [Fact]
    public void AoE_ZeroDamageHitsNobody()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("aoe_damage", new { damage = 0 }, trigger: SkillTrigger.PlayerUltimate);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("DealDamage"));
    }

    // --- burn_dot ---

    [Fact]
    public void BurnDot_PreventStackGuard_BlocksSecondAndClearsOnExpiry()
    {
        var game = new PrimitiveScenario();
        var parameters = new { duration = 2, interval = 1, damage_per_tick = 3, prevent_stack_key = "burning" };
        game.Cast("burn_dot", parameters);
        var second = game.Cast("burn_dot", parameters);
        Assert.False(second.Activated);
        Assert.Single(game.Invocations("SchedulePlayerTimer"), a => Equals(a[4], "dot_burn_dot"));
        game.TimerFor("guard_burning")();
        Assert.Equal(false, game.Data[(2, "burning")]);
        game.Cast("burn_dot", parameters);
        Assert.Equal(2, game.Invocations("SchedulePlayerTimer").Count(a => Equals(a[4], "dot_burn_dot")));
    }

    [Fact]
    public void BurnDot_ZeroDurationAndImmunityBypass()
    {
        var game = new PrimitiveScenario { BurnImmune = true };
        Assert.False(game.Cast("burn_dot", new { duration = 0, ignore_burn_immunity = true }).Activated);
        var ctx = game.Cast("burn_dot",
            new { duration = 1, interval = 1, damage_per_tick = 4, ignore_burn_immunity = true, damage_type = "poison",
                  attacker_message = "Burning {value}s", victim_message = "Poisoned {value}s" });
        Assert.True(ctx.Activated);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Poison);
        Assert.Equal(2, game.Invocations("PrintChat").Count());
        game.TimerFor("dot_burn_dot")();
        Assert.Equal(4f, Assert.Single(game.Invocations("DealDamage"))[2]);
    }

    [Fact]
    public void BurnDot_TickAfterVictimDeath_CancelsWithoutDamage()
    {
        var game = new PrimitiveScenario();
        game.Cast("burn_dot", new { duration = 3, interval = 1, damage_per_tick = 4 });
        var tick = game.TimerFor("dot_burn_dot");
        game.Dead = true;
        tick();
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"), a => Equals(a[1], "dot_burn_dot"));
    }

    [Fact]
    public void BurnDot_TickAfterRoundEnd_CancelsWithoutDamage()
    {
        var game = new PrimitiveScenario();
        game.Cast("burn_dot", new { duration = 3, interval = 1, damage_per_tick = 4 });
        var tick = game.TimerFor("dot_burn_dot");
        game.Engine.OnRoundEnd();
        tick();
        Assert.Empty(game.Invocations("DealDamage"));
    }

    // --- steal_cash / cash_to_health ---

    [Theory]
    [InlineData(0, 500)]
    [InlineData(100, 0)]
    public void StealCash_NothingToSteal(int amount, int money)
    {
        var game = new PrimitiveScenario { Money = money };
        game.Cast("steal_cash", new { amount });
        Assert.Empty(game.Invocations("SetCash"));
    }

    [Fact]
    public void StealCash_ClampsToVictimBalanceAndMessagesBoth()
    {
        var game = new PrimitiveScenario { Money = 30 };
        game.Cast("steal_cash", new { amount = 100, attacker_message = "+${value}", victim_message = "-${value}" });
        var writes = game.Invocations("SetCash").ToList();
        Assert.Equal(-30, writes[0][1]);
        Assert.Equal(30, writes[1][1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("+$30"));
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("-$30"));
    }

    [Theory]
    [InlineData("dead")]
    [InlineData("zero")]
    [InlineData("threshold")]
    [InlineData("broke")]
    [InlineData("full")]
    public void CashToHealth_RefusalsRefundActivation(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { amount = 20, cost = 100 };
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "zero": parameters = new { amount = 0, cost = 100 }; break;
            case "threshold": game.Health = 200; break;
            case "broke": game.Money = 50; parameters = new { amount = 20, cost = 100, broke_message = "Need cash" }; break;
            case "full": game.Health = 100; parameters = new { amount = 20, cost = 100, cap_at_max_health = true }; break;
        }
        var ctx = game.Cast("cash_to_health", parameters);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Empty(game.Invocations("SetCash"));
    }

    [Fact]
    public void CashToHealth_CappedHealChargesAndMessages()
    {
        var game = new PrimitiveScenario { Health = 90, Money = 300 };
        game.Cast("cash_to_health",
            new { amount = 50, cost = 120, cap_at_max_health = true, heal_message = "Healed {amount}" },
            skillKey: "midnight_snack");
        Assert.Equal(-120, Assert.Single(game.Invocations("SetCash"))[1]);
        Assert.Equal(100, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Equal(10, Assert.Single(game.Invocations("ShowHealing"))[1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Healed 10"));
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Snack);
    }

    [Fact]
    public void CashToHealth_FreeHealUsesDefaultCenterMessage()
    {
        var game = new PrimitiveScenario();
        game.Cast("cash_to_health", new { amount = 15, cost = 0 });
        Assert.Empty(game.Invocations("SetCash"));
        Assert.Equal(75, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("healed you for +15 HP"));
    }

    // --- random_enemy_drain ---

    [Theory]
    [InlineData("dead")]
    [InlineData("spectator")]
    [InlineData("empty")]
    public void Drain_NoTarget_Refunds(string reason)
    {
        var game = new PrimitiveScenario();
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "empty": game.NoEnemies = true; break;
        }
        Assert.False(game.Cast("random_enemy_drain").Activated);
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Drain_ImmuneTarget_KeepsCooldownAndReports()
    {
        var game = new PrimitiveScenario { Immune = true };
        var ctx = game.Cast("random_enemy_drain");
        Assert.True(ctx.Activated); // anti-spam: cooldown still applies
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("immune to ultimates"));
    }

    [Fact]
    public void Drain_BlockedDamage_GrantsNoHealOrArmor()
    {
        var game = new PrimitiveScenario { Blocked = true };
        game.Cast("random_enemy_drain");
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Empty(game.Invocations("SetArmor"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("was blocked"));
    }

    [Fact]
    public void Drain_HealAndArmorCapsAreReported()
    {
        var game = new PrimitiveScenario();
        game.Cast("random_enemy_drain", new { damage = 20, heal = 500, health_cap = 225, armor = 50, armor_cap = 30 });
        Assert.Equal(225, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Equal(30, Assert.Single(game.Invocations("SetArmor"))[1]);
        var chats = game.Invocations("PrintChat").Select(a => (string)a[1]!).ToList();
        Assert.Contains(chats, m => m.Contains("health cap (225 HP)"));
        Assert.Contains(chats, m => m.Contains("armor cap (30)"));
    }

    [Fact]
    public void Drain_NormalHit_ReportsDrainedAmounts()
    {
        var game = new PrimitiveScenario();
        game.Cast("random_enemy_drain", new { damage = 20, heal = 10, armor = 5 });
        Assert.Equal(70, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Equal(30, Assert.Single(game.Invocations("SetArmor"))[1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("drained +10 HP"));
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Locust);
    }

    // --- cheat_death ---

    [Theory]
    [InlineData("not-lethal")]
    [InlineData("weak-hit")]
    [InlineData("spent")]
    [InlineData("chance")]
    public void CheatDeath_Refusals(string reason)
    {
        var game = new PrimitiveScenario { Health = 60 };
        object parameters = new { survive_hp = 10 };
        bool lethal = true;
        int damage = 100;
        switch (reason)
        {
            case "not-lethal": lethal = false; break;
            case "weak-hit": damage = 30; break;
            case "spent": game.RoundProcCountValue = 1; break;
            case "chance": parameters = new { survive_hp = 10, chance = 0 }; break;
        }
        var ctx = game.Cast("cheat_death", parameters, lethal: lethal, damageDealt: damage);
        Assert.False(ctx.Activated);
        Assert.False(ctx.CancelDamage);
        Assert.Empty(game.Invocations("SetHealth"));
    }

    [Fact]
    public void CheatDeath_AlreadyCancelledDamage_DoesNotProc()
    {
        var game = new PrimitiveScenario();
        var action = new SkillActionConfig { Type = "cheat_death" };
        var ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, SkillLevel = 1, DamageDealt = 500, IsLethalSavePhase = true,
            CancelDamage = true
        };
        game.Engine.GetPrimitive("cheat_death").Execute(ctx, action);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("IncrementRoundProcCount"));
    }

    [Fact]
    public void CheatDeath_LethalSave_GrantsGodModeAndCountsProc()
    {
        var game = new PrimitiveScenario { Health = 40 };
        var ctx = game.Cast("cheat_death", new { survive_hp = 25, invuln_duration = 2 },
            lethal: true, damageDealt: 100);
        Assert.True(ctx.Activated);
        Assert.True(ctx.CancelDamage);
        Assert.Equal(25, Assert.Single(game.Invocations("SetHealth"))[1]);
        var god = Assert.Single(game.Invocations("SetGodMode"));
        Assert.Equal(true, god[1]);
        Assert.Equal(2f, god[2]);
        Assert.Single(game.Invocations("IncrementRoundProcCount"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("saved you with 25 HP"));
    }

    [Fact]
    public void CheatDeath_SurviveHpClampedToMaxHealthAndEmptyMessage()
    {
        var game = new PrimitiveScenario { Health = 40 };
        game.Cast("cheat_death", new { survive_hp = 9999, invuln_duration = 0, message = "" },
            lethal: true, damageDealt: 100);
        Assert.Equal(100, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Empty(game.Invocations("SetGodMode"));
        Assert.Empty(game.Invocations("PrintCenter"));
    }

    // --- splash_damage ---

    [Theory]
    [InlineData("skill")]
    [InlineData("zero-percent")]
    [InlineData("spectator")]
    [InlineData("no-origin")]
    public void Splash_Guards(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { percent = 50 };
        switch (reason)
        {
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "no-origin": game.OriginMissing = true; break;
            case "zero-percent": parameters = new { percent = 0 }; break;
        }
        if (reason == "skill")
            ManualCtx(game, "splash_damage", parameters, skillDamage: true);
        else
            game.Cast("splash_damage", parameters);
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Splash_FalloffScalesByDistanceAndSkipsPrimaryVictim()
    {
        var game = new PrimitiveScenario();
        // 40 dealt * 50% = 20 base; Second is 50 from Victim, radius 200 -> factor 0.75.
        game.Cast("splash_damage", new { percent = 50, radius = 200, falloff = true, ring_color = new[] { 1, 2, 3 } });
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Second, hit[0]);
        Assert.Equal(15f, hit[2]);
        Assert.Single(game.Invocations("DrawShockwave"));
    }

    [Fact]
    public void Splash_MinAndMaxDamageClamp()
    {
        var game = new PrimitiveScenario();
        game.Cast("splash_damage", new { percent = 100, max_damage = 12 });
        Assert.Equal(12f, Assert.Single(game.Invocations("DealDamage"))[2]);
        var game2 = new PrimitiveScenario();
        game2.Cast("splash_damage", new { percent = 1, min_damage = 9 }, damageDealt: 40);
        Assert.Equal(9f, Assert.Single(game2.Invocations("DealDamage"))[2]);
    }

    // --- aim_explosion ---

    [Theory]
    [InlineData("spectator")]
    [InlineData("empty")]
    [InlineData("immune")]
    [InlineData("los")]
    [InlineData("range")]
    public void AimExplosion_NoLock_RefundsWithReason(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { damage = 60 };
        switch (reason)
        {
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "empty": game.NoEnemies = true; break;
            case "immune": game.Immune = true; break;
            case "los": game.Blocked = true; break;
            case "range": parameters = new { damage = 60, max_distance = 50 }; break;
        }
        var ctx = game.Cast("aim_explosion", parameters);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("DealDamage"));
        if (reason == "immune")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("Target is immune"));
        if (reason is "empty" or "los" or "range")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("No enemy in your crosshair"));
    }

    [Fact]
    public void AimExplosion_LocksNearestInConeAndFallsOff()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("aim_explosion",
            new { damage = 60, min_damage = 10, radius = 220, sound = "Boom", message = "Blast {damage} on {victim} x{count}" });
        Assert.True(ctx.Activated);
        var hits = game.Invocations("DealDamage").ToList();
        Assert.Equal(2, hits.Count);
        // Victim at blast center takes full 60; Second 50 away: floor(60*(1-50/220)) = 46.
        Assert.Equal(60f, hits.Single(a => ReferenceEquals(a[0], game.Victim))[2]);
        Assert.Equal(46f, hits.Single(a => ReferenceEquals(a[0], game.Second))[2]);
        Assert.Equal(2, game.Invocations("SpawnParticle").Count());
        Assert.Single(game.Invocations("EmitSound"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Blast 60 on Player2 x2"));
    }

    [Fact]
    public void AimExplosion_PyroDetonationUsesSolarFxInsteadOfDefaultSound()
    {
        var game = new PrimitiveScenario();
        game.Cast("aim_explosion", new { damage = 60 }, skillKey: "pyro_detonation");
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Solar);
        Assert.Empty(game.Invocations("EmitSound"));
    }

    // --- chain_lightning ---

    [Fact]
    public void Chain_FromVictim_JumpsWithDecayAndReports()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("chain_lightning",
            new { damage = 40, damage_decay = 0.5, sound = "Zap", color = "300,-5,10,999",
                  message = "Chained {count} for {damage} via {victim}" });
        Assert.True(ctx.Activated);
        var hits = game.Invocations("DealDamage").ToList();
        Assert.Equal(2, hits.Count);
        Assert.Equal(40f, hits[0][2]);
        Assert.Equal(20f, hits[1][2]);
        Assert.Equal(2, game.Invocations("DrawJaggedLightning").Count());
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Chained 2 for 60 via Player2"));
    }

    [Fact]
    public void Chain_NoVictim_AcquiresCrosshairTarget()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("chain_lightning", new { damage = 30, max_jumps = 1 },
            trigger: SkillTrigger.PlayerUltimate, noVictim: true);
        Assert.True(ctx.Activated);
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Second, hit[0]); // best aim dot wins over the nearer Victim
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("struck 1 enemy(s) for 30 damage"));
    }

    [Theory]
    [InlineData("zero")]
    [InlineData("immune-victim")]
    [InlineData("teammate-victim")]
    [InlineData("empty")]
    [InlineData("immune-all")]
    [InlineData("blocked")]
    public void Chain_Refusals(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { damage = 30 };
        bool noVictim = false;
        switch (reason)
        {
            case "zero": parameters = new { damage = 0 }; break;
            case "immune-victim": game.Immune = true; break;
            case "teammate-victim": game.AllTeammates = true; break;
            case "empty": game.NoEnemies = true; noVictim = true; break;
            case "immune-all": game.Immune = true; noVictim = true; break;
            case "blocked": game.Blocked = true; break;
        }
        var ctx = game.Cast("chain_lightning", parameters,
            trigger: SkillTrigger.PlayerUltimate, noVictim: noVictim);
        Assert.False(ctx.Activated);
        if (reason != "blocked")
            Assert.Empty(game.Invocations("DealDamage"));
        if (reason == "empty")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("No enemies within range"));
        if (reason == "immune-all")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("immune to ultimates"));
    }

    [Fact]
    public void Chain_ParseColorParam_ClampsAndFallsBack()
    {
        var action = new SkillActionConfig { Type = "chain_lightning" };
        action.Params["color"] = JsonDocument.Parse("\"300,-5,10,999\"").RootElement;
        Assert.Equal(Color.FromArgb(255, 255, 0, 10),
            ChainLightningPrimitive.ParseColorParam(action, "color", Color.Red));
        action.Params["color"] = JsonDocument.Parse("\"not,a,color\"").RootElement;
        Assert.Equal(Color.Red, ChainLightningPrimitive.ParseColorParam(action, "color", Color.Red));
        Assert.Equal(25f, ChainLightningPrimitive.DistSq(new Vector(0, 0, 0), new Vector(3, 4, 0)));
    }

    // --- soul_harvest ---

    [Theory]
    [InlineData("empty")]
    [InlineData("immune")]
    [InlineData("spectator")]
    [InlineData("blocked")]
    [InlineData("dead")]
    public void SoulHarvest_Refusals(string reason)
    {
        var game = new PrimitiveScenario();
        switch (reason)
        {
            case "empty": game.NoEnemies = true; break;
            case "immune": game.Immune = true; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "blocked": game.Blocked = true; break;
            case "dead": game.Dead = true; break;
        }
        var ctx = game.Cast("soul_harvest", new { damage = 15 });
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("AddTemporaryHealth"));
        if (reason == "immune")
            Assert.Contains(game.Invocations("PrintChat"),
                a => ((string)a[1]!).Contains("immune to Soul Harvest"));
    }

    [Fact]
    public void SoulHarvest_StacksNearestAndGrantsBuffs()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("soul_harvest", new
        {
            damage = 15, max_stacks = 1, hp_per_stack = 20,
            damage_bonus_per_stack = 0.1, speed_bonus_per_stack = 0.05, duration = 6
        });
        Assert.True(ctx.Activated);
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Victim, hit[0]);
        Assert.Equal(20, Assert.Single(game.Invocations("AddTemporaryHealth"))[1]);
        Assert.Equal(1.1f, (float)Assert.Single(game.Invocations("SetTimedDamageMultiplier"))[1]!, 3);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Soul Harvest: 1 soul(s)"));
    }

    [Fact]
    public void SoulHarvest_ZeroDamageStillStacksWithCustomMessage()
    {
        var game = new PrimitiveScenario();
        game.Cast("soul_harvest", new
        {
            damage = 0, hp_per_stack = 0, damage_bonus_per_stack = 0, speed_bonus_per_stack = 0,
            message = "Harvested {count} souls"
        });
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Empty(game.Invocations("AddTemporaryHealth"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Harvested 2 souls"));
    }
}
