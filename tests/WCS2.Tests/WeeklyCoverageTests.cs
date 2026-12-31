using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Boundary/error-path coverage for the 3.9 weekly challenge logic that the
/// menu-level WeeklyTests do not reach: event eligibility decisions
/// (WeeklyEvents), the payout ledger (WeeklyBook), rule validation and draw
/// generation (WeeklyRules), persistence/retry behaviour (WeeklyCalendar)
/// and HUD capture/position cycling. Shared builders live in
/// <see cref="WeeklyFixtures"/>.
/// </summary>
internal static class WeeklyFixtures
{
    internal static readonly DateOnly Monday = new(2026, 12, 28);

    internal static WeeklyTask Task(string ev, int goal = 2, WeeklyReward? reward = null,
        string? race = null, string? hud = null, string? id = null)
        => new(id ?? ev, ev, goal, ev + " label", "rank", reward ?? new WeeklyReward(Points: 10), race, hud);

    internal static WeeklyPlan Plan(WeeklyTask[] tasks, WeeklyTask[]? reserves = null, int required = 1,
        DateOnly? start = null, int revision = 0, string race = "human", int window = 10,
        WeeklyReward? bonus = null, bool countBots = true)
        => new(start ?? Monday, race, "Human", countBots, required, window,
            bonus ?? new WeeklyReward(Points: 50), tasks, reserves ?? [],
            new DateTimeOffset(2027, 1, 4, 0, 0, 0, TimeSpan.Zero), revision);

    internal static (PlayerSession Session, WeeklyBook Book, RaceDefinition Race) Player(
        WeeklyPlan plan, int maxLevel = 0)
    {
        var book = new WeeklyBook();
        book.Sync(plan);
        var session = new PlayerSession
        {
            SteamId = 42, IsLoaded = true, CurrentRaceKey = plan.Race, Weekly = book
        };
        return (session, book, new RaceDefinition { Key = plan.Race, Name = "Human", MaxLevel = maxLevel });
    }

    internal static void Complete(WeeklyBook book, WeeklyPlan plan, int index)
        => book.Record(plan, book.TaskAt(plan, index).Event, book.TaskAt(plan, index).Goal);
}

public sealed class WeeklyEventRulesTests
{
    [Theory]
    [InlineData(false, 1, true)]
    [InlineData(true, 0, true)]
    [InlineData(true, 1, false)]
    public void BlockedEventSkipsNativeFields(bool round, int amount, bool valid)
    {
        int validityReads = 0;
        Assert.False(WeeklyEventRules.EligiblePlayer(round, amount, new object(),
            _ => { validityReads++; return valid; },
            _ => throw new InvalidOperationException("bot read"),
            _ => throw new InvalidOperationException("HLTV read"),
            _ => throw new InvalidOperationException("team read")));
        Assert.Equal(round && amount > 0 ? 1 : 0, validityReads);
    }

    [Theory]
    [InlineData(CsTeam.Terrorist, true)]
    [InlineData(CsTeam.CounterTerrorist, true)]
    [InlineData(CsTeam.Spectator, false)]
    [InlineData(CsTeam.None, false)]
    public void SpawnEligibility_OnlyPlayableTeams(CsTeam team, bool expected)
        => Assert.Equal(expected, WeeklyEventRules.EligiblePlayer(true, 1, team,
            _ => true, _ => false, _ => false, t => t));

    [Fact]
    public void RoundEndEvents_WinnerLoserAndDeadCombinations()
    {
        Assert.Equal(new[] { "rounds", "wins", "win_alive", "survived" },
            WeeklyEventRules.RoundEndEvents(true, false, CsTeam.Terrorist, CsTeam.Terrorist, alive: true));
        Assert.Equal(new[] { "rounds", "wins" },
            WeeklyEventRules.RoundEndEvents(true, false, CsTeam.Terrorist, CsTeam.Terrorist, alive: false));
        Assert.Equal(new[] { "rounds", "survived" },
            WeeklyEventRules.RoundEndEvents(true, false, CsTeam.CounterTerrorist, CsTeam.Terrorist, alive: true));
        Assert.Equal(new[] { "rounds" },
            WeeklyEventRules.RoundEndEvents(true, false, CsTeam.CounterTerrorist, CsTeam.Terrorist, alive: false));
    }

    [Theory]
    [InlineData(false, false, CsTeam.Terrorist)] // no live round
    [InlineData(true, true, CsTeam.Terrorist)] // warmup round end
    [InlineData(true, false, CsTeam.None)] // draw / no winner
    [InlineData(true, false, CsTeam.Spectator)]
    public void RoundEndEvents_NothingWithoutDecidedLiveRound(bool round, bool warmup, CsTeam winner)
        => Assert.Empty(WeeklyEventRules.RoundEndEvents(round, warmup, winner, CsTeam.Terrorist, alive: true));

    [Theory]
    [InlineData(SkillTrigger.PlayerAttacker, 1)]
    [InlineData(SkillTrigger.PlayerKill, 1)]
    [InlineData(SkillTrigger.PlayerVictim, 2)]
    [InlineData(SkillTrigger.PlayerDeath, 2)]
    [InlineData(SkillTrigger.PlayerAbility, 0)]
    [InlineData(SkillTrigger.PlayerUltimate, 0)]
    [InlineData(SkillTrigger.PlayerSpawn, 0)]
    [InlineData(SkillTrigger.PlayerRoundStart, 0)]
    [InlineData(SkillTrigger.PlayerRoundEnd, 0)]
    [InlineData(SkillTrigger.PlayerBuy, 0)]
    public void SkillOpponent_JudgedAgainstTheOtherParty(SkillTrigger trigger, int expected)
        => Assert.Equal(expected, (int)WeeklyEventRules.SkillOpponent(trigger));

    [Fact]
    public void SkillCounts_AbilityNeedsNoOpponent_CombatTriggersDo()
    {
        Assert.True(WeeklyEventRules.SkillCounts(true, true, true, SkillTrigger.PlayerAbility, hasOpponent: false));
        Assert.True(WeeklyEventRules.SkillCounts(true, true, true, SkillTrigger.PlayerUltimate, hasOpponent: false));
        Assert.True(WeeklyEventRules.SkillCounts(true, true, true, SkillTrigger.PlayerAttacker, hasOpponent: true));
        Assert.False(WeeklyEventRules.SkillCounts(true, true, true, SkillTrigger.PlayerAttacker, hasOpponent: false));
        Assert.False(WeeklyEventRules.SkillCounts(true, true, true, SkillTrigger.PlayerSpawn, hasOpponent: false));
        // Guards dominate even a countable trigger.
        Assert.False(WeeklyEventRules.SkillCounts(false, true, true, SkillTrigger.PlayerAbility, false));
        Assert.False(WeeklyEventRules.SkillCounts(true, false, true, SkillTrigger.PlayerAbility, false));
        Assert.False(WeeklyEventRules.SkillCounts(true, true, false, SkillTrigger.PlayerAbility, false));
    }

