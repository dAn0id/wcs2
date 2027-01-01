using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

// SkillHud draw planning: the full dialog-variable/class write set for a
// bar draw, deduplicated against the per-slot cache, plus toast/pulse
// state. Applying a plan to the native layout entity stays server-only.
public class SkillHudDrawPlanTests
{
    private static SkillSlot Slot(string key, int rank = 1, int max = 4, int seconds = 0,
        bool ultimate = false, bool ability = false, string color = "", string? icon = null)
        => new(key, "Cap " + key, rank, ultimate, seconds, icon ?? "icon_" + key, ability, color, max);

    private static SkillBarState Bar(params SkillSlot[] slots) => new(
        "race_a", "Race A", Level: 9, Prestige: 0, Xp: 50, RequiredXp: 100,
        Disabled: false, slots, Unspent: 0);

    private static string? TextOf(List<SkillHud.DrawOp> ops, string id)
        => ops.FirstOrDefault(op => op.Id == id && op.Text != null).Text;

    private static bool? FlagOf(List<SkillHud.DrawOp> ops, string id, string flag)
        => ops.Where(op => op.Id == id && op.Flag == flag)
            .Select(op => (bool?)op.On).FirstOrDefault();

    private static List<string> Apply(SkillHud hud, int slot, List<SkillHud.DrawOp> ops)
    {
        var calls = new List<string>();
        hud.ApplyDrawPlan(slot, ops,
            (id, value) => calls.Add($"text {id}={value}"),
            (id, name, on) => calls.Add($"flag {id}.{name}={on}"));
        return calls;
    }

    [Fact]
    public void NullBarHidesBarAndShowsNoticeButNotRecapWhileAlive()
    {
        using var hud = new SkillHud();
        hud.ShowToastAt(1, "Recap", "kills", 10, recap: true, now: 0);
        hud.ShowToastAt(1, "Notice", "hello", 10, recap: false, now: 0);

        var ops = hud.BuildDrawPlan(1, null, hideToasts: false, shield: -1,
            now: 1, pawnAlive: true, centered: false);
        Assert.Equal("Notice", TextOf(ops, "wcsNoticeTitle"));
        Assert.Equal("hello", TextOf(ops, "wcsNoticeBody"));
        Assert.Equal(true, FlagOf(ops, "wcsNotice", "shown"));
        Assert.Null(TextOf(ops, "wcsRecapTitle")); // recap waits for death
        Assert.Equal(false, FlagOf(ops, "wcsRecap", "shown"));
        Assert.Equal(false, FlagOf(ops, "wcsBar", "shown"));
        Apply(hud, 1, ops);

        // Identical redraw is fully deduplicated.
        Assert.Empty(hud.BuildDrawPlan(1, null, false, -1, 2, true, false));
        // Hiding toasts (menu preview) only flips the notice flag.
        var hidden = hud.BuildDrawPlan(1, null, hideToasts: true, -1, 2, true, false);
        Assert.Single(hidden);
        Assert.Equal(false, FlagOf(hidden, "wcsNotice", "shown"));
        // After expiry the toast is dropped and stays hidden.
        var expired = hud.BuildDrawPlan(1, null, false, -1, 11, true, false);
        Assert.Equal(false, FlagOf(expired, "wcsNotice", "shown"));
        Apply(hud, 1, expired);
        Assert.Empty(hud.BuildDrawPlan(1, null, false, -1, 12, false, false));
    }

    [Fact]
    public void RecapShowsWhileDeadAndEmptySlotsHideBar()
    {
        using var hud = new SkillHud();
        hud.ShowToastAt(2, "Recap", "died", 5, recap: true, now: 0);
        var ops = hud.BuildDrawPlan(2, Bar(), false, -1, now: 1, pawnAlive: false, centered: false);
        Assert.Equal("Recap", TextOf(ops, "wcsRecapTitle"));
        Assert.Equal(true, FlagOf(ops, "wcsRecap", "shown"));
        Assert.Equal(false, FlagOf(ops, "wcsBar", "shown")); // no skills: no bar
    }

