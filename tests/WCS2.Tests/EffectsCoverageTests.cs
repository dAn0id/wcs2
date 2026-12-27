using System.Drawing;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

// EffectsService geometry/budget/timing logic, exercised through the internal
// timer/clock/beam/particle sinks (native entities cannot exist in tests).
public sealed class EffectsCoverageTests
{
    private sealed class Fx
    {
        public readonly List<(float X, float Y, float Z, float Ex, float Ey, float Ez, Color C, float W)> Beams = new();
        public readonly List<(float X, float Y, float Z, string R, float L)> Particles = new();
        public readonly List<(float Delay, Action Cb, TimerFlags? Flags)> Timers = new();
        public readonly EffectsService Service;
        public float Now = 100f;
        public bool BeamOk = true, ParticleOk = true;

        public Fx(WcsConfig? config = null)
        {
            Service = new EffectsService(config ?? new WcsConfig(),
                (delay, cb, flags) => { Timers.Add((delay, cb, flags)); return null; })
            {
                Clock = () => Now,
                BeamSink = (a, b, c, w) =>
                {
                    if (!BeamOk) return false;
                    Beams.Add((a.X, a.Y, a.Z, b.X, b.Y, b.Z, c, w));
                    return true;
                },
                ParticleSink = (p, r, l) =>
                {
                    if (!ParticleOk) return false;
                    Particles.Add((p.X, p.Y, p.Z, r, l));
                    return true;
                }
            };
        }

        public void FillBeams(int count)
        {
            for (int i = 0; i < count; i++)
                Service.DrawBeamPoints(new Vector(0, 0, 0), new Vector(1, 0, 0), Color.Red);
            Beams.Clear();
            Timers.Clear();
        }

        // Invoke one-shot timers once and repeat timers until their frames run out.
        public void DrainTimers()
        {
            var invoked = new HashSet<int>();
            for (int round = 0; round < 40; round++)
            {
                bool progressed = false;
                for (int i = 0; i < Timers.Count; i++)
                {
                    bool repeat = Timers[i].Flags?.HasFlag(TimerFlags.REPEAT) == true;
                    if (!repeat && !invoked.Add(i)) continue;
                    if (repeat && round >= 25) continue;
                    Timers[i].Cb();
                    progressed = true;
                }
                if (!progressed) break;
            }
        }
    }

    private static Vector V(float x, float y, float z) => new(x, y, z);

    [Fact]
    public void BeamPointsClampWidthAndLifeAndReleaseBudgetOnCleanup()
    {
        var fx = new Fx();
        fx.Service.DrawBeamPoints(V(0, 0, 0), V(10, 0, 5), Color.Red, width: 100f, duration: 99f);
        var beam = Assert.Single(fx.Beams);
        Assert.Equal(15f, beam.W);
        Assert.Equal((10f, 0f, 5f), (beam.Ex, beam.Ey, beam.Ez));
        Assert.Equal(1, fx.Service.ActiveBeamCount);
        Assert.Equal(3.0f, Assert.Single(fx.Timers).Delay);

        fx.Timers[0].Cb();
        Assert.Equal(0, fx.Service.ActiveBeamCount);

        fx.Service.DrawBeamPoints(V(0, 0, 0), V(1, 0, 0), Color.Red, width: 0f, duration: 0f);
        Assert.Equal(0.5f, fx.Beams[^1].W);
        Assert.Equal(0.1f, fx.Timers[^1].Delay);
    }

    [Fact]
    public void BeamPointsNullEndpointsAndFailedSpawnDoNotConsumeBudget()
    {
        var fx = new Fx();
        fx.Service.DrawBeamPoints(null!, V(1, 0, 0), Color.Red);
        fx.Service.DrawBeamPoints(V(0, 0, 0), null!, Color.Red);
        fx.BeamOk = false;
        fx.Service.DrawBeamPoints(V(0, 0, 0), V(1, 0, 0), Color.Red);
        Assert.Empty(fx.Beams);
        Assert.Equal(0, fx.Service.ActiveBeamCount);
        Assert.Empty(fx.Timers);
    }

