using System.Globalization;

namespace WCS2.Core;

/// <summary>Event types tracked by the daily multi-objective quest (WCS-95).</summary>
public enum DailyQuestEvent
{
    HeadshotKill,
    ObjectivePlantOrDefuse,
    Assist,
    KnifeKill
}

/// <summary>
/// Pure state and formatting logic for the opt-in Daily Quest (WCS-95).
/// Each UTC day presents all 4 objectives: 5 headshot kills, 1 bomb plant/defuse,
/// 5 assists, and 1 knife kill. State is serialized into <c>players.quest_date</c>
/// and <c>players.quest_progress</c> so completion pays at most once per UTC day
/// even across reconnects or server restarts.
/// </summary>
public sealed class DailyQuestProgress
{
    public const int HeadshotsTarget = 5;
    public const int ObjectivesTarget = 1;
    public const int AssistsTarget = 5;
    public const int KnifeKillsTarget = 1;
    public const int MaxDailyQuestXp = 1000;

    public string Date { get; set; } = string.Empty;
    public int Headshots { get; set; }
    public int Objectives { get; set; }
    public int Assists { get; set; }
    public int KnifeKills { get; set; }
    public bool Completed { get; set; }

    public bool IsAllObjectivesDone =>
        Headshots >= HeadshotsTarget
        && Objectives >= ObjectivesTarget
        && Assists >= AssistsTarget
        && KnifeKills >= KnifeKillsTarget;

    public static string FormatUtcDate(DateTime utcNow)
        => utcNow.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Resets counters when the UTC day rolls over; returns true if a reset occurred.</summary>
    public bool EnsureCurrentDay(DateTime utcNow)
    {
        string today = FormatUtcDate(utcNow);
        if (string.Equals(Date, today, StringComparison.Ordinal))
            return false;

        Date = today;
        Headshots = 0;
        Objectives = 0;
        Assists = 0;
        KnifeKills = 0;
        Completed = false;
        return true;
    }

    /// <summary>
    /// Records one gameplay event for <paramref name="utcNow"/>.
    /// Returns whether progress changed and whether this event completed all 4 objectives
    /// for the first time today.
    /// </summary>
    public (bool Changed, bool JustCompleted) RecordEvent(DailyQuestEvent ev, DateTime utcNow)
    {
        EnsureCurrentDay(utcNow);
        if (Completed)
            return (false, false);

        bool changed = false;
        switch (ev)
        {
            case DailyQuestEvent.HeadshotKill:
                if (Headshots < HeadshotsTarget) { Headshots++; changed = true; }
                break;
            case DailyQuestEvent.ObjectivePlantOrDefuse:
                if (Objectives < ObjectivesTarget) { Objectives++; changed = true; }
                break;
            case DailyQuestEvent.Assist:
                if (Assists < AssistsTarget) { Assists++; changed = true; }
                break;
            case DailyQuestEvent.KnifeKill:
                if (KnifeKills < KnifeKillsTarget) { KnifeKills++; changed = true; }
                break;
        }

        if (!changed)
            return (false, false);

        if (IsAllObjectivesDone)
        {
            Completed = true;
            return (true, true);
        }

        return (true, false);
    }

    public string SerializeProgress()
        => $"hs={Headshots};obj={Objectives};ast={Assists};knf={KnifeKills};done={(Completed ? 1 : 0)}";

    public static DailyQuestProgress Parse(string? date, string? rawProgress)
    {
        var p = new DailyQuestProgress { Date = (date ?? string.Empty).Trim() };
        if (string.IsNullOrWhiteSpace(rawProgress))
            return p;

        foreach (string part in rawProgress.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0 || eq >= part.Length - 1) continue;
            string key = part[..eq].Trim().ToLowerInvariant();
            if (!int.TryParse(part[(eq + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
                continue;
            val = Math.Max(0, val);
            switch (key)
            {
                case "hs": p.Headshots = Math.Min(val, HeadshotsTarget); break;
                case "obj": p.Objectives = Math.Min(val, ObjectivesTarget); break;
                case "ast": p.Assists = Math.Min(val, AssistsTarget); break;
                case "knf": p.KnifeKills = Math.Min(val, KnifeKillsTarget); break;
                case "done": p.Completed = val != 0; break;
            }
        }
        return p;
    }

    /// <summary>Formats compact chat status lines for <c>!quest</c>.</summary>
    public IReadOnlyList<string> FormatChatLines(int rewardXp, DateTime utcNow)
    {
        EnsureCurrentDay(utcNow);
        if (Completed)
            return [$"Daily Quest ({Date}): COMPLETED! Reward (+{rewardXp} XP) already claimed today. Resets at 00:00 UTC."];

        return
        [
            $"Daily Quest ({Date}, reward +{rewardXp} XP):",
            $"  Headshots: {Headshots}/{HeadshotsTarget} | Bomb Plant/Defuse: {Objectives}/{ObjectivesTarget} | Assists: {Assists}/{AssistsTarget} | Knife Kill: {KnifeKills}/{KnifeKillsTarget}"
        ];
    }

    /// <summary>
    /// Formats a round-start HTML center toast listing only the objectives that are still open,
    /// or returns null when today's quest is already completed.
    /// </summary>
    public string? FormatRoundStartToastHtml(int rewardXp, DateTime utcNow)
    {
        EnsureCurrentDay(utcNow);
        if (Completed || rewardXp <= 0)
            return null;

        var open = new List<string>(4);
        if (Headshots < HeadshotsTarget) open.Add($"Headshots {Headshots}/{HeadshotsTarget}");
        if (Objectives < ObjectivesTarget) open.Add($"Plant/Defuse {Objectives}/{ObjectivesTarget}");
        if (Assists < AssistsTarget) open.Add($"Assists {Assists}/{AssistsTarget}");
        if (KnifeKills < KnifeKillsTarget) open.Add($"Knife {KnifeKills}/{KnifeKillsTarget}");

        if (open.Count == 0)
            return null;

        return $"<font color='#ffd166'><b>DAILY QUEST (+{rewardXp} XP)</b></font>" +
               $"<br><font color='#e2e8f0'>{string.Join(" | ", open)}</font>";
    }
}
