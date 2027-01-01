using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// EffectsService native-lifecycle cores: beam/particle/prop spawn ordering
// and failure isolation, fade/shake message containment, local sound
// routing, and the world-sound error path.
public sealed class EffectsServiceGapTests
{
    private sealed class FakeEntity
    {
        public bool Valid = true;
    }

    [Fact]
    public void ExecuteCreateBeam_InvalidEntityIsNeitherConfiguredNorTracked()
    {
        int configured = 0, tracked = 0;
        Assert.Null(EffectsService.ExecuteCreateBeam<FakeEntity>(2f,
            create: () => null, isValid: _ => true,
            configure: (_, _) => configured++, track: _ => tracked++));
        Assert.Null(EffectsService.ExecuteCreateBeam(2f,
            create: () => new FakeEntity { Valid = false }, isValid: e => e.Valid,
            configure: (_, _) => configured++, track: _ => tracked++));
        Assert.Equal(0, configured);
        Assert.Equal(0, tracked);
    }

    [Theory]
    [InlineData(0f, 0.5f)]
    [InlineData(2f, 2f)]
    [InlineData(100f, 15f)]
    public void ExecuteCreateBeam_ClampsWidthBeforeConfiguringAndTracks(
        float width, float expected)
    {
        var entity = new FakeEntity();
        float? configuredWidth = null;
        FakeEntity? tracked = null;
        var result = EffectsService.ExecuteCreateBeam(width,
            create: () => entity, isValid: e => e.Valid,
            configure: (_, w) => configuredWidth = w, track: e => tracked = e);
        Assert.Same(entity, result);
        Assert.Equal(expected, configuredWidth);
        Assert.Same(entity, tracked);
    }

    [Fact]
    public void ScheduleParticleCleanup_TracksImmediatelyUntracksAndStopsOnTimer()
    {
        var timers = new List<(float Delay, Action Cb)>();
        var service = new EffectsService(new WcsConfig(),
            (delay, cb, _) => { timers.Add((delay, cb)); return null; });
        var events = new List<string>();
        var particle = new FakeEntity();

        service.ScheduleParticleCleanup(particle, durationSeconds: 99f,
            track: _ => events.Add("track"),
            untrack: _ => events.Add("untrack"),
            stopAndRemove: _ => events.Add("stop"));

        Assert.Equal(["track"], events);
        Assert.Equal(1, service.ActiveParticleCount); // budget charged now
        Assert.Equal(10f, Assert.Single(timers).Delay); // clamped lifetime

        timers[0].Cb();
        Assert.Equal(["track", "untrack", "stop"], events);
        Assert.Equal(0, service.ActiveParticleCount);
    }

    private sealed class FakeMessage
    {
        public readonly List<string> Fields = new();
        public bool Sent;
    }

    [Fact]
    public void ExecuteSendFade_WritesPayloadInOrderAndSends()
    {
        var msg = new FakeMessage();
        bool ok = EffectsService.ExecuteSendFade(0x11223344, duration: 100, hold: 50, flags: 3,
            create: () => msg,
            setInt: (m, key, value) => m.Fields.Add($"{key}={value}"),
            send: m => m.Sent = true);
        Assert.True(ok);
        Assert.Equal(["duration=100", "hold_time=50", "flags=3", $"clr={0x11223344}"], msg.Fields);
        Assert.True(msg.Sent);
    }

    [Fact]
    public void ExecuteSendFade_UnavailableOrFailingMessageIsSilentNoOp()
    {
        Assert.False(EffectsService.ExecuteSendFade<FakeMessage>(0, 0, 0, 0,
            create: () => null, setInt: (_, _, _) => { }, send: _ => { }));
        Assert.False(EffectsService.ExecuteSendFade<FakeMessage>(0, 0, 0, 0,
            create: () => throw new InvalidOperationException("no message"),
            setInt: (_, _, _) => { }, send: _ => { }));
        var msg = new FakeMessage();
        Assert.False(EffectsService.ExecuteSendFade(0, 0, 0, 0,
            create: () => msg, setInt: (_, _, _) => { },
            send: _ => throw new InvalidOperationException("send failed")));
    }

    [Fact]
    public void ExecuteSendShake_WritesPayloadAndReportsSuccess()
    {
        var msg = new FakeMessage();
        bool ok = EffectsService.ExecuteSendShake(5f, 100f, 1f,
            create: () => msg,
            setUInt: (m, key, value) => m.Fields.Add($"{key}={value}"),
            setFloat: (m, key, value) => m.Fields.Add($"{key}={value}"),
            send: m => m.Sent = true,
            log: _ => Assert.Fail("must not log"));
        Assert.True(ok);
        Assert.Equal(["command=0", "amplitude=5", "frequency=100", "duration=1"], msg.Fields);
        Assert.True(msg.Sent);
    }

    [Fact]
    public void ExecuteSendShake_UnavailableIsFalseFailureIsLoggedOnce()
    {
        var logged = new List<Exception>();
        Assert.False(EffectsService.ExecuteSendShake<FakeMessage>(1, 1, 1,
            create: () => null, setUInt: (_, _, _) => { }, setFloat: (_, _, _) => { },
            send: _ => { }, log: logged.Add));
        Assert.Empty(logged); // unavailable message is not an error

        Assert.False(EffectsService.ExecuteSendShake(1, 1, 1,
            create: () => new FakeMessage(), setUInt: (_, _, _) => { },
            setFloat: (_, _, _) => { },
            send: _ => throw new InvalidOperationException("send failed"),
            log: logged.Add));
        Assert.Single(logged);
    }

