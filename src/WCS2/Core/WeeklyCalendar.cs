using System.Text.Json;
using WCS2.Config;

namespace WCS2.Core;

// Owned by the game thread. Persist the draw so a restart or config edit cannot
// silently move already earned progress to different objectives.
internal sealed class WeeklyCalendar(string directory, Func<IReadOnlyList<RaceDefinition>> races, Action<string> warn)
{
    internal string ConfigDirectory => Path.Combine(directory, "configs");
    private readonly string _file = Path.Combine(directory, "data", "weekly-active.json");
    private WeeklyRules? _rules;
    private WeeklyPlan? _plan;
    private DateTimeOffset _retry;
    internal Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    internal void Reload()
    {
        try
        {
            var next = WeeklyRules.Read(ConfigDirectory);
            if (next.Enabled) next.Generate(Clock(), races());
            // Bot eligibility follows the schedule even for a previously saved draw.
            if (next.Enabled && _plan != null && Clock() < _plan.End)
            {
                bool bots = next.Overrides.GetValueOrDefault(_plan.Start)?.CountBots ?? next.CountBots;
                if (_plan.CountBots != bots) Save(_plan with { CountBots = bots });
            }
            _rules = next;
            _retry = default;
            _ = Current;
        }
        catch (Exception ex) { warn("weekly.json rejected: " + ex.Message); }
    }

    internal WeeklyPlan? Current
    {
        get
        {
            if (_rules?.Enabled != true) return null;
            var now = Clock();
            if (now < _retry) return null;
            if (_plan != null && now < _plan.End) return _plan;
            try
            {
                var next = _rules.Generate(now, races());
                if (File.Exists(_file))
                {
                    WeeklyPlan? saved = null;
                    try
                    {
                        // The saved draw is a tiny JSON object; refuse absurd sizes.
                        if (new FileInfo(_file).Length > 64 * 1024)
                            throw new InvalidDataException("weekly-active.json exceeds the 64 KiB safety limit.");
                        saved = JsonSerializer.Deserialize<WeeklyPlan>(File.ReadAllText(_file), WeeklyRules.Json);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
                    {
                        // A corrupt draw file must not disable Weekly forever:
                        // quarantine it and draw fresh below.
                        string stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString(
                            "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                        string target = $"{_file}.corrupt-{stamp}Z";
                        try
                        {
                            for (int suffix = 2; File.Exists(target); suffix++)
                                target = $"{_file}.corrupt-{stamp}Z-{suffix}";
                            File.Move(_file, target);
                            warn($"Corrupt weekly-active.json quarantined to '{target}'; drawing a fresh weekly plan.");
                        }
                        catch (Exception moveEx)
                        {
                            warn("Corrupt weekly-active.json could not be quarantined: " + moveEx.Message);
                            throw;
                        }
                    }
                    if (saved != null && saved.Start == next.Start && now < saved.End &&
                        races().Any(r => r.Key == saved.Race))
                    {
                        if (saved.CountBots != next.CountBots) return Save(saved with { CountBots = next.CountBots });
                        return _plan = saved;
                    }
                }
                return Save(next);
            }
            catch (Exception ex)
            {
                warn("Weekly draw unavailable: " + ex.Message);
                _retry = now.AddMinutes(1);
                return null;
            }
        }
    }

    private WeeklyPlan Save(WeeklyPlan plan)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file + ".tmp", JsonSerializer.Serialize(plan, WeeklyRules.Json));
        File.Move(_file + ".tmp", _file, true);
        return _plan = plan;
    }

    internal bool Redraw(WeeklyPlan expected)
    {
        if (Current != expected || _rules == null) return false;
        try
        {
            var next = _rules.Generate(Clock(), races(), checked(expected.Revision + 1), expected.Race);
            if (next.Start != expected.Start) return false;
            Save(next);
            return true;
        }
        catch (Exception ex) { warn("Weekly redraw rejected: " + ex.Message); return false; }
    }
}
