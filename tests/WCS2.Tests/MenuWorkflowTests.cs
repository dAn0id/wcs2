using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API.Core;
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

public partial class MenuWorkflowTests
{
    private sealed class Lobby : PrimitiveScenario
    {
        public bool Bot, InWarmup, Replaced;
        public override ulong SteamId(CCSPlayerController player)
            => Replaced && Slot(player) == 2 ? 999 : base.SteamId(player);
        public override bool Warmup => InWarmup;
        public override bool IsHltv(CCSPlayerController player) => false;
        public override bool IsBot(CCSPlayerController player) => Bot || Slot(player) == 3;
        public override bool PawnAlive(CCSPlayerController player) => !Dead;
        public override IEnumerable<CCSPlayerController> Players() => [Owner, Victim, Second];
        public override bool Connected(CCSPlayerController player) => !Disconnected;
    }

    private sealed class Screen : MenuRuntime
    {
        internal override string MapName => "de_dust2";
        public bool Admin;
        public string Locale = "en";
        internal override string Language(CCSPlayerController player) => Locale;
        internal override string ServerName => "Test";
        public PanoramaList? Current;
        internal override bool HasPermission(CCSPlayerController player, string permission)
            => Admin && permission == "@wcs/admin";
        internal override bool IsRoot(UpdateService updater, CCSPlayerController player) => false;
        internal override void Close(CCSPlayerController player) => Current = null;
        internal override bool Active(CCSPlayerController player, BaseMenu menu)
            => ReferenceEquals(Current, menu);
        internal override WasdMenuInstance? ActiveWasd(CCSPlayerController player) => null;

        internal override BaseMenu Create(string title, BasePlugin plugin, string? style, string? selectKey,
            Action<CCSPlayerController, PanoramaList>? show)
        {
            // Skip the native ConfigManager constructor. Keep real AddItem, Display and OnSelect.
            var list = (PanoramaList)RuntimeHelpers.GetUninitializedObject(typeof(PanoramaList));
            list.Title = title;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            foreach (var field in typeof(PanoramaList).GetFields(flags).Concat(typeof(BaseMenu).GetFields(flags)))
            {
                if (field.FieldType == typeof(Action<CCSPlayerController, PanoramaList>))
                    field.SetValue(list, show ?? ((_, panel) => Current = panel));
                else if (field.FieldType == typeof(Dictionary<ItemOption, string>))
                    field.SetValue(list, new Dictionary<ItemOption, string>());
                else if (field.FieldType == typeof(Dictionary<string, string>))
                    field.SetValue(list, new Dictionary<string, string>());
                else if (field.FieldType == typeof(List<ItemOption>))
                    field.SetValue(list, new List<ItemOption>());
            }
            return list;
        }
    }

