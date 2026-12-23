using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

internal enum ProbeDecision { WaitForSpawn, Retry, Passed, Fallback }

internal enum ProbeResult { Passed, Blocked, Failed }

internal sealed class TraceProbePolicy
{
    internal static bool ActiveTeam(CsTeam team) => team is CsTeam.Terrorist or CsTeam.CounterTerrorist;

    internal static bool EarnsWinXp(CsTeam team, CsTeam winner) => ActiveTeam(team) && team == winner;

    internal static bool Eligible(CsTeam team, bool connected, bool hltv, bool alive) =>
        ActiveTeam(team) && connected && !hltv && alive;

    internal static bool ValidPosition(Vector3 pos) =>
        float.IsFinite(pos.X) && float.IsFinite(pos.Y) && float.IsFinite(pos.Z) && pos != Vector3.Zero;

    private readonly HashSet<Vector3> _positions = new();
    private bool _failed;

    // A single stationary player in solid geometry cannot validate a map-wide failure.
    internal ProbeDecision Evaluate(IEnumerable<(Vector3 Position, ProbeResult Result)> probes, int attempt)
    {
        bool tried = false;
        foreach (var (position, result) in probes)
        {
            if (result == ProbeResult.Passed) return ProbeDecision.Passed;
            tried = true;
            _positions.Add(position);
            _failed |= result == ProbeResult.Failed;
        }
        if (!tried) return ProbeDecision.WaitForSpawn;
        if (attempt < 3) return ProbeDecision.Retry;
        return _failed || _positions.Count > 1 ? ProbeDecision.Fallback : ProbeDecision.WaitForSpawn;
    }
}
