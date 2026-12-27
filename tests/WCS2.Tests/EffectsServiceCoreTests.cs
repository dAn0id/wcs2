using System.Drawing;
using CounterStrikeSharp.API.Modules.Timers;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// EffectsService lifecycle cores behind the native entity paths: burst
// spawn verification/cleanup, particle budget accounting, entity cleanup
// isolation, and the fade/shake/sound/prop payload decisions.
public sealed class EffectsServiceCoreTests
{
    private sealed class Fx
    {
        public readonly List<(float Delay, Action Cb, TimerFlags? Flags)> Timers = new();
        public readonly EffectsService Service;

        public Fx() => Service = new EffectsService(new WcsConfig(),
            (delay, cb, flags) => { Timers.Add((delay, cb, flags)); return null; });
    }

    private sealed class FakeParticle
    {
        public bool Valid = true;
        public bool Active = true;
        public ulong Index = 7;
    }

    private sealed class BurstRun
    {
        public readonly List<string> Calls = new();
        public FakeParticle? Particle = new();
        public bool Ok;
        public string Status = "";

        public BurstRun Run(EffectsService svc, Action<FakeParticle>? spawn = null,
            Action<FakeParticle>? start = null, bool withOnSpawn = true)
        {
            Ok = svc.ExecuteBurst(
                create: () => { Calls.Add("create"); return Particle; },
                isValid: p => p.Valid,
                spawn: p => { Calls.Add("spawn"); spawn?.Invoke(p); },
                start: p => { Calls.Add("start"); start?.Invoke(p); },
                readState: p => (p.Active, p.Index),
                scheduleCleanup: _ => Calls.Add("cleanup"),
                remove: _ => Calls.Add("remove"),
                onSpawn: withOnSpawn ? _ => Calls.Add("onSpawn") : null,
                resource: "particles/test.vpcf",
                out Status);
            return this;
        }
    }

    [Fact]
    public void Burst_VerifiedActiveSchedulesCleanupAndReports()
    {
        var fx = new Fx();
        var run = new BurstRun().Run(fx.Service);
        Assert.True(run.Ok);
        Assert.Equal("active=True index=7", run.Status);
        Assert.Equal(new[] { "create", "spawn", "start", "cleanup", "onSpawn" }, run.Calls);
    }

    [Fact]
    public void Burst_MissingOrInvalidEntityIsUnavailable()
    {
        var fx = new Fx();
        var missing = new BurstRun { Particle = null }.Run(fx.Service);
        Assert.False(missing.Ok);
        Assert.Equal("entity unavailable", missing.Status);
        Assert.Equal(new[] { "create" }, missing.Calls);

        var invalid = new BurstRun { Particle = new FakeParticle { Valid = false } }.Run(fx.Service);
        Assert.False(invalid.Ok);
        Assert.Equal("entity unavailable", invalid.Status);
        Assert.DoesNotContain("spawn", invalid.Calls);
        Assert.DoesNotContain("remove", invalid.Calls); // already invalid, nothing to remove
    }

    [Fact]
    public void Burst_DyingDuringSpawnIsRemovedAndNeverStarted()
    {
        var fx = new Fx();
        var run = new BurstRun();
        // Entity becomes invalid in DispatchSpawn, then valid again by the
        // finally check is impossible natively; simulate death via spawn
        // flipping validity off and the remove path seeing it invalid.
        run.Run(fx.Service, spawn: p => p.Valid = false);
        Assert.False(run.Ok);
        Assert.Equal("entity unavailable", run.Status);
        Assert.DoesNotContain("start", run.Calls);
        Assert.DoesNotContain("cleanup", run.Calls);
    }

    [Theory]
    [InlineData(false, 7UL, "active=False index=7")]
    [InlineData(true, 0UL, "active=True index=0")]
    [InlineData(false, 0UL, "active=False index=0")]
    public void Burst_UnresolvedEffectIsRemovedWithoutBudget(bool active, ulong index, string status)
    {
        var fx = new Fx();
        var run = new BurstRun { Particle = new FakeParticle { Active = active, Index = index } }
            .Run(fx.Service);
        Assert.False(run.Ok);
        Assert.Equal(status, run.Status);
        Assert.Contains("remove", run.Calls);
        Assert.DoesNotContain("cleanup", run.Calls);
        Assert.DoesNotContain("onSpawn", run.Calls);
    }

    [Fact]
    public void Burst_ExceptionReportsSpawnErrorAndRemovesEntity()
    {
        var fx = new Fx();
        var run = new BurstRun().Run(fx.Service,
            start: _ => throw new InvalidOperationException("native boom"));
        Assert.False(run.Ok);
        Assert.Equal("spawn error (see server log)", run.Status);
        Assert.Contains("remove", run.Calls);
        Assert.DoesNotContain("cleanup", run.Calls);
    }

    [Fact]
    public void Burst_StatusFormatsIndexAsHex()
    {
        Assert.Equal("active=True index=1A", EffectsService.BurstStatus(true, 0x1A));
        Assert.Equal("active=False index=0", EffectsService.BurstStatus(false, 0));
    }

