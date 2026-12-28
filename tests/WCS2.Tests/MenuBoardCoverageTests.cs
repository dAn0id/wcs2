using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

// Board flows the earlier menu suites did not reach: the dashboard command
// groups, skill-board spending, maintenance/player admin boards, configured
// action dispatch and placeholders, statistics failure/fallback paths and
// the Panorama open/click/render cores behind their native glue.
public partial class MenuWorkflowTests
{
    private PanoramaList OpenDashboard()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        Assert.True(menus.OpenHome(Player));
        Assert.Equal("hero_3", Page.Layout);
        return Page;
    }

    private PanoramaList OpenCommandsBoard()
    {
        OpenDashboard();
        Click("Settings & Commands");
        Assert.Equal("All Commands", Page.Title);
        return Page;
    }

    [Fact]
    public void CommandsRaceGroupRoutesToChangeInfoAndCategories()
    {
        OpenCommandsBoard();
        Click("Race");
        Assert.Equal("list", Page.Layout);
        Click("Change Race");
        Assert.Equal("Change Race", Page.Title);

        OpenCommandsBoard();
        Click("Race");
        Click("Race Info");
        Assert.Equal("Race Info", Page.Title);

        OpenCommandsBoard();
        Click("Race");
        Click("Categories & Favorites");
        Assert.Equal("Select Race Category", Page.Title);
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("All races"));
    }

    [Fact]
    public void CommandsSkillsGroupSpendsShowsAndResetsWithStaleGuard()
    {
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 10;
        session.CurrentProgress.Unused = 3;
        session.SetSkillLevel(race.Skills[0].Key, 2);

        OpenCommandsBoard();
        Click("Skills");
        Click("Spend Skills");
        Assert.Equal("hero_4", Page.Layout);

        OpenCommandsBoard();
        Click("Skills");
        Click("Show My Skills");
        Assert.Equal("dashboard", Page.Layout);
        Assert.Equal(race.Name, Page.ItemOptions[0].Text);

        // Reset asks first; cancelling keeps the invested points.
        OpenCommandsBoard();
        Click("Skills");
        var group = Page;
        Click("Reset Skills");
        Assert.Equal("admin_confirm", Page.Layout);
        Assert.False(Page.Admin);
        Click("Cancel");
        Assert.Same(group, Page);
        Assert.Equal(2, session.GetSkillLevel(race.Skills[0].Key));

        // A race change while the prompt is open voids the confirmation.
        Click("Reset Skills");
        session.CurrentRaceKey = registry.Races.First(r => r.Key != race.Key).Key;
        Click("Confirm");
        Assert.Equal(2, session.GetOrPeekRaceProgress(race.Key).Skills[race.Skills[0].Key]);
        session.CurrentRaceKey = race.Key;

        OpenCommandsBoard();
        Click("Skills");
        group = Page;
        Click("Reset Skills");
        Click("Confirm");
        Assert.Equal(0, session.GetSkillLevel(race.Skills[0].Key));
        Assert.Same(group, Page);
    }

    [Fact]
    public void CommandsProgressionAndHelpGroupsRouteAndListCommands()
    {
        OpenCommandsBoard();
        Click("Progression");
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Weekly Challenge");
        Click("Level Bank");
        Assert.Equal("banner", Page.Layout);

        OpenCommandsBoard();
        Click("Progression");
        Click("Prestige");
        Assert.Equal("hero_2", Page.Layout);

        OpenCommandsBoard();
        Click("Help");
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Administration");
        Click("Command List");
        Assert.Equal("Command List", Page.Title);
        // Every help command is a read-only card grouped by its category.
        Assert.All(Page.ItemOptions, o => Assert.NotEqual(DisableOption.None, o.DisableOption));
        var changerace = Option("!changerace");
        Assert.Equal("Chat (Core)", Page.Details[changerace]);
        Option("!weekly (!challenge)");
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("bind v ultimate"));
        Assert.Equal(
            WcsMenuService.HelpLines.Sum(line => line.Split(": ", 2)[^1].Split(", !").Length),
            Page.ItemOptions.Count);

        OpenCommandsBoard();
        Click("Help");
        Click("Player Information");
        Assert.Contains("Player", Page.Title);
        Assert.NotNull(Page.Definition);

        // Admins additionally reach the console-style admin home from Help.
        screen.Admin = true;
        OpenCommandsBoard();
        Click("Help");
        Click("Administration");
        Assert.Equal("admin_console", Page.Layout);
        Assert.True(Page.Admin);
    }

    [Fact]
    public void ProfileAndProgressionShowWeeklyWhenPlanActive()
    {
        using var folder = new Folder();
        var calendar = StartWeekly(folder);
        Assert.True(menus.OpenHome(Player));
        Click("Player Profile");
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Level Bank");
        var weekly = Option("Weekly Challenge");
        Assert.Equal(calendar.Current!.Title, Page.Details[weekly]);
        Click("Weekly Challenge");
        Assert.Equal("Weekly Challenge", Page.Title);

        OpenCommandsBoard();
        Click("Progression");
        Click("Weekly Challenge");
        Assert.Equal("Weekly Challenge", Page.Title);
    }

    [Fact]
    public void RaceDetailsSkillCardsShowLevelEffectsAndTop10ForOtherRace()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        var other = registry.Races.First(r => r.Key != session.CurrentRaceKey && r.Skills.Count > 0);
        menus.OpenRaceInfoCategories(Player, raceQuery: other.Key);
        Assert.Equal("dashboard", Page.Layout);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Prestige");
        var skill = other.Skills[0];
        Click(skill.Name);
        Assert.Equal(skill.Name, Page.Title);
        Assert.Equal(1 + Math.Min(100, skill.MaxLevel), Page.ItemOptions.Count);
        Assert.All(Page.ItemOptions, o => Assert.NotEqual(DisableOption.None, o.DisableOption));
        Assert.Equal(skill.Description, Page.Details[Page.ItemOptions[0]]);
        Assert.Equal("Level 1", Page.ItemOptions[1].Text);
        Assert.False(string.IsNullOrWhiteSpace(Page.Details[Page.ItemOptions[1]]));

        menus.OpenRaceInfoCategories(Player, raceQuery: other.Key);
        Click("Top 10");
        Assert.Equal("stats_top", Page.Layout);
        Assert.Contains(other.Name, Page.Title);
    }

    [Fact]
    public void SkillBoardSpendAndSpendAllReopenWithFeedback()
    {
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 10;
        session.CurrentProgress.Unused = 4;

        OpenDashboard();
        Click("Skills");
        Assert.Equal("hero_4", Page.Layout);
        Click(race.Skills[0].Name);
        Assert.Equal(1, session.GetSkillLevel(race.Skills[0].Key));
        Assert.Equal("hero_4", Page.Layout);
        Assert.Contains(Messages, m => m.Contains(race.Skills[0].Name));

        // A stale card from before a race change must not spend.
        var stale = Option(race.Skills[1].Name);
        session.CurrentRaceKey = registry.Races.First(r => r.Key != race.Key).Key;
        stale.OnSelect!(Player, stale);
        Assert.Equal(0, session.GetOrPeekRaceProgress(race.Key)
            .Skills.GetValueOrDefault(race.Skills[1].Key));
        session.CurrentRaceKey = race.Key;

        OpenDashboard();
        Click("Skills");
        int before = race.Skills.Sum(sk => session.GetSkillLevel(sk.Key));
        Click("Spend All Evenly");
        Assert.True(race.Skills.Sum(sk => session.GetSkillLevel(sk.Key)) > before);
        Assert.Equal("hero_4", Page.Layout);
        Assert.Contains(Messages, m => m.Contains("pts") || m.Contains("points"));
    }

    [Fact]
    public void MaintenanceBoardNonRootGatesBackupAndValidates()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Assert.Equal("admin_hub", Page.Layout);
        Click("Maintenance");
        Assert.Equal("admin_backup", Page.Layout);
        Assert.True(Page.Admin);
        var backup = Option("SQLite Backup");
        Assert.NotEqual(DisableOption.None, backup.DisableOption);
        Assert.Equal("Root only", Page.Details[backup]);
        Assert.Equal(PostSelectAction.Nothing, backup.PostSelectAction);

        Click("Validate Configs");
        Assert.Equal(1, validations);
        // Losing admin rights voids a stale validate click.
        screen.Admin = false;
        var validate = Option("Validate Configs");
        validate.OnSelect!(Player, validate);
        Assert.Equal(1, validations);

        // A stale Maintenance click from a non-admin opens nothing.
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        var maintenance = Option("Maintenance");
        screen.Admin = false;
        maintenance.OnSelect!(Player, maintenance);
        Assert.Equal("admin_hub", Page.Layout);
    }

    [Fact]
    public void AdminPlayerBoardReviewConfirmAppliesResetAndTakeLevel()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        progression.AttachSession(2, 102, false, "Player2", false, s => s.IsLoaded = true);
        var victim = progression.GetTypedSession(game.Victim)!;
        var race = registry.GetRace(session.CurrentRaceKey)!;
        victim.CurrentRaceKey = race.Key;
        victim.CurrentProgress.Level = 12;
        victim.SetSkillLevel(race.Skills[0].Key, 3);

        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Click("Players");
        Assert.Equal("admin_roster", Page.Layout);
        Click("Player2");
        Assert.Equal("admin_player", Page.Layout);

        Click("Reset Skills");
        Assert.Equal("admin_confirm", Page.Layout);
        Click("Confirm");
        Assert.Equal(0, victim.GetSkillLevel(race.Skills[0].Key));
        Assert.Equal("admin_player", Page.Layout);

        Click("Take 1 Level");
        Assert.Equal("admin_confirm", Page.Layout);
        Click("Confirm");
        Assert.Equal(11, victim.RaceLevel);
        Assert.Equal("admin_player", Page.Layout);

        // A replaced target (slot reuse) receives nothing through the prompt.
        Click("Take 1 Level");
        game.Replaced = true;
        Click("Confirm");
        Assert.Equal(11, victim.RaceLevel);
    }

    [Fact]
    public void PrestigeCancelWithoutParentReturnsHome()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        menus.OpenPrestigeMenu(Player);
        Assert.Equal("hero_2", Page.Layout);
        Click("Cancel");
        Assert.Equal("hero_3", Page.Layout);
    }
}

