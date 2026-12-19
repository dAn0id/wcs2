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

/// <summary>
/// Tracks online players whose stored data was deleted via <c>wcs_forget_player</c>
/// until they disconnect, preventing subsequent spawns in the same connection from
/// re-creating or re-loading a session (WCS-58).
/// </summary>
public sealed class ForgottenSessionTombstone
{
    private readonly HashSet<ulong> _steamIds = new();
    private readonly Dictionary<int, ulong> _slotToSteamId = new();

    public void MarkForgotten(ulong steamId, int slot)
    {
        if (steamId == 0) return;
        _steamIds.Add(steamId);
        if (slot >= 0)
            _slotToSteamId[slot] = steamId;
    }

    public bool IsForgotten(ulong steamId) => steamId != 0 && _steamIds.Contains(steamId);

    public void ClearBySteamId(ulong steamId)
    {
        if (steamId == 0) return;
        _steamIds.Remove(steamId);
        foreach (var kv in _slotToSteamId.Where(x => x.Value == steamId).ToList())
            _slotToSteamId.Remove(kv.Key);
    }

    public void ClearBySlot(int slot)
    {
        if (_slotToSteamId.Remove(slot, out ulong steamId))
            _steamIds.Remove(steamId);
    }
}