    [Fact]
    public void EventGate_EveryGuardMustPass()
    {
        bool Gate(bool round = true, int amount = 1, bool valid = true, bool bot = false, bool hltv = false,
            CsTeam team = CsTeam.Terrorist, bool loaded = true, bool sessionBot = false, ulong steam = 42,
            bool race = true, bool book = true)
            => WeeklyEventRules.EligiblePlayer(round, amount, team, _ => valid, _ => bot, _ => hltv, t => t)
                && WeeklyEventRules.SessionCounts(loaded, sessionBot, steam)
                && WeeklyEventRules.TrackerActive(race, book);

        Assert.True(Gate());
        Assert.True(Gate(team: CsTeam.CounterTerrorist, amount: 100));
        Assert.False(Gate(round: false));
        Assert.False(Gate(amount: 0));
        Assert.False(Gate(amount: -5));
        Assert.False(Gate(valid: false));
        Assert.False(Gate(bot: true));
        Assert.False(Gate(hltv: true));
        Assert.False(Gate(team: CsTeam.Spectator));
        Assert.False(Gate(loaded: false));
        Assert.False(Gate(sessionBot: true));
        Assert.False(Gate(steam: 0));
        Assert.False(Gate(race: false)); // paused tracker on another race
        Assert.False(Gate(book: false)); // unreadable ledger never earns
    }

    [Fact]
    public void VictimCounts_BotAndTeamRules()
    {
        bool Counts(bool valid = true, bool hltv = false, bool sameSlot = false, bool bot = false,
            bool countBots = false, bool ffa = false, bool sameTeam = false)
            => WeeklyEventRules.VictimCounts(valid, hltv, sameSlot, bot, countBots, ffa, sameTeam);

        Assert.True(Counts());
        Assert.False(Counts(bot: true)); // bot victim, bots do not count
        Assert.True(Counts(bot: true, countBots: true));
        Assert.False(Counts(sameTeam: true)); // team kill
        Assert.True(Counts(sameTeam: true, ffa: true));
        Assert.False(Counts(sameSlot: true)); // suicide / self damage
        Assert.False(Counts(valid: false));
        Assert.False(Counts(hltv: true, countBots: true));
    }

    [Fact]
    public void HasEligibleOpponent_VictimlessEventsNeedRealOpposition()
    {
        (bool, CsTeam)[] selfOnly = [(true, CsTeam.Terrorist)];
        (bool, CsTeam)[] teammate = [(true, CsTeam.Terrorist), (false, CsTeam.Terrorist)];
        (bool, CsTeam)[] enemy = [(true, CsTeam.Terrorist), (false, CsTeam.CounterTerrorist)];

        Assert.True(WeeklyEventRules.HasEligibleOpponent(countBots: true, ffa: false, CsTeam.Terrorist, []));
        Assert.False(WeeklyEventRules.HasEligibleOpponent(false, false, CsTeam.Terrorist, []));
        Assert.False(WeeklyEventRules.HasEligibleOpponent(false, false, CsTeam.Terrorist, selfOnly));
        Assert.False(WeeklyEventRules.HasEligibleOpponent(false, false, CsTeam.Terrorist, teammate));
        Assert.True(WeeklyEventRules.HasEligibleOpponent(false, ffa: true, CsTeam.Terrorist, teammate));
        Assert.True(WeeklyEventRules.HasEligibleOpponent(false, false, CsTeam.Terrorist, enemy));
    }

    [Theory]
    [InlineData("ak47", false, new[] { "kills" })]
    [InlineData("ak47", true, new[] { "kills", "headshots" })]
    [InlineData("knife", false, new[] { "kills", "knife" })]
    [InlineData("weapon_knife_karambit", true, new[] { "kills", "headshots", "knife" })]
    [InlineData("bayonet", false, new[] { "kills", "knife" })]
    [InlineData("hegrenade", false, new[] { "kills", "grenade" })]
    [InlineData("weapon_hegrenade", false, new[] { "kills" })] // event weapon name is exact
    [InlineData("molotov", true, new[] { "kills", "headshots" })]
    [InlineData("", false, new[] { "kills" })]
    public void KillEvents_DerivedFromWeaponAndHeadshot(string weapon, bool headshot, string[] expected)
        => Assert.Equal(expected, WeeklyEventRules.KillEvents(weapon, headshot));

    [Fact]
    public void DeathAndAssistCounts()
    {
        Assert.True(WeeklyEventRules.DeathCounts(true, false, ffa: false, sameTeam: false));
        Assert.False(WeeklyEventRules.DeathCounts(false, false, false, false)); // world death
        Assert.False(WeeklyEventRules.DeathCounts(true, true, true, false)); // suicide
        Assert.False(WeeklyEventRules.DeathCounts(true, false, false, sameTeam: true));
        Assert.True(WeeklyEventRules.DeathCounts(true, false, ffa: true, sameTeam: true));

        Assert.True(WeeklyEventRules.AssistCounts(true, sameAsAttacker: false));
        Assert.False(WeeklyEventRules.AssistCounts(true, sameAsAttacker: true));
        Assert.False(WeeklyEventRules.AssistCounts(false, sameAsAttacker: false));
    }
}

public sealed class WeeklyBookCoverageTests
{
    private static WeeklyPlan TwoTasks(int required = 2) => WeeklyFixtures.Plan(
        [WeeklyFixtures.Task("kills", 3), WeeklyFixtures.Task("wins", 2)], required: required);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Parse_EmptyLedgerIsFreshAndValid(string? json)
    {
        var book = WeeklyBook.Parse(json);
        Assert.True(book.Valid);
        Assert.Equal("", book.Serialize()); // untouched book persists as empty
        Assert.Equal(-1, book.Rerolled);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("{\"Counts\":[1,2,3,4,5,6,7]}")] // more slots than a plan can have
    [InlineData("{\"History\":null}")]
    [InlineData("{\"Counts\":null}")]
    public void Parse_UnreadableLedgerStaysInvalidAndRoundTripsVerbatim(string json)
    {
        var book = WeeklyBook.Parse(json);
        Assert.False(book.Valid);
        // Never silently reset: the original payload is written back unchanged
        // so already-paid rewards cannot be unlocked by corrupting the ledger.
        Assert.Equal(json, book.Serialize());
    }

    [Fact]
    public void Parse_ValidLedgerRoundTripsPayoutState()
    {
        var plan = TwoTasks();
        var (session, book, race) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book, plan, 0);
        Assert.Single(book.Claim(plan, 0, session, race, new WcsConfig()));

