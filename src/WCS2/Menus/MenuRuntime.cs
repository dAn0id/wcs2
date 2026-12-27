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
    internal virtual string Language(CCSPlayerController player)
        => CounterStrikeSharp.API.Core.Translations.PlayerLanguageExtensions.GetLanguage(player).TwoLetterISOLanguageName;
    internal virtual string ServerName => CounterStrikeSharp.API.Modules.Cvars.ConVar<string>.Find("hostname")?.Value ?? "CS2";
    internal virtual bool HasPermission(CCSPlayerController player, string permission)
        => AdminManager.PlayerHasPermissions(player, permission);
    internal virtual bool IsRoot(UpdateService updater, CCSPlayerController player) => updater.IsRootAdmin(player);
    internal virtual bool Active(CCSPlayerController player, BaseMenu menu)
        => ReferenceEquals(MenuManager.GetActiveMenu(player)?.Menu, menu);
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

    internal enum MenuKind { Panorama, Chat, Html, Console, Wasd }

    // A Panorama show callback wins over the stored classic style; unknown
    // styles fall back to WASD via MenuPreference.Legacy.
    internal static MenuKind KindFor(string? style, bool hasShow)
    {
        if (hasShow) return MenuKind.Panorama;
        return MenuPreference.Legacy(style) switch
        {
            "chat" => MenuKind.Chat,
            "html" => MenuKind.Html,
            "console" => MenuKind.Console,
            _ => MenuKind.Wasd
        };
    }

    internal virtual BaseMenu Create(string title, BasePlugin plugin, string? style, string? selectKey,
        Action<CCSPlayerController, PanoramaList>? show)
    {
        var kind = KindFor(style, show != null);
        var menu = CreateMenu(kind, title, plugin, selectKey, show);
        // Panorama lists render their own close button; classic menus get
        // the manager's exit button.
        if (kind != MenuKind.Panorama) menu.ExitButton = true;
        return menu;
    }

    // Constructing any CS2MenuManager menu reads the native game directory,
    // so construction sits behind this seam; routing stays in Create.
    internal virtual BaseMenu CreateMenu(MenuKind kind, string title, BasePlugin plugin,
        string? selectKey, Action<CCSPlayerController, PanoramaList>? show)
    {
        switch (kind)
        {
            case MenuKind.Panorama: return new PanoramaList(title, plugin, show!);
            case MenuKind.Chat: return new ChatMenu(title, plugin);
            case MenuKind.Html: return new CenterHtmlMenu(title, plugin);
            case MenuKind.Console: return new ConsoleMenu(title, plugin);
            default:
            {
                var wasd = new WcsDescriptionWasdMenu(title, plugin);
                // Per-player confirm key ("F" default to avoid opening the CS2 buy menu in spawn buyzones, or "E")
                wasd.SetPlayerSelectKey(selectKey);
                return wasd;
            }
        }
    }
}
