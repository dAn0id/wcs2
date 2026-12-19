namespace WCS2.Core;

/// <summary>
/// Pure argument parser for <c>wcs_forget_player &lt;steamid64&gt; [confirm]</c> (WCS-58).
/// </summary>
public static class ForgetPlayerCommand
{
    public const string Usage = "Usage: wcs_forget_player <steamid64> [confirm]";

    public static bool TryParse(
        IReadOnlyList<string> args,
        out ulong steamId,
        out bool confirmed,
        out string error)
    {
        steamId = 0;
        confirmed = false;
        error = string.Empty;

        if (args == null || args.Count == 0 || args.Count > 2)
        {
            error = Usage;
            return false;
        }

        string rawId = args[0]?.Trim() ?? string.Empty;
        if (!PlayerInfo.TryParseSteamId64(rawId, out steamId))
        {
            error = $"Invalid SteamID64 '{rawId}'. {Usage}";
            return false;
        }

        if (args.Count == 2)
        {
            string token = args[1]?.Trim() ?? string.Empty;
            if (!token.Equals("confirm", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Unknown confirmation token '{token}'. {Usage}";
                return false;
            }
            confirmed = true;
        }

        return true;
    }
}
