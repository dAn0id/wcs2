namespace WCS2.Core;

internal static class PrestigeDisplay
{
    // CS2 wraps the clan tag in brackets. Native chat needs its own pair.
    internal static string ScoreboardTag(int total) => total > 0 ? $"\u2605{total}" : "";

    internal static string Name(string name, int total)
    {
        if (total <= 0 || string.IsNullOrWhiteSpace(name)) return name;
        string prefix = $"[{ScoreboardTag(total)}] ";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name : prefix + name;
    }

    internal static bool IsPlayerChat(string? key) =>
        key != null && key.TrimStart('#').StartsWith("Cstrike_Chat_", StringComparison.OrdinalIgnoreCase);
}
