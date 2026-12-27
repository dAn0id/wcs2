using System.Net;
using System.Reflection;
using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Interface;
using CS2MenuManager.API.Menu;
using Microsoft.Extensions.Logging;

namespace WCS2.Menus;

/// <summary>
/// WasdMenu subclass that renders a compact description (and optional next-level preview)
/// for ONLY the currently highlighted option right above the keybind footer bar.
/// </summary>
public class WcsDescriptionWasdMenu(string title, BasePlugin plugin) : WasdMenu(title, plugin)
{
    // CS2MenuManager enforces config.toml's select key when ForceConfigSettings=true unless its private backing field is updated directly
    private static readonly FieldInfo? SelectKeyBackingField =
        typeof(BaseMenu).GetField("_wasdMenuSelectKey", BindingFlags.Instance | BindingFlags.NonPublic);
    private static int _loggedMissingSelectKeyField;

    internal Dictionary<ItemOption, (string? Description, string? Detail)> Details { get; } = new();

    /// <summary>
    /// Applies a per-player confirm key ("F" or "E") even if CS2MenuManager's config.toml has ForceConfigSettings = true.
    /// </summary>
    public void SetPlayerSelectKey(string? key)
    {
        string normalized = string.Equals(key, "E", StringComparison.OrdinalIgnoreCase) ? "E" : "F";
        if (SelectKeyBackingField != null)
        {
            // The backing field is the stored value; setting it directly also
            // avoids the property setter's ConfigManager (native game dir) read.
            SelectKeyBackingField.SetValue(this, normalized);
        }
        else
        {
            WasdMenu_SelectKey = normalized;
            if (Interlocked.Exchange(ref _loggedMissingSelectKeyField, 1) == 0)
            {
                Plugin.Logger.LogWarning(
                    "[WCS2] WcsDescriptionWasdMenu: CS2MenuManager field 'BaseMenu._wasdMenuSelectKey' was not found via reflection; per-player select key override may be ignored when ForceConfigSettings=true.");
            }
        }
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

// Custom WasdMenuInstance that splices the highlighted option's description and preview HTML above the footer bar.
internal sealed class WcsDescriptionWasdMenuInstance(CCSPlayerController player, IMenu menu) : WasdMenuInstance(player, menu)
{
    private const int MaxLineLength = 72;

    // CS2MenuManager does not expose the highlighted option index publicly; reflect once and fall back to CurrentOffset if renamed upstream
    private static readonly FieldInfo? ChoiceIndexField =
        typeof(BaseMenuInstance).GetField("CurrentChoiceIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
    private static int _loggedMissingChoiceIndexField;

    internal static bool TryGetChoiceIndex(WasdMenuInstance instance, out int choiceIndex)
    {
        if (ChoiceIndexField != null && ChoiceIndexField.GetValue(instance) is int idx)
        {
            choiceIndex = idx;
            return true;
        }

        if (ChoiceIndexField == null && Interlocked.Exchange(ref _loggedMissingChoiceIndexField, 1) == 0)
        {
            if (instance.Menu is BaseMenu baseMenu)
            {
                baseMenu.Plugin.Logger.LogWarning(
                    "[WCS2] WcsDescriptionWasdMenuInstance: CS2MenuManager field 'BaseMenuInstance.CurrentChoiceIndex' was not found via reflection; WASD menu descriptions and cursor positioning will fall back to CurrentOffset.");
            }
        }

        choiceIndex = instance.CurrentOffset;
        return false;
    }

    // Clamp line width and HTML-encode text so dynamic skill/item descriptions stay compact and safe in center-HTML HUDs
    private static string TruncateAndEncode(string text)
    {
        string compact = text.Length > MaxLineLength
            ? string.Concat(text.AsSpan(0, MaxLineLength - 3).TrimEnd(), "...")
            : text;
        return WebUtility.HtmlEncode(compact);
    }

    public override void Display()
    {
        // Let WasdMenuInstance build DisplayString first, then splice extra lines for the active cursor row
        base.Display();

        int choiceIdx = TryGetChoiceIndex(this, out int idx) ? idx : CurrentOffset;
        if (SpliceDescription(DisplayString, Menu as WcsDescriptionWasdMenu, choiceIdx) is { } spliced)
            DisplayString = spliced;
    }

    // Returns the display string with the highlighted option's description
    // spliced in, or null when there is nothing to add: not a description
    // menu, no details stored, cursor out of range, or the highlighted
    // option has no description.
    internal static string? SpliceDescription(string displayString,
        WcsDescriptionWasdMenu? menu, int choiceIdx)
    {
        if (menu == null || menu.Details.Count == 0)
            return null;
        if (choiceIdx < 0 || choiceIdx >= menu.ItemOptions.Count)
            return null;
        var selected = menu.ItemOptions[choiceIdx];
        if (!menu.Details.TryGetValue(selected, out var info))
            return null;
        return InsertDescription(displayString, info.Description, info.Detail);
    }

    // Splices the highlighted option's description/preview above the footer
    // line (after the final <br>), HTML-encoded and width-clamped.
    internal static string InsertDescription(string displayString, string? description, string? detail)
    {
        string extraBlock = string.Empty;
        if (!string.IsNullOrWhiteSpace(description))
            extraBlock += $"<font class='fontSize-s' color='#b8d8f8'>{TruncateAndEncode(description)}</font><br>\n";
        if (!string.IsNullOrWhiteSpace(detail))
            extraBlock += $"<font class='fontSize-s' color='#88ff88'>{TruncateAndEncode(detail)}</font><br>\n";

        if (extraBlock.Length == 0)
            return displayString;

        int lastBr = displayString.LastIndexOf("<br>", StringComparison.Ordinal);
        if (lastBr < 0)
            return displayString + extraBlock;
        int insertPos = lastBr + 4;
        while (insertPos < displayString.Length && (displayString[insertPos] == '\r' || displayString[insertPos] == '\n'))
            insertPos++;
        return displayString.Insert(insertPos, extraBlock);
    }
}
