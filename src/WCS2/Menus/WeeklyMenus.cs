using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Interface;
using WCS2.Core;
using WCS2.Hud;

namespace WCS2.Menus;

public sealed partial class WcsMenuService
{
    internal WeeklyCalendar? Weekly { get; set; }

    internal static int WeeklyPercent(int count, int goal) =>
        count >= goal ? 100 : Math.Min(99, StatsView.Percent(count, goal));

    internal static string WeeklyTimeLeft(TimeSpan left) => left.Days > 0 ? $"{left.Days}d {left.Hours}h left" :
        left.Hours > 0 ? $"{left.Hours}h {left.Minutes}m left" : $"{Math.Max(1, left.Minutes)}m left";

    internal void OpenWeekly(CCSPlayerController p, IMenu? prev = null) => WeeklyPage(p, prev, "home");

    private void WeeklyPage(CCSPlayerController p, IMenu? parent, string page)
    {
        if (!Rich(p) || Weekly?.Current is not { } plan || _registry.GetRace(plan.Race) is not { } race ||
            _progression.GetTypedSession(p) is not { Weekly.Valid: true } s)
        {
            _effects.PrintChat(p, "Weekly Challenge unavailable. Requires Panorama dashboard.");
            return;
        }
        var book = s.Weekly;
        if (book.Sync(plan)) s.IsDirty = true;
        string time = WeeklyTimeLeft(plan.End - Weekly.Clock());
        string progress = $"{book.Completed} / {plan.Tasks.Length} complete";
        bool bots = _config.WeeklyCountBots ?? plan.CountBots;
        int available = Enumerable.Range(0, plan.Tasks.Length).Count(i => book.Claimable(plan, i))
            + (book.BonusReady(plan) ? 1 : 0);
        bool active = s.CurrentRaceKey == plan.Race;
        bool reroll = plan.Reserves.Length > 0 && book.Rerolled < 0 && book.Completed < plan.Tasks.Length;
        var (title, layout) = page switch
        {
            "tasks" => ("Weekly Tasks", "list"),
            "swap" => ("Reroll Task", "list"),
            "history" => ("History & Streak", "stats_rank"),
            _ => ("Weekly Challenge", "dashboard")
        };
        var list = Board(p, title, layout, parent, page == "home"
            ? $"Week {plan.Week}   /   {plan.Title}   /   {time}" : $"{race.Name}   /   {progress}   /   {time}");
        list.Reopen = () => WeeklyPage(p, parent, page);
        bool Current(CCSPlayerController a) => Weekly.Current == plan && _progression.GetTypedSession(a) == s;
        void Claim(CCSPlayerController a, int slot)
        {
            if (Current(a))
            {
                var rewards = book.Claim(plan, slot, s, race, _config);
                if (rewards.Count > 0)
                {
                    _progression.SaveSession(s);
                    foreach (string reward in rewards) _effects.PrintChat(a, "Weekly Challenge + " + reward);
                }
                else _effects.PrintChat(a, "No payout available. Check XP limits.");
            }
            list.Reopen();
        }
        if (page == "history")
        {
            list.Stats = new()
            {
                Metrics = [("Weekly streak", Number(book.Streak)), ("Challenge Points", Number(book.Points)), ("Weeks won", Number(book.Wins))],
                Lines = book.History.Prepend(book.Result).Select(r => new StatLine(r.Start.ToString("yyyy-MM-dd"),
                    _registry.GetRace(r.Race)?.Name ?? r.Race, $"{r.Completed} / {r.Total}",
                    StatsView.Percent(r.Completed, r.Total), r.Won)).ToArray()
            };
        }
        else if (page is "tasks" or "swap")
        {
            foreach (int i in Enumerable.Range(0, plan.Tasks.Length))
            {
                var task = book.TaskAt(plan, i);
                int percent = WeeklyPercent(book.Counts[i], task.Goal);
                bool done = book.Done(plan, i);
                Action<CCSPlayerController>? click = null;
                string badge = book.Paid(i) ? "CLAIMED" : done ? "CLAIM" : $"{percent}%";
                if (page == "swap")
                {
                    badge = done ? "DONE" : reroll ? "REROLL" : "USED";
                    if (!done && reroll) click = a => Confirm(a, list, "Reroll Task?", task.Label,
                        "Reset its progress and keep the reward. Once per week.", q =>
                        {
                            if (Current(q) && book.Reroll(plan, i, s.SteamId))
                            {
                                s.IsDirty = true;
                                _progression.SaveSession(s);
                            }
                            WeeklyPage(q, parent, "tasks");
                        });
                }
                else if (book.Claimable(plan, i)) click = a => Claim(a, i);
                string window = task.Event is "double" or "triple" or "quad" ? $" in {plan.WindowSeconds}s" : "";
                Card(list, task.Label + window, task.Icon, click,
                    $"{Number(book.Counts[i])} / {Number(task.Goal)}  ·  {task.Reward.Label}",
                    done ? "green" : "blue", badge, $"ui_pct_{percent}");
            }
        }
        else
        {
            Card(list, race.Name, RaceIconClass(race, 2)!, a =>
            {
                if (active) WeeklyPage(a, list, "tasks");
                else OpenChangeRaceCategories(a, list);
            }, $"{book.Completed} / {plan.Tasks.Length} tasks complete", "blue", active ? "ACTIVE" : "SWITCH",
                $"ui_pct_{WeeklyPercent(book.Completed, plan.Tasks.Length)}");
            Card(list, "Weekly Tasks", "quests", a => WeeklyPage(a, list, "tasks"),
                bots ? "Bots count" : "Human opponents only");
            Card(list, "Claim Rewards", "gift", available > 0 ? a => Claim(a, -1) : null,
                available == 1 ? "1 reward available" : $"{available} rewards available", "green",
                available > 1 ? "CLAIM ALL" : available == 1 ? "CLAIM" : null);
            Card(list, "Weekly Bonus", "trophy", book.BonusReady(plan) ? a => Claim(a, 6) : null,
                plan.Bonus.Label, "gold", book.BonusClaimed ? "CLAIMED" :
                    book.BonusReady(plan) ? "CLAIM" : $"{book.Completed} / {plan.Required}");
            Card(list, "Reroll Task", "refresh", reroll ? a => WeeklyPage(a, list, "swap") : null,
                reroll ? "Replace one unfinished task for free" : book.Rerolled >= 0 ? "Already used" : "Unavailable");
            Card(list, "History & Streak", "history", a => WeeklyPage(a, list, "history"),
                book.Streak == 1 ? "1 week" : $"{book.Streak} weeks");
        }
        list.Display(p, 30);
    }