    [Fact]
    public void BeamBudgetCapsAtTwoHundredAndMapStartResetsIt()
    {
        var fx = new Fx();
        fx.FillBeams(200);
        Assert.Equal(200, fx.Service.ActiveBeamCount);
        fx.Service.DrawBeamPoints(V(0, 0, 0), V(1, 0, 0), Color.Red);
        Assert.Empty(fx.Beams);

        fx.Service.OnMapStart();
        Assert.Equal(0, fx.Service.ActiveBeamCount);
        fx.Service.DrawBeamPoints(V(0, 0, 0), V(1, 0, 0), Color.Red);
        Assert.Single(fx.Beams);
    }

    [Fact]
    public void BeamRingClosesAndClampsSegments()
    {
        var fx = new Fx();
        fx.Service.DrawBeamRing(V(100, 50, 10), radius: 40f, Color.Blue, segments: 100, zOffset: 5f);
        Assert.Equal(16, fx.Beams.Count);
        Assert.Equal((140f, 50f, 15f), (fx.Beams[0].X, fx.Beams[0].Y, fx.Beams[0].Z));
        Assert.Equal(fx.Beams[0].X, fx.Beams[^1].Ex, 3);
        Assert.Equal(fx.Beams[0].Y, fx.Beams[^1].Ey, 3);
        Assert.Equal(16, fx.Service.ActiveBeamCount);

        fx.Service.DrawBeamRing(V(0, 0, 0), 10f, Color.Blue, segments: 1);
        Assert.Equal(16 + 6, fx.Beams.Count);

        fx.Service.DrawBeamRing(null!, 10f, Color.Blue);
        Assert.Equal(22, fx.Beams.Count);
    }

    [Fact]
    public void BeamRingShrinksToRemainingBudgetAndSkipsWhenTooSmall()
    {
        var fx = new Fx();
        fx.FillBeams(190);
        fx.Service.DrawBeamRing(V(0, 0, 0), 10f, Color.Blue, segments: 16);
        Assert.Equal(10, fx.Beams.Count);

        var fx2 = new Fx();
        fx2.FillBeams(197);
        fx2.Service.DrawBeamRing(V(0, 0, 0), 10f, Color.Blue, segments: 16);
        Assert.Empty(fx2.Beams);
    }

    [Fact]
    public void HelixStagesDoubleAndSingleStrand()
    {
        var fx = new Fx();
        fx.Service.DrawHelix(V(0, 0, 0), radius: 1f, height: 100f, Color.Red, Color.Blue);
        // Stage 0 immediately: 2 strands x 2 segments; radius clamped to 12.
        Assert.Equal(4, fx.Beams.Count);
        Assert.Equal(12f, fx.Beams[0].X, 3);
        Assert.Equal(8f, fx.Beams[0].Z, 3);
        Assert.Equal(Color.Red, fx.Beams[0].C);
        Assert.Equal(Color.Blue, fx.Beams[2].C);
        var stages = fx.Timers.Where(t => t.Delay is > 0.06f and < 0.3f).ToList();
        Assert.Equal(4, stages.Count);
        foreach (var stage in stages) stage.Cb();
        Assert.Equal(20, fx.Beams.Count);
        Assert.Equal(20, fx.Service.ActiveBeamCount);

        var single = new Fx();
        single.Service.DrawHelix(V(0, 0, 0), 50f, 100f, Color.Red, doubleHelix: false);
        Assert.Equal(3, single.Beams.Count);
        single.Service.DrawHelix(null!, 50f, 100f, Color.Red);
        Assert.Equal(3, single.Beams.Count);
    }

    [Fact]
    public void HelixWithExhaustedBudgetDrawsNothing()
    {
        var fx = new Fx();
        fx.FillBeams(200);
        fx.Service.DrawHelix(V(0, 0, 0), 50f, 100f, Color.Red);
        fx.DrainTimers();
        Assert.Empty(fx.Beams);
    }