public partial class MenuWorkflowTests
{
    [Fact]
    public void ConfiguredDispatchRoutesEveryAction()
    {
        using var temp = new Folder();
        Enable(temp.FullName);
        string[] actions =
        [
            "show_rank", "show_session", "show_top", "original_main", "players",
            "shop", "settings", "skills", "my_skills", "change_race", "race_info",
            "prestige", "level_bank", "help", "weekly", "admin", "close"
        ];
        PutPage(temp.FullName, "root",
            actions.Select(a => new MenuButton(a, "Go " + a, a)).ToArray());
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        int closedPanels = 0;
        menus.ClosePanel = _ => closedPanels++;

        void Dispatch(string action)
        {
            game.Now += 1; // configured clicks debounce for 0.2s
            Assert.True(menus.OpenConfigured(Player, "root"));
            // Only the visible page's rows dispatch.
            Page.Page = Page.ItemOptions.FindIndex(o => o.Text == "Go " + action)
                / PanoramaList.Rows;
            Click("Go " + action);
        }

        Dispatch("show_rank");
        Assert.Equal("stats_rank", Page.Layout);
        Dispatch("show_session");
        Assert.Equal("stats_session", Page.Layout);
        Dispatch("show_top");
        Assert.Equal("stats_top", Page.Layout);
        Dispatch("original_main");
        Assert.Contains("Human Alliance", Page.Title);
        Dispatch("players");
        Assert.Equal("Player Info", Page.Title);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Player information");
        Dispatch("shop");
        Assert.Contains("WCS Shop", Page.Title);
        Dispatch("settings");
        Assert.Equal("split", Page.Layout);
        Dispatch("skills");
        Assert.Equal("hero_4", Page.Layout);
        Dispatch("my_skills");
        Assert.Contains(Messages, m => m.Contains("Human Alliance"));
        Dispatch("change_race");
        Assert.Equal("Change Race", Page.Title);
        Dispatch("race_info");
        Assert.Equal("Race Info", Page.Title);
        Dispatch("prestige");
        Assert.Equal("hero_2", Page.Layout);
        Dispatch("level_bank");
        Assert.Equal("banner", Page.Layout);
        Dispatch("help");
        Assert.Contains(Messages, m => m.Contains("!changerace"));
        Dispatch("weekly");
        Assert.Contains(Messages, m => m.Contains("Weekly Challenge unavailable"));

        // The admin entry is hidden until the player actually is an admin.
        Assert.True(menus.OpenConfigured(Player, "root"));
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text == "Go admin");
        screen.Admin = true;
        Dispatch("admin");
        Assert.Equal("admin_hub", Page.Layout);

