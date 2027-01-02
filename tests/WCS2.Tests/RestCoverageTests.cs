using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Behavior coverage for the remaining service/primitive areas (aura/archon/
// reflect/regen pulses, bot setup, shop wrappers, player models, trails).
// Native game state is supplied by PrimitiveScenario / SkillWorld fakes; the
// production seams route the same reads through SkillWorld as the live code.
public sealed class AuraCoverageTests
{
    private sealed class TeammateScenario : PrimitiveScenario
    {
        // Second (slot 3) shares the owner's team instead of being an enemy.
        public override CsTeam Team(CCSPlayerController p) =>
            Slot(p) == 2 ? CsTeam.CounterTerrorist : CsTeam.Terrorist;
    }

    private sealed class SpectatorScenario : PrimitiveScenario
    {
        public override CsTeam Team(CCSPlayerController p) =>
            Slot(p) == 1 ? CsTeam.Spectator : CsTeam.CounterTerrorist;
    }

    private static Action Pulse(PrimitiveScenario g, string effect) => g.TimerFor($"aura_aura_{effect}");

    [Fact]
    public void BurnPulseDamagesEnemiesAndExpiresAfterDuration()
    {
        var g = new PrimitiveScenario();
        var ctx = g.Cast("aura", new { effect = "burn", damage = 7, chance = 100, interval = 1, duration = 2, particle = "" }, target: "enemy");
        Assert.True(ctx.Activated);
        var pulse = Pulse(g, "burn");
        pulse();
        var hits = g.Invocations("DealDamage").ToList();
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal(7f, h[2]));
        Assert.All(hits, h => Assert.Equal("inferno", h[3]));
        Assert.Equal(2, g.Invocations("SendFade").Count());
        pulse(); // elapsed reaches duration: applies once more, then stops
        Assert.Equal(4, g.Invocations("DealDamage").Count());
        Assert.Contains(g.Invocations("CancelPlayerTimersBySlot"), a => Equals(a[1], "aura_aura_burn"));
        pulse(); // stopped: no further damage
        Assert.Equal(4, g.Invocations("DealDamage").Count());
    }

    [Fact]
    public void UnknownEffectFallsBackToBurnAndMessageIsFormatted()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "explode", value = 3, chance = 100, particle = "", message = "Aura {value} for {duration}s" }, target: "enemy");
        Assert.Contains(g.Invocations("PrintChat"),
            a => Equals(a[1], "Aura 3 for 0s"));
        Pulse(g, "burn")();
        Assert.All(g.Invocations("DealDamage"), h => Assert.Equal(3f, h[2]));
    }

    [Fact]
    public void BurnImmuneTargetsTakeNoBurnButPoisonStillApplies()
    {
        var g = new PrimitiveScenario { BurnImmune = true };
        g.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "" }, target: "enemy");
        Pulse(g, "burn")();
        Assert.Empty(g.Invocations("DealDamage"));

        var poison = new PrimitiveScenario { BurnImmune = true };
        poison.Cast("aura", new { effect = "poison", chance = 100, particle = "" }, target: "enemy");
        Pulse(poison, "poison")();
        var hits = poison.Invocations("DealDamage").ToList();
        Assert.Equal(2, hits.Count);
        Assert.All(hits, h => Assert.Equal(4f, h[2])); // poison default value
        Assert.All(hits, h => Assert.Equal("poison", h[3]));
    }

    [Fact]
    public void UltimateImmunityBlocksOncePerTargetWithSingleNotice()
    {
        var g = new PrimitiveScenario { Immune = true };
        g.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "", immunity_label = "Flames" }, target: "enemy");
        var pulse = Pulse(g, "burn");
        pulse();
        pulse();
        Assert.Empty(g.Invocations("DealDamage"));
        var notices = g.Invocations("PrintChat")
            .Where(a => ((string)a[1]!).Contains("Ultimate Immunity blocked Flames")).ToList();
        Assert.Equal(2, notices.Count); // one per target, not per pulse
    }

    [Fact]
    public void ChanceZeroNeverApplies()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "poison", damage = 5, chance = 0, particle = "" }, target: "enemy");
        Pulse(g, "poison")();
        Assert.Empty(g.Invocations("DealDamage"));
    }

    [Fact]
    public void FreezePulseGuardsAgainstRefreezeAndClearsFlagAfterExpiry()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "freeze", freeze_duration = 2, chance = 100, particle = "" }, target: "enemy");
        var pulse = Pulse(g, "freeze");
        pulse();
        Assert.Equal(2, g.Invocations("SetFreeze").Count());
        Assert.All(g.Invocations("SetFreeze"), a => Assert.Equal(2f, a[2]));
        pulse(); // already frozen: no re-freeze
        Assert.Equal(2, g.Invocations("SetFreeze").Count());
        // Expiry guard clears the flag for the still-connected target.
        var guards = g.Invocations("SchedulePlayerTimer")
            .Where(a => Equals(a[4], "guard_is_frozen")).ToList();
        Assert.Equal(2, guards.Count);
        ((Action)guards[0][2]!)();
        Assert.Contains(g.Invocations("SetCustomData"),
            a => Equals(a[1], SkillStateKeys.IsFrozen) && Equals(a[2], false));
    }

    [Fact]
    public void HealAuraHealsSelfUpToCapUnlessOverheal()
    {
        var g = new PrimitiveScenario { Health = 95 };
        g.Cast("aura", new { effect = "heal", amount = 10, chance = 100, particle = "" }, target: "team");
        Pulse(g, "heal")();
        var heal = Assert.Single(g.Invocations("SetHealth"));
        Assert.Same(g.Owner, heal[0]);
        Assert.Equal(100, heal[1]); // capped at MaxHealth
        Assert.Equal(false, heal[3]);

        var over = new PrimitiveScenario { Health = 95 };
        over.Cast("aura", new { effect = "heal", amount = 10, chance = 100, particle = "", overheal = true }, target: "self");
        Pulse(over, "heal")();
        var overHeal = Assert.Single(over.Invocations("SetHealth"));
        Assert.Equal(105, overHeal[1]);
        Assert.Equal(true, overHeal[3]); // max health raised
    }

    [Fact]
    public void TeamAuraWithoutPlayableTeamHasNoTargets()
    {
        var g = new SpectatorScenario();
        g.Cast("aura", new { effect = "heal", amount = 10, chance = 100, particle = "" }, target: "team");
        Pulse(g, "heal")();
        Assert.Empty(g.Invocations("SetHealth"));

        // Enemy aura from spectator also resolves no enemy team.
        var enemy = new SpectatorScenario();
        enemy.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "" }, target: "enemy");
        Pulse(enemy, "burn")();
        Assert.Empty(enemy.Invocations("DealDamage"));
    }

    [Fact]
    public void EnemyAuraSkipsTeammatesUnlessFreeForAll()
    {
        var g = new TeammateScenario();
        g.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "" }, target: "enemy");
        Pulse(g, "burn")();
        var hit = Assert.Single(g.Invocations("DealDamage"));
        Assert.Same(g.Victim, hit[0]); // Second is a teammate and is skipped

        var ffa = new TeammateScenario { FreeForAll = true };
        ffa.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "" }, target: "enemy");
        Pulse(ffa, "burn")();
        Assert.Equal(2, ffa.Invocations("DealDamage").Count());
    }

    [Fact]
    public void SlowAuraRestoresSpeedWhenTargetsLeaveOrAuraEnds()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "slow", slow_factor = 0.5, chance = 100, interval = 1, particle = "" }, target: "enemy");
        var pulse = Pulse(g, "slow");
        pulse();
        var slows = g.Invocations("SetSpeedMultiplier").ToList();
        Assert.Equal(2, slows.Count);
        Assert.All(slows, a => Assert.Equal(0.5f, a[2]));
        Assert.All(slows, a => Assert.Equal(1.35f, (float)a[3]!, 3));
        // Targets become immune: they leave the active set and speed is restored.
        g.Immune = true;
        pulse();
        Assert.Equal(2, g.Invocations("ClearSpeedMultiplier").Count());
    }

    [Fact]
    public void SlowAuraReactivationRestoresPreviouslySlowedPlayers()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "slow", chance = 100, particle = "" }, target: "enemy");
        Pulse(g, "slow")();
        Assert.Equal(2, g.Invocations("SetSpeedMultiplier").Count());
        g.Calls.Clear();
        g.Cast("aura", new { effect = "slow", chance = 100, particle = "" }, target: "enemy");
        Assert.Equal(2, g.Invocations("ClearSpeedMultiplier").Count());
    }

    [Fact]
    public void DeadCasterDoesNotActivateAura()
    {
        var g = new PrimitiveScenario { Dead = true };
        Assert.False(g.Cast("aura", new { effect = "burn" }).Activated);
        Assert.Empty(g.Invocations("SchedulePlayerTimer"));
    }

    [Fact]
    public void ParticleTimerStopsAtDuration()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "burn", chance = 100, particle = "fx", particle_interval = 1, duration = 2 }, target: "enemy");
        Assert.Single(g.Invocations("SpawnParticle")); // initial burst
        var fx = g.TimerFor("aura_fx_aura_burn");
        fx();
        Assert.Equal(2, g.Invocations("SpawnParticle").Count());
        fx(); // elapsed == duration: last spawn, then cancel
        Assert.Equal(3, g.Invocations("SpawnParticle").Count());
        fx();
        Assert.Equal(3, g.Invocations("SpawnParticle").Count());
    }

    [Fact]
    public void PulseCancelsWhenCasterDies()
    {
        var g = new PrimitiveScenario();
        g.Cast("aura", new { effect = "burn", damage = 5, chance = 100, particle = "" }, target: "enemy");
        var pulse = Pulse(g, "burn");
        g.Dead = true;
        pulse();
        Assert.Empty(g.Invocations("DealDamage"));
        Assert.Contains(g.Invocations("CancelPlayerTimersBySlot"), a => Equals(a[1], "aura_aura_burn"));
    }
}