    [Fact]
    public void ShockwaveWavesInterpolateRadiusAndScheduleLaterWaves()
    {
        var fx = new Fx();
        fx.Service.DrawShockwave(V(0, 0, 0), startRadius: 10f, endRadius: 200f, Color.Orange,
            waves: 99, waveInterval: 0.1f);
        // Wave 0 immediate with 10 segments (radius < 80); 4 more waves scheduled.
        Assert.Equal(10, fx.Beams.Count);
        var waves = fx.Timers.Where(t => t.Delay is > 0.09f and < 0.45f && Math.Abs(t.Delay * 10 - MathF.Round(t.Delay * 10)) < 0.01f).ToList();
        Assert.Equal(4, waves.Count);
        foreach (var wave in waves) wave.Cb();
        // Radii 57.5/105/152.5/200 -> segment counts 10/12/12/14.
        Assert.Equal(10 + 10 + 12 + 12 + 14, fx.Beams.Count);
        Assert.Equal(200f, fx.Beams.Max(b => MathF.Abs(b.X)), 1);

        fx.Service.DrawShockwave(null!, 10f, 100f, Color.Orange);
        Assert.Equal(58, fx.Beams.Count);
    }

    [Fact]
    public void JaggedLightningEndpointsJitterAndDegenerateCases()
    {
        var fx = new Fx();
        fx.Service.DrawJaggedLightning(V(0, 0, 0), V(0.5f, 0, 0), Color.White);
        Assert.Empty(fx.Beams);

        fx.Service.DrawJaggedLightning(V(0, 0, 0), V(100, 0, 0), Color.White, segments: 99, jitter: 0f);
        Assert.Equal(8, fx.Beams.Count);
        Assert.All(fx.Beams, b => Assert.Equal(0f, b.Y, 3));
        Assert.Equal((100f, 0f, 0f), (fx.Beams[^1].Ex, fx.Beams[^1].Ey, fx.Beams[^1].Ez));

        // Near-vertical bolt uses the alternate perpendicular basis.
        var vertical = new Fx();
        vertical.Service.DrawJaggedLightning(V(0, 0, 0), V(0, 0, 100), Color.White, segments: 1, jitter: 10f);
        Assert.Equal(2, vertical.Beams.Count);
        Assert.Equal(100f, vertical.Beams[^1].Ez, 3);

        fx.Service.DrawJaggedLightning(null!, V(1, 0, 0), Color.White);
        fx.Service.DrawJaggedLightning(V(0, 0, 0), null!, Color.White);
        Assert.Equal(8, fx.Beams.Count);
    }

    [Fact]
    public void CagePillarsClampAndShrinkUnderBudgetPressure()
    {
        var fx = new Fx();
        fx.Service.DrawCage(V(0, 0, 0), radius: 50f, height: 100f, Color.Green, pillars: 99);
        Assert.Equal(8 * 3, fx.Beams.Count);
        Assert.Equal(100f, fx.Beams.Max(b => b.Ez), 3);

        var tight = new Fx();
        tight.FillBeams(180);
        tight.Service.DrawCage(V(0, 0, 0), 50f, 100f, Color.Green, pillars: 8);
        Assert.Equal(6 * 3, tight.Beams.Count);

        var full = new Fx();
        full.FillBeams(192);
        full.Service.DrawCage(V(0, 0, 0), 50f, 100f, Color.Green, pillars: 4);
        Assert.Empty(full.Beams);
        full.Service.DrawCage(null!, 50f, 100f, Color.Green);
        Assert.Empty(full.Beams);
    }

    [Fact]
    public void PillarCoreRaysAndOptionalBaseRing()
    {
        var fx = new Fx();
        fx.Service.DrawPillar(V(0, 0, 0), radius: 40f, height: 10000f, Color.Gold, rays: 99);
        // Core + 6 rays + 10 ring segments; height clamped to 600.
        Assert.Equal(17, fx.Beams.Count);
        Assert.Equal(600f, fx.Beams[0].Ez, 3);

        var tight = new Fx();
        tight.FillBeams(194);
        tight.Service.DrawPillar(V(0, 0, 0), 40f, 100f, Color.Gold, rays: 4);
        // Only core + rays fit; ring dropped below 6 segments.
        Assert.Equal(5, tight.Beams.Count);

        var full = new Fx();
        full.FillBeams(196);
        full.Service.DrawPillar(V(0, 0, 0), 40f, 100f, Color.Gold, rays: 4);
        Assert.Empty(full.Beams);
        full.Service.DrawPillar(null!, 40f, 100f, Color.Gold);
        Assert.Empty(full.Beams);
    }

