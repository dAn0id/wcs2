using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class WeeklyRotationTests
{
    private static readonly DateTimeOffset Monday = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
    private static RaceDefinition[] Races() =>
    [
        new() { Key = "human" }, new() { Key = "orc" }, new() { Key = "undead" },
        new() { Key = "locked", RequiredLevel = 10 },
        new() { Key = "team", RestrictTeam = 2 },
        new() { Key = "disabled", Enabled = false }
    ];

    [Fact]
    public void WeeklyRotationVisitsEveryEligibleRaceBeforeRepeatingAcrossNewYear()
    {
        var rules = new WeeklyRules
        {
            TimeZone = "UTC", TaskCount = 1, Required = 1, Reroll = false,
            Pool = [new("wins", "wins", 5, "Win 5 rounds", "rank", new WeeklyReward(Xp: 100))]
        };
        rules.Validate();
        var races = Races();
        var cycle = Enumerable.Range(0, 6)
            .Select(i => rules.Generate(Monday.AddDays(7 * i), races).Race).ToArray();

        Assert.Equal(new[] { "human", "orc", "undead" }, cycle[..3].Order());
        Assert.Equal(cycle[..3], cycle[3..]);
        Assert.Equal(cycle[0], rules.Generate(Monday.AddDays(7).AddTicks(-1), races.Reverse().ToArray()).Race);
    }

    [Fact]
    public void WeeklyRedrawAndPlayerRerollsStayWithinFeaturedRace()
    {
        var races = Races();
        var reward = new WeeklyReward(Xp: 100);
        WeeklyTask Task(string kind, string? race = null) =>
            new($"{race}_{kind}", kind, 5, kind, "rank", reward, race);
        var rules = new WeeklyRules
        {
            TaskCount = 1, Required = 1,
            Pool = [Task("rounds"), Task("wins"),
                .. races.SelectMany(r => new[] { Task("damage", r.Key), Task("kills", r.Key) })]
        };
        rules.Validate();
        var original = rules.Generate(Monday, races);
        var redraw = rules.Generate(Monday, races, revision: 1, previous: original.Race);
        Assert.NotEqual(original.Race, redraw.Race);

        foreach (var plan in new[] { original, redraw })
        {
            var picked = Assert.Single(plan.Tasks);
            Assert.Equal(plan.Race, picked.Race);
            Assert.Equal(3, plan.Reserves.Length);
            for (int i = 0; i < plan.Reserves.Length; i++)
            {
                var book = new WeeklyBook();
                book.Sync(plan);
                Assert.True(book.Record(plan, picked.Event));
                Assert.True(book.Reroll(plan, 0, (ulong)(plan.Reserves.Length + i)));
                var replacement = book.TaskAt(plan, 0);
                Assert.Equal(plan.Reserves[i].Id, replacement.Id);
                Assert.True(replacement.Race == null || replacement.Race == plan.Race);
                Assert.Equal(0, book.Counts[0]);
                Assert.False(book.Record(plan, picked.Event));
                Assert.True(book.Record(plan, replacement.Event));
                Assert.False(book.Reroll(plan, 0, 123));
            }
        }
    }
}