        var restored = WeeklyBook.Parse(book.Serialize());
        Assert.True(restored.Valid);
        Assert.Equal(book.Points, restored.Points);
        Assert.True(restored.Paid(0));
        Assert.False(restored.Sync(plan)); // same draw: no reset
        Assert.Equal(1, restored.Completed); // paid slot counts as complete again
        Assert.Equal(plan.Tasks[0].Goal, restored.Counts[0]);
    }

    [Fact]
    public void Sync_SamePlanKeepsProgress_RedrawResetsProgressButKeepsPayouts()
    {
        var plan = TwoTasks();
        var (session, book, race) = WeeklyFixtures.Player(plan);
        book.Record(plan, "kills", 1);
        Assert.False(book.Sync(plan));
        Assert.Equal(1, book.Counts[0]);

        WeeklyFixtures.Complete(book, plan, 0);
        book.Claim(plan, 0, session, race, new WcsConfig());
        book.Record(plan, "wins", 1);

        var redraw = plan with { Revision = 1, Race = "orc" };
        Assert.True(book.Sync(redraw));
        Assert.Equal("orc", book.Race);
        Assert.Equal(plan.Tasks[0].Goal, book.Counts[0]); // paid slot stays paid/complete
        Assert.Equal(0, book.Counts[1]); // unpaid progress resets
        Assert.Equal(1, book.Completed);
        Assert.Equal(-1, book.Rerolled);
        Assert.Empty(book.History); // same week: no history entry
    }

    [Fact]
    public void Sync_NewWeekArchivesHistoryCapsAtFiveAndResetsClaims()
    {
        var plan = TwoTasks(required: 1);
        var (_, book, _) = WeeklyFixtures.Player(plan);
        book.History = Enumerable.Range(1, 5)
            .Select(i => new WeeklyResult(WeeklyFixtures.Monday.AddDays(-7 * i), "human", 1, 2, false)).ToList();
        WeeklyFixtures.Complete(book, plan, 0); // reaches Required -> won
        book.Claimed = 1;
        book.BonusClaimed = true;

        var next = plan with { Start = WeeklyFixtures.Monday.AddDays(7) };
        Assert.True(book.Sync(next));
        Assert.Equal(5, book.History.Count); // oldest entry dropped
        Assert.Equal(WeeklyFixtures.Monday, book.History[0].Start);
        Assert.True(book.History[0].Won);
        Assert.Equal(0, book.Claimed);
        Assert.False(book.BonusClaimed);
        Assert.False(book.Won);
        Assert.Equal(1, book.Streak); // consecutive won week keeps the streak
        Assert.Equal(1, book.Wins);
    }

    [Fact]
    public void Sync_StreakResetsAfterGapOrUnwonWeek()
    {
        var plan = TwoTasks(required: 1);
        var (_, book, _) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book, plan, 0);
        Assert.Equal(1, book.Streak);

        // Skipping a week breaks the streak even though last week was won.
        book.Sync(plan with { Start = WeeklyFixtures.Monday.AddDays(14) });
        Assert.Equal(0, book.Streak);

        // Winning again, then an unwon consecutive week, also breaks it.
        var week3 = plan with { Start = WeeklyFixtures.Monday.AddDays(14) };
        WeeklyFixtures.Complete(book, week3, 0);
        Assert.Equal(1, book.Streak);
        book.Sync(plan with { Start = WeeklyFixtures.Monday.AddDays(21) });
        Assert.Equal(1, book.Streak); // week3 won and consecutive: kept for now
        book.Sync(plan with { Start = WeeklyFixtures.Monday.AddDays(28) });
        Assert.Equal(0, book.Streak); // previous week was not won
    }

    [Fact]
    public void Sync_FirstDrawCreatesNoHistory()
    {
        var book = new WeeklyBook { Streak = 3 };
        Assert.True(book.Sync(TwoTasks()));
        Assert.Empty(book.History);
        Assert.Equal(0, book.Streak); // no previous week to continue
    }

    [Fact]
    public void Record_CapsAtGoalAndRejectsNonPositiveOrUnknownEvents()
    {
        var plan = TwoTasks();
        var (_, book, _) = WeeklyFixtures.Player(plan);
        Assert.False(book.Record(plan, "kills", 0));
        Assert.False(book.Record(plan, "kills", -2));
        Assert.False(book.Record(plan, "damage", 100)); // no such task
        Assert.True(book.Record(plan, "kills", 100)); // overshoot is capped
        Assert.Equal(3, book.Counts[0]);
        Assert.Equal(1, book.Completed);
        Assert.False(book.Record(plan, "kills", 1)); // already done
        Assert.Equal(1, book.Completed);
    }

    [Fact]
    public void Record_MultiKillThresholdsAreExact()
    {
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("double", 1), WeeklyFixtures.Task("quad", 1)], required: 2);
        var (_, book, _) = WeeklyFixtures.Player(plan);

        book.Record(plan, "kills", 1, now: 0);
        Assert.Equal(0, book.Completed);
        book.Record(plan, "kills", 1, now: 1); // double
        Assert.Equal(1, book.Completed);
        book.Record(plan, "kills", 1, now: 2); // triple: neither double again nor quad yet
        Assert.Equal(1, book.Completed);
        book.Record(plan, "kills", 1, now: 3); // quad
        Assert.Equal(2, book.Completed);
        Assert.True(book.Won);
    }

    [Fact]
    public void Record_MultiKillWindowBoundaryAndClockReset()
    {
        var plan = WeeklyFixtures.Plan([WeeklyFixtures.Task("double", 2)], required: 1, window: 10);
        var (_, book, _) = WeeklyFixtures.Player(plan);

        book.Record(plan, "kills", 1, now: 100);
        book.Record(plan, "kills", 1, now: 110); // exactly at the window edge still counts
        Assert.Equal(1, book.Counts[0]);

        book.ResetLife();
        book.Record(plan, "kills", 1, now: 200);
        book.Record(plan, "kills", 1, now: 210.5f); // first kill expired
        Assert.Equal(1, book.Counts[0]);

        // Server clock going backwards (map change) drops stale timestamps
        // instead of letting them pair with kills from the new map.
        book.ResetLife();
        book.Record(plan, "kills", 1, now: 500);
        book.Record(plan, "kills", 1, now: 5);
        Assert.Equal(1, book.Counts[0]);
        book.Record(plan, "kills", 1, now: 6);
        Assert.Equal(2, book.Counts[0]);
    }

    [Fact]
    public void Record_WinIsCountedOnce()
    {
        var plan = TwoTasks(required: 1);
        var (_, book, _) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book, plan, 0);
        WeeklyFixtures.Complete(book, plan, 1);
        Assert.Equal(2, book.Completed);
        Assert.Equal(1, book.Wins);
        Assert.Equal(1, book.Streak);
        Assert.Equal(2, book.Best);
    }

    [Fact]
    public void Reroll_GuardsAndRewardPreservation()
    {
        var reserve = WeeklyFixtures.Task("damage", 500, new WeeklyReward(Points: 999), id: "reserve");
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("kills", 3, new WeeklyReward(Points: 10)), WeeklyFixtures.Task("wins", 2)],
            reserves: [reserve], required: 2);
        var (_, book, _) = WeeklyFixtures.Player(plan);

        Assert.False(book.Reroll(plan, -1, 42));
        Assert.False(book.Reroll(plan, 2, 42));
        book.Record(plan, "kills", 1);
        Assert.True(book.Reroll(plan, 0, 42));
        Assert.Equal(0, book.Counts[0]); // progress on the swapped task resets
        var swapped = book.TaskAt(plan, 0);
        Assert.Equal("damage", swapped.Event);
        Assert.Equal(10, swapped.Reward.Points); // original reward, not the reserve's
        Assert.False(book.Reroll(plan, 1, 42)); // once per week

        var noReserves = WeeklyFixtures.Plan([WeeklyFixtures.Task("kills", 3)]);
        var (_, book2, _) = WeeklyFixtures.Player(noReserves);
        Assert.False(book2.Reroll(noReserves, 0, 42));

        var (_, book3, _) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book3, plan, 0);
        Assert.False(book3.Reroll(plan, 0, 42)); // completed tasks cannot be swapped
    }

    [Fact]
    public void TaskAt_StaleReplacementIdFallsBackToDrawnTask()
    {
        var plan = WeeklyFixtures.Plan([WeeklyFixtures.Task("kills", 3)],
            reserves: [WeeklyFixtures.Task("damage", 5, id: "reserve")]);
        var (_, book, _) = WeeklyFixtures.Player(plan);
        book.Rerolled = 0;
        book.Replacement = "no-longer-in-pool";
        Assert.Equal("kills", book.TaskAt(plan, 0).Event);
    }

    [Fact]
    public void Claim_SingleSlotBonusSlotAndClaimAll()
    {
        var plan = TwoTasks(required: 2);
        var (session, book, race) = WeeklyFixtures.Player(plan);
        var config = new WcsConfig();

        Assert.Empty(book.Claim(plan, 0, session, race, config)); // not done
        Assert.Empty(book.Claim(plan, 6, session, race, config)); // bonus not ready
        Assert.Empty(book.Claim(plan, 99, session, race, config));
        Assert.Empty(book.Claim(plan, -2, session, race, config));

        WeeklyFixtures.Complete(book, plan, 0);
        Assert.Single(book.Claim(plan, 0, session, race, config));
        Assert.Empty(book.Claim(plan, 0, session, race, config)); // no double payout
        Assert.Equal(10, book.Points);

        WeeklyFixtures.Complete(book, plan, 1);
        // Claim-all pays the remaining task plus the completion bonus.
        Assert.Equal(2, book.Claim(plan, -1, session, race, config).Count);
        Assert.Equal(10 + 10 + 50, book.Points);
        Assert.True(book.BonusClaimed);
        Assert.Empty(book.Claim(plan, -1, session, race, config));
    }

    [Fact]
    public void Claim_RejectsMismatchedPlanSessionAndRace()
    {
        var plan = TwoTasks(required: 1);
        var (session, book, race) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book, plan, 0);
        var config = new WcsConfig();

        Assert.Empty(book.Claim(plan with { Start = WeeklyFixtures.Monday.AddDays(7) }, -1, session, race, config));
        Assert.Empty(book.Claim(plan with { Revision = 1 }, -1, session, race, config));
        Assert.Empty(book.Claim(plan, -1, session, new RaceDefinition { Key = "orc" }, config));

        var other = new PlayerSession { SteamId = 42, IsLoaded = true, Weekly = new WeeklyBook() };
        Assert.Empty(book.Claim(plan, -1, other, race, config)); // book is not theirs

        session.IsBot = true;
        Assert.Empty(book.Claim(plan, -1, session, race, config));
        session.IsBot = false;
        session.IsLoaded = false;
        Assert.Empty(book.Claim(plan, -1, session, race, config));
        session.IsLoaded = true;
        session.SteamId = 0;
        Assert.Empty(book.Claim(plan, -1, session, race, config));
        session.SteamId = 42;
        Assert.Equal(2, book.Claim(plan, -1, session, race, config).Count); // task + bonus still claimable
    }

    [Fact]
    public void Claim_InvalidLedgerNeverPays()
    {
        var plan = TwoTasks(required: 1);
        var book = WeeklyBook.Parse("{broken");
        var session = new PlayerSession { SteamId = 42, IsLoaded = true, Weekly = book };
        Assert.Empty(book.Claim(plan, -1, session, new RaceDefinition { Key = "human" }, new WcsConfig()));
    }

    [Fact]
    public void Claim_ZeroPayoutStaysClaimableUntilPoolHasRoom()
    {
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("kills", 1, new WeeklyReward(Rested: 100))], required: 1,
            bonus: new WeeklyReward(Rested: 100));
        var (session, book, race) = WeeklyFixtures.Player(plan);
        var config = new WcsConfig { RestedXpPoolCap = 500 };
        session.RestedXp = 500; // pool full
        WeeklyFixtures.Complete(book, plan, 0);

        Assert.Empty(book.Claim(plan, -1, session, race, config));
        Assert.False(book.Paid(0));
        Assert.False(book.BonusClaimed);

        session.RestedXp = 450;
        // Task fills the pool; the bonus then pays zero and stays claimable.
        Assert.Single(book.Claim(plan, -1, session, race, config));
        Assert.Equal(500, session.RestedXp); // capped, remainder stays uncredited
        Assert.True(book.Paid(0));
        Assert.False(book.BonusClaimed);
        session.RestedXp = 0;
        Assert.Single(book.Claim(plan, 6, session, race, config));
        Assert.True(book.BonusClaimed);
    }

    [Fact]
    public void Claim_XpAtRaceCapConvertsToRestedXp()
    {
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("kills", 1, new WeeklyReward(Xp: 300, Rested: 50))], required: 1);
        var (session, book, race) = WeeklyFixtures.Player(plan, maxLevel: 1);
        session.GetOrCreateRaceProgress("human"); // starts at level 1 == cap
        WeeklyFixtures.Complete(book, plan, 0);

        var receipts = book.Claim(plan, 0, session, race, new WcsConfig { RestedXpPoolCap = 5000 });
        Assert.Equal(new[] { "350 Rested XP" }, receipts);
        Assert.Equal(350, session.RestedXp);
    }

    [Fact]
    public void Claim_CreditedXpIsNotDoubleCountedAsRested()
    {
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("kills", 1, new WeeklyReward(Xp: 100, Rested: 50))], required: 1);
        var (session, book, race) = WeeklyFixtures.Player(plan);
        WeeklyFixtures.Complete(book, plan, 0);

        var receipts = book.Claim(plan, 0, session, race, new WcsConfig { RestedXpPoolCap = 5000 });
        Assert.Single(receipts);
        Assert.Contains("Race XP", receipts[0]);
        Assert.Equal(50, session.RestedXp); // only the explicit rested part
    }

    [Fact]
    public void Claim_BankAndPointsOverflowIsCappedNotWrapped()
    {
        var plan = WeeklyFixtures.Plan(
            [WeeklyFixtures.Task("kills", 1, new WeeklyReward(Bank: 5, Points: 100))], required: 1);
        var (session, book, race) = WeeklyFixtures.Player(plan);
        session.BankLevel = int.MaxValue - 2;
        book.Points = int.MaxValue - 30;
        WeeklyFixtures.Complete(book, plan, 0);

        Assert.Single(book.Claim(plan, 0, session, race, new WcsConfig()));
        Assert.Equal(int.MaxValue, session.BankLevel);
        Assert.Equal(int.MaxValue, book.Points);
        Assert.True(book.Paid(0));
    }
}