    [Fact]
    public void ParticleSpawnBudgetAndCleanup()
    {
        var fx = new Fx();
        fx.Service.SpawnParticle(V(1, 2, 3), "  ");
        Assert.Empty(fx.Particles);

        fx.Service.SpawnParticle("particles/wcs2/fire.vpcf", V(1, 2, 3), duration: 99f);
        var p = Assert.Single(fx.Particles);
        Assert.Equal((1f, 2f, 3f), (p.X, p.Y, p.Z));
        Assert.Equal(1, fx.Service.ActiveParticleCount);
        Assert.Equal(10f, Assert.Single(fx.Timers).Delay);
        fx.Timers[0].Cb();
        Assert.Equal(0, fx.Service.ActiveParticleCount);

        fx.ParticleOk = false;
        fx.Service.SpawnParticle(V(0, 0, 0), "particles/wcs2/fire.vpcf");
        Assert.Equal(0, fx.Service.ActiveParticleCount);
        Assert.Single(fx.Particles);
    }

    [Fact]
    public void TrySpawnBurstStatusesAndBudgetExhaustion()
    {
        var fx = new Fx();
        bool spawned = false;
        Assert.True(fx.Service.TrySpawnBurst(V(0, 0, 0), "a.vpcf", out string status, 1f, _ => spawned = true));
        Assert.True(spawned);
        Assert.Contains("active=True", status);

        fx.ParticleOk = false;
        Assert.False(fx.Service.TrySpawnBurst(V(0, 0, 0), "a.vpcf", out status));
        Assert.Equal("entity unavailable", status);

        fx.ParticleOk = true;
        for (int i = fx.Service.ActiveParticleCount; i < EffectsService.MaxConcurrentParticles; i++)
            fx.Service.SpawnParticle(V(0, 0, 0), "a.vpcf");
        Assert.Equal(EffectsService.MaxConcurrentParticles, fx.Service.ActiveParticleCount);
        Assert.False(fx.Service.TrySpawnBurst(V(0, 0, 0), "a.vpcf", out status));
        Assert.Equal("budget exhausted", status);
        int before = fx.Particles.Count;
        fx.Service.SpawnParticle(V(0, 0, 0), "a.vpcf");
        Assert.Equal(before, fx.Particles.Count);
    }

    [Fact]
    public void HumanRiftNeedsPrecacheAndTwoFreeSlots()
    {
        var fx = new Fx();
        Assert.False(fx.Service.TryHumanRift(V(0, 0, 0), V(100, 0, 0)));
        fx.Service.RiftPrecached = true;
        Assert.True(fx.Service.TryHumanRift(V(0, 0, 0), V(100, 0, 10)));
        Assert.Equal(4, fx.Particles.Count);
        Assert.Equal(58f, fx.Particles[0].Z); // arrival burst raised above ground
        Assert.Equal(8f, fx.Particles[1].Z);

        var tight = new Fx { };
        tight.Service.RiftPrecached = true;
        for (int i = 0; i < EffectsService.MaxConcurrentParticles - 2; i++)
            tight.Service.SpawnParticle(V(0, 0, 0), "a.vpcf");
        tight.Particles.Clear();
        Assert.True(tight.Service.TryHumanRift(V(0, 0, 0), V(100, 0, 0)));
        Assert.Equal(2, tight.Particles.Count); // glow/distort dropped at the cap

        var failing = new Fx();
        failing.Service.RiftPrecached = true;
        failing.ParticleOk = false;
        Assert.False(failing.Service.TryHumanRift(V(0, 0, 0), V(100, 0, 0)));
    }

