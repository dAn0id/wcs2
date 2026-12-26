using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
using WCS2.Skills;
using Xunit;
using static WCS2.Skills.SkillExecutionEngine;
using static WCS2.Skills.SkillTrigger;

namespace WCS2.Tests;

public sealed partial class SkillExecutionEngineTests
{
    // Opaque references only. All native operations go through the simulated world.
    private sealed class World(Services services) : DelayedPlayers(services)
    {
        private static CCSPlayerController Token() =>
            (CCSPlayerController)RuntimeHelpers.GetUninitializedObject(typeof(CCSPlayerController));

        public readonly CCSPlayerController Owner = Token(), Other = Token();
        public Identity OwnerId = new(7, 42, false), OtherId = new(8, 43, false);
        public bool Connected = true, OwnerAlive = true, OtherAlive = true, Hostile = true;
        public List<(float Delay, string Tag, Action Run)> Queue { get; } = [];

        public override Identity Capture(CCSPlayerController player) =>
            ReferenceEquals(player, Owner) ? OwnerId : OtherId;
        public override CCSPlayerController? Find(int slot) => slot == 7 ? (Connected ? Owner : null) : Other;
        public override bool Valid(CCSPlayerController player) => true;
        public override bool Alive(CCSPlayerController player) => ReferenceEquals(player, Owner) ? OwnerAlive : OtherAlive;
        public override bool Enemies(CCSPlayerController owner, CCSPlayerController target) => Hostile;
        public override void Schedule(CCSPlayerController owner, float delay, Action run, string tag) =>
            Queue.Add((delay, tag, run));
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("dead owner")]
    [InlineData("dead target")]
    [InlineData("ally")]
    [InlineData("new occupant")]
    [InlineData("bot")]
    [InlineData("replaced target")]
    [InlineData("disconnect")]
    [InlineData("missing session")]
    [InlineData("race switch")]
    [InlineData("round end")]
    [InlineData("new round")]
    [InlineData("exception")]
    public void DelayedHit_RevalidatesBothPlayersAndRestoresOriginalEvent(string scenario)
    {
        var world = new World(services);
        var runtime = new SkillExecutionEngine(services, world);
        services.LiveSession = session;
        SkillContext? applied = null;
        runtime.RegisterPrimitive(new Probe("record", c =>
        {
            if (scenario == "exception") throw new InvalidOperationException("delayed failure");
            applied = c;
        }));
        var hit = Learn("hit", PlayerAttacker, 3);
        hit.Actions[0].Delay = 1.5f;
        var ctx = new SkillContext
        {
            Owner = world.Owner, OwnerSession = session, Attacker = world.Owner, Victim = world.Other,
            Race = services.Race, Services = services, Trigger = PlayerAttacker,
            WeaponName = "ak47", DamageDealt = 14, IsHeadshot = true
        };
        runtime.DispatchEvent(ctx, PlayerAttacker);
        Assert.Null(applied);
        var timer = Assert.Single(world.Queue);
        Assert.Equal((1.5f, "action_hit_record"), (timer.Delay, timer.Tag));
        ctx.SkillLevel = 0;
        ctx.Skill = null;
        switch (scenario)
        {
            case "dead owner": world.OwnerAlive = false; break;
            case "dead target": world.OtherAlive = false; break;
            case "ally": world.Hostile = false; break;
            case "new occupant": world.OwnerId = new(7, 44, false); break;
            case "bot": world.OwnerId = new(7, 42, true); break;
            case "replaced target": world.OtherId = new(8, 99, false); break;
            case "disconnect": world.Connected = false; break;
            case "missing session": services.LiveSession = null; break;
            case "race switch": session.CurrentRaceKey = "other"; break;
            case "round end": runtime.OnRoundEnd(); break;
            case "new round": runtime.OnRoundStart(); break;
        }
        timer.Run();
        if (scenario == "normal")
        {
            Assert.NotNull(applied);
            Assert.Same(hit, applied.Skill);
            Assert.Same(world.Other, applied.Victim);
            Assert.Same(world.Owner, applied.Attacker);
            Assert.Equal(3, applied.SkillLevel);
            Assert.Equal("ak47", applied.WeaponName);
            Assert.Equal(14, applied.DamageDealt);
            Assert.True(applied.IsHeadshot);
        }
        else Assert.Null(applied);
        if (scenario == "exception")
            Assert.Contains(services.Warnings, w => w.Contains("delayed failure"));
        else Assert.Empty(services.Warnings);
    }

    [Fact]
    public void DelayedDeath_UsesMapScopedTimerAndAllowsDeadOwner()
    {
        var world = new World(services) { OwnerAlive = false };
        var runtime = new SkillExecutionEngine(services, world);
        services.LiveSession = session;
        runtime.RegisterPrimitive(new Probe("record", c => calls.Add((c.Skill?.Key, c.SkillLevel))));
        Learn("death", PlayerDeath).Actions[0].Delay = 2;
        runtime.DispatchEvent(new SkillContext
        {
            Owner = world.Owner, OwnerSession = session, Race = services.Race,
            Services = services, Trigger = PlayerDeath
        }, PlayerDeath);
        Assert.Empty(world.Queue);
        Assert.NotNull(services.DeathTimer);
        services.DeathTimer();
        Assert.Equal(("death", 1), Assert.Single(calls));
    }
}