public sealed class WeeklyRulesCoverageTests
{
    private static WeeklyRules Rules(int taskCount = 2, int required = 1, int window = 10,
        string timeZone = "UTC", DayOfWeek resetDay = DayOfWeek.Monday, string title = "{race}",
        WeeklyReward? bonus = null, string[]? races = null, WeeklyTask[]? pool = null,
        Dictionary<DateOnly, WeeklyOverride>? overrides = null, bool reroll = true,
        bool countBots = true, int seed = 390) => new()
    {
        TimeZone = timeZone, TaskCount = taskCount, Required = required, WindowSeconds = window,
        ResetDay = resetDay, Title = title, Bonus = bonus ?? new WeeklyReward(Bank: 5, Points: 250),
        Races = races ?? [], Overrides = overrides ?? [], Reroll = reroll, CountBots = countBots,
        Seed = seed,
        Pool = pool ??
        [
            WeeklyFixtures.Task("kills", 10), WeeklyFixtures.Task("wins", 5),
            WeeklyFixtures.Task("rounds", 20)
        ]
    };

    private static RaceDefinition[] Races() =>
        [new() { Key = "human", Name = "Human" }, new() { Key = "orc", Name = "Orc" }];

    [Theory]
    [InlineData(0, 0, 0, 0, false)]
    [InlineData(-1, 0, 0, 1, false)]
    [InlineData(100001, 0, 0, 0, false)]
    [InlineData(0, 100001, 0, 0, false)]
    [InlineData(0, 0, 101, 0, false)]
    [InlineData(0, 0, 0, 100001, false)]
    [InlineData(100000, 100000, 100, 100000, true)]
    [InlineData(0, 0, 1, 0, true)]
    public void RewardValid_BoundsAndNonEmpty(int xp, int rested, int bank, int points, bool expected)
        => Assert.Equal(expected, new WeeklyReward(xp, rested, bank, points).Valid);