        Dispatch("close");
        Assert.Equal(1, closedPanels);
        Assert.Null(screen.Current);
    }

    [Fact]
    public async Task ConfiguredPlaceholdersExpandRankAndSessionValues()
    {
        using var temp = new Folder();
        Enable(temp.FullName);
        PutPage(temp.FullName, "root", new MenuButton("info",
            "{player.name} {player.rank} {player.total} {race.level}", "help",
            Detail: "{race.xp} {race.points} {server.name}"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        session.CurrentProgress.Level = 7;
        session.CurrentProgress.Xp = 42;
        session.CurrentProgress.Unused = 2;

        // No rank query yet: the rank placeholder stays a dash.
        Assert.True(menus.OpenConfigured(Player, "root"));
        Assert.Equal("Player1 - 8 7", Page.ItemOptions[0].Text);
        Assert.Equal("42 2 Test", Page.Details[Page.ItemOptions[0]]);

        menus.ShowMyRank(Player);
        for (int i = 0; i < 200 && Page.BeforeRender != null; i++)
        {
            await Task.Delay(5);
            Page.BeforeRender?.Invoke();
        }
        Assert.Null(Page.BeforeRender);

        Assert.True(menus.OpenConfigured(Player, "root"));
        Assert.Equal("Player1 #4 8 7", Page.ItemOptions[0].Text);

        // Forgetting the slot drops the cached rank with the registration.
        menus.ForgetMenu(1);
        Assert.True(menus.OpenConfigured(Player, "root"));
        Assert.Equal("Player1 - 8 7", Page.ItemOptions[0].Text);
    }

    [Fact]
    public void ConfiguredCloseResetAndResumeGateClicks()
    {
        using var temp = new Folder();
        Enable(temp.FullName);
        PutPage(temp.FullName, "root", new MenuButton("next", "Next", "open_menu", "next"));
        PutPage(temp.FullName, "next", new MenuButton("back", "Back", "back"));
        Assert.True(menus.InstallMenus(MenuCatalog.Load(temp.FullName)));
        Assert.True(menus.OpenConfigured(Player, "root"));
        var root = Page;

        // Closing a Panorama list is the panel's job, not the classic close.
        menus.CloseConfigured(Player);
        Assert.Same(root, screen.Current);
        // The registration is gone, so its clicks no longer dispatch.
        game.Now += 1;
        var next = Option("Next");
        next.OnSelect!(Player, next);
        Assert.Same(root, Page);

        // Resuming the same defined list re-arms its clicks.
        menus.ResumeConfigured(1, root);
        game.Now += 1;
        next.OnSelect!(Player, next);
        Assert.Equal("next", Page.Title);

        // A definition-less list never becomes the configured menu.
        Assert.True(menus.OpenConfigured(Player, "root"));
        root = Page;
        menus.ForgetMenu(1);
        var plain = Assert.IsType<PanoramaList>(screen.Current);
        plain.Definition = null;
        menus.ResumeConfigured(1, plain);
        game.Now += 1;
        next = Option("Next");
        next.OnSelect!(Player, next);
        Assert.Same(root, Page);

        // Reset drops registrations and cached ranks alike.
        menus.ResumeConfigured(1, root);
        menus.ResetMenus();
        game.Now += 1;
        next.OnSelect!(Player, next);
        Assert.Same(root, Page);
    }

    [Fact]
    public void SessionViewFallsBackToChatWithoutDashboard()
    {
        // No catalog installed: no dashboard, so the chat summary is used.
        menus.SessionView(Player);
        Assert.Contains(Messages, m => m.Contains("Human Alliance"));
        Assert.Null(screen.Current);

        session.IsLoaded = false;
        menus.SessionView(Player);
        Assert.Contains(Messages, m => m.Contains("still loading"));
    }

    [Fact]
    public void UiMigrationLinkedFileWarnsAndStaysUntouched()
    {
        using var temp = new Folder();
        var target = Path.Combine(temp.FullName, "elsewhere.json");
        File.WriteAllText(target, """{"uiVersion":1}""");
        File.CreateSymbolicLink(Path.Combine(temp.FullName, "ui.json"), target);
        var warnings = new List<Exception>();
        var result = UiVersionMigration.LoadForStartup(temp.FullName, _ => { }, warnings.Add);
        Assert.Single(warnings);
        Assert.IsType<IOException>(warnings[0]);
        Assert.Equal(1, result.Settings.UiVersion);
        Assert.Equal("""{"uiVersion":1}""", File.ReadAllText(target));
        Assert.False(File.Exists(Path.Combine(temp.FullName, UiVersionMigration.Marker)));
        Assert.False(File.Exists(Path.Combine(temp.FullName, UiVersionMigration.Backup)));
    }
}

public partial class MenuCoverageTests
{
    private void InstallStockMenus()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.True(menus.InstallMenus(MenuCatalog.Load(
            Path.Combine(root!.FullName, "src/WCS2/configs"))));
    }

    [Fact]
    public void MaintenanceBoardRootBackupWorkshopConfirmLayoutAndReload()
    {
        InstallStockMenus();
        screen.Admin = true;
        screen.Root = true;
        menus.OpenAdminMenu(Player);
        Assert.Equal("admin_hub", Panel.Layout);
        Click("Maintenance");
        Assert.Equal("admin_backup", Panel.Layout);
        var backup = Option("SQLite Backup");
        Assert.Equal(DisableOption.None, backup.DisableOption);
        Click("SQLite Backup");
        Assert.Contains(Messages, m => m.Contains("Database backup started"));
        Assert.Contains(repo.Audit, a => a.Action == "db_backup");

        // The workshop reload prompt is reordered prompt/cancel/confirm with
        // matching tones and icons by the admin_confirm layout pass.
        Click("Workshop");
        Assert.Equal("Workshop Downloads", Page.Title);
        Click("Reload current map (de_test)");
        Assert.Equal(3, Page.ItemOptions.Count);
        Assert.Equal(Page.Title, Page.ItemOptions[0].Text);
        Assert.Equal("Cancel", Page.ItemOptions[1].Text);
        Assert.StartsWith("Confirm reload", Page.ItemOptions[2].Text);
        Assert.Equal("blue", Panel.Cards[Page.ItemOptions[1]].Tone);
        Assert.Equal("red", Panel.Cards[Page.ItemOptions[2]].Tone);
        Assert.Equal("ui_icon_map", Panel.ShopIcons[Page.ItemOptions[0]]);
        Assert.Equal("ui_icon_back", Panel.ShopIcons[Page.ItemOptions[1]]);
        Assert.Equal("ui_icon_refresh", Panel.ShopIcons[Page.ItemOptions[2]]);
        Click("Cancel");
        Assert.Equal("Workshop Downloads", Page.Title);

        menus.OpenAdminMenu(Player);
        Click("Maintenance");
        Click("Reload WCS Mod");
        Assert.Equal("admin_confirm", Panel.Layout);
        Click("Cancel");
        Assert.Equal("admin_backup", Panel.Layout);
        Click("Reload WCS Mod");
        Click("Confirm");
        Assert.Equal(1, reloads);
        Assert.Equal("admin_console", Panel.Layout);

        // Losing admin rights voids a stale reload confirmation.
        Click("Maintenance");
        Click("Reload WCS Mod");
        screen.Admin = false;
        ClickStale("Confirm");
        Assert.Equal(1, reloads);
    }

    [Fact]
    public async Task StatisticsQueryFailureShowsUnavailable()
    {
        InstallStockMenus();
        repo.FailQueries = true;

        async Task WaitLoaded()
        {
            for (int i = 0; i < 200 && Panel.BeforeRender != null; i++)
            {
                await Task.Delay(5);
                Panel.BeforeRender?.Invoke();
            }
            Assert.Null(Panel.BeforeRender);
        }

        menus.ShowTopPlayers(Player);
        Assert.Equal("stats_top", Panel.Layout);
        await WaitLoaded();
        Assert.Equal("Statistics unavailable. Please try again.", Panel.Context);
        Assert.Empty(Panel.Stats!.Lines);

        menus.ShowMyRank(Player);
        Assert.Equal("stats_rank", Panel.Layout);
        await WaitLoaded();
        Assert.Equal("Statistics unavailable. Please try again.", Panel.Context);
        Assert.All(Panel.Stats!.Metrics, metric => Assert.Equal("–", metric.Value));
    }

    [Fact]
    public void ClassicConfiguredCloseAndInstallClosesActiveMenu()
    {
        screen.RenderMode = Mode.Classic;
        InstallStockMenus();
        int panelResets = 0;
        menus.ResetPanels = () => panelResets++;

        Assert.True(menus.OpenConfigured(Player, "main"));
        Assert.IsType<FakeMenu>(screen.Current);
        menus.CloseConfigured(Player);
        Assert.Equal(1, screen.Closed);
        Assert.Null(screen.Current);
        // Already forgotten: closing again is a no-op.
        menus.CloseConfigured(Player);
        Assert.Equal(1, screen.Closed);

        // Installing a new catalog closes a still-active classic menu and
        // resets the Panorama panels.
        Assert.True(menus.OpenConfigured(Player, "main"));
        InstallStockMenus();
        Assert.Equal(2, screen.Closed);
        Assert.Equal(1, panelResets);
    }
}

