using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Interface;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using System.Globalization;
using Microsoft.Extensions.Logging;

namespace WCS2.Menus;

internal sealed record StatLine(string Name, string Note, string Value, int? Percent = null,
    bool Self = false, bool Negative = false);

internal sealed class StatsView
{
    internal (string Key, string Value)[] Metrics = [];
    internal StatLine[] Lines = [];
    internal (int Round, int Xp)[] Samples = [];
    internal static int Percent(int value, int max) => max <= 0 ? 0 :
        (int)Math.Clamp(Math.Round(100d * value / max), 0, 100);

    internal void Render(Action<string, string> text, Action<string, string, bool> flag)
    {
        bool top = Metrics.Length == 0;
        for (int i = 0; i < Metrics.Length; ++i)
        {
            text($"metricKey{i}", Metrics[i].Key);
            text($"metricValue{i}", Metrics[i].Value);
        }
        for (int i = 0; i < 10; ++i)
        {
            string row = $"statRow{i}";
            flag(row, "absent", i >= Lines.Length);
            if (i >= Lines.Length) continue;
            var line = Lines[i];
            text($"statIndex{i}", top ? $"#{i + 1}" : $"{i + 1:00}");
            text($"statName{i}", line.Name);
            text($"statNote{i}", line.Note);
            text($"statValue{i}", line.Value);
            flag(row, "ui_self", line.Self);
            flag(row, "ui_plain", line.Percent == null);
            flag(row, "ui_negative", line.Negative);
        }
        if (Lines.Length != 2 || top) return;
        text("chartTitle", Samples.Length == 0 ? "XP per round   /   Waiting for round start" : "XP per round   /   Last 12 rounds");
        for (int i = 0; i < 12; ++i)
        {
            flag($"chartSlot{i}", "absent", i >= Samples.Length);
            if (i >= Samples.Length) continue;
            text($"chartKey{i}", $"R{Samples[i].Round}");
            text($"chartValue{i}", $"{Samples[i].Xp}");
        }
    }

    internal void Bars(HashSet<(string, string)> flags)
    {
        for (int i = 0; i < Lines.Length; i++)
            if (Lines[i].Percent is int n) flags.Add(($"statFill{i}", $"ui_pct_{n}"));
        int peak = Samples.Length == 0 ? 0 : Samples.Max(x => x.Xp);
        for (int i = 0; i < Samples.Length; ++i)
        {
            flags.Add(($"chartBar{i}", $"ui_pct_{Percent(Samples[i].Xp, peak)}"));
            if (peak > 0 && Samples[i].Xp == peak) flags.Add(($"chartBar{i}", "ui_peak"));
        }
    }
}

public sealed partial class WcsMenuService
{
    // Only the active list consumes the completed request. A late result cannot reopen a closed view.
    private void QueryStats<T>(CCSPlayerController p, PanoramaList list, Func<Task<T>> fetch, Action<T> apply)
    {
        list.Context = "Loading statistics...";
        list.Stats = new();
        if (list.Layout == "stats_rank")
            list.Stats.Metrics = [("Global rank", "–"), ("Ranked players", "–"), ("Total level", "–")];
        // Rate limit + in-flight dedup per player/view (audit M16): spam
        // clicks show a wait hint instead of queueing more DB queries.
        ulong steamId = World.SteamId(p);
        string kind = "stats:" + list.Layout;
        if (!TryAcquireQuery(steamId, kind))
        {
            list.Context = "Please wait a moment and try again.";
            list.Display(p, 30);
            return;
        }
        var request = Task.Run(fetch);
        _ = request.ContinueWith(t =>
        {
            CompleteQuery(steamId, kind);
            if (t.IsFaulted)
                _plugin?.Logger.LogWarning(t.Exception, "Could not load {View}", list.Title);
        }, TaskScheduler.Default);
        list.BeforeRender = () =>
        {
            if (!request.IsCompleted) return;
            list.BeforeRender = null;
            if (!request.IsCompletedSuccessfully)
            {
                list.Context = "Statistics unavailable. Please try again.";
                return;
            }
            // Applying a late result must never throw into the render path.
            try { apply(request.Result); }
            catch (Exception ex)
            {
                _plugin?.Logger.LogWarning(ex, "Could not apply {View}", list.Title);
                list.Context = "Statistics unavailable. Please try again.";
            }
        };
        list.Display(p, 30);
    }