    [Theory]
    [InlineData(float.NaN, 0f)]
    [InlineData(1f, float.NaN)]
    [InlineData(1f, 1f)]
    [InlineData(1f, 2f)]
    public void PlaySkillFxRejectsInvalidOrExpiredTiming(float duration, float elapsed)
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        fx.Service.PlaySkillFx(SkillFx.Fire, V(0, 0, 0), timing: new SkillFxTiming(duration, elapsed));
        Assert.Empty(fx.Particles);
        Assert.Empty(fx.Beams);
    }

    [Fact]
    public void PlaySkillFxWithoutPrecacheOrSpawnFailureDrawsNoSignature()
    {
        var fx = new Fx();
        fx.Service.PlaySkillFx(SkillFx.Slam, V(0, 0, 0));
        Assert.Empty(fx.Particles);
        Assert.Empty(fx.Beams);

        fx.Service.SkillFxPrecached = true;
        fx.ParticleOk = false;
        fx.Service.PlaySkillFx(SkillFx.Slam, V(0, 0, 0));
        Assert.Empty(fx.Beams);
    }

    [Theory]
    [InlineData(SkillFx.Bash, 80f)]
    [InlineData(SkillFx.Strike, 0f)]
    [InlineData(SkillFx.Snack, 76f)]
    [InlineData(SkillFx.Fire, 5f)]
    public void PlaySkillFxBurstHeightDependsOnEffect(SkillFx effect, float height)
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        fx.Service.PlaySkillFx(effect, V(10, 20, 30));
        Assert.Equal(30f + height, fx.Particles[0].Z);
        Assert.Equal(SkillEffects.Particle(effect), fx.Particles[0].R);
    }

    [Fact]
    public void EverySkillFxMotifRendersWithoutNativeEntities()
    {
        foreach (var effect in Enum.GetValues<SkillFx>())
        {
            var fx = new Fx();
            fx.Service.SkillFxPrecached = true;
            fx.Service.PlaySkillFx(effect, V(0, 0, 0),
                destination: V(120, 40, 20),
                history: new List<Vector> { V(10, 0, 0), V(20, 0, 0), V(30, 0, 0) },
                timing: new SkillFxTiming(2f, 0.5f, 0.25f));
            fx.DrainTimers();
            Assert.True(fx.Particles.Count >= 1, $"{effect} produced no particle");
        }
    }

    [Fact]
    public void SignatureMotifsHaveExpectedBeamCounts()
    {
        int BeamsFor(SkillFx effect)
        {
            var fx = new Fx();
            fx.Service.SkillFxPrecached = true;
            fx.Service.PlaySkillFx(effect, V(0, 0, 0));
            fx.DrainTimers();
            return fx.Beams.Count;
        }

        Assert.Equal(18, BeamsFor(SkillFx.Slam));   // 6 cracks x 3 segments
        Assert.Equal(16, BeamsFor(SkillFx.Dash));   // two 8-sided rings
        Assert.Equal(18, BeamsFor(SkillFx.Shield)); // two hex rings + 6 pillars
        Assert.Equal(30, BeamsFor(SkillFx.Guard));  // shield + crown ring + spokes
        Assert.Equal(2, BeamsFor(SkillFx.Dressing)); // plus sign
        Assert.True(BeamsFor(SkillFx.Clockwork) > 28); // ring + dome + animated hands
        var knives = new Fx();
        knives.Service.SkillFxPrecached = true;
        knives.Service.PlaySkillFx(SkillFx.Knives, V(0, 0, 0));
        var animate = knives.Timers.Single(t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true);
        for (int i = 0; i < 4; i++) animate.Cb();
        Assert.Equal(64, knives.Beams.Count); // 4 frames x 8 knives x 2 edges
    }

    [Fact]
    public void RootsRewindAndTrailEffectsAnimateOverTime()
    {
        var roots = new Fx();
        roots.Service.SkillFxPrecached = true;
        roots.Service.PlaySkillFx(SkillFx.Roots, V(0, 0, 0), timing: new SkillFxTiming(1.31f));
        var rootsTimer = roots.Timers.Single(t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true);
        for (int i = 0; i < 4; i++) rootsTimer.Cb();
        Assert.Equal(16, roots.Beams.Count); // 4 roots x 4 growth steps

        var rewind = new Fx();
        rewind.Service.SkillFxPrecached = true;
        rewind.Service.PlaySkillFx(SkillFx.Rewind, V(0, 0, 0),
            history: new List<Vector> { V(1, 0, 0), V(2, 0, 0), V(3, 0, 0) });
        int before = rewind.Particles.Count;
        var rewindTimer = rewind.Timers.Single(t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true);
        for (int i = 0; i < 3; i++) rewindTimer.Cb();
        Assert.Equal(before + 3, rewind.Particles.Count);

        var blood = new Fx();
        blood.Service.SkillFxPrecached = true;
        blood.Service.PlaySkillFx(SkillFx.Blood, V(0, 0, 0), destination: V(100, 0, 0));
        before = blood.Particles.Count;
        var bloodTimer = blood.Timers.Single(t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true);
        for (int i = 0; i < 4; i++) bloodTimer.Cb();
        Assert.Equal(before + 4, blood.Particles.Count);
        Assert.Equal(100f, blood.Particles[^1].X, 3);
    }

    [Fact]
    public void VortexSliceAndPreviewAnimate()
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        fx.Service.PlaySkillFx(SkillFx.Vortex, V(0, 0, 0), timing: new SkillFxTiming(0.6f, 0f, 0.25f));
        fx.DrainTimers();
        Assert.True(fx.Beams.Count > 0);
        Assert.True(fx.Particles.Count >= 1);

        var preview = new Fx();
        preview.Service.SkillFxPrecached = true;
        preview.Service.PreviewVortex(V(0, 0, 0), null!, duration: 1f);
        preview.DrainTimers();
        Assert.True(preview.Particles.Count >= 1);

        var shortPreview = new Fx();
        shortPreview.Service.SkillFxPrecached = true;
        shortPreview.Service.PreviewVortex(V(0, 0, 0), null!, duration: 0.2f);
        Assert.DoesNotContain(shortPreview.Timers, t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true
            && Math.Abs(t.Delay - 0.25f) < 0.001f);
    }

    [Fact]
    public void AnimateStopsQuietlyWhenAFrameThrows()
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        fx.Service.PlaySkillFx(SkillFx.Knives, V(0, 0, 0));
        fx.Service.BeamSink = (_, _, _, _) => throw new InvalidOperationException("boom");
        var animate = fx.Timers.Single(t => t.Flags?.HasFlag(TimerFlags.REPEAT) == true);
        animate.Cb(); // must not propagate
        animate.Cb();
    }

    [Fact]
    public void PlaySkillFxHexUsesFeathersAfterFirstPulseAndVortexDefaults()
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        fx.Service.PlaySkillFx(SkillFx.Hex, V(0, 0, 0), timing: new SkillFxTiming(2f, 0.5f));
        Assert.Equal("particles/wcs2/feathers.vpcf", fx.Particles[0].R);

        var vortex = new Fx();
        vortex.Service.SkillFxPrecached = true;
        vortex.Service.PlaySkillFx(SkillFx.Vortex, V(0, 0, 0));
        Assert.True(vortex.Particles.Count >= 1);
        vortex.DrainTimers();
        Assert.True(vortex.Beams.Count > 0);
    }

    [Fact]
    public void PartialBeamBudgetTruncatesHelixAndLightning()
    {
        var helix = new Fx();
        helix.FillBeams(199);
        helix.Service.DrawHelix(V(0, 0, 0), 50f, 100f, Color.Red);
        Assert.Single(helix.Beams);

        var bolt = new Fx();
        bolt.FillBeams(198);
        bolt.Service.DrawJaggedLightning(V(0, 0, 0), V(100, 0, 0), Color.White, segments: 8);
        Assert.Equal(2, bolt.Beams.Count);

        var ring = new Fx();
        ring.BeamOk = false;
        ring.Service.DrawBeamRing(V(0, 0, 0), 40f, Color.Blue);
        Assert.Equal(0, ring.Service.ActiveBeamCount);
        Assert.Empty(ring.Timers);
    }

    [Fact]
    public void PlaySkillFxWithBrokenListenerIsContained()
    {
        var fx = new Fx();
        fx.Service.SkillFxPrecached = true;
        var token = (CounterStrikeSharp.API.Core.CCSPlayerController)
            System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
                typeof(CounterStrikeSharp.API.Core.CCSPlayerController));
        fx.Service.PlaySkillFx(SkillFx.Fire, V(0, 0, 0), listener: token);
        Assert.Empty(fx.Particles);
    }

    [Fact]
    public void NullPlayerGuardsAreNoOps()
    {
        var fx = new Fx();
        fx.Service.SendFade(null!, Color.Red, 100, 100);
        Assert.False(fx.Service.TrySendShake(null!, 5f, 10f, 1f));
        fx.Service.SendShake(null!, 5f, 10f, 1f);
        fx.Service.PlaySound(null!, "Weapon_Taser.Hit");
        fx.Service.PlayNotificationSound(null!, "Weapon_Taser.Hit");
        fx.Service.EmitSound(null!, "Weapon_Taser.Hit");
        fx.Service.PlaySoundAll("bad;sound");
        fx.Service.PrintChat(null!, "hi");
        fx.Service.PrintCenter(null!, "hi");
        fx.Service.DrawPlayerTrail(null!, Color.Red, 1f);
        fx.Service.FilterVisuals(null!);
        fx.Service.ShowHealing(null!, 10);
        Assert.Empty(fx.Beams);
        Assert.Empty(fx.Particles);
    }

    [Fact]
    public void HealingCallbackAndConfigUpdate()
    {
        var fx = new Fx();
        (object?, int) healed = (null, 0);
        fx.Service.OnHealed = (player, amount) => healed = (player, amount);
        fx.Service.ShowHealing(null!, 25);
        Assert.Equal(25, healed.Item2);
        fx.Service.UpdateConfig(new WcsConfig { SkillSounds = false });
        fx.Service.OnMapStart();
        Assert.Equal(0, fx.Service.ActiveParticleCount);
    }

    [Theory]
    [InlineData("Weapon_Taser.Hit", true)]
    [InlineData("sounds/wcs2/cue-1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("play;quit", false)]
    [InlineData("two words", false)]
    [InlineData("quote\"x", false)]
    public void SoundEventAllowlist(string? sound, bool expected)
        => Assert.Equal(expected, EffectsService.IsValidSoundEvent(sound));

    [Fact]
    public void SoundEventLengthCap()
    {
        Assert.True(EffectsService.IsValidSoundEvent(new string('a', 192)));
        Assert.False(EffectsService.IsValidSoundEvent(new string('a', 193)));
    }

    [Theory]
    [InlineData("cue.vsnd", true)]
    [InlineData("cue.WAV", true)]
    [InlineData("a/b", true)]
    [InlineData("Weapon.Taser", false)]
    public void SoundFileDetection(string sound, bool expected)
        => Assert.Equal(expected, EffectsService.IsSoundFile(sound));

    [Theory]
    [InlineData("UIPanorama.click", true)]
    [InlineData("ui.click", true)]
    [InlineData("HudChat.Message", true)]
    [InlineData("Weapon.Taser", false)]
    public void UiSoundDetection(string sound, bool expected)
        => Assert.Equal(expected, EffectsService.IsUiSound(sound));

    [Fact]
    public void SkillGainHonorsConfigListenerAndClamps()
    {
        var config = new WcsConfig { SkillSounds = true, SkillSoundVolume = 50 };
        Assert.Equal(0.5f, EffectsService.SkillGain(config, null));
        Assert.Equal(0f, EffectsService.SkillGain(new WcsConfig { SkillSounds = false }, null));
        Assert.Equal(0f, EffectsService.SkillGain(config, new PlayerSession { SkillSounds = false }));
        Assert.Equal(0.25f, EffectsService.SkillGain(config,
            new PlayerSession { SkillSounds = true, SkillSoundVolume = 25 }));
        Assert.Equal(1f, EffectsService.SkillGain(config,
            new PlayerSession { SkillSounds = true, SkillSoundVolume = 250 }));
        Assert.Equal(0f, EffectsService.SkillGain(config,
            new PlayerSession { SkillSounds = true, SkillSoundVolume = -5 }));
    }

    [Fact]
    public void AttenuationAndListenerVolumeEdges()
    {
        Assert.Equal(0f, EffectsService.Attenuation(-1f));
        Assert.Equal(0f, EffectsService.Attenuation(float.PositiveInfinity));
        Assert.Equal(1f, EffectsService.Attenuation(0f));
        Assert.Equal(0f, EffectsService.ListenerVolume(1f, 1f, self: false, concealed: true, distance: 0f));
        Assert.Equal(1f, EffectsService.ListenerVolume(1f, 1f, self: true, concealed: true, distance: 5000f));
        Assert.False(EffectsService.IsParticleBudgetExhausted(63));
        Assert.True(EffectsService.IsParticleBudgetExhausted(64));
    }

    [Theory]
    [InlineData(SkillFx.Slam, 0.76f)]
    [InlineData(SkillFx.Strike, 0.58f * 0.60f)]
    [InlineData(SkillFx.Heal, 0.28f * 0.60f)]
    [InlineData(SkillFx.Fire, 0.58f)]
    public void SkillFxVolumes(SkillFx fx, float expected)
        => Assert.Equal(expected, SkillEffects.Volume(fx), 5);

    [Theory]
    [InlineData(SkillFx.Inferno, "Inferno.Fire.Ignite")]
    [InlineData(SkillFx.Quake, "Wood_Plank.Break")]
    [InlineData(SkillFx.Bolt, "Weapon_Taser.ChargeReady_Zap")]
    [InlineData(SkillFx.Fracture, "Glass.Break")]
    [InlineData(SkillFx.Spirit, "Player.BecomeGhost")]
    [InlineData(SkillFx.Dressing, "Healthshot.Success")]
    [InlineData(SkillFx.Lift, "Gloves.Swish")]
    [InlineData(SkillFx.Shadow, "Weapon_Knife.Swish.Gear.Quiet")]
    [InlineData(SkillFx.Revive, "UI.XP.LevelUp")]
    [InlineData(SkillFx.Rewind, "Player.GhostKnifeSwish")]
    [InlineData(SkillFx.Mana, null)]
    [InlineData(SkillFx.Haste, null)]
    public void SkillFxSoundMapping(SkillFx fx, string? expected)
        => Assert.Equal(expected, SkillEffects.Sound(fx));

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(0.6f, 1f)]
    [InlineData(1.2f, 2f)]
    [InlineData(3f, 5f)]
    [InlineData(100000f, 10000f)]
    public void VortexTurnsRoundAndClamp(float duration, float expected)
        => Assert.Equal(expected, SkillEffects.VortexTurns(duration));

    [Fact]
    public void VortexRefreshAndPhase()
    {
        Assert.True(SkillEffects.RefreshVortex(new SkillFxTiming(2f, 0f, 0.25f)));
        Assert.False(SkillEffects.RefreshVortex(new SkillFxTiming(2f, 0.25f, 0.25f)));
        Assert.True(SkillEffects.RefreshVortex(new SkillFxTiming(2f, 0.5f, 0.25f)));
        Assert.False(SkillEffects.RefreshVortex(new SkillFxTiming(1f, 1f, 0.25f)));
        Assert.Equal(0f, SkillEffects.VortexPhase(new SkillFxTiming(1.2f, 0f), 0f));
        Assert.Equal(2f, SkillEffects.VortexPhase(new SkillFxTiming(1.2f, 0.6f), 0.6f), 4);
        Assert.Equal(2f, SkillEffects.VortexPhase(new SkillFxTiming(1.2f, 5f), 5f), 4);
    }

    [Fact]
    public void SpiralEndpointsAndArms()
    {
        var start = SkillEffects.Spiral(0f, 0);
        Assert.Equal((92f, 0f, 6f), (start.X, start.Y, start.Z));
        var end = SkillEffects.Spiral(1f, 0);
        Assert.Equal(6f, end.X, 3);
        Assert.Equal(88f, end.Z, 3);
        var arm = SkillEffects.Spiral(0f, 1);
        Assert.Equal(-46f, arm.X, 3);
        Assert.True(arm.Y > 79f);
    }
}