public partial class MenuWorkflowTests
{
    private PanoramaMenus Panorama(int[]? refreshes = null)
        => new(new SkillHud(), progression, registry, menus, NullLogger.Instance,
            () => { if (refreshes != null) refreshes[0]++; });

    [Fact]
    public void PanoramaMainClickCoreRoutesAnchorSpendAdminAndUnknown()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 10;
        session.CurrentProgress.Unused = 3;
        using var panorama = Panorama();
        var view = new PanoramaMenus.View(session, race, 100f) { Main = true };
        int closes = 0, previews = 0, renders = 0;
        void ClickMain(string button, bool isAdmin = false, bool openSpend = false)
            => panorama.MainClickCore(Player, view, button, isAdmin,
                close: () => closes++, preview: () => previews++,
                render: () => renders++, openSpend: () => openSpend);

        // Anchor cycles the skillbar in place: save + preview + render, no close.
        ClickMain("mainAnchor");
        Assert.Equal(1, session.SkillHudPosition);
        Assert.False(session.IsDirty); // saved by the anchor handler
        Assert.Equal(1, saves.Count);
        Assert.Equal((0, 1, 1), (closes, previews, renders));

        // Spend falls back to the classic spend menu when Panorama refuses.
        ClickMain("mainSpend");
        Assert.Equal(1, closes);
        Assert.Contains("Spend Skills", Page.Title);
        var classic = screen.Current;
        ClickMain("mainSpend", openSpend: true);
        Assert.Same(classic, screen.Current);

