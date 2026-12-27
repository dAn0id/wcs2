using CounterStrikeSharp.API;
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
    internal virtual void ScrollWasdDown(WasdMenuInstance wasd) => wasd.ScrollDown();
    internal virtual void ScrollWasdUp(WasdMenuInstance wasd) => wasd.ScrollUp();
    // Native server calls behind the same seam so menu flows stay testable
    // with token players; each default is the exact call it replaced.
    internal virtual void PrintAll(string message) => Server.PrintToChatAll(message);
    internal virtual void NextFrame(Action action) => Server.NextFrame(action);
    internal virtual void NextWorldUpdate(Action action) => Server.NextWorldUpdate(action);
    internal virtual void PrintConsole(CCSPlayerController player, string message) => player.PrintToConsole(message);
    internal virtual string MapName => Server.MapName;
    internal virtual string WorkshopCheck(string moduleDirectory, bool fix) => WorkshopDownloads.Check(moduleDirectory, fix);
    internal virtual string WorkshopReload(string map) => WorkshopDownloads.Reload(map);
    internal virtual void TriggerUpdateCheck(UpdateService updater, CCSPlayerController player)
        => updater.TriggerManualCheck(player);
    internal virtual void TriggerInstallUpdate(UpdateService updater, CCSPlayerController player)
        => updater.TriggerInstallUpdate(player);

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
