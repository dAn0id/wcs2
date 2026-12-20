using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-78: wcs_set_level parsing, clamping and the deterministic point-balance
/// trim. Name matching (ambiguous/missing) is PlayerInfo.MatchNameIndices,
/// covered by AdminGrantCommandTests; the non-admin guard mirrors the other
/// wcs_* admin handlers in WcsPlugin.
/// </summary>
public sealed class AdminSetLevelCommandTests
{
    private static List<SkillDefinition> Skills() => new()
    {
        new() { Key = "vampiric_aura", RequiredLevel = 0, MaxLevel = 8 },
        new() { Key = "unholy_aura", RequiredLevel = 0, MaxLevel = 8 },
        new() { Key = "levitation", RequiredLevel = 0, MaxLevel = 8 },
        new() { Key = "suicide_bomber", RequiredLevel = 8, MaxLevel = 8 },
    };

    private static RaceProgress Progress(int level, int unused, params (string Key, int Points)[] skills)
    {
        var prog = new RaceProgress { RaceKey = "undead_scourge", Level = level, Xp = 55, Unused = unused, Prestige = 2 };
        foreach (var (key, points) in skills)
            prog.Skills[key] = points;
        return prog;
    }

    private static void AssertBalance(RaceProgress prog)
        => Assert.Equal(prog.Level, prog.Unused + prog.Skills.Values.Sum());

    [Fact]
    public void Parse_NameWithSpaces_LevelIsLastArgument()
    {
        Assert.True(AdminSetLevelCommand.TryParse(
            new[] { "John", "Doe", "20" }, out string query, out int level, out string error));
        Assert.Equal("John Doe", query);
        Assert.Equal(20, level);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void Parse_LevelZeroAllowed()
    {
        Assert.True(AdminSetLevelCommand.TryParse(
            new[] { "76561197960265728", "0" }, out _, out int level, out _));
        Assert.Equal(0, level);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("+5")]
    [InlineData("1.5")]
    [InlineData("abc")]
    [InlineData("99999999999999999999")]
    [InlineData("10001")] // above MaxRequestedLevel
    public void Parse_InvalidLevelsRejected(string rawLevel)
    {
        Assert.False(AdminSetLevelCommand.TryParse(
            new[] { "Daniel", rawLevel }, out _, out int level, out string error));
        Assert.Equal(0, level);
        Assert.Contains("Usage: wcs_set_level", error);
    }

    [Fact]
    public void Parse_MissingArgumentsRejected()
    {
        Assert.False(AdminSetLevelCommand.TryParse(
            new[] { "Daniel" }, out _, out _, out string error));
        Assert.Contains("Usage: wcs_set_level", error);
    }

    [Theory]
    [InlineData(20, 32, 20)]
    [InlineData(99, 32, 32)] // above race cap
    [InlineData(0, 32, 0)]
    [InlineData(5, 0, 0)]
    public void ClampLevel_ClampsToRaceCap(int requested, int cap, int expected)
        => Assert.Equal(expected, AdminSetLevelCommand.ClampLevel(requested, cap));

    [Fact]
    public void Apply_RaiseLevel_GrantsUnusedPointsAndZeroesXp()
    {
        var prog = Progress(level: 10, unused: 2, ("vampiric_aura", 8));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 20);

        Assert.Equal(0, removed);
        Assert.Equal(20, prog.Level);
        Assert.Equal(0, prog.Xp);
        Assert.Equal(12, prog.Unused);
        Assert.Equal(8, prog.Skills["vampiric_aura"]);
        Assert.Equal(2, prog.Prestige); // untouched
        AssertBalance(prog);
    }

    [Fact]
    public void Apply_LowerWithinUnused_KeepsSkills()
    {
        var prog = Progress(level: 20, unused: 12, ("vampiric_aura", 8));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 12);

        Assert.Equal(0, removed);
        Assert.Equal(4, prog.Unused);
        Assert.Equal(8, prog.Skills["vampiric_aura"]);
        AssertBalance(prog);
    }

    [Fact]
    public void Apply_LowerBelowSpent_TrimsLastDefinedSkillFirst()
    {
        var prog = Progress(level: 24, unused: 0,
            ("vampiric_aura", 8), ("unholy_aura", 8), ("levitation", 8));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 18);

        Assert.Equal(6, removed);
        Assert.Equal(8, prog.Skills["vampiric_aura"]);
        Assert.Equal(8, prog.Skills["unholy_aura"]);
        Assert.Equal(2, prog.Skills["levitation"]); // drained first (last defined)
        Assert.Equal(0, prog.Unused);
        AssertBalance(prog);
    }

    [Fact]
    public void Apply_LowerBelowRequiredLevel_RemovesGatedSkillFirst()
    {
        // suicide_bomber needs level 8; at level 5 it must go entirely, even
        // though the remaining budget could otherwise keep some of its points.
        var prog = Progress(level: 16, unused: 0, ("vampiric_aura", 8), ("suicide_bomber", 8));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 5);

        Assert.Equal(11, removed); // 8 gated + 3 from vampiric_aura
        Assert.False(prog.Skills.ContainsKey("suicide_bomber"));
        Assert.Equal(5, prog.Skills["vampiric_aura"]);
        AssertBalance(prog);
    }

    [Fact]
    public void Apply_SetToZero_ClearsAllPoints()
    {
        var prog = Progress(level: 16, unused: 0, ("vampiric_aura", 8), ("suicide_bomber", 8));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 0);

        Assert.Equal(16, removed);
        Assert.Empty(prog.Skills);
        Assert.Equal(0, prog.Unused);
        AssertBalance(prog);
    }

    [Fact]
    public void Apply_StaleSkillKeysRemovedFirst()
    {
        var prog = Progress(level: 10, unused: 0, ("vampiric_aura", 5), ("removed_skill", 5));

        int removed = AdminSetLevelCommand.ApplyToProgress(prog, Skills(), newLevel: 10);

        Assert.Equal(5, removed);
        Assert.False(prog.Skills.ContainsKey("removed_skill"));
        Assert.Equal(5, prog.Unused);
        AssertBalance(prog);
    }
}
