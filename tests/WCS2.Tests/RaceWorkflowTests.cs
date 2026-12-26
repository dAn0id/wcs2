using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;
using static WCS2.Skills.SkillTrigger;

namespace WCS2.Tests;

public class RaceWorkflowTests
{
    // Exercise successful chance rolls without editing the bundled definitions.
    private sealed class SuccessfulRolls : Random
    {
        public SuccessfulRolls() : base(17) { }
        public override double NextDouble() => 0;
    }

    private static readonly Lazy<RaceRegistry> Registry = new(() =>
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(Path.Combine(root.FullName, "src/WCS2/configs"));
        return registry;
    });

    public static IEnumerable<object[]> Races()
    {
        foreach (var race in Registry.Value.Races)
            foreach (bool max in new[] { false, true })
                yield return [race.Key, max];
    }

    private static PrimitiveScenario Start(string key, bool max = true)
    {
        var g = new PrimitiveScenario { Race = Registry.Value.GetRace(key)!, Rng = new SuccessfulRolls() };
        g.Session.SteamId = g.SteamId(g.Owner);
        g.Session.CurrentRaceKey = key;
        foreach (var skill in g.Race.Skills)
            g.Session.SetSkillLevel(skill.Key, max ? skill.MaxLevel : 1);
        g.Session.CurrentProgress.Level = g.Session.SkillLevels.Values.Sum();
        g.Engine.OnRoundStart();
        g.Engine.TriggerRaceLifecycleActions(PlayerRoundStart, g.Owner, g.Session, g.Race);
        return g;
    }

    private static SkillContext Fire(PrimitiveScenario g, SkillTrigger trigger, string weapon = "ak47", bool lethal = false, bool preHit = false, bool reflected = false)
    {
        bool incoming = trigger is PlayerDeath or PlayerVictim;
        var ctx = new SkillContext
        {
            World = g, Services = g, Race = g.Race, Owner = g.Owner, OwnerSession = g.Session,
            // The token signals a pre-hit event. Native fields are never read by these defenses.
            DamageInfo = preHit ? (CTakeDamageInfo)RuntimeHelpers.GetUninitializedObject(typeof(CTakeDamageInfo)) : null,
            IsSkillDamage = reflected,
            Trigger = trigger, WeaponName = weapon, DamageDealt = 40, IsLethalSavePhase = lethal,
            Attacker = incoming ? g.Victim : g.Owner, Victim = incoming ? g.Owner : g.Victim,
            SpawnSummaryEntries = trigger == PlayerSpawn ? [] : null
        };
        g.Engine.TriggerEvent(trigger, ctx);
        return ctx;
    }

    private static void Spawn(PrimitiveScenario g)
    {
        g.Dead = false;
        g.Engine.TriggerRaceLifecycleActions(PlayerSpawn, g.Owner, g.Session, g.Race);
        Assert.True(Fire(g, PlayerSpawn).SuppressGenericSpawnChat);
    }

    private static void Die(PrimitiveScenario g)
    {
        g.Dead = true;
        Fire(g, PlayerDeath);
        g.Engine.TriggerRaceLifecycleActions(PlayerDeath, g.Owner, g.Session, g.Race);
        g.Engine.CleanupPlayer(g.Owner, g.Session);
        g.Data.Clear();
    }

    [Theory]
    [MemberData(nameof(Races))]
    public void PlayRound(string key, bool max)
    {
        var g = Start(key, max);
        Spawn(g);
        Assert.Single(g.Invocations("ClearRestrictions"));
        // Let spawn protection and any initial ultimate lock expire.
        g.Now += 60;
        Fire(g, PlayerVictim);
        Fire(g, PlayerVictim, lethal: true);
        foreach (var weapon in g.Race.Skills.SelectMany(s => s.Weapons).Prepend("ak47").Distinct())
            Fire(g, PlayerAttacker, weapon);
        Fire(g, PlayerKill);
        foreach (var trigger in new[] { PlayerUltimate, PlayerAbility })
        {
            bool Activate() => trigger == PlayerUltimate
                ? g.Engine.TryActivateUltimate(g.Owner, g.Session)
                : g.Engine.TryActivateAbility(g.Owner, g.Session);
            var active = g.Race.Skills.FirstOrDefault(s => s.Trigger == trigger);
            bool activated = Activate();
            if (active == null) Assert.False(activated);
            else if (activated && active.GetCooldown(g.Session.GetSkillLevel(active.Key)) > 0)
            {
                Assert.True(g.Session.IsOnCooldown(active.Key, out float seconds));
                Assert.Equal(active.GetCooldown(g.Session.GetSkillLevel(active.Key)), seconds, 3);
                Assert.False(Activate());
            }
        }
        // Check a characteristic gameplay effect for each shipped race at both ranks.
        string effect = key switch
        {
            "archmage_proudmoore" => "SetJetpack",
            "archon_sorcerer" => "SetInfiniteAmmo",
            "barbarian" => "SetTimedDamageAbsorb",
            "blood_mage" => "SetCash",
            "chronomancer" => "TryGetRewindSnapshot",
            "cryomancer" => "SetFreezeImmune",
            "crypt_lord" => "SetVictimMirror",
            "cyclone_strike_monk" => "SetAirDash",
            "fat_guy" => "SetGravityMultiplier",
            "field_medic" => "SetArmor",
            "flame_predator" => "RestrictAllExcept",
            "human_alliance" => "TeleportToCrosshair",
            "night_elves" => "SetBaseEvasionChance",
            "orcish_horde" => "MarkCritical",
            "pyromancer" => "SetExplosiveMolotov",
            "shadow_hunter" => "SetVoodooActive",
            "succubus_hunter" => "SetGravity",
            "trickster" => "SetDecoyTeleport",
            "undead_scourge" => "ShowHealing",
            "warden" => "SetUltimateImmune",
            "witch_doctor" => "SetPoisonSmoke",
            _ => throw new InvalidOperationException($"Define a signature effect for {key}")
        };
        Assert.NotEmpty(g.Invocations(effect));
        Die(g);
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Assert.False(g.Engine.TryActivateAbility(g.Owner, g.Session));
        g.Life++;
        g.Session.ResetAllCooldowns();
        Spawn(g);
        Assert.Equal(2, g.Invocations("ClearRestrictions").Count());
        g.Engine.TriggerRaceLifecycleActions(PlayerRoundEnd, g.Owner, g.Session, g.Race);
        g.Engine.OnRoundEnd();
        g.Engine.CleanupPlayer(g.Owner, g.Session, isDisconnect: true);
        Assert.All(g.Race.Skills, skill =>
            Assert.Equal(max ? skill.MaxLevel : 1, g.Session.GetSkillLevel(skill.Key)));
    }