        // Admin and unknown main buttons only close; foreign buttons do nothing.
        ClickMain("mainAdmin");
        Assert.Same(classic, screen.Current);
        screen.Admin = true;
        ClickMain("mainAdmin", isAdmin: true);
        Assert.Equal("admin_hub", Page.Layout);
        var admin = screen.Current;
        ClickMain("mainBogus");
        Assert.Same(admin, screen.Current);
        int closesBefore = closes;
        ClickMain("spAdd0");
        Assert.Equal(closesBefore, closes);

        session.SetSkillLevel(race.Skills[0].Key, 2);
        ClickMain("mainReset");
        Assert.Equal(0, session.GetSkillLevel(race.Skills[0].Key));
        ClickMain("mainHelp");
        Assert.Contains(Messages, m => m.Contains("!changerace"));
    }

    [Fact]
    public void PanoramaClickHandlersSpendAndOpenMenus()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 10;
        session.CurrentProgress.Unused = 4;
        using var panorama = Panorama();
        var view = new PanoramaMenus.View(session, race, 100f);
        var printed = new List<string>();
        var handlers = panorama.ClickHandlersFor(Player, view,
            close: () => { }, listClick: () => { }, mainClick: () => { },
            openMain: () => { }, print: printed.Add, render: () => { });

        string feedback = handlers.SpendSkill(0);
        Assert.Contains(race.Skills[0].Name, feedback);
        Assert.Equal(1, session.GetSkillLevel(race.Skills[0].Key));

        string summary = handlers.SpendAll();
        Assert.StartsWith("[WCS2] ", summary);
        Assert.Contains("pts:", summary);
        Assert.True(race.Skills.Sum(sk => session.GetSkillLevel(sk.Key)) > 1);

        handlers.OpenSettings();
        Assert.Equal("split", Page.Layout);
        handlers.OpenRefund();
        Assert.Equal("Refund a Skill Point", Page.Title);
        Assert.Empty(printed);
    }

    [Fact]
    public void PanoramaRenderAndCloseCoresCommitAndRelease()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        var race = registry.GetRace(session.CurrentRaceKey)!;
        session.CurrentProgress.Level = 10;
        session.CurrentProgress.Unused = 2;
        using var panorama = Panorama();
        var texts = new Dictionary<string, string>();
        var flags = new List<(string, string, bool)>();

        // List views delegate; main/spend views build, commit and apply.
        var listView = new PanoramaMenus.View(session, race, 100f);
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        listView.List = Page;
        PanoramaList? rendered = null;
        panorama.RenderCore(1, listView, () => false, () => false, list => rendered = list,
            (id, value) => texts[id] = value, (id, name, on) => flags.Add((id, name, on)));
        Assert.Same(Page, rendered);
        Assert.Empty(texts);

        var mainView = new PanoramaMenus.View(session, race, 100f) { Main = true };
        panorama.RenderCore(1, mainView, prestigeReady: () => true, isAdmin: () => true,
            _ => Assert.Fail("main view must not delegate"),
            (id, value) => texts[id] = value, (id, name, on) => flags.Add((id, name, on)));
        Assert.Contains("Human Alliance", texts["mainRace"]);
        Assert.Equal("Prestige Ready", texts["titlePrestige"]);
        Assert.Contains(("mainAdmin", "absent", false), flags);
        Assert.Equal(10, mainView.Level);
        Assert.Equal(2, mainView.Points);

        var spendView = new PanoramaMenus.View(session, race, 100f);
        panorama.RenderCore(1, spendView, () => false, () => false,
            _ => Assert.Fail("spend view must not delegate"),
            (id, value) => texts[id] = value, (id, name, on) => flags.Add((id, name, on)));
        Assert.Equal(race.Skills[0].Name, texts["spName0"]);

        // Close removes the view; release failures mark the slot failed but
        // still run the hide step.
        panorama.RegisterView(1, spendView);
        int released = 0, hidden = 0;
        Assert.True(panorama.CloseCore(1, shouldRelease: true,
            () => { released++; throw new InvalidOperationException("cursor"); },
            () => hidden++));
        Assert.Equal((1, 1), (released, hidden));
        Assert.False(panorama.IsOpen(1));
        Assert.False(panorama.Available(1));

        // No view / no release: nothing is touched.
        Assert.False(panorama.CloseCore(1, true, () => released++, () => hidden++));
        panorama.RegisterView(2, spendView);
        Assert.False(panorama.CloseCore(2, shouldRelease: false,
            () => released++, () => hidden++));
        Assert.False(panorama.IsOpen(2));
        Assert.Equal((1, 1), (released, hidden));
    }
}

