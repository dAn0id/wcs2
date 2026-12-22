using WCS2.Services;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public class SkillEffectTests
{
    [Fact]
    public void EveryWorkshopParticleIsInTheManifest()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var paths = SkillEffects.Resources.Concat(HumanRift.Resources).ToArray();
        Assert.Equal(20, paths.Distinct().Count());
        var hud = Path.Combine(root.FullName, "hud");
        Assert.Equal(Directory.GetFiles(Path.Combine(hud, "particles/wcs2"), "*.vpcf")
            .Select(f => Path.GetRelativePath(hud, f).Replace('\\', '/')).Order(), paths.Order());
        foreach (var path in paths)
        {
            var text = File.ReadAllText(Path.Combine(hud, path));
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
    public void OnlyTheThreeRequestedCuesAreQuieter()
    {
        foreach (var fx in Enum.GetValues<SkillFx>())
        {
            float expected = fx switch
            {
                SkillFx.Heal => 0.168f,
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