[Fact]
    public void LiftOff_LandingRemovesBonusAndStartsCooldown()
    {
        var g = Start("archmage_proudmoore");
        Spawn(g);
        g.Now += 60;
        // First press deliberately defers the cooldown until landing.
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Assert.False(g.Session.IsOnCooldown("lift_off", out _));
        int airborne = (int)g.Invocations("SetHealth").Last()[1]!;
        Assert.True(airborne > g.Health);
        g.Health = airborne;
        Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Assert.Equal(60, g.Invocations("SetHealth").Last()[1]);
        Assert.Equal([true, false], g.Invocations("SetJetpack").Select(a => (bool)a[1]!));
        Assert.True(g.Session.IsOnCooldown("lift_off", out _));
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
    }

    [Theory]
    [InlineData(1, 51, 100)]
    [InlineData(9, 59, 100)]
    [InlineData(10, 55, 100)]
    [InlineData(149, 154, 159)]
    [InlineData(150, 152, 158)]
    [InlineData(174, 176, 182)]
    public void Restoration_RollsWithinCurrentHealthTier(int hp, int min, int max)
    {
        var g = Start("warden");
        g.Health = hp;
        Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        int healed = (int)Assert.Single(g.Invocations("SetHealth"))[1]!;
        Assert.InRange(healed, min, max);
        Assert.Equal(healed - hp, Assert.Single(g.Invocations("ShowHealing"))[1]);
    }

    [Fact]
    public void Restoration_RejectionDoesNotWasteCooldown()
    {
        var g = Start("warden");
        g.Health = 175;
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Assert.Empty(g.Invocations("SetHealth"));
        g.Health--;
        Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
    }

    [Fact]
    public void Transformation_RequiresAndConsumesOneCollectedSkull()
    {
        var g = Start("succubus_hunter");
        Spawn(g);
        g.Now += 60;
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Fire(g, PlayerAttacker);
        Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        g.Now += 120;
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        Assert.Single(g.Invocations("SetGravity"));
    }

    [Fact]
    public void Ward_SlowsImmediatelyDamagesOncePerSecondAndKeepsSpentChargesAfterDeath()
    {
        var g = Start("shadow_hunter");
        Spawn(g);
        int Charges() => g.State.GetCustomData<int>(g.Owner, SkillStateKeys.WardCharges);
        int initial = Charges();
        Assert.True(initial > 0);
        Assert.True(g.Engine.TryActivateAbility(g.Owner, g.Session));
        var tick = (Action)Assert.Single(g.Invocations("AddTimer"), a => Equals(a[0], .25f))[1]!;
        tick();
        Assert.Contains(g.Invocations("SetSpeedMultiplier"), a => Equals(a[2], .7f));
        tick();
        tick();
        Assert.Empty(g.Invocations("DealDamage"));
        tick();
        Assert.Equal(2, g.Invocations("DealDamage").Count());
        Die(g);
        Spawn(g);
        Assert.Equal(initial - 1, Charges());
        g.Engine.OnRoundEnd();
        g.Engine.OnRoundStart();
        Spawn(g);
        Assert.Equal(initial, Charges());
    }

    [Theory]
    [InlineData("eligible")]
    [InlineData("disconnect")]
    [InlineData("alive")]
    [InlineData("new round")]
    public void Phoenix_CountdownRechecksPlayerAndRound(string state)
    {
        var g = Start("blood_mage");
        Spawn(g);
        Die(g);
        var countdown = g.Invocations("AddTimer").Where(a => (float)a[0]! is 1 or 2 or 3).ToArray();
        Assert.Equal([1f, 2f, 3f], countdown.Select(a => (float)a[0]!));
        ((Action)countdown[0][1]!)();
        if (state == "disconnect") g.Disconnected = true;
        if (state == "alive") g.Dead = false;
        if (state == "new round") { g.Engine.OnRoundEnd(); g.Engine.OnRoundStart(); }
        ((Action)countdown[1][1]!)();
        ((Action)countdown[2][1]!)();
        if (state != "eligible") Assert.Empty(g.Invocations("RespawnPlayer"));
        else
        {
            Assert.Single(g.Invocations("RespawnPlayer"));
            Spawn(g);
            Die(g);
            Assert.Equal(3, g.Invocations("AddTimer").Count());
        }
    }

    [Theory]
    [InlineData("enemy", 0f, .8f)]
    [InlineData("new round", .5f, .5f)]
    [InlineData("disconnect", 1f, .05f)]
    public void Carapace_UsesStrongestAbsorbAndRechecksNextFrame(string state, float timed, float multiplier)
    {
        var g = Start("crypt_lord");
        Spawn(g);
        g.Absorb = (float)Assert.Single(g.Invocations("SetVictimDamageAbsorb"))[1]!;
        g.Mirror = Assert.Single(g.Invocations("SetVictimMirror"));
        g.TimedAbsorb = timed;
        g.Calls.Clear();
        var hit = Fire(g, PlayerVictim, preHit: true);
        Assert.Equal(multiplier, hit.DamageMultiplier, 4);
        Assert.Empty(g.Invocations("DealDamage"));
        var next = (Action)Assert.Single(g.Invocations("NextFrame"))[0]!;
        if (state == "new round") { g.Engine.OnRoundEnd(); g.Engine.OnRoundStart(); }
        if (state == "disconnect") g.Disconnected = true;
        next();
        if (state != "enemy") Assert.Empty(g.Invocations("DealDamage"));
        else
        {
            var dmg = Assert.Single(g.Invocations("DealDamage"));
            Assert.Same(g.Victim, dmg[0]);
            Assert.Same(g.Owner, dmg[1]);
            Assert.InRange((float)dmg[2]!, 3, 7);
            Fire(g, PlayerVictim, preHit: true, reflected: true);
            Assert.Single(g.Invocations("NextFrame"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dodge_CancelsWeaponHitsButNeverSkillDamage(bool voodoo)
    {
        var g = Start(voodoo ? "shadow_hunter" : "night_elves");
        Spawn(g);
        if (voodoo) Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        g.Evasion = (float)g.Invocations("SetVictimEvasionChance").Last()[1]!;
        g.Voodoo = voodoo;
        Assert.True(Fire(g, PlayerVictim, preHit: true).CancelDamage);
        Assert.False(Fire(g, PlayerVictim, preHit: true, reflected: true).CancelDamage);
        Assert.Single(g.Invocations("IncrementVictimEvasionCount"));
        Assert.Equal(voodoo, g.Invocations("IncrementVoodooEvadedCount").Any());
    }

    [Fact]
    public void Incantation_OneSpawnBonusPerRoundAndNoSkullsAfterDisconnect()
    {
        var g = Start("succubus_hunter");
        Spawn(g);
        Fire(g, PlayerAttacker);
        Spawn(g);
        Spawn(g);
        Assert.Equal(150, Assert.Single(g.Invocations("SetCash"))[1]);
        Assert.Equal(g.Health + 10, Assert.Single(g.Invocations("SetHealth"))[1]);
        g.Engine.OnRoundEnd();
        g.Engine.OnRoundStart();
        Spawn(g);
        Assert.Equal(2, g.Invocations("SetCash").Count());
        g.Engine.CleanupPlayer(g.Owner, g.Session, isDisconnect: true);
        g.Engine.OnRoundStart();
        Spawn(g);
        Assert.Equal(2, g.Invocations("SetCash").Count());
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("death")]
    [InlineData("reload")]
    [InlineData("race switch")]
    [InlineData("disconnected")]
    public void CooldownReady_OnlyNotifiesForSameLifeRaceAndConfig(string state)
    {
        var g = Start("warden");
        g.Session.UltimateNotifications = "chat";
        Assert.True(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        var ready = g.TimerFor("cd_ready_restoration");
        if (state == "death") Die(g);
        if (state == "reload") g.Engine.OnConfigReloaded();
        if (state == "race switch") g.Session.CurrentRaceKey = "human_alliance";
        if (state == "disconnected") g.Disconnected = true;
        g.Now += 60;
        g.Calls.Clear();
        ready();
        if (state == "ready") Assert.Contains("ready", (string)Assert.Single(g.Invocations("PrintChat"))[1]!);
        else Assert.Empty(g.Invocations("PrintChat"));
    }

    // Optional handler for server-defined races, independent of the bundled roster.
    private static PrimitiveScenario Destructor()
    {
        var g = new PrimitiveScenario { Health = 100 };
        g.Race.CustomHandler = "defiladed_destructor";
        g.Race.Skills.Add(new() { Key = "barrel", Trigger = PlayerUltimate, Cooldowns = [15f], CustomHandler = g.Race.CustomHandler });
        g.Session.SetSkillLevel("barrel", 1);
        g.Engine.OnRoundStart();
        Spawn(g);
        return g;
    }

    [Theory]
    [InlineData("same race")]
    [InlineData("dead")]
    [InlineData("changed race")]
    [InlineData("round over")]
    public void Destructor_DelayedLoadoutIsBoundToRaceAndRound(string state)
    {
        var g = Destructor();
        Assert.Equal(40, Assert.Single(g.Invocations("SetHealth"))[1]);
        Assert.Single(g.Invocations("RestrictAllExcept"));
        if (state == "dead") g.Dead = true;
        if (state == "round over") g.Engine.OnRoundEnd();
        if (state == "changed race") g.Session.CurrentRaceKey = "warden";
        g.TimerFor("dd_give_p250")();
        g.TimerFor("dd_p250_clip")();
        if (state == "same race")
        {
            Assert.Equal("weapon_p250", Assert.Single(g.Invocations("GiveWeapon"))[1]);
            var ammo = Assert.Single(g.Invocations("SetClipAndAmmo"));
            Assert.Equal(250, ammo[2]);
            Assert.Equal(0, ammo[3]);
        }
        else
        {
            Assert.Empty(g.Invocations("GiveWeapon"));
            Assert.Empty(g.Invocations("SetClipAndAmmo"));
        }
    }

    [Theory]
    [InlineData(41, 0)]
    [InlineData(42, 36)]
    [InlineData(80, 56)]
    [InlineData(100, 85)]
    public void Destructor_WallClearanceAndFailedPlacementNeverConsumeCooldown(int range, int expected)
    {
        var g = Destructor();
        g.AimDistance = range;
        // The simulated server returns no entity, so even clear placement fails safely.
        Assert.False(g.Engine.TryActivateUltimate(g.Owner, g.Session));
        if (expected == 0) Assert.Empty(g.Invocations("SpawnPhysicsProp"));
        else
        {
            var spawn = Assert.Single(g.Invocations("SpawnPhysicsProp"));
            var position = Assert.IsType<Vector>(spawn[0]);
            Assert.Equal(expected, position.X);
            Assert.Equal(12, position.Z);
            Assert.Same(g.Owner, spawn[6]);
        }
        Assert.Empty(g.Invocations("TrackSpawnedEntity"));
        Assert.False(g.Session.IsOnCooldown("barrel", out _));
    }
}
