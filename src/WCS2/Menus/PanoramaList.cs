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
    internal string? Layout, Context;
    internal bool HideFooter;
    internal bool IsHudSettings;
    internal Action? Reopen;
    internal int Capacity => CapacityFor(Layout);
    internal static int CapacityFor(string? layout) => layout switch
    {
        "hero_3" => 7,
        "admin_confirm" or "admin_workshop" => 3,
        "admin_backup" => 4,
        "admin_updates" => 5,
        _ => Rows
    };
    private Dictionary<ItemOption, CardStyle>? _cards;
    internal Dictionary<ItemOption, CardStyle> Cards => _cards ??= new();
    internal StatsView? Stats;
    internal int Page;
    internal bool Admin;
    internal bool RootOnly;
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
        Page = Math.Max(0, firstItem / Capacity);
        show(player, this);
    }
}
