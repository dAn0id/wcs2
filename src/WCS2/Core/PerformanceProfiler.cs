using System.Globalization;
using Microsoft.Extensions.Logging;
using WCS2.Config;

namespace WCS2.Core;

/// <summary>Local wall-time diagnostics. Only game-thread scopes access the engine tick.</summary>
internal sealed class PerformanceProfiler(Func<int> tickSource, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private volatile Session? _active;

    public void Configure(WcsConfig config, ILogger logger)
    {
        _active = config.PerformanceProfilerEnabled
            ? new Session(this, logger, config.PerformanceProfilerThresholdMs, config.PerformanceProfilerCooldownSeconds)
            : null;
    }

    public void Stop() => _active = null;

    // The disabled path reads one reference and returns an empty value type.
    public Scope Game(string operation, string? detail = null) =>
        _active?.BeginGame(operation, detail) ?? default;

    public Scope Database(string operation) =>
        _active?.BeginDatabase(operation) ?? default;

    public readonly struct Scope(Session? session, string operation, string? detail, long started, bool database) : IDisposable
    {
        public void Dispose()
        {
            if (session != null) session.End(operation, detail, started, database);
        }
    }

    private int CurrentTick => tickSource();

    internal sealed class Session(PerformanceProfiler owner, ILogger logger, double threshold, int cooldown)
    {
        private struct Sample
        {
            public int Calls;
            public double Total;
            public double Max;
        }

        private sealed class Gate
        {
            public long? Last;
            public int Suppressed;
        }

        // Game samples and nesting depth are confined to the game thread.
        private readonly Dictionary<(string Operation, string? Detail), Sample> _samples = new();
        private readonly Gate _gameGate = new();
        private readonly Dictionary<string, Gate> _databaseGates = new();
        private int _tick;
        private int _depth;
        private double _total;

        public Scope BeginGame(string operation, string? detail)
        {
            if (_depth == 0)
            {
                int tick;
                try { tick = owner.CurrentTick; }
                catch (Exception) { return default; } // Engine may be unavailable during teardown.
                if (_tick != tick)
                {
                    if (_total >= threshold) ReportTick();
                    _samples.Clear();
                    _total = 0;
                    _tick = tick;
                }
            }
            _depth++;
            return new Scope(this, operation, detail, owner._clock.GetTimestamp(), false);
        }

        public Scope BeginDatabase(string operation) =>
            new(this, operation, null, owner._clock.GetTimestamp(), true);

        public void End(string operation, string? detail, long started, bool database)
        {
            if (owner._active != this) return;
            double ms = owner._clock.GetElapsedTime(started).TotalMilliseconds;
            if (database)
            {
                if (ms >= threshold) ReportDatabase(operation, ms);
                return;
            }

            // Nested sections are inclusive. Count only outermost calls in the tick total.
            if (--_depth == 0) _total += ms;
            var key = (operation, detail);
            _samples.TryGetValue(key, out var sample);
            sample.Calls++;
            sample.Total += ms;
            sample.Max = Math.Max(sample.Max, ms);
            _samples[key] = sample;
        }

        private bool ShouldReport(Gate gate, out int suppressed)
        {
            var now = owner._clock.GetTimestamp();
            suppressed = gate.Suppressed;
            if (gate.Last is long last && owner._clock.GetElapsedTime(last, now).TotalSeconds < cooldown)
            {
                gate.Suppressed++;
                return false;
            }
            gate.Last = now;
            gate.Suppressed = 0;
            return true;
        }

        private void ReportTick()
        {
            if (!ShouldReport(_gameGate, out int suppressed)) return;
            var sections = _samples.OrderByDescending(x => x.Value.Total).Take(8).Select(x =>
            {
                var name = x.Key.Detail == null ? x.Key.Operation : $"{x.Key.Operation}.{x.Key.Detail}";
                return string.Create(CultureInfo.InvariantCulture,
                    $"{name}={x.Value.Total:F2}ms/{x.Value.Calls}x/max={x.Value.Max:F2}ms");
            });
            try
            {
                logger.LogWarning("[WCS2] [Perf] game tick={Tick} measured={Total:F2}ms suppressed={Suppressed} inclusive=[{Sections}]",
                    _tick, _total, suppressed, string.Join(", ", sections));
            }
            catch (Exception) { /* Diagnostics must never interrupt gameplay. */ }
        }

        private void ReportDatabase(string operation, double ms)
        {
            int suppressed;
            lock (_databaseGates)
            {
                if (!_databaseGates.TryGetValue(operation, out var gate))
                    _databaseGates[operation] = gate = new Gate();
                if (!ShouldReport(gate, out suppressed)) return;
            }
            try
            {
                logger.LogWarning("[WCS2] [Perf] sqlite operation={Operation} elapsed={Elapsed:F2}ms suppressed={Suppressed}",
                    operation, ms, suppressed);
            }
            catch (Exception) { /* Logging failures cannot fail a save or restore. */ }
        }
    }
}
