using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-37: Unit tests for per-(victim, attacker) damage recap aggregation and Kill Recap
/// skill-damage share HTML line formatting.
/// </summary>
public sealed class KillRecapSkillShareTests
{
    [Fact]
    public void BuildKillRecapSkillLine_ZeroSkillDamage_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, WcsPlugin.BuildKillRecapSkillLine(0f, 100f, "Chain Lightning"));
        Assert.Equal(string.Empty, WcsPlugin.BuildKillRecapSkillLine(0.4f, 100f, "Chain Lightning"));
        Assert.Equal(string.Empty, WcsPlugin.BuildKillRecapSkillLine(float.NaN, 100f, "Chain Lightning"));
    }

    [Fact]
    public void BuildKillRecapSkillLine_ShowsAmountPercentageAndEncodedSource()
    {
        string line = WcsPlugin.BuildKillRecapSkillLine(40f, 100f, "Chain Lightning");
        Assert.Contains("+40 (40%) — Chain Lightning", line);

        // Source with HTML characters is safely encoded; generic "wcs_skill" omitted
        string encoded = WcsPlugin.BuildKillRecapSkillLine(25f, 50f, "Frost <Nova>");
        Assert.Contains("+25 (50%) — Frost &lt;Nova&gt;", encoded);

        string generic = WcsPlugin.BuildKillRecapSkillLine(30f, 30f, "wcs_skill");
        Assert.Contains("+30 (100%)</font>", generic);
        Assert.DoesNotContain("wcs_skill", generic);
    }

    [Fact]
    public void AggregateDamageRecap_AccumulatesTotalSkillAndPreservesLastSource()
    {
        (float SkillDamage, float TotalDamage, string? LastSource) entry = (0f, 0f, null);

        // Weapon hit: 60 total, 0 skill
        entry = PlayerStateManager.AggregateDamageRecap(entry, addedSkillDamage: 0f, addedTotalDamage: 60f, sourceName: null);
        Assert.Equal(0f, entry.SkillDamage);
        Assert.Equal(60f, entry.TotalDamage);
        Assert.Null(entry.LastSource);

        // Synthetic skill hit: 40 total + 40 skill
        entry = PlayerStateManager.AggregateDamageRecap(entry, addedSkillDamage: 40f, addedTotalDamage: 40f, sourceName: "Chain Lightning");
        Assert.Equal(40f, entry.SkillDamage);
        Assert.Equal(100f, entry.TotalDamage);
        Assert.Equal("Chain Lightning", entry.LastSource);

        // Follow-up weapon hit without source preserves LastSource
        entry = PlayerStateManager.AggregateDamageRecap(entry, addedSkillDamage: 0f, addedTotalDamage: 20f, sourceName: null);
        Assert.Equal(40f, entry.SkillDamage);
        Assert.Equal(120f, entry.TotalDamage);
        Assert.Equal("Chain Lightning", entry.LastSource);
    }
}
