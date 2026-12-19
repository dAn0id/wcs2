using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-23: SpawnParticle is capped by a concurrent-particle budget analogous
/// to the existing beam budget, so effect-heavy rounds cannot flood entities.
/// </summary>
public sealed class ParticleBudgetTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(EffectsService.MaxConcurrentParticles - 1, false)]
    [InlineData(EffectsService.MaxConcurrentParticles, true)]
    [InlineData(EffectsService.MaxConcurrentParticles + 1, true)]
    public void IsParticleBudgetExhausted_OnlyAtOrAboveCap(int activeParticles, bool expected)
    {
        Assert.Equal(expected, EffectsService.IsParticleBudgetExhausted(activeParticles));
    }
}
