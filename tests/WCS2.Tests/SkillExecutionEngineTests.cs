using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using WCS2.Skills.Primitives;
using Xunit;
using static WCS2.Skills.SkillTrigger;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

// Exercise the real dispatcher after native player validation. The probes only
// record calls and mutate managed context fields, never dereference a CS2 handle.
public sealed partial class SkillExecutionEngineTests
{
    private sealed class FixedRoll : Random
    {
        public double Value { get; set; } = 0.5;
        public override double NextDouble() => Value;
    }

    private sealed class Services : ISkillServices, ISessionProvider
    {
        public RaceDefinition Race { get; } = new() { Key = "test", Name = "Test" };
        public Dictionary<string, ItemDefinition> Items { get; } = new();
        public List<string> Warnings { get; } = [];
        public FixedRoll Roll { get; } = new();
        public Random Rng => Roll;
        public ISessionProvider Sessions => this;
        public WcsConfig Config { get; } = new();
        public RaceDefinition? GetRace(string key) => key == Race.Key ? Race : null;
        public ItemDefinition? GetItem(string key) => Items.GetValueOrDefault(key);
        public void LogWarning(string message) => Warnings.Add(message);
        public bool IsFriendlyFireAllowed() => false;
        public IPlayerStateManager State => throw new NotSupportedException();
        public ICombatService Combat => throw new NotSupportedException();
        public IWeaponService Weapons => throw new NotSupportedException();
        public IEffectsService Effects => throw new NotSupportedException();
        public ITeleportService Teleport => throw new NotSupportedException();
        public Action? DeathTimer { get; private set; }
        public Timer AddTimer(float delaySeconds, Action callback, TimerFlags? flags = null)
        {
            Assert.Equal(TimerFlags.STOP_ON_MAPCHANGE, flags);
            DeathTimer = callback;
            return null!;
        }
        public void RunNextFrame(Action action) => throw new NotSupportedException();
        public IPlayerSession? LiveSession { get; set; }
        public IPlayerSession? GetSession(CCSPlayerController player) => LiveSession;
        public IReadOnlyList<CCSPlayerController> GetAlivePlayers(CsTeam? team = null) => throw new NotSupportedException();
        public void GiveLevels(CCSPlayerController player, int levels) => throw new NotSupportedException();
        public int GiveXp(CCSPlayerController player, int xp, string? reason = null) => throw new NotSupportedException();
        public int GiveXp(CCSPlayerController player, int xp, string? reason, bool applyEventMultiplier, bool enforceMinPlayers)
            => throw new NotSupportedException();
    }

    private sealed class Probe(string type, Action<SkillContext> run) : ISkillPrimitive
    {
        public string Type => type;
        public void Execute(SkillContext ctx, SkillActionConfig action) => run(ctx);
    }

    private sealed class Handler(Action<SkillContext> run) : ISkillHandler, IHandlesOwnChance
    {
        public string Key => "test_handler";
        public void Execute(SkillContext ctx) => run(ctx);
    }

    private float now = 10;
    private readonly Services services = new();
    private readonly PlayerSession session;
    private readonly SkillExecutionEngine engine;
    private readonly List<string> messages = [];
    private readonly List<(string Key, float Seconds)> timers = [];
    private readonly List<(int Slot, string Race, string Key)> pulses = [];
    private readonly List<(string? Key, int Level)> calls = [];

    public SkillExecutionEngineTests()
    {
        session = new() { Slot = 7, IsLoaded = true, CurrentRaceKey = "test", CooldownClock = () => now };
        engine = new(services) { OnSkillTriggered = (slot, race, key) => pulses.Add((slot, race, key)) };
        engine.RegisterPrimitive(new Probe("record", ctx => calls.Add((ctx.Skill?.Key, ctx.SkillLevel))));
        engine.RegisterPrimitive(new Probe("reject", ctx => ctx.Activated = false));
        engine.RegisterPrimitive(new Probe("save", ctx => ctx.CancelDamage = true));
        engine.RegisterPrimitive(new Probe("fail", _ => throw new InvalidOperationException("probe failed")));
    }

