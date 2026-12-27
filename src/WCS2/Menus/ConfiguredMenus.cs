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

    internal bool InstallMenus(MenuCatalog next)
    {
        if (!next.Valid) return false;
        foreach (var (slot, menu) in _configured)
            if (menu is not PanoramaList && World.Find(slot) is { } p && Runtime.Active(p, menu))
                Runtime.Close(p);
        _configured.Clear();
        ResetPanels?.Invoke();
        Catalog = next;
        return true;
    }

    internal bool OpenConfigured(CCSPlayerController player, string? id, IMenu? parent = null)
    {
        if (id == null || !Catalog.Pages.TryGetValue(id, out var page) ||
            !World.EntityValid(player) || World.IsBot(player) ||
            _progression.GetTypedSession(player) is not { IsLoaded: true } session) return false;
        var catalog = Catalog;
        int slot = World.Slot(player);
        var menu = CreateMenu(player, page.Title, parent);
        var panel = menu as PanoramaList;
        if (panel != null) panel.Definition = page;
        float last = float.NegativeInfinity;
        foreach (var entry in page.Entries)
        {
            bool admin = entry.AdminOnly || entry.Action == "admin";
            if (!entry.Visible || (admin && !IsWcsAdmin(player)) || (entry.Action == "back" && parent == null))
                continue;
            int index = menu.ItemOptions.Count;
            var option = menu.AddItem(entry.Label, (p, clicked) =>
            {
                if (!ReferenceEquals(Catalog, catalog) || !World.EntityValid(p) || World.IsBot(p) ||
                    World.Slot(p) != slot || World.SteamId(p) != session.SteamId ||
                    !ReferenceEquals(_progression.GetTypedSession(p), session) || !session.IsLoaded ||
                    !ReferenceEquals(_configured.GetValueOrDefault(slot), menu) ||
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
                    case "show_rank": ShowMyRank(p); break;
                    case "show_session": _progression.ShowMapSessionStats(p); break;
                    case "show_top": ShowTopPlayers(p); break;
                    case "players": OpenPlayerInfoMenu(p, menu); break;
                    case "shop": OpenShopMenu(p, menu); break;
                    case "settings": OpenSettingsMenu(p, menu); break;
                    case "skills": OpenSpendSkillsMenu(p, menu); break;
                    case "my_skills": PrintMySkills(p); break;
                    case "change_race": OpenChangeRaceCategories(p, menu); break;
                    case "race_info": OpenRaceInfoCategories(p, menu); break;
                    case "prestige": OpenPrestigeMenu(p, menu); break;
                    case "level_bank": OpenLevelBankMenu(p, menu); break;
                    case "help": PrintHelp(p); break;
                    case "admin": OpenAdminMenu(p, menu); break;
                    case "close": ClosePanel?.Invoke(p); Runtime.Close(p); break;
                }
            }, entry.Disabled ? DisableOption.DisableShowNumber : DisableOption.None);
            SetOptionDescription(menu, option, entry.Detail);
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
