using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Menu;

namespace WCS2.Menus;

// Old values identify the preferred legacy renderer. Only an explicit opt-out disables Panorama.
internal static class MenuPreference
{
    internal static bool UsesPanorama(string? value, bool settings = false) =>
        settings || value?.StartsWith("classic:", StringComparison.OrdinalIgnoreCase) != true;

    internal static string Legacy(string? value) => value?.Split(':').Last().Trim().ToLowerInvariant() switch
    {
        "html" or "centerhtml" => "html",
        "chat" => "chat",
        "console" => "console",
        _ => "wasd"
    };

    internal static string Toggle(string? value) =>
        (UsesPanorama(value) ? "classic:" : "panorama:") + Legacy(value);

    internal static string Cycle(string? value) =>
        (UsesPanorama(value) ? "panorama:" : "classic:") + (Legacy(value) switch
        {
            "wasd" => "html", "html" => "chat", "chat" => "console", _ => "wasd"
        });
}

// Retain the same ItemOptions, delegates and previous-menu chain as the classic menus.
internal sealed class PanoramaList(string title, BasePlugin plugin,
    Action<CCSPlayerController, PanoramaList> show) : ChatMenu(title, plugin)
{
    internal Dictionary<ItemOption, string> Details { get; } = new();
    internal readonly Dictionary<string, string> Sent = new();
    internal int Page;
    internal bool Admin;
    internal const int Rows = 6;
    public override void Display(CCSPlayerController player, int time) => show(player, this);
    public override void DisplayAt(CCSPlayerController player, int firstItem, int time)
    {
        Page = Math.Max(0, firstItem / Rows);
        show(player, this);
    }
}
