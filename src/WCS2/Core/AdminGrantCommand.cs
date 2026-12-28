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

    internal static readonly int[] MoneyPresets = [1000, 2000, 5000, 10000];

    internal static int GiveMoney(Skills.Primitives.SkillWorld world,
        CounterStrikeSharp.API.Core.CCSPlayerController target, int requested)
    {
        if (requested <= 0 || world.Account(target) is not int before) return 0;
        int credit = Math.Min(requested, world.CashRoom(target));
        if (credit <= 0) return 0;
        world.AdjustCash(target, credit);
        return Math.Clamp((world.Account(target) ?? before) - before, 0, credit);
    }

    internal static string MoneyResult(string name, int credit) => credit > 0
        ? $"Gave ${credit} to {name}." : $"No money credited to {name}. Account unavailable or full.";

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

/// <summary>
/// Pure outcome reporting for admin XP grants (WCS-140). <c>GiveXp</c> returns the XP
/// actually credited: 0 at max level or for a race no longer in the registry, more
/// than requested with a rested bonus, less when the level cap discards the surplus.
/// Callers must only audit/report success when something was credited.
/// </summary>
public static class AdminXpGrantOutcome
{
    /// <summary>True when a grant credited XP and may be audited as a success.</summary>
    public static bool IsSuccess(int awarded) => awarded > 0;

    /// <summary>Admin-facing result of a single-target grant.</summary>
    public static string FormatSingle(string targetName, int requested, int awarded)
        => IsSuccess(awarded)
            ? awarded == requested
                ? $"Gave +{awarded} XP to {targetName}."
                : $"Gave +{awarded} XP to {targetName} (requested +{requested} XP)."
            : $"No XP credited to {targetName} (requested +{requested} XP): " +
              "target is at max level or its race is unavailable.";

    /// <summary>Admin-facing result of a grant to all online players.</summary>
    public static string FormatBulk(int requestedPerPlayer, int targets, int succeeded, int totalAwarded)
    {
        if (succeeded <= 0)
            return $"No XP credited to any of the {targets} online player(s) " +
                   $"(requested +{requestedPerPlayer} XP each): all are at max level or their race is unavailable.";
        int skipped = targets - succeeded;
        string skippedPart = skipped > 0 ? $", {skipped} skipped (max level or race unavailable)" : string.Empty;
        return $"Gave XP to {succeeded} of {targets} online player(s) " +
               $"(+{totalAwarded} XP total, requested +{requestedPerPlayer} XP each{skippedPart}).";
    }
}