    [Fact]
    public void RewardLabels_SingularPluralAndGrouping()
    {
        Assert.Equal("1 Bank Level", new WeeklyReward(Bank: 1).Label);
        Assert.Equal("2 Bank Levels", new WeeklyReward(Bank: 2).Label);
        Assert.Equal("1,500 Race XP + 25 Challenge Points", new WeeklyReward(Xp: 1500, Points: 25).Label);
        Assert.Equal("(1,500 XP + 25 CP)", new WeeklyReward(Xp: 1500, Points: 25).HudLabel);
    }

    [Fact]
    public void TaskEligible_RaceAndSkillTriggerRules()
    {
        var human = new RaceDefinition
        {
            Key = "human",
            Skills =
            [
                new SkillDefinition { Key = "bash", Trigger = SkillTrigger.PlayerAttacker },
                new SkillDefinition { Key = "spawn_thing", Trigger = SkillTrigger.PlayerSpawn }
            ]
        };
        Assert.True(WeeklyFixtures.Task("kills").Eligible(human)); // general task
        Assert.True(WeeklyFixtures.Task("kills", race: "human").Eligible(human));
        Assert.False(WeeklyFixtures.Task("kills", race: "orc").Eligible(human));
        Assert.True(WeeklyFixtures.Task("skill:bash", race: "human", hud: "Bash").Eligible(human));
        Assert.False(WeeklyFixtures.Task("skill:bash", race: "orc", hud: "Bash").Eligible(human));
        Assert.False(WeeklyFixtures.Task("skill:missing", race: "human", hud: "Missing").Eligible(human));
        // Spawn-triggered skills can never be judged against an opponent.
        Assert.False(WeeklyFixtures.Task("skill:spawn_thing", race: "human", hud: "Spawn").Eligible(human));
    }

    [Theory]
    [InlineData("double", null, "Double kill")]
    [InlineData("triple", null, "Triple kill")]
    [InlineData("quad", null, "Quad kill")]
    [InlineData("mvp", null, "MVP")]
    [InlineData("grenade", null, "HE kills")]
    [InlineData("knife", null, "Knife kills")]
    [InlineData("headshots", null, "Headshots")]
    [InlineData("win_alive", null, "Win_alive")]
    [InlineData("skill:bash", "Bash procs", "Bash procs")]
    [InlineData("kills", "  ", "Kills")] // blank HUD label falls back
    public void TaskShortName(string ev, string? hud, string expected)
        => Assert.Equal(expected, WeeklyFixtures.Task(ev, hud: hud).ShortName);

    [Fact]
    public void Validate_DisabledRulesSkipAllChecks()
    {
        var rules = new WeeklyRules { Enabled = false, TimeZone = "No/Such_Zone", TaskCount = 99, Pool = null! };
        rules.Validate(); // must not throw: a disabled feature cannot break startup
    }

    [Fact]
    public void Validate_RejectsInvalidSettings()
    {
        Rules().Validate(); // baseline is valid
        Assert.ThrowsAny<Exception>(() => Rules(timeZone: "No/Such_Zone").Validate());
        Assert.Throws<InvalidDataException>(() => Rules(resetDay: (DayOfWeek)7).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(taskCount: 0).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(taskCount: 7).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(required: 0).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(required: 3).Validate()); // > TaskCount
        Assert.Throws<InvalidDataException>(() => Rules(window: 0).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(window: 121).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(bonus: new WeeklyReward()).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(title: " ").Validate());
        Assert.Throws<InvalidDataException>(() => Rules(title: new string('x', 61)).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(races: ["human", "human"]).Validate());
        Assert.Throws<InvalidDataException>(() => Rules(races: [" "]).Validate());
    }

    [Fact]
    public void Validate_RejectsInvalidPoolEntries()
    {
        WeeklyTask[] PoolWith(WeeklyTask extra) =>
            [WeeklyFixtures.Task("kills", 10), WeeklyFixtures.Task("wins", 5),
             WeeklyFixtures.Task("rounds", 20), extra];

        void Bad(WeeklyTask extra) => Assert.Throws<InvalidDataException>(
            () => Rules(pool: PoolWith(extra)).Validate());

        Bad(WeeklyFixtures.Task("damage", 10, id: "kills")); // duplicate id
        Bad(WeeklyFixtures.Task("explosion", 10)); // unknown event
        Bad(WeeklyFixtures.Task("skill:bash", 10, hud: "Bash")); // skill without race
        Bad(WeeklyFixtures.Task("skill:bash", 10, race: "human")); // skill without HUD label
        Bad(WeeklyFixtures.Task("skill:", 10, race: "human", hud: "Bash")); // empty skill key
        Bad(WeeklyFixtures.Task("leech", 10)); // leech is race-specific by nature
        Bad(WeeklyFixtures.Task("damage", 0));
        Bad(WeeklyFixtures.Task("damage", 10_000_001));
        Bad(WeeklyFixtures.Task("damage", 10, new WeeklyReward())); // empty reward
        Bad(new WeeklyTask("damage", "damage", 10, new string('x', 49), "rank", new WeeklyReward(Points: 1)));
        Bad(new WeeklyTask("damage", "damage", 10, "Damage", "rank", new WeeklyReward(Points: 1),
            HudLabel: new string('x', 17)));
        Bad(new WeeklyTask("damage", "damage", 10, "Damage", "no-such-icon", new WeeklyReward(Points: 1)));
        Bad(new WeeklyTask("damage", "damage", 10, "Damage", null!, new WeeklyReward(Points: 1)));
        Bad(null!);
    }

    [Fact]
    public void Validate_NeedsDistinctGeneralObjectivesForTasksPlusReroll()
    {
        // Two general events cannot fill 2 tasks + 1 reroll reserve.
        var pool = new[] { WeeklyFixtures.Task("kills", 10), WeeklyFixtures.Task("wins", 5) };
        Assert.Throws<InvalidDataException>(() => Rules(pool: pool).Validate());
        Rules(pool: pool, reroll: false).Validate(); // without reroll it suffices
        // Race-specific tasks do not count towards the general minimum.
        var raceHeavy = new[]
        {
            WeeklyFixtures.Task("kills", 10), WeeklyFixtures.Task("wins", 5),
            WeeklyFixtures.Task("damage", 10, race: "human")
        };
        Assert.Throws<InvalidDataException>(() => Rules(pool: raceHeavy).Validate());
    }