    [Fact]
    public void FullBarFirstDrawWritesEveryTileAndHeader()
    {
        using var hud = new SkillHud();
        var bar = Bar(
            Slot("ult", rank: 5, max: 5, seconds: 3, ultimate: true, ability: true, color: "gold"),
            Slot("locked", rank: 0, color: "red"),
            Slot("mid", rank: 2, color: "blue")) with
        { Prestige = 1, Unspent = 2, Items = new[] { "axe", "axe", "shield" } };

        var ops = hud.BuildDrawPlan(1, bar, false, shield: 40, now: 10,
            pawnAlive: true, centered: true);

        Assert.Equal("Race A", TextOf(ops, "wcsRace"));
        Assert.Equal(true, FlagOf(ops, "wcsBar", "hasPoints"));
        Assert.Equal("+2 SP", TextOf(ops, "wcsPoints"));
        Assert.Equal(true, FlagOf(ops, "wcsBar", "size3"));
        Assert.Equal(true, FlagOf(ops, "wcsBar", "centered"));
        Assert.Equal(true, FlagOf(ops, "wcsItemRow", "step38")); // centered step
        Assert.Equal(true, FlagOf(ops, "wcsItem0", "axe"));
        Assert.Equal(true, FlagOf(ops, "wcsItem2", "active"));
        Assert.Equal(true, FlagOf(ops, "wcsItems", "shown"));
        Assert.Equal("★1  Lvl. 9", TextOf(ops, "wcsLevel"));
        Assert.Equal(false, FlagOf(ops, "wcsBar", "disabled"));
        Assert.Equal(true, FlagOf(ops, "wcsShieldTrack", "charged"));
        Assert.Equal(true, FlagOf(ops, "wcsShield", "x40"));
        Assert.Equal(true, FlagOf(ops, "wcsXp", "x50"));

        Assert.Equal(false, FlagOf(ops, "wcsCell0", "unused"));
        Assert.Equal(true, FlagOf(ops, "wcsCell3", "unused"));
        Assert.Equal(true, FlagOf(ops, "wcsCell5", "unused"));
        Assert.Equal(true, FlagOf(ops, "wcsIcon0", "icon_ult"));
        Assert.Equal("Cap ult", TextOf(ops, "wcsCaption0"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot0", "Ultimate"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot0", "IconGold"));
        Assert.Equal(false, FlagOf(ops, "wcsSlot0", "IconRed"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot0", "Ability"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot0", "mastered"));
        Assert.Equal(false, FlagOf(ops, "wcsSlot0", "locked"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot0", "cooling"));
        Assert.Equal("5", TextOf(ops, "wcsRank0"));
        Assert.Equal("3", TextOf(ops, "wcsTime0"));

        Assert.Equal(true, FlagOf(ops, "wcsSlot1", "IconRed"));
        Assert.Equal(true, FlagOf(ops, "wcsSlot1", "locked"));
        Assert.Equal(false, FlagOf(ops, "wcsSlot1", "mastered"));
        Assert.Equal(false, FlagOf(ops, "wcsSlot1", "cooling")); // unlearned never cools
        Assert.Equal(true, FlagOf(ops, "wcsSlot2", "IconBlue"));
        Assert.Equal(false, FlagOf(ops, "wcsSlot2", "mastered"));

        var last = ops[^1];
        Assert.Equal(("wcsBar", "shown", true), (last.Id, last.Flag, last.On));

        Apply(hud, 1, ops);
        // Redraw of the same state emits only cache commits, no native writes.
        var again = hud.BuildDrawPlan(1, bar, false, 40, 10, true, true);
        Assert.All(again, op => Assert.True(op.Text == null && op.Flag == null));
        Assert.Empty(Apply(hud, 1, again));
    }

    [Fact]
    public void RankUpToMaxFlashesJustMasteredThenExpires()
    {
        using var hud = new SkillHud();
        Apply(hud, 1, hud.BuildDrawPlan(1, Bar(Slot("a", rank: 1, max: 2)), false, -1, 0, true, false));

        var up = hud.BuildDrawPlan(1, Bar(Slot("a", rank: 2, max: 2)), false, -1, 1, true, false);
        Assert.Equal(true, FlagOf(up, "wcsSlot0", "justMastered"));
        Assert.Equal(true, FlagOf(up, "wcsSlot0", "pulse"));
        Assert.Equal(true, FlagOf(up, "wcsSlot0", "mastered"));
        Assert.Equal("2", TextOf(up, "wcsRank0"));
        Apply(hud, 1, up);

        // Still inside the 0.48s upgrade window: flash stays, no new writes.
        var during = hud.BuildDrawPlan(1, Bar(Slot("a", rank: 2, max: 2)), false, -1, 1.3f, true, false);
        Assert.Null(FlagOf(during, "wcsSlot0", "pulse"));
        Apply(hud, 1, during);
        var after = hud.BuildDrawPlan(1, Bar(Slot("a", rank: 2, max: 2)), false, -1, 2, true, false);
        Assert.Equal(false, FlagOf(after, "wcsSlot0", "justMastered"));
        Assert.Equal(false, FlagOf(after, "wcsSlot0", "pulse"));
    }

    [Fact]
    public void UltimateReadyFlashesButDisabledBarAndRefundDoNot()
    {
        using var hud = new SkillHud();
        var cooling = Bar(Slot("ult", rank: 1, max: 5, seconds: 3, ultimate: true));
        Apply(hud, 1, hud.BuildDrawPlan(1, cooling, false, -1, 0, true, false));
        var ready = hud.BuildDrawPlan(1,
            Bar(Slot("ult", rank: 1, max: 5, seconds: 0, ultimate: true)), false, -1, 1, true, false);
        Assert.Equal(true, FlagOf(ready, "wcsSlot0", "pulse"));
        Assert.NotEqual(true, FlagOf(ready, "wcsSlot0", "justMastered")); // not maxed
        Apply(hud, 1, ready);

        using var hud2 = new SkillHud();
        Apply(hud2, 1, hud2.BuildDrawPlan(1, Bar(Slot("a", rank: 2)), false, -1, 0, true, false));
        var refund = hud2.BuildDrawPlan(1, Bar(Slot("a", rank: 1)), false, -1, 1, true, false);
        Assert.Null(FlagOf(refund, "wcsSlot0", "pulse")); // stays off, no flash
        Apply(hud2, 1, refund);
        var disabledUp = hud2.BuildDrawPlan(1,
            Bar(Slot("a", rank: 3)) with { Disabled = true }, false, -1, 2, true, false);
        Assert.Equal(true, FlagOf(disabledUp, "wcsBar", "disabled"));
        Assert.Null(FlagOf(disabledUp, "wcsSlot0", "pulse"));
    }

    [Fact]
    public void IdentityChangeResetsTileAndVisibleSkill()
    {
        using var hud = new SkillHud();
        Apply(hud, 1, hud.BuildDrawPlan(1, Bar(Slot("a", rank: 2, max: 2)), false, -1, 0, true, false));
        Assert.True(hud.RecordPulse(1, "race_a", "a", 0.1f));

        var other = Bar(Slot("b", rank: 1)) with { RaceKey = "race_b", RaceName = "Race B" };
        var ops = hud.BuildDrawPlan(1, other, false, -1, 1, true, false);
        Assert.Equal("Race B", TextOf(ops, "wcsRace"));
        Assert.NotEqual(true, FlagOf(ops, "wcsSlot0", "justMastered"));
        Assert.NotEqual(true, FlagOf(ops, "wcsSlot0", "pulse")); // old pulse not carried over
        Assert.Equal(true, FlagOf(ops, "wcsIcon0", "icon_b"));
        Assert.Equal(false, FlagOf(ops, "wcsIcon0", "icon_a")); // variant replaced
        Apply(hud, 1, ops);
        Assert.False(hud.RecordPulse(1, "race_a", "a", 2));
        Assert.True(hud.RecordPulse(1, "race_b", "b", 2));
    }

    [Fact]
    public void PagesCycleThroughMoreThanCapacitySkills()
    {
        using var hud = new SkillHud();
        var bar = Bar(Enumerable.Range(0, 8).Select(i => Slot($"s{i}")).ToArray());
        var first = hud.BuildDrawPlan(1, bar, false, -1, 0, true, false);
        Assert.Equal("Cap s0", TextOf(first, "wcsCaption0"));
        Assert.Equal("Cap s5", TextOf(first, "wcsCaption5"));
        Assert.Equal(true, FlagOf(first, "wcsBar", "size6"));
        Apply(hud, 1, first);

        var second = hud.BuildDrawPlan(1, bar, false, -1, 6, true, false);
        Assert.Equal("Cap s6", TextOf(second, "wcsCaption0"));
        Assert.Equal("Cap s7", TextOf(second, "wcsCaption1"));
        Assert.Equal(true, FlagOf(second, "wcsBar", "size2"));
        Assert.Equal(false, FlagOf(second, "wcsBar", "size6"));
        Assert.Equal(true, FlagOf(second, "wcsCell2", "unused"));
        Apply(hud, 1, second);

        var wrapped = hud.BuildDrawPlan(1, bar, false, -1, 12, true, false);
        Assert.Equal("Cap s0", TextOf(wrapped, "wcsCaption0"));
        Assert.Equal(false, FlagOf(wrapped, "wcsCell2", "unused"));
    }

    [Fact]
    public void ItemsGrowShrinkAndClear()
    {
        using var hud = new SkillHud();
        var three = Bar(Slot("a")) with { Items = new[] { "axe", "axe", "shield" } };
        Apply(hud, 1, hud.BuildDrawPlan(1, three, false, -1, 0, true, false));

        var one = Bar(Slot("a")) with { Items = new[] { "shield" } };
        var shrink = hud.BuildDrawPlan(1, one, false, -1, 1, true, false);
        Assert.Equal(true, FlagOf(shrink, "wcsItem0", "shield"));
        Assert.Equal(false, FlagOf(shrink, "wcsItem0", "axe"));
        Assert.Equal(false, FlagOf(shrink, "wcsItem1", "active"));
        Assert.Equal(false, FlagOf(shrink, "wcsItem2", "active"));
        Assert.Null(FlagOf(shrink, "wcsItem0", "active")); // already active
        Apply(hud, 1, shrink);

        var none = hud.BuildDrawPlan(1, Bar(Slot("a")), false, -1, 2, true, false);
        Assert.Equal(false, FlagOf(none, "wcsItem0", "active"));
        Assert.Equal(false, FlagOf(none, "wcsItems", "shown"));
        Apply(hud, 1, none);

        var regrow = hud.BuildDrawPlan(1, one, false, -1, 3, true, false);
        Assert.Equal(true, FlagOf(regrow, "wcsItem0", "active"));
        Assert.Equal(true, FlagOf(regrow, "wcsItems", "shown"));
    }

    [Fact]
    public void XpShieldAndPointsTransitionsReplaceVariantClasses()
    {
        using var hud = new SkillHud();
        var bar = Bar(Slot("a")) with { Unspent = 1 };
        Apply(hud, 1, hud.BuildDrawPlan(1, bar, false, shield: 40, 0, true, false));

        var next = Bar(Slot("a")) with { Xp = 75, Unspent = 0 };
        var ops = hud.BuildDrawPlan(1, next, false, shield: -1, 1, true, false);
        Assert.Equal(false, FlagOf(ops, "wcsXp", "x50"));
        Assert.Equal(true, FlagOf(ops, "wcsXp", "x75"));
        Assert.Equal(false, FlagOf(ops, "wcsShieldTrack", "charged"));
        Assert.DoesNotContain(ops, op => op.Id == "wcsShield"); // stale class left, track hidden
        Assert.Equal(false, FlagOf(ops, "wcsBar", "hasPoints"));
        Assert.Null(TextOf(ops, "wcsPoints")); // not rewritten when spent out

        Apply(hud, 1, ops);
        var shielded = hud.BuildDrawPlan(1, next, false, shield: 0, 2, true, false);
        Assert.Equal(true, FlagOf(shielded, "wcsShieldTrack", "charged"));
        Assert.Equal(true, FlagOf(shielded, "wcsShield", "x0"));
        Assert.Equal(false, FlagOf(shielded, "wcsShield", "x40"));
    }

    [Fact]
    public void RecordPulseNeedsShownBarAndRateLimits()
    {
        using var hud = new SkillHud();
        Assert.False(hud.RecordPulse(1, "race_a", "a", 0)); // never drawn
        var bar = Bar(Slot("a", rank: 2), Slot("b", rank: 0));
        var ops = hud.BuildDrawPlan(1, bar, false, -1, 0, true, false);
        Assert.False(hud.RecordPulse(1, "race_a", "a", 0)); // plan not applied yet
        Apply(hud, 1, ops);

        Assert.True(hud.RecordPulse(1, "race_a", "a", 1));
        Assert.False(hud.RecordPulse(1, "race_a", "a", 1.5f)); // inside cooldown
        Assert.False(hud.RecordPulse(1, "race_a", "nope", 2));
        Assert.False(hud.RecordPulse(2, "race_a", "a", 2)); // other slot
        Assert.True(hud.RecordPulse(1, "race_a", "a", 1.81f));

        // Trigger flash shows in the next plan and fades after 0.42s.
        var flash = hud.BuildDrawPlan(1, bar, false, -1, 2.0f, true, false);
        Assert.Equal(true, FlagOf(flash, "wcsSlot0", "pulse"));
        Assert.NotEqual(true, FlagOf(flash, "wcsSlot1", "pulse")); // unlearned
        Apply(hud, 1, flash);
        var faded = hud.BuildDrawPlan(1, bar, false, -1, 2.3f, true, false);
        Assert.Equal(false, FlagOf(faded, "wcsSlot0", "pulse"));
    }

    [Fact]
    public void ForgetAndClearToastsResetSlotState()
    {
        using var hud = new SkillHud();
        hud.ShowToastAt(1, "Notice", "hi", 60, recap: false, now: 0);
        var bar = Bar(Slot("a"));
        Apply(hud, 1, hud.BuildDrawPlan(1, bar, false, -1, 0, true, false));

        hud.ClearToasts();
        var cleared = hud.BuildDrawPlan(1, bar, false, -1, 1, true, false);
        Assert.Equal(false, FlagOf(cleared, "wcsNotice", "shown"));
        Apply(hud, 1, cleared);

        hud.Forget(1);
        Assert.False(hud.RecordPulse(1, "race_a", "a", 2));
        var redraw = hud.BuildDrawPlan(1, bar, false, -1, 2, true, false);
        Assert.Equal("Race A", TextOf(redraw, "wcsRace")); // cache forgotten: full redraw
        Assert.Equal(true, FlagOf(redraw, "wcsBar", "shown"));
        hud.Forget(404); // unknown slot is a no-op
    }

    [Fact]
    public void ApplyCommitsCacheOnlyAfterSuccessfulWrite()
    {
        using var hud = new SkillHud();
        hud.ShowToastAt(1, "Notice", "hi", 60, recap: false, now: 0);
        var ops = hud.BuildDrawPlan(1, null, false, -1, 0, true, false);
        Assert.Throws<InvalidOperationException>(() => hud.ApplyDrawPlan(1, ops,
            (id, _) => { if (id == "wcsNoticeBody") throw new InvalidOperationException("native"); },
            (_, _, _) => { }));

        // Title committed before the failure; body and flags are re-emitted.
        var retry = hud.BuildDrawPlan(1, null, false, -1, 1, true, false);
        Assert.Null(TextOf(retry, "wcsNoticeTitle"));
        Assert.Equal("hi", TextOf(retry, "wcsNoticeBody"));
        Assert.Equal(true, FlagOf(retry, "wcsNotice", "shown"));
    }
    [Theory]
    [InlineData(0,10,0)]
    [InlineData(1,10,10)]
    [InlineData(5,10,50)]
    [InlineData(12,10,100)]
    [InlineData(2,0,100)]
    public void MiniSweep(int left,int total,int expected) =>
        Assert.Equal(expected,MiniState.Arc(left,total));

    [Theory]
    [InlineData((int)HudDesign.Arcane)]
    [InlineData((int)HudDesign.Eclipse)]
    [InlineData((int)HudDesign.Totem)]
    public void TakeoverUsesBotVitalsAndAmmoUntilControlEnds(int design)
    {
        var world = new FakeSkillWorld { Clip = 12, Reserve = 46 };
        var viewer = world.Owner;
        var bot = world.Pawn(world.Victim)!;
        world.Hp[2] = 63;
        world.Armor[2] = 41;
        world.ControlledPawnValue = bot;
        var hud = new SkillHud();
        hud.SelectLayout(true);
        var bar = Bar(Slot("skill"));
        Assert.Same(world.Pawn(viewer), MiniState.ResolveHudPawn(world, viewer));
        world.Alive.Remove(viewer);
        Assert.Null(MiniState.ResolveHudPawn(world, viewer)); // watching is not controlling

        world.ControllingBotValue = true;
        var pawn = MiniState.ResolveHudPawn(world, viewer);
        Assert.Same(bot, pawn);
        Assert.False(world.PawnAlive(viewer));
        var mini = MiniState.Capture(world, viewer, pawn!, null) with { Style = (HudDesign)design };
        var ops = hud.BuildDrawPlan(1, bar, false, -1, 10, pawn != null, false, mini: mini);
        Assert.True(FlagOf(ops, "miRoot", "Mini"));
        Assert.Equal(mini.Style == HudDesign.Totem ? "63 / 100" : "63", TextOf(ops, "miHp"));
        Assert.Equal("41", TextOf(ops, "miArmor"));
        Assert.Equal("AK47", TextOf(ops, "miGun"));
        Assert.Equal("12", TextOf(ops, "miClip"));
        Assert.Equal("/ 46", TextOf(ops, "miReserve"));
        Apply(hud, 1, ops);
        world.Clip--;
        var fired = MiniState.Capture(world, viewer, pawn!, null) with { Style = mini.Style };
        Assert.Equal("11", TextOf(hud.BuildDrawPlan(1, bar, false, -1, 11, true, false, mini: fired), "miClip"));

        world.ControllingBotValue = false;
        Assert.Null(MiniState.ResolveHudPawn(world, viewer));
        Assert.False(FlagOf(hud.BuildDrawPlan(1, null, false, -1, 12, false, false), "miRoot", "Mini"));
        world.Alive.Add(viewer);
        Assert.Same(world.Pawn(viewer), MiniState.ResolveHudPawn(world, viewer));
    }

    [Fact]
    public void TakeoverFallsBackToBotOwnerOrAssignedPawnButNeverADeadBody()
    {
        var world = new FakeSkillWorld { ControllingBotValue = true };
        world.Alive.Remove(world.Owner);
        world.OriginalBotPawnValue = world.Pawn(world.Victim);
        Assert.Same(world.OriginalBotPawnValue, MiniState.ResolveHudPawn(world, world.Owner));
        world.OriginalBotPawnValue = null;
        Assert.Same(world.Pawn(world.Owner), MiniState.ResolveHudPawn(world, world.Owner));
        world.PawnEntityAliveValue = false;
        Assert.Null(MiniState.ResolveHudPawn(world, world.Owner));
    }

    [Fact]
    public void MiniToClassicAndDeath()
    {
        var hud = new SkillHud();
        hud.SelectLayout(true);
        var bar = Bar(Enumerable.Range(0,6).Select(i=>Slot("skill"+i,5,5,7) with {Arc=70}).ToArray());
        var mini = new MiniState(84,150,90,1000,"race_flame_predator","GLOCK-18","19","/ 3");
        var ops = hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini);
        Assert.True(FlagOf(ops,"miRoot","Mini"));
        Assert.Equal("$1,000",TextOf(ops,"miMoney"));
        Assert.True(FlagOf(ops,"miHpFill","liquid56"));
        Assert.True(FlagOf(ops,"miPortrait","race_flame_predator"));
        Assert.Equal("/ 3",TextOf(ops,"miReserve"));
        Assert.True(FlagOf(ops,"miShade5","cd70"));
        Assert.True(FlagOf(ops,"wcsSlot5","mastered"));
        Apply(hud,1,ops);
        Assert.Empty(Apply(hud,1,hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini)));
        Assert.Null(FlagOf(hud.BuildDrawPlan(2,bar,false,-1,10,true,false),"miRoot","Mini"));
        Assert.False(FlagOf(hud.BuildDrawPlan(1,null,true,-1,11,false,false),"miRoot","Mini"));
        Assert.False(FlagOf(hud.BuildDrawPlan(1,bar,false,-1,11,true,false),"miRoot","Mini"));
        var changed=hud.BuildDrawPlan(1,bar,false,-1,11,true,false,mini:mini with { Gun="C4",Clip="",Reserve="" });
        Assert.False(FlagOf(changed,"miMag","shown"));
        Assert.Equal("",TextOf(changed,"miClip"));
    }

