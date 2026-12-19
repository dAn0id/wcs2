using System.Globalization;

namespace WCS2.Core;

/// <summary>
/// Pure argument parsing for the <c>wcs_give_xp</c> / <c>wcs_give_bank</c> console
/// commands (WCS-50), kept free of engine types for unit tests. Syntax:
/// <c>wcs_give_xp &lt;name|steamid64&gt; &lt;amount&gt;</c> — the amount is the last
/// argument, everything before it is the target query, so player names containing
/// spaces work unquoted. Target resolution itself reuses
/// <see cref="PlayerInfo.TryParseSteamId64"/> and <see cref="PlayerInfo.MatchNameIndices"/>.
/// </summary>
public static class AdminGrantCommand
{
    /// <summary>Upper bound for a single XP grant (typo guard, not a balance rule).</summary>
    public const int MaxXpAmount = 100_000;

    /// <summary>Upper bound for a single level-bank grant (typo guard).</summary>
    public const int MaxBankAmount = 1_000;

    /// <summary>
    /// Parses command arguments (without the command name) into target query and
    /// amount. Amount must be a plain positive integer within
    /// <c>1..maxAmount</c>; decimals, signs, zero and overflow are rejected.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args, string commandName, int maxAmount,
        out string query, out int amount, out string error)
    {
        query = string.Empty;
        amount = 0;
        error = string.Empty;

        if (args.Count < 2)
        {
            error = $"Usage: {commandName} <name|steamid64> <amount>";
            return false;
        }

        string rawAmount = (args[^1] ?? string.Empty).Trim();
        if (!int.TryParse(rawAmount, NumberStyles.None, CultureInfo.InvariantCulture, out amount)
            || amount < 1 || amount > maxAmount)
        {
            error = $"Invalid amount '{rawAmount}': expected an integer between 1 and {maxAmount}. " +
                    $"Usage: {commandName} <name|steamid64> <amount>";
            amount = 0;
            return false;
        }

        query = string.Join(" ", args.Take(args.Count - 1)).Trim().Trim('"', '\'');
        if (query.Length == 0)
        {
            error = $"Usage: {commandName} <name|steamid64> <amount>";
            amount = 0;
            return false;
        }

        return true;
    }
}
