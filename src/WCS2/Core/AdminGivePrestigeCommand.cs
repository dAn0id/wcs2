using System.Globalization;

namespace WCS2.Core;

public static class AdminGivePrestigeCommand
{
    public static bool CanRun(bool console, bool admin) => console || admin;

    public static bool TryParse(IReadOnlyList<string> args,
        out string query, out int value, out string error)
    {
        query = string.Join(" ", args.SkipLast(1)).Trim().Trim('"', '\'').Trim();
        value = 0;
        if (query.Length == 0 || !int.TryParse(args[^1], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out value) || value == 0)
        {
            error = "Usage: wcs_give_prestige <name|steamid64> <nonzero signed amount>";
            return false;
        }
        error = string.Empty;
        return true;
    }
}
