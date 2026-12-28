using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Interface;
using WCS2.Core;

namespace WCS2.Menus;

public sealed partial class WcsMenuService
{
    internal MenuCatalog Catalog { get; private set; } = new();
    private readonly Dictionary<int, BaseMenu> _configured = new();
    internal Action<CCSPlayerController>? ClosePanel;
    internal Action? ResetPanels;

    private readonly Dictionary<int, (PlayerSession Session, int Rank)> _ranks = new();
    internal int LastErrors { get; private set; }

    internal void CloseConfigured(CCSPlayerController player)
    {
        if (_configured.Remove(World.Slot(player), out var menu) && menu is not PanoramaList && Runtime.Active(player, menu))
            Runtime.Close(player);
    }

    internal void ForgetMenu(int slot)
    {
        _configured.Remove(slot);
        _ranks.Remove(slot);
    }

    internal void ResetMenus()
    {
        _configured.Clear();
        _ranks.Clear();
    }

    internal bool OpenHome(CCSPlayerController player)
        => Catalog.Settings.UiVersion == 2 && (Dashboard(player) || OpenConfigured(player, Catalog.Settings.Main));

    internal bool InstallMenus(MenuCatalog next)
    {
        LastErrors = next.Issues.Count(x => x.Severity == ConfigValidationSeverity.Error);
        if (!next.Valid) return false;
        foreach (var (slot, menu) in _configured.ToArray())
            if (menu is not PanoramaList && World.Find(slot) is { } p && Runtime.Active(p, menu))
                Runtime.Close(p);
        _configured.Clear();
        ResetPanels?.Invoke();
        Catalog = next;
        return true;
    }

    internal bool OpenConfigured(CCSPlayerController player, string? id, IMenu? parent = null, bool classic = false)
    {
        if (id == null || !Catalog.Pages.TryGetValue(id, out var page) ||
            !World.EntityValid(player) || World.IsBot(player) ||
            _progression.GetTypedSession(player) is not { IsLoaded: true } session) return false;
        var catalog = Catalog;
        int slot = World.Slot(player);
        var ui = catalog.Settings;
        var race = _registry.GetRace(session.CurrentRaceKey);
        int points = race == null ? 0 : session.CurrentProgress.SpendablePoints(race);
        string lang = ui.Translations.Count == 0 ? ui.Language : Runtime.Language(player);
        string Format(string? key, string fallback, int limit = 80)
        {
            var text = key == null ? fallback : ui.Translations.GetValueOrDefault(lang)?.GetValueOrDefault(key)
                ?? ui.Translations.GetValueOrDefault(ui.Language)?.GetValueOrDefault(key) ?? fallback;
            return MenuCatalog.Expand(text, name => name switch
            {
                "player.name" => World.Name(player),
                "player.rank" => _ranks.TryGetValue(slot, out var r) && r.Session == session ? $"#{r.Rank}" : "-",
                "player.total" => session.TotalLevel.ToString(),
                "race.level" => session.RaceLevel.ToString(),
                "race.xp" => session.RaceXp.ToString(),
                "race.points" => points.ToString(),
                "server.name" => Runtime.ServerName,
                _ => "-"
            }, limit);
        }

        var menu = CreateMenu(player, Format(page.TitleKey, page.Title), parent, classic);
        var panel = menu as PanoramaList;
        if (panel != null) panel.Definition = page;
        float last = float.NegativeInfinity;
        foreach (var entry in page.Entries)
        {
            bool admin = entry.AdminOnly || entry.Action == "admin";
            if (!entry.Visible || (admin && !IsWcsAdmin(player)) || (entry.Action == "back" && parent == null))
                continue;
            int index = menu.ItemOptions.Count;
            var option = menu.AddItem(Format(entry.LabelKey, entry.Label), (p, clicked) =>
            {
                if (!ReferenceEquals(Catalog, catalog) || !World.EntityValid(p) || !World.Connected(p) || World.IsBot(p) ||
                    World.Slot(p) != slot || World.SteamId(p) != session.SteamId ||
                    !ReferenceEquals(_progression.GetTypedSession(p), session) || !session.IsLoaded ||
                    (panel == null ? !Runtime.Active(p, menu) : !ReferenceEquals(_configured.GetValueOrDefault(slot), menu)) ||
                    !ReferenceEquals(menu.ItemOptions[index], clicked) ||
                    (panel != null && panel.Page != index / PanoramaList.Rows) ||
                    clicked.DisableOption != DisableOption.None || entry.Disabled ||
                    (admin && !IsWcsAdmin(p)) || World.Time - last < .2f) return;
                last = World.Time;
                switch (entry.Action)
                {
                    case "open_menu": OpenConfigured(p, entry.Target, menu); break;
                    case "back":
                        if (parent is BaseMenu previous)
                        {
                            _configured[slot] = previous;
                            previous.Display(p, 30);
                        }
                        break;
                    case "show_rank": ShowMyRank(p, menu); break;
                    case "show_session": SessionView(p, menu); break;
                    case "show_top": ShowTopPlayers(p, menu); break;
                    case "original_main": OpenCommands(p, menu); break;
                    case "players": OpenPlayerInfoMenu(p, menu, includePages: false); break;
                    case "shop": OpenShopMenu(p, menu); break;
                    case "settings": OpenSettingsMenu(p, menu); break;
                    case "skills": OpenSkills(p, menu); break;
                    case "my_skills": PrintMySkills(p); break;
                    case "change_race": OpenChangeRaceCategories(p, menu); break;
                    case "race_info": OpenRaceInfoCategories(p, menu); break;
                    case "prestige": OpenPrestigeMenu(p, menu); break;
                    case "level_bank": OpenLevelBankMenu(p, menu); break;
                    case "help": PrintHelp(p); break;
                    case "weekly": OpenWeekly(p, menu); break;
                    case "admin": OpenAdminMenu(p, menu); break;
                    case "close": ClosePanel?.Invoke(p); Runtime.Close(p); break;
                }
            }, entry.Disabled ? DisableOption.DisableShowNumber : DisableOption.None);
            SetOptionDescription(menu, option, Format(entry.DetailKey, entry.Detail, 160));
            if (panel != null && ui.UiVersion == 2)
            {
                (panel.Buttons ??= new()).Add(entry);
                if (entry.Icon is { } icon)
                    panel.ShopIcons[option] = "ui_icon_" + (MenuIcons.Keys.Contains(icon) ? icon : "info");
            }
        }
        if (menu.ItemOptions.Count == 0) return false;
        _configured[slot] = menu;
        menu.Display(player, 30);
        return true;
    }

    internal void ResumeConfigured(int slot, PanoramaList list)
    {
        if (list.Definition != null) _configured[slot] = list;
    }
}