    [Fact]
    public void Validate_RejectsInvalidOverrides()
    {
        var monday = WeeklyFixtures.Monday;
        void Bad(DateOnly start, WeeklyOverride o) => Assert.Throws<InvalidDataException>(
            () => Rules(overrides: new() { [start] = o }).Validate());

        Rules(overrides: new() { [monday] = new("human", "Title", ["kills", "wins"]) }).Validate();
        Bad(monday.AddDays(1), new("human", "Title", ["kills", "wins"])); // not the reset day
        Bad(monday, new(" ", "Title", ["kills", "wins"]));
        Bad(monday, new("human", " ", ["kills", "wins"]));
        Bad(monday, new("human", new string('x', 61), ["kills", "wins"]));
        Bad(monday, new("human", "Title", ["kills"])); // wrong task count
        Bad(monday, new("human", "Title", ["kills", "missing"]));
        Bad(monday, new("human", "Title", ["kills", "kills"])); // duplicate event

        // A task bound to another race cannot be forced via an override.
        var pool = new[]
        {
            WeeklyFixtures.Task("kills", 10), WeeklyFixtures.Task("wins", 5),
            WeeklyFixtures.Task("rounds", 20), WeeklyFixtures.Task("damage", 10, race: "orc")
        };
        Assert.Throws<InvalidDataException>(() => Rules(pool: pool,
            overrides: new() { [monday] = new("human", "Title", ["kills", "damage"]) }).Validate());
    }

    [Fact]
    public void Generate_ResetDayAndTimeZoneDetermineWeekStart()
    {
        var races = Races();
        // Sunday 23:30 UTC is already Monday 00:30 in Berlin: new week there.
        var sundayNight = DateTimeOffset.Parse("2026-12-27T23:30:00Z");
        Assert.Equal(new DateOnly(2026, 12, 21),
            Rules(timeZone: "UTC").Generate(sundayNight, races).Start);
        Assert.Equal(new DateOnly(2026, 12, 28),
            Rules(timeZone: "Europe/Berlin").Generate(sundayNight, races).Start);
        // Wednesday reset: Monday belongs to the week that started last Wednesday.
        var wednesday = Rules(resetDay: DayOfWeek.Wednesday)
            .Generate(DateTimeOffset.Parse("2026-12-28T12:00:00Z"), races);
        Assert.Equal(new DateOnly(2026, 12, 23), wednesday.Start);
        Assert.Equal(DayOfWeek.Wednesday, wednesday.Start.DayOfWeek);
    }

    [Fact]
    public void Generate_WeekEndFollowsDstTransition()
    {
        // Berlin DST ends Sun 2026-10-25; the week Mon 19th ends Mon 26th
        // 00:00 CET = 23:00 UTC, i.e. a 7d1h week in absolute time.
        var plan = Rules(timeZone: "Europe/Berlin")
            .Generate(DateTimeOffset.Parse("2026-10-21T12:00:00Z"), Races());
        Assert.Equal(new DateOnly(2026, 10, 19), plan.Start);
        Assert.Equal(DateTimeOffset.Parse("2026-10-25T23:00:00Z"), plan.End);
    }

    [Fact]
    public void Generate_OverridePinsRaceTasksTitleAndBotRule_RedrawIgnoresIt()
    {
        var monday = WeeklyFixtures.Monday;
        var rules = Rules(overrides: new()
        {
            [monday] = new("orc", "Orc Week", ["wins", "kills"], CountBots: false)
        });
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var plan = rules.Generate(now, Races());
        Assert.Equal("orc", plan.Race);
        Assert.Equal("Orc Week", plan.Title);
        Assert.False(plan.CountBots);
        Assert.Equal(new[] { "wins", "kills" }, plan.Tasks.Select(t => t.Id));
        Assert.Equal(new[] { "rounds" }, plan.Reserves.Select(t => t.Id));

        var redraw = rules.Generate(now, Races(), revision: 1, previous: plan.Race);
        Assert.NotEqual("Orc Week", redraw.Title); // admin redraw drops race/tasks/title
        Assert.False(redraw.CountBots); // but the date's bot rule still applies
    }

    [Fact]
    public void Generate_OverrideWithInactiveRaceThrows()
    {
        var rules = Rules(overrides: new()
        {
            [WeeklyFixtures.Monday] = new("ghost", "Ghost Week", ["kills", "wins"])
        });
        Assert.Throws<InvalidDataException>(() => rules.Generate(
            new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero), Races()));
    }

    [Fact]
    public void Generate_NoEligibleRaceThrows_AllowlistAdmitsLockedRaces()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var locked = new RaceDefinition[] { new() { Key = "locked", Name = "Locked", RequiredLevel = 10 } };
        Assert.Throws<InvalidDataException>(() => Rules().Generate(now, locked));
        Assert.Throws<InvalidDataException>(() => Rules().Generate(now, []));
        // Explicitly listing a race opts it in despite its level requirement.
        Assert.Equal("locked", Rules(races: ["locked"]).Generate(now, locked).Race);
    }

    [Fact]
    public void Generate_TitleTemplateAndNoRerollReserves()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var plan = Rules(title: "Weekly: {race}!", reroll: false).Generate(now, Races());
        Assert.Contains(plan.Race == "human" ? "Human" : "Orc", plan.Title);
        Assert.StartsWith("Weekly: ", plan.Title);
        Assert.Empty(plan.Reserves);

        var plain = Rules(title: "Fixed Title").Generate(now, Races());
        Assert.Equal("Fixed Title", plain.Title);
        Assert.Single(plain.Reserves); // 3 general events - 2 tasks
        Assert.DoesNotContain(plain.Reserves[0].Event, plain.Tasks.Select(t => t.Event));
    }

    [Fact]
    public void PlanWeek_IsoWeekNumber()
    {
        Assert.Equal(53, WeeklyFixtures.Plan([WeeklyFixtures.Task("kills")]).Week);
        Assert.Equal(1, WeeklyFixtures.Plan([WeeklyFixtures.Task("kills")],
            start: new DateOnly(2027, 1, 4)).Week);
    }

    [Fact]
    public void Read_MissingFileDisables_MalformedFilesThrow()
    {
        using var dir = new TempDir();
        Assert.False(WeeklyRules.Read(dir.Path).Enabled);

        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), "null");
        Assert.Throws<InvalidDataException>(() => WeeklyRules.Read(dir.Path));

        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), "{oops");
        Assert.ThrowsAny<Exception>(() => WeeklyRules.Read(dir.Path));

        // Unknown members and duplicate properties are rejected, not ignored.
        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), """{"enabled":false,"bogus":1}""");
        Assert.ThrowsAny<Exception>(() => WeeklyRules.Read(dir.Path));
        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), """{"enabled":false,"enabled":true}""");
        Assert.ThrowsAny<Exception>(() => WeeklyRules.Read(dir.Path));

        // Comments and trailing commas are tolerated for hand-edited configs.
        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), "{ // off\n\"enabled\": false,\n}");
        Assert.False(WeeklyRules.Read(dir.Path).Enabled);
    }

    [Fact]
    public void Read_ObjectivesFileMergesNewIdsAndSkipsKnownOnes()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), """
            {"timeZone":"UTC","taskCount":1,"required":1,"reroll":false,
             "pool":[{"id":"kills","event":"kills","goal":10,"label":"Kills","icon":"rank",
                      "reward":{"points":10}}]}
            """);
        File.WriteAllText(Path.Combine(dir.Path, "weekly-objectives.json"), """
            [{"id":"kills","event":"kills","goal":999,"label":"Duplicate","icon":"rank",
              "reward":{"points":1}},
             {"id":"wins","event":"wins","goal":5,"label":"Wins","icon":"rank",
              "reward":{"points":10}}]
            """);
        var rules = WeeklyRules.Read(dir.Path);
        Assert.Equal(2, rules.Pool.Length);
        Assert.Equal(10, rules.Pool.Single(t => t.Id == "kills").Goal); // original wins

        File.WriteAllText(Path.Combine(dir.Path, "weekly-objectives.json"), "null");
        Assert.Throws<InvalidDataException>(() => WeeklyRules.Read(dir.Path));
    }

    [Fact]
    public void Read_DisabledRulesIgnoreObjectivesFile()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "weekly.json"), """{"enabled":false}""");
        File.WriteAllText(Path.Combine(dir.Path, "weekly-objectives.json"), "{broken");
        Assert.False(WeeklyRules.Read(dir.Path).Enabled); // must not throw
    }
}