    private SkillDefinition Learn(string key, SkillTrigger trigger, int level = 1)
    {
        var skill = new SkillDefinition { Key = key, Name = key, Trigger = trigger, Actions = [new() { Type = "record" }] };
        services.Race.Skills.Add(skill);
        session.SetSkillLevel(key, level);
        return skill;
    }

    private bool Activate(SkillTrigger trigger = PlayerUltimate) =>
        engine.Activate(null!, session, trigger, trigger == PlayerUltimate ? "ultimate" : "ability",
            messages.Add, (skill, seconds) => timers.Add((skill.Key, seconds)));

    private SkillContext Dispatch(SkillTrigger trigger, string weapon = "", bool lethal = false, bool skillDamage = false)
    {
        var context = new SkillContext
        {
            Owner = null!, OwnerSession = session, Services = services, Race = services.Race,
            Trigger = trigger, WeaponName = weapon, IsLethalSavePhase = lethal, IsSkillDamage = skillDamage,
            SpawnSummaryEntries = []
        };
        engine.DispatchEvent(context, trigger);
        return context;
    }

    [Fact]
    public void AbilityAndUltimate_HaveIndependentLocksAndLevelScaledCooldowns()
    {
        Learn("blink", PlayerUltimate, 2).Cooldowns = [20, 8];
        Learn("dash", PlayerAbility).Cooldowns = [3];
        session.SkillsDisabled = true;
        Assert.False(Activate(PlayerAbility));
        Assert.Contains("disabled", messages.Last());
        session.SkillsDisabled = false;
        session.UltimateBlocked = true;
        Assert.False(Activate());
        Assert.Contains("blocked", messages.Last());
        Assert.True(Activate(PlayerAbility));
        session.UltimateBlocked = false;
        Assert.True(Activate());
        now += 3;
        Assert.True(Activate(PlayerAbility));
        Assert.False(Activate());
        Assert.Contains("ready in", messages.Last());
        now += 5;
        Assert.True(Activate());
        Assert.Equal(new[] { ("dash", 3f), ("blink", 8f), ("dash", 3f), ("blink", 8f) }, timers);
        Assert.Equal(4, calls.Count);
        Assert.Equal(("blink", 2), calls.Last());
    }

    [Fact]
    public void MissingOrUnlearnedSkill_DoesNotScheduleNotifications()
    {
        Assert.False(Activate());
        Assert.Contains("does not have", messages.Last());
        Learn("blink", PlayerUltimate, 0).Cooldowns = [10];
        Assert.False(Activate());
        Assert.Contains("!spendskills", messages.Last());
        session.CurrentRaceKey = "removed";
        Assert.False(Activate());
        Assert.Empty(timers);
        Assert.Empty(calls);
    }

    [Fact]
    public void FailedActiveRoll_PreventsRetriesUntilCooldownEnds()
    {
        var skill = Learn("storm", PlayerUltimate, 2);
        skill.Chances = [100, 25];
        skill.Cooldowns = [10, 4];
        Assert.False(Activate());
        Assert.Contains("failed to activate", messages.Last());
        Assert.Equal(("storm", 4f), Assert.Single(timers));
        services.Roll.Value = 0.1;
        Assert.False(Activate());
        Assert.Empty(calls);
        now += 4;
        Assert.True(Activate());
        Assert.Equal(("storm", 2), Assert.Single(calls));
        Assert.Equal(2, timers.Count);
    }