public sealed class ArchonCoverageTests
{
    private static SkillContext CastAs(PrimitiveScenario g, string skillKey, object parameters)
    {
        var action = new SkillActionConfig { Type = "archon", Target = "self" };
        action.Params = JsonSerializer.SerializeToElement(parameters)
            .Deserialize<Dictionary<string, JsonElement>>()!;
        var ctx = new SkillContext
        {
            World = g, Services = g, Owner = g.Owner, OwnerSession = g.Session, Race = g.Race,
            Skill = new SkillDefinition { Key = skillKey, Name = skillKey },
            SkillLevel = 1, Trigger = SkillTrigger.PlayerUltimate,
            Attacker = g.Victim, Victim = g.Victim
        };
        g.Engine.GetPrimitive("archon").Execute(ctx, action);
        return ctx;
    }

    [Fact]
    public void AlreadyActiveArchonIsRejected()
    {
        var g = new PrimitiveScenario();
        g.Data[(1, SkillStateKeys.ArchonActive)] = true;
        var ctx = g.Cast("archon", new { bonus_hp = 40 });
        Assert.False(ctx.Activated);
        Assert.Contains(g.Invocations("PrintCenter"),
            a => Equals(a[1], "Archon form is already active!"));
        Assert.Empty(g.Invocations("SetTimedDamageMultiplier"));
    }

    [Fact]
    public void PermanentBonusHpAddsAndRaisesMaxHealth()
    {
        var g = new PrimitiveScenario();
        g.Cast("archon", new { bonus_hp = 40, temporary_bonus_hp = false, blast_damage = 0 });
        var heal = Assert.Single(g.Invocations("SetHealth"));
        Assert.Equal(40, heal[1]);
        Assert.Equal(true, heal[2]); // add
        Assert.Equal(true, heal[3]); // update max health
        // Expiry does not subtract permanent HP.
        var end = g.TimerFor("archon_end");
        g.Calls.Clear();
        end();
        Assert.Empty(g.Invocations("SetHealth"));
        Assert.Contains(g.Invocations("PrintCenter"), a => Equals(a[1], "Archon form faded."));
    }

    [Fact]
    public void NeutralMultipliersApplyNoBuffs()
    {
        var g = new PrimitiveScenario();
        g.Cast("archon", new
        {
            damage_multiplier = 1.0, speed_multiplier = 1.0, damage_absorb = 0.0,
            attack_speed = 1.0, infinite_ammo_chance = 0, bonus_hp = 0, scale = 1.0,
            blast_damage = 0, sound = ""
        });
        Assert.Empty(g.Invocations("SetSpeedMultiplier"));
        Assert.Empty(g.Invocations("SetTimedDamageMultiplier"));
        Assert.Empty(g.Invocations("SetTimedDamageAbsorb"));
        Assert.Empty(g.Invocations("SetAttackSpeed"));
        Assert.Empty(g.Invocations("SetInfiniteAmmo"));
        Assert.Empty(g.Invocations("SetScale"));
        Assert.Empty(g.Invocations("SetHealth"));
        Assert.Empty(g.Invocations("DealDamage"));
        Assert.Empty(g.Invocations("EmitSound"));
        Assert.Single(g.Invocations("SetColor"));
        Assert.Single(g.Invocations("SetGlow"));
    }

    [Fact]
    public void BlastSkipsUltimateImmuneEnemies()
    {
        var g = new PrimitiveScenario { Immune = true };
        g.Cast("archon", new { blast_damage = 25, bonus_hp = 0 });
        Assert.Empty(g.Invocations("DealDamage"));

        var open = new PrimitiveScenario();
        open.Cast("archon", new { blast_damage = 25, bonus_hp = 0, respect_immunity = false });
        Assert.Equal(2, open.Invocations("DealDamage").Count());
    }

