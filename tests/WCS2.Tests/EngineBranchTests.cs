using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Public-entry branch coverage for SkillExecutionEngine: TriggerEvent guards and
// victim passives, lifecycle restrictions, item purchase gates, active-skill
// activation + cooldown-ready notifications, and spawn summary formatting.
public sealed class EngineBranchTests
{
    private sealed class Probe(string type, Action<SkillContext> run) : ISkillPrimitive
    {
        public string Type => type;
        public void Execute(SkillContext ctx, SkillActionConfig action) => run(ctx);
    }

    private static PrimitiveScenario Game()
    {
        var game = new PrimitiveScenario();
        game.Session.SteamId = 101;
        return game;
    }

    private static SkillContext Ctx(PrimitiveScenario game, SkillTrigger trigger,
        bool damageInfo = false, bool skillDamage = false, bool lethal = false)
        => new()
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, Trigger = trigger, Attacker = game.Victim, Victim = game.Victim,
            DamageDealt = 40, WeaponName = "ak47", IsSkillDamage = skillDamage,
            IsLethalSavePhase = lethal,
            DamageInfo = damageInfo
                ? (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo)) : null
        };

    private static SkillDefinition Learn(PrimitiveScenario game, string key, SkillTrigger trigger,
        string actionType = "record", int level = 1)
    {
        var skill = new SkillDefinition
        {
            Key = key, Name = key, Trigger = trigger,
            Actions = [new SkillActionConfig { Type = actionType }]
        };
        game.Race.Skills.Add(skill);
        game.Session.SetSkillLevel(key, level);
        return skill;
    }

    // --- TriggerEvent guards ---

    [Fact]
    public void TriggerEvent_InvalidOwner_DispatchesNothing()
    {
        var game = Game();
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        Learn(game, "stab", SkillTrigger.PlayerAttacker);
        game.Disconnected = true;
        game.Engine.TriggerEvent(SkillTrigger.PlayerAttacker, Ctx(game, SkillTrigger.PlayerAttacker));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("disabled-victim")]
    [InlineData("teammate-attacker")]
    [InlineData("skill-damage-attacker")]
    [InlineData("dead-spawn")]
    public void TriggerEvent_GuardsBlockDispatch(string reason)
    {
        var game = Game();
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        var trigger = reason switch
        {
            "disabled-victim" or "teammate-attacker" => SkillTrigger.PlayerVictim,
            "skill-damage-attacker" => SkillTrigger.PlayerAttacker,
            _ => SkillTrigger.PlayerSpawn
        };
        Learn(game, "proc", trigger);
        switch (reason)
        {
            case "disabled-victim": game.Session.SkillsDisabled = true; break;
            case "teammate-attacker": game.AllTeammates = true; break;
            case "skill-damage-attacker": break;
            case "dead-spawn": game.Dead = true; break;
        }
        game.Engine.TriggerEvent(trigger,
            Ctx(game, trigger, skillDamage: reason == "skill-damage-attacker"));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void TriggerEvent_KillWithoutVictim_DispatchesNothing()
    {
        var game = Game();
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        Learn(game, "finisher", SkillTrigger.PlayerKill);
        var ctx = Ctx(game, SkillTrigger.PlayerKill);
        ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = game.Race, Trigger = SkillTrigger.PlayerKill, Victim = null
        };
        game.Engine.TriggerEvent(SkillTrigger.PlayerKill, ctx);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void TriggerEvent_DeathDispatchesCleanupSkill()
    {
        var game = Game();
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        Learn(game, "cleanup", SkillTrigger.PlayerDeath);
        game.Engine.TriggerEvent(SkillTrigger.PlayerDeath, Ctx(game, SkillTrigger.PlayerDeath));
        Assert.Equal(1, calls);
    }

    // --- Victim passives ---

    [Fact]
    public void VictimPassives_EvasionCancelsDamageAndPulsesHud()
    {
        var game = Game();
        game.Evasion = 100f;
        game.Data[(1, SkillStateKeys.DodgeSource)] = "evasion_skill";
        game.Session.SetSkillLevel("evasion_skill", 1);
        var pulses = new List<(int, string, string)>();
        game.Engine.OnSkillTriggered = (slot, race, key) => pulses.Add((slot, race, key));
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        Learn(game, "thorns", SkillTrigger.PlayerVictim);

        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);

        Assert.True(ctx.CancelDamage);
        Assert.Equal(0, calls); // evaded: victim skills skipped
        Assert.Single(game.Invocations("IncrementVictimEvasionCount"));
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Dodge);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Evaded attack"));
        Assert.Equal([(1, "test", "evasion_skill")], pulses);
    }

    [Fact]
    public void VictimPassives_VoodooEvasionCountsSeparately()
    {
        var game = Game();
        game.Evasion = 100f;
        game.Voodoo = true;
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.True(ctx.CancelDamage);
        Assert.Single(game.Invocations("IncrementVoodooEvadedCount"));
    }

    [Fact]
    public void VictimPassives_SkillDamageCannotBeEvaded()
    {
        var game = Game();
        game.Evasion = 100f;
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true, skillDamage: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.False(ctx.CancelDamage);
        Assert.Empty(game.Invocations("IncrementVictimEvasionCount"));
    }

    [Fact]
    public void VictimPassives_AbsorbScalesDamageMultiplier()
    {
        var game = Game();
        game.Absorb = 0.4f;
        game.TimedAbsorb = 0.2f;
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.Equal(0.6f, ctx.DamageMultiplier, 3);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Shield);
    }

    [Fact]
    public void VictimPassives_CryomancerAbsorbUsesIceArmorFx()
    {
        var game = Game();
        game.Absorb = 0.3f;
        game.Session.CurrentRaceKey = "cryomancer";
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.IceArmor);
    }

    [Fact]
    public void VictimPassives_DevotionAuraHaloForHumanAlliance()
    {
        var game = Game();
        game.Session.SetSkillLevel("devotion_aura", 1);
        var ctx = new SkillContext
        {
            World = game, Services = game, Owner = game.Owner, OwnerSession = game.Session,
            Race = new RaceDefinition { Key = "human_alliance", Name = "Human" },
            Trigger = SkillTrigger.PlayerVictim, Attacker = game.Victim,
            DamageInfo = (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo))
        };
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Devotion);
    }

    [Fact]
    public void VictimPassives_MirrorDamageIsDeferredToNextFrame()
    {
        var game = Game();
        game.Mirror = [null, 5, 5, "Spiked Carapace", true, "fire"];
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        var hit = Assert.Single(game.Invocations("DealDamage"));
        Assert.Same(game.Victim, hit[0]);
        Assert.Equal(5f, hit[2]);
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("Spiked Carapace reflected 5 damage"));
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Reflect);
    }

    [Fact]
    public void VictimPassives_MirrorDroppedAfterRoundEnd()
    {
        var game = Game();
        game.Mirror = [null, 5, 5, "Spiked Carapace", false, "physical"];
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim,
            Ctx(game, SkillTrigger.PlayerVictim, damageInfo: true));
        game.Engine.OnRoundEnd();
        Assert.IsType<Action>(Assert.Single(game.Invocations("NextFrame"))[0])();
        Assert.Empty(game.Invocations("DealDamage"));
    }

    [Fact]
    public void VictimPassives_WithoutDamageInfoAreSkipped()
    {
        var game = Game();
        game.Evasion = 100f;
        game.Absorb = 0.5f;
        var ctx = Ctx(game, SkillTrigger.PlayerVictim, damageInfo: false);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, ctx);
        Assert.False(ctx.CancelDamage);
        Assert.Equal(1f, ctx.DamageMultiplier);
    }

    // --- Lifecycle ---

    [Fact]
    public void Lifecycle_SpawnAppliesAllowedWeaponRestriction()
    {
        var game = Game();
        game.Race.AllowedWeapons.Add("weapon_knife");
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Single(game.Invocations("ClearRestrictions"));
        Assert.Single(game.Invocations("RestrictAllExcept"));
        Assert.Empty(game.Invocations("RestrictWeapons"));
    }

    [Fact]
    public void Lifecycle_SpawnAppliesRestrictedWeaponsAndClearsWhenUnrestricted()
    {
        var game = Game();
        game.Race.RestrictedWeapons.Add("weapon_awp");
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Single(game.Invocations("RestrictWeapons"));
        game.Race.RestrictedWeapons.Clear();
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Equal(2, game.Invocations("ClearRestrictions").Count());
        Assert.Single(game.Invocations("RestrictWeapons")); // not re-applied
    }

    [Fact]
    public void Lifecycle_DeadSpawnDoesNothing()
    {
        var game = Game();
        game.Dead = true;
        game.Race.AllowedWeapons.Add("weapon_knife");
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Empty(game.Calls);
    }

    [Fact]
    public void Lifecycle_SpawnInitializesWardChargesFromSkillConfig()
    {
        var game = Game();
        var ward = Learn(game, "serpent_ward", SkillTrigger.PlayerAbility);
        ward.CustomHandler = "shadow_hunter_ward";
        ward.Actions = [new SkillActionConfig { Type = "message" }];
        ward.Actions[0].Params["charges"] = JsonDocument.Parse("5").RootElement;
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Equal(5, game.Data[(1, SkillStateKeys.WardCharges)]);
    }

    [Fact]
    public void Lifecycle_SuccubusFallbackReportsSkullsOnSpawn()
    {
        var game = Game();
        var skill = Learn(game, "head_hunter", SkillTrigger.PlayerAttacker);
        skill.CustomHandler = "succubus_skulls";
        game.Engine.DispatchLifecycle(SkillTrigger.PlayerSpawn, game.Owner, game.Session, game.Race);
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("collected 0 / 5 skulls"));
        // Death with no skulls is a no-op.
        game.Engine.DispatchLifecycle(SkillTrigger.PlayerDeath, game.Owner, game.Session, game.Race);
        Assert.Single(game.Invocations("PrintChat"));
    }

    [Fact]
    public void Lifecycle_RoundEndRecordsEvasionForSurvivor()
    {
        var game = Game();
        game.Engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerRoundEnd, game.Owner, game.Session, game.Race);
        Assert.Single(game.Invocations("GetVictimEvasionCount"));
    }

    // --- Item purchase gates ---

    [Fact]
    public void ExecuteItemActions_InvalidPlayerIsTotalFailure()
    {
        var game = Game();
        game.Disconnected = true;
        var item = new ItemDefinition { Key = "belt", Actions = [new() { Type = "health" }] };
        Assert.Equal(ItemActionResult.TotalFailure,
            game.Engine.ExecuteItemActions(game.Owner, game.Session, item));
    }

    [Fact]
    public void ExecuteItemActions_AliveOnlyItemRefusedWhenDead()
    {
        var game = Game();
        game.Dead = true;
        var item = new ItemDefinition
        {
            Key = "belt", BuyMode = ItemBuyMode.AliveOnly,
            Actions = [new() { Type = "health" }]
        };
        Assert.Equal(ItemActionResult.TotalFailure,
            game.Engine.ExecuteItemActions(game.Owner, game.Session, item));
        item.BuyMode = ItemBuyMode.Both;
        Assert.Equal(ItemActionResult.FullSuccess,
            game.Engine.ExecuteItemActions(game.Owner, game.Session, item));
    }

    [Theory]
    [InlineData(0, 0, ItemActionResult.FullSuccess)]
    [InlineData(2, 0, ItemActionResult.FullSuccess)]
    [InlineData(1, 1, ItemActionResult.PartialFailure)]
    [InlineData(0, 2, ItemActionResult.TotalFailure)]
    public void ClassifyItemActionResult_Rules(int ok, int failed, ItemActionResult expected)
        => Assert.Equal(expected, SkillExecutionEngine.ClassifyItemActionResult(ok, failed));

    // --- Active activation + ready notifications ---

    [Fact]
    public void TryActivateUltimate_DeadPlayerGetsFeedback()
    {
        var game = Game();
        Learn(game, "blink", SkillTrigger.PlayerUltimate).Cooldowns = [5];
        game.Dead = true;
        Assert.False(game.Engine.TryActivateUltimate(game.Owner, game.Session));
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("must be alive to use your ultimate"));
        Assert.Contains(game.Invocations("PlaySound"), a => Equals(a[1], "HudChat.Message"));
    }

    [Fact]
    public void TryActivateUltimate_SuccessSchedulesReadyNotification()
    {
        var game = Game();
        int calls = 0;
        game.Engine.RegisterPrimitive(new Probe("record", _ => calls++));
        Learn(game, "blink", SkillTrigger.PlayerUltimate).Cooldowns = [5];
        Assert.True(game.Engine.TryActivateUltimate(game.Owner, game.Session));
        Assert.Equal(1, calls);
        var ready = game.TimerFor("cd_ready_blink");
        ready(); // cooldown still running: no toast yet
        Assert.DoesNotContain(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("is ready"));
        game.Now += 5;
        ready();
        Assert.Contains(game.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("blink is ready!"));
        Assert.Contains(game.Invocations("PlayNotificationSound"),
            a => Equals(a[1], SkillExecutionEngine.CooldownReadySoundEvent));
    }

    [Fact]
    public void ReadyNotification_ChatModeUsesChat_HudSuppressesTextOnly()
    {
        var game = Game();
        game.Engine.RegisterPrimitive(new Probe("record", _ => { }));
        Learn(game, "blink", SkillTrigger.PlayerUltimate).Cooldowns = [5];
        game.Session.UltimateNotifications = "chat";
        Assert.True(game.Engine.TryActivateUltimate(game.Owner, game.Session));
        game.Now += 5;
        game.TimerFor("cd_ready_blink")();
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("blink is ready!"));

        var hud = Game();
        hud.Engine.RegisterPrimitive(new Probe("record", _ => { }));
        hud.Engine.HasSkillHud = _ => true;
        Learn(hud, "blink", SkillTrigger.PlayerUltimate).Cooldowns = [5];
        Assert.True(hud.Engine.TryActivateUltimate(hud.Owner, hud.Session));
        hud.Now += 5;
        hud.TimerFor("cd_ready_blink")();
        Assert.DoesNotContain(hud.Invocations("PrintCenter"),
            a => ((string)a[1]!).Contains("is ready"));
        Assert.Single(hud.Invocations("PlayNotificationSound")); // sound still plays
    }

    [Fact]
    public void WeeklySkillCountsAppliedSkillsOnlyEvenWithoutHud()
    {
        var game = Game();
        var skills = new List<string>();
        game.Engine.OnWeeklySkill = ctx => skills.Add(ctx.Skill!.Key);
        bool miss = true;
        game.Engine.RegisterPrimitive(new Probe("record", ctx => ctx.SuppressPulse = miss));
        Learn(game, "thorns", SkillTrigger.PlayerVictim);
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, Ctx(game, SkillTrigger.PlayerVictim));
        miss = false;
        game.Engine.TriggerEvent(SkillTrigger.PlayerVictim, Ctx(game, SkillTrigger.PlayerVictim));
        Learn(game, "dash", SkillTrigger.PlayerAbility).Cooldowns = [3];
        Assert.True(game.Engine.TryActivateAbility(game.Owner, game.Session));
        Assert.False(game.Engine.TryActivateAbility(game.Owner, game.Session));
        Assert.Equal(["thorns", "dash"], skills);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DecoyBlink_VerifiesInventoryBeforeArmingAndChargingCooldown(bool owned)
    {
        var game = new PrimitiveScenario { OwnsDecoy = owned, AcceptDecoy = false };
        game.Session.SteamId = 101;
        game.Session.CurrentRaceKey = game.Race.Key = "trickster";
        var skill = Learn(game, "decoy_blink", SkillTrigger.PlayerAbility);
        skill.Cooldowns = [24];
        skill.Actions = [Action("give_weapon", new { weapon = "weapon_decoy" }),
            Action("decoy_teleport", new { duration = 10, trigger_on = "land" })];
        if (!owned)
        {
            Assert.False(game.Engine.TryActivateAbility(game.Owner, game.Session));
            Assert.False(game.Session.IsOnCooldown(skill.Key, out _));
            Assert.Empty(game.Invocations("SetDecoyTeleport"));
            Assert.Empty(game.Invocations("Select"));
            Assert.Contains(game.Invocations("PrintChat"), a => a[1]?.ToString()?.Contains("no decoy") == true);
            game.Calls.Clear();
            game.AcceptDecoy = true;
        }
        Assert.True(game.Engine.TryActivateAbility(game.Owner, game.Session));
        Assert.Equal(owned ? 0 : 1, game.Invocations("GiveWeapon").Count());
        Assert.Equal("slot9", Assert.Single(game.Invocations("Select"))[0]);
        Assert.True(Assert.IsType<DecoyTeleportConfig>(Assert.Single(game.Invocations("SetDecoyTeleport"))[1]).Blink);
        Assert.True(game.Session.IsOnCooldown(skill.Key, out _));
        Assert.False(game.Engine.TryActivateAbility(game.Owner, game.Session));
    }

    [Fact]
    public void TryActivateAbility_ReadyUsesPlainSound()
    {
        var game = Game();
        game.Engine.RegisterPrimitive(new Probe("record", _ => { }));
        Learn(game, "dash", SkillTrigger.PlayerAbility).Cooldowns = [3];
        Assert.True(game.Engine.TryActivateAbility(game.Owner, game.Session));
        game.Now += 3;
        game.TimerFor("cd_ready_dash")();
        Assert.Contains(game.Invocations("PlaySound"),
            a => Equals(a[1], SkillExecutionEngine.CooldownReadySoundEvent));
        Assert.Empty(game.Invocations("PlayNotificationSound"));
    }

    [Fact]
    public void NotifyActiveSkill_OffPreferenceFallsBackToServerChannel()
    {
        var game = Game();
        Learn(game, "blink", SkillTrigger.PlayerUltimate, level: 0);
        game.Session.UltimateNotifications = "off";
        game.Config.UltimateNotifications = "chat";
        Assert.False(game.Engine.TryActivateUltimate(game.Owner, game.Session));
        Assert.Contains(game.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("not leveled yet"));
    }

    [Theory]
    [InlineData("chat", "infobox", "chat")]
    [InlineData(" OFF ", "chat", "off")]
    [InlineData("bogus", "chat", "chat")]
    [InlineData(null, null, "infobox")]
    [InlineData("", "  ", "infobox")]
    public void ResolveUltimateNotificationMode_Rules(string? pref, string? server, string expected)
        => Assert.Equal(expected, SkillExecutionEngine.ResolveUltimateNotificationMode(pref, server));

    [Theory]
    [InlineData(true, true, true, true, true, "infobox", true, true)]
    [InlineData(true, true, true, true, true, "off", false, false)]
    [InlineData(true, true, true, true, true, "off", true, true)] // sound alone still notifies
    [InlineData(false, true, true, true, true, "infobox", true, false)]
    [InlineData(true, false, true, true, true, "infobox", true, false)]
    [InlineData(true, true, false, true, true, "infobox", true, false)]
    [InlineData(true, true, true, false, true, "infobox", true, false)]
    [InlineData(true, true, true, true, false, "infobox", true, false)]
    public void ShouldNotifyCooldownReady_Rules(bool was, bool ready, bool alive, bool race,
        bool life, string mode, bool sound, bool expected)
    {
        bool result = SkillExecutionEngine.ShouldNotifyCooldownReady(
            was, ready, alive, race, life, mode, null, sound, out var decision);
        Assert.Equal(expected, result);
        if (!expected) Assert.Equal(default, decision);
    }

    [Theory]
    [InlineData(SkillTrigger.PlayerAttacker, true, true, true)]
    [InlineData(SkillTrigger.PlayerVictim, true, true, true)]
    [InlineData(SkillTrigger.PlayerKill, true, true, true)]
    [InlineData(SkillTrigger.PlayerSpawn, true, true, false)]
    [InlineData(SkillTrigger.PlayerAttacker, false, true, false)]
    [InlineData(SkillTrigger.PlayerAttacker, true, false, false)]
    public void ShouldPulse_Rules(SkillTrigger trigger, bool activated, bool applied, bool expected)
        => Assert.Equal(expected, SkillExecutionEngine.ShouldPulse(trigger, activated, applied));

    // --- Cleanup / round lifecycle ---

    [Fact]
    public void CleanupPlayer_DeathAndDisconnectRunHandlerCleanup()
    {
        var game = Game();
        Learn(game, "blink", SkillTrigger.PlayerUltimate).Cooldowns = [5];
        game.Engine.RegisterPrimitive(new Probe("record", _ => { }));
        Assert.True(game.Engine.TryActivateUltimate(game.Owner, game.Session));
        game.Engine.CleanupPlayer(game.Owner, game.Session);
        // Pending ready timer was cancelled by slot+identity.
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "cd_ready_blink"));
        game.Engine.CleanupPlayer(game.Owner, game.Session, isDisconnect: true);
        game.Engine.CleanupPlayer(null!, game.Session, isDisconnect: true);
    }

    [Fact]
    public void RoundLifecycle_StartEndReloadDoNotThrow()
    {
        var game = Game();
        game.Engine.OnRoundStart();
        game.Engine.OnRoundEnd();
        game.Engine.OnConfigReloaded();
        Assert.Contains("archmage_lift_off", game.Engine.RegisteredHandlers);
        Assert.Contains("blood_mage_phoenix", game.Engine.RegisteredHandlers);
        Assert.Contains("shadow_hunter_ward", game.Engine.RegisteredHandlers);
        Assert.Contains("succubus_skulls", game.Engine.RegisteredHandlers);
        Assert.Contains("defiladed_destructor", game.Engine.RegisteredHandlers);
        Assert.Contains("warden_restoration", game.Engine.RegisteredHandlers);
    }

    // --- Spawn summary formatting ---

    private static SkillActionConfig Action(string type, object? parameters = null)
    {
        var action = new SkillActionConfig { Type = type };
        if (parameters != null)
            action.Params = JsonSerializer.SerializeToElement(parameters)
                .Deserialize<Dictionary<string, JsonElement>>()!;
        return action;
    }

    [Theory]
    [InlineData("health", "+25 HP")]
    [InlineData("armor", "+30 Armor")]
    [InlineData("speed", "+20% Speed")]
    [InlineData("gravity", "70% Gravity")]
    [InlineData("invisibility", "40% Invis")]
    [InlineData("evasion", "15% Evasion")]
    [InlineData("damage_absorb", "30% Absorb")]
    [InlineData("ultimate_immunity", "Ult Immune")]
    [InlineData("burn_immunity", "Burn Immune")]
    [InlineData("freeze_immunity", "Freeze Immune")]
    [InlineData("silent_footsteps", "Silent")]
    [InlineData("fall_dmg_immunity", "No Fall Dmg")]
    [InlineData("player_scale", "0.8x Scale")]
    [InlineData("attack_speed", "+25% Fire Rate")]
    [InlineData("no_recoil", "No Recoil")]
    [InlineData("headshot_block", "HS Block x2")]
    public void FormatSpawnSkillSummary_Tags(string type, string tag)
    {
        object parameters = type switch
        {
            "health" => new { amount = 25, mode = "add" },
            "armor" => new { amount = 30 },
            "speed" => new { value = 1.2 },
            "gravity" => new { value = 0.7 },
            "invisibility" => new { percent = 40 },
            "evasion" => new { chance = 15 },
            "damage_absorb" => new { absorb = 0.3 },
            "player_scale" => new { scale = 0.8 },
            "attack_speed" => new { multiplier = 1.25 },
            "headshot_block" => new { charges = 2 },
            _ => new { }
        };
        var skill = new SkillDefinition { Key = "s", Name = "Skill", Actions = [Action(type, parameters)] };
        string summary = SkillExecutionEngine.FormatSpawnSkillSummary(skill, 1);
        Assert.Contains($"Skill ({tag})", summary);
    }

    [Fact]
    public void FormatSpawnSkillSummary_SpecialTagsAndTwoTagLimit()
    {
        var skill = new SkillDefinition
        {
            Key = "s", Name = "Combo",
            Actions =
            [
                Action("damage_resistance", new { resistance = 0.25, damage_type = "fire" }),
                Action("poison_smoke", new { damage_per_tick = 4, interval = 0.5 }),
                Action("health", new { amount = 10 })
            ]
        };
        string summary = SkillExecutionEngine.FormatSpawnSkillSummary(skill, 1);
        Assert.Contains("25% fire resistance", summary);
        Assert.Contains("4/0.5s Poison", summary);
        Assert.DoesNotContain("+10 HP", summary); // capped at two tags

        var decoy = new SkillDefinition
        {
            Key = "d", Name = "Decoy",
            Actions = [Action("decoy_teleport", new { trigger_on = "detonate", max_distance = 1200 })]
        };
        Assert.Contains("Decoy TP (Detonate, 1200u)",
            SkillExecutionEngine.FormatSpawnSkillSummary(decoy, 1));

        var plain = new SkillDefinition { Key = "p", Name = "Plain", Actions = [Action("message")] };
        Assert.Contains("Plain", SkillExecutionEngine.FormatSpawnSkillSummary(plain, 1));
        Assert.DoesNotContain("(", SkillExecutionEngine.FormatSpawnSkillSummary(plain, 1));
    }

    [Theory]
    [InlineData("health")]
    [InlineData("speed")]
    [InlineData("armor")]
    [InlineData("invisibility")]
    [InlineData("evasion")]
    [InlineData("vampiric")]
    [InlineData("poison_smoke")]
    [InlineData("give_xp")]
    [InlineData("player_scale")]
    [InlineData("aura")]
    [InlineData("unknown_type")]
    public void GetActionBuffColor_EveryCategoryResolves(string type)
    {
        char color = SkillExecutionEngine.GetActionBuffColor([Action("message"), Action(type)]);
        Assert.NotEqual('\0', color);
        if (type == "unknown_type")
            Assert.Equal(CounterStrikeSharp.API.Modules.Utils.ChatColors.Default, color);
    }
}
