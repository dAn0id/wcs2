using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Kill-recap HTML and spawn-summary formatting: attacker-controlled names
/// are HTML-encoded, weapon prefixes stripped, and the items line yields to
/// the Panorama item HUD when that already shows them.
/// </summary>
public sealed class KillRecapFormatterTests
{
    [Fact]
    public void BuildHtml_FullRecapWithHeadshotPrestigeAndSkillLine()
    {
        string html = KillRecapFormatter.BuildHtml(
            "Alice", "weapon_ak47", isHeadshot: true, "Barbarian",
            attackerLevel: 12, attackerPrestige: 2, attackerHp: 73,
            wcsBonusDamage: 25f, totalDamage: 100f, lastSkillSource: "Cleave");
        Assert.Contains("KILLED BY</b></font> <font color='#ffffff'><b>Alice</b>", html);
        Assert.Contains("(ak47)", html);
        Assert.Contains("[HS]", html);
        Assert.Contains("Barbarian Lv.12 ★2", html);
        Assert.Contains("HP: 73", html);
        Assert.Contains("WCS Skill Damage: +25 (25%) — Cleave", html);
    }

    [Fact]
    public void BuildHtml_EncodesAttackerRaceAndWeapon()
    {
        string html = KillRecapFormatter.BuildHtml(
            "<script>alert(1)</script>", "weapon_<b>knife</b>", isHeadshot: false,
            "Race <i>X</i>", 1, 0, 100, 0f, 0f, null);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("&lt;b&gt;knife&lt;/b&gt;", html);
        Assert.Contains("Race &lt;i&gt;X&lt;/i&gt; Lv.1", html);
        Assert.DoesNotContain("★", html);
        Assert.DoesNotContain("WCS Skill Damage", html);
    }

    [Fact]
    public void BuildHtml_MissingNameAndWeapon()
    {
        string html = KillRecapFormatter.BuildHtml(
            "  ", "", isHeadshot: true, "Unknown", 0, 0, 0, 0f, 0f, null);
        Assert.Contains("<b>Unknown</b>", html);
        Assert.Contains("[HS]", html); // headshot tag survives without weapon part
        Assert.DoesNotContain("()", html);
    }

    [Fact]
    public void BuildSkillLine_ShareCappedAt100Percent()
    {
        // Bonus can exceed recorded total (shield/armor): share clamps to 100.
        string line = KillRecapFormatter.BuildSkillLine(80f, 50f, null);
        Assert.Contains("+80 (100%)", line);
    }

    [Theory]
    [InlineData(false, true, 1, 0, false, true)]
    [InlineData(false, true, 0, 1, false, true)]
    [InlineData(false, true, 0, 0, true, true)]
    [InlineData(false, true, 0, 0, false, false)]
    [InlineData(true, true, 1, 1, true, false)]  // bot
    [InlineData(false, false, 1, 1, true, false)] // invalid
    public void ShouldScheduleSpawnSummary(bool isBot, bool isValid, int skills, int items,
        bool featured, bool expected)
        => Assert.Equal(expected, KillRecapFormatter.ShouldScheduleSpawnSummary(
            isBot, isValid, skills, items, featured));

    [Fact]
    public void ShouldShowSpawnSummaryItems_YieldsToPanoramaItemHud()
    {
        // HUD shows items: suppress chat line.
        Assert.False(KillRecapFormatter.ShouldShowSpawnSummaryItems(
            2, itemHudEnabled: true, sessionItemHudEnabled: true,
            hudFailed: false, hudReady: true, raceSkillCount: 4));
        // Any HUD precondition missing: chat line shows.
        Assert.True(KillRecapFormatter.ShouldShowSpawnSummaryItems(2, false, true, false, true, 4));
        Assert.True(KillRecapFormatter.ShouldShowSpawnSummaryItems(2, true, false, false, true, 4));
        Assert.True(KillRecapFormatter.ShouldShowSpawnSummaryItems(2, true, true, true, true, 4));
        Assert.True(KillRecapFormatter.ShouldShowSpawnSummaryItems(2, true, true, false, false, 4));
        Assert.True(KillRecapFormatter.ShouldShowSpawnSummaryItems(2, true, true, false, true, 0));
        // No items: never show.
        Assert.False(KillRecapFormatter.ShouldShowSpawnSummaryItems(0, false, false, false, false, 0));
    }

    [Fact]
    public void BuildSpawnSummaryLines_OrderAndEmptySections()
    {
        var lines = KillRecapFormatter.BuildSpawnSummaryLines(
            "Featured Race of the Week (+25% XP)", ["Cleave", "Rage"], ["Boots"], showItems: true);
        Assert.Equal(3, lines.Count);
        Assert.Contains("Featured Race of the Week", lines[0]);
        Assert.Contains("Skills:", lines[1]);
        Assert.Contains("Cleave, Rage", lines[1]);
        Assert.Contains("Items:", lines[2]);
        Assert.Contains("Boots", lines[2]);

        var suppressed = KillRecapFormatter.BuildSpawnSummaryLines(null, [], ["Boots"], showItems: false);
        Assert.Empty(suppressed);
    }
}