    [Fact]
    public void ArchonFormAndFuryUseFamilyFxAndSuppressDefaultSound()
    {
        var g = new PrimitiveScenario();
        CastAs(g, "archon_form", new { bonus_hp = 0, blast_damage = 0 });
        Assert.Contains(g.Invocations("PlaySkillFx"), a => Equals(a[0], SkillFx.Archon));
        Assert.Empty(g.Invocations("EmitSound")); // family cue replaces default sound

        var fury = new PrimitiveScenario();
        CastAs(fury, "ignore_pain", new { bonus_hp = 0, blast_damage = 0, sound = "Custom.Sound" });
        Assert.Contains(fury.Invocations("PlaySkillFx"), a => Equals(a[0], SkillFx.Fury));
        Assert.Single(fury.Invocations("SendShake"));
        Assert.Single(fury.Invocations("EmitSound")); // custom sound still plays
    }

    [Fact]
    public void EndTimerClearsActiveFlagAndIgnoresStaleRoundOrDisconnect()
    {
        var g = new PrimitiveScenario();
        g.Cast("archon", new { bonus_hp = 0, blast_damage = 0 });
        var end = g.TimerFor("archon_end");
        g.Engine.OnRoundStart(); // round moved on: stale end timer is a no-op
        end();
        Assert.DoesNotContain(g.Invocations("SetCustomData"),
            a => Equals(a[1], SkillStateKeys.ArchonActive) && Equals(a[2], false));

        var gone = new PrimitiveScenario();
        gone.Cast("archon", new { bonus_hp = 0, blast_damage = 0 });
        var goneEnd = gone.TimerFor("archon_end");
        gone.Disconnected = true;
        goneEnd();
        Assert.DoesNotContain(gone.Invocations("PrintCenter"),
            a => Equals(a[1], "Archon form faded."));
    }

    [Fact]
    public void DeadOwnerCannotTransform()
    {
        var g = new PrimitiveScenario { Dead = true };
        Assert.False(g.Cast("archon", new { bonus_hp = 40 }).Activated);
        Assert.Empty(g.Invocations("SetColor"));
    }
}

public sealed class ReflectAndRegenCoverageTests
{
    private static SkillContext ReflectCtx(PrimitiveScenario g, object parameters, bool preHit)
    {
        var action = new SkillActionConfig { Type = "reflect_damage", Target = "self" };
        action.Params = JsonSerializer.SerializeToElement(parameters)
            .Deserialize<Dictionary<string, JsonElement>>()!;
        var ctx = new SkillContext
        {
            World = g, Services = g, Owner = g.Owner, OwnerSession = g.Session, Race = g.Race,
            Skill = new SkillDefinition { Key = "thorns", Name = "Thorns" },
            SkillLevel = 1, Trigger = SkillTrigger.PlayerVictim,
            Attacker = g.Victim, Victim = g.Owner, DamageDealt = 40,
            DamageInfo = preHit
                ? (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo))
                : null
        };
        g.Engine.GetPrimitive("reflect_damage").Execute(ctx, action);
        return ctx;
    }

    [Fact]
    public void DeferredReflectAppliesNextFrameWithMessages()
    {
        var g = new PrimitiveScenario();
        ReflectCtx(g, new { damage = 12, center_message = "Reflected {value}", attacker_message = "Thorns {value}" }, preHit: true);
        Assert.Empty(g.Invocations("DealDamage")); // deferred out of the damage hook
        var next = Assert.Single(g.Invocations("NextFrame"));
        ((Action)next[0]!)();
        var hit = Assert.Single(g.Invocations("DealDamage"));
        Assert.Same(g.Victim, hit[0]);
        Assert.Equal(12f, hit[2]);
        Assert.Contains(g.Invocations("PlaySkillFx"), a => Equals(a[0], SkillFx.Thorns));
        Assert.Contains(g.Invocations("PrintCenter"), a => Equals(a[1], "Reflected 12"));
        Assert.Contains(g.Invocations("PrintCenter"), a => Equals(a[1], "Thorns 12"));
    }

    [Theory]
    [InlineData("round")]
    [InlineData("attacker-dead")]
    [InlineData("owner-gone")]
    public void DeferredReflectRechecksStateBeforeApplying(string change)
    {
        var g = new PrimitiveScenario();
        ReflectCtx(g, new { damage = 12 }, preHit: true);
        var next = (Action)Assert.Single(g.Invocations("NextFrame"))[0]!;
        switch (change)
        {
            case "round": g.Engine.OnRoundEnd(); break;
            case "attacker-dead": g.Dead = true; break;
            case "owner-gone": g.Disconnected = true; break;
        }
        next();
        Assert.Empty(g.Invocations("DealDamage"));
    }

    [Fact]
    public void ImmediateReflectWithoutDamageInfoAppliesAtOnce()
    {
        var g = new PrimitiveScenario();
        ReflectCtx(g, new { damage = 9, center_message = "Back {value}" }, preHit: false);
        var hit = Assert.Single(g.Invocations("DealDamage"));
        Assert.Equal(9f, hit[2]);
        Assert.Contains(g.Invocations("PrintCenter"), a => Equals(a[1], "Back 9"));
    }

    [Fact]
    public void ReflectWithNoDamageOrSelfAttackDoesNothing()
    {
        var g = new PrimitiveScenario();
        ReflectCtx(g, new { damage = 0 }, preHit: false);
        Assert.Empty(g.Invocations("DealDamage"));
        Assert.Empty(g.Invocations("NextFrame"));
    }

    [Fact]
    public void RadiusRegenHealsAlliesBelowCapAndDrawsShockwave()
    {
        var g = new PrimitiveScenario { Health = 50 };
        // Skill key field_dressing enables the healing FX branch.
        var action = new SkillActionConfig { Type = "regen", Target = "self" };
        action.Params = JsonSerializer.SerializeToElement(
                new { amount = 5, radius = 300, interval = 1 })
            .Deserialize<Dictionary<string, JsonElement>>()!;
        var ctx = new SkillContext
        {
            World = g, Services = g, Owner = g.Owner, OwnerSession = g.Session, Race = g.Race,
            Skill = new SkillDefinition { Key = "field_dressing", Name = "Field Dressing" },
            SkillLevel = 1, Trigger = SkillTrigger.PlayerSpawn,
            Attacker = g.Victim, Victim = g.Victim
        };
        g.Engine.GetPrimitive("regen").Execute(ctx, action);
        var tick = g.TimerFor("regen_field_dressing");
        tick();
        // Radius mode heals everyone the radius query returns (owner included via cap logic).
        Assert.NotEmpty(g.Invocations("HealPlayer"));
        Assert.All(g.Invocations("HealPlayer"), a => Assert.Equal(5, a[1]));
        Assert.Single(g.Invocations("DrawShockwave"));
        Assert.Contains(g.Invocations("PlaySkillFx"), a => Equals(a[0], SkillFx.Dressing));
    }

    [Fact]
    public void RadiusRegenAtFullHealthHealsNobody()
    {
        var g = new PrimitiveScenario { Health = 100 };
        g.Cast("regen", new { amount = 5, radius = 300, interval = 1, max_cap = 100 });
        var tick = Assert.IsType<Action>(
            Assert.Single(g.Invocations("SchedulePlayerTimer"))[2]);
        tick();
        Assert.Empty(g.Invocations("HealPlayer"));
        Assert.Empty(g.Invocations("DrawShockwave"));
    }
}

