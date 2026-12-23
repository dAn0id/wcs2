using WCS2.Services;
using WCS2.Skills.Primitives;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class SkillEffectTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(200, .75f)]
    [InlineData(400, .5f)]
    [InlineData(799, .00125f)]
    [InlineData(800, 0)]
    [InlineData(801, 0)]
    [InlineData(float.NaN, 0)]
    public void WorldCuesFadeAtEightHundredUnits(float distance, float expected)
    {
        Assert.Equal(expected, EffectsService.Attenuation(distance), 5);
        Assert.Equal(.348f * .6f * expected, EffectsService.ListenerVolume(.348f, .6f, false, false, distance), 5);
        Assert.Equal(0f, EffectsService.ListenerVolume(.348f, .6f, false, true, distance));
        Assert.Equal(.348f, EffectsService.ListenerVolume(.348f, 1, true, true, distance));
        Assert.Equal(0f, EffectsService.ListenerVolume(1f, 0, true, false, distance));
    }

    [Fact]
    public void VisibilityOptionsFilterOnlyWorldEffects()
    {
        Assert.Equal(0, EffectsService.VisualRange(0));
        Assert.Equal(450, EffectsService.VisualRange(1));
        Assert.Equal(1000, EffectsService.VisualRange(2));
        Assert.Equal(int.MaxValue, EffectsService.VisualRange(3));
    }

    [Fact]
    public void SkillTilePulsesOnUpgradeAndUltimateReadyOnly()
    {
        Assert.True(WCS2.Hud.SkillHud.ShouldFlash(3, 2, false, 0, 0));
        Assert.True(WCS2.Hud.SkillHud.ShouldFlash(3, 3, true, 0, 1));
        Assert.False(WCS2.Hud.SkillHud.ShouldFlash(3, 3, true, 0, 0));
        Assert.False(WCS2.Hud.SkillHud.ShouldFlash(3, 3, false, 0, 1));
        Assert.False(WCS2.Hud.SkillHud.ShouldFlash(0, 3, true, 0, 1));
    }

    [Fact]
    public void GroundSlam_WaitsForLandingAndCancelsBlockedOrTimedOutJumps()
    {
        bool airborne = false;
        Assert.Equal(GroundSlamPrimitive.Landing.Waiting, GroundSlamPrimitive.CheckLanding(true, 1, ref airborne));
        Assert.Equal(GroundSlamPrimitive.Landing.Cancel, GroundSlamPrimitive.CheckLanding(true, 4, ref airborne));
        Assert.Equal(GroundSlamPrimitive.Landing.Waiting, GroundSlamPrimitive.CheckLanding(false, 1, ref airborne));
        Assert.Equal(GroundSlamPrimitive.Landing.Waiting, GroundSlamPrimitive.CheckLanding(false, 12, ref airborne));
        Assert.Equal(GroundSlamPrimitive.Landing.Impact, GroundSlamPrimitive.CheckLanding(true, 13, ref airborne));
        Assert.Equal(GroundSlamPrimitive.Landing.Cancel, GroundSlamPrimitive.CheckLanding(true, 81, ref airborne));
    }

    [Theory]
    [InlineData(0, 400, 60)]
    [InlineData(200, 400, 37.5f)]
    [InlineData(400, 400, 15)]
    [InlineData(401, 400, 0)]
    [InlineData(0, 0, 0)]
    [InlineData(float.NaN, 400, 0)]
    public void GroundSlam_FallsOffToQuarterDamageAtEdge(float distance, float radius, float expected)
        => Assert.Equal(expected, GroundSlamPrimitive.DamageAt(60, distance, radius));

    [Fact]
    public void EveryWorkshopParticleIsInTheManifest()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var paths = SkillEffects.Resources.Concat(HumanRift.Resources).ToArray();
        Assert.Equal(84, paths.Distinct().Count());
        var hud = Path.Combine(root.FullName, "hud");
        Assert.Equal(Directory.GetFiles(Path.Combine(hud, "particles/wcs2"), "*.vpcf")
            .Select(f => Path.GetRelativePath(hud, f).Replace('\\', '/')).Order(), paths.Order());
        foreach (var path in paths)
        {
            var text = File.ReadAllText(Path.Combine(hud, path));
            foreach (System.Text.RegularExpressions.Match texture in System.Text.RegularExpressions.Regex.Matches(
                text, @"materials/wcs2/[a-z_0-9]+[.]vtex"))
            {
                var file = Path.Combine(hud, texture.Value);
                Assert.True(File.Exists(file), texture.Value);
                Assert.True(File.Exists(Path.ChangeExtension(file, ".png")), texture.Value);
            }
            Assert.Contains("C_OP_RenderSprites", text);
            Assert.Contains("C_OP_Decay", text);
            Assert.Contains("m_flEmissionDuration", text);
        }
    }

    [Fact]
    public void PreviewNamesMapOnlyToKnownResources()
    {
        foreach (var fx in Enum.GetValues<SkillFx>())
        {
            Assert.True(SkillEffects.TrySelect(fx.ToString().ToLowerInvariant(), out var actual));
            Assert.Equal(fx, actual);
            Assert.Contains(SkillEffects.Particle(fx), SkillEffects.Resources);
            if (SkillEffects.Sound(fx) is { } cue)
            {
                Assert.True(EffectsService.IsValidSoundEvent(cue));
                Assert.False(EffectsService.IsSoundFile(cue));
            }
        }
        foreach (var invalid in new[] { "0", "999", "fire,frost", "../fire", "" })
            Assert.False(SkillEffects.TrySelect(invalid, out _));
    }

    [Theory]
    [InlineData("entangling_roots", SkillFx.Roots)]
    [InlineData("frost_nova", SkillFx.Frost)]
    [InlineData("time_distortion", SkillFx.Rewind)]
    [InlineData("custom", null)]
    public void SharedFreezePrimitiveKeepsDistinctStyles(string key, SkillFx? expected) =>
        Assert.Equal(expected, SkillEffects.FreezeStyle(key));

    [Fact]
    public void PreserveMixForHealingFrostAndLightning()
    {
        foreach (var fx in Enum.GetValues<SkillFx>())
        {
            float expected = fx switch
            {
                SkillFx.Slam => .76f,
                SkillFx.Heal or SkillFx.Dressing => 0.168f,
                SkillFx.Strike or SkillFx.Frost => 0.348f,
                _ => 0.58f
            };
            Assert.Equal(expected, SkillEffects.Volume(fx), 5);
        }
    }

    [Theory]
    [InlineData(0.5f, 1)]
    [InlineData(0.75f, 2)]
    [InlineData(1f, 2)]
    [InlineData(1.25f, 3)]
    [InlineData(1.45f, 3)]
    [InlineData(1.65f, 4)]
    [InlineData(1.85f, 4)]
    [InlineData(2f, 4)]
    public void MonkPulsesCoverTheWholeDurationWithoutAnExtraBurst(float duration, int expectedBursts)
    {
        float total = 0, phase = 0;
        int bursts = 0;
        for (float elapsed = 0; elapsed <= duration; elapsed += 0.25f)
        {
            var timing = new SkillFxTiming(duration, elapsed, 0.25f);
            Assert.Equal(phase, SkillEffects.VortexPhase(timing, 0), 5);
            phase = SkillEffects.VortexPhase(timing, timing.Slice);
            if (SkillEffects.RefreshVortex(timing)) bursts++;
            total += timing.Slice;
        }
        Assert.Equal(expectedBursts, bursts);
        Assert.Equal(duration, total, 5);
        Assert.Equal(SkillEffects.VortexTurns(duration), phase, 5);
        Assert.False(SkillEffects.RefreshVortex(new(duration, duration, 0.25f)));
    }

    [Fact]
    public void TimedBurstsRespectRemainingTimeAndUntimedHitsKeepTheirLifetime()
    {
        Assert.Equal(1.5f, default(SkillFxTiming).Limit(1.5f));
        Assert.Equal(0.45f, new SkillFxTiming(1.45f, 1f).Limit(1.5f), 5);
        Assert.Equal(0f, new SkillFxTiming(2f, 2.25f).Limit(1.5f));
        Assert.Equal(0.6f, new SkillFxTiming(3f).Limit(0.6f));
    }


    [Fact]
    public void VortexTurnsInwardWhileRising()
    {
        for (int arm = 0; arm < 3; arm++)
        {
            var last = SkillEffects.Spiral(0, arm);
            for (int j = 1; j <= 12; j++)
            {
                var next = SkillEffects.Spiral(j / 12f, arm);
                Assert.True(next.X * next.X + next.Y * next.Y < last.X * last.X + last.Y * last.Y);
                Assert.True(next.Z > last.Z);
                Assert.True(last.X * next.Y - last.Y * next.X > 0);
                last = next;
            }
        }
    }
}
