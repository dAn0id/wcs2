using System.Text;

namespace WCS2.Core;

internal static class PrestigeDisplay
{
    private static string Badge(int total) => total > 0 ? $"[\u2605{total}]" : "";

    internal static string Name(string name, int total)
    {
        if (total <= 0 || string.IsNullOrWhiteSpace(name)) return name;
        string prefix = Badge(total) + " ";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name : prefix + name;
    }

    internal static bool IsPlayerChat(string? key) =>
        key != null && key.TrimStart('#').StartsWith("Cstrike_Chat_", StringComparison.OrdinalIgnoreCase);

    internal static string Scoreboard(string race, int total)
    {
        // Keep the entire badge adjacent to the name within the clan tag's UTF-8 budget.
        string badge = Badge(total);
        string suffix = total > 0 ? " " + badge : "";
        int bytes = Encoding.UTF8.GetByteCount(suffix);
        int length = 0;
        foreach (var rune in race.EnumerateRunes())
        {
            if (length + rune.Utf16SequenceLength + suffix.Length > 12 ||
                bytes + rune.Utf8SequenceLength > 15) break;
            bytes += rune.Utf8SequenceLength;
            length += rune.Utf16SequenceLength;
        }
        return (race[..length].TrimEnd() + suffix).TrimStart();
    }
}