public partial class PanoramaListPlanTests
{

    private static RaceDefinition ViewRace(int skills)
    {
        var race = new RaceDefinition { Key = "r", Name = "R" };
        for (int i = 0; i < skills; i++)
            race.Skills.Add(new SkillDefinition
            { Key = $"s{i}", Name = $"S{i}", MaxLevel = 4, RequiredLevel = 0 });
        return race;
    }

    private static PlayerSession ViewSession(int points = 3)
    {
        var session = new PlayerSession { CurrentRaceKey = "r", IsLoaded = true };
        var progress = session.GetOrCreateRaceProgress("r");
        progress.Level = 5;
        progress.Unused = points;
        return session;
    }

    private static PanoramaMenus Menus(int[]? refreshes = null)
        => new(new SkillHud(), null!, null!, null!,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            () => { if (refreshes != null) refreshes[0]++; });

    [Fact]
    public void PlanOpenListPreservesPageOnlyForSameList()
    {
        var previous = List("Shop", Option("A"));
        previous.Page = 2;
        var reopened = List("Shop", Option("A"), Option("B"), Option("C"));

        var (route, page) = PanoramaMenus.PlanOpenList(
            valid: true, isBot: false, reopened, previous, isAdmin: false, usesPanorama: true);
        Assert.Equal(PanoramaMenus.OpenListRoute.Panorama, route);
        Assert.Equal(2, page);

        // A different title, a shop-tab list or an explicit page starts fresh.
        Assert.Null(PanoramaMenus.PlanOpenList(true, false, List("Other"), previous, false, true).PreservedPage);
        reopened.ShopTabs = ["Weapons"];
        Assert.Null(PanoramaMenus.PlanOpenList(true, false, reopened, previous, false, true).PreservedPage);
        reopened.ShopTabs = null;
        reopened.Page = 1;
        Assert.Null(PanoramaMenus.PlanOpenList(true, false, reopened, previous, false, true).PreservedPage);
        Assert.Null(PanoramaMenus.PlanOpenList(true, false, reopened, null, false, true).PreservedPage);

        // Bots/invalid players and non-admins on admin lists are ignored;
        // without Panorama the classic list takes over.
        Assert.Equal(PanoramaMenus.OpenListRoute.Ignore,
            PanoramaMenus.PlanOpenList(true, true, reopened, previous, false, true).Route);
        Assert.Equal(PanoramaMenus.OpenListRoute.Ignore,
            PanoramaMenus.PlanOpenList(false, false, reopened, previous, false, true).Route);
        reopened.Admin = true;
        Assert.Equal(PanoramaMenus.OpenListRoute.Ignore,
            PanoramaMenus.PlanOpenList(true, false, reopened, previous, false, true).Route);
        Assert.Equal(PanoramaMenus.OpenListRoute.Classic,
            PanoramaMenus.PlanOpenList(true, false, reopened, previous, true, false).Route);
    }

    [Fact]
    public void ExecuteHomeClosesFirstAndFallsBackToClassic()
    {
        var calls = new List<string>();
        PanoramaMenus.ExecuteHome(
            () => calls.Add("close"), () => { calls.Add("panorama"); return true; },
            () => { calls.Add("main"); return true; }, () => calls.Add("classic"));
        Assert.Equal(["close", "panorama", "main"], calls);

        calls.Clear();
        PanoramaMenus.ExecuteHome(
            () => calls.Add("close"), () => false,
            () => { calls.Add("main"); return true; }, () => calls.Add("classic"));
        Assert.Equal(["close", "classic"], calls);

        calls.Clear();
        PanoramaMenus.ExecuteHome(
            () => calls.Add("close"), () => true,
            () => false, () => calls.Add("classic"));
        Assert.Equal(["close", "classic"], calls);
    }

