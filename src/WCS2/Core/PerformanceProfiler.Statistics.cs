namespace WCS2.Core;

internal sealed partial class PerformanceProfiler
{
    internal const double TickBudgetMs = 1000d / 64;
    internal const int SpikeLimit = 100;
    internal const int PercentileWindow = 1024;

    internal readonly record struct Metrics(long Count, long Calls, double Average, double Peak, double P95);
    internal readonly record struct Operation(string Name, Metrics Times);
    internal readonly record struct Section(string Name, double Total, int Calls, double Max);
    internal sealed record Spike(DateTimeOffset Time, int Tick, string Map, double Total, Section[] Sections);
    internal sealed record Summary(TimeSpan Duration, Metrics Ticks, long Slow, long Critical);

    // Keep exact lifetime totals but sort only a bounded copy when an admin requests P95.
    private sealed class Series
    {
        private readonly double[] _recent = new double[PercentileWindow];
        private long _count, _calls;
        private double _sum, _peak;

        public void Add(double ms, int calls = 1)
        {
            _recent[_count++ % PercentileWindow] = ms;
            _calls += calls;
            _sum += ms;
            _peak = Math.Max(ms, _peak);
        }

        public Metrics Read()
        {
            if (_count == 0) return default;
            var values = _recent[..(int)Math.Min(_count, PercentileWindow)];
            Array.Sort(values);
            return new(_count, _calls, _sum / _count, _peak, values[(int)Math.Ceiling(values.Length * .95) - 1]);
        }
    }

    private sealed class History
    {
        public readonly Series Ticks = new();
        public readonly Dictionary<(string Operation, string? Detail), Series> Game = new();
        public readonly Dictionary<string, Series> Database = new();
        public readonly Queue<Spike> Spikes = new(SpikeLimit);
        public long Slow, Critical;
        public TimeSpan Duration;
        public long Started;
    }

    private History _history = new();

    // Game state belongs to the main thread. SQLite writers only touch their session's
    // own history, so a late completion cannot repopulate cleared statistics.
    public Summary Overview()
    {
        var duration = _history.Duration;
        if (_active != null) duration += _clock.GetElapsedTime(_history.Started);
        return new(duration, _history.Ticks.Read(), _history.Slow, _history.Critical);
    }

    public Spike[] RecentSpikes() => _history.Spikes.Reverse().ToArray();

    private static string Label((string Operation, string? Detail) key) =>
        key.Detail == null ? key.Operation : $"{key.Operation}.{key.Detail}";

    public Operation[] Operations(bool database)
    {
        var h = _history;
        if (!database)
            return h.Game.Select(x => new Operation(Label(x.Key), x.Value.Read()))
                .OrderByDescending(x => x.Times.Peak).ToArray();

        lock (h.Database)
            return h.Database.Select(x => new Operation(x.Key, x.Value.Read()))
                .OrderByDescending(x => x.Times.Peak).ToArray();
    }

    public void Reset()
    {
        var active = _active;
        _active = null;
        _history = new History { Started = _clock.GetTimestamp() };
        _active = active?.Restart();
    }

    internal sealed partial class Session
    {
        private readonly History _history = owner._history;

        internal Session Restart() => new(owner, logger, threshold, cooldown);

        internal void FinishTick(bool report = true)
        {
            if (_depth != 0 || _samples.Count == 0) return;
            _history.Ticks.Add(_total);
            if (_total >= TickBudgetMs) _history.Critical++;
            foreach (var (key, sample) in _samples)
            {
                if (!_history.Game.TryGetValue(key, out var series))
                    _history.Game[key] = series = new Series();
                series.Add(sample.Total, sample.Calls);
            }

            if (_total < threshold) return;
            _history.Slow++;
            var sections = _samples.OrderByDescending(x => x.Value.Total).Take(8)
                .Select(x => new Section(Label(x.Key), x.Value.Total, x.Value.Calls, x.Value.Max)).ToArray();
            if (_history.Spikes.Count == SpikeLimit) _history.Spikes.Dequeue();
            _history.Spikes.Enqueue(new Spike(owner._clock.GetLocalNow(), _tick, owner.CurrentMap, _total, sections));
            if (report) ReportTick(sections);
        }

        private void RecordDatabase(string operation, double ms)
        {
            lock (_history.Database)
            {
                if (owner._active != this) return;
                if (!_history.Database.TryGetValue(operation, out var series))
                    _history.Database[operation] = series = new Series();
                series.Add(ms);
            }
        }
    }
}