internal sealed class TempDir : IDisposable
{
    internal string Path { get; } = Directory.CreateDirectory(
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wcs2-weekly-" + Guid.NewGuid().ToString("N"))).FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

public sealed class WeeklyCalendarCoverageTests
{
    private static readonly DateTimeOffset MondayNoon = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    private sealed class Fixture : IDisposable
    {
        internal readonly TempDir Dir = new();
        internal readonly List<string> Warnings = [];
        internal List<RaceDefinition> Races =
            [new() { Key = "human", Name = "Human" }, new() { Key = "orc", Name = "Orc" }];
        internal DateTimeOffset Now = MondayNoon;
        internal WeeklyCalendar Calendar = null!;

        internal Fixture(string? config = null)
        {
            Calendar = new WeeklyCalendar(Dir.Path, () => Races, Warnings.Add) { Clock = () => Now };
            if (config != null) WriteConfig(config);
        }

        internal void WriteConfig(string json)
        {
            Directory.CreateDirectory(Calendar.ConfigDirectory);
            File.WriteAllText(Path.Combine(Calendar.ConfigDirectory, "weekly.json"), json);
        }

        internal string SavedDraw => Path.Combine(Dir.Path, "data", "weekly-active.json");
        public void Dispose() => Dir.Dispose();
    }

    private const string Config = """
        {"timeZone":"UTC","taskCount":1,"required":1,"reroll":false,"countBots":true,
         "pool":[{"id":"kills","event":"kills","goal":10,"label":"Kills","icon":"rank",
                  "reward":{"points":10}}]}
        """;

    [Fact]
    public void MissingConfig_DisablesWithoutWarning()
    {
        using var f = new Fixture();
        f.Calendar.Reload();
        Assert.Null(f.Calendar.Current);
        Assert.Empty(f.Warnings);
    }

    [Fact]
    public void InvalidConfig_WarnsAndKeepsPreviousDraw()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        var plan = f.Calendar.Current;
        Assert.NotNull(plan);
        Assert.True(File.Exists(f.SavedDraw)); // draw persisted for restarts

        f.WriteConfig("{broken");
        f.Calendar.Reload();
        Assert.Single(f.Warnings);
        Assert.Contains("weekly.json rejected", f.Warnings[0]);
        Assert.Equal(plan, f.Calendar.Current); // old draw keeps running
    }

    [Fact]
    public void DisabledConfig_HidesSavedDraw()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        Assert.NotNull(f.Calendar.Current);

        f.WriteConfig("""{"enabled":false}""");
        f.Calendar.Reload();
        Assert.Null(f.Calendar.Current);
        Assert.Empty(f.Warnings);
    }

    [Fact]
    public void SavedDrawForRemovedRace_IsRedrawnAndOverwritten()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        var original = f.Calendar.Current!;

        // Restart with the drawn race removed from the registry.
        f.Races = [new RaceDefinition { Key = original.Race == "human" ? "orc" : "human", Name = "Other" }];
        var restarted = new WeeklyCalendar(f.Dir.Path, () => f.Races, f.Warnings.Add) { Clock = () => f.Now };
        restarted.Reload();
        Assert.NotNull(restarted.Current);
        Assert.NotEqual(original.Race, restarted.Current!.Race);
        Assert.Contains(restarted.Current.Race, File.ReadAllText(f.SavedDraw));
    }

    [Fact]
    public void SavedDrawBotRuleMismatch_IsCorrectedAndPersisted()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        Assert.True(f.Calendar.Current!.CountBots);

        f.WriteConfig(Config.Replace("\"countBots\":true", "\"countBots\":false"));
        var restarted = new WeeklyCalendar(f.Dir.Path, () => f.Races, f.Warnings.Add) { Clock = () => f.Now };
        restarted.Reload();
        Assert.False(restarted.Current!.CountBots);
        Assert.Contains("\"countBots\":false", File.ReadAllText(f.SavedDraw));
    }

    [Fact]
    public void CorruptSavedDraw_IsQuarantinedAndFreshDrawSaved()
    {
        using var f = new Fixture(Config);
        Directory.CreateDirectory(Path.GetDirectoryName(f.SavedDraw)!);
        File.WriteAllText(f.SavedDraw, "{corrupt");
        f.Calendar.Reload(); // Reload touches Current, which hits the corrupt file

        // Audit fix: a corrupt draw no longer disables Weekly until manual
        // intervention. It is quarantined and a fresh draw is saved immediately.
        Assert.NotNull(f.Calendar.Current);
        Assert.Single(f.Warnings);
        Assert.Contains("quarantined", f.Warnings[0], StringComparison.OrdinalIgnoreCase);
        Assert.Single(Directory.EnumerateFiles(
            Path.GetDirectoryName(f.SavedDraw)!, "weekly-active.json.corrupt-*"));
        Assert.Contains(f.Calendar.Current!.Race, File.ReadAllText(f.SavedDraw));
    }

    [Fact]
    public void DrawFailureAfterRollover_RetriesAfterOneMinute()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        Assert.NotNull(f.Calendar.Current);

        f.Races = []; // every race removed before the next week starts
        f.Now = MondayNoon.AddDays(7);
        Assert.Null(f.Calendar.Current);
        Assert.Single(f.Warnings);

        f.Races = [new RaceDefinition { Key = "human", Name = "Human" }];
        Assert.Null(f.Calendar.Current); // still inside the retry window
        f.Now = f.Now.AddMinutes(2);
        Assert.NotNull(f.Calendar.Current);
        Assert.Equal(new DateOnly(2027, 1, 4), f.Calendar.Current!.Start);
    }

    [Fact]
    public void Redraw_RejectsStaleOrMissingDraw()
    {
        using var f = new Fixture(Config);
        var plan = WeeklyFixtures.Plan([WeeklyFixtures.Task("kills")]);
        Assert.False(f.Calendar.Redraw(plan)); // nothing loaded yet

        f.Calendar.Reload();
        var current = f.Calendar.Current!;
        Assert.False(f.Calendar.Redraw(current with { Revision = 99 })); // not the live draw
        Assert.Equal(current, f.Calendar.Current);
        Assert.True(f.Calendar.Redraw(current));
        Assert.Equal(1, f.Calendar.Current!.Revision);
        Assert.False(f.Calendar.Redraw(current)); // now stale
    }

    [Fact]
    public void Reload_OverrideBotRuleAppliesToLiveDraw()
    {
        using var f = new Fixture(Config);
        f.Calendar.Reload();
        Assert.True(f.Calendar.Current!.CountBots);

        // Adding a date override that only flips the bot rule updates the
        // running draw in place instead of redrawing race/tasks.
        f.WriteConfig("""
            {"timeZone":"UTC","taskCount":1,"required":1,"reroll":false,"countBots":true,
             "pool":[{"id":"kills","event":"kills","goal":10,"label":"Kills","icon":"rank",
                      "reward":{"points":10}}],
             "overrides":{"2026-12-28":{"race":"human","title":"T","tasks":["kills"],"countBots":false}}}
            """);
        var before = f.Calendar.Current;
        f.Calendar.Reload();
        Assert.False(f.Calendar.Current!.CountBots);
        Assert.Equal(before.Race, f.Calendar.Current.Race);
        Assert.Equal(before.Tasks, f.Calendar.Current.Tasks);
    }
}