    public class Saves : DispatchProxy
    {
        public int Count;
        public List<TopPlayerEntry> Overall = [];
        public List<RaceTopPlayerEntry> ByRace = [];
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            switch (method!.Name)
            {
                case nameof(IWcsRepository.GetTopPlayersAsync): return Task.FromResult(Overall);
                case nameof(IWcsRepository.GetTopPlayersByRaceAsync): return Task.FromResult(ByRace);
                case nameof(IWcsRepository.GetPlayerRankAsync): return Task.FromResult((4, 286, 782));
            }
            Assert.Equal(nameof(IWcsRepository.EnqueueSavePlayer), method.Name);
            Count++;
            return true;
        }
    }

    private readonly Lobby game = new();
    private readonly Screen screen = new();
    private readonly RaceRegistry registry = new(NullLogger.Instance);
    private readonly WcsConfig config = new() { AllowInspectUltimateBind = true, ItemHudEnabled = true, SkillSounds = true };
    private readonly WcsMenuService menus;
    private readonly PlayerSession session;
    private readonly ProgressionService progression;
    private readonly Saves saves;
    private readonly ShopService shop;
    private int reloads, validations;
    private CCSPlayerController Player => game.Owner;
    private PanoramaList Page => Assert.IsType<PanoramaList>(screen.Current);
    private ItemOption Option(string prefix) => Assert.Single(Page.ItemOptions, o => o.Text.StartsWith(prefix, StringComparison.Ordinal));
    private void Click(string prefix)
    {
        var option = Option(prefix);
        Assert.Equal(DisableOption.None, option.DisableOption);
        option.OnSelect!(Player, option);
    }

    public MenuWorkflowTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        registry.LoadAll(Path.Combine(root.FullName, "src/WCS2/configs"));
        var repo = DispatchProxy.Create<IWcsRepository, Saves>();
        saves = (Saves)repo;
        progression = new ProgressionService(null!, config, registry, repo, game.Effects, NullLogger.Instance) { World = game };
        progression.AttachSession(1, 101, false, "Tester", false, s => s.IsLoaded = true);
        session = Assert.IsType<PlayerSession>(progression.GetTypedSession(Player));
        session.CurrentRaceKey = registry.Races.First(r => r.Name == "Human Alliance").Key;
        shop = new ShopService(registry, progression, game.Effects);
        shop.BindEngine(game.Record<ISkillExecutionEngine>());
        menus = new WcsMenuService(null!, config, registry, progression, shop,
            repo, game.Effects, null!, _ => reloads++, _ => validations++)
        {
            Runtime = screen, PanoramaAvailable = _ => true, ShowList = (_, panel) => screen.Current = panel
        };
    }

    [Fact]
    public void MainMenu_OpensSettingsAndSavesChanges()
    {
        menus.OpenMainMenu(Player);
        Assert.Contains("Human Alliance", Page.Title);
        Click("Settings");
        Assert.True(Page.Settings);
        bool before = session.InspectUltimate;
        Click("Inspect Key");
        Assert.NotEqual(before, session.InspectUltimate);
        Assert.Equal(1, saves.Count);
    }
