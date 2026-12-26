using System.Globalization;

namespace WCS2.Core;

public static class AdminSetPrestigeCommand
{
    public static bool CanRun(bool console, bool admin) => console || admin;

    public static bool TryParse(IReadOnlyList<string> args, int max,
        out string query, out int value, out string error)
    {
        query = string.Join(" ", args.SkipLast(1)).Trim().Trim('"', '\'').Trim();
        value = 0;
        if (query.Length == 0 || !int.TryParse(args[^1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value))
        {
            error = "Usage: wcs_prestige_set <name|steamid64> <prestige>";
            return false;
        }
        value = Math.Clamp(value, 0, max > 0 ? max : 100);
        error = string.Empty;
        return true;
    }
}