public sealed class WeeklyHudCoverageTests
{
    private static WeeklyPlan Plan() => WeeklyFixtures.Plan(
        [WeeklyFixtures.Task("kills", 3), WeeklyFixtures.Task("wins", 2)], required: 1);

    [Fact]
    public void Capture_GuardsReturnNull()
    {
        var plan = Plan();
        var (session, _, _) = WeeklyFixtures.Player(plan);
        Assert.Null(WeeklyHud.Capture(session, null));
        session.WeeklyHudEnabled = false;
        Assert.Null(WeeklyHud.Capture(session, plan));
        session.WeeklyHudEnabled = true;
        session.IsBot = true;
        Assert.Null(WeeklyHud.Capture(session, plan));
        session.IsBot = false;
        session.IsLoaded = false;
        Assert.Null(WeeklyHud.Capture(session, plan));
        session.IsLoaded = true;
        Assert.NotNull(WeeklyHud.Capture(session, plan));
    }

    [Fact]
    public void Capture_InvalidLedgerHiddenButPreviewStillRenders()
    {
        var plan = Plan();
        var session = new PlayerSession
        {
            SteamId = 42, IsLoaded = true, CurrentRaceKey = plan.Race,
            Weekly = WeeklyBook.Parse("{broken")
        };
        Assert.Null(WeeklyHud.Capture(session, plan));
        // The settings preview works on a copy, so it can still show the layout.
        Assert.NotNull(WeeklyHud.Capture(session, plan, preview: true));
        Assert.False(session.Weekly.Valid); // original ledger untouched
    }

    [Fact]
    public void Capture_PausedTitleAndFeaturedOverride()
    {
        var plan = Plan();
        var (session, _, _) = WeeklyFixtures.Player(plan);
        session.WeeklyHudPosition = 2;

        var active = WeeklyHud.Capture(session, plan)!.Value;
        Assert.False(active.Paused);
        Assert.Null(active.FeaturedRace);
        Assert.Equal(2, active.Position);

        session.CurrentRaceKey = "orc";
        var paused = WeeklyHud.Capture(session, plan)!.Value;
        Assert.True(paused.Paused);
        Assert.Equal(plan.Race, paused.FeaturedRace); // tells the player what to switch to

        var featured = WeeklyHud.Capture(session, plan, "Human Alliance")!.Value;
        Assert.Equal("Human Alliance", featured.FeaturedRace);
    }

    [Fact]
    public void Capture_SyncsAndMarksDirtyOnlyOnChange()
    {
        var plan = Plan();
        var session = new PlayerSession { SteamId = 42, IsLoaded = true, CurrentRaceKey = plan.Race };
        Assert.NotNull(WeeklyHud.Capture(session, plan));
        Assert.True(session.IsDirty); // first sync adopted the draw
        Assert.Equal(plan.Start, session.Weekly.Start);

        session.IsDirty = false;
        Assert.NotNull(WeeklyHud.Capture(session, plan));
        Assert.False(session.IsDirty);
    }

    [Fact]
    public void Capture_PreviewDoesNotMutateSessionBook()
    {
        var plan = Plan();
        var (session, book, _) = WeeklyFixtures.Player(plan);
        book.Record(plan, "kills", 1);
        session.IsDirty = false;

        var nextWeek = plan with { Start = WeeklyFixtures.Monday.AddDays(7) };
        var preview = WeeklyHud.Capture(session, nextWeek, preview: true)!.Value;
        Assert.True(preview.Preview);
        Assert.Equal(nextWeek.Start, preview.Book.Start); // copy adopted the new draw
        Assert.Equal(plan.Start, book.Start); // real book did not roll over
        Assert.Equal(1, book.Counts[0]);
        Assert.False(session.IsDirty);
        Assert.Equal(nextWeek.Race, preview.FeaturedRace);
    }

    [Fact]
    public void CycleWeeklyPosition_ThroughAnchorsOffAndBackOn()
    {
        var session = new PlayerSession();
        Assert.True(session.WeeklyHudEnabled);
        session.CycleWeeklyPosition();
        Assert.Equal(1, session.WeeklyHudPosition);
        session.CycleWeeklyPosition();
        Assert.Equal(2, session.WeeklyHudPosition);
        session.CycleWeeklyPosition();
        Assert.Equal(3, session.WeeklyHudPosition);
        Assert.True(session.WeeklyHudEnabled);
        session.CycleWeeklyPosition(); // past the last anchor: off
        Assert.False(session.WeeklyHudEnabled);
        Assert.Equal(0, session.WeeklyHudPosition);
        session.CycleWeeklyPosition(); // back on at the first anchor
        Assert.True(session.WeeklyHudEnabled);
        Assert.Equal(0, session.WeeklyHudPosition);
    }

    [Fact]
    public void CyclePositions_WeeklyAndSkillBarsNeverShareAnchorThree()
    {
        var session = new PlayerSession { SkillHudPosition = 2, WeeklyHudPosition = 2 };
        session.CycleWeeklyPosition(); // weekly wants anchor 3, skill bar yields
        Assert.Equal(3, session.WeeklyHudPosition);
        Assert.Equal(0, session.SkillHudPosition);

        session.SkillHudPosition = 1;
        session.CycleSkillPosition(extended: true); // skill wants anchor 2...
        Assert.Equal(2, session.SkillHudPosition);
        Assert.Equal(0, session.WeeklyHudPosition); // ...weekly anchor 3 is cleared

        session.CycleSkillPosition(extended: false); // 2 -> off without extended HUD
        Assert.Equal(PlayerSession.SkillHudOff, session.SkillHudPosition);
        session.CycleSkillPosition(extended: false); // off -> first anchor
        Assert.Equal(0, session.SkillHudPosition);
        session.CycleSkillPosition(extended: false); // 0 -> 1
        Assert.Equal(1, session.SkillHudPosition);
        session.CycleSkillPosition(extended: false); // 1 -> off (2 needs extended)
        Assert.Equal(PlayerSession.SkillHudOff, session.SkillHudPosition);
    }

    [Theory]
    [InlineData(6, 23, 59, "6d 23h left")]
    [InlineData(1, 0, 30, "1d 0h left")]
    [InlineData(0, 5, 9, "5h 9m left")]
    [InlineData(0, 1, 0, "1h 0m left")]
    [InlineData(0, 0, 45, "45m left")]
    [InlineData(0, 0, 1, "1m left")]
    [InlineData(0, 0, 0, "1m left")] // never shows 0m/negative at rollover
    public void WeeklyTimeLeft_FormatsLargestUnits(int days, int hours, int minutes, string expected)
        => Assert.Equal(expected,
            WcsMenuService.WeeklyTimeLeft(new TimeSpan(days, hours, minutes, 0)));

    [Fact]
    public void WeeklyTimeLeft_NegativeClampsToOneMinute()
        => Assert.Equal("1m left", WcsMenuService.WeeklyTimeLeft(TimeSpan.FromMinutes(-30)));
}
