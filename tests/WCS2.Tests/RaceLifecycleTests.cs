using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using Xunit;
using static WCS2.Core.ProgressionService;

namespace WCS2.Tests;

public sealed class RaceLifecycleTests
{
    private readonly PlayerSession player = new() { IsLoaded = true, CooldownClock = () => 10 };
    private readonly RaceDefinition race = new()
    {
        Key = "custom", Name = "Custom", Skills = [
            new() { Key = "a", Name = "First", MaxLevel = 3 },
            new() { Key = "b", Name = "Second", MaxLevel = 2 },
            new() { Key = "ult", Name = "Ultimate", MaxLevel = 1, RequiredLevel = 6 }
        ]
    };

    [Fact]
    public void BundledRaces_EveryLevelConservesPointsAndLeadsToPrestige()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var config = Path.Combine(root.FullName, "src/WCS2/configs");
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(config);
        var races = registry.Races.Concat(registry.DisabledRaces).ToArray();
        Assert.NotEmpty(races);
        Assert.Equal(Directory.GetFiles(Path.Combine(config, "races"), "*.json").Length, races.Length);
        foreach (var definition in races)
        {
            SwitchRace(player, definition);
            int needed = definition.Skills.Sum(skill => skill.MaxLevel);
            Assert.True(needed > 0, definition.Key);
            for (int level = 1; level <= needed; level++)
            {
                if (level > 1) Assert.Equal(1, ApplyLevels(player, definition.MaxLevel, 1));
                AllocateEvenly(player, definition, out _);
                Assert.Equal(level, player.UnusedPoints + player.SkillLevels.Values.Sum());
                foreach (var skill in definition.Skills)
                    Assert.InRange(player.GetSkillLevel(skill.Key), 0, level < skill.RequiredLevel ? 0 : skill.MaxLevel);
                bool eligible = CanPrestige(player, definition, 1, out var reason, out _, out _, out _);
                Assert.True(eligible == (level == needed), $"{definition.Key} at {level}: {reason}");
            }

            var bar = Assert.IsType<SkillBarState>(SkillBarState.Capture(player, definition, 100));
            Assert.All(bar.Slots, slot => Assert.Equal(slot.MaxLevel, slot.Level));
            int total = player.TotalLevel;
            int bank = player.BankLevel;
            player.SetCooldown("ultimate", 30);
            player.PendingSkillReset = true;
            Assert.Equal((1, 10), ApplyPrestige(player, 10));
            Assert.Equal(bank + 10, player.BankLevel);
            Assert.Equal(total, player.TotalLevel);
            Assert.Equal(0, player.RaceLevel);
            Assert.Equal(0, player.UnusedPoints);
            Assert.Empty(player.SkillLevels);
            Assert.False(player.PendingSkillReset);
            Assert.False(player.IsOnCooldown("ultimate", out _));
            Assert.False(CanPrestige(player, definition, 1, out var blocked, out _, out _, out _));
            Assert.Contains("maximum earned", blocked);
        }
    }

    [Fact]
    public void ManualAndEvenSpending_RespectOrderLimitsAndUnlocks()
    {
        SwitchRace(player, race);
        Assert.False(TryAllocatePoint(player, race, "missing", out _));
        Assert.False(TryAllocatePoint(player, race, "ult", out var locked));
        Assert.Contains("requires", locked);
        Assert.True(TryAllocatePoint(player, race, "B", out _));
        Assert.False(TryAllocatePoint(player, race, "a", out _));
        Assert.Equal(0, AllocateEvenly(player, race, out _));
        ApplyLevels(player, 0, 2);
        Assert.Equal(2, AllocateEvenly(player, race, out var summary));
        Assert.Equal("First 2", summary);
        Assert.Equal(1, player.GetSkillLevel("b"));
        ApplyLevels(player, 0, 5);
        Assert.Equal(3, AllocateEvenly(player, race, out _));
        Assert.Equal(2, player.UnusedPoints);
        Assert.False(TryAllocatePoint(player, race, "a", out var maxed));
        Assert.Contains("max level", maxed);
        Assert.Equal(0, AllocateEvenly(player, race, out _));
        Assert.Equal(0, SkillBarState.Capture(player, race, 100)!.Unspent);
        player.CurrentProgress.GrantPrestige(3);
        Assert.True(CanPrestige(player, race, 1, out _, out var display, out var full, out var count));
        Assert.Equal(3, display);
        Assert.Equal(count, full);
        Assert.Equal((4, 0), ApplyPrestige(player, -1));
        Assert.Equal(0, player.BankLevel);
    }

    [Theory]
    [InlineData(0, 10, 4)]
    [InlineData(3, 10, 1)]
    [InlineData(2, 10, 0)]
    [InlineData(0, 2, 2)]
    [InlineData(0, 0, 0)]
    public void BankAll_AccountsForExistingSkillsUnusedPointsAndRaceCap(int cap, int balance, int expected)
    {
        SwitchRace(player, race);
        race.MaxLevel = cap;
        ApplyLevels(player, cap, 1);
        Assert.True(TryAllocatePoint(player, race, "a", out _));
        player.BankLevel = balance;
        var debit = DebitNeededBankLevels(player, race, out var message);
        Assert.NotEmpty(message);
        Assert.Equal(expected, debit);
        Assert.Equal(debit, ApplyLevels(player, cap, debit));
        Assert.Equal(balance - expected, player.BankLevel);
        Assert.Equal(1 + expected, player.UnusedPoints);
        Assert.Equal(0, DebitNeededBankLevels(player, race, out _));
        Assert.Equal(balance - expected, player.BankLevel);
    }

    [Fact]
    public void SwitchingAndResetting_PreservesOtherRaceAndCooldowns()
    {
        SwitchRace(player, race);
        Assert.True(TryAllocatePoint(player, race, "a", out _));
        var other = new RaceDefinition { Key = "other" };
        player.PendingRaceKey = other.Key;
        player.SetCooldown("a", 9);
        Assert.Null(SkillBarState.Capture(player, other, 100));
        SwitchRace(player, other);
        Assert.Null(player.PendingRaceKey);
        Assert.True(player.ShowRaceArrival);
        // Race cycling must not refund cooldowns (ultimate/ability spam exploit).
        Assert.True(player.IsOnCooldown("a", out float remaining));
        Assert.Equal(9, remaining);
        Assert.Equal(0, AllocateEvenly(player, other, out _));
        Assert.False(CanPrestige(player, other, 0, out _, out _, out _, out _));
        ApplyLevels(player, 0, 8);
        SwitchRace(player, race);
        Assert.True(player.IsOnCooldown("a", out _)); // still cooling down after cycling back
        Assert.Equal(1, player.GetSkillLevel("a"));
        Assert.Equal(new[] { race.Key, other.Key }, player.RecentRaceKeys);
        player.PendingSkillReset = true;
        player.ClearDirtyRaces();
        ResetAllocation(player);
        Assert.False(player.PendingSkillReset);
        Assert.Empty(player.SkillLevels);
        Assert.Equal(player.RaceLevel, player.UnusedPoints);
        Assert.Equal(9, player.GetOrPeekRaceProgress(other.Key).Level);
        Assert.Equal(race.Key, Assert.Single(player.ToDbRecords(true).Races).RaceKey);
    }
}