    private void WeeklyAdmin(CCSPlayerController p, IMenu parent)
    {
        if (!IsWcsAdmin(p) || !Rich(p) || Weekly?.Current is not { } plan) return;
        bool? setting = _config.WeeklyCountBots;
        bool bots = setting ?? plan.CountBots;
        var list = Board(p, "Weekly Challenge", "list", parent,
            $"Week {plan.Week}   /   {plan.Title}   /   Draw {plan.Revision + 1}", true);
        list.Reopen = () => WeeklyAdmin(p, parent);
        void SetBots(CCSPlayerController a, bool? value)
        {
            if (!IsWcsAdmin(a)) return;
            if (Weekly.Current == plan && setting == _config.WeeklyCountBots)
            {
                _config.WeeklyCountBots = value;
                if (_registry.SaveConfig(Weekly.ConfigDirectory, _config, "weekly_count_bots"))
                    AuditAdminAction(a, "admin_setting", 0UL, $"weekly_count_bots={value?.ToString() ?? "auto"}");
                else
                {
                    _config.WeeklyCountBots = setting;
                    _effects.PrintChat(a, "Could not save wcs.json. Bot scoring unchanged.");
                }
            }
            list.Reopen();
        }
        Card(list, "Count bot opponents", "settings", a => SetBots(a, !bots),
            "Toggle for all weeks in wcs.json", "blue", bots ? "ON" : "OFF");
        Card(list, "Use weekly schedule", "calendar", setting.HasValue ? a => SetBots(a, null) : null,
            "Follow weekly.json and date overrides", "green", setting == null ? "AUTO" : null);
        Card(list, "Redraw Weekly Challenge", "refresh", a => Confirm(a, list, "Redraw for everyone?",
            "Replace race and tasks", "Unclaimed progress resets. Paid slots stay claimed.", q =>
            {
                if (!IsWcsAdmin(q)) return;
                if (Weekly.Redraw(plan)) AuditAdminAction(q, "weekly_redraw", 0UL, $"week={plan.Start} draw={plan.Revision + 1}");
                else _effects.PrintChat(q, "Draw failed or already changed.");
                list.Reopen();
            }), "Replace the challenge for all players", "red");
        list.Display(p, 30);
    }
}
