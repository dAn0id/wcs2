namespace WCS2.Core;

/// <summary>
/// Pure argument parser for <c>wcs_set_race &lt;name|steamid64&gt; &lt;race_key&gt;</c> (WCS-67).
/// Follows the same last-argument convention as <see cref="AdminGrantCommand"/> so player names
/// containing spaces work without quoting.
/// </summary>
public static class AdminSetRaceCommand
{
    public const string Usage = "Usage: wcs_set_race <name|steamid64> <race_key>";

    public static bool TryParse(
        IReadOnlyList<string> args,
        out string targetQuery,
        out string raceKey,
        out string error)
    {
        targetQuery = string.Empty;
        raceKey = string.Empty;
        error = string.Empty;

        if (args == null || args.Count < 2)
        {
            error = Usage;
            return false;
        }

        raceKey = args[^1]?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(raceKey) || raceKey.Any(char.IsWhiteSpace))
        {
            error = $"Invalid race key '{raceKey}'. {Usage}";
            return false;
        }

        targetQuery = string.Join(' ', args.Take(args.Count - 1).Select(a => a ?? string.Empty)).Trim();
        if (string.IsNullOrEmpty(targetQuery))
        {
            error = Usage;
            return false;
        }

        return true;
    }
}
