using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public sealed class PrimitiveExecutionTests
{
    // One expected observable effect per action. Select the key explicitly so
    // registering a new primitive without an execution scenario fails CI.
    public static TheoryData<string, string> Effects => new()
    {
        { "health", "SetHealth" },
        { "armor", "SetArmor" },
        { "speed", "SetSpeed" },
        { "gravity", "SetGravity" },
        { "longjump", "SetLongjump" },
        { "invisibility", "SetInvisibility" },
        { "evasion", "SetVictimEvasionChance" },
        { "damage_resistance", "SetCustomData" },
        { "damage_absorb", "SetVictimDamageAbsorb" },
        { "ultimate_immunity", "SetUltimateImmune" },
        { "burn_immunity", "SetBurnImmune" },
        { "freeze_immunity", "SetFreezeImmune" },
        { "silent_footsteps", "SetSilentFootsteps" },
        { "fall_dmg_immunity", "SetFallDamageImmune" },
        { "regen", "SchedulePlayerTimer" },
        { "give_levels", "GiveLevels" },
        { "player_scale", "SetScale" },
        { "infinite_ammo", "SetInfiniteAmmo" },
        { "aura", "SchedulePlayerTimer" },
        { "archon", "SetTimedDamageMultiplier" },
        { "attack_speed", "SetAttackSpeed" },
        { "no_recoil", "SetNoRecoil" },
        { "give_xp", "GiveXp" },
        { "headshot_block", "AddHeadshotBlockCharges" },
        { "bonus_damage", "DealDamage" },
        { "reflect_damage", "DealDamage" },
        { "vampiric", "SetHealth" },
        { "aoe_damage", "DealDamage" },
        { "burn_dot", "SchedulePlayerTimer" },
        { "steal_cash", "SetCash" },
        { "cash_to_health", "SetHealth" },
        { "random_enemy_drain", "DealDamage" },
        { "cheat_death", "SetHealth" },
        { "splash_damage", "DealDamage" },
        { "aim_explosion", "DealDamage" },
        { "chain_lightning", "DealDamage" },
        { "soul_harvest", "AddTemporaryHealth" },
        { "freeze", "SetFreeze" },
        { "aoe_freeze", "SetFreeze" },
        { "push", "PushPlayer" },
        { "teleport", "TeleportToCrosshair" },
        { "teleport_dash", "Move" },
        { "air_dash", "SetAirDash" },
        { "respawn", "AddTimer" },
        { "revive_teammate", "RespawnPlayer" },
        { "shake", "SendShake" },
        { "fade", "SendFade" },
        { "rewind", "TeleportSafe" },
        { "vortex", "Move" },
        { "shadow_step", "TeleportSafe" },
        { "swap_position", "TeleportSafe" },
        { "hex_chicken", "SetHexChicken" },
        { "spirit_walk", "SetSpiritWalk" },
        { "energy_shield", "SetCustomData" },
        { "cleanse", "Cleanse" },
        { "ground_slam", "PushPlayer" },
        { "skill_fx", "PlaySkillFx" },
        { "give_weapon", "GiveWeapon" },
        { "drop_weapon", "DropWeapon" },
        { "set_clip_ammo", "SetClipAndAmmo" },
        { "beam", "DrawBeamPoints" },
        { "beam_ring", "DrawBeamRing" },
        { "sound", "PlaySound" },
        { "message", "PrintChat" },
        { "instant_restock", "SchedulePlayerTimer" },
        { "explosive_molotov", "SetExplosiveMolotov" },
        { "poison_smoke", "SetPoisonSmoke" },
        { "decoy_teleport", "SetDecoyTeleport" }
    };

    [Fact]
    public void EveryRegisteredActionHasAnExecutionScenario()
    {
        var tested = Effects.Select(row => (string)row[0])
            .Concat(["set_ultimate_cooldown", "bounty_contract", "pickpocket", "elemental_weapon"]);
        Assert.Equal(new PrimitiveScenario().Engine.RegisteredPrimitives.Order(), tested.Order());
    }

    [Theory, MemberData(nameof(Effects))]
    public void Execute_ProducesExpectedEffect(string type, string method)
    {
        var game = new PrimitiveScenario { Reviving = type == "revive_teammate" };
        if (type == "cheat_death") game.Health = 40;
        object parameters = type switch
        {
            "health" or "armor" or "give_xp" => new { amount = 25 },
            "speed" or "gravity" => new { value = 0.75 },
            "evasion" => new { mode = "add", chance = 25 },
            "damage_resistance" => new { resistance = 0.3 },
            "damage_absorb" => new { absorb = 0.3, mirror_min = 2, mirror_max = 4 },
            "bonus_damage" or "reflect_damage" or "aoe_damage" or "vortex" => new { damage = 15 },
            "vampiric" => new { percent = 0.25 },
            "cheat_death" => new { invuln_duration = 0, survive_hp = 10 },
            "give_weapon" => new { weapon = "weapon_ak47" },
            "instant_restock" => new { immediate = false, interval = 3 },
            "skill_fx" => new { effect = "Heal" },
            "sound" => new { sound_event = "Gloves.Swish" },
            "message" => new { text = "Ready!" },
            _ => new { }
        };
        var ctx = game.Cast(type, parameters, lethal: type == "cheat_death");
        Assert.True(game.Invocations(method).Any(),
            $"{type} expected {method}, got {string.Join(", ", game.Calls.Select(c => c.Method))}");
        Assert.True(ctx.Activated, type);
    }

    [Fact]
    public void Cooldown_AppliesToUltimateOnly()
    {
        var game = new PrimitiveScenario();
        game.Race.Skills.Add(new() { Key = "blink", Trigger = SkillTrigger.PlayerUltimate });
        game.Cast("set_ultimate_cooldown", new { seconds = 12 });
        Assert.True(game.Session.IsOnCooldown("blink", out var remaining));
        Assert.Equal(12, remaining);
        Assert.False(game.Session.IsOnCooldown("bash", out _));
    }

    [Theory]
    [InlineData("pickpocket")]
    [InlineData("bounty_contract")]
    [InlineData("elemental_weapon")]
    public void NoWeaponHit_DoesNotPayOrDealDamage(string type)
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast(type, trigger: SkillTrigger.PlayerAttacker);
        Assert.Empty(game.Calls);
        Assert.Equal(0, ctx.BonusDamage);
    }

    [Fact]
    public void Pickpocket_EnforcesCooldownAndVictimCapAndNotifiesBothPlayers()
    {
        var game = new PrimitiveScenario { Hit = DamageTypes_t.DMG_BULLET };
        void Hit() => game.Cast("pickpocket", trigger: SkillTrigger.PlayerAttacker);
        Hit();
        Assert.Equal((600, 400), (game.Balance, game.VictimBalance));
        Assert.Collection(game.Invocations("PrintChat"),
            a => { Assert.Same(game.Owner, a[0]); Assert.Contains("+$100", (string)a[1]!); },
            a => { Assert.Same(game.Victim, a[0]); Assert.Contains("-$100", (string)a[1]!); });
        Hit();
        Assert.Equal(600, game.Balance);
        for (int i = 0; i < 3; i++)
        {
            game.Now += 2;
            Hit();
        }
        Assert.Equal((800, 200), (game.Balance, game.VictimBalance));
        Assert.Equal(6, game.Invocations("PrintChat").Count());
    }

    [Theory]
    [InlineData("weapon_ak47", 500, 1100)]
    [InlineData("hegrenade", 500, 800)]
    [InlineData("ak47", 15990, 16000)]
    [InlineData("world", 500, 500)]
    public void Contract_UsesKillRewardAndAvailableRoom(string weapon, int before, int expected)
    {
        var game = new PrimitiveScenario { Balance = before };
        game.Cast("bounty_contract", trigger: SkillTrigger.PlayerKill, weapon: weapon);
        Assert.Equal(expected, game.Balance);
        Assert.Equal(expected != before, game.Invocations("PrintChat").Any());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FireBullets_AreDeferredAndCannotHitANewLife(bool respawn)
    {
        var game = new PrimitiveScenario { Hit = DamageTypes_t.DMG_BULLET };
        game.Cast("elemental_weapon", new { damage_type = "fire", ignore_armor = true, damage = 8 });
        Assert.Empty(game.Invocations("DealDamage"));
        if (respawn) game.Life++;
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        if (respawn) Assert.Empty(game.Invocations("DealDamage"));
        else
        {
            var hit = Assert.Single(game.Invocations("DealDamage"));
            Assert.Same(game.Victim, hit[0]);
            Assert.Equal(8f, hit[2]);
        }
    }

    [Fact]
    public void Revive_OnlyTargetsDeadTeammateAndDefersHealth()
    {
        var game = new PrimitiveScenario { Reviving = true };
        game.Cast("revive_teammate", new { health = 55 });
        Assert.Same(game.Second, Assert.Single(game.Invocations("RespawnPlayer"))[0]);
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        var hp = Assert.Single(game.Invocations("SetHealth"));
        Assert.Same(game.Second, hp[0]);
        Assert.Equal(55, hp[1]);
        game.FreeForAll = true;
        Assert.False(game.Cast("revive_teammate").Activated);
        Assert.Single(game.Invocations("RespawnPlayer"));
    }

    [Fact]
    public void Slam_WaitsForLandingAndDealsMoreDamageAtCloseRange()
    {
        var game = new PrimitiveScenario();
        game.Cast("ground_slam", new { radius = 200, damage = 80 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        game.OnGround = false;
        tick();
        Assert.Empty(game.Invocations("DealDamage"));
        game.OnGround = true;
        tick();
        var hits = game.Invocations("DealDamage").ToList();
        Assert.Equal(2, hits.Count);
        Assert.Equal(50f, hits.Single(a => ReferenceEquals(a[0], game.Victim))[2]);
        Assert.Equal(35f, hits.Single(a => ReferenceEquals(a[0], game.Second))[2]);
    }

    [Theory]
    [InlineData("death")]
    [InlineData("disconnect")]
    [InlineData("expiry")]
    [InlineData("round")]
    public void Regen_StopsWhenPlayerOrEffectExpires(string reason)
    {
        var game = new PrimitiveScenario();
        game.Cast("regen", new { amount = 5, duration = 3, interval = 1 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        Assert.Equal(5, Assert.Single(game.Invocations("HealPlayer"))[1]);
        switch (reason)
        {
            case "death": game.Dead = true; break;
            case "disconnect": game.Disconnected = true; break;
            case "expiry": game.Now += 4; break;
            case "round": game.Engine.OnRoundEnd(); break;
        }
        tick();
        Assert.Single(game.Invocations("HealPlayer"));
        Assert.Single(game.Invocations("CancelPlayerTimersBySlot"));
    }

    [Theory]
    [InlineData("teleport")]
    [InlineData("rewind")]
    [InlineData("shadow_step")]
    [InlineData("swap_position")]
    public void BlockedDestination_RefundsActivationAndDoesNotHeal(string type)
    {
        var game = new PrimitiveScenario { Blocked = true };
        Assert.False(game.Cast(type).Activated);
        Assert.Empty(game.Invocations("SetHealth"));
        Assert.Empty(game.Invocations("ClearRewindHistory"));
    }

    [Fact]
    public void ImmuneTargets_AreSkippedByAreaDamage()
    {
        var game = new PrimitiveScenario { Immune = true };
        game.Cast("aoe_damage", new { damage = 30, respect_immunity = true });
        Assert.Empty(game.Invocations("DealDamage"));
        game.Cast("aoe_damage", new { damage = 30, respect_immunity = false, max_targets = 1 });
        Assert.Same(game.Victim, Assert.Single(game.Invocations("DealDamage"))[0]);
    }

    [Theory]
    [InlineData(1, 70)]
    [InlineData(2, 80)]
    [InlineData(99, 85)]
    public void Health_SelectsLevelAndRespectsCap(int level, int expected)
    {
        var game = new PrimitiveScenario();
        game.Cast("health", new { max_cap = 85 }, level, values: new() { ["amount"] = [10, 20, 30] });
        Assert.Equal(expected, Assert.Single(game.Invocations("SetHealth"))[1]);
    }

    [Fact]
    public void Vampiric_HealsForPercentageOfDamageAndHonorsMaxHealth()
    {
        var game = new PrimitiveScenario();
        game.Cast("vampiric", new { percent = .15 });
        Assert.Equal(66, Assert.Single(game.Invocations("SetHealth"))[1]);
        game.Health = 98;
        game.Cast("vampiric", new { percent = .15, cap_to_max_health = true });
        Assert.Equal(100, game.Invocations("SetHealth").Last()[1]);
    }

    [Fact]
    public void Reapply_CannotReplenishShield()
    {
        var game = new PrimitiveScenario();
        game.Cast("energy_shield", reapply: true);
        Assert.Empty(game.Invocations("SetCustomData"));
        Assert.False(game.Cast("energy_shield", new { capacity = 0 }).Activated);
        Assert.Empty(game.Invocations("SetCustomData"));
    }

    [Theory]
    [InlineData("player_scale", "scale", 10, "SetScale", 2)]
    [InlineData("player_scale", "scale", -1, "SetScale", .4)]
    [InlineData("attack_speed", "multiplier", 4, "SetAttackSpeed", 2.5)]
    [InlineData("longjump", "multiplier", 8, "SetLongjump", 3)]
    [InlineData("gravity", "value", -1, "SetGravity", .1)]
    [InlineData("infinite_ammo", "chance", 120, "SetInfiniteAmmo", 100)]
    [InlineData("damage_absorb", "absorb", 2, "SetVictimDamageAbsorb", .95)]
    public void Stats_ClampUnsafeValues(string type, string key, double value, string method, float expected)
    {
        var game = new PrimitiveScenario();
        game.Cast(type, values: new() { [key] = [value] });
        var call = Assert.Single(game.Invocations(method));
        Assert.Same(game.Owner, call[0]);
        Assert.Equal(expected, Assert.IsType<float>(call[1]), 4);
    }

    [Theory]
    [InlineData(0, 255)]
    [InlineData(40, 153)]
    [InlineData(100, 0)]
    public void Invisibility_ConvertsPercentageToAlpha(int percent, int alpha)
    {
        var game = new PrimitiveScenario();
        game.Cast("invisibility", new { percent });
        Assert.Equal(alpha, Convert.ToInt32(Assert.Single(game.Invocations("SetInvisibility"))[1]));
    }

    [Fact]
    public void Burn_RespectsImmunityAndStopsAfterFinalTick()
    {
        var game = new PrimitiveScenario { BurnImmune = true };
        Assert.False(game.Cast("burn_dot").Activated);
        Assert.Empty(game.Invocations("SchedulePlayerTimer"));
        game.BurnImmune = false;
        game.Cast("burn_dot", new { duration = 1, interval = .5, damage_per_tick = 7, damage_type = "fire" });
        var tick = game.TimerFor("dot_burn_dot");
        tick();
        tick();
        tick();
        var hits = game.Invocations("DealDamage").ToArray();
        Assert.Equal(2, hits.Length);
        Assert.All(hits, hit =>
        {
            Assert.Same(game.Victim, hit[0]);
            Assert.Same(game.Owner, hit[1]);
            Assert.Equal(7f, hit[2]);
        });
    }

    [Fact]
    public void TimedEvasion_ExpiresToCurrentPassiveChance()
    {
        var game = new PrimitiveScenario { PassiveEvasion = 15 };
        game.Cast("evasion", new { duration = 5, chance = 75, ended_message = "Ended" });
        Assert.Equal(75f, Assert.Single(game.Invocations("SetVictimEvasionChance"))[1]);
        game.PassiveEvasion = 25;
        game.TimerFor("evasion_end")();
        Assert.Equal(25f, game.Invocations("SetVictimEvasionChance").Last()[1]);
        Assert.Equal(new[] { true, false }, game.Invocations("SetVoodooActive").Select(a => (bool)a[1]!));
    }

    [Fact]
    public void Archon_BonusHealthIsTrackedTemporaryHp()
    {
        var game = new PrimitiveScenario();
        game.Cast("archon", new { bonus_hp = 50 });
        // Temporary HP goes through AddTemporaryHealth so expiry and same-life
        // resets both revert exactly the granted bonus (floored at 1 HP there).
        var temp = Assert.Single(game.Invocations("AddTemporaryHealth"));
        Assert.Equal(50, temp[1]);
        Assert.Equal("archon_form", temp[3]);
        Assert.Empty(game.Invocations("SetHealth"));
        game.TimerFor("archon_end")();
        Assert.Empty(game.Invocations("SetHealth")); // no double subtraction on expiry
    }

    [Theory]
    [InlineData("dead", 1)]
    [InlineData("revived", 0)]
    [InlineData("next round", 0)]
    public void Respawn_DeduplicatesAndRechecksBeforeFiring(string status, int count)
    {
        var game = new PrimitiveScenario { Dead = true };
        game.Cast("respawn", new { delay = .5 });
        game.Cast("respawn", new { delay = .5 });
        if (status == "revived") game.Dead = false;
        if (status == "next round") game.Engine.OnRoundStart();
        Assert.IsType<Action>(Assert.Single(game.Invocations("AddTimer"))[1])();
        Assert.Equal(count, game.Invocations("RespawnPlayer").Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WeaponStrip_OnlyGrantsReplacementAfterDelayToConnectedOwner(bool connected)
    {
        var game = new PrimitiveScenario();
        game.Cast("give_weapon", new { strip_primary = true, weapon = "weapon_ak47" });
        Assert.Single(game.Invocations("StripSlotWeapons"));
        Assert.Empty(game.Invocations("GiveWeapon"));
        game.Disconnected = !connected;
        game.TimerFor("give_weapon_delayed")();
        Assert.Equal(connected, game.Invocations("GiveWeapon").Any());
    }

    [Fact]
    public void ManualMagazineMultiplier_PersistsOnlyWhenRequested()
    {
        var game = new PrimitiveScenario();
        game.Cast("set_clip_ammo", new { clip_multiplier = 1.5 });
        Assert.Empty(game.Invocations("SetClipMultiplier"));
        game.Cast("set_clip_ammo", new { clip_multiplier = 1.5, persist_on_reload = true });
        Assert.Equal(1.5f, Assert.Single(game.Invocations("SetClipMultiplier"))[1]);
        Assert.Equal(2, game.Invocations("ApplyClipMultiplier").Count());
    }

    [Fact]
    public void Restock_CancelsWhenRaceChanges()
    {
        var game = new PrimitiveScenario();
        game.Cast("instant_restock", new { immediate = false, weapon = "weapon_flashbang" });
        game.Session.CurrentRaceKey = "other";
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        game.Calls.Clear();
        tick();
        tick();
        Assert.Single(game.Invocations("CancelPlayerTimersBySlot"));
        Assert.Empty(game.Invocations("GiveWeapon"));
    }

    [Theory]
    [InlineData("helix", "DrawHelix")]
    [InlineData("shockwave", "DrawShockwave")]
    [InlineData("pillar", "DrawPillar")]
    [InlineData("cage", "DrawCage")]
    public void RingStyle_UsesSelectedEffect(string style, string method)
    {
        var game = new PrimitiveScenario();
        game.Cast("beam_ring", new { style });
        Assert.Single(game.Invocations(method));
        Assert.Empty(game.Invocations("DrawBeamRing"));
    }

    [Fact]
    public void Aura_RaceChangeCancelsGameplayAndVisualTimers()
    {
        var game = new PrimitiveScenario();
        game.Cast("aura", new { effect = "burn", particle = "test", particle_interval = 1 });
        var pulse = game.TimerFor("aura_aura_burn");
        var fx = game.TimerFor("aura_fx_aura_burn");
        game.Calls.Clear();
        fx();
        Assert.Single(game.Invocations("SpawnParticle"));
        game.Session.CurrentRaceKey = "other";
        pulse();
        fx();
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Single(game.Invocations("SpawnParticle"));
        var cancelled = game.Invocations("CancelPlayerTimersBySlot").Select(a => a[1]);
        Assert.Contains("aura_aura_burn", cancelled);
        Assert.Contains("aura_fx_aura_burn", cancelled);
    }

    [Fact]
    public void Vortex_RepeatsAtIntervalAndStopsAfterExpiration()
    {
        var game = new PrimitiveScenario();
        game.Cast("vortex", new { mode = "self", damage = 4, duration = 1, interval = .5 });
        var tick = Assert.IsType<Action>(Assert.Single(game.Invocations("SchedulePlayerTimer"))[2]);
        Assert.Equal(2, game.Invocations("DealDamage").Count());
        tick();
        Assert.Equal(4, game.Invocations("DealDamage").Count());
        tick();
        tick();
        Assert.Equal(6, game.Invocations("DealDamage").Count());
        Assert.All(game.Invocations("DealDamage"), a => Assert.Equal(4f, a[2]));
    }

    [Theory]
    [InlineData(100, 2, 200)]
    [InlineData(1000, 20, 1600)]
    public void PushTeleport_ClampsTravelAndProvidesUpwardVelocity(int range, int factor, float expected)
    {
        var game = new PrimitiveScenario();
        game.Cast("teleport", new { mode = "push", range, push_factor = factor });
        var push = Assert.Single(game.Invocations("PushPlayer"));
        var velocity = Assert.IsType<Vector>(push[1]);
        Assert.Equal(expected, velocity.X);
        Assert.Equal(0, velocity.Y);
        Assert.Equal(220, velocity.Z);
        Assert.Empty(game.Invocations("TeleportToCrosshair"));
    }

    [Fact]
    public void Freeze_ClearsVictimFlagAfterExpiry()
    {
        var game = new PrimitiveScenario();
        game.Cast("freeze", new { duration = 3 });
        var timer = game.TimerFor("guard_is_frozen");
        var flag = Assert.Single(game.Invocations("SetCustomData"));
        Assert.Same(game.Victim, flag[0]);
        Assert.Equal(true, flag[2]);
        timer();
        var cleared = game.Invocations("SetCustomData").Last();
        Assert.Same(game.Victim, cleared[0]);
        Assert.Equal(flag[1], cleared[1]);
        Assert.Equal(false, cleared[2]);
    }

    [Fact]
    public void Archon_EndOfRoundCancelsVisualPulse()
    {
        var game = new PrimitiveScenario();
        game.Cast("archon", new { duration = 8 });
        var tick = game.TimerFor("archon_fx");
        game.Calls.Clear();
        tick();
        Assert.Single(game.Invocations("DrawBeamRing"));
        game.Engine.OnRoundEnd();
        tick();
        Assert.Single(game.Invocations("DrawBeamRing"));
        Assert.Equal("archon_fx", Assert.Single(game.Invocations("CancelPlayerTimersBySlot"))[1]);
    }
}