// Minimal SkillWorld fake: identity tokens plus per-player state maps.
internal sealed class FakeWorld : SkillWorld
{
    internal sealed class Entry
    {
        public int Slot; public ulong SteamId; public bool IsBot; public bool IsHltv;
        public bool Valid = true; public bool Alive = true; public CsTeam Team = CsTeam.Terrorist;
        public string Name = "Player"; public int? Cash = 10000;
        public Vector Origin = new(0, 0, 0);
    }

    private readonly Dictionary<CCSPlayerController, Entry> _entries = new(ReferenceEqualityComparer.Instance);
    public bool WarmupFlag;
    public override bool Warmup => WarmupFlag;

    public CCSPlayerController Add(int slot, ulong steamId, bool isBot = false,
        CsTeam team = CsTeam.Terrorist, string name = "Player", int? cash = 10000)
    {
        var player = (CCSPlayerController)RuntimeHelpers.GetUninitializedObject(typeof(CCSPlayerController));
        _entries[player] = new Entry
        {
            Slot = slot, SteamId = steamId, IsBot = isBot, Team = team, Name = name, Cash = cash
        };
        return player;
    }

    public Entry Of(CCSPlayerController player) => _entries[player];

    public override bool EntityValid(CCSPlayerController player) => _entries.TryGetValue(player, out var e) && e.Valid;
    public override bool IsValidPlayer(CCSPlayerController? player) => player != null && EntityValid(player);
    public override bool IsAlive(CCSPlayerController? player) =>
        player != null && _entries.TryGetValue(player, out var e) && e.Valid && e.Alive;
    public int Health = 100;
    public override int? CurrentHealth(CCSPlayerController player) => Health;
    public override float Time => 10;
    public override bool PawnAlive(CCSPlayerController player) => Of(player).Alive;
    public override bool Connected(CCSPlayerController player) => Of(player).Valid;
    public override int Slot(CCSPlayerController player) => Of(player).Slot;
    public override ulong SteamId(CCSPlayerController player) => Of(player).SteamId;
    public override bool IsBot(CCSPlayerController player) => Of(player).IsBot;
    public override bool IsHltv(CCSPlayerController player) => Of(player).IsHltv;
    public override CsTeam Team(CCSPlayerController player) => Of(player).Team;
    public override string Name(CCSPlayerController player) => Of(player).Name;
    public override int? Account(CCSPlayerController player) => Of(player).Cash;
    public override void AdjustCash(CCSPlayerController player, int delta) => Of(player).Cash += delta;
    public override CCSPlayerController? Find(int slot) =>
        _entries.FirstOrDefault(kv => kv.Value.Slot == slot && kv.Value.Valid).Key;
    public override IEnumerable<CCSPlayerController> Players() => _entries.Keys.ToList();
    public override Vector? CloneOrigin(CCSPlayerController? player) =>
        player != null && IsAlive(player) ? Of(player).Origin : null;
    public override Vector? PawnOrigin(CCSPlayerController player) =>
        Of(player).Alive ? Of(player).Origin : null;
}

internal static class BundledRegistry
{
    private static readonly Lazy<RaceRegistry> LazyRegistry = new(() =>
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(Path.Combine(root.FullName, "src/WCS2/configs"));
        return registry;
    });

    public static RaceRegistry Value => LazyRegistry.Value;
}

public sealed class ShopWrapperCoverageTests
{
    private sealed class Shop
    {
        public readonly FakeWorld World = new();
        public readonly PrimitiveScenario Recorder = new();
        public readonly WcsConfig Config = new() { RaceClanTag = false };
        public readonly ProgressionService Progression;
        public readonly ShopService Service;
        public readonly CCSPlayerController Alice;
        public readonly CCSPlayerController Bob;
        public readonly PlayerSession AliceSession;
        public readonly PlayerSession BobSession;

        public Shop(bool bindEngine = true)
        {
            var effects = Recorder.Record<IEffectsService>();
            Progression = new ProgressionService(null!, Config, BundledRegistry.Value,
                null!, effects, NullLogger.Instance) { World = World };
            Service = new ShopService(BundledRegistry.Value, Progression, effects);
            if (bindEngine) Service.BindEngine(Recorder.Record<ISkillExecutionEngine>());
            Alice = World.Add(1, 101, name: "Alice");
            Bob = World.Add(2, 102, name: "Bob");
            Progression.AttachSession(1, 101, false, "Alice", true, _ => { });
            Progression.AttachSession(2, 102, false, "Bob", true, _ => { });
            AliceSession = Progression.GetSessionBySlot(1)!;
            BobSession = Progression.GetSessionBySlot(2)!;
            AliceSession.IsLoaded = true;
            BobSession.IsLoaded = true;
        }
    }

    [Fact]
    public void ShopLimitBlocksPaymentsAndUsesRecipientRace()
    {
        var shop = new Shop();
        shop.AliceSession.CurrentRaceKey = "human_alliance";
        shop.BobSession.CurrentRaceKey = "trickster";
        shop.World.Health = 200;
        Assert.False(shop.Service.TryBuyItem(shop.Alice, "gem_of_life", out var message));
        Assert.Contains("health limit", message);
        Assert.Equal(0, shop.AliceSession.GetRoundPurchaseCount("gem_of_life"));
        Assert.Equal(0, shop.AliceSession.GetItemCount("gem_of_life"));
        shop.World.Health = 175;
        Assert.False(shop.Service.TryGiftItem(shop.Alice, shop.Bob, "gem_of_life", true, out var reason, out _));
        Assert.Contains("health limit", reason);
        Assert.Equal(10000, shop.World.Of(shop.Alice).Cash);
        Assert.True(shop.Service.TryBuyItem(shop.Alice, "gem_of_life", out _));
        Assert.Equal(7200, shop.World.Of(shop.Alice).Cash);
    }

    [Fact]
    public void TryBuyItemValidatesPlayerWarmupTeamEngineAndItem()
    {
        var shop = new Shop(bindEngine: false);
        Assert.False(shop.Service.TryBuyItem(null!, "belt_of_vitality", out var feedback));
        Assert.Equal("Invalid player.", feedback);

        shop.World.WarmupFlag = true;
        Assert.False(shop.Service.TryBuyItem(shop.Alice, "belt_of_vitality", out feedback));
        Assert.Equal(ShopService.WarmupMessage, feedback);
        shop.World.WarmupFlag = false;

        shop.World.Of(shop.Alice).Team = CsTeam.Spectator;
        Assert.False(shop.Service.TryBuyItem(shop.Alice, "belt_of_vitality", out feedback));
        Assert.Contains("join a team", feedback);
        shop.World.Of(shop.Alice).Team = CsTeam.Terrorist;

        Assert.False(shop.Service.TryBuyItem(shop.Alice, "belt_of_vitality", out feedback));
        Assert.Equal("Shop engine is not ready.", feedback);

        var ready = new Shop();
        Assert.False(ready.Service.TryBuyItem(ready.Alice, "no_such_item", out feedback));
        Assert.Equal("Item not found.", feedback);
    }

