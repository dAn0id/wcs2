using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Menu;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using WCS2.Menus;
using WCS2.Services;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

// Menu flows that MenuWorkflowTests does not reach: classic/WASD rendering,
// search, gift/shop-info guards, leaderboards, root-admin tools and the
// admin settings persistence. Token players + a fake MenuRuntime, same
// pattern as MenuWorkflowTests; native server calls go through the runtime
// seam so frames/announcements are captured instead of executed.
public partial class MenuCoverageTests : IDisposable
{
    private sealed class Lobby : PrimitiveScenario
    {
        public bool BotAll, InWarmup, Replaced;
        public CsTeam? TeamOverride;
        public readonly HashSet<int> DeadSlots = new();
        public readonly HashSet<int> BotSlots = new();
        public override ulong SteamId(CCSPlayerController player)
            => Replaced && Slot(player) == 2 ? 999 : base.SteamId(player);
        public override bool Warmup => InWarmup;
        public override bool IsHltv(CCSPlayerController player) => false;
        public override bool IsBot(CCSPlayerController player) => BotAll || Slot(player) == 3 || BotSlots.Contains(Slot(player));
        public override bool PawnAlive(CCSPlayerController player) => !Dead && !DeadSlots.Contains(Slot(player));
        public override IEnumerable<CCSPlayerController> Players() => [Owner, Victim, Second];
        public override bool Connected(CCSPlayerController player) => !Disconnected;
        public override CsTeam Team(CCSPlayerController player)
            => TeamOverride ?? (Slot(player) <= 2 ? CsTeam.Terrorist : CsTeam.CounterTerrorist);
    }

    internal enum Mode { Panorama, Classic, Wasd }

    internal sealed class FakeMenu : BaseMenu
    {
        public FakeMenu() : base(null!, null!) { } // never constructed; uninitialized + fields
        public Screen Owner = null!;
        public override void Display(CCSPlayerController player, int time)
        {
            MenuTime = time;
            Owner.Current = this;
        }
        public override void DisplayAt(CCSPlayerController player, int firstItem, int time) => Display(player, time);
    }

    internal sealed class FakeWasdMenu : WcsDescriptionWasdMenu
    {
        public FakeWasdMenu() : base(null!, null!) { }
        public Screen Owner = null!;
        public override void Display(CCSPlayerController player, int time)
        {
            MenuTime = time;
            Owner.Current = this;
            if (Owner.ActiveInstance != null)
                Screen.SetField(Owner.ActiveInstance, "menu", this);
        }
        public override void DisplayAt(CCSPlayerController player, int firstItem, int time) => Display(player, time);
    }

    internal sealed class FakeWasdInstance : WasdMenuInstance
    {
        public FakeWasdInstance() : base(null!, null!) { }
        public int Displays;
        public override void Display() => Displays++;
        public override void Reset() => Screen.SetField(this, "CurrentChoiceIndex", 0);
    }

    internal sealed class Screen : MenuRuntime
    {
        public bool Admin, Root;
        public Mode RenderMode = Mode.Panorama;
        public BaseMenu? Current;
        public int Closed, UpdateChecks, UpdateInstalls;
        public string? LastStyle, LastSelectKey;
        public string WorkshopState = "Config 1, live 1. Reload current map to request updates.";
        public WasdMenuInstance? ActiveInstance;
        public readonly List<string> Announcements = new();
        public readonly List<string> Console = new();
        public readonly Channel<Action> Frames = Channel.CreateUnbounded<Action>();

        internal override string Language(CCSPlayerController player) => "en";
        internal override string ServerName => "Test";
        internal override bool HasPermission(CCSPlayerController player, string permission)
            => Admin && permission == "@wcs/admin";
        internal override bool IsRoot(UpdateService updater, CCSPlayerController player) => Root;
        internal override void Close(CCSPlayerController player) { Current = null; Closed++; }
        internal override bool Active(CCSPlayerController player, BaseMenu menu)
            => ReferenceEquals(Current, menu);
        internal override WasdMenuInstance? ActiveWasd(CCSPlayerController player) => ActiveInstance;
        internal override void ScrollWasdDown(WasdMenuInstance wasd)
            => SetField(wasd, "CurrentChoiceIndex", (int)GetField(wasd, "CurrentChoiceIndex")! + 1);
        internal override void ScrollWasdUp(WasdMenuInstance wasd)
            => SetField(wasd, "CurrentChoiceIndex", (int)GetField(wasd, "CurrentChoiceIndex")! - 1);
        internal override void PrintAll(string message) => Announcements.Add(message);
        internal override void NextFrame(Action action) => Frames.Writer.TryWrite(action);
        internal override void NextWorldUpdate(Action action) => Frames.Writer.TryWrite(action);
        internal override void PrintConsole(CCSPlayerController player, string message) => Console.Add(message);
        internal override string MapName => "de_test";
        internal override string WorkshopCheck(string moduleDirectory, bool fix)
            => fix ? "Config 1, live 1. Reload current map to request updates." : WorkshopState;
        internal override string WorkshopReload(string map) => "Reloading " + map;
        internal override void TriggerUpdateCheck(UpdateService updater, CCSPlayerController player) => UpdateChecks++;
        internal override void TriggerInstallUpdate(UpdateService updater, CCSPlayerController player) => UpdateInstalls++;

        internal override BaseMenu Create(string title, BasePlugin plugin, string? style, string? selectKey,
            Action<CCSPlayerController, PanoramaList>? show)
        {
            LastStyle = style;
            LastSelectKey = selectKey;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            BaseMenu menu;
            if (show != null && RenderMode == Mode.Panorama)
            {
                var list = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
                foreach (var field in typeof(PanoramaList).GetFields(flags).Concat(typeof(BaseMenu).GetFields(flags)))
                {
                    if (field.FieldType == typeof(Action<CCSPlayerController, PanoramaList>))
                        field.SetValue(list, show);
                    else if (field.FieldType == typeof(Dictionary<ItemOption, string>))
                        field.SetValue(list, new Dictionary<ItemOption, string>());
                    else if (field.FieldType == typeof(Dictionary<string, string>))
                        field.SetValue(list, new Dictionary<string, string>());
                    else if (field.FieldType == typeof(List<ItemOption>))
                        field.SetValue(list, new List<ItemOption>());
                }
                menu = list;
            }
            else if (RenderMode == Mode.Wasd)
            {
                var wasd = (FakeWasdMenu)RuntimeHelpers.GetUninitializedObject(typeof(FakeWasdMenu));
                wasd.Owner = this;
                SetField(wasd, "Details", new Dictionary<ItemOption, (string?, string?)>());
                SetField(wasd, "ItemOptions", new List<ItemOption>());
                menu = wasd;
            }
            else
            {
                var fake = (FakeMenu)RuntimeHelpers.GetUninitializedObject(typeof(FakeMenu));
                fake.Owner = this;
                SetField(fake, "ItemOptions", new List<ItemOption>());
                menu = fake;
            }
            menu.Title = title;
            SetField(menu, "Plugin", plugin);
            return menu;
        }

        internal FakeWasdInstance AttachWasd(BaseMenu menu, int choiceIndex)
        {
            var instance = (FakeWasdInstance)RuntimeHelpers.GetUninitializedObject(typeof(FakeWasdInstance));
            SetField(instance, "menu", menu);
            SetField(instance, "CurrentChoiceIndex", choiceIndex);
            SetField(instance, "CurrentOffset", 0);
            SetField(instance, "DisplayString", "");
            SetField(instance, "Buttons", new Dictionary<string, Action>());
            ActiveInstance = instance;
            return instance;
        }

