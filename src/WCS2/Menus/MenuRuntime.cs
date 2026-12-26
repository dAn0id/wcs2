using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Menu;
using WCS2.Services;

namespace WCS2.Menus;

// CS2MenuManager reads the native game directory even when constructing an empty menu.
internal class MenuRuntime
{
    internal virtual bool HasPermission(CCSPlayerController player, string permission)
        => AdminManager.PlayerHasPermissions(player, permission);
    internal virtual bool IsRoot(UpdateService updater, CCSPlayerController player) => updater.IsRootAdmin(player);
    internal virtual void Close(CCSPlayerController player) => MenuManager.CloseActiveMenu(player);
    internal virtual WasdMenuInstance? ActiveWasd(CCSPlayerController player)
        => MenuManager.GetActiveMenu(player) as WasdMenuInstance;

    internal virtual BaseMenu Create(string title, BasePlugin plugin, string? style, string? selectKey,
        Action<CCSPlayerController, PanoramaList>? show)
    {
        if (show != null) return new PanoramaList(title, plugin, show);
        string pref = MenuPreference.Legacy(style);

        BaseMenu menu;
        switch (pref)
        {
            case "chat":
                menu = new ChatMenu(title, plugin);
                break;
            case "html":
            case "centerhtml":
                menu = new CenterHtmlMenu(title, plugin);
                break;
            case "console":
                menu = new ConsoleMenu(title, plugin);
                break;
            default:
            {
                var wasd = new WcsDescriptionWasdMenu(title, plugin);
                // Per-player confirm key ("F" default to avoid opening the CS2 buy menu in spawn buyzones, or "E")
                wasd.SetPlayerSelectKey(selectKey);
                menu = wasd;
                break;
            }
        }
        menu.ExitButton = true;
        return menu;
    }
}