    [Fact]
    public void RejectedPrimaryAction_StopsTrailingEffectsWithoutChargingCooldown()
    {
        var skill = Learn("dash", PlayerAbility);
        skill.Cooldowns = [5];
        skill.Actions.Insert(0, new() { Type = "reject" });
        Assert.False(Activate(PlayerAbility));
        Assert.Empty(calls);
        Assert.Empty(timers);
        Assert.False(session.IsOnCooldown("dash", out _));
        skill.Actions.RemoveAt(0);
        Assert.True(Activate(PlayerAbility));
        Assert.Single(calls);
        Assert.Single(timers);
    }

    [Fact]
    public void CustomHandler_OwnsItsChanceAndFailureDoesNotLockTheSkill()
    {
        var skill = Learn("spell", PlayerUltimate);
        skill.CustomHandler = "test_handler";
        skill.Chances = [0];
        skill.Cooldowns = [6];
        engine.RegisterHandler(new Handler(_ => throw new InvalidOperationException("broken spell")));
        Assert.False(Activate());
        Assert.Contains("broken spell", Assert.Single(services.Warnings));
        Assert.Empty(timers);
        int handled = 0;
        engine.RegisterHandler(new Handler(ctx => handled += ctx.SkillLevel));
        Assert.True(Activate());
        Assert.Equal(1, handled);
        Assert.Empty(calls);
        Assert.Equal(("spell", 6f), Assert.Single(timers));
    }

