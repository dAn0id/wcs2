using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Services;

// One window per spawn, even if CS2 reuses the pawn handle between rounds.
internal sealed class ModelChangeWindow(uint pawn, CsTeam team, float start)
{
    internal const float Delay = 1f;
    private string? _lastTarget;

    internal bool Matches(uint handle, CsTeam side) => pawn == handle && team == side;
    internal bool Ready(float now) => now - start >= Delay;
    internal void ClearTarget() => _lastTarget = null;

    internal bool TryChange(string current, string target, float now)
    {
        if (!Ready(now) || string.Equals(current, target, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(_lastTarget, target, StringComparison.OrdinalIgnoreCase)) return false;
        _lastTarget = target;
        return true;
    }
}