    [Fact]
    public void SpawnParticle_InvalidEntitySchedulesNoCleanup()
    {
        var calls = new List<string>();
        Assert.False(EffectsService.ExecuteSpawnParticle<FakeParticle>(
            create: () => null, isValid: p => p.Valid,
            spawn: _ => calls.Add("spawn"), scheduleCleanup: _ => calls.Add("cleanup")));
        Assert.False(EffectsService.ExecuteSpawnParticle(
            create: () => new FakeParticle { Valid = false }, isValid: p => p.Valid,
            spawn: _ => calls.Add("spawn"), scheduleCleanup: _ => calls.Add("cleanup")));
        Assert.Empty(calls);

        Assert.True(EffectsService.ExecuteSpawnParticle(
            create: () => new FakeParticle(), isValid: p => p.Valid,
            spawn: _ => calls.Add("spawn"), scheduleCleanup: _ => calls.Add("cleanup")));
        Assert.Equal(new[] { "spawn", "cleanup" }, calls);
    }

    [Fact]
    public void ParticleCleanup_ChargesBudgetImmediatelyAndReleasesOnTimer()
    {
        var fx = new Fx();
        var calls = new List<string>();
        fx.Service.ScheduleParticleCleanupCore(99f,
            untrack: () => calls.Add("untrack"),
            stopAndRemove: () => calls.Add("stop"));
        Assert.Equal(1, fx.Service.ActiveParticleCount);
        var timer = Assert.Single(fx.Timers);
        Assert.Equal(10f, timer.Delay); // lifetime clamped
        Assert.Equal(TimerFlags.STOP_ON_MAPCHANGE, timer.Flags);
        Assert.Empty(calls);

        timer.Cb();
        Assert.Equal(0, fx.Service.ActiveParticleCount);
        Assert.Equal(new[] { "untrack", "stop" }, calls);

        timer.Cb(); // a second fire must not drive the budget negative
        Assert.Equal(0, fx.Service.ActiveParticleCount);
    }

    [Fact]
    public void ParticleCleanup_StopFailureStillReleasesBudget()
    {
        var fx = new Fx();
        fx.Service.ScheduleParticleCleanupCore(0.01f,
            untrack: () => { },
            stopAndRemove: () => throw new InvalidOperationException("already removed"));
        Assert.Equal(0.2f, Assert.Single(fx.Timers).Delay); // lower clamp
        fx.Timers[0].Cb();
        Assert.Equal(0, fx.Service.ActiveParticleCount);
    }

    [Fact]
    public void EntityCleanup_IsolatesFailuresAndFloorsBudget()
    {
        var fx = new Fx();
        var removed = new List<int>();
        fx.Service.RunEntityCleanup(5, new Action[]
        {
            () => removed.Add(1),
            () => throw new InvalidOperationException("gone"),
            () => removed.Add(3)
        });
        Assert.Equal(new[] { 1, 3 }, removed);
        Assert.Equal(0, fx.Service.ActiveBeamCount);
    }

    [Fact]
    public void PlanFade_PacksRgbaLittleEndianAndClampsNegatives()
    {
        var (clr, duration, hold) = EffectsService.PlanFade(
            Color.FromArgb(0x80, 0x11, 0x22, 0x33), durationMs: -5, holdTimeMs: 250);
        Assert.Equal(unchecked((int)0x80332211), clr);
        Assert.Equal(0, duration);
        Assert.Equal(250, hold);
        Assert.Equal((0, 0, 0), EffectsService.PlanFade(Color.FromArgb(0, 0, 0, 0), 0, -1));
    }

    [Fact]
    public void PlanShake_ClampsToEngineBounds()
    {
        Assert.Equal((1f, 1f, 0.1f), EffectsService.PlanShake(0f, 0f, 0f));
        Assert.Equal((30f, 250f, 5f), EffectsService.PlanShake(100f, 1000f, 60f));
        Assert.Equal((5f, 40f, 0.5f), EffectsService.PlanShake(5f, 40f, 0.5f));
    }

    [Theory]
    [InlineData("sounds/skill.vsnd", false, "File")]
    [InlineData("UI.skill.vsnd", false, "File")] // file wins over UI prefix
    [InlineData("UIPanorama.click", false, "LocalUi")]
    [InlineData("UIPanorama.click", true, "None")] // never to bots
    [InlineData("HudChat.beep", true, "None")]
    [InlineData("Skill.Cast", false, "World")]
    [InlineData("Skill.Cast", true, "World")]
    public void RouteEmitSound_FileThenUiThenWorld(string sound, bool isBot, string expected)
        => Assert.Equal(expected, EffectsService.RouteEmitSound(sound, isBot).ToString());

    [Theory]
    [InlineData("Skill.Cast", true, true)]
    [InlineData("Skill.Cast", false, false)]
    [InlineData("UI.click", true, false)] // UI cues come from the controller
    public void LocalSoundUsesPawn_ExceptUiCues(string sound, bool pawnValid, bool expected)
        => Assert.Equal(expected, EffectsService.LocalSoundUsesPawn(sound, pawnValid));

    [Theory]
    [InlineData(0f, 0.05f)]
    [InlineData(0.5f, 0.5f)]
    [InlineData(2f, 1.0f)]
    public void ClampSoundVolume_Bounds(float volume, float expected)
        => Assert.Equal(expected, EffectsService.ClampSoundVolume(volume));

    [Fact]
    public void PlanProp_FallbackModelExplosiveHealthAndLifetime()
    {
        Assert.Equal(("barrel.vmdl", null, true),
            EffectsService.PlanProp("  ", "barrel.vmdl", explosive: false, lifetime: 30f));
        Assert.Equal(("custom.vmdl", 40, false),
            EffectsService.PlanProp("custom.vmdl", "barrel.vmdl", explosive: true, lifetime: 0f));
        Assert.Equal(("barrel.vmdl", 40, false),
            EffectsService.PlanProp(null, "barrel.vmdl", explosive: true, lifetime: -1f));
    }
}