        internal static void SetField(object target, string name, object? value)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField" || f.Name == $"<{name}>P");
                if (field != null) { field.SetValue(target, value); return; }
            }
            throw new MissingFieldException(target.GetType().Name, name);
        }

        internal static object? GetField(object target, string name)
        {
            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                        BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .FirstOrDefault(f => f.Name == name || f.Name == $"<{name}>k__BackingField" || f.Name == $"<{name}>P");
                if (field != null) return field.GetValue(target);
            }
            throw new MissingFieldException(target.GetType().Name, name);
        }
    }

    public class Repo : DispatchProxy
    {
        public int Saves;
        public readonly List<AdminLogRecord> Audit = new();
        public List<TopPlayerEntry> Top = new();
        public List<RaceTopPlayerEntry> RaceTop = new();
        public (int, int, int) Rank = (3, 40, 123);
        public bool FailQueries, FailAudit;
        public Func<Task<DbBackupResult>> Backup = () => Task.FromResult(new DbBackupResult("/tmp/wcs-backup.db", 4096, 2));
        private Task<T> Query<T>(T value)
        {
            if (!FailQueries) return Task.FromResult(value);
            return Task.FromException<T>(new InvalidOperationException("db down"));
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IWcsRepository.EnqueueSavePlayer): Saves++; return true;
                case nameof(IWcsRepository.EnqueueAdminLog):
                    if (FailAudit) throw new InvalidOperationException("audit down");
                    Audit.Add((AdminLogRecord)args![0]!); return true;
                case nameof(IWcsRepository.GetTopPlayersAsync): return Query(Top);
                case nameof(IWcsRepository.GetTopPlayersByRaceAsync): return Query(RaceTop);
                case nameof(IWcsRepository.GetPlayerRankAsync): return Query(Rank);
                case nameof(IWcsRepository.CreateBackupAsync): return Backup();
                default: throw new NotSupportedException(method.Name);
            }
        }
    }

    private readonly Lobby game = new();
    private readonly Screen screen = new();
    private readonly RaceRegistry registry = new(NullLogger.Instance);
    private readonly WcsConfig config = new()
    {
        AllowInspectUltimateBind = true, ItemHudEnabled = true, SkillSounds = true,
        RaceClanTag = false, ShopGiftEnabled = true
    };
    private readonly WcsMenuService menus;
    private readonly PlayerSession session, victimSession;
    private readonly Repo repo;
    private readonly ShopService shop;
    private readonly ProgressionService progression;
    private readonly WcsPlugin plugin;
    private readonly UpdateService updater;
    private readonly string moduleDir;
    private int reloads, validations;
    private bool panorama = true;
    private CCSPlayerController Player => game.Owner;
    private BaseMenu Page => Assert.IsAssignableFrom<BaseMenu>(screen.Current);
    private PanoramaList Panel => Assert.IsType<PanoramaList>(screen.Current);
    private IEnumerable<string> Messages => game.Invocations("PrintChat").Select(a => (string)a[1]!);
    private ItemOption Option(string prefix)
        => Assert.Single(Page.ItemOptions, o => o.Text.StartsWith(prefix, StringComparison.Ordinal));
    private void Click(string prefix)
    {
        var option = Option(prefix);
        Assert.Equal(DisableOption.None, option.DisableOption);
        option.OnSelect!(Player, option);
    }
    private void ClickStale(string prefix)
    {
        var option = Option(prefix);
        option.OnSelect!(Player, option);
    }
    private RaceDefinition Race(string name) => registry.Races.First(r => r.Name == name);
    private void MaxCurrentRace(PlayerSession s)
    {
        var race = registry.GetRace(s.CurrentRaceKey)!;
        s.CurrentProgress.Level = race.Skills.Sum(sk => sk.MaxLevel);
        s.CurrentProgress.Unused = 0;
        foreach (var skill in race.Skills) s.SetSkillLevel(skill.Key, skill.MaxLevel);
    }
    private async Task RunFrameAsync()
    {
        // Leave the worker thread free for the background repository call.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var frame = await screen.Frames.Reader.ReadAsync(timeout.Token);
        frame();
    }

    public MenuCoverageTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        registry.LoadAll(Path.Combine(root.FullName, "src/WCS2/configs"));

        moduleDir = Path.Combine(Path.GetTempPath(), "wcs-menu-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(moduleDir, "configs"));
        plugin = (WcsPlugin)RuntimeHelpers.GetUninitializedObject(typeof(WcsPlugin));
        plugin.ModulePath = Path.Combine(moduleDir, "WCS2.dll");
        plugin.Logger = NullLogger.Instance;
        updater = (UpdateService)RuntimeHelpers.GetUninitializedObject(typeof(UpdateService));
        Screen.SetField(updater, "_plugin", plugin);
        Screen.SetField(updater, "_config", config);
        Screen.SetField(updater, "_cacheLock", new object());

        var repoProxy = DispatchProxy.Create<IWcsRepository, Repo>();
        repo = (Repo)repoProxy;
        progression = new ProgressionService(null!, config, registry, repoProxy, game.Effects, NullLogger.Instance)
            { World = game };
        progression.AttachSession(1, 101, false, "Tester", false, s => s.IsLoaded = true);
        progression.AttachSession(2, 102, false, "Player2", false, s => s.IsLoaded = true);
        progression.AttachSession(3, 103, true, "Bot", false, s => s.IsLoaded = true);
        session = Assert.IsType<PlayerSession>(progression.GetTypedSession(Player));
        victimSession = Assert.IsType<PlayerSession>(progression.GetTypedSession(game.Victim));
        session.CurrentRaceKey = Race("Human Alliance").Key;
        victimSession.CurrentRaceKey = Race("Human Alliance").Key;
        shop = new ShopService(registry, progression, game.Effects);
        shop.BindEngine(game.Record<ISkillExecutionEngine>());
        menus = new WcsMenuService(plugin, config, registry, progression, shop,
            repoProxy, game.Effects, updater, _ => reloads++, _ => validations++)
        {
            Runtime = screen,
            PanoramaAvailable = _ => panorama,
            ShowList = (_, panel) => screen.Current = panel
        };
    }

    public void Dispose()
    {
        try { Directory.Delete(moduleDir, recursive: true); } catch { /* temp cleanup */ }
    }

    // --- Main menu, race selection, prestige ---

    [Fact]
    public void MainMenu_EveryEntryNavigatesAndAdminEntryFollowsPermission()
    {
        session.CurrentProgress.Unused = 2;
        session.BankLevel = 7;
        menus.OpenMainMenu(Player);
        Assert.Contains("Human Alliance", Page.Title);
        Option("Spend Skills (2 pts)");
        Option("Level Bank (7 lvls)");
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("[Admin]"));

        Click("Show My Skills");
        Assert.Contains(Messages, m => m.Contains("Human Alliance"));
        menus.OpenMainMenu(Player);
        Click("WCS Help");
        Assert.Contains(Messages, m => m.Contains("!changerace"));
        menus.OpenMainMenu(Player);
        Click("Change Race");
        Assert.Equal("Select Race Category", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Spend Skills");
        Assert.Contains("Spend Skills (2 pts)", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Race Info");
        Assert.Equal("Race Info", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Player Info");
        Assert.Equal("Player Info", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Level Bank");
        Assert.Contains("Level Bank: 7 lvls", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Shop Menu");
        Assert.Contains("WCS Shop", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Prestige Race");
        Assert.Contains("Prestige: Human Alliance", Page.Title);
        menus.OpenMainMenu(Player);
        Click("Settings");
        Assert.Equal("WCS Settings", Page.Title);

        session.SetSkillLevel("invisibility", 3);
        menus.OpenMainMenu(Player);
        Click("Reset Skills");
        Assert.Equal(0, session.GetSkillLevel("invisibility"));
        Assert.Contains(Messages, m => m.Contains("Skills reset"));

        screen.Admin = true;
        menus.OpenMainMenu(Player);
        Click("[Admin]");
        Assert.True(Panel.Admin);
    }

    [Fact]
    public void MainMenu_PrestigeBadgeAndReadyLabelReflectProgress()
    {
        session.CurrentProgress.Prestige = 2;
        menus.OpenMainMenu(Player);
        Assert.Contains("★2", Page.Title);
        Option("Prestige Race (★2)");
        MaxCurrentRace(session);
        menus.OpenMainMenu(Player);
        Option("Prestige Race [Ready]");
        Click("Prestige Race [Ready]");
        Assert.Contains("★2", Page.Title);
        Option(">> Confirm Prestige (★3)");
        Option("Reset to Lv.0 -> ★3");
        Assert.Contains("All unlocked races stay safe", Panel.Details[Option("Reset to Lv.0")]);
    }

    [Theory]
    [InlineData("no-such-race-404", "No races matching")]
    [InlineData("Alliance", "Changed race to Human Alliance")]
    public void ChangeRace_SearchReportsNoMatchAndSwitchesUniqueMatch(string query, string expected)
    {
        session.CurrentRaceKey = Race("Night Elf").Key;
        menus.OpenChangeRaceCategories(Player, searchFilter: query);
        Assert.Contains(Messages, m => m.Contains(expected));
        if (query == "Alliance") Assert.Equal(Race("Human Alliance").Key, session.CurrentRaceKey);
    }

    [Fact]
    public void ChangeRace_AmbiguousSearchListsMatchesAndClickSwitches()
    {
        menus.OpenChangeRaceCategories(Player, searchFilter: "mage");
        Assert.Contains("Search: mage", Page.Title);
        Assert.True(Page.ItemOptions.Count >= 2);
        Assert.All(Page.ItemOptions, o => Assert.Contains("mage", o.Text, StringComparison.OrdinalIgnoreCase));
        var target = Page.ItemOptions.First(o => o.DisableOption == DisableOption.None);
        string name = target.Text.Split(" [")[0];
        target.OnSelect!(Player, target);
        Assert.Equal(name, registry.GetRace(session.CurrentRaceKey)!.Name);
    }

    [Fact]
    public void RacePortraits_CoverBothMenusAndFavoritesOnlyOnUi2()
    {
        Screen.SetField(menus.Catalog, "Settings", new MenuSettings { UiVersion = 1 });
        menus.OpenRaceInfoCategories(Player);
        Assert.Empty(Panel.ShopIcons);
        Screen.SetField(menus.Catalog, "Settings", new MenuSettings { UiVersion = 2 });
        menus.OpenRaceInfoCategories(Player);
        Assert.Equal(registry.Races.Count, Panel.ShopIcons.Count);
        foreach (var race in registry.Races)
        {
            Assert.Equal("race_" + race.Key, race.Icon);
            Assert.Equal("ui_icon_" + race.Icon, Panel.ShopIcons[Option(race.Name)]);
        }
        session.SetFavoriteRaceKeys(["night_elves"]);
        menus.OpenChangeRaceCategories(Player);
        Click("Favorites (1)");
        Assert.Equal("ui_icon_race_night_elves", Panel.ShopIcons[Option("Night Elf")]);
        menus.OpenChangeRaceCategories(Player);
        Click("All races");
        Assert.Equal(registry.Races.Count, Panel.ShopIcons.Count);
        Assert.Equal("ui_icon_race_fat_guy", Panel.ShopIcons[Option("Fat Guy")]);
    }

    [Theory]
    [InlineData("human_alliance", null, "race_human_alliance")]
    [InlineData("custom_one", null, "race_custom")]
    [InlineData("custom_one", " RACE_WARDEN ", "race_warden")]
    [InlineData("custom_one", "race_missing", "race_custom")]
    [InlineData("custom_one", "shop_pickpocket", "race_custom")]
    [InlineData("human_alliance", "race_custom", "race_custom")]
    public void RacePortraits_ResolveOnlyBundledKeys(string key, string? icon, string expected)
    {
        var race = new RaceDefinition { Key = key, Icon = icon };
        Assert.Null(WcsMenuService.RaceIconClass(race, 1));
        Assert.Equal("ui_icon_" + expected, WcsMenuService.RaceIconClass(race, 2));
    }

    [Fact]
    public void ChangeRace_CategoriesShowFavoritesRecentLockedAndFeatured()
    {
        config.FeaturedRaceEnabled = true;
        session.SetFavoriteRaceKeys([Race("Night Elf").Key, "gone_race"]);
        session.RecordRecentRace(Race("Orcish Horde").Key);
        session.RecordRecentRace("gone_race");
        menus.OpenChangeRaceCategories(Player);
        Option("Favorites (1)");
        Option("Recently Played (1)");
        Click("Favorites (1)");
        Assert.Single(Page.ItemOptions);
        Assert.StartsWith("Night Elf", Page.ItemOptions[0].Text);

        menus.OpenChangeRaceCategories(Player);
        Click("Recently Played (1)");
        Assert.StartsWith("Orcish Horde", Page.ItemOptions[0].Text);

        menus.OpenChangeRaceCategories(Player);
        var all = Page.ItemOptions.First(o => o.Text.StartsWith("All races"));
        all.OnSelect!(Player, all);
        Assert.Equal(registry.Races.Count, Page.ItemOptions.Count);
        var current = Option("Human Alliance");
        Assert.Contains("[ACTIVE]", current.Text);
        Assert.NotEqual(DisableOption.None, current.DisableOption);
        var locked = Option("Fat Guy");
        Assert.Contains("[Req 100, you:", locked.Text);
        Assert.NotEqual(DisableOption.None, locked.DisableOption);
        Assert.Contains(Page.ItemOptions, o => o.Text.Contains("[FEATURED"));
        // Even a stale click on the locked race is refused with feedback.
        locked.OnSelect!(Player, locked);
        Assert.Equal(Race("Human Alliance").Key, session.CurrentRaceKey);
        Assert.Contains(Messages, m => m.Contains("Fat Guy"));
    }

    [Fact]
    public void FormatLockedRaceStatus_ClampsNegativeProgress()
    {
        Assert.Equal("[Req 50, you: 0]", WcsMenuService.FormatLockedRaceStatus(50, -3));
        Assert.Equal("[Req 50, you: 37]", WcsMenuService.FormatLockedRaceStatus(50, 37));
    }

    [Fact]
    public void Prestige_ConfirmSuccessAwardsBankAnnouncesAndCloses()
    {
        MaxCurrentRace(session);
        int bank = session.BankLevel;
        menus.OpenPrestigeMenu(Player);
        Click(">> Confirm Prestige");
        Assert.Equal(1, session.CurrentProgress.Prestige);
        Assert.Equal(0, session.CurrentProgress.Level);
        Assert.Equal(bank + config.PrestigeBankBonus, session.BankLevel);
        Assert.Contains(screen.Announcements, m => m.Contains("prestiged") && m.Contains("★1"));
        Assert.Contains(game.Invocations("PlayNotificationSound"), a => (string)a[1]! == "UI.XP.LevelUp");
        Assert.Contains(game.Invocations("DrawHelix"), _ => true);
        Assert.Null(screen.Current);
        Assert.True(repo.Saves > 0);
    }

    [Fact]
    public void Prestige_ConfirmAfterProfileUnloadFailsWithoutPrestige()
    {
        MaxCurrentRace(session);
        menus.OpenPrestigeMenu(Player);
        session.IsLoaded = false;
        Click(">> Confirm Prestige");
        Assert.Equal(0, session.CurrentProgress.Prestige);
        Assert.Contains(Messages, m => m.Contains("still loading"));
        Assert.Null(screen.Current);
    }

    [Fact]
    public void Prestige_CancelInClassicModeReturnsToMainMenu()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        MaxCurrentRace(session);
        menus.OpenMainMenu(Player);
        var main = Page;
        Click("Prestige Race [Ready]");
        Click("Cancel");
        Assert.Contains("WCS Menu", Page.Title);
        Assert.NotSame(main, Page);
    }

    // --- Spend / refund ---

    [Theory]
    [InlineData(0, "no unspent skill points")]
    public void Spend_NoPointsExplainsInsteadOfOpening(int unused, string expected)
    {
        session.CurrentProgress.Unused = unused;
        menus.OpenSpendSkillsMenu(Player);
        Assert.Null(screen.Current);
        Assert.Contains(Messages, m => m.Contains(expected));
    }

    [Fact]
    public void Spend_AllMaxedOrLevelLockedExplainsInsteadOfOpening()
    {
        MaxCurrentRace(session);
        session.CurrentProgress.Unused = 1;
        menus.OpenSpendSkillsMenu(Player);
        // Nothing can be bought, but invested points can still be refunded.
        Assert.All(Page.ItemOptions.Where(o => !o.Text.StartsWith(">>")),
            o => Assert.NotEqual(DisableOption.None, o.DisableOption));
        Option(">> Refund a Skill Point");

        // Only Teleport (req. level 8) remains buyable, race level is 0.
        foreach (var skill in Race("Human Alliance").Skills)
            session.SetSkillLevel(skill.Key, skill.Name == "Teleport" ? 0 : skill.MaxLevel);
        session.CurrentProgress.Level = 0;
        session.CurrentProgress.Unused = 1;
        menus.OpenSpendSkillsMenu(Player);
        Assert.Contains("[Req Lvl 8]", Option("Teleport").Text);
        Assert.NotEqual(DisableOption.None, Option("Teleport").DisableOption);
    }

    [Fact]
    public void Spend_ClassicClickReopensWithRemainingPointsThenClosesAtZero()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 2;
        menus.OpenSpendSkillsMenu(Player);
        Click("Invisibility");
        Assert.Equal(1, session.UnusedPoints);
        Assert.Contains("Spend Skills (1 pts)", Page.Title);
        Click("Devotion aura");
        Assert.Equal(0, session.UnusedPoints);
        Assert.Null(screen.Current);
    }

    [Fact]
    public void Spend_StaleRaceClickReopensNewRaceOrClosesWithoutPoints()
    {
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 2;
        menus.OpenSpendSkillsMenu(Player);
        var other = Race("Night Elf");
        session.CurrentRaceKey = other.Key;
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 1;
        Click("Invisibility");
        Assert.Contains("Night Elf", Page.Title);
        Assert.Equal(1, session.UnusedPoints);

        session.CurrentRaceKey = Race("Orcish Horde").Key;
        session.CurrentProgress.Unused = 0;
        var option = Page.ItemOptions.First(o => o.DisableOption == DisableOption.None);
        option.OnSelect!(Player, option);
        Assert.Null(screen.Current);
    }

    [Fact]
    public void SpendAll_StaleRaceClosesAndZeroSpentIsReported()
    {
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 4;
        menus.OpenSpendSkillsMenu(Player);
        session.CurrentRaceKey = Race("Night Elf").Key;
        Click(">> Spend All");
        Assert.Null(screen.Current);
        Assert.Equal(0, repo.Saves);

        session.CurrentRaceKey = Race("Human Alliance").Key;
        MaxCurrentRace(session);
        session.CurrentProgress.Unused = 2;
        // Reopen through a race with an upgradable skill, then max it behind the menu.
        session.SetSkillLevel("invisibility", 0);
        menus.OpenSpendSkillsMenu(Player);
        session.SetSkillLevel("invisibility", 8);
        Click(">> Spend All");
        Assert.Contains(Messages, m => m.Contains("already at max level"));
        Assert.Null(screen.Current);
    }

    [Fact]
    public void Refund_EmptyStaleAndReopenFlows()
    {
        menus.OpenRefundSkillMenu(Player);
        Assert.Null(screen.Current);
        Assert.Contains(Messages, m => m.Contains("No invested skill points"));

        session.SetSkillLevel("invisibility", 2);
        session.SetSkillLevel("bash", 1);
        session.CurrentProgress.Level = 3;
        menus.OpenRefundSkillMenu(Player);
        Assert.Equal(2, Page.ItemOptions.Count);
        Click("Invisibility");
        Assert.Equal(1, session.GetSkillLevel("invisibility"));
        Assert.Contains("Refund Skill Point", Page.Title);
        Click("Bash");
        Assert.Equal(0, session.GetSkillLevel("bash"));
        Assert.Contains("Refund Skill Point", Page.Title);
        Click("Invisibility");
        // Nothing invested left: falls back to the spend menu.
        Assert.Contains("Spend Skills", Page.Title);

        session.SetSkillLevel("bash", 1);
        menus.OpenRefundSkillMenu(Player);
        session.CurrentRaceKey = Race("Night Elf").Key;
        Click("Bash");
        Assert.Null(screen.Current);
        session.CurrentRaceKey = Race("Human Alliance").Key;
        Assert.Equal(1, session.GetSkillLevel("bash")); // invested on the old race, untouched
    }

    [Fact]
    public void Refund_PanoramaSpendPanelTakesOverAfterLastPoint()
    {
        session.SetSkillLevel("invisibility", 1);
        session.CurrentProgress.Level = 1;
        int panelCalls = 0;
        menus.ShowSpendPanel = _ => { panelCalls++; return true; };
        menus.OpenRefundSkillMenu(Player);
        Click("Invisibility");
        Assert.Equal(1, panelCalls);
        Assert.Contains("Refund Skill Point", Page.Title); // panel replaces it in the real client
    }

    // --- Shop, quick-buy, gift, shop info ---

    [Fact]
    public void QuickBuy_UnknownAmbiguousAndUniqueMatch()
    {
        game.Balance = 5000;
        menus.QuickBuyItem(Player, "no-such-item-404");
        Assert.Contains(Messages, m => m.Contains("Unknown item"));
        menus.QuickBuyItem(Player, "of");
        Assert.Contains(Messages, m => m.Contains("Ambiguous item") && m.Contains("matches"));
        Assert.Equal(5000, game.Balance);
        menus.QuickBuyItem(Player, "belt");
        Assert.Equal(3200, game.Balance);
        Assert.Equal(1, session.GetItemCount("belt_of_vitality"));
        game.BotAll = true;
        menus.QuickBuyItem(Player, "boots");
        Assert.Equal(3200, game.Balance);
    }

    [Fact]
    public void Shop_ClassicCategoriesBuyAndReopenInCategory()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        game.Balance = 5000;
        menus.OpenShopMenu(Player);
        // Classic shop first lists categories, not items.
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Belt of Vitality"));
        var category = Page.ItemOptions.Skip(1).First(o => o.DisableOption == DisableOption.None);
        string categoryName = category.Text;
        category.OnSelect!(Player, category);
        Assert.Contains(categoryName, Page.Title);
        var buyable = Page.ItemOptions.FirstOrDefault(o =>
            o.DisableOption == DisableOption.None && o.Text.Contains("($"));
        Assert.NotNull(buyable);
        int before = game.Balance;
        buyable.OnSelect!(Player, buyable);
        Assert.True(game.Balance < before);
        Assert.Contains(categoryName, Page.Title); // reopened in the same category
    }

    [Fact]
    public void Shop_ClassicAutoBuyToggleRebuyAndAllOwned()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        game.Balance = 16000;
        session.LastPurchasedItems.Add("belt_of_vitality");
        menus.OpenShopMenu(Player);
        Click("Auto-Buy on Spawn: Off");
        Assert.True(session.ShopAutoBuyEnabled);
        Option("Auto-Buy on Spawn: On");
        Click(">> Rebuy");
        Assert.Equal(1, session.GetItemCount("belt_of_vitality"));
        Assert.True(game.Balance < 16000);

        foreach (var item in registry.Items)
            while (session.GetItemCount(item.Key) < Math.Max(1, item.MaxCount))
                session.AddItemCount(item.Key);
        menus.OpenShopMenu(Player);
        Click("All Items");
        // Instant items stay listed; every owned non-instant item is gone.
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Belt of Vitality"));
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Tome of Experience"));
    }

    [Fact]
    public void Shop_TagsReflectAliveDeadLimitAndLevel()
    {
        game.Balance = 16000;
        game.InWarmup = true;
        session.AddItemCount("tome_of_experience");
        // Round purchase cap is tracked separately from ownership.
        session.RecordRoundPurchase("tome_of_experience");
        menus.OpenShopMenu(Player);
        Assert.Contains("Warmup", Page.Title);
        game.InWarmup = false;
        Panel.BeforeRender!();
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Tome of Experience ([LIMIT])"));
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Belt of Vitality ($1800)"));

        game.Dead = true;
        game.Now += 1;
        Panel.BeforeRender();
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Belt of Vitality ([ALIVE])"));
        Assert.NotEqual(DisableOption.None,
            Page.ItemOptions.First(o => o.Text.StartsWith("Belt of Vitality")).DisableOption);
    }

    [Fact]
    public void Gift_GuardsAndTeammateList()
    {
        config.ShopGiftEnabled = false;
        menus.OpenGiftMenu(Player);
        Assert.Contains(Messages, m => m.Contains("gifting is currently disabled"));
        config.ShopGiftEnabled = true;

        game.TeamOverride = CsTeam.Spectator;
        menus.OpenGiftMenu(Player);
        Assert.Contains(Messages, m => m.Contains("join a team"));
        game.TeamOverride = null;

        game.DeadSlots.Add(2);
        menus.OpenGiftMenu(Player);
        Assert.Contains(Messages, m => m.Contains("No alive human teammates"));
        game.DeadSlots.Clear();

        game.Balance = 4321;
        menus.OpenGiftMenu(Player);
        Assert.Contains("$4321", Page.Title);
        // Only the alive human teammate; the bot on the other team is excluded.
        Assert.Single(Page.ItemOptions);
        Assert.StartsWith("Player2 (Total Lvl", Page.ItemOptions[0].Text);

        game.Replaced = true;
        Click("Player2");
        Assert.Contains(Messages, m => m.Contains("no longer an alive teammate"));
    }

    [Fact]
    public void PrintShopInfo_AllUniqueAmbiguousUnknown()
    {
        menus.PrintShopInfo(Player);
        Assert.Contains(Messages, m => m.Contains("WCS Shop Items"));
        Assert.Equal(registry.Items.Count + 1, Messages.Count());

        game.Calls.Clear();
        menus.PrintShopInfo(Player, "belt");
        Assert.Contains(Messages, m => m.Contains("Belt of Vitality"));
        Assert.True(Messages.Count() > 1);

        game.Calls.Clear();
        menus.PrintShopInfo(Player, "of");
        Assert.Single(Messages);
        menus.PrintShopInfo(Player, "no-such-item-404");
        Assert.Contains(Messages, m => m.Contains("no-such-item-404"));
    }

    // --- Info displays ---

    [Fact]
    public void RaceInfo_QueryHitMissAndTriggerLabels()
    {
        menus.OpenRaceInfoCategories(Player, raceQuery: "human_alliance");
        Assert.Contains(Messages, m => m.Contains("Human Alliance"));
        game.Calls.Clear();
        menus.OpenRaceInfoCategories(Player, raceQuery: "no-such-race-404");
        Assert.Equal("Race Info", Page.Title);
        Assert.Equal(registry.Races.Count, Page.ItemOptions.Count);

        var race = new RaceDefinition
        {
            Key = "crafted", Name = "Crafted", RequiredLevel = 5, MaxLevel = 0, Description = "",
            Skills =
            [
                new() { Key = "a", Name = "Ult", Trigger = SkillTrigger.PlayerUltimate, MaxLevel = 1 },
                new() { Key = "b", Name = "Act", Trigger = SkillTrigger.PlayerAbility, MaxLevel = 2 },
                new() { Key = "c", Name = "Die", Trigger = SkillTrigger.PlayerDeath, MaxLevel = 3 },
                new() { Key = "d", Name = "Hit", Trigger = SkillTrigger.PlayerVictim, MaxLevel = 4 },
                new() { Key = "e", Name = "Atk", Trigger = SkillTrigger.PlayerAttacker, MaxLevel = 5 },
                new() { Key = "f", Name = "Pas", Trigger = SkillTrigger.PlayerSpawn, MaxLevel = 6 }
            ]
        };
        session.GetOrCreateRaceProgress("crafted").Prestige = 3;
        game.Calls.Clear();
        menus.PrintRaceInfo(Player, race);
        Assert.Contains(Messages, m => m.Contains("Crafted") && m.Contains("★3") && m.Contains("Unlimited"));
        foreach (var tag in new[] { "[ULTIMATE]", "[ABILITY]", "[DEATH]", "[VICTIM]", "[ATTACKER]", "[PASSIVE]" })
            Assert.Contains(Messages, m => m.Contains(tag));
        Assert.Contains(Messages, m => m.Contains("mastery", StringComparison.OrdinalIgnoreCase)
                                       || m.Contains("Mastery") || m.Contains("kills", StringComparison.OrdinalIgnoreCase));

        config.MasteryKillThresholds = new List<int>();
        game.Calls.Clear();
        menus.PrintRaceInfo(Player, race);
        Assert.Equal(1 + race.Skills.Count, Messages.Count());
    }

    [Fact]
    public void PrintMySkills_AndAmbiguousMyInfoQuery()
    {
        session.CurrentProgress.Level = 4;
        menus.PrintMySkills(Player);
        Assert.Contains(Messages, m => m.Contains("Human Alliance"));
        game.Calls.Clear();
        menus.PrintMyInfo(Player, "mage");
        Assert.Contains(Messages, m => m.Contains("Ambiguous race") && m.Contains("matches"));
        Assert.Equal(Race("Human Alliance").Key, session.CurrentRaceKey);
    }

    [Fact]
    public void PlayerInfo_PrestigeTagsBotTargetAndReplacedHuman()
    {
        session.CurrentProgress.Prestige = 1;
        victimSession.CurrentProgress.Prestige = 2;
        menus.OpenPlayerInfoMenu(Player);
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Player1") && o.Text.Contains("★1"));
        Assert.Contains(Page.ItemOptions, o => o.Text.StartsWith("Player2") && o.Text.Contains("★2"));
        Click("Player3"); // bot target is listed and inspectable
        Assert.Contains(Messages, m => m.Contains("Player3"));
        game.Replaced = true;
        Click("Player2");
        Assert.Contains(Messages, m => m.Contains("no longer connected"));
    }

    [Fact]
    public void Bank_AllNeededZeroShowsDisabledRowAndUpdateConfigSwitches()
    {
        MaxCurrentRace(session);
        session.BankLevel = 10;
        menus.OpenLevelBankMenu(Player);
        var row = Option("All Race Skills Already Maxable");
        Assert.NotEqual(DisableOption.None, row.DisableOption);
        Option("Withdraw 1 Level(s)");
        Option("Withdraw 5 Level(s)");

        var replacement = new WcsConfig { SkillSounds = false, RaceClanTag = false };
        menus.UpdateConfig(replacement);
        menus.OpenSettingsMenu(Player);
        Assert.NotEqual(DisableOption.None, Option("Skill Sounds: Disabled by Server").DisableOption);
    }

    // --- Settings ---

    [Fact]
    public void Settings_ClassicStyleCyclesThroughAllStyles()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        session.MenuType = "wasd";
        menus.OpenSettingsMenu(Player);
        foreach (var expected in new[] { "html", "chat", "console", "wasd" })
        {
            Click("Classic Style:");
            Assert.Equal(expected, session.MenuType);
        }
        Assert.Equal(4, repo.Saves);
        session.IsLoaded = false;
        ClickStale("Classic Style:");
        Assert.Equal("wasd", session.MenuType);
    }

    [Fact]
    public void Settings_WasdConfirmKeyTogglesAndUpdatesPreviousMenu()
    {
        panorama = false;
        screen.RenderMode = Mode.Wasd;
        menus.OpenMainMenu(Player);
        var main = Assert.IsType<FakeWasdMenu>(Page);
        Click("Settings");
        Assert.IsType<FakeWasdMenu>(Page);
        Option("Menu Confirm Key: F");
        Click("Menu Confirm Key:");
        Assert.Equal("E", session.MenuSelectKey);
        Assert.Equal("E", Screen.GetField(main, "_wasdMenuSelectKey"));
        Assert.Contains(Messages, m => m.Contains("E (Use)"));
        Click("Menu Confirm Key:");
        Assert.Equal("F", session.MenuSelectKey);
        Assert.Contains(Messages, m => m.Contains("F (Inspect)"));
        // Descriptions land on the WASD menu, not a panorama panel.
        var wasd = Assert.IsType<FakeWasdMenu>(Page);
        Assert.Contains(wasd.Details.Values, d => d.Description != null && d.Description.Contains("Inspect"));
    }

    [Fact]
    public void Settings_RemainingPreferencesCycleAndPersist()
    {
        menus.OpenSettingsMenu(Player);
        Click("Ultimate Ready Sound:");
        Assert.False(session.UltimateSounds);
        Click("Ultimate Ready Sound:");
        Assert.True(session.UltimateSounds);

        session.EffectQuality = 0;
        menus.OpenSettingsMenu(Player);
        foreach (var label in new[] { "Low", "Medium", "High", "Off" })
        {
            Click("Skill Effect Quality:");
            Option($"Skill Effect Quality: {label}");
        }

        Click("Damage Numbers:");
        Option("Damage Numbers: Off");
        Click("Damage Numbers:");
        Option("Damage Numbers: On");
        config.DamageNumbersEnabled = false;
        menus.OpenSettingsMenu(Player);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Damage Numbers:"));

        config.DamageNumbersEnabled = true;
        session.KillRecapSeconds = 3;
        menus.OpenSettingsMenu(Player);
        foreach (var seconds in new[] { 5, 7, 10, 15, 3 })
        {
            Click("Kill Recap Duration:");
            Option($"Kill Recap Duration: {seconds} s");
        }
        session.IsLoaded = false;
        ClickStale("Kill Recap Duration:");
        Assert.Equal(3, session.KillRecapSeconds);
    }

    [Fact]
    public void CreateMenu_PassesSessionStyleAndSelectKeyToRuntime()
    {
        session.MenuType = "chat";
        session.MenuSelectKey = "E";
        menus.OpenSettingsMenu(Player);
        Assert.Equal("chat", screen.LastStyle);
        Assert.Equal("E", screen.LastSelectKey);
    }

    [Fact]
    public void ShowClassicList_SettingsRedirectAdminGateAndDescriptionJoin()
    {
        panorama = false;
        screen.RenderMode = Mode.Panorama; // build real panorama lists first
        var settings = (PanoramaList)screen.Create("WCS Settings", plugin, null, null, (_, _) => { });
        settings.Settings = true;
        menus.ShowClassicList(Player, settings);
        Assert.Equal("WCS Settings", Page.Title);
        Assert.IsType<FakeMenu>(Page);

        var adminList = (PanoramaList)screen.Create("Admin", plugin, null, null, (_, _) => { });
        adminList.Admin = true;
        screen.RenderMode = Mode.Classic;
        screen.Current = null;
        menus.ShowClassicList(Player, adminList);
        Assert.Null(screen.Current); // not an admin

        screen.Admin = true;
        var first = adminList.AddItem("First", (_, _) => { });
        var second = adminList.AddItem("Second", (_, _) => { });
        adminList.Details[first] = "only description";
        adminList.Page = 1;
        menus.ShowClassicList(Player, adminList);
        var classic = Assert.IsType<FakeMenu>(Page);
        Assert.Equal(0, classic.MenuTime); // admin menus do not auto-close
        Assert.Equal(new[] { "First", "Second" }, classic.ItemOptions.Select(o => o.Text));
        Assert.Same(first, classic.ItemOptions[0]);
        Assert.Same(second, classic.ItemOptions[1]);
    }

    [Fact]
    public void IsWcsAdmin_SteamIdListPermissionAndBotExclusion()
    {
        Assert.False(menus.IsWcsAdmin(Player));
        config.AdminSteamIds.Add(101);
        Assert.True(menus.IsWcsAdmin(Player));
        config.AdminSteamIds.Clear();
        screen.Admin = true;
        Assert.True(menus.IsWcsAdmin(Player));
        Assert.False(menus.IsWcsAdmin(game.Second)); // bot, even with permission
        game.BotAll = true;
        Assert.False(menus.IsWcsAdmin(Player));
    }

    [Fact]
    public void BotAndDisconnectedPlayersCannotOpenAnyMenu()
    {
        game.BotAll = true;
        menus.OpenMainMenu(Player);
        menus.OpenPrestigeMenu(Player);
        menus.OpenChangeRaceCategories(Player);
        menus.OpenSpendSkillsMenu(Player);
        menus.OpenRefundSkillMenu(Player);
        menus.OpenShopMenu(Player);
        menus.OpenGiftMenu(Player);
        menus.OpenRaceInfoCategories(Player);
        menus.PrintMySkills(Player);
        menus.OpenPlayerInfoMenu(Player);
        menus.OpenLevelBankMenu(Player);
        menus.OpenSettingsMenu(Player);
        menus.PrintShopInfo(Player);
        menus.PrintHelp(Player);
        menus.ShowTopPlayers(Player);
        menus.ShowMyRank(Player);
        Assert.Null(screen.Current);
        Assert.Empty(Messages);
        Assert.False(screen.Frames.Reader.TryPeek(out _));
    }

    // --- Leaderboards & rank ---

    [Fact]
    public async Task TopPlayers_EmptyListAndOwnRankFooter()
    {
        menus.ShowTopPlayers(Player);
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("WCS Top 10 Players"));
        Assert.Contains(Messages, m => m.Contains("No ranked players recorded yet"));

        repo.Top =
        [
            new() { SteamId = 555, Name = "Alice", CurrentRace = Race("Human Alliance").Key, TotalLevel = 300, TotalPrestige = 2 },
            new() { SteamId = 556, Name = "Bob", CurrentRace = "removed_race", TotalLevel = 200 }
        ];
        game.Calls.Clear();
        menus.QueryLimiter.Reset(); // simulate the M16 cooldown having elapsed
        menus.ShowTopPlayers(Player);
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("#1") && m.Contains("Alice") && m.Contains("★2")
                                       && m.Contains("Total Lvl") && m.Contains("Human Alliance"));
        Assert.Contains(Messages, m => m.Contains("#2") && m.Contains("Bob") && m.Contains("removed_race"));
        Assert.Contains(Messages, m => m.Contains("#3") && m.Contains("40")); // own-rank footer

        // Caller replaced on the slot while the query ran: nothing is printed.
        game.Calls.Clear();
        menus.ShowTopPlayers(game.Victim);
        game.Replaced = true; // slot reused before the frame callback runs
        await RunFrameAsync();
        Assert.Empty(Messages);
    }

    [Fact]
    public async Task TopPlayersByRace_UnknownAmbiguousEmptyAndList()
    {
        menus.ShowTopPlayersByRace(Player, "no-such-race-404");
        Assert.Contains(Messages, m => m.Contains("Unknown race"));
        menus.ShowTopPlayersByRace(Player, "mage");
        Assert.Contains(Messages, m => m.Contains("Ambiguous race"));

        menus.ShowTopPlayersByRace(Player, "human");
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("No ranked players recorded for Human Alliance"));

        repo.RaceTop =
        [
            new() { SteamId = 555, Name = "Alice", Prestige = 1, Level = 32, Xp = 900 },
            new() { SteamId = 556, Name = "Bob", Level = 20, Xp = 100 }
        ];
        game.Calls.Clear();
        menus.QueryLimiter.Reset(); // simulate the M16 cooldown having elapsed
        menus.ShowTopPlayersByRace(Player, "human_alliance");
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("WCS Top 10 — Human Alliance"));
        Assert.Contains(Messages, m => m.Contains("Alice") && m.Contains("★1") && m.Contains("Lvl") && m.Contains("900 XP"));
        Assert.Contains(Messages, m => m.Contains("Bob") && m.Contains("20"));
    }

    [Fact]
    public async Task MyRank_PrintsSessionImmediatelyAndRankFromRepository()
    {
        session.CurrentProgress.Level = 12;
        session.CurrentProgress.Xp = 40;
        session.CurrentProgress.Prestige = 1;
        session.RestedXp = 25;
        session.BankLevel = 6;
        menus.ShowMyRank(Player);
        Assert.Contains(Messages, m => m.Contains("Human Alliance") && m.Contains("★1")
                                       && m.Contains("Lvl 12") && m.Contains("Rested XP: 25") && m.Contains("Bank: 6"));
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("Your Rank:") && m.Contains("#3/40") && m.Contains("123"));
    }

    [Fact]
    public void PrintHelp_PrintsEveryCanonicalLine()
    {
        menus.PrintHelp(Player);
        Assert.Equal(WcsMenuService.HelpLines.Count + 1, Messages.Count());
        foreach (var line in WcsMenuService.HelpLines)
            Assert.Contains(line, Messages);
    }

    // --- Admin & root tools ---

    private void OpenAdmin(bool root = false)
    {
        screen.Admin = true;
        screen.Root = root;
        menus.OpenAdminMenu(Player);
    }

    [Fact]
    public void Admin_RootMenuShowsMaintenanceToolsAndLiveUpdateLabel()
    {
        Directory.CreateDirectory(Path.Combine(moduleDir, "defaults", "configs"));
        File.WriteAllText(Path.Combine(moduleDir, "defaults", "configs", "items.json"), "[]");
        OpenAdmin(root: true);
        Option("WCS2 Updates");
        Option("Compare Default Configs (1 Pending)");
        Option("XP Multiplier Event (1x)");
        Option("Backup SQLite Database");
        Option("Workshop Downloads");
        // BeforeRender refreshes the update label while the panel is open.
        Screen.SetField(updater, "_manualChecks", 1);
        Panel.BeforeRender!();
        Option("WCS2 Updates (Checking...)");
        Screen.SetField(updater, "_manualChecks", 0);

        // Reload focus restores the panorama page containing the reload row.
        menus.OpenAdminMenu(Player, focusReload: true);
        int reloadIndex = Page.ItemOptions.FindIndex(o => o.Text.StartsWith("Reload WCS"));
        Assert.Equal(reloadIndex / PanoramaList.Rows, Panel.Page);
    }

    [Fact]
    public void Admin_WorkshopFlowFixReloadConfirmAndStaleClicks()
    {
        screen.WorkshopState = "Config 0, live 0. Run wcs_workshop fix.";
        OpenAdmin();
        Click("Workshop Downloads");
        Assert.Equal("Workshop Downloads", Page.Title);
        Option("Config 0, live 0");
        Click("Enable downloads on mount");
        Assert.Contains(Messages, m => m.Contains("Config 1, live 1"));
        Assert.Equal("Workshop Downloads", Page.Title);
        Click("Reload current map (de_test)");
        Assert.Contains("Reload map", Page.Title);
        Click("Cancel");
        Assert.Equal("Workshop Downloads", Page.Title);
        Click("Reload current map (de_test)");
        screen.Admin = false;
        ClickStale("Confirm reload of de_test");
        Assert.DoesNotContain(Messages, m => m.Contains("Reloading de_test"));
        screen.Admin = true;
        Click("Confirm reload of de_test");
        Assert.Contains(Messages, m => m.Contains("Reloading de_test"));

        screen.Admin = false;
        menus.OpenAdminMenu(Player);
        Assert.Contains(Messages, m => m.Contains("do not have WCS admin permissions"));
    }

    [Fact]
    public void AdminSettings_TogglesPersistAuditAndReopen()
    {
        OpenAdmin();
        Click("Admin Settings");
        Assert.Equal("WCS Admin Settings", Page.Title);
        string configPath = Path.Combine(moduleDir, "configs", "wcs.json");

        bool ready = config.UltimateReadySound;
        Click("Ultimate Ready Sound:");
        Assert.Equal(!ready, config.UltimateReadySound);
        Assert.True(File.Exists(configPath));
        Assert.Contains(repo.Audit, a => a.Action == "admin_setting" && a.Details.Contains("ultimate_ready_sound"));
        Assert.Equal(101UL, repo.Audit[^1].AdminSteamId);
        Assert.Equal("Player1", repo.Audit[^1].AdminName);

        Click("Skill Sounds:");
        Assert.False(config.SkillSounds);
        Click("Skill Sound Volume:");
        Assert.Equal("Skill Sound Volume", Page.Title);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Server Default"));
        Click("40%");
        Assert.Equal(40, config.SkillSoundVolume);
        Assert.Equal("WCS Admin Settings", Page.Title);

        Click("Custom Player Models:");
        Assert.Contains(Messages, m => m.Contains("Custom Player Models:"));
        Click("Damage Numbers:");
        Assert.False(config.DamageNumbersEnabled);
        Assert.Contains(Messages, m => m.Contains("Damage Numbers: Off"));

        Click("Damage Number Size:");
        Assert.Contains("Damage Number Size (Current:", Page.Title);
        Option("28 (Legacy)");
        Option("100 (Default)");
        Click("150");
        Assert.Equal(150, config.DamageNumbersSize);
        Assert.Equal("WCS Admin Settings", Page.Title);
        Click("Damage Number Size:");
        Click("150"); // unchanged size: no rewrite, back to settings
        Assert.Equal("WCS Admin Settings", Page.Title);

        config.UltimateNotifications = "infobox";
        menus.OpenAdminMenu(Player);
        Click("Admin Settings");
        foreach (var label in new[] { "Chat", "Off", "Infobox" })
        {
            Click("Ultimate Notifications:");
            Option($"Ultimate Notifications: {label} (Cycle)");
        }
        Assert.Equal("infobox", config.UltimateNotifications);
        Assert.Contains(repo.Audit, a => a.Details.Contains("ultimate_notifications=infobox"));
    }

    [Fact]
    public void AdminSettings_SaveFailureRollsBackAndStaleClicksClose()
    {
        // A directory where wcs.json belongs makes every save fail.
        Directory.CreateDirectory(Path.Combine(moduleDir, "configs", "wcs.json"));
        OpenAdmin();
        Click("Admin Settings");
        bool sounds = config.SkillSounds;
        Click("Skill Sounds:");
        Assert.Equal(sounds, config.SkillSounds);
        Assert.Contains(Messages, m => m.Contains("Could not save wcs.json"));
        Click("Custom Player Models:");
        Assert.Contains(Messages, m => m.Contains("Custom Player Models setting unchanged"));
        Click("Damage Numbers:");
        Assert.Contains(Messages, m => m.Contains("Damage Numbers setting unchanged"));
        Click("Damage Number Size:");
        float size = config.DamageNumbersSize;
        Click("200");
        Assert.Equal(size, config.DamageNumbersSize);
        Assert.Contains(Messages, m => m.Contains("Damage number size unchanged"));
    }

    [Fact]
    public void AdminSettings_NonAdminStaleClicksChangeNothing()
    {
        OpenAdmin();
        Click("Admin Settings");
        screen.Admin = false;
        foreach (var prefix in new[]
                 {
                     "Ultimate Ready Sound:", "Skill Sounds:", "Custom Player Models:",
                     "Damage Numbers:", "Ultimate Notifications:"
                 })
        {
            var option = Option(prefix);
            option.OnSelect!(Player, option);
            if (prefix is "Custom Player Models:" or "Damage Numbers:" or "Ultimate Notifications:")
                Assert.Equal(PostSelectAction.Close, option.PostSelectAction);
        }
        Assert.True(config.SkillSounds);
        Assert.True(config.DamageNumbersEnabled);
        Assert.Empty(repo.Audit);
        // Submenus refuse to open without admin rights.
        ClickStale("Skill Sound Volume:");
        Assert.Equal("WCS Admin Settings", Page.Title);
        ClickStale("Damage Number Size:");
        Assert.Equal("WCS Admin Settings", Page.Title);
    }

    [Fact]
    public void XpMultiplier_PresetsResetAndRootGate()
    {
        OpenAdmin(root: true);
        Click("XP Multiplier Event");
        Assert.Equal("XP Multiplier Event", Page.Title);
        var status = Page.ItemOptions[0];
        Click("Reset to 1x");
        Assert.Contains(Messages, m => m.Contains("already 1x"));
        Click("2x XP (Unlimited)");
        Assert.Contains(screen.Announcements, m => m.Contains("XP event active") && m.Contains("until reset"));
        Assert.Contains("2", status.Text);
        Assert.Contains(repo.Audit, a => a.Action == "xp_multiplier");
        Click("1.5x XP (30 min)");
        Assert.Contains(screen.Announcements, m => m.Contains("1.5") && m.Contains("for"));
        Click("Reset to 1x");
        Assert.Contains(screen.Announcements, m => m.Contains("XP event ended"));

        screen.Root = false;
        var preset = Option("2x XP (30 min)");
        preset.OnSelect!(Player, preset);
        Assert.Equal(PostSelectAction.Close, preset.PostSelectAction);
        menus.OpenAdminMenu(Player);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("XP Multiplier"));
    }

    private void WriteDefault(string relative, string content, string? live = null)
    {
        string defaults = Path.Combine(moduleDir, "defaults", "configs", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(defaults)!);
        File.WriteAllText(defaults, content);
        if (live != null)
        {
            string livePath = Path.Combine(moduleDir, "configs", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(livePath)!);
            File.WriteAllText(livePath, live);
        }
    }

    [Fact]
    public void SyncConfigs_UpToDateNewUpdatedInstallAndCancel()
    {
        OpenAdmin(root: true);
        Click("Compare Default Configs (Up to Date)");
        Assert.Contains("Compare Default Configs (0 Pending)", Page.Title);
        var done = Option("All Default Races & Items Are Up to Date");
        Assert.NotEqual(DisableOption.None, done.DisableOption);

        WriteDefault("items.json", "[{\"key\":\"new\"}]");
        WriteDefault(Path.Combine("races", "human_alliance.json"), "{\"name\":\"Default\"}", "{\"name\":\"Local\"}");
        menus.OpenAdminMenu(Player);
        Click("Compare Default Configs (2 Pending)");
        Option("Replace All Pending (2)");
        Option("[NEW] items.json");
        Click("[UPDATED] human_alliance.json");
        Option("Patch");
        Option("Reject");
        Option("Replace");
        Click("Cancel");
        Assert.Contains("Compare Default Configs (2 Pending)", Page.Title);
        Click("[NEW] items.json");
        Click("Install");
        Assert.Contains("Install items.json?", Page.Title);
        Click("Yes - Install & Reload");
        Assert.True(File.Exists(Path.Combine(moduleDir, "configs", "items.json")));
        Assert.Contains(Messages, m => m.Contains("Installed default"));
        Assert.Contains("Compare Default Configs (1 Pending)", Page.Title);

        Click("Replace All Pending (1)");
        Assert.Contains("Replace All 1 Default", Page.Title);
        Click("Cancel");
        Assert.Contains("Compare Default Configs (1 Pending)", Page.Title);
        Click("Replace All Pending (1)");
        Click("Yes — Replace All (1)");
        Assert.Contains("Default", File.ReadAllText(Path.Combine(moduleDir, "configs", "races", "human_alliance.json")));
        Assert.Contains(Messages, m => m.Contains("Installed") && m.Contains("default config"));
        Assert.Equal("Compare Default Configs (0 Pending)", Page.Title);
    }

    [Fact]
    public void SyncConfigs_StaleDiffAndRootGate()
    {
        WriteDefault("items.json", "[]");
        OpenAdmin(root: true);
        Click("Compare Default Configs (1 Pending)");
        Click("[NEW] items.json");
        Click("Install");
        // Someone installed it while the confirmation was open.
        File.WriteAllText(Path.Combine(moduleDir, "configs", "items.json"), "[]");
        Click("Yes - Install & Reload");
        Assert.Contains(Messages, m => m.Contains("Config status changed"));
        Assert.Contains("Compare Default Configs (0 Pending)", Page.Title);

        screen.Root = false;
        var option = Page.ItemOptions[0];
        menus.OpenAdminMenu(Player);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Compare Default"));
        _ = option;
    }

    [Fact]
    public void Updates_StatusCheckInstallConfirmAndBusyStates()
    {
        var cached = new UpdateCheckResult(true, true, "3.6.11", "3.7.0", "v3.7.0",
            "wcs2.zip", null, null, null, null, "Update available", DateTimeOffset.UtcNow);
        Screen.SetField(updater, "_cachedResult", cached);
        OpenAdmin(root: true);
        Option("WCS2 Updates (v3.7.0 Available!)");
        Click("WCS2 Updates");
        Assert.Contains("WCS2 Updates (Current v", Page.Title);
        Option("Current Version: v");
        Click("Current Version:");
        Assert.Contains(Messages, m => m.Contains("Current WCS2 version: v"));
        Click("Latest: v3.7.0 (Update Available)");
        Assert.Contains(Messages, m => m.Contains("Update available"));
        Panel.BeforeRender!();
        Option("Check for Updates Now");
        Click("Check for Updates Now");
        Assert.Equal(1, screen.UpdateChecks);
        Assert.Contains(Messages, m => m.Contains("Checking GitHub"));

        Screen.SetField(updater, "_manualChecks", 1);
        Panel.BeforeRender();
        Option("Checking for Updates...");
        ClickStale("Checking for Updates...");
        Assert.Equal(1, screen.UpdateChecks); // already checking: no second trigger
        Screen.SetField(updater, "_manualChecks", 0);

        Click("Update WCS2 Now + Reload");
        Assert.Contains("Confirm Update (v3.7.0)", Page.Title);
        Click("Cancel");
        Assert.Contains("WCS2 Updates (Current v", Page.Title);
        Click("Update WCS2 Now + Reload");
        Click("Yes — Download, Verify & Reload (v3.7.0)");
        Assert.Equal(1, screen.UpdateInstalls);

        Screen.SetField(updater, "_isUpdating", 1);
        menus.OpenAdminMenu(Player);
        Click("WCS2 Updates");
        Option("Status: Update currently in progress...");
        var install = Option("Update WCS2 Now + Reload");
        install.OnSelect!(Player, install);
        Assert.Contains(Messages, m => m.Contains("already in progress"));
        Assert.Equal(1, screen.UpdateInstalls);
        Screen.SetField(updater, "_isUpdating", 0);

        screen.Root = false;
        var check = Option("Check for Updates Now");
        check.OnSelect!(Player, check);
        Assert.Equal(PostSelectAction.Close, check.PostSelectAction);
        Assert.Equal(1, screen.UpdateChecks);
    }

    [Fact]
    public async Task Backup_SuccessAndDoubleClickGuard()
    {
        var gate = new TaskCompletionSource<DbBackupResult>();
        repo.Backup = () => gate.Task;
        OpenAdmin(root: true);
        Click("Backup SQLite Database");
        Assert.Contains(Messages, m => m.Contains("Database backup started"));
        Assert.Contains(repo.Audit, a => a.Action == "db_backup");
        Click("Backup SQLite Database");
        Assert.Contains(Messages, m => m.Contains("already in progress"));
        gate.SetResult(new DbBackupResult("/tmp/wcs-backup.db", 4096, 2));
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("Database backup written") && m.Contains("4096 bytes"));
        Assert.Contains(screen.Console, m => m.Contains("Database backup written"));

    }

    [Fact]
    public async Task Backup_FailureAndRootGate()
    {
        OpenAdmin(root: true);
        repo.Backup = () => Task.FromException<DbBackupResult>(new IOException("disk full"));
        Click("Backup SQLite Database");
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("Database backup failed") && m.Contains("disk full"));

        screen.Root = false;
        var backup = Option("Backup SQLite Database");
        backup.OnSelect!(Player, backup);
        Assert.Equal(PostSelectAction.Close, backup.PostSelectAction);
        Assert.Contains(Messages, m => m.Contains("Only Root Admins"));
    }

    [Fact]
    public void AdminAllPlayers_GiveBankToLoadedHumansOnly()
    {
        OpenAdmin();
        Option("All Online Players (2)");
        Click("All Online Players (2)");
        Assert.Equal("Admin: All Online Players", Page.Title);
        int ownerBank = session.BankLevel, victimBank = victimSession.BankLevel;
        Click("Give +10 Bank Levels (All)");
        Assert.Equal(ownerBank + 10, session.BankLevel);
        Assert.Equal(victimBank + 10, victimSession.BankLevel);
        Assert.Contains(Messages, m => m.Contains("Gave +10 bank levels to 2 online player"));
        Assert.Contains(repo.Audit, a => a.Action == "give_bank_all");
        Click("Give +32 Bank Levels (All)");
        Assert.Equal(ownerBank + 42, session.BankLevel);

        screen.Admin = false;
        var option = Option("Give +10 Bank Levels (All)");
        option.OnSelect!(Player, option);
        Assert.Equal(PostSelectAction.Close, option.PostSelectAction);
        Assert.Equal(ownerBank + 42, session.BankLevel);
    }

    [Fact]
    public void AdminPlayerActions_BankResetForceRaceAndStaleTarget()
    {
        victimSession.SetSkillLevel("invisibility", 2);
        OpenAdmin();
        Click("Player2 (Lvl");
        Assert.Equal("Admin: Player2", Page.Title);
        Click("Give +10 Bank Levels");
        Assert.Equal(10, victimSession.BankLevel);
        Assert.Contains(Messages, m => m.Contains("Gave +10 bank levels to Player2"));
        Assert.Contains(repo.Audit, a => a.Action == "give_bank" && a.TargetSteamId == 102);
        Click("Reset Target Skills");
        Assert.Equal(0, victimSession.GetSkillLevel("invisibility"));
        Assert.Contains(repo.Audit, a => a.Action == "reset_skills");

        Click("Force Change Race");
        Assert.Equal("Set Race for Player2", Page.Title);
        Assert.Equal(registry.Races.Count, Page.ItemOptions.Count);
        Click("Night Elf");
        Assert.Equal(Race("Night Elf").Key, victimSession.CurrentRaceKey);
        Assert.Contains(Messages, m => m.Contains("Set Player2's race to Night Elf"));
        Assert.Contains(repo.Audit, a => a.Action == "set_race");

        game.Replaced = true;
        ClickStale("Human Alliance");
        Assert.Contains(Messages, m => m.Contains("Target player disconnected"));
        Assert.Equal("WCS Admin — Select Option / Player", Page.Title);
    }

    [Fact]
    public void AdminPlayerActions_SelfBankAndNonAdminStaleClick()
    {
        OpenAdmin();
        Click("Player1 (Lvl");
        Click("Give +32 Bank Levels");
        Assert.Equal(32, session.BankLevel);
        // No "an admin gave you" echo when admin and target are the same player.
        Assert.DoesNotContain(Messages, m => m.Contains("An admin gave you"));
        screen.Admin = false;
        var option = Option("Give +10 Bank Levels");
        option.OnSelect!(Player, option);
        Assert.Equal(PostSelectAction.Close, option.PostSelectAction);
        Assert.Equal(32, session.BankLevel);
    }

    // --- WASD spend cursor & preview formatting ---

    [Fact]
    public void Spend_WasdRefreshesInPlaceAndAdvancesCursorPastMaxedSkill()
    {
        panorama = false;
        screen.RenderMode = Mode.Wasd;
        session.CurrentProgress.Level = 20;
        session.CurrentProgress.Unused = 3;
        session.SetSkillLevel("invisibility", 7);
        menus.OpenSpendSkillsMenu(Player);
        var menu = Page;
        var instance = screen.AttachWasd(menu, choiceIndex: 1); // Spend All is row 0
        Click("Invisibility");
        Assert.Same(menu, Page); // refreshed in place, not reopened
        Assert.Contains("Spend Skills (2 pts)", Page.Title);
        Option("Invisibility [Max]");
        Assert.True(instance.Displays > 0);
        int choice = (int)Screen.GetField(instance, "CurrentChoiceIndex")!;
        Assert.NotEqual(1, choice); // cursor advanced to an upgradable skill
        Assert.Equal(DisableOption.None, Page.ItemOptions[choice].DisableOption);
    }

    [Fact]
    public void Spend_CursorRestoresLastSkillUntilPlayerStateCleared()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 5;
        menus.OpenSpendSkillsMenu(Player);
        Click("Bash"); // remembers Bash for this race
        screen.RenderMode = Mode.Wasd;
        menus.OpenSpendSkillsMenu(Player);
        var instance = screen.AttachWasd(Page, choiceIndex: 0);
        // Reopen with the instance active so cursor positioning runs.
        menus.OpenSpendSkillsMenu(Player);
        int bashIndex = Page.ItemOptions.FindIndex(o => o.Text.StartsWith("Bash"));
        Assert.Equal(bashIndex, (int)Screen.GetField(instance, "CurrentChoiceIndex")!);

        menus.ClearPlayerState(101);
        var fresh = screen.AttachWasd(Page, choiceIndex: 0);
        menus.OpenSpendSkillsMenu(Player);
        // Without a remembered skill the cursor lands on the refund row instead.
        int refundIndex = Page.ItemOptions.FindIndex(o => o.Text.StartsWith(">> Refund"));
        Assert.Equal(refundIndex, (int)Screen.GetField(fresh, "CurrentChoiceIndex")!);
        Assert.NotEqual(bashIndex, refundIndex);
        menus.ClearAllTransientState(); // idempotent on empty state
        menus.ClearPlayerState(404);
    }

    [Theory]
    [InlineData("max_stacks", 2, 4, "Stacks 2 → 4")]
    [InlineData("max_jumps", 2, 4, "Jumps 2 → 4")]
    [InlineData("jump_radius", 100, 150, "Jump 100 → 150u")]
    [InlineData("damage_decay", 0.5, 0.75, "Decay 50% → 75%")]
    [InlineData("damage_amp", 1.2, 1.5, "Dmg Amp +20% → +50%")]
    [InlineData("hp_per_stack", 5, 10, "HP/stack +5 → +10")]
    [InlineData("damage_bonus_per_stack", 0.02, 0.05, "Dmg/stack +2% → +5%")]
    [InlineData("speed_bonus_per_stack", 0.01, 0.03, "Spd/stack +1% → +3%")]
    [InlineData("charges", 1, 3, "Charges 1 → 3")]
    [InlineData("damage_multiplier", 1.2, 1.5, "Dmg +20% → +50%")]
    [InlineData("speed_multiplier", 1.1, 1.3, "Speed +10% → +30%")]
    [InlineData("attack_speed", 1.1, 1.4, "RoF +10% → +40%")]
    [InlineData("damage_absorb", 0.1, 0.25, "Absorb 10% → 25%")]
    [InlineData("blast_damage", 30, 45, "Blast 30 → 45 dmg")]
    [InlineData("survive_hp", 10, 25, "Survive 10 → 25 HP")]
    [InlineData("invuln_duration", 1, 2.5, "Invuln 1s → 2.5s")]
    public void Preview_GenericKeysKeepTheirUnits(string key, double first, double second, string expected)
    {
        var skill = new SkillDefinition
        {
            Name = "Example", MaxLevel = 2,
            Actions = [new() { Type = "message", LevelValues = new() { [key] = [first, second] } }]
        };
        Assert.Equal("Lvl 2: " + expected, WcsMenuService.FormatNextLevelEffect(skill, 1));
    }

    [Fact]
    public void Preview_MirrorPairPoisonParamsAndModeVariants()
    {
        var mirror = new SkillDefinition
        {
            Name = "Mirror", MaxLevel = 2,
            Actions = [new()
            {
                Type = "damage_absorb",
                LevelValues = new() { ["mirror_min"] = [2, 4], ["mirror_max"] = [6, 9] }
            }]
        };
        Assert.Equal("Lvl 1: Reflect 0 → 2-6", WcsMenuService.FormatNextLevelEffect(mirror, 0));
        Assert.Equal("Lvl 2: Reflect 2-6 → 4-9", WcsMenuService.FormatNextLevelEffect(mirror, 1));

        var poison = new SkillDefinition
        {
            Name = "Poison", MaxLevel = 2,
            Actions = [new() { Type = "poison_smoke" }]
        };
        poison.Actions[0].Params["damage_per_tick"] = JsonSerializer.SerializeToElement(7);
        poison.Actions[0].Params["interval"] = JsonSerializer.SerializeToElement(1);
        poison.Actions[0].Params["radius"] = JsonSerializer.SerializeToElement(200);
        Assert.Equal("Lvl 1: 7 dmg/1s (200u)", WcsMenuService.FormatNextLevelEffect(poison, 0));

        SkillDefinition WithParam(string type, string key, double first, double second,
            string param, object value)
        {
            var skill = new SkillDefinition
            {
                Name = "Example", MaxLevel = 2,
                Actions = [new() { Type = type, LevelValues = new() { [key] = [first, second] } }]
            };
            skill.Actions[0].Params[param] = JsonSerializer.SerializeToElement(value);
            return skill;
        }
        Assert.Equal("Lvl 2: Speed +10% → +20%",
            WcsMenuService.FormatNextLevelEffect(WithParam("speed", "value", 0.1, 0.2, "mode", "add"), 1));
        Assert.Equal("Lvl 2: Gravity -10% → -20%",
            WcsMenuService.FormatNextLevelEffect(WithParam("gravity", "value", 0.1, 0.2, "mode", "subtract"), 1));
        Assert.Equal("Lvl 2: Speed 90% → 80%",
            WcsMenuService.FormatNextLevelEffect(WithParam("aura", "value", 0.9, 0.8, "effect", "slow"), 1));
        var decoy = new SkillDefinition
        {
            Name = "Decoy", MaxLevel = 2,
            Actions = [new() { Type = "decoy_teleport" }]
        };
        decoy.Actions[0].Params["trigger_on"] = JsonSerializer.SerializeToElement("detonate");
        decoy.Actions[0].Params["max_distance"] = JsonSerializer.SerializeToElement(900);
        Assert.Equal("Lvl 1: Decoy TP (Detonate, 900u)", WcsMenuService.FormatNextLevelEffect(decoy, 0));
    }

    // --- Gift item menu, admin grants, bank withdrawals, stale clicks ---

    [Fact]
    public void Gift_ItemMenuGiftsCheapestEligibleThenRoundLimitApplies()
    {
        game.Balance = 10000;
        menus.OpenGiftMenu(Player);
        Click("Player2");
        Assert.Contains("Gift to Player2 ($10000)", Page.Title);
        Assert.Equal(registry.Items.Count, Page.ItemOptions.Count);
        // Items are sorted by cost; the first enabled row is giftable now.
        var item = Page.ItemOptions.First(o => o.DisableOption == DisableOption.None);
        item.OnSelect!(Player, item);
        Assert.True(game.Balance < 10000);
        Assert.Contains(Messages, m => m.Contains("Gifted") && m.Contains("Player2"));
        Assert.Contains(Messages, m => m.Contains("gifted you"));

        menus.OpenGiftMenu(Player);
        Assert.Contains(Messages, m => m.Contains("only gift one shop item per round"));
    }

    [Fact]
    public void Gift_ItemMenuUnaffordableAndStaleRecipientAreRefused()
    {
        game.Balance = 0;
        menus.OpenGiftMenu(Player);
        Click("Player2");
        Assert.All(Page.ItemOptions, o => Assert.NotEqual(DisableOption.None, o.DisableOption));
        var item = Page.ItemOptions[0];
        item.OnSelect!(Player, item); // stale click on an unavailable row
        Assert.Equal(0, game.Balance);
        Assert.DoesNotContain(Messages, m => m.Contains("Gifted"));

        game.Replaced = true;
        item.OnSelect!(Player, item);
        Assert.Contains(Messages, m => m.Contains("no longer connected"));
    }

    [Fact]
    public void AdminAllPlayers_XpAndLevelGrantsAuditAndEmptyLobby()
    {
        OpenAdmin();
        Click("All Online Players (2)");
        int ownerLevel = session.RaceLevel, victimLevel = victimSession.RaceLevel;
        Click("Give +100 XP (All)");
        Assert.Contains(repo.Audit, a => a.Action == "give_xp_all");
        Click("Give +1 Level (All)");
        Click("Give +5 Levels (All)");
        Assert.True(session.RaceLevel > ownerLevel);
        Assert.True(victimSession.RaceLevel > victimLevel);
        Assert.Equal(2, repo.Audit.Count(a => a.Action == "give_level_all"));
        Assert.Contains(Messages, m => m.Contains("Gave +5 levels to 2 online player"));

        session.IsLoaded = false;
        victimSession.IsLoaded = false;
        Click("Give +100 XP (All)");
        Click("Give +1 Level (All)");
        Click("Give +5 Levels (All)");
        Assert.Equal(3, Messages.Count(m => m.Contains("No loaded online players")));
    }

    [Fact]
    public void AdminPlayer_XpLevelGrantsAndTakeLevelAudit()
    {
        victimSession.CurrentProgress.Level = 10;
        OpenAdmin();
        Click("Player2 (Lvl");
        Click("Give +100 XP");
        Assert.Contains(repo.Audit, a => a.Action == "give_xp" && a.TargetSteamId == 102);
        Click("Give +1 Level");
        Click("Give +5 Levels");
        int afterGrants = victimSession.RaceLevel;
        Assert.True(afterGrants > 10);
        Click("Take -1 Level");
        Assert.True(victimSession.RaceLevel < afterGrants);
        Assert.Equal(2, repo.Audit.Count(a => a.Action == "give_level"));
        Assert.Contains(repo.Audit, a => a.Action == "take_level");
        Assert.Contains(Messages, m => m.Contains("Removed 1 level from Player2"));
    }

    [Fact]
    public void AdminPlayer_StaleTargetBotSwapAndForceRaceReturnToAdminMenu()
    {
        OpenAdmin();
        game.Replaced = true;
        Click("Player2 (Lvl");
        Assert.Contains(Messages, m => m.Contains("Target player is no longer connected"));
        Assert.Equal("WCS Admin — Select Option / Player", Page.Title);

        game.Replaced = false;
        var playerRow = Option("Player2 (Lvl");
        game.BotSlots.Add(2); // slot reused by a bot since the menu opened
        playerRow.OnSelect!(Player, playerRow);
        Assert.Equal("WCS Admin — Select Option / Player", Page.Title);
        game.BotSlots.Clear();
        menus.OpenAdminMenu(Player);

        Click("Player2 (Lvl");
        Assert.Equal("Admin: Player2", Page.Title);
        game.Replaced = true;
        ClickStale("Force Change Race");
        Assert.Contains(Messages, m => m.Contains("Target player is no longer connected"));
    }

    [Fact]
    public void Admin_AuditFailureNeverBlocksTheGrant()
    {
        repo.FailAudit = true;
        OpenAdmin();
        Click("Player2 (Lvl");
        Click("Give +10 Bank Levels");
        Assert.Equal(10, victimSession.BankLevel);
        Assert.Contains(Messages, m => m.Contains("Gave +10 bank levels to Player2"));
        Assert.Empty(repo.Audit);
    }

    [Fact]
    public void Bank_EmptyRowAndWithdrawClicksPlayEffect()
    {
        session.BankLevel = 0;
        menus.OpenLevelBankMenu(Player);
        Assert.NotEqual(DisableOption.None, Option("No Levels Available in Bank").DisableOption);

        session.BankLevel = 20;
        menus.OpenLevelBankMenu(Player);
        Click("Withdraw 1 Level(s)");
        Assert.Equal(19, session.BankLevel);
        Assert.Contains(Messages, m => m.Contains("Withdrew 1 level"));
        Assert.NotEmpty(game.Invocations("DrawHelix"));

        var allNeeded = Page.ItemOptions.First(o => o.Text.StartsWith("Withdraw All Needed"));
        allNeeded.OnSelect!(Player, allNeeded);
        Assert.True(session.BankLevel < 19);
        Assert.Contains(Messages, m => m.Contains("Withdrew"));
    }

    [Fact]
    public void Spend_LevelLockedWithoutRefundablePointsExplains()
    {
        foreach (var skill in Race("Human Alliance").Skills)
            skill.RequiredLevel = 99;
        session.CurrentProgress.Unused = 1;
        menus.OpenSpendSkillsMenu(Player);
        Assert.Null(screen.Current);
        Assert.Contains(Messages, m => m.Contains("can be upgraded at your current race level"));
    }

    [Fact]
    public void SpendAndRefund_StaleRaceClickClosesMenu()
    {
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 2;
        var humanProgress = session.CurrentProgress;
        menus.OpenSpendSkillsMenu(Player);
        session.CurrentRaceKey = Race("Night Elf").Key;
        Click(">> Spend All Evenly");
        Assert.Null(screen.Current);
        Assert.Equal(2, humanProgress.Unused);

        session.CurrentRaceKey = Race("Human Alliance").Key;
        session.SetSkillLevel("invisibility", 2);
        menus.OpenRefundSkillMenu(Player);
        session.CurrentRaceKey = Race("Night Elf").Key;
        ClickStale("Invisibility");
        Assert.Null(screen.Current);
        session.CurrentRaceKey = Race("Human Alliance").Key;
        Assert.Equal(2, session.GetSkillLevel("invisibility"));
    }

    [Fact]
    public void Spend_WasdCursorResetsOutOfRangeAndScrollsUp()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 5;
        menus.OpenSpendSkillsMenu(Player);
        Click("Bash"); // remembered for cursor restore
        screen.RenderMode = Mode.Wasd;
        menus.OpenSpendSkillsMenu(Player);
        int bashIndex = Page.ItemOptions.FindIndex(o => o.Text.StartsWith("Bash"));

        var stale = screen.AttachWasd(Page, choiceIndex: 99);
        menus.OpenSpendSkillsMenu(Player);
        Assert.Equal(bashIndex, (int)Screen.GetField(stale, "CurrentChoiceIndex")!);

        var bottom = screen.AttachWasd(Page, choiceIndex: Page.ItemOptions.Count - 1);
        menus.OpenSpendSkillsMenu(Player);
        Assert.Equal(bashIndex, (int)Screen.GetField(bottom, "CurrentChoiceIndex")!);
    }

    [Fact]
    public void AdminWasd_NextFrameRestoresCursorAndIgnoresStaleInstance()
    {
        panorama = false;
        screen.RenderMode = Mode.Wasd;
        OpenAdmin();
        var instance = screen.AttachWasd(Page, choiceIndex: 99);
        // Reopen so DisplayAdminMenu queues the next-frame cursor repair
        // against the now-active instance.
        menus.OpenAdminMenu(Player);
        while (screen.Frames.Reader.TryRead(out var frame)) frame();
        Assert.Equal(0, (int)Screen.GetField(instance, "CurrentChoiceIndex")!);

        // A frame for a menu that is no longer active must not move anything.
        Screen.SetField(instance, "CurrentChoiceIndex", 3);
        menus.OpenAdminMenu(Player);
        screen.ActiveInstance = null;
        while (screen.Frames.Reader.TryRead(out var staleFrame)) staleFrame();
        Assert.Equal(3, (int)Screen.GetField(instance, "CurrentChoiceIndex")!);
        Screen.SetField(instance, "CurrentChoiceIndex", 0);
        Assert.Equal(0, (int)Screen.GetField(instance, "CurrentChoiceIndex")!);
    }

    [Fact]
    public async Task MainMenu_TopAndRankEntriesPrintLeaderboard()
    {
        repo.Top = [new() { SteamId = 101, Name = "Player1", TotalLevel = 42, CurrentRace = Race("Human Alliance").Key, TotalPrestige = 1 }];
        menus.OpenMainMenu(Player);
        Click("WCS Top 10");
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("WCS Top 10 Players"));
        Assert.Contains(Messages, m => m.Contains("#1") && m.Contains("Player1"));

        menus.OpenMainMenu(Player);
        Click("My Rank & XP");
        await RunFrameAsync();
        Assert.Contains(Messages, m => m.Contains("Your Rank:") && m.Contains("#3/40"));
    }

    [Fact]
    public async Task Leaderboards_QueryFailurePrintsNoList()
    {
        var log = new CapturingHttpLogger();
        plugin.Logger = log;
        repo.FailQueries = true;
        menus.ShowTopPlayers(Player);
        menus.ShowTopPlayersByRace(Player, "Human Alliance");
        menus.ShowMyRank(Player);
        // Wait for all three catch blocks, not just entry into the concurrent queries.
        await HttpTestPlugin.WaitForAsync(() =>
            log.Contains("Failed fetching WCS Top 10 players.") &&
            log.Contains("Failed fetching WCS Top 10 players for race") &&
            log.Contains("Failed fetching player rank"), "leaderboard failure handlers");
        Assert.False(screen.Frames.Reader.TryPeek(out _));
        Assert.DoesNotContain(Messages, m => m.Contains("WCS Top 10"));
        Assert.DoesNotContain(Messages, m => m.Contains("Your Rank:"));
        // The in-memory rank line still prints immediately.
        Assert.Contains(Messages, m => m.Contains("Race:"));
    }

    [Fact]
    public void RootMenus_StaleClicksAfterRootLossAreRefused()
    {
        WriteDefault("items.json", "[]");
        OpenAdmin(root: true);
        var xp = Option("XP Multiplier Event");
        var sync = Option("Compare Default Configs");
        var updates = Option("WCS2 Updates");
        screen.Root = false;
        xp.OnSelect!(Player, xp);
        sync.OnSelect!(Player, sync);
        updates.OnSelect!(Player, updates);
        Assert.Contains(Messages, m => m.Contains("can manage XP multiplier"));
        Assert.Contains(Messages, m => m.Contains("can sync default configs"));
        Assert.Contains(Messages, m => m.Contains("can manage WCS2 updates"));

        screen.Root = true;
        menus.OpenAdminMenu(Player);
        Click("Compare Default Configs (1 Pending)");
        screen.Root = false;
        ClickStale("Replace All Pending (1)");
        Assert.Equal(2, Messages.Count(m => m.Contains("can sync default configs")));
        Assert.True(File.Exists(Path.Combine(moduleDir, "defaults", "configs", "items.json")));
        Assert.False(File.Exists(Path.Combine(moduleDir, "configs", "items.json")));

        // Admin-settings and damage-size entries re-check admin rights too.
        screen.Admin = false;
        menus.OpenAdminMenu(Player);
        Assert.Contains(Messages, m => m.Contains("do not have WCS admin permissions"));
    }

    [Fact]
    public void AdminSettingsAndDamageSize_StaleNonAdminClicksClose()
    {
        OpenAdmin();
        var settings = Option("Admin Settings");
        screen.Admin = false;
        settings.OnSelect!(Player, settings);
        Assert.Contains(Messages, m => m.Contains("do not have WCS admin permissions"));

        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Click("Admin Settings");
        Click("Damage Number Size:");
        var size = Option("150");
        screen.Admin = false;
        size.OnSelect!(Player, size);
        Assert.Equal(PostSelectAction.Close, size.PostSelectAction);
        Assert.NotEqual(150f, config.DamageNumbersSize);
    }

    [Fact]
    public void Workshop_StatusRowReopensDownloads()
    {
        OpenAdmin();
        Click("Workshop Downloads");
        var status = Page.ItemOptions[0];
        status.OnSelect!(Player, status);
        Assert.Equal("Workshop Downloads", Page.Title);
        Option("Enable downloads on mount");
    }

    [Fact]
    public void Shop_WasdAutoBuyToggleRefreshesRowInPlace()
    {
        panorama = false;
        screen.RenderMode = Mode.Wasd;
        game.Balance = 16000;
        menus.OpenShopMenu(Player);
        Click("All Items");
        var instance = screen.AttachWasd(Page, choiceIndex: 0);
        var shopPage = Page;
        Click("Auto-Buy on Spawn: Off");
        Assert.True(session.ShopAutoBuyEnabled);
        Assert.Same(shopPage, Page); // refreshed in place, not reopened
        Option("Auto-Buy on Spawn: On");
        Assert.True(instance.Displays > 0);
    }

    [Fact]
    public void ClassicList_CopiesOptionsAndSettingsShortcut()
    {
        panorama = false;
        screen.RenderMode = Mode.Classic;
        // PanoramaList's real constructor reads the native game directory;
        // build it uninitialized with the fields ShowClassicList reads, the
        // same way Screen.Create builds panel menus.
        PanoramaList MakeList(string title, bool admin = false, bool settings = false)
        {
            var list = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
            Screen.SetField(list, "ItemOptions", new List<ItemOption>());
            Screen.SetField(list, "Details", new Dictionary<ItemOption, string>());
            Screen.SetField(list, "ShopIcons", new Dictionary<ItemOption, string>());
            Screen.SetField(list, "Sent", new Dictionary<string, string>());
            list.Title = title;
            list.Admin = admin;
            list.Settings = settings;
            return list;
        }

        var list = MakeList("Classic Title");
        list.AddItem("First Row", (_, _) => { });
        menus.ShowClassicList(Player, list);
        Assert.Equal("Classic Title", Page.Title);
        Option("First Row");

        menus.ShowClassicList(Player, MakeList("Settings", settings: true));
        Assert.Equal("WCS Settings", Page.Title);

        menus.ShowClassicList(Player, MakeList("Admin", admin: true)); // not an admin: refused
        Assert.Equal("WCS Settings", Page.Title);
    }
}
