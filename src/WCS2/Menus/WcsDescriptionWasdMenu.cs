using System.Net;
using System.Reflection;
using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Interface;
using CS2MenuManager.API.Menu;

namespace WCS2.Menus;

/// <summary>
/// WasdMenu subclass that renders a compact description (and optional next-level preview)
/// for ONLY the currently highlighted option right above the keybind footer bar.
/// </summary>
public sealed class WcsDescriptionWasdMenu(string title, BasePlugin plugin) : WasdMenu(title, plugin)
{
    private static readonly FieldInfo? SelectKeyBackingField =
        typeof(BaseMenu).GetField("_wasdMenuSelectKey", BindingFlags.Instance | BindingFlags.NonPublic);

    internal Dictionary<ItemOption, (string? Description, string? Detail)> Details { get; } = new();

    /// <summary>
    /// Applies a per-player confirm key ("F" or "E") even if CS2MenuManager's config.toml has ForceConfigSettings = true.
    /// </summary>
    public void SetPlayerSelectKey(string? key)
    {
        string normalized = string.Equals(key, "E", StringComparison.OrdinalIgnoreCase) ? "E" : "F";
        WasdMenu_SelectKey = normalized;
        SelectKeyBackingField?.SetValue(this, normalized);
    }

    public void SetDescription(ItemOption option, string? description, string? detail = null)
    {
        string? cleanDesc = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        string? cleanDetail = string.IsNullOrWhiteSpace(detail) ? null : detail.Trim();
        if (cleanDesc == null && cleanDetail == null)
        {
            Details.Remove(option);
            return;
        }
        Details[option] = (cleanDesc, cleanDetail);
    }

    public override void Display(CCSPlayerController player, int time)
    {
        MenuTime = time;
        MenuManager.OpenMenu(player, this, null, (p, m) => new WcsDescriptionWasdMenuInstance(p, m));
    }

    public override void DisplayAt(CCSPlayerController player, int firstItem, int time)
    {
        MenuTime = time;
        MenuManager.OpenMenu(player, this, firstItem, (p, m) => new WcsDescriptionWasdMenuInstance(p, m));
    }
}

internal sealed class WcsDescriptionWasdMenuInstance(CCSPlayerController player, IMenu menu) : WasdMenuInstance(player, menu)
{
    private const int MaxLineLength = 72;

    private static readonly FieldInfo? ChoiceIndexField =
        typeof(BaseMenuInstance).GetField("CurrentChoiceIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private static string TruncateAndEncode(string text)
    {
        string compact = text.Length > MaxLineLength
            ? string.Concat(text.AsSpan(0, MaxLineLength - 3).TrimEnd(), "...")
            : text;
        return WebUtility.HtmlEncode(compact);
    }

    public override void Display()
    {
        base.Display();

        if (Menu is not WcsDescriptionWasdMenu descMenu || descMenu.Details.Count == 0)
            return;

        int choiceIdx = ChoiceIndexField?.GetValue(this) is int idx ? idx : CurrentOffset;
        if (choiceIdx < 0 || choiceIdx >= Menu.ItemOptions.Count)
            return;

        var selected = Menu.ItemOptions[choiceIdx];
        if (!descMenu.Details.TryGetValue(selected, out var info))
            return;

        string extraBlock = string.Empty;
        if (!string.IsNullOrWhiteSpace(info.Description))
            extraBlock += $"<font class='fontSize-s' color='#b8d8f8'>{TruncateAndEncode(info.Description)}</font><br>\n";
        if (!string.IsNullOrWhiteSpace(info.Detail))
            extraBlock += $"<font class='fontSize-s' color='#88ff88'>{TruncateAndEncode(info.Detail)}</font><br>\n";

        if (extraBlock.Length == 0)
            return;

        int lastBr = DisplayString.LastIndexOf("<br>", StringComparison.Ordinal);
        if (lastBr >= 0)
        {
            int insertPos = lastBr + 4;
            while (insertPos < DisplayString.Length && (DisplayString[insertPos] == '\r' || DisplayString[insertPos] == '\n'))
                insertPos++;
            DisplayString = DisplayString.Insert(insertPos, extraBlock);
        }
        else
        {
            DisplayString += extraBlock;
        }
    }
}
