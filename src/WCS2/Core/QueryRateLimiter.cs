namespace WCS2.Core;

/// <summary>
/// Per-player rate limit + in-flight deduplication for menu/leaderboard
/// database queries (audit M16). A player may start one query of a given
/// kind at a time and at most one per cooldown window; a global in-flight
/// cap bounds total concurrent menu queries so command spam cannot starve
/// saves/loads on the SQLite writer. Thread-safe: completions arrive on
/// thread-pool threads.
/// </summary>
internal sealed class QueryRateLimiter
{
    internal const double CooldownSeconds = 3.0;
    internal const int MaxGlobalInFlight = 16;
    private const int MaxTrackedEntries = 4096;

    private readonly object _gate = new();
    private readonly Dictionary<(ulong SteamId, string Kind), double> _lastStart = new();
    private readonly HashSet<(ulong SteamId, string Kind)> _inFlight = new();

    internal int InFlightCount
    {
        get { lock (_gate) return _inFlight.Count; }
    }

    /// <summary>
    /// Tries to reserve a query slot. On success the caller must call
    /// <see cref="Complete"/> exactly once when the query finishes.
    /// </summary>
    internal bool TryAcquire(ulong steamId, string kind, double nowSeconds)
    {
        if (steamId == 0 || string.IsNullOrEmpty(kind)) return false;
        lock (_gate)
        {
            if (_inFlight.Count >= MaxGlobalInFlight) return false;
            var key = (steamId, kind);
            if (_inFlight.Contains(key)) return false;
            if (_lastStart.TryGetValue(key, out double last)
                && nowSeconds - last < CooldownSeconds)
                return false;
            _inFlight.Add(key);
            _lastStart[key] = nowSeconds;
            if (_lastStart.Count > MaxTrackedEntries)
            {
                // Drop entries whose cooldown has long expired.
                var stale = _lastStart
                    .Where(e => nowSeconds - e.Value >= CooldownSeconds
                                && !_inFlight.Contains(e.Key))
                    .Select(e => e.Key).ToList();
                foreach (var staleKey in stale) _lastStart.Remove(staleKey);
            }
            return true;
        }
    }

    internal void Complete(ulong steamId, string kind)
    {
        lock (_gate) _inFlight.Remove((steamId, kind));
    }

    // Test seam / map-change reset.
    internal void Reset()
    {
        lock (_gate)
        {
            _inFlight.Clear();
            _lastStart.Clear();
        }
    }

    internal void Forget(ulong steamId)
    {
        lock (_gate)
        {
            _inFlight.RemoveWhere(k => k.SteamId == steamId);
            foreach (var key in _lastStart.Keys.Where(k => k.SteamId == steamId).ToList())
                _lastStart.Remove(key);
        }
    }
}