    [Fact]
    public void TryBuyItemPurchasesAndDeductsCash()
    {
        var shop = new Shop();
        Assert.True(shop.Service.TryBuyItem(shop.Alice, "belt_of_vitality", out var feedback));
        Assert.Contains("Purchased", feedback);
        Assert.Contains("Belt of Vitality", feedback);
        Assert.Equal(10000 - 1800, shop.World.Of(shop.Alice).Cash);
        Assert.Equal(1, shop.AliceSession.GetItemCount("belt_of_vitality"));
        Assert.Contains("belt_of_vitality", shop.AliceSession.LastPurchasedItems);
        Assert.Single(shop.Recorder.Invocations("ExecuteItemActions"));
    }

    [Fact]
    public void TryRebuyGuardsAndRepurchasesLoadout()
    {
        var shop = new Shop();
        // Nothing bought yet: manual rebuy explains, autobuy stays silent.
        Assert.False(shop.Service.TryRebuy(shop.Alice));
        Assert.Contains(shop.Recorder.Invocations("PrintChat"),
            a => Equals(a[1], "No previous non-instant shop items to rebuy."));
        shop.Recorder.Calls.Clear();
        Assert.False(shop.Service.TryRebuy(shop.Alice, isAutoBuy: true));
        Assert.Empty(shop.Recorder.Invocations("PrintChat"));

        Assert.True(shop.Service.TryBuyItem(shop.Alice, "belt_of_vitality", out _));
        shop.AliceSession.ClearItems(_ => true); // died: loadout only in history
        shop.Recorder.Calls.Clear();
        Assert.True(shop.Service.TryRebuy(shop.Alice));
        Assert.Equal(1, shop.AliceSession.GetItemCount("belt_of_vitality"));
        Assert.Contains(shop.Recorder.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("Rebuy:") && ((string)a[1]!).Contains("Belt of Vitality"));
    }

    [Fact]
    public void TryRebuyWarmupSpectatorAndUnloadedGuards()
    {
        var shop = new Shop();
        shop.World.WarmupFlag = true;
        Assert.False(shop.Service.TryRebuy(shop.Alice));
        Assert.Contains(shop.Recorder.Invocations("PrintChat"),
            a => Equals(a[1], ShopService.WarmupMessage));
        shop.World.WarmupFlag = false;

        shop.World.Of(shop.Alice).Team = CsTeam.None;
        Assert.False(shop.Service.TryRebuy(shop.Alice));
        shop.World.Of(shop.Alice).Team = CsTeam.Terrorist;

        shop.AliceSession.IsLoaded = false;
        Assert.False(shop.Service.TryRebuy(shop.Alice));
        Assert.Contains(shop.Recorder.Invocations("PrintChat"),
            a => ((string)a[1]!).Contains("still loading"));

        Assert.False(shop.Service.TryRebuy(null!));
    }

    [Fact]
    public void ReapplySpawnItemsAndSummariesReflectInventory()
    {
        var shop = new Shop();
        shop.AliceSession.AddItemCount("belt_of_vitality", 2);
        shop.AliceSession.AddItemCount("unknown_item", 1);
        shop.Service.ReapplySpawnItems(shop.Alice, shop.AliceSession, sameLife: true);
        // One execution per stack of the known PlayerSpawn item only.
        Assert.Equal(2, shop.Recorder.Invocations("ExecuteItemActions").Count());

        var summaries = shop.Service.GetActiveItemSummaries(shop.AliceSession);
        var summary = Assert.Single(summaries);
        Assert.Contains("Belt of Vitality x2", summary);

        var empty = new Shop();
        Assert.Empty(empty.Service.GetActiveItemSummaries(empty.AliceSession));
        empty.Service.ReapplySpawnItems(empty.Alice, empty.AliceSession);
        Assert.Empty(empty.Recorder.Invocations("ExecuteItemActions"));
    }

    [Fact]
    public void GiftFlowValidatesAndTransfersItemForPayerCash()
    {
        var shop = new Shop();
        var item = BundledRegistry.Value.GetItem("belt_of_vitality")!;
        Assert.True(shop.Service.CanGiftItemTo(shop.Alice, shop.Bob, item, true, out var error));
        Assert.Equal(string.Empty, error);

        Assert.True(shop.Service.TryGiftItem(shop.Alice, shop.Bob, "belt_of_vitality", true,
            out var payerMessage, out var recipientMessage));
        Assert.Contains("Gifted", payerMessage);
        Assert.Contains("Alice gifted you", recipientMessage);
        Assert.Equal(10000 - 1800, shop.World.Of(shop.Alice).Cash);
        Assert.Equal(10000, shop.World.Of(shop.Bob).Cash);
        Assert.Equal(1, shop.BobSession.GetItemCount("belt_of_vitality"));
        Assert.True(shop.Service.HasGiftedThisRound(101));

        // Second gift in the same round is rejected before charging again.
        Assert.False(shop.Service.TryGiftItem(shop.Alice, shop.Bob, "boots_of_speed", true,
            out payerMessage, out recipientMessage));
        Assert.Contains("one shop item per round", payerMessage);
        Assert.Null(recipientMessage);
        Assert.Equal(10000 - 1800, shop.World.Of(shop.Alice).Cash);

        // Round/map lifecycle clears the gift lock.
        shop.Service.OnMapChange();
        Assert.False(shop.Service.HasGiftedThisRound(101));
    }

    [Fact]
    public void GiftGuardsWarmupInvalidAndMissingEngine()
    {
        var shop = new Shop();
        var item = BundledRegistry.Value.GetItem("belt_of_vitality")!;
        shop.World.WarmupFlag = true;
        Assert.False(shop.Service.CanGiftItemTo(shop.Alice, shop.Bob, item, true, out var error));
        Assert.Equal(ShopService.WarmupMessage, error);
        shop.World.WarmupFlag = false;

        shop.World.Of(shop.Bob).Valid = false;
        Assert.False(shop.Service.CanGiftItemTo(shop.Alice, shop.Bob, item, true, out error));
        Assert.Equal("Player is no longer available.", error);
        shop.World.Of(shop.Bob).Valid = true;

        var noEngine = new Shop(bindEngine: false);
        Assert.False(noEngine.Service.TryGiftItem(noEngine.Alice, noEngine.Bob,
            "belt_of_vitality", true, out var payerMessage, out _));
        Assert.Equal("Shop engine is not ready.", payerMessage);

        // Unknown item and disabled feature surface their validation errors.
        Assert.False(shop.Service.TryGiftItem(shop.Alice, shop.Bob, "nope", true,
            out payerMessage, out _));
        Assert.Equal("Item not found.", payerMessage);
        Assert.False(shop.Service.CanGiftItemTo(shop.Alice, shop.Bob, item, false, out error));
        Assert.Contains("disabled", error);
    }

