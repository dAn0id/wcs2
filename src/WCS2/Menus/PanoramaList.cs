using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Menu;

namespace WCS2.Menus;

// Previously saved prefixes no longer select the renderer.
internal static class MenuPreference
{
    internal static string Legacy(string? value) => value?.Split(':').Last().Trim().ToLowerInvariant() switch
    {
        "html" or "centerhtml" => "html",
        "chat" => "chat",
        "console" => "console",
        _ => "wasd"
    };

    internal static string Label(string value) => value.ToLowerInvariant() switch
    {
        "wasd" => "WASD", "html" => "HTML", "console" => "Console",
        "chat" => "Chat", "infobox" => "Infobox", "off" => "Off", _ => value
    };

    internal static string Cycle(string? value) => (Legacy(value) switch
        {
            "wasd" => "html", "html" => "chat", "chat" => "console", _ => "wasd"
        });
}

// Retain the same ItemOptions, delegates and previous-menu chain as the classic menus.
internal sealed class PanoramaList(string title, BasePlugin plugin,
    Action<CCSPlayerController, PanoramaList> show) : ChatMenu(title, plugin)
{
    internal Dictionary<ItemOption, string> Details { get; } = new();
    internal Dictionary<ItemOption, string> ShopIcons { get; } = new();
    internal readonly Dictionary<string, string> Sent = new();
    internal Action? BeforeRender;
    internal int Page;
    internal bool Admin;
    internal bool Settings;
    internal MenuPage? Definition;
    internal List<MenuButton>? Buttons;
    internal string[]? ShopTabs;
    internal ItemOption? AutoBuy, Rebuy;
    internal int ShopTab;
    internal int ShopPage;
    internal Action<int>? SelectShopTab;
    internal const int TabsPerPage = 8;
    internal const int Rows = 6;
    public override void Display(CCSPlayerController player, int time) => show(player, this);
    public override void DisplayAt(CCSPlayerController player, int firstItem, int time)
    {
        Page = Math.Max(0, firstItem / Rows);
        show(player, this);
    }
}