    [Theory]
    [InlineData(CsTeam.Terrorist, CsTeam.CounterTerrorist, 2, false, true)]
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, 2, false, false)]
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, 2, true, true)]
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, 1, true, false)]
    [InlineData(CsTeam.Spectator, CsTeam.Terrorist, 2, true, false)]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.None, 2, true, false)]
    public void CombatPair_RejectsSelfAndNonPlayersEvenInFreeForAll(
        CsTeam owner, CsTeam target, int targetSlot, bool ffa, bool expected)
        => Assert.Equal(expected, SkillHelpers.IsEnemyPair(1, owner, targetSlot, target, ffa));

    [Fact]
    public void Attacker_FiltersByWeaponLevelAndChanceBeforeCooldownAndHudPulse()
    {
        Learn("locked", PlayerAttacker, 0);
        Learn("other", PlayerKill);
        var skill = Learn("stab", PlayerAttacker, 3);
        skill.Weapons = ["knife"];
        skill.PrecomputeMetadata();
        skill.Chances = [25];
        skill.Cooldowns = [2];
        Dispatch(PlayerAttacker, "weapon_ak47");
        Dispatch(PlayerAttacker, "weapon_knife");
        Assert.Empty(calls);
        Assert.Empty(pulses);
        Assert.False(session.IsOnCooldown("stab", out _));
        services.Roll.Value = 0.1;
        Dispatch(PlayerAttacker, "weapon_bayonet");
        Dispatch(PlayerAttacker, "weapon_knife");
        Assert.Equal(("stab", 3), Assert.Single(calls));
        Assert.Equal((7, "test", "stab"), Assert.Single(pulses));
        now += 2;
        session.IsBot = true;
        Dispatch(PlayerAttacker, "knife");
        Assert.Equal(2, calls.Count);
        Assert.Single(pulses);
    }

    [Fact]
    public void Victim_SkillDamageCannotReflectButLethalSaveStillRuns()
    {
        Learn("reflect", PlayerVictim);
        var save = Learn("rescue", PlayerVictim);
        save.HasCheatDeath = true;
        save.Actions.Add(new() { Type = "save" });
        Learn("second_save", PlayerVictim).HasCheatDeath = true;
        services.Items["shield"] = new() { Key = "shield", Trigger = PlayerVictim, HasCheatDeath = true,
            Actions = [new() { Type = "record" }] };
        session.AddItemCount("shield");
        Dispatch(PlayerVictim, skillDamage: true);
        Assert.Empty(calls);
        Dispatch(PlayerVictim);
        Assert.Equal(("reflect", 1), Assert.Single(calls));
        var ctx = Dispatch(PlayerVictim, lethal: true, skillDamage: true);
        Assert.True(ctx.CancelDamage);
        Assert.Equal(2, calls.Count);
        Assert.Equal(("rescue", 1), calls.Last());
    }

    [Fact]
    public void StackedItems_RespectChanceTriggerAndDamageCancellation()
    {
        session.AddItemCount("missing");
        session.AddItemCount("ward", 3);
        var ward = new ItemDefinition { Key = "ward", Trigger = PlayerVictim, Chance = 0,
            Actions = [new() { Type = "record" }] };
        services.Items["ward"] = ward;
        Dispatch(PlayerVictim);
        ward.Chance = 100;
        Dispatch(PlayerKill);
        Dispatch(PlayerVictim, lethal: true);
        Assert.Empty(calls);
        Dispatch(PlayerVictim);
        Assert.Equal(3, calls.Count);
        Assert.All(calls, call => { Assert.Null(call.Key); Assert.Equal(1, call.Level); });
        ward.Actions.Add(new() { Type = "save" });
        Assert.True(Dispatch(PlayerVictim).CancelDamage);
        Assert.Equal(4, calls.Count);
    }

    [Fact]
    public void DisabledSkills_StillAllowDeathCleanupButNoInventoryEffects()
    {
        session.SkillsDisabled = true;
        Learn("cleanup", PlayerDeath);
        Learn("spawn", PlayerSpawn);
        services.Items["scroll"] = new() { Trigger = PlayerDeath, Actions = [new() { Type = "record" }] };
        session.AddItemCount("scroll");
        Dispatch(PlayerSpawn);
        Dispatch(PlayerDeath);
        Assert.Equal(("cleanup", 1), Assert.Single(calls));
        Assert.Empty(pulses);
    }

    [Fact]
    public void Spawn_CollectsOnlyActivatedSkillsAndDoesNotDoubleApplyItems()
    {
        Learn("hidden", PlayerSpawn).Actions = [new() { Type = "reject" }];
        Learn("visible", PlayerSpawn);
        services.Items["belt"] = new() { Trigger = PlayerSpawn, Actions = [new() { Type = "record" }] };
        session.AddItemCount("belt");
        var ctx = Dispatch(PlayerSpawn);
        Assert.True(ctx.SuppressGenericSpawnChat);
        Assert.Contains("visible", Assert.Single(ctx.SpawnSummaryEntries!));
        Assert.Equal(("visible", 1), Assert.Single(calls));
        Assert.Empty(pulses);
    }

    [Fact]
    public void HandlerException_DoesNotAbortRemainingSkillsOrPulseFailedSkill()
    {
        engine.RegisterHandler(new Handler(_ => throw new InvalidOperationException("handler error")));
        Learn("broken", PlayerKill).CustomHandler = "test_handler";
        Learn("partial", PlayerKill).Actions.Add(new() { Type = "fail" });
        Learn("working", PlayerKill);
        Dispatch(PlayerKill);
        Assert.Equal(2, services.Warnings.Count);
        Assert.Equal(2, calls.Count);
        Assert.Equal((7, "test", "working"), Assert.Single(pulses));
    }

    [Fact]
    public void Purchase_ReportsFullPartialAndTotalFailureAndPreservesReapplyFlags()
    {
        SkillContext? applied = null;
        engine.RegisterPrimitive(new Probe("capture", ctx => applied = ctx));
        var item = new ItemDefinition { Key = "belt", Trigger = PlayerSpawn };
        ItemActionResult Run() => engine.DispatchItem(null!, session, item, suppressChat: true, sameLife: true);
        Assert.Equal(ItemActionResult.FullSuccess, Run());
        item.Actions.Add(new() { Type = "unknown" });
        Assert.Equal(ItemActionResult.TotalFailure, Run());
        item.Actions.Add(new() { Type = "capture" });
        Assert.Equal(ItemActionResult.PartialFailure, Run());
        Assert.NotNull(applied);
        Assert.Equal("belt", applied.SpawnItemKey);
        Assert.True(applied.SameLifeReapply);
        Assert.True(applied.SuppressGenericSpawnChat);
        item.Actions = [new() { Type = "fail" }];
        Assert.Equal(ItemActionResult.TotalFailure, Run());
        Assert.Contains(services.Warnings, warning => warning.Contains("probe failed"));
    }

    [Fact]
    public void Lifecycle_RoutesEachActionListBeforeTheRaceHandler()
    {
        var order = new List<string>();
        engine.RegisterHandler(new Handler(ctx => order.Add("handler:" + ctx.Trigger)));
        var race = services.Race;
        race.CustomHandler = "test_handler";
        void AddStage(string key, List<SkillActionConfig> actions)
        {
            engine.RegisterPrimitive(new Probe(key, _ => order.Add(key)));
            actions.Add(new() { Type = key });
        }
        AddStage("spawn", race.SpawnActions);
        AddStage("death", race.DeathActions);
        AddStage("start", race.RoundStartActions);
        AddStage("end", race.RoundEndActions);
        engine.OnRoundStart();
        foreach (var trigger in new[] { PlayerRoundStart, PlayerSpawn, PlayerDeath, PlayerRoundEnd })
            engine.DispatchLifecycle(trigger, null!, session, race);
        engine.OnRoundEnd();
        engine.OnConfigReloaded();
        Assert.Equal(new[] { "start", "handler:PlayerRoundStart", "spawn", "handler:PlayerSpawn",
            "death", "handler:PlayerDeath", "end", "handler:PlayerRoundEnd" }, order);
        Assert.Empty(services.Warnings);
    }

    [Theory]
    [InlineData("death")]
    [InlineData("round end")]
    [InlineData("new round")]
    [InlineData("reload")]
    [InlineData("race switch")]
    [InlineData("skill reset")]
    [InlineData("cooldown extended")]
    public void StaleReadyChecks_DoNotSendTextOrSound(string change)
    {
        var skill = Learn("blink", PlayerUltimate);
        skill.Cooldowns = [5];
        Assert.True(Activate());
        var check = engine.CaptureReadyCheck(session.Slot, session.CurrentRaceKey, skill);
        now += 5;
        Assert.True(engine.TryResolveReady(check, session, out _));
        switch (change)
        {
            case "death": engine.CleanupPlayer(null!, session); break;
            case "round end": engine.OnRoundEnd(); break;
            case "new round": engine.OnRoundStart(); break;
            case "reload": engine.OnConfigReloaded(); break;
            case "race switch":
                session.CurrentRaceKey = "other";
                session.SetSkillLevel(skill.Key, 1);
                break;
            case "skill reset": session.SetSkillLevel(skill.Key, 0); break;
            case "cooldown extended": session.SetCooldown(skill.Key, 10); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        Assert.False(engine.TryResolveReady(check, session, out var decision));
        Assert.Equal(default, decision);
    }

    [Fact]
    public void ReadyCheck_AllowsTimerJitterAndRespectsUltimateSoundPreferences()
    {
        var ultimate = Learn("blink", PlayerUltimate);
        var ability = Learn("dash", PlayerAbility);
        session.UltimateNotifications = "chat";
        session.UltimateSounds = false;
        session.SetCooldown("blink", 3);
        var check = engine.CaptureReadyCheck(session.Slot, session.CurrentRaceKey, ultimate);
        Assert.False(engine.TryResolveReady(check, null, out _));
        Assert.False(engine.TryResolveReady(check, session, out _));
        now += 2.9f;
        Assert.True(engine.TryResolveReady(check, session, out var decision));
        Assert.Equal(new UltimateReadyDecision(false, true, false), decision);
        var other = engine.CaptureReadyCheck(session.Slot, session.CurrentRaceKey, ability);
        Assert.True(engine.TryResolveReady(other, session, out var abilityDecision));
        Assert.True(abilityDecision.PlaySound);
    }
}
