using System.Globalization;

namespace WCS2.Core;

/// <summary>
/// Pure parsing for the <c>wcs_set_bank</c> console command (WCS-97), kept free of
/// engine types for unit tests. Syntax:
/// <c>wcs_set_bank &lt;name|steamid64&gt; &lt;levels&gt;</c> — the level count is the
/// last argument, everything before it is the target query, so player names
/// containing spaces work unquoted (same shape as <see cref="AdminSetLevelCommand"/>).
/// Unlike <c>wcs_give_bank</c> (additive, per-grant cap
/// <see cref="AdminGrantCommand.MaxBankAmount"/>) this sets the balance exactly,
/// including reductions to 0, so its bound is the balance bound 0..10000.
/// </summary>
public static class AdminSetBankCommand
{
    /// <summary>Maximum exact bank balance an admin may set (typo guard).</summary>
    public const int MaxBankLevel = 10_000;

    public static bool TryParse(
        IReadOnlyList<string> args, out string query, out int levels, out string error)
    {
        query = string.Empty;
        levels = 0;
        error = string.Empty;

        if (args.Count < 2)
        {
            error = "Usage: wcs_set_bank <name|steamid64> <levels>";
            return false;
        }

        string rawLevels = (args[^1] ?? string.Empty).Trim();
        if (!int.TryParse(rawLevels, NumberStyles.None, CultureInfo.InvariantCulture, out levels)
            || levels < 0 || levels > MaxBankLevel)
        {
            error = $"Invalid levels '{rawLevels}': expected an integer between 0 and {MaxBankLevel}. " +
                    "Usage: wcs_set_bank <name|steamid64> <levels>";
            levels = 0;
            return false;
        }

        query = string.Join(" ", args.Take(args.Count - 1)).Trim().Trim('"', '\'');
        if (query.Length == 0)
        {
            error = "Usage: wcs_set_bank <name|steamid64> <levels>";
            levels = 0;
            return false;
        }

        return true;
    }
}
