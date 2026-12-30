using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    private static readonly DateTimeOffset Sunday = DateTimeOffset.Parse("2026-12-27T22:59:00Z");
    private WeeklyCalendar StartWeekly(Folder folder)
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        var calendar = new WeeklyCalendar(folder.FullName, () => registry.Races, Assert.Fail) { Clock = () => Sunday };
        Directory.CreateDirectory(calendar.ConfigDirectory);
        File.Copy(Path.Combine(MenuDir(), "weekly.json"), Path.Combine(calendar.ConfigDirectory, "weekly.json"), true);
        File.Copy(Path.Combine(MenuDir(), "weekly-objectives.json"), Path.Combine(calendar.ConfigDirectory, "weekly-objectives.json"), true);
        File.Copy(Path.Combine(MenuDir(), "wcs.json"), Path.Combine(calendar.ConfigDirectory, "wcs.json"), true);
        menus.Weekly = calendar;
        calendar.Reload();
        Assert.NotNull(calendar.Current);
        return calendar;
    }

    [Fact]
    public void WeeklyUpgradePreservesExistingDrawUntilRollover()
    {
        using var folder = new Folder();
        WeeklyCalendar Calendar() => new(folder.FullName, () => registry.Races, Assert.Fail) { Clock = () => Sunday };
        var original = Calendar();
        Directory.CreateDirectory(original.ConfigDirectory);
        File.Copy(Path.Combine(MenuDir(), "weekly.json"), Path.Combine(original.ConfigDirectory, "weekly.json"));
        original.Reload();
        var before = original.Current!;
        session.Weekly.Sync(before);
        session.Weekly.Counts[0] = 1;

        File.Copy(Path.Combine(MenuDir(), "weekly-objectives.json"), Path.Combine(original.ConfigDirectory, "weekly-objectives.json"));
        var updated = Calendar();
        updated.Reload();
        Assert.Equal(before.Tasks, updated.Current!.Tasks);
        Assert.Equal(before.Reserves, updated.Current.Reserves);
        Assert.False(session.Weekly.Sync(updated.Current));
        Assert.Equal(1, session.Weekly.Counts[0]);
        updated.Clock = () => Sunday.AddMinutes(1);
        Assert.Equal(2, updated.Current!.Tasks.Count(t => t.Race != null));
    }

    [Fact]
    public void WeeklyEachRaceDrawsOnlyItsOwnTwoObjectives()
    {
        var pool = WeeklyRules.Read(MenuDir()).Pool;
        Assert.Equal(21, registry.Races.Count);
        foreach (var race in registry.Races)
        {
            var rules = new WeeklyRules { Pool = pool, Races = [race.Key] };
            var plan = rules.Generate(Sunday, registry.Races);
            Assert.Equal(2, plan.Tasks.Count(t => t.Race == race.Key));
            Assert.All(plan.Tasks.Concat(plan.Reserves), t => Assert.True(t.Eligible(race)));
            Assert.Equal(6, plan.Tasks.Select(t => t.Event).Distinct().Count());
        }
    }

    [Fact]
    public void WeeklyBombCombinesPlantsAndDefusesAndSkillRequiresExactKey()
    {
        var rules = WeeklyRules.Read(MenuDir());
        var plan = rules.Generate(Sunday, registry.Races) with
        {
            Race = "human_alliance",
            Tasks = [rules.Pool.Single(t => t.Event == "bomb"), rules.Pool.Single(t => t.Event == "skill:bash")]
        };
        var book = session.Weekly;
        book.Sync(plan);
        Assert.False(book.Record(plan, "explosion", 1));
        Assert.False(book.Record(plan, "skill:teleport", 1));
        Assert.True(book.Record(plan, "plants", 3));
        Assert.True(book.Record(plan, "defuses", 1));
        Assert.False(book.Record(plan, "plants", 1));
        Assert.True(book.Record(plan, "skill:bash", 1));
        Assert.Equal(4, book.Counts[0]);
        Assert.Equal(1, book.Counts[1]);
        Assert.Equal(1, book.Completed);
    }

    [Theory]
    [InlineData(0, 30, 0)]
    [InlineData(21, 30, 70)]
    [InlineData(9893, 10000, 99)]
    [InlineData(9999, 10000, 99)]
    [InlineData(10000, 10000, 100)]
    [InlineData(5, 6, 83)]
    public void WeeklyMeterMatchesBadge(int count, int goal, int expected)
        => Assert.Equal(expected, WcsMenuService.WeeklyPercent(count, goal));

    [Fact]
    public void WeeklyBonusDirectClaimStopsAtThreshold()
    {
        using var folder = new Folder();
        var plan = StartWeekly(folder).Current!;
        var book = session.Weekly;
        book.Sync(plan);
        foreach (var t in plan.Tasks)
        {
            if (t.Event is "double" or "triple" or "quad")
            {
                for (int i = 0; i < t.Goal; i++)
                {
                    book.ResetLife();
                    for (int k = 0; k < 4; k++) book.Record(plan, "kills");
                }
            }
            else book.Record(plan, t.Event, t.Goal);
        }
        menus.OpenWeekly(Player);
        Assert.Equal("CLAIM", Page.Cards[Option("Weekly Bonus")].Badge);
        Assert.Equal("ui_pct_100", Page.Cards[Page.ItemOptions[0]].Meter);
        Click("Weekly Bonus");
        Assert.Equal("dashboard", Page.Layout);
        Assert.Equal("CLAIMED", Page.Cards[Option("Weekly Bonus")].Badge);
        Assert.Equal(250, book.Points);
        Click("Weekly Tasks");
        Assert.Contains("6 / 6 complete", Page.Context);
    }

    [Fact]
    public void WeeklyHudDesignMenuShowsOnlySupportedPositions()
    {
        using var folder = new Folder();
        config.AdminSteamIds.Add(101);
        StartWeekly(folder);
        config.DefaultHudDesign = "Classic";
        menus.ExtendedHud=()=>true;
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        Click("HUD Design");
        Assert.Equal("Arcane",Page.Details[Option("HUD Design")]);
        foreach (var label in new[]{"Beside radar","Below radar","Beside armor","Off","Beside radar"})
        {
            Assert.Equal(label,Page.Details[Option("Weekly")]);
            var current = HudPreference.Parse(session.ToDbRecords().Player.HudPreference);
            if (label == "Beside armor") Assert.Equal(RadarMode.Armor,current.Radar.Arcane);
            Click("Weekly");
        }
        Click("HUD Design");
        Assert.Equal("Eclipse",Page.Details[Option("HUD Design")]);
        foreach (var label in new[]{"Beside radar","Below radar","Beside armor","Off"})
        {
            Assert.Equal(label,Page.Details[Option("Weekly")]);
            var radar = HudPreference.Parse(session.ToDbRecords().Player.HudPreference).Radar;
            Assert.Equal(RadarMode.Below,radar.Arcane);
            if (label == "Beside armor") Assert.Equal(RadarMode.Armor,radar.Eclipse);
            Click("Weekly");
        }
    }

    [Fact]
    public void WeeklyRadarCyclesIndependentlyAndRestoresClassic()
    {
        using var folder = new Folder();
        var plan = StartWeekly(folder).Current!;
        session.CurrentRaceKey = plan.Race;
        session.WeeklyHudPosition = 3;
        var bar = SkillBarState.Demo(registry.GetRace(plan.Race)!, 0);
        using var hud = new SkillHud();
        hud.SelectLayout(true);
        var prefs = RadarSettings.Parse(["Classic"]); var active = new HashSet<string>();
        Assert.Null(prefs.Resolve(HudDesign.Classic,true));
        Assert.Equal(RadarMode.Off,prefs.Resolve(HudDesign.Eclipse,false));
        foreach (var style in new[] { HudDesign.Arcane, HudDesign.Eclipse, HudDesign.Totem })
        {
            var mini = new MiniState(70,100,60,1500,"race_field_medic","GLOCK-18","10","/ 3"){Style=style};
            var expected = new[]{"miBeside","miBelow","miArmorSide","off"};
            foreach (var anchor in expected)
            {
                var view = WeeklyHud.Capture(session,plan,preview:true,radar:prefs.Resolve(style,true));
                var ops = hud.BuildDrawPlan(1, bar,false,-1,0,true,false,view,mini:mini);
                hud.ApplyDrawPlan(1,ops,(_,_)=>{},(id,flag,on)=> {
                    if (id!="wkHud") return;
                    if (on) active.Add(flag); else active.Remove(flag);
                });
                Assert.Equal(anchor != "off",active.Contains("shown"));
                if (anchor!="off") Assert.Contains(anchor,active);
                prefs = prefs.Cycle(style,true);
                Assert.Equal(prefs,RadarSettings.Parse(prefs.Save(style,false).Split('|')));
            }
        }
        Assert.Equal(3,session.WeeklyHudPosition);
        Assert.Equal(RadarMode.Beside,prefs.Resolve(HudDesign.Arcane,true));
    }

    [Fact]
    public void WeeklyHudTracksProgressAndSettingsWithoutChangingSkillBar()
    {
        using var folder = new Folder();
        var plan = StartWeekly(folder).Current!;
        session.CurrentRaceKey = plan.Race;
        var bar = SkillBarState.Demo(registry.GetRace(plan.Race)!, 0);
        using var hud = new SkillHud();
        hud.SelectLayout(true);
        var view = WeeklyHud.Capture(session, plan);
        Assert.NotNull(view);
        var ops = hud.BuildDrawPlan(1, bar, false, -1, 0, true, false, view);
        Assert.Contains(ops, o => o.Id == "wkHud" && o.On);
        Assert.Equal(6, ops.Count(o => o.Id.StartsWith("wkFill") && o.On));
        for (int i = 0; i < plan.Tasks.Length; i++)
            Assert.Contains(ops, o => o.Id == $"wkReward{i}" && o.Text == plan.Tasks[i].Reward.HudLabel);
        Assert.Equal("(1,000 RXP)", new WeeklyReward(Rested: 1000).HudLabel);
        Assert.Equal("(500 XP + 2 Bank Lv. + 50 CP)", new WeeklyReward(Xp: 500, Bank: 2, Points: 50).HudLabel);
        hud.ApplyDrawPlan(1, ops, (_, _) => {}, (_, _, _) => {});
        Assert.DoesNotContain(hud.BuildDrawPlan(1, bar, false, -1, 0, true, false, view),
            o => o.Id.StartsWith("wk"));
        session.Weekly.Counts[0] = plan.Tasks[0].Goal;
        view = WeeklyHud.Capture(session, plan);
        ops = hud.BuildDrawPlan(1, bar, false, -1, 0, true, false, view);
        Assert.Contains(ops, o => o.Id == "wkFill0" && o.Flag == "wk100" && o.On);
        Assert.Contains(ops, o => o.Id == "wkRow0" && o.Flag == "ready" && o.On);
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        var parent = Page.PrevMenu;
        Assert.Equal("Settings", parent!.Title);
        int previews = 0;
        menus.PreviewHud = _ => previews++;
        foreach (var anchor in new[] { "besideRadar", "belowScore", "betweenBuyArmor", "belowRadar" })
        {
            Click("Weekly");
            if (anchor == "belowRadar")
            {
                Assert.False(session.ToDbRecords().Player.WeeklyHudEnabled);
                Assert.Equal("Off", Page.Details[Option("Weekly")]);
                Assert.Null(WeeklyHud.Capture(session, plan));
                Assert.Null(WeeklyHud.Capture(session, plan, "Weekly race", preview: true));
                Click("Weekly");
            }
            var snapshot = WeeklyHud.Capture(session, plan, "Weekly race", preview: true);
            var preview = hud.BuildDrawPlan(2, bar, true, -1, 0, false, false, snapshot);
            Assert.Contains(preview, o => o.Id == "wkHud" && o.Flag == anchor && o.On);
            Assert.Contains(preview, o => o.Id == "wkRace" && o.Text == "Weekly race");
            Assert.Contains(preview, o => o.Id == "wcsBar" && o.Flag == "shown" && o.On);
            Assert.True(session.WeeklyHudEnabled);
        }
        Assert.Same(parent, Page.PrevMenu);
        Assert.Equal(5, previews);
        config.DefaultHudDesign = "Classic";
        menus.ExtendedHud = () => true;
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        Assert.Equal(4, Page.ItemOptions.Count);
        Click("Skillbar");
        Click("Skillbar");
        Assert.Equal(2, session.SkillHudPosition);
        Assert.Equal(8, previews);
        Click("Skillbar");
        Assert.Equal(3, session.ToDbRecords().Player.SkillHudPosition);
        Assert.Equal("Off", Page.Details[Option("Skillbar")]);
        var hidden = hud.BuildDrawPlan(7, bar, false, -1, 0, true, false, view, hideBar: true);
        Assert.Contains(hidden, o => o.Id == "wkHud" && o.On);
        Assert.Contains(hidden, o => o.Id == "wcsBar" && o.Flag == "shown" && !o.On);
        Click("Skillbar");
        Assert.Equal(0, session.SkillHudPosition);
        Click("Buffs & Debuffs");
        Assert.False(session.ToDbRecords().Player.EffectsHudEnabled);
        Assert.Equal("Off", Page.Details[Option("Buffs & Debuffs")]);
        Click("Buffs & Debuffs");
        Assert.True(session.ToDbRecords().Player.EffectsHudEnabled);
        var fx = new EffectsHud();
        for (int i=0; i<10; i++) fx.Buffs.Add(new("blitz","Speed","+10%"));
        fx.Debuffs.Add(new("snow","Slow","-10%",40));
        var draw = hud.BuildDrawPlan(5,bar,false,-1,0,true,false,effects:fx);
        Assert.Contains(draw, o => o.Id=="fxValue7" && o.Text=="+3");
        Assert.Contains(draw, o => o.Id=="fxSweep8" && o.Flag=="arc40" && o.On);
        hud.ApplyDrawPlan(5, draw, (_,_)=>{},(_,_,_)=>{});
        Assert.DoesNotContain(hud.BuildDrawPlan(5,bar,false,-1,0,true,false,effects:fx),o=>o.Id.StartsWith("fx"));
        Assert.Equal(2,hud.BuildDrawPlan(5,null,true,-1,0,false,false).Count(o=>o.Id.StartsWith("fxSide") && !o.On));
        Assert.Contains(hud.BuildDrawPlan(3, bar, true, -1, 0, false, false, left: true),
            o => o.Id == "wcsBar" && o.Flag == "bottomLeft" && o.On);
        Assert.Contains(hud.BuildDrawPlan(1, bar, false, -1, 0, true, false),
            o => o.Id == "wkHud" && !o.On);
        Assert.True(session.ToDbRecords().Player.WeeklyHudEnabled);
        Assert.Equal(1, session.Weekly.Completed);
        session.CurrentRaceKey = "other";
        var paused = WeeklyHud.Capture(session, plan, "Undead Scourge");
        Assert.NotNull(paused);
        using var otherHud = new SkillHud();
        otherHud.SelectLayout(true);
        var pausedOps = otherHud.BuildDrawPlan(1, bar, false, -1, 0, true, false, paused);
        Assert.Contains(pausedOps, o => o.Id == "wkRace" && o.Text == "Undead Scourge");
        Assert.Contains(pausedOps, o => o.Id == "wkScore" && o.Text == "Paused");
        Assert.Equal(1, session.Weekly.Completed);
        session.CurrentRaceKey = plan.Race;
        Assert.False(WeeklyHud.Capture(session, plan)!.Value.Paused);
    }

    [Fact]
    public void WeeklyRolloverRestartsAndOverrides()
    {
        using var folder = new Folder();
        var c = StartWeekly(folder);
        var plan = c.Current!;
        Assert.Equal(6, plan.Tasks.Select(t => t.Event).Distinct().Count());
        Assert.True(plan.CountBots);
        var file = Path.Combine(c.ConfigDirectory, "weekly.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"countBots\": true", "\"countBots\": false"));
        c.Reload();
        Assert.Equal(plan with { CountBots = false }, c.Current);
        c = StartWeekly(folder);
        Assert.True(c.Current!.CountBots);
        Assert.Equal(plan.Tasks.Select(t => t.Id), c.Current.Tasks.Select(t => t.Id));
        plan = c.Current;
        Assert.True(c.Redraw(plan));
        Assert.False(c.Redraw(plan));
        Assert.NotEqual(plan.Race, c.Current!.Race);
        var restarted = StartWeekly(folder);
        Assert.Equal(c.Current.Tasks.Select(t => t.Id), restarted.Current!.Tasks.Select(t => t.Id));
        Assert.Equal(1, restarted.Current.Revision);
        restarted.Clock = () => Sunday.AddMinutes(1);
        Assert.Equal(plan.Start.AddDays(7), restarted.Current!.Start);
        Assert.Equal(0, restarted.Current.Revision);
        var rules = WeeklyRules.Read(MenuDir());
        rules.Overrides.Add(plan.Start, new("undead_scourge", "Rise of the Undead",
            ["rounds","kills","damage","wins","leech","triple"],false));
        rules.Validate();
        Assert.False(rules.Generate(Sunday,registry.Races).CountBots);
        Assert.True(rules.Generate(Sunday.AddMinutes(1),registry.Races).CountBots);
    }

    [Fact]
    public void WeeklyTripleWindowAndPayoutLedger()
    {
        var rules = WeeklyRules.Read(MenuDir());
        var plan = rules.Generate(Sunday, registry.Races) with {
            Tasks = [rules.Pool.Single(t => t.Event == "triple")], Required = 1 };
        var book = session.Weekly;
        book.Sync(plan);
        foreach (float time in new float[] { 0, 9, 11 }) book.Record(plan, "kills", 1, time);
        Assert.Equal(0, book.Completed);
        book.ResetLife();
        foreach (float time in new float[] { 12, 14, 22 }) book.Record(plan, "kills", 1, time);
        Assert.Equal(1, book.Completed);
        Assert.Equal(2, book.Claim(plan, -1, session, registry.GetRace(plan.Race)!, config).Count);
        session.Weekly = book = WeeklyBook.Parse(book.Serialize());
        var redraw = plan with { Revision = 1 };
        book.Sync(redraw);
        Assert.Empty(book.Claim(redraw, -1, session, registry.GetRace(plan.Race)!, config));
        Assert.Equal(300, book.Points);
        book.Sync(rules.Generate(Sunday.AddDays(7),registry.Races));
        Assert.True(Assert.Single(book.History).Won);
        Assert.False(book.BonusClaimed);
        Assert.Equal(1, book.Streak);
    }

    [Fact]
    public void WeeklyPanoramaTransitionsAndAdminControls()
    {
        using var folder = new Folder();
        var c = StartWeekly(folder);
        var active = new HashSet<(string Id, string Name)>();
        void Check(string layout)
        {
            Assert.Equal(layout, Page.Layout);
            PanoramaMenus.BuildListRenderPlan(1, Page, new());
            var target = PanoramaMenus.MenuClasses(Page, menus.Catalog.Settings);
            PanoramaMenus.SyncClasses(active, target, (_, _, _) => { });
            Assert.True(active.SetEquals(target));
        }
        Assert.True(menus.OpenHome(Player));
        Click("Player Profile");
        Click("Weekly Challenge");
        Check("dashboard");
        Click("Weekly Tasks");
        Check("list");
        var home = Assert.IsType<PanoramaList>(Page.PrevMenu);
        home.Reopen!();
        Check("dashboard");
        Click("Reroll Task");
        var first = c.Current!.Tasks[0];
        Click(first.Label);
        Check("admin_confirm");
        Click("Confirm");
        Check("list");
        Assert.Equal(first.Reward, session.Weekly.TaskAt(c.Current, 0).Reward);
        Assert.NotEqual(first.Event, session.Weekly.TaskAt(c.Current, 0).Event);
        Assert.IsType<PanoramaList>(Page.PrevMenu).Reopen!();
        Click("History & Streak");
        Check("stats_rank");
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Click("Server Settings");
        Click("Weekly Challenge");
        Click("Count bot opponents");
        Assert.False(config.WeeklyCountBots);
        string file = Path.Combine(c.ConfigDirectory, "wcs.json");
        Assert.Contains("\"weekly_count_bots\": false", File.ReadAllText(file));
        Click("Count bot opponents");
        Assert.True(config.WeeklyCountBots);
        Click("Use weekly schedule");
        Assert.Null(config.WeeklyCountBots);
        Click("Redraw");
        Click("Confirm");
        Assert.Equal(1,c.Current.Revision);
        Click("Redraw");
        screen.Admin = false;
        Click("Confirm");
        Assert.Equal(1,c.Current.Revision);
    }
}