[Theory]
    [InlineData("Skill Sounds:")]
    [InlineData("Shop Auto-Buy:")]
    [InlineData("Item HUD:")]
    [InlineData("Kill Recap Toast:")]
    [InlineData("Spawn Text:")]
    [InlineData("Spectator Info:")]
    public void Settings_TogglesPersistAndCanBeReversed(string key)
    {
        menus.OpenSettingsMenu(Player);
        string before = Option(key).Text;
        Click(key);
        Assert.NotEqual(before, Option(key).Text);
        Click(key);
        Assert.Equal(before, Option(key).Text);
        Assert.Equal(2, saves.Count);
    }

    [Fact]
    public void Settings_CycleNotificationsAndSetPersonalVolumeWithoutChangingServerDefault()
    {
        menus.OpenSettingsMenu(Player);
        foreach (var mode in new[] { "infobox", "chat", "off", "" })
        {
            Click("Ultimate Notifications");
            Assert.Equal(mode, session.UltimateNotifications);
        }
        var original = config.SkillSoundVolume;
        var parent = Page;
        Click("Skill Sound Volume");
        Assert.Same(parent, Page.PrevMenu);
        Click("30%");
        Assert.Equal(30, session.SkillSoundVolume);
        Click("Skill Sound Volume");
        Click("Server Default");
        Assert.Null(session.SkillSoundVolume);
        Assert.Equal(original, config.SkillSoundVolume);
        Assert.Equal(6, saves.Count);
    }

    [Fact]
    public void Settings_ServerRestrictionsAndUnloadedProfileAreRespected()
    {
        config.SkillSounds = config.AllowInspectUltimateBind = config.ItemHudEnabled = false;
        menus.OpenSettingsMenu(Player);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Inspect Key") || o.Text.StartsWith("Item HUD"));
        Assert.NotEqual(DisableOption.None, Option("Skill Sounds: Disabled by Server").DisableOption);
        session.IsLoaded = false;
        var previous = session.EffectQuality;
        Click("Skill Effect Quality");
        Assert.Equal(previous, session.EffectQuality);
        Assert.Equal(0, saves.Count);
    }

    [Fact]
    public void Shop_RefreshPreservesItemIdentityIconAndPriceDuringWarmupAndBalanceChanges()
    {
        game.InWarmup = true;
        game.Balance = 10000;
        menus.OpenShopMenu(Player);
        var rune = Option("Rune of Wisdom ($10000)");
        Assert.Contains("Warmup", Page.Title);
        Assert.NotEqual(DisableOption.None, rune.DisableOption);
        Assert.Equal(registry.Items.Count, Page.ShopIcons.Count);
        foreach (var item in registry.Items)
        {
            var row = Option(item.Name + " (");
            Assert.Equal("shop_" + item.Key, Page.ShopIcons[row]);
            Assert.Equal(item.Description, Page.Details[row]);
        }
        game.InWarmup = false;
        Page.BeforeRender!();
        Assert.Equal(DisableOption.None, rune.DisableOption);
        game.Balance--;
        game.Now += .5f;
        Page.BeforeRender();
        Assert.Same(rune, Option("Rune of Wisdom"));
        Assert.NotEqual(DisableOption.None, rune.DisableOption);
        Assert.Equal("shop_rune_of_wisdom", Page.ShopIcons[rune]);
        Assert.Contains("$9999", Page.Title);
    }

    [Fact]
    public void Shop_PurchaseDeathAndRebuyChargeExactlyOncePerLife()
    {
        game.Balance = 5000;
        menus.OpenShopMenu(Player);
        Click("Belt of Vitality");
        Page.BeforeRender!();
        Assert.Equal(3200, game.Balance);
        Assert.Equal(1, session.GetItemCount("belt_of_vitality"));
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("Belt of Vitality"));
        shop.OnPlayerDeath(session);
        Assert.Equal(0, session.GetItemCount("belt_of_vitality"));
        menus.OpenShopMenu(Player);
        Click(">> Rebuy");
        Assert.Equal(1400, game.Balance);
        Assert.Equal(1, session.GetItemCount("belt_of_vitality"));
        Assert.Equal(2, game.Invocations("ExecuteItemActions").Count());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shop_RechecksWarmupOrFundsOnStaleClick(bool warmup)
    {
        game.Balance = 10000;
        menus.OpenShopMenu(Player);
        game.InWarmup = warmup;
        if (!warmup) game.Balance = 9999;
        Click("Rune of Wisdom");
        Assert.Equal(warmup ? 10000 : 9999, game.Balance);
        Assert.Empty(game.Invocations("ExecuteItemActions"));
    }

    [Fact]
    public void Shop_FilterAndAutoBuyRetainCategoryAndShowOnlyMatchingItems()
    {
        menus.OpenShopMenu(Player);
        var tabs = Page.ShopTabs!;
        Assert.True(tabs.Length > 1);
        for (int i = 1; i < tabs.Length; i++)
        {
            Page.SelectShopTab!(i);
            Page.BeforeRender!();
            Assert.Equal(i, Page.ShopTab);
            Assert.Equal(0, Page.Page);
            Assert.NotEqual(DisableOption.None, Page.Rebuy!.DisableOption);
            var expected = registry.Items.Where(it => ShopMenuSorter.Category(it) == tabs[i]).Select(it => it.Name).Order();
            Assert.Equal(expected, Page.ItemOptions.Select(o => o.Text.Split(" (")[0]).Order());
        }
        var auto = Page.AutoBuy!;
        bool before = session.ShopAutoBuyEnabled;
        auto.OnSelect!(Player, auto);
        Assert.NotEqual(before, session.ShopAutoBuyEnabled);
        Assert.Equal(tabs.Length - 1, Page.ShopTab);
        Page.SelectShopTab!(999);
        Assert.Equal(0, Page.ShopTab);
    }

    [Fact]
    public void RaceFavorites_ToggleWithoutSwitchingRaceAndKeepNavigation()
    {
        menus.OpenChangeRaceCategories(Player);
        var parent = Page;
        Click("Manage Favorites");
        Click("[ ] Human Alliance");
        Assert.Same(parent, Page.PrevMenu);
        var key = session.CurrentRaceKey;
        Assert.True(session.IsFavoriteRace(key));
        menus.OpenChangeRaceCategories(Player);
        Click("Favorites (1)");
        Assert.Single(Page.ItemOptions);
        Assert.StartsWith("Human Alliance", Page.ItemOptions[0].Text);
        menus.OpenChangeRaceCategories(Player);
        Click("Manage Favorites");
        Click("[*] Human Alliance");
        Assert.False(session.IsFavoriteRace(key));
        Assert.Equal(key, session.CurrentRaceKey);
        Assert.Equal(2, saves.Count);
    }

    [Fact]
    public void Skills_SpendAndRefundRestoresPoints()
    {
        session.CurrentProgress.Level = session.CurrentProgress.Unused = 3;
        menus.OpenSpendSkillsMenu(Player);
        Assert.NotEqual(DisableOption.None, Option("Teleport").DisableOption);
        Click("Invisibility");
        Assert.Equal(2, session.UnusedPoints);
        Assert.Contains("[1/", Option("Invisibility").Text);
        Click(">> Refund");
        Assert.Single(Page.ItemOptions);
        Click("Invisibility");
        Assert.Equal(3, session.UnusedPoints);
        Assert.Contains("[0/", Option("Invisibility").Text);
        Assert.Equal(2, saves.Count);
    }

    [Fact]
    public void Skills_ChangedRaceCannotReceivePointFromStaleMenu()
    {
        session.CurrentProgress.Unused = 2;
        menus.OpenSpendSkillsMenu(Player);
        var old = session.CurrentProgress;
        var other = registry.Races.First(r => r.Key != session.CurrentRaceKey);
        session.CurrentRaceKey = other.Key;
        session.CurrentProgress.Unused = 2;
        Click("Invisibility");
        Assert.Equal(2, old.Unused);
        Assert.Equal(2, session.UnusedPoints);
        Assert.Equal(0, saves.Count);
    }

    [Fact]
    public void SpendAll_ConservesPointsForEveryEnabledRace()
    {
        foreach (var race in registry.Races)
        {
            session.CurrentRaceKey = race.Key;
            int total = race.Skills.Sum(s => s.MaxLevel);
            session.CurrentProgress.Level = session.CurrentProgress.Unused = total;
            menus.OpenSpendSkillsMenu(Player);
            Click(">> Spend All");
            Assert.Equal(0, session.UnusedPoints);
            Assert.All(race.Skills, skill => Assert.Equal(skill.MaxLevel, session.GetSkillLevel(skill.Key)));
            Assert.Null(screen.Current);
        }
        Assert.Equal(registry.Races.Count, saves.Count);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 1)]
    [InlineData(10, 2)]
    [InlineData(33, 4)]
    public void Bank_OnlyShowsPresetsBelowBalance(int balance, int presets)
    {
        session.BankLevel = balance;
        menus.OpenLevelBankMenu(Player);
        Assert.Equal(presets, Page.ItemOptions.Count(o => o.Text.EndsWith("Level(s)")));
        if (balance == 0) Assert.NotEqual(DisableOption.None, Assert.Single(Page.ItemOptions).DisableOption);
        else Assert.Equal(DisableOption.None, Option("Withdraw All Needed").DisableOption);
    }

    [Fact]
    public void Admin_NonAdminAndBotCannotOpenTools()
    {
        menus.OpenMainMenu(Player);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.StartsWith("[Admin]"));
        screen.Current = null;
        menus.OpenAdminMenu(Player);
        Assert.Null(screen.Current);
        game.Bot = screen.Admin = true;
        menus.OpenMainMenu(Player);
        Assert.Null(screen.Current);
        Assert.False(menus.IsWcsAdmin(Player));
    }

    [Fact]
    public void Admin_NoRootToolsAndRecheckAccessOnReloadAndValidation()
    {
        screen.Admin = true;
        menus.OpenMainMenu(Player);
        Click("[Admin]");
        Assert.True(Page.Admin);
        Assert.DoesNotContain(Page.ItemOptions, o => o.Text.Contains("Backup") || o.Text.Contains("Update") || o.Text.Contains("Compare Default"));
        Option("All Online Players (2)");
        Click("Validate Configs");
        Click("Reload WCS");
        Assert.Equal(1, validations);
        Assert.Equal(1, reloads);
        screen.Admin = false;
        Click("Validate Configs");
        Click("Reload WCS");
        Assert.Equal(1, validations);
        Assert.Equal(1, reloads);
    }

    private IEnumerable<string> Messages => game.Invocations("PrintChat").Select(a => (string)a[1]!);

    [Fact]
    public void RaceInfo_AllEnabledRacesDescribeEachSkillWithoutUnlockingProgress()
    {
        menus.OpenMainMenu(Player);
        var before = session.AllRaces.Count;
        Click("Race Info");
        Assert.Equal(registry.Races.Count, Page.ItemOptions.Count);
        foreach (var race in registry.Races)
        {
            game.Calls.Clear();
            Click(race.Name + " (Req");
            Assert.Contains(race.Name, Messages.First());
            foreach (var skill in race.Skills)
                Assert.Contains(Messages, text => text.Contains(skill.Name) && text.Contains($"(Max {skill.MaxLevel})"));
        }
        Assert.Equal(before, session.AllRaces.Count);
        Assert.Equal(0, saves.Count);
    }

    [Fact]
    public void MyInfo_QueryNeverSwitchesOrCreatesAnUnplayedRace()
    {
        menus.PrintMyInfo(Player, null);
        Assert.Contains(Messages, text => text.Contains("Human Alliance"));
        var before = session.AllRaces.Count;
        var other = registry.Races.First(r => r.Key != session.CurrentRaceKey);
        menus.PrintMyInfo(Player, other.Key);
        Assert.Contains(Messages, text => text.Contains(other.Name));
        menus.PrintMyInfo(Player, "unknown_404");
        Assert.Contains("Unknown race", Messages.Last());
        Assert.NotEqual(other.Key, session.CurrentRaceKey);
        Assert.Equal(before, session.AllRaces.Count);
    }

    [Fact]
    public void PlayerInfo_ShowsSkillsAndRejectsSlotReuse()
    {
        menus.OpenMainMenu(Player);
        Click("Player Info");
        Click("Player1");
        Assert.Contains(Messages, text => text.Contains("Human Alliance"));
        Assert.Contains(Messages, text => text.Contains("Invisibility"));
        game.Replaced = true;
        Click("Player2");
        Assert.Contains("no longer connected", Messages.Last());
    }

    [Fact]
    public void Admin_StaleTargetCannotReceiveGrant()
    {
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Click("Player2");
        game.Replaced = true;
        Click("Give +100 XP");
        Assert.Contains(Messages, text => text.Contains("Target player disconnected"));
        Assert.StartsWith("WCS Admin", Page.Title);
        Assert.Equal(0, saves.Count);
    }

    [Fact]
    public void Admin_ChildMenuRechecksPermissionsBeforeSavingChanges()
    {
        screen.Admin = true;
        menus.OpenAdminMenu(Player);
        Click("Admin Settings");
        Assert.True(Page.Admin);
        var sounds = config.SkillSounds;
        screen.Admin = false;
        Click("Skill Sounds:");
        Assert.Equal(sounds, config.SkillSounds);
        Assert.Equal(0, saves.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Prestige_CancelOrRaceChangeLeavesProgressAlone(bool cancel)
    {
        menus.OpenPrestigeMenu(Player);
        Assert.NotEqual(DisableOption.None, Option("Requirement:").DisableOption);
        var race = registry.GetRace(session.CurrentRaceKey)!;
        var progress = session.CurrentProgress;
        progress.Unused = 0;
        progress.Level = race.Skills.Sum(sk => sk.MaxLevel);
        foreach (var skill in race.Skills) session.SetSkillLevel(skill.Key, skill.MaxLevel);
        menus.OpenMainMenu(Player);
        Click("Prestige Race [Ready]");
        if (cancel) Click("Cancel");
        else
        {
            session.CurrentRaceKey = registry.Races.First(r => r.Key != race.Key).Key;
            Click(">> Confirm Prestige");
            Assert.Contains("active race changed", Messages.Last());
        }
        Assert.Null(screen.Current);
        Assert.Equal(0, progress.Prestige);
        Assert.Equal(race.Skills.Sum(sk => sk.MaxLevel), progress.Level);
        Assert.Equal(0, saves.Count);
    }

    [Fact]
    public void Shop_InventoryCapStillAllowsInstantItems()
    {
        game.Balance = 16000;
        shop.MaxItems = 1;
        session.AddItemCount("belt_of_vitality");
        menus.OpenShopMenu(Player);
        Page.BeforeRender!();
        Assert.NotEqual(DisableOption.None, Option("Boots of Speed ([FULL])").DisableOption);
        Click("Tome of Experience");
        Page.BeforeRender();
        Assert.Equal(13000, game.Balance);
        Assert.NotEqual(DisableOption.None, Option("Tome of Experience ([LIMIT])").DisableOption);
        Assert.Equal(1, session.EquippedCount);
    }
    [Fact]
    public void HudDesignConfigReadsDefaultAndOverrides()
    {
        static string Read(string json) => System.Text.Json.JsonSerializer.Deserialize<WcsConfig>(json)!.DefaultHudDesign;
        Assert.Equal("Arcane", Read("{}"));
        Assert.Equal("Arcane", Read("{\"default_hud_design\":\"unknown\"}"));
        Assert.Equal("ArcaneNoSkills|Beside|Below|Armor", WCS2.Hud.HudPreference.Parse("VeilNoSkills|Beside|Below|Armor").Save());
        foreach (var name in new[] { "Classic", "Arcane", "Eclipse", "Totem" })
            Assert.Equal(name, Read("{\"default_hud_design\":\"" + name.ToLowerInvariant() + "\"}"));
    }

    [Fact]
    public void CompactHudSettingsRoundTrip()
    {
        Assert.True(menus.InstallMenus(MenuCatalog.Load(MenuDir())));
        menus.ExtendedHud = () => true;
        session.SkillHudPosition = 2;
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        Assert.Equal("Arcane", Page.Details[Option("HUD Design")]);
        Assert.Null(session.ToDbRecords().Player.HudPreference);
        Click("Skillbar");
        Assert.True(session.HudPreference.HideSkills);
        Assert.Null(session.HudPreference.Style);
        config.DefaultHudDesign = " eclipse ";
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        Assert.Equal("Eclipse", Page.Details[Option("HUD Design")]);
        foreach (var next in new[]{"Totem","Classic","Arcane","Eclipse"})
        {
            Click("HUD Design");
            Assert.Equal(next, Page.Details[Option("HUD Design")]);
            Assert.Equal(next, session.HudPreference.Style.ToString());
            Assert.True(session.HudPreference.HideSkills);
        }
        config.DefaultHudDesign = "bad";
        Assert.Equal("Arcane",config.DefaultHudDesign);
        menus.OpenSettingsMenu(Player);
        Click("HUD");
        Assert.Equal("Eclipse", Page.Details[Option("HUD Design")]);
        Assert.Equal(2,session.SkillHudPosition);
    }
}
