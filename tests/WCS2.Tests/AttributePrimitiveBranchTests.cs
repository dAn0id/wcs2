using System.Drawing;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Branch coverage for AttributePrimitives (modes, clamps, guards, aura effects,
// archon lifecycle) and the pure SkillHelpers decisions behind them.
public sealed class AttributePrimitiveBranchTests
{
    // --- health / armor ---

    [Theory]
    [InlineData("set", 30, 0, 30)]
    [InlineData("set", 500, 120, 120)]
    [InlineData("set", -10, 0, 1)]
    [InlineData("add", -100, 0, 1)]
    [InlineData("add", 100, 85, 85)]
    public void Health_ModesCapsAndFloor(string mode, int amount, int maxCap, int expected)
    {
        var game = new PrimitiveScenario();
        game.Cast("health", new { amount, mode, max_cap = maxCap, message = "HP {value}" });
        Assert.Equal(expected, Assert.Single(game.Invocations("SetHealth"))[1]);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains($"HP {Math.Abs(amount)}"));
    }

    [Fact]
    public void Health_AtCapOrMissingAmount_DoesNothing()
    {
        var game = new PrimitiveScenario { Health = 90 };
        game.Cast("health", new { amount = 10, max_cap = 85 });
        game.Cast("health", new { });
        game.Cast("health", new { amount = 0 }); // explicit zero: delta 0, no write
        Assert.Empty(game.Invocations("SetHealth"));
    }

    [Theory]
    [InlineData(25, 50, "add", 0, 75)]
    [InlineData(25, 50, "add", 60, 60)]
    [InlineData(80, 50, "add", 60, 80)] // never downgrade existing armor via cap
    [InlineData(25, 40, "set", 30, 30)]
    [InlineData(25, -100, "add", 0, 0)]
    [InlineData(25, 999, "set", 0, 250)]
    public void Armor_ResolveArmorRules(int current, int amount, string mode, int cap, int expected)
        => Assert.Equal(expected, ArmorPrimitive.ResolveArmor(current, amount, mode, cap));

    [Fact]
    public void Armor_ExecuteWithHelmetAndMessage_MissingAmountSkips()
    {
        var game = new PrimitiveScenario();
        game.Cast("armor", new { });
        Assert.Empty(game.Invocations("SetArmor"));
        game.Cast("armor", new { amount = 25, helmet = true, message = "Armor {value} (+{amount})" });
        var call = Assert.Single(game.Invocations("SetArmor"));
        Assert.Equal(50, call[1]);
        Assert.Equal(true, call[3]);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Armor 50 (+25)"));
    }

    // --- speed / gravity / longjump / invisibility ---

    [Fact]
    public void Speed_ModesRouteToSetAddOrMultiplier()
    {
        var game = new PrimitiveScenario();
        game.Cast("speed", new { value = 1.2, mode = "set", message = "Speed {pct}%" });
        game.Cast("speed", new { value = 0.1, mode = "add" });
        game.Cast("speed", new { value = 0.5, mode = "multiply", source = "slow_src" });
        var sets = game.Invocations("SetSpeed").ToList();
        Assert.Equal(2, sets.Count);
        Assert.Equal(false, sets[0][2]);
        Assert.Equal(true, sets[1][2]);
        var mult = Assert.Single(game.Invocations("SetSpeedMultiplier"));
        Assert.Equal("slow_src", mult[1]);
        Assert.Equal(0.5f, mult[2]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Speed 20%"));
    }

    [Fact]
    public void Speed_PreventStackGuard_BlocksReapplyUntilExpiry()
    {
        var game = new PrimitiveScenario();
        var parameters = new { value = 0.6, duration = 3, prevent_stack_key = "slowed" };
        game.Cast("speed", parameters, target: "victim");
        var second = game.Cast("speed", parameters, target: "victim");
        Assert.False(second.Activated);
        Assert.Single(game.Invocations("SetSpeed"));
        // Debuff guard is registered for cleanse.
        Assert.True(game.Data.ContainsKey((2, "wcs2.cleanse_guards")));
        game.TimerFor("guard_slowed")();
        Assert.Equal(false, game.Data[(2, "slowed")]);
        game.Cast("speed", parameters, target: "victim");
        Assert.Equal(2, game.Invocations("SetSpeed").Count());
    }

    [Fact]
    public void Speed_TargetedDebuff_MessagesOwnerCenterAndVictim()
    {
        var game = new PrimitiveScenario();
        game.Cast("speed", new { value = 0.7, message = "Slowed {pct}%", victim_message = "You are slowed" },
            target: "victim");
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ReferenceEquals(a[0], game.Owner) && ((string)a[1]!).Contains("Slowed -30%"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ReferenceEquals(a[0], game.Victim) && ((string)a[1]!).Contains("You are slowed"));
    }

    [Fact]
    public void Speed_TemporalHaste_FollowsWithHasteFx()
    {
        var game = new PrimitiveScenario();
        game.Cast("speed", new { value = 1.4, duration = 5 }, skillKey: "temporal_haste");
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Haste);
        Assert.Contains(game.Invocations("SchedulePlayerTimer"), a => Equals(a[4], "visual_Haste"));
    }

    [Theory]
    [InlineData("set", 3.0, "SetGravity", 2.0f)]
    [InlineData("subtract", 0.3, "SetGravity", 0.7f)]
    [InlineData("multiply", 0.5, "SetGravityMultiplier", 0.5f)]
    public void Gravity_ModesAndClamp(string mode, double value, string method, float expected)
    {
        var game = new PrimitiveScenario();
        game.Cast("gravity", new { value, mode, message = "Grav {pct}%" });
        var call = Assert.Single(game.Invocations(method));
        Assert.Equal(expected, (float)call[mode == "multiply" ? 2 : 1]!, 3);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Grav"));
    }

    [Fact]
    public void Longjump_SetModeIsNotAdditive()
    {
        var game = new PrimitiveScenario();
        game.Cast("longjump", new { multiplier = 1.5, mode = "set", message = "Jump {value}%" });
        var call = Assert.Single(game.Invocations("SetLongjump"));
        Assert.Equal(1.5f, call[1]);
        Assert.Equal(false, call[2]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Jump 150%"));
    }

    [Fact]
    public void Invisibility_AlphaDirectAndDefaults()
    {
        var game = new PrimitiveScenario();
        game.Cast("invisibility", new { alpha = 999, r = -5, g = 300, message = "Invis {value}%" });
        var call = Assert.Single(game.Invocations("SetInvisibility"));
        Assert.Equal(255, call[1]);
        Assert.Equal(0, call[2]);
        Assert.Equal(255, call[3]);
        var game2 = new PrimitiveScenario();
        game2.Cast("invisibility", new { });
        Assert.Equal(255, Assert.Single(game2.Invocations("SetInvisibility"))[1]);
    }

    [Fact]
    public void DeadTarget_StatPrimitivesDoNothing()
    {
        var game = new PrimitiveScenario { Dead = true };
        foreach (var type in new[] { "health", "armor", "speed", "gravity", "longjump", "invisibility",
                                     "evasion", "damage_absorb", "ultimate_immunity", "regen", "aura" })
            game.Cast(type, new { amount = 10, value = 1.2, chance = 50 });
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Empty(game.Invocations("SetSpeed"));
        Assert.Empty(game.Invocations("SchedulePlayerTimer"));
    }

    // --- evasion ---

    [Fact]
    public void Evasion_PassiveAddStacksUpToCap()
    {
        var game = new PrimitiveScenario { PassiveEvasion = 70 };
        game.Cast("evasion", new { mode = "add", chance = 30, message = "Dodge {chance}%" });
        Assert.Equal(85f, Assert.Single(game.Invocations("SetBaseEvasionChance"))[1]);
        Assert.Equal(85f, Assert.Single(game.Invocations("SetVictimEvasionChance"))[1]);
        Assert.Empty(game.Invocations("ResetVictimEvasionCount"));
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Dodge 85%"));
    }

    [Fact]
    public void Evasion_PassiveSetResetsCountAndKeepsVoodooChance()
    {
        var game = new PrimitiveScenario { Voodoo = true, Evasion = 60 };
        game.Session.SteamId = 101;
        game.Cast("evasion", new { chance = 20 });
        Assert.Equal(20f, Assert.Single(game.Invocations("SetBaseEvasionChance"))[1]);
        Assert.Equal(60f, Assert.Single(game.Invocations("SetVictimEvasionChance"))[1]);
        Assert.Single(game.Invocations("ResetVictimEvasionCount"));
    }

    [Fact]
    public void Evasion_TimedWarnAndExpiryRestoreBase()
    {
        var game = new PrimitiveScenario { PassiveEvasion = 15, Voodoo = true };
        game.Cast("evasion", new
        {
            chance = 75, duration = 6, warn_before_end = 2,
            message = "Voodoo {duration}s", center_message = "Untouchable",
            fading_message = "Fading!", ended_message = "Evaded {count}"
        });
        Assert.Equal(75f, Assert.Single(game.Invocations("SetVictimEvasionChance"))[1]);
        Assert.Single(game.Invocations("DrawBeamRing"));
        game.TimerFor("evasion_warn")();
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Fading!"));
        game.TimerFor("evasion_end")();
        Assert.Equal(15f, game.Invocations("SetVictimEvasionChance").Last()[1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Evaded 0"));
    }

    [Fact]
    public void Evasion_TimedExpiryAfterRoundEnd_DoesNotRestore()
    {
        var game = new PrimitiveScenario();
        game.Cast("evasion", new { chance = 75, duration = 6, ended_message = "Done" });
        var end = game.TimerFor("evasion_end");
        game.Engine.OnRoundEnd();
        end();
        Assert.Single(game.Invocations("SetVictimEvasionChance")); // only the activation write
    }

    // --- resistance / absorb / immunities ---

    [Fact]
    public void DamageResistance_GrantsAccumulateAndReduceByType()
    {
        var game = new PrimitiveScenario();
        game.Cast("damage_resistance", new { resistance = 0.3, damage_type = "fire" });
        game.Cast("damage_resistance", new { resistance = 0.5, damage_type = "fire", duration = 5 });
        game.Cast("damage_resistance", new { resistance = 0.2, damage_type = "ice" });
        var grants = Assert.IsType<DamageResistances>(game.Data[(1, DamageResistances.StateKey)]);
        Assert.Equal(50f, grants.Reduce("fire", 100f, game.Now));
        Assert.Equal(80f, grants.Reduce("ice", 100f, game.Now));
        Assert.Equal(100f, grants.Reduce("physical", 100f, game.Now));
        // Timed stronger grant expires back to the permanent weaker one.
        Assert.Equal(70f, grants.Reduce("fire", 100f, game.Now + 6));
        // Only the first cast created the state object.
        Assert.Single(game.Invocations("SetCustomData"),
            a => Equals(a[1], DamageResistances.StateKey));
    }

    [Fact]
    public void DamageResistance_InvalidGrantsAreIgnored()
    {
        var grants = new DamageResistances();
        grants.Add("fire", 0f, 0f, 10f);
        grants.Add("fire", float.NaN, 0f, 10f);
        grants.Add("", 0.5f, 0f, 10f);
        grants.Add("fire", 2f, 0f, 10f); // clamped to full immunity
        Assert.Equal(0f, grants.Reduce("fire", 100f, 10f));
    }

    [Fact]
    public void DamageAbsorb_WeakerSourceDoesNotDowngrade_MirrorMergesByMax()
    {
        var game = new PrimitiveScenario { Absorb = 0.5f, Mirror = [null, 3, 6, "Old", true, "fire"] };
        game.Cast("damage_absorb", new { absorb = 0.3, mirror_min = 2, mirror_max = 4, message = "Absorb {value}%" });
        Assert.Empty(game.Invocations("SetVictimDamageAbsorb"));
        var mirror = Assert.Single(game.Invocations("SetVictimMirror"));
        Assert.Equal(3, mirror[1]);
        Assert.Equal(6, mirror[2]);
        Assert.Equal("Old", mirror[3]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Absorb 30%"));
    }

    [Fact]
    public void DamageAbsorb_StrongerSourceWinsWithItsLabel()
    {
        var game = new PrimitiveScenario { Absorb = 0.1f, Mirror = [null, 1, 2, "Old", false, "physical"] };
        game.Cast("damage_absorb", new { absorb = 0.4, mirror_min = 5, mirror_max = 9, reflect_label = "New" });
        Assert.Equal(0.4f, Assert.Single(game.Invocations("SetVictimDamageAbsorb"))[1]);
        var mirror = Assert.Single(game.Invocations("SetVictimMirror"));
        Assert.Equal((5, 9, "New"), ((int)mirror[1]!, (int)mirror[2]!, (string)mirror[3]!));
    }

    [Theory]
    [InlineData("ultimate_immunity", "SetUltimateImmune")]
    [InlineData("burn_immunity", "SetBurnImmune")]
    [InlineData("freeze_immunity", "SetFreezeImmune")]
    [InlineData("silent_footsteps", "SetSilentFootsteps")]
    [InlineData("fall_dmg_immunity", "SetFallDamageImmune")]
    public void ImmunityPrimitives_SetFlagAndMessage(string type, string method)
    {
        var game = new PrimitiveScenario();
        game.Cast(type, new { message = "Granted" });
        Assert.Equal(true, Assert.Single(game.Invocations(method))[1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Granted"));
    }

    // --- regen / cooldown / levels / utility buffs ---

    [Fact]
    public void Regen_RadiusHealsAlliesInRangeWithShockwave()
    {
        var game = new PrimitiveScenario();
        game.Cast("regen", new { amount = 5, interval = 1, radius = 300 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        var heals = game.Invocations("HealPlayer").ToList();
        Assert.Equal(2, heals.Count); // Second + Victim from the radius query
        Assert.All(heals, h => Assert.Equal(5, h[1]));
        Assert.Single(game.Invocations("DrawShockwave"));
    }

    [Fact]
    public void Regen_RadiusInFfaHealsSelfOnly()
    {
        var game = new PrimitiveScenario { FreeForAll = true };
        game.Cast("regen", new { amount = 5, interval = 1, radius = 300 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        var heal = Assert.Single(game.Invocations("HealPlayer"));
        Assert.Same(game.Owner, heal[0]);
    }

    [Fact]
    public void Regen_ConfiguredCapBelowHealth_HealsNobody()
    {
        var game = new PrimitiveScenario { Health = 90 };
        game.Cast("regen", new { amount = 5, interval = 1, radius = 300, max_cap = 50 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        Assert.Empty(game.Invocations("HealPlayer"));
        Assert.Empty(game.Invocations("DrawShockwave"));
    }

    [Fact]
    public void Regen_FieldDressingPlaysDressingFx()
    {
        var game = new PrimitiveScenario();
        game.Cast("regen", new { min_heal = 4, max_heal = 4, min_interval = 1, max_interval = 2 },
            skillKey: "field_dressing");
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Dressing);
        Assert.Equal(4, Assert.Single(game.Invocations("HealPlayer"))[1]);
    }

    [Fact]
    public void SetUltimateCooldown_ZeroOrNoUltimateDoesNothing()
    {
        var game = new PrimitiveScenario();
        game.Cast("set_ultimate_cooldown", new { seconds = 0 });
        game.Cast("set_ultimate_cooldown", new { seconds = 10 }); // race has no ultimate skill
        Assert.False(game.Session.IsOnCooldown("anything", out _));
    }

    [Fact]
    public void GiveLevels_BonusChanceAndZeroGrant()
    {
        var game = new PrimitiveScenario();
        game.Cast("give_levels", new { levels = 1, bonus_chance = 100, bonus_levels = 3, message = "+{value} levels" });
        Assert.Equal(3, Assert.Single(game.Invocations("GiveLevels"))[1]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("+3 levels"));
        game.Cast("give_levels", new { levels = 0 });
        Assert.Single(game.Invocations("GiveLevels"));
    }

    [Theory]
    [InlineData("player_scale", "SetScale")]
    [InlineData("infinite_ammo", "SetInfiniteAmmo")]
    [InlineData("attack_speed", "SetAttackSpeed")]
    [InlineData("no_recoil", "SetNoRecoil")]
    [InlineData("headshot_block", "AddHeadshotBlockCharges")]
    public void UtilityBuffs_MessageAndDeadRefusal(string type, string method)
    {
        var game = new PrimitiveScenario();
        game.Cast(type, new { message = "Buffed {value}", charges = 2 });
        Assert.Single(game.Invocations(method));
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("Buffed"));
        var dead = new PrimitiveScenario { Dead = true };
        Assert.False(dead.Cast(type, new { charges = 2 }).Activated);
        Assert.Empty(dead.Invocations(method));
    }

    [Fact]
    public void GiveXp_ReasonAndZeroAmount()
    {
        var game = new PrimitiveScenario();
        game.Cast("give_xp", new { amount = 75, reason = "quest", message = "+{amount} XP" });
        var call = Assert.Single(game.Invocations("GiveXp"));
        Assert.Equal(75, call[1]);
        Assert.Equal("quest", call[2]);
        Assert.Contains(game.Invocations("PrintChat"), a => ((string)a[1]!).Contains("+75 XP"));
        game.Cast("give_xp", new { amount = 0 });
        Assert.Single(game.Invocations("GiveXp"));
        var gone = new PrimitiveScenario { Disconnected = true };
        Assert.False(gone.Cast("give_xp", new { amount = 10 }).Activated);
    }

    [Fact]
    public void HeadshotBlock_ZeroChargesDoesNothing()
    {
        var game = new PrimitiveScenario();
        game.Cast("headshot_block", new { charges = 0 });
        Assert.Empty(game.Invocations("AddHeadshotBlockCharges"));
    }

    // --- aura ---

    private static Action AuraPulse(PrimitiveScenario game, string effect, string skillKey = "aura")
        => game.TimerFor($"aura_{skillKey}_{effect}");

    [Theory]
    [InlineData("burn", "DealDamage")]
    [InlineData("poison", "DealDamage")]
    [InlineData("freeze", "SetFreeze")]
    [InlineData("heal", "SetHealth")]
    [InlineData("slow", "SetSpeedMultiplier")]
    [InlineData("nonsense", "DealDamage")] // unknown effect falls back to burn
    public void Aura_EffectsApplyOnPulse(string effect, string method)
    {
        var game = new PrimitiveScenario();
        string resolved = effect == "nonsense" ? "burn" : effect;
        game.Cast("aura", new { effect, value = effect == "slow" ? 0.6 : 5, particle = "" },
            target: "enemy");
        AuraPulse(game, resolved)();
        Assert.NotEmpty(game.Invocations(method));
    }

    [Fact]
    public void Aura_BurnRespectsBurnImmunity_PoisonDoesNot()
    {
        var game = new PrimitiveScenario { BurnImmune = true };
        game.Cast("aura", new { effect = "burn", damage = 6, particle = "" }, target: "enemy");
        AuraPulse(game, "burn")();
        Assert.Empty(game.Invocations("DealDamage"));
        game.Cast("aura", new { effect = "poison", damage = 6, particle = "" }, target: "enemy");
        AuraPulse(game, "poison")();
        Assert.Equal(2, game.Invocations("DealDamage").Count());
    }

    [Fact]
    public void Aura_FreezeGuardClearsAfterFreezeDuration()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "freeze", freeze_duration = 2, particle = "" }, target: "enemy");
        AuraPulse(game, "freeze")();
        Assert.Equal(2, game.Invocations("SetFreeze").Count());
        Assert.Equal(true, game.Data[(2, SkillStateKeys.IsFrozen)]);
        // Second pulse while frozen does not re-freeze.
        AuraPulse(game, "freeze")();
        Assert.Equal(2, game.Invocations("SetFreeze").Count());
        foreach (var timer in game.Invocations("SchedulePlayerTimer")
                     .Where(a => Equals(a[4], "guard_is_frozen")).ToList())
            ((Action)timer[2]!)();
        Assert.Equal(false, game.Data[(2, SkillStateKeys.IsFrozen)]);
    }

    [Fact]
    public void Aura_HealTeamIncludesSelfAndOverheal()
    {
        var game = new PrimitiveScenario { Health = 98, AllTeammates = true };
        game.Cast("aura", new { effect = "heal", amount = 10, overheal = true, particle = "" },
            target: "team");
        AuraPulse(game, "heal")();
        var heals = game.Invocations("SetHealth").ToList();
        Assert.Equal(3, heals.Count); // self + both radius allies
        Assert.All(heals, h => Assert.Equal(108, h[1]));
    }

    [Fact]
    public void Aura_HealWithoutOverhealCapsAtMaxHealth()
    {
        var game = new PrimitiveScenario { Health = 98 };
        game.Cast("aura", new { effect = "heal", amount = 10, particle = "" }, target: "self");
        AuraPulse(game, "heal")();
        Assert.Equal(100, Assert.Single(game.Invocations("SetHealth"))[1]);
    }

    [Fact]
    public void Aura_SlowRestoresPlayersWhoLeave()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "slow", slow_factor = 0.6, particle = "" }, target: "enemy");
        var pulse = AuraPulse(game, "slow");
        pulse();
        Assert.Equal(2, game.Invocations("SetSpeedMultiplier").Count());
        game.NoEnemies = true;
        pulse();
        Assert.Equal(2, game.Invocations("ClearSpeedMultiplier").Count());
    }

    [Fact]
    public void Aura_SlowReactivationRestoresPreviouslySlowed()
    {
        var game = new PrimitiveScenario();
        var parameters = new { effect = "slow", slow_factor = 0.6, particle = "" };
        game.Cast("aura", parameters, target: "enemy");
        AuraPulse(game, "slow")();
        game.Cast("aura", parameters, target: "enemy");
        Assert.Equal(2, game.Invocations("ClearSpeedMultiplier").Count());
    }

    [Fact]
    public void Aura_ImmuneTargetsNotifiedOnceAcrossPulses()
    {
        var game = new PrimitiveScenario { Immune = true };
        game.Cast("aura", new { effect = "burn", value = 5, particle = "", respect_immunity = true },
            target: "enemy", trigger: SkillTrigger.PlayerUltimate);
        var pulse = AuraPulse(game, "burn");
        pulse();
        pulse();
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Equal(2, game.Invocations("PrintChat")
            .Count(a => ((string)a[1]!).Contains("Ultimate Immunity blocked")));
    }

    [Fact]
    public void Aura_ZeroChanceNeverApplies()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "burn", value = 5, chance = 0, particle = "" }, target: "enemy");
        AuraPulse(game, "burn")();
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void Aura_DurationExpiryStopsPulseAndParticleTimers()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "burn", value = 5, duration = 1, interval = 1, particle_interval = 1 },
            target: "enemy");
        var pulse = AuraPulse(game, "burn");
        var fx = game.TimerFor("aura_fx_aura_burn");
        pulse(); // elapsed 1 >= duration: applies once, then stops
        Assert.Equal(2, game.Invocations("DealDamage").Count());
        pulse();
        Assert.Equal(2, game.Invocations("DealDamage").Count());
        fx();
        fx();
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "aura_fx_aura_burn"));
    }

    [Fact]
    public void Aura_RaceChangeStopsPulse()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "burn", value = 5, particle = "" }, target: "enemy");
        var pulse = AuraPulse(game, "burn");
        game.Session.CurrentRaceKey = "other";
        pulse();
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "aura_aura_burn"));
    }

    // --- archon ---

    [Fact]
    public void Archon_AlreadyActiveRefuses()
    {
        var game = new PrimitiveScenario();
        game.Data[(1, SkillStateKeys.ArchonActive)] = true;
        var ctx = game.Cast("archon");
        Assert.False(ctx.Activated);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("already active"));
    }

    [Fact]
    public void Archon_PermanentBonusHpAndBlastSkipsImmune()
    {
        var game = new PrimitiveScenario { Immune = true };
        game.Cast("archon", new { bonus_hp = 40, temporary_bonus_hp = false, blast_damage = 25 });
        var hp = Assert.Single(game.Invocations("SetHealth"));
        Assert.Equal(40, hp[1]);
        Assert.Equal(true, hp[2]); // add mode
        Assert.Empty(game.Invocations("DealDamage")); // blast respects immunity
        game.TimerFor("archon_end")();
        Assert.Single(game.Invocations("SetHealth")); // permanent HP is not subtracted
        Assert.Equal(false, game.Data[(1, SkillStateKeys.ArchonActive)]);
    }

    [Fact]
    public void Archon_NeutralMultipliersSkipBuffWrites()
    {
        var game = new PrimitiveScenario();
        game.Cast("archon", new
        {
            scale = 1.0, speed_multiplier = 1.0, damage_multiplier = 1.0,
            damage_absorb = 0, attack_speed = 1.0, infinite_ammo_chance = 0,
            bonus_hp = 0, blast_damage = 0, message = "Archon {duration}s"
        });
        Assert.Empty(game.Invocations("SetScale"));
        Assert.Empty(game.Invocations("SetSpeedMultiplier"));
        Assert.Empty(game.Invocations("SetTimedDamageMultiplier"));
        Assert.Empty(game.Invocations("SetTimedDamageAbsorb"));
        Assert.Empty(game.Invocations("SetAttackSpeed"));
        Assert.Empty(game.Invocations("SetInfiniteAmmo"));
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Archon 6s"));
    }

    [Fact]
    public void Archon_IgnorePainPlaysFuryAndShake()
    {
        var game = new PrimitiveScenario();
        game.Cast("archon", new { duration = 4 }, skillKey: "ignore_pain");
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Fury);
        Assert.Single(game.Invocations("SendShake"));
        Assert.Empty(game.Invocations("EmitSound")); // family sound replaces default
        var fx = game.TimerFor("archon_fx");
        fx();
        Assert.True(game.Invocations("DrawBeamRing").Count() >= 1);
    }

    // --- SkillHelpers pure decisions ---

    [Theory]
    [InlineData(CsTeam.Terrorist, CsTeam.CounterTerrorist)]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.Terrorist)]
    [InlineData(CsTeam.Spectator, null)]
    [InlineData(CsTeam.None, null)]
    public void Helpers_EnemyTeam(CsTeam team, CsTeam? expected)
        => Assert.Equal(expected, SkillHelpers.GetEnemyTeam(team));

    [Theory]
    [InlineData(1, CsTeam.Terrorist, 2, CsTeam.CounterTerrorist, false, true)]
    [InlineData(1, CsTeam.Terrorist, 2, CsTeam.Terrorist, false, false)]
    [InlineData(1, CsTeam.Terrorist, 2, CsTeam.Terrorist, true, true)]
    [InlineData(1, CsTeam.Terrorist, 1, CsTeam.CounterTerrorist, true, false)]
    [InlineData(1, CsTeam.Spectator, 2, CsTeam.Terrorist, true, false)]
    public void Helpers_IsEnemyPair(int slot, CsTeam team, int other, CsTeam otherTeam, bool ffa, bool expected)
        => Assert.Equal(expected, SkillHelpers.IsEnemyPair(slot, team, other, otherTeam, ffa));

    [Fact]
    public void Helpers_RollBounds()
    {
        var rng = new Random(1);
        Assert.True(SkillHelpers.RollChance(rng, 100f));
        Assert.True(SkillHelpers.RollChance(rng, 250f));
        Assert.False(SkillHelpers.RollChance(rng, 0f));
        Assert.False(SkillHelpers.RollChance(rng, -5f));
        Assert.Equal(7, SkillHelpers.RollInclusive(rng, 7, 7));
        Assert.Equal(7, SkillHelpers.RollInclusive(rng, 7, 3));
        Assert.InRange(SkillHelpers.RollInclusive(rng, 1, 6), 1, 6);
    }

    [Theory]
    [InlineData(SkillTrigger.PlayerUltimate, true)]
    [InlineData(SkillTrigger.PlayerAbility, true)]
    [InlineData(SkillTrigger.PlayerSpawn, false)]
    [InlineData(SkillTrigger.PlayerAttacker, false)]
    public void Helpers_DefaultRespectImmunity(SkillTrigger trigger, bool expected)
        => Assert.Equal(expected, SkillHelpers.DefaultRespectImmunity(trigger));

    [Fact]
    public void Helpers_ShouldRespectImmunityExplicitParamWins()
    {
        var action = new SkillActionConfig { Type = "x" };
        Assert.True(SkillHelpers.ShouldRespectImmunity(SkillTrigger.PlayerUltimate, action));
        action.Params["respect_immunity"] = JsonDocument.Parse("false").RootElement;
        Assert.False(SkillHelpers.ShouldRespectImmunity(SkillTrigger.PlayerUltimate, action));
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, true, true, false, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, false, false, false)]
    public void Helpers_ShouldBlockByUltimateImmunity(bool respect, bool immune, bool self, bool beneficial, bool expected)
        => Assert.Equal(expected, SkillHelpers.ShouldBlockByUltimateImmunity(respect, immune, self, beneficial));

    [Theory]
    [InlineData("weapon_knife", true)]
    [InlineData("bayonet", true)]
    [InlineData("melee", true)]
    [InlineData("weapon_ak47", false)]
    [InlineData("", false)]
    public void Helpers_IsKnifeWeapon(string weapon, bool expected)
        => Assert.Equal(expected, SkillHelpers.IsKnifeWeapon(weapon));

    [Theory]
    [InlineData("weapon_molotov", true)]
    [InlineData("incgrenade", true)]
    [InlineData("weapon_hegrenade", false)]
    [InlineData(null, false)]
    public void Helpers_IsFireGrenade(string? weapon, bool expected)
        => Assert.Equal(expected, SkillHelpers.IsFireGrenade(weapon!));

    [Fact]
    public void Helpers_MatchesWeaponFilter()
    {
        var game = new PrimitiveScenario();
        Assert.True(SkillHelpers.MatchesWeaponFilter(game.Weapons, [], "weapon_ak47"));
        Assert.False(SkillHelpers.MatchesWeaponFilter(game.Weapons, ["weapon_ak47"], ""));
        Assert.True(SkillHelpers.MatchesWeaponFilter(game.Weapons, ["ak47"], "weapon_ak47"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(game.Weapons, ["weapon_ak47"], "ak47"));
        Assert.True(SkillHelpers.MatchesWeaponFilter(game.Weapons, ["weapon_knife_t"], "weapon_bayonet"));
        Assert.False(SkillHelpers.MatchesWeaponFilter(game.Weapons, ["", "weapon_awp"], "weapon_ak47"));
    }

    [Fact]
    public void Helpers_ReadColorArrayScalarsAndFallback()
    {
        var fallback = Color.FromArgb(9, 8, 7, 6);
        var action = new SkillActionConfig { Type = "x" };
        Assert.Equal(fallback, SkillHelpers.ReadColor(action, "color", fallback));
        action.Params["color"] = JsonDocument.Parse("[300, 10, 20]").RootElement;
        Assert.Equal(Color.FromArgb(255, 255, 10, 20), SkillHelpers.ReadColor(action, "color", fallback));
        action.Params["color"] = JsonDocument.Parse("[1, 2]").RootElement; // too short: fall through
        action.Params["r"] = JsonDocument.Parse("100").RootElement;
        var scalar = SkillHelpers.ReadColor(action, "color", fallback);
        Assert.Equal((100, 7, 6), ((int)scalar.R, (int)scalar.G, (int)scalar.B));
    }

    [Fact]
    public void Helpers_FormatMessageNamesCascadesPrimaryValue()
    {
        Assert.Equal("", SkillHelpers.FormatMessageNames("", "Owner"));
        Assert.Equal("plain", SkillHelpers.FormatMessageNames("plain", "Owner"));
        Assert.Equal("Owner hit Victim for 12 (12/12)",
            SkillHelpers.FormatMessageNames("{owner} hit {victim} for {damage} ({value}/{pct})",
                "Owner", victimName: "Victim", damage: "12"));
        Assert.Equal("Attacker vs ",
            SkillHelpers.FormatMessageNames("{attacker} vs {extra}", "Owner", attackerName: "Attacker"));
    }

    [Fact]
    public void Helpers_ResolveTargetsSelectors()
    {
        var game = new PrimitiveScenario();
        var ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, Victim = game.Victim, Attacker = game.Victim
        };
        Assert.Equal([game.Owner], SkillHelpers.ResolveTargets(ctx, ""));
        Assert.Equal([game.Victim], SkillHelpers.ResolveTargets(ctx, "victim"));
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "nearby_enemies").Count);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "all").Count);
        game.AllTeammates = true;
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "all_teammates").Count);
        Assert.Equal(2, SkillHelpers.ResolveTargets(ctx, "nearby_teammates").Count);
        game.OwnerTeam = CsTeam.Spectator;
        game.AllTeammates = false;
        Assert.Empty(SkillHelpers.ResolveTargets(ctx, "all_teammates"));
        Assert.Empty(SkillHelpers.ResolveTargets(ctx, "nearby_enemies"));
    }

    [Fact]
    public void Helpers_ResolveTargetsOriginMissing()
    {
        var game = new PrimitiveScenario { OriginMissing = true };
        var ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session, Race = game.Race
        };
        Assert.Empty(SkillHelpers.ResolveTargets(ctx, "nearby_teammates"));
        Assert.Empty(SkillHelpers.ResolveTargets(ctx, "nearby_enemies"));
    }

    [Fact]
    public void Helpers_TrackDebuffAccumulatesKeys()
    {
        var game = new PrimitiveScenario();
        SkillHelpers.TrackDebuff(game.State, game.Owner, "slowed");
        SkillHelpers.TrackDebuff(game.State, game.Owner, "burning");
        var keys = Assert.IsType<HashSet<string>>(game.Data[(1, "wcs2.cleanse_guards")]);
        Assert.Equal(new HashSet<string> { "slowed", "burning" }, keys);
    }

    [Fact]
    public void RoundTracker_LifecycleClearsPendingRespawns()
    {
        var tracker = new RoundTracker();
        Assert.True(tracker.IsRoundActive);
        tracker.MarkPendingRespawn(3);
        Assert.True(tracker.IsPendingRespawn(3));
        tracker.MarkRoundEnd();
        Assert.False(tracker.IsRoundActive);
        Assert.False(tracker.IsPendingRespawn(3));
        int round = tracker.CurrentRoundId;
        tracker.MarkRoundStart();
        Assert.True(tracker.IsRoundActive);
        Assert.Equal(round + 1, tracker.CurrentRoundId);
        tracker.MarkPendingRespawn(1);
        tracker.ClearPendingRespawn(1);
        Assert.False(tracker.IsPendingRespawn(1));
    }

    [Fact]
    public void EvasionHistory_RecordConsumeClearBySessionSlot()
    {
        var game = new PrimitiveScenario();
        game.Session.SteamId = 101;
        var history = new EvasionHistory();
        Assert.Equal(0, history.ConsumeOrRead(game.Owner, game.Session));
        history.Record(game.Owner, game.Session, 4);
        Assert.Equal(4, history.ConsumeOrRead(game.Owner, game.Session));
        Assert.Equal(0, history.ConsumeOrRead(game.Owner, game.Session)); // consumed
        history.Record(game.Owner, game.Session, 2);
        history.Clear(game.Owner, game.Session);
        Assert.Equal(0, history.ConsumeOrRead(game.Owner, game.Session));
    }

    [Fact]
    public void FollowFx_GuardStyleWaitsForGodMode_ExpiryCancels()
    {
        var game = new PrimitiveScenario();
        SkillHelpers.FollowFx(game, game, game.Owner, SkillFx.Guard, 5f);
        var pulse = game.TimerFor("visual_Guard");
        Assert.Empty(game.Invocations("PlaySkillFx")); // not godmode yet
        pulse();
        Assert.Empty(game.Invocations("PlaySkillFx"));
        game.Now += 10; // past duration
        pulse();
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "visual_Guard"));
    }
}
