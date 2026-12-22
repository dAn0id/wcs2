namespace WCS2.Core;

internal static class PrestigeDisplay
{
    internal static string Badge(int total) => total > 0 ? $"[\u2605{total}]" : "";

    internal static string Name(string name, int total)
    {
        if (total <= 0 || string.IsNullOrWhiteSpace(name)) return name;
        string prefix = Badge(total) + " ";
        return name.StartsWith(prefix, StringComparison.Ordinal) ? name : prefix + name;
    }

    internal static bool IsPlayerChat(string? key) =>
        key != null && key.TrimStart('#').StartsWith("Cstrike_Chat_", StringComparison.OrdinalIgnoreCase);
}