    [Fact]
    public void ListClickCoreShopBackAndSelectReplacement()
    {
        var menus = Menus();
        var player = Uninit<CCSPlayerController>();
        var calls = new List<string>();
        void Click(PanoramaList list, string id, bool isAdmin = false, bool activeMenu = false)
            => menus.ListClickCore(player, 1, list, id, isAdmin,
                render: () => calls.Add("render"), close: () => calls.Add("close"),
                home: () => calls.Add("home"),
                openList: parent => calls.Add("open:" + parent.Title),
                hasActiveMenu: () => activeMenu);

        // Shop controls invoke their option; tabs report through the list.
        var shop = List("Shop", Option("Item"));
        shop.ShopTabs = ["Weapons", "Armor"];
        shop.AutoBuy = new ItemOption("Auto-Buy: On", DisableOption.None,
            (_, _) => calls.Add("autobuy"));
        shop.SelectShopTab = tab => calls.Add("tab:" + tab);
        Click(shop, "shopAuto");
        Click(shop, "shopTab1");
        Assert.Equal(["autobuy", "tab:1"], calls);

        // Back reopens the parent in place when it can, else as a fresh list.
        var parent = List("Parent", Option("A"));
        var child = List("Child", Option("B"));
        SetField(child, "PrevMenu", parent);
        parent.Reopen = () => calls.Add("reopen");
        Click(child, "listBack");
        parent.Reopen = null;
        Click(child, "listBack");
        Assert.Equal(["autobuy", "tab:1", "reopen", "open:Parent"], calls);

        // Selecting while this list stays active re-renders; a classic menu
        // opened by the handler closes the list instead.
        var list = List("Pick", new ItemOption("Go", DisableOption.None,
            (_, _) => calls.Add("select")) { PostSelectAction = PostSelectAction.Nothing });
        var view = new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { List = list };
        menus.RegisterView(1, view);
        Click(list, "listPick0");
        Click(list, "listPick0", activeMenu: true);
        Assert.Equal(["select", "render", "select", "close"], calls.Skip(4));

        // A handler that replaces the view keeps the replacement open.
        var replacing = List("Pick", new ItemOption("Go", DisableOption.None,
            (_, _) => menus.RegisterView(1,
                new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { List = parent }))
        { PostSelectAction = PostSelectAction.Close });
        menus.RegisterView(1, new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { List = replacing });
        calls.Clear();
        Click(replacing, "listPick0");
        Assert.Empty(calls);

        // Admin lists refuse non-admin selects at the plan level.
        list.Admin = true;
        Click(list, "listPick0", isAdmin: false);
        Assert.Empty(calls);
        Click(list, "listPick0", isAdmin: true);
        Assert.Contains("select", calls);
    }

    [Fact]
    public void RenderListCoreSyncsClassesOnlyOnUi2AndDeduplicates()
    {
        var menus = Menus();
        var option = Option("Back");
        var list = List("Menu", option);
        list.Layout = "hero_3";
        list.Cards[option] = new CardStyle("blue", "NEW", "ui_step_5", "Summary");
        var texts = new List<(string, string)>();
        var flags = new List<(string, string, bool)>();
        void Render(MenuSettings settings) => menus.RenderListCore(1, list, settings,
            (id, value) => texts.Add((id, value)),
            (id, name, on) => flags.Add((id, name, on)));

        Render(new MenuSettings { UiVersion = 1 });
        Assert.Contains(("listName0", "settings_return"), texts);
        Assert.DoesNotContain(flags, f => f.Item2 == "ui_hero_3");

        texts.Clear();
        flags.Clear();
        Render(new MenuSettings { UiVersion = 2 });
        Assert.Contains(("listWindow", "ui_hero_3", true), flags);
        Assert.Contains(("listPick0", "ui_panel_blue", true), flags);
        Assert.Contains(("listPick0", "ui_badge", true), flags);
        Assert.Contains(("listPick0", "ui_summary", true), flags);
        Assert.Contains(("listPick0", "ui_step_5", true), flags);
        Assert.Contains(("listPick0", "ui_hover", true), flags);

        // Unchanged state writes nothing; a layout change removes old classes.
        texts.Clear();
        flags.Clear();
        Render(new MenuSettings { UiVersion = 2 });
        Assert.Empty(texts);
        Assert.Empty(flags);
        list.Layout = "tiles";
        Render(new MenuSettings { UiVersion = 2 });
        Assert.Contains(("listWindow", "ui_hero_3", false), flags);
        Assert.Contains(("listWindow", "ui_tiles", true), flags);
    }

    [Fact]
    public void MenuClassesMarksSkillIconsOnConfiguredButtons()
    {
        var list = List("Root", Option("Skill"), Option("Plain"));
        list.Definition = new MenuPage(1, "root", "Root", []);
        list.Buttons =
        [
            new MenuButton("a", "Skill", "skills", Icon: "skill_archon"),
            new MenuButton("b", "Plain", "help", Icon: "skill_missing"),
        ];
        var flags = PanoramaMenus.MenuClasses(list, new MenuSettings { UiVersion = 2 });
        Assert.Contains(("listPick0", "ui_skill"), flags);
        Assert.DoesNotContain(("listPick1", "ui_skill"), flags);
    }