    [Fact]
    public void GiftWithoutMoneyServicesCannotComplete()
    {
        var shop = new Shop();
        shop.World.Of(shop.Alice).Cash = null; // no money services attached
        // Validation sees $0 and rejects for funds before completion is attempted.
        Assert.False(shop.Service.TryGiftItem(shop.Alice, shop.Bob, "belt_of_vitality", true,
            out var payerMessage, out _));
        Assert.Contains("Not enough money", payerMessage);
        Assert.Equal(0, shop.BobSession.GetItemCount("belt_of_vitality"));
    }
}

public sealed class BotRaceCoverageTests
{
    private sealed class Bots
    {
        public readonly FakeWorld World = new();
        public readonly PrimitiveScenario Recorder = new();
        public readonly WcsConfig Config = new() { RaceClanTag = false };
        public readonly ProgressionService Progression;
        public readonly BotRaceService Service;
        public readonly CCSPlayerController Bot;
        public readonly PlayerSession Session;

        public Bots(int seed = 3)
        {
            var effects = Recorder.Record<IEffectsService>();
            Progression = new ProgressionService(null!, Config, BundledRegistry.Value,
                null!, effects, NullLogger.Instance) { World = World };
            Service = new BotRaceService(Config, BundledRegistry.Value, Progression, new Random(seed))
            { World = World };
            Bot = World.Add(1, 0, isBot: true, name: "Bot");
            Progression.AttachSession(1, 0, true, "Bot", true, _ => { });
            Session = Progression.GetSessionBySlot(1)!;
        }
    }

    [Fact]
    public void SetupBotAssignsRaceLevelAndSpendsSkillPoints()
    {
        var bots = new Bots();
        bots.Service.OnRoundStart();
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        var race = BundledRegistry.Value.GetRace(bots.Session.CurrentRaceKey);
        Assert.NotNull(race);
        Assert.Equal(1, bots.Session.LastBotRandomizedRound);
        Assert.InRange(bots.Session.CurrentProgress.Level, 1, 13);
        // Starter points are auto-spent into eligible skills (or none are eligible).
        int spent = bots.Session.SkillLevels.Values.Sum();
        Assert.Equal(bots.Session.CurrentProgress.Level,
            spent + bots.Session.CurrentProgress.Unused);
        Assert.True(spent > 0);
    }

    [Fact]
    public void SetupBotRandomizesOnlyOncePerRound()
    {
        var bots = new Bots();
        bots.Service.OnRoundStart();
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        string firstRace = bots.Session.CurrentRaceKey;
        int firstLevel = bots.Session.CurrentProgress.Level;
        // Mid-round respawn (Phoenix/revive) keeps race and progress.
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        Assert.Equal(firstRace, bots.Session.CurrentRaceKey);
        Assert.Equal(firstLevel, bots.Session.CurrentProgress.Level);
        // Next round may randomize again.
        bots.Service.OnRoundStart();
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        Assert.Equal(2, bots.Session.LastBotRandomizedRound);
    }

    [Fact]
    public void SetupBotRespectsExcludedRacesAndLevelGate()
    {
        var bots = new Bots();
        // Exclude everything except one race: the bot must land on it.
        var keep = BundledRegistry.Value.Races.First(r => r.RequiredLevel == 0);
        bots.Config.BotExcludedRaces = BundledRegistry.Value.Races
            .Where(r => r.Key != keep.Key).Select(r => r.Key).ToList();
        bots.Service.OnRoundStart();
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        Assert.Equal(keep.Key, bots.Session.CurrentRaceKey);
    }

    [Fact]
    public void SetupBotWithoutRandomRaceKeepsDefaultAndStillLevels()
    {
        var bots = new Bots();
        bots.Config.BotRandomRace = false;
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        Assert.Equal(bots.Config.DefaultRace, bots.Session.CurrentRaceKey);
        Assert.True(bots.Session.CurrentProgress.Level >= 1);
        Assert.True(bots.Session.SkillLevels.Values.Sum() > 0);
    }

    [Fact]
    public void SetupBotIgnoresHumansHltvAndInvalid()
    {
        var bots = new Bots();
        var human = bots.World.Add(2, 555, name: "Human");
        bots.Progression.AttachSession(2, 555, false, "Human", true, _ => { });
        var humanSession = bots.Progression.GetSessionBySlot(2)!;
        string before = humanSession.CurrentRaceKey;
        bots.Service.SetupBotOnSpawn(human, humanSession);
        Assert.Equal(before, humanSession.CurrentRaceKey);
        Assert.Equal(-1, humanSession.LastBotRandomizedRound);

        bots.World.Of(bots.Bot).IsHltv = true;
        bots.Service.SetupBotOnSpawn(bots.Bot, bots.Session);
        Assert.Equal(-1, bots.Session.LastBotRandomizedRound);
    }

    [Fact]
    public void TryTriggerBotAbilitiesRollsUltimateOrAbilityForAliveBots()
    {
        var bots = new Bots(seed: 11);
        bots.Config.BotAbilityChance = 1f;
        bots.Service.BindEngine(bots.Recorder.Record<ISkillExecutionEngine>());
        // A dead bot and a human must not be triggered.
        var deadBot = bots.World.Add(2, 0, isBot: true, name: "DeadBot");
        bots.World.Of(deadBot).Alive = false;
        bots.Progression.AttachSession(2, 0, true, "DeadBot", false, _ => { });
        var human = bots.World.Add(3, 777, name: "Human");
        bots.Progression.AttachSession(3, 777, false, "Human", true, _ => { });

        int ultimates = 0, abilities = 0;
        for (int i = 0; i < 40; i++)
        {
            bots.Recorder.Calls.Clear();
            bots.Service.TryTriggerBotAbilities();
            ultimates += bots.Recorder.Invocations("TryActivateUltimate").Count();
            abilities += bots.Recorder.Invocations("TryActivateAbility").Count();
            Assert.All(bots.Recorder.Calls, c => Assert.Same(bots.Bot, c.Args[0]));
        }
        Assert.Equal(40, ultimates + abilities); // chance 1: exactly the one alive bot
        Assert.True(ultimates > abilities); // 70/30 split over 40 rolls
    }
}

