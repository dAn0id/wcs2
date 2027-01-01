using System.Globalization;
using WCS2.Data;

namespace WCS2.Core;

/// <summary>
/// Lightweight per-race balance statistics (picks, kills, deaths) for the server operator.
///
/// Semantics, chosen so the numbers describe human race balance rather than server noise:
/// <list type="bullet">
/// <item>Pick: a human player spawns on a playing team with the race active. Counting spawns
/// (instead of menu selections) weights races by rounds actually played and needs no extra
/// bookkeeping when a race switch is deferred to the next spawn.</item>
/// <item>Kill/death: only human-vs-human kills between opposing teams (or any team in FFA,
/// mirroring kill XP), credited to each player's current race.</item>
/// <item>Bots, suicides, world deaths and team kills are excluded.</item>
/// </list>
///
/// Counts are aggregated in memory and flushed in batches through the repository's existing
/// single-writer queue, so event handlers never touch SQLite and tick load stays negligible.
/// The data is local to the server's SQLite database, carries no player identity, and is
/// never sent anywhere (unrelated to telemetry).
/// </summary>
public sealed class RaceStatsService
{
    private readonly IWcsRepository _repo;
    private readonly object _gate = new();
    private readonly Dictionary<string, RaceStatsRecord> _pending = new(StringComparer.OrdinalIgnoreCase);

    public RaceStatsService(IWcsRepository repo)
    {
        _repo = repo;
    }

    public void RecordPick(string? raceKey) => Add(raceKey, picks: 1, kills: 0, deaths: 0);

    public void RecordKill(string? raceKey) => Add(raceKey, picks: 0, kills: 1, deaths: 0);

    public void RecordDeath(string? raceKey) => Add(raceKey, picks: 0, kills: 0, deaths: 1);

    private void Add(string? raceKey, long picks, long kills, long deaths)
    {
        if (string.IsNullOrWhiteSpace(raceKey))
            return;

        lock (_gate)
        {
            if (!_pending.TryGetValue(raceKey, out var row))
            {
                row = new RaceStatsRecord { RaceKey = raceKey };
                _pending[raceKey] = row;
            }
            row.Picks += picks;
            row.Kills += kills;
            row.Deaths += deaths;
        }
    }

    /// <summary>Drains the in-memory buffer into the repository's background writer queue.</summary>
    internal bool HasPendingStats { get { lock (_gate) return _pending.Count != 0; } }

    public void Flush()
    {
        List<RaceStatsRecord> deltas;
        lock (_gate)
        {
            if (_pending.Count == 0)
                return;
            deltas = _pending.Values.ToList();
            _pending.Clear();
        }
        if (!_repo.EnqueueRaceStats(deltas))
        {
            // Repository rejected the batch (shutting down / queue bound): keep the counts
            // for the next flush instead of silently dropping them.
            lock (_gate)
            {
                foreach (var d in deltas)
                {
                    if (!_pending.TryGetValue(d.RaceKey, out var row))
                    {
                        row = new RaceStatsRecord { RaceKey = d.RaceKey };
                        _pending[d.RaceKey] = row;
                    }
                    row.Picks += d.Picks;
                    row.Kills += d.Kills;
                    row.Deaths += d.Deaths;
                }
            }
        }
    }

    /// <summary>Snapshot of not-yet-flushed counts, for tests and diagnostics.</summary>
    public List<RaceStatsRecord> PendingSnapshot()
    {
        lock (_gate)
        {
            return _pending.Values
                .Select(r => new RaceStatsRecord { RaceKey = r.RaceKey, Picks = r.Picks, Kills = r.Kills, Deaths = r.Deaths })
                .OrderByDescending(r => r.Picks)
                .ThenByDescending(r => r.Kills)
                .ThenBy(r => r.RaceKey, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Clears buffered in-memory counts and queues an idempotent reset on the single-writer queue.
    /// </summary>
    public bool Reset()
    {
        lock (_gate)
        {
            _pending.Clear();
        }
        return _repo.EnqueueResetRaceStats();
    }

    /// <summary>Parses the optional subcommand for <c>wcs_race_stats [csv|reset]</c>.</summary>
    public static bool TryParseMode(string? arg, out string mode, out string error)
    {
        string trimmed = arg?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            mode = "table";
            error = string.Empty;
            return true;
        }
        if (trimmed.Equals("csv", StringComparison.OrdinalIgnoreCase))
        {
            mode = "csv";
            error = string.Empty;
            return true;
        }
        if (trimmed.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            mode = "reset";
            error = string.Empty;
            return true;
        }

        mode = string.Empty;
        error = "Usage: wcs_race_stats [csv|reset]";
        return false;
    }

    /// <summary>
    /// Formats race stats as stable CSV (<c>key,picks,kills,deaths,kd</c>), most-picked race first.
    /// Contains no player identity and uses invariant decimal formatting for direct spreadsheet paste.
    /// </summary>
    public static List<string> FormatCsv(IReadOnlyCollection<RaceStatsRecord> rows)
    {
        var sorted = rows
            .OrderByDescending(r => r.Picks)
            .ThenByDescending(r => r.Kills)
            .ThenBy(r => r.RaceKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var lines = new List<string>(sorted.Count + 1) { "key,picks,kills,deaths,kd" };
        foreach (var r in sorted)
        {
            string key = EscapeCsvField(r.RaceKey);
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{key},{r.Picks},{r.Kills},{r.Deaths},{r.KdRatio:F2}"));
        }
        return lines;
    }

    private static string EscapeCsvField(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// Compact fixed-width table for console/chat output, most-picked race first.
    /// Pure formatting so it can be unit-tested without a server.
    /// </summary>
    public static List<string> FormatTable(IReadOnlyCollection<RaceStatsRecord> rows)
    {
        var sorted = rows
            .OrderByDescending(r => r.Picks)
            .ThenByDescending(r => r.Kills)
            .ThenBy(r => r.RaceKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int keyWidth = Math.Max("race".Length, sorted.Count == 0 ? 0 : sorted.Max(r => r.RaceKey.Length));
        var lines = new List<string>(sorted.Count + 1)
        {
            $"{"race".PadRight(keyWidth)}  {"picks",6}  {"kills",6}  {"deaths",6}  {"K/D",5}"
        };

        foreach (var r in sorted)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture,
                $"{r.RaceKey.PadRight(keyWidth)}  {r.Picks,6}  {r.Kills,6}  {r.Deaths,6}  {r.KdRatio,5:F2}"));
        }

        return lines;
    }
}