    [Fact]
    public void FailAndFallbackCoresMarkSlotAndRoute()
    {
        var menus = Menus();
        var calls = new List<string>();
        menus.FailCore(3, "boom", () => calls.Add("close"));
        Assert.False(menus.Available(3));
        Assert.Equal(["close"], calls);

        var list = List("Shop", Option("A"));
        var listView = new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { List = list };
        menus.FallbackCore(4, listView, "lost", () => calls.Add("close"),
            classic => calls.Add("classic:" + classic.Title),
            () => calls.Add("main"), () => calls.Add("spend"));
        Assert.False(menus.Available(4));

        var mainView = new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { Main = true };
        menus.FallbackCore(5, mainView, "lost", () => { },
            _ => calls.Add("classic"), () => calls.Add("main"), () => calls.Add("spend"));
        var spendView = new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f);
        menus.FallbackCore(6, spendView, "lost", () => { },
            _ => calls.Add("classic"), () => calls.Add("main"), () => calls.Add("spend"));
        Assert.Equal(["close", "close", "classic:Shop", "main", "spend"], calls);
    }

    [Fact]
    public void PreviewHudCoreArmsOnlyOpenViews()
    {
        var refreshes = new int[1];
        var menus = Menus(refreshes);
        Assert.False(menus.PreviewHud(1, 10f));
        Assert.Equal(0, refreshes[0]);

        var view = new PanoramaMenus.View(ViewSession(), ViewRace(1), 100f) { Main = true };
        menus.RegisterView(1, view);
        Assert.True(menus.PreviewHud(1, 10f));
        Assert.Equal(10f + PanoramaMenus.PreviewSeconds, view.PreviewUntil);
        Assert.Equal(1, refreshes[0]);
        Assert.True(menus.Previewing(1, 11f));
        Assert.False(menus.Previewing(1, 12f));
    }

    [Fact]
    public void OpenScreenCoreToggleBlockedCannotOpenAndFailure()
    {
        var menus = Menus();
        var session = ViewSession();
        var race = ViewRace(4);
        int closes = 0, bodies = 0, errors = 0;
        bool Open(bool main = false, PanoramaList? list = null,
            PlayerSession? s = null, RaceDefinition? r = null, bool bodyResult = true)
            => menus.OpenScreenCore(1, main, list, () => (s ?? session, r ?? race),
                () => { closes++; menus.TryRemoveView(1, out _); },
                () => { bodies++; return bodyResult; },
                _ => errors++);

        Assert.True(Open());
        Assert.Equal(1, bodies);

        // Reopening the same screen toggles it closed without a new body.
        menus.RegisterView(1, new PanoramaMenus.View(session, race, 100f));
        Assert.True(Open());
        Assert.Equal(1, closes);
        Assert.Equal(1, bodies);

        // A close that marked the slot failed blocks reopening.
        menus.RegisterView(1, new PanoramaMenus.View(session, race, 100f));
        Assert.False(menus.OpenScreenCore(1, false, null, () => (session, race),
            () => { menus.MarkFailed(1); menus.TryRemoveView(1, out _); },
            () => { bodies++; return true; }, _ => errors++));
        Assert.Equal(1, bodies);
        menus.ForgetState(1);

        // Unloaded session / missing race / skill-less spend screen refuse.
        var unloaded = ViewSession();
        unloaded.IsLoaded = false;
        Assert.False(Open(s: unloaded));
        Assert.False(menus.OpenScreenCore(1, false, null, () => (session, null),
            () => { }, () => { bodies++; return true; }, _ => errors++));
        Assert.False(Open(r: ViewRace(0)));
        Assert.True(Open(main: true, r: ViewRace(0)));
        Assert.Equal(2, bodies);

        // A throwing native open is reported, not propagated.
        Assert.False(menus.OpenScreenCore(1, false, null, () => (session, race),
            () => { }, () => throw new InvalidOperationException("no layout"),
            _ => errors++));
        Assert.Equal(1, errors);
    }

    [Fact]
    public void TickCoreForgetsClosesFallsBackAndRenders()
    {
        var menus = Menus();
        var player = Uninit<CCSPlayerController>();
        var calls = new List<string>();
        var session = ViewSession();
        var race = ViewRace(2);
        PanoramaMenus.TickHandlers Handlers(
            Func<CCSPlayerController, PanoramaMenus.View, bool>? current = null,
            Func<CCSPlayerController, bool>? capture = null) => new(
            Resolve: slot => slot == 9 ? null : player,
            Current: current ?? ((_, _) => true),
            Capture: capture ?? (_ => true),
            Close: _ => calls.Add("close"),
            Fallback: (_, _, reason) => calls.Add("fallback:" + reason),
            RenderList: (_, list) => calls.Add("list:" + list.Title),
            Render: (_, _) => calls.Add("render"),
            Forget: slot => { calls.Add("forget:" + slot); menus.ForgetState(slot); });

        // Vanished player: forgotten without touching the view.
        menus.RegisterView(9, new PanoramaMenus.View(session, race, 100f));
        menus.TickCore(ready: true, Handlers());
        Assert.Equal(["forget:9"], calls);
        Assert.False(menus.IsOpen(9));

        // Stale view closes; lost layout/capture fall back with their reason.
        menus.RegisterView(1, new PanoramaMenus.View(session, race, 100f));
        menus.TickCore(true, Handlers(current: (_, _) => false));
        menus.TickCore(ready: false, Handlers());
        menus.TickCore(true, Handlers(capture: _ => false));
        Assert.Equal(["forget:9", "close", "fallback:layout lost", "fallback:input capture lost"], calls);

        // List views render every tick; spend views only on state change.
        var list = List("Shop", Option("A"));
        menus.RegisterView(1, new PanoramaMenus.View(session, race, 100f) { List = list });
        menus.TickCore(true, Handlers());
        var spend = new PanoramaMenus.View(session, race, 100f)
        {
            Level = session.RaceLevel,
            Points = session.CurrentProgress.SpendablePoints(race),
            Ranks = [0, 0]
        };
        menus.RegisterView(1, spend);
        menus.TickCore(true, Handlers());
        session.SetSkillLevel("s0", 1);
        menus.TickCore(true, Handlers());
        Assert.Equal(["list:Shop", "render"], calls.Skip(4));

        // A throwing refresh falls back for that slot; if the view already
        // vanished during the throw there is nothing to fall back to.
        calls.Clear();
        menus.TickCore(true, Handlers(current: (_, _) => throw new InvalidOperationException("x")));
        Assert.Equal(["fallback:refresh failed"], calls);
        calls.Clear();
        menus.TickCore(true, Handlers(current: (_, _) =>
        {
            menus.ForgetState(1);
            throw new InvalidOperationException("x");
        }));
        Assert.Empty(calls);
    }
}