public sealed class PlayerModelsCoverageTests
{
    private sealed class CaptureLogger : ILogger
    {
        public readonly List<string> Messages = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    [Fact]
    public void CheckEngineMarksReadyOnlyWhenBothTeamsProbeOk()
    {
        var models = new PlayerModels();
        var log = new CaptureLogger();
        models.RequestModel(PlayerModels.FatGuy);
        models.RequestModel(PlayerModels.MetroCop);
        var probed = new List<string>();
        models.CheckEngine(path =>
        {
            probed.Add(path);
            return !path.Contains("metro_cop_ct");
        }, log);
        Assert.Equal(4, probed.Count);
        Assert.True(models.Ready); // FatGuy passed both teams
        Assert.Contains($"models=1/{PlayerModels.Models.Count}", models.Status);
        Assert.Contains("fat_guy=OK", models.Detail);
        Assert.Contains("metro_cop=failed:CT", models.Detail);
        Assert.Contains("missing or outdated", models.Advice); // missing assets outrank probe failures

        // Ready models are not re-probed; the failed one can recover.
        probed.Clear();
        models.CheckEngine(path => { probed.Add(path); return true; }, log);
        Assert.Equal(2, probed.Count);
        Assert.Contains("metro_cop=OK", models.Detail);
    }

    [Fact]
    public void CheckEngineRecordsProbeErrorsAndTeamFailures()
    {
        var models = new PlayerModels();
        var log = new CaptureLogger();
        models.RequestModel(PlayerModels.FatGuy);
        models.CheckEngine(_ => throw new InvalidOperationException("boom"), log);
        Assert.False(models.Ready);
        Assert.Contains("fat_guy=failed:probe error", models.Detail);
        Assert.Contains(log.Messages, m => m.Contains("Unable to test"));

        var tOnly = new PlayerModels();
        tOnly.RequestModel(PlayerModels.FatGuy);
        tOnly.CheckEngine(path => path.EndsWith("_ct.vmdl"), NullLogger.Instance);
        Assert.Contains("fat_guy=failed:T", tOnly.Detail);

        var neither = new PlayerModels();
        neither.RequestModel(PlayerModels.FatGuy);
        neither.CheckEngine(_ => false, NullLogger.Instance);
        Assert.Contains("fat_guy=failed:T+CT", neither.Detail);
    }

    [Fact]
    public void ResetForgetAndSpawnWindowsClearState()
    {
        var models = new PlayerModels();
        models.RequestModel(PlayerModels.FatGuy);
        models.CheckEngine(_ => true, NullLogger.Instance);
        Assert.True(models.Ready);
        Assert.True(models.NeedsUpdate);
        models.BeginSpawn(1, 42, CsTeam.Terrorist, 10f);
        models.Forget(1);
        models.Reset();
        Assert.False(models.Ready);
        Assert.False(models.NeedsUpdate);
        Assert.Contains("Waiting", models.Advice);
        Assert.Contains("fat_guy=unverified", models.Detail);
    }

    [Fact]
    public void RegisterModelsWithCorruptPackageRequestsNothing()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4 });
        try
        {
            var models = new PlayerModels();
            var log = new CaptureLogger();
            var added = new List<string>();
            models.RegisterModels(file, added.Add, log);
            Assert.Empty(added);
            Assert.False(models.Ready);
            Assert.Contains("requested=0", models.Status);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void PrecacheWithoutMountedWorkshopKeepsDefaultAgents()
    {
        var models = new PlayerModels();
        var log = new CaptureLogger();
        var added = new List<string>();
        models.Precache(added.Add, log);
        Assert.Empty(added);
        Assert.False(models.Ready);
    }

}

public sealed class PlayerTrailCoverageTests
{
    private sealed class Trail
    {
        public readonly FakeWorld World = new();
        public readonly List<(Vector A, Vector B)> Beams = new();
        public readonly List<(float Delay, Action Cb)> Timers = new();
        public readonly EffectsService Service;
        public readonly CCSPlayerController Player;
        public float Now = 100f;

        public Trail()
        {
            Service = new EffectsService(new WcsConfig(),
                (delay, cb, _) => { Timers.Add((delay, cb)); return null; })
            {
                World = World,
                Clock = () => Now,
                BeamSink = (a, b, _, _) => { Beams.Add((a, b)); return true; }
            };
            Player = World.Add(1, 101, name: "Runner");
        }

        public Action Tick => Timers[0].Cb;
    }

    [Fact]
    public void TrailDrawsSegmentsAfterMovementThreshold()
    {
        var trail = new Trail();
        trail.Service.DrawPlayerTrail(trail.Player, Color.Red, duration: 5f);
        Assert.Single(trail.Timers);
        // Micro-movement below 14u draws nothing and keeps the anchor.
        trail.World.Of(trail.Player).Origin = new Vector(5, 0, 0);
        trail.Tick();
        Assert.Empty(trail.Beams);
        // Real movement draws one segment from the original anchor (+z offset).
        trail.World.Of(trail.Player).Origin = new Vector(30, 0, 0);
        trail.Tick();
        var beam = Assert.Single(trail.Beams);
        Assert.Equal(0f, beam.A.X);
        Assert.Equal(36f, beam.A.Z);
        Assert.Equal(30f, beam.B.X);
        Assert.Equal(36f, beam.B.Z);
    }

    [Fact]
    public void TrailResetsAnchorAcrossTeleportJumps()
    {
        var trail = new Trail();
        trail.Service.DrawPlayerTrail(trail.Player, Color.Red, duration: 5f);
        trail.World.Of(trail.Player).Origin = new Vector(1000, 0, 0);
        trail.Tick();
        Assert.Empty(trail.Beams); // no beam across the jump
        trail.World.Of(trail.Player).Origin = new Vector(1030, 0, 0);
        trail.Tick();
        var beam = Assert.Single(trail.Beams);
        Assert.Equal(1000f, beam.A.X);
        Assert.Equal(1030f, beam.B.X);
    }

    [Fact]
    public void TrailStopsOnExpiryDeathAndIdentityChange()
    {
        var expired = new Trail();
        expired.Service.DrawPlayerTrail(expired.Player, Color.Red, duration: 1f);
        expired.Now += 2f;
        expired.World.Of(expired.Player).Origin = new Vector(50, 0, 0);
        expired.Tick();
        Assert.Empty(expired.Beams);

        var died = new Trail();
        died.Service.DrawPlayerTrail(died.Player, Color.Red, duration: 5f);
        died.World.Of(died.Player).Alive = false;
        died.World.Of(died.Player).Origin = new Vector(50, 0, 0);
        died.Tick();
        Assert.Empty(died.Beams);

        var swapped = new Trail();
        swapped.Service.DrawPlayerTrail(swapped.Player, Color.Red, duration: 5f);
        swapped.World.Of(swapped.Player).SteamId = 999; // slot reused by someone else
        swapped.World.Of(swapped.Player).Origin = new Vector(50, 0, 0);
        swapped.Tick();
        Assert.Empty(swapped.Beams);
    }

    [Fact]
    public void TrailRequiresValidAlivePlayer()
    {
        var trail = new Trail();
        trail.Service.DrawPlayerTrail(null!, Color.Red, duration: 5f);
        trail.World.Of(trail.Player).Alive = false;
        trail.Service.DrawPlayerTrail(trail.Player, Color.Red, duration: 5f);
        Assert.Empty(trail.Timers);
    }
}