    [Theory]
    [InlineData(0,0,0)]
    [InlineData(25,50,0)]
    [InlineData(50,100,0)]
    [InlineData(75,100,50)]
    [InlineData(100,100,100)]
    public void EclipseXpFillsAroundPortrait(int xp, int left, int right)
    {
        using var hud = new SkillHud();
        hud.SelectLayout(true);
        var mini = new MiniState(80,100,60,0,"race_custom","P250","10","/ 3"){Style=HudDesign.Eclipse};
        var bar = Bar(Slot("a")) with { Xp = xp };
        var ops = hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini);
        Assert.True(FlagOf(ops,"miXp","x"+left));
        Assert.True(FlagOf(ops,"miXpRight","x"+right));
    }

    [Theory]
    [InlineData(0, 13, 0)]
    [InlineData(1, 30, 1)]
    [InlineData(11, 13, 11)]
    [InlineData(30, 30, 13)]
    [InlineData(32, 30, 13)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 200, 0)]
    [InlineData(1, 200, 1)]
    [InlineData(100, 200, 7)]
    [InlineData(200, 200, 13)]
    public void TotemMagazineTicks(int clip, int capacity, int expected)
        => Assert.Equal(expected,MiniState.Ticks(clip, capacity));

    [Theory]
    [InlineData(4,1,11)]
    [InlineData(0,5,3)]
    [InlineData(1,0,9)]
    [InlineData(3,3,8)]
    [InlineData(10,2,14)]
    [InlineData(1,11,1)]
    public void CenterEffectsAcrossBothGroups(int buffs,int debuffs,int balance)
    {
        var fx = new EffectsHud();
        for (int i=0;i<buffs;i++) fx.Buffs.Add(new("wing","Gravity","Demo"));
        for (int i=0;i<debuffs;i++) fx.Debuffs.Add(new("snow","Slow","Demo"));
        foreach (var style in Enum.GetValues<HudDesign>())
        {
            using var hud = new SkillHud();
            hud.SelectLayout(true);
            var mini = style == HudDesign.Classic ? null : new MiniState(80,100,60,0,"race_custom","P250","10","/ 3"){Style=style};
            var ops = hud.BuildDrawPlan(1,Bar(Slot("a")),false,-1,10,true,false,effects:fx,mini:mini);
            Assert.Equal(mini != null && buffs > 0, FlagOf(ops,"fxSide0","balance"+balance) == true);
            Assert.Equal(mini != null && debuffs > 0, FlagOf(ops,"fxSide1","balance"+balance) == true);
        }
    }

    [Fact]
    public void ItemRowOnlyReservesSpaceWhileVisible()
    {
        foreach (var style in new[] { HudDesign.Arcane, HudDesign.Eclipse, HudDesign.Totem })
        {
            using var hud = new SkillHud();
            hud.SelectLayout(true);
            var mini = new MiniState(80,100,60,0,"race_custom","P250","10","/ 3"){Style=style};
            var empty = Bar(Slot("a"));
            var full = empty with { Items = new[] { "axe" } };
            foreach (var (bar,hidden,visible) in new[]{(full,false,true),(empty,false,false),(full,false,true),(full,true,false)})
            {
                var ops = hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini,hideBar:hidden);
                Assert.Equal(visible,FlagOf(ops,"miRoot","hasItems"));
                if (!hidden) Assert.Equal(visible,FlagOf(ops,"wcsItems","shown"));
                Apply(hud,1,ops);
            }
        }
    }

    [Fact]
    public void AllStylesCanSwitchDuringACooldown()
    {
        var hud=new SkillHud();hud.SelectLayout(true);
        foreach (var n in new[]{4,5,6}) {
            var bar=Bar(Enumerable.Range(0,n).Select(i=>Slot("s"+i,4,4,5) with {Arc=40}).ToArray());
            foreach(var style in new[]{HudDesign.Arcane,HudDesign.Eclipse,HudDesign.Totem}) {
                Assert.Equal(style,HudDesignCycle.Parse(HudDesignCycle.Save(style,false)));
                var mini=new MiniState(70,100,60,1500,"race_field_medic","GLOCK-18","10","/ 3"){Style=style};
                var ops=hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini);
                Assert.True(FlagOf(ops,"miRoot",style == HudDesign.Arcane ? "skinVeil" : "skin"+style));
                var calls=Apply(hud,1,ops);
                Assert.Empty(Apply(hud,1,hud.BuildDrawPlan(1,bar,false,-1,10,true,false,mini:mini)));
            }
            var back=hud.BuildDrawPlan(1,bar,false,-1,11,true,false);
            Assert.False(FlagOf(back,"miRoot","skinTotem"));
            Apply(hud,1,back);
        }
    }
}