    private void RankView(CCSPlayerController p, PlayerSession s, RaceDefinition race, IMenu? parent)
    {
        var list = Board(p, $"My Rank   /   {World.Name(p)}", "stats_rank", parent);
        ulong id = s.SteamId;
        QueryStats(p, list, () => _repo.GetPlayerRankAsync(id), result =>
        {
            var (rank, total, level) = result;
            _ranks[World.Slot(p)] = (s, rank);
            int next = _progression.GetRequiredXp(s.RaceLevel);
            var (used, max) = Ranks(s, race);
            list.Context = $"{race.Name}   /   Level {s.RaceLevel}   /   Prestige {s.CurrentRacePrestige}";
            list.Stats = new()
            {
                Metrics = [("Global rank", rank > 0 ? $"#{rank}" : "-"), ("Ranked players", $"{total}"), ("Total level", $"{level}")],
                Lines = [
                    new("Race XP", "", $"{Number(s.RaceXp)} / {Number(next)}", StatsView.Percent(s.RaceXp,next)),
                    new("Rested XP", "", $"{Number(s.RestedXp)} XP"),
                    new("Level Bank", "", $"{s.BankLevel}"),
                    new("Skill ranks", "", $"{used} / {max}", StatsView.Percent(used,max)),
                    new("Available skill points", "", $"{s.CurrentProgress.SpendablePoints(race)}"),
                    new("Prestige", "", $"{s.CurrentRacePrestige}")]
            };
        });
    }

    private void TopView(CCSPlayerController p, RaceDefinition? race, IMenu? parent)
    {
        var list = Board(p, "Top 10   /   " + (race?.Name ?? "Overall"), "stats_top", parent);
        ulong id = World.SteamId(p);
        if (race != null)
        {
            QueryStats(p, list, () => _repo.GetTopPlayersByRaceAsync(race.Key, 10), rows =>
            {
                int best = rows.Count == 0 ? 0 : rows.Max(x => x.Level);
                list.Context = rows.Count == 0 ? "No ranked players yet" : "Sorted by prestige, level and XP   /   Bars show race level";
                list.Stats!.Lines = rows.Take(10).Select(x => new StatLine(x.Name, $"Prestige {x.Prestige}  /  Lv. {x.Level}",
                    $"{x.Xp} XP", StatsView.Percent(x.Level, best), x.SteamId == id)).ToArray();
            });
            return;
        }
        QueryStats(p, list, async () =>
        {
            var rows = await _repo.GetTopPlayersAsync(10);
            int rank = rows.FindIndex(x => x.SteamId == id) + 1;
            if (rank == 0) rank = (await _repo.GetPlayerRankAsync(id)).Rank;
            return (rows, rank);
        }, result =>
        {
            var (rows, rank) = result;
            list.Context = rows.Count == 0 ? "No ranked players yet" : "Total level   /   Bars relative to first place" +
                (rank > 0 ? $"   /   Your rank #{rank}" : "");
            list.Stats!.Lines = rows.Take(10).Select(x => new StatLine(x.Name,
                _registry.GetRace(x.CurrentRace)?.Name ?? x.CurrentRace, $"Lv. {x.TotalLevel}",
                StatsView.Percent(x.TotalLevel, rows[0].TotalLevel), x.SteamId == id)).ToArray();
        });
    }

    internal void SessionView(CCSPlayerController p, IMenu? parent = null)
    {
        if (!Rich(p) || _progression.GetTypedSession(p) is not { IsLoaded: true } s)
        {
            _progression.ShowMapSessionStats(p);
            return;
        }
        var list = Board(p, $"Map Session   /   {Runtime.MapName}", "stats_session", parent);
        var map = s.MapSession;
        list.Context = $"{_registry.GetRace(s.CurrentRaceKey)?.Name}   /   Level {s.RaceLevel}   /   PvP kills and deaths";
        float refresh = float.NegativeInfinity;
        list.BeforeRender = () =>
        {
            if (World.Time < refresh) return;
            refresh = World.Time + 0.5f;
            int peak = Math.Max(map.Kills, map.Deaths);
            list.Stats = new()
            {
                Metrics = [("XP earned", "+" + Number(map.XpGained)), ("Levels gained", $"+{map.LevelsGained}"),
                    ("K/D", map.KillDeathRatio.ToString("0.00", CultureInfo.InvariantCulture))],
                Lines = [new("Kills","This map",$"{map.Kills}", StatsView.Percent(map.Kills,peak)),
                         new("Deaths","This map",$"{map.Deaths}", StatsView.Percent(map.Deaths,peak), Negative:true)],
                Samples = map.Samples()
            };
        };
        list.Display(p, 30);
    }
}