public sealed class WeaponEffectPrimitiveCoverageTests
{
    [Theory]
    [InlineData("shockwave", "DrawShockwave")]
    [InlineData("helix", "DrawHelix")]
    [InlineData("cage", "DrawCage")]
    [InlineData("pillar", "DrawPillar")]
    [InlineData("ring", "DrawBeamRing")]
    public void BeamRingStylesDispatchToMatchingEffect(string style, string method)
    {
        var g = new PrimitiveScenario();
        g.Cast("beam_ring", new { style, radius = 50, count = 3, waves = 99, pillars = 99, height = 999 });
        Assert.NotEmpty(g.Invocations(method));
        if (style == "ring")
            Assert.Equal(3, g.Invocations("DrawBeamRing").Count());
        if (style == "shockwave")
            Assert.Equal(6, g.Invocations("DrawShockwave").Single()[4]); // waves clamped
    }

    [Fact]
    public void BeamRingHelixParsesSecondaryColorStringAndArray()
    {
        var g = new PrimitiveScenario();
        g.Cast("beam_ring", new { style = "helix", secondary_color = "300, -5, 128, 200" });
        var helix = Assert.Single(g.Invocations("DrawHelix"));
        Assert.Equal(Color.FromArgb(200, 255, 0, 128), helix[4]);

        var array = new PrimitiveScenario();
        array.Cast("beam_ring", new { style = "helix", secondary_color = new[] { 10, 20, 30 } });
        Assert.Equal(Color.FromArgb(255, 10, 20, 30),
            Assert.Single(array.Invocations("DrawHelix"))[4]);

        var invalid = new PrimitiveScenario();
        invalid.Cast("beam_ring", new { style = "helix", secondary_color = "not-a-color" });
        Assert.Null(Assert.Single(invalid.Invocations("DrawHelix"))[4]);
    }

    [Fact]
    public void SoundPrimitiveAllSingleAndEmpty()
    {
        var all = new PrimitiveScenario();
        all.Cast("sound", new { sound_event = "UI.Click" }, target: "all");
        Assert.Single(all.Invocations("PlaySoundAll"));

        var single = new PrimitiveScenario();
        single.Cast("sound", new { sound_event = "UI.Click" });
        var play = Assert.Single(single.Invocations("PlaySound"));
        Assert.Same(single.Owner, play[0]);

        var empty = new PrimitiveScenario();
        empty.Cast("sound", new { sound_event = "" });
        Assert.Empty(empty.Invocations("PlaySound"));
        Assert.Empty(empty.Invocations("PlaySoundAll"));
    }

    [Fact]
    public void MessagePrimitiveCenterSuppressionAndSpawnChatOptIn()
    {
        var center = new PrimitiveScenario();
        center.Cast("message", new { text = "Hi {owner}", center = true });
        Assert.Contains(center.Invocations("PrintCenter"), a => Equals(a[1], "Hi Player1"));

        var chat = new PrimitiveScenario();
        chat.Cast("message", new { text = "plain" });
        Assert.Contains(chat.Invocations("PrintChat"), a => Equals(a[1], "plain"));
    }

    private sealed class HasWeaponScenario : PrimitiveScenario
    {
        public override bool HasWeapon(CCSPlayerController player, IWeaponService weapons, string weapon) => true;
    }

    [Theory]
    [InlineData("weapon_smokegrenade")]
    [InlineData("weapon_molotov")]
    public void InstantRestock_KeepsActiveWeaponOnInitialAndRepeatedGrants(string weapon)
    {
        var g = new PrimitiveScenario();
        g.Cast("instant_restock", new { weapon, interval = 5, immediate = true });
        g.TimerFor($"restock_instant_restock_{weapon}")();
        var grants = g.Invocations("GiveWeapon").ToList();
        Assert.Equal(2, grants.Count);
        Assert.All(grants, args =>
        {
            Assert.Equal(weapon, args[1]);
            Assert.Equal(true, args[2]);
        });
    }

    [Fact]
    public void InstantRestockOneShotGrantsAndReportsNoTargets()
    {
        var g = new PrimitiveScenario();
        g.Cast("instant_restock", new { weapon = "weapon_flashbang", interval = 0, message = "Restocked {value}" });
        var give = Assert.Single(g.Invocations("GiveWeapon"));
        Assert.Equal("weapon_flashbang", give[1]);
        Assert.Equal(true, give[2]);
        Assert.Contains(g.Invocations("PrintChat"), a => Equals(a[1], "Restocked weapon_flashbang"));
        Assert.Empty(g.Invocations("SchedulePlayerTimer"));

        var full = new HasWeaponScenario();
        var ctx = full.Cast("instant_restock", new { weapon = "weapon_flashbang", interval = 0 },
            trigger: SkillTrigger.PlayerUltimate);
        Assert.False(ctx.Activated); // ultimate refunded when nobody can be restocked
        Assert.Empty(full.Invocations("GiveWeapon"));
        Assert.Contains(full.Invocations("PrintChat"),
            a => Equals(a[1], "No eligible targets to restock!"));
    }

    [Fact]
    public void InstantRestockRepeatingStopsAtMaxGrantsAndDuration()
    {
        var g = new PrimitiveScenario();
        g.Cast("instant_restock", new { weapon = "weapon_hegrenade", interval = 5, max_grants = 2 });
        Assert.Single(g.Invocations("GiveWeapon")); // immediate grant
        var tick = g.TimerFor("restock_instant_restock_weapon_hegrenade");
        tick();
        Assert.Equal(2, g.Invocations("GiveWeapon").Count());
        Assert.Contains(g.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "restock_instant_restock_weapon_hegrenade"));
        tick(); // stopped
        Assert.Equal(2, g.Invocations("GiveWeapon").Count());

        var timed = new PrimitiveScenario();
        timed.Cast("instant_restock", new { weapon = "weapon_hegrenade", interval = 5, duration = 5, immediate = false });
        Assert.Empty(timed.Invocations("GiveWeapon"));
        var timedTick = timed.TimerFor("restock_instant_restock_weapon_hegrenade");
        timedTick(); // elapsed == duration: grants once, then stops
        Assert.Single(timed.Invocations("GiveWeapon"));
        timedTick();
        Assert.Single(timed.Invocations("GiveWeapon"));
    }

    [Fact]
    public void InstantRestockTimerCancelsOnRaceChange()
    {
        var g = new PrimitiveScenario();
        g.Cast("instant_restock", new { weapon = "weapon_hegrenade", interval = 5, immediate = false });
        var tick = g.TimerFor("restock_instant_restock_weapon_hegrenade");
        g.Session.CurrentRaceKey = "other_race";
        tick();
        Assert.Empty(g.Invocations("GiveWeapon"));
        Assert.Contains(g.Invocations("CancelPlayerTimersBySlot"),
            a => Equals(a[1], "restock_instant_restock_weapon_hegrenade"));
    }
}