    private sealed class EmitHarness
    {
        public readonly List<string> Events = new();
        public bool PawnEmits = true;
        public bool PawnThrows;

        public void Run(string sound, float volume = 1f, bool sink = false) =>
            EffectsService.ExecuteEmitRaw(sound, volume,
                sink: sink ? (s, v) => Events.Add($"sink:{s}:{v}") : null,
                playFile: command => Events.Add($"file:{command}"),
                emitFromPawn: () =>
                {
                    if (PawnThrows) throw new InvalidOperationException("emit failed");
                    if (PawnEmits) Events.Add("pawn");
                    return PawnEmits;
                },
                emitFromController: () => Events.Add("controller"),
                log: ex => Events.Add($"log:{ex.Message}"));
    }

    [Fact]
    public void ExecuteEmitRaw_MutedAndSinkShortCircuit()
    {
        var h = new EmitHarness();
        h.Run("Weapon_Taser.Hit", volume: 0f);
        h.Run("Weapon_Taser.Hit", volume: -1f);
        Assert.Empty(h.Events);
        h.Run("Weapon_Taser.Hit", volume: 0.5f, sink: true);
        Assert.Equal(["sink:Weapon_Taser.Hit:0.5"], h.Events);
    }

    [Fact]
    public void ExecuteEmitRaw_FilePlaysThroughConsoleNamedEventFromPawnOrController()
    {
        var h = new EmitHarness();
        h.Run("sounds/wcs2/hit.vsnd");
        Assert.Equal(["file:play sounds/wcs2/hit.vsnd"], h.Events);

        h.Events.Clear();
        h.Run("Weapon_Taser.Hit");
        Assert.Equal(["pawn"], h.Events);

        h.Events.Clear();
        h.PawnEmits = false; // no valid pawn / UI cue: controller emits
        h.Run("UI.Click");
        Assert.Equal(["controller"], h.Events);
    }

    [Fact]
    public void ExecuteEmitRaw_EmitFailureIsLoggedWithoutControllerRetry()
    {
        var h = new EmitHarness { PawnThrows = true };
        h.Run("Weapon_Taser.Hit");
        Assert.Equal(["log:emit failed"], h.Events);
    }

    private sealed class PropHarness
    {
        public readonly List<string> Events = new();
        public FakeEntity? Created = new();
        public (float Lifetime, Action Remove)? Scheduled;

        public FakeEntity? Run(bool explosive = true, bool hasOwner = true,
            float lifetime = 30f) =>
            EffectsService.ExecuteSpawnProp("models/barrel.vmdl", explosive,
                explosionDamage: 90f, explosionRadius: 220f, hasOwner, lifetime,
                create: () => Created,
                isValid: e => e.Valid,
                teleport: _ => Events.Add("teleport"),
                setExplosion: (_, dmg, radius) => Events.Add($"explode:{dmg}/{radius}"),
                dispatchSpawn: _ => Events.Add("spawn"),
                setHealth: (_, health) => Events.Add($"health:{health}"),
                bindOwner: _ => Events.Add("owner"),
                scheduleRemoval: (life, remove) => Scheduled = (life, remove),
                remove: _ => Events.Add("remove"));
    }

    [Fact]
    public void ExecuteSpawnProp_ExplosiveOrderingHealthAfterSpawn()
    {
        var h = new PropHarness();
        var prop = h.Run();
        Assert.Same(h.Created, prop);
        // Model arrives via spawn KeyValues (audit M4): no SetModel step,
        // teleport/health/owner all happen after DispatchSpawn.
        Assert.Equal(
            ["explode:90/220", "spawn", "teleport",
             $"health:{EffectsService.ExplosivePropHealth}", "owner"],
            h.Events);
        Assert.Equal(30f, h.Scheduled!.Value.Lifetime);

        h.Scheduled.Value.Remove(); // still valid at fire time: removed
        Assert.Equal("remove", h.Events[^1]);
    }

    [Fact]
    public void ExecuteSpawnProp_RemovalRechecksValidityAtFireTime()
    {
        var h = new PropHarness();
        h.Run();
        h.Created!.Valid = false; // map teardown removed it first
        h.Scheduled!.Value.Remove();
        Assert.DoesNotContain("remove", h.Events);
    }

    [Fact]
    public void ExecuteSpawnProp_PlainPropWithoutOwnerOrLifetimeSkipsOptionalSteps()
    {
        var h = new PropHarness();
        Assert.NotNull(h.Run(explosive: false, hasOwner: false, lifetime: 0f));
        Assert.Equal(["spawn", "teleport"], h.Events);
        Assert.Null(h.Scheduled); // stays until map end

        var negative = new PropHarness();
        negative.Run(explosive: false, hasOwner: false, lifetime: -5f);
        Assert.Null(negative.Scheduled);
    }

    [Fact]
    public void ExecuteSpawnProp_InvalidEntitySpawnsNothing()
    {
        var missing = new PropHarness { Created = null };
        Assert.Null(missing.Run());
        Assert.Empty(missing.Events);
        Assert.Null(missing.Scheduled);

        var invalid = new PropHarness { Created = new FakeEntity { Valid = false } };
        Assert.Null(invalid.Run());
        Assert.Empty(invalid.Events);
    }

    [Fact]
    public void EmitSound_WorldEmitFailureIsLoggedNotPropagated()
    {
        var world = new FakeSkillWorld { EntityOriginThrows = true };
        var log = new CapturingHttpLogger();
        var service = new EffectsService(new WcsConfig(), timerFactory: null, logger: log)
        {
            World = world
        };
        service.EmitSound(world.Owner, "Weapon_Taser.Hit");
        Assert.True(log.Contains("Unable to emit sound"));
    }
}
