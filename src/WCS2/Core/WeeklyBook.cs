using System.Text.Json;
using System.Text.Json.Serialization;
using WCS2.Config;

namespace WCS2.Core;

internal sealed record WeeklyResult(DateOnly Start, string Race, int Completed, int Total, bool Won);

// Serialized alongside the player and dirty races in the same SQLite transaction.
internal sealed class WeeklyBook
{
    public DateOnly Start { get; set; }
    public int Revision { get; set; }
    public string Race { get; set; } = "";
    public int[] Counts { get; set; } = [];
    public int Claimed { get; set; }
    public bool BonusClaimed { get; set; }
    public int Rerolled { get; set; } = -1;
    public string? Replacement { get; set; }
    public int Points { get; set; }
    public int Streak { get; set; }
    public int Wins { get; set; }
    public bool Won { get; set; }
    public List<WeeklyResult> History { get; set; } = [];
    [JsonIgnore] internal int Completed { get; private set; }
    public int Best { get; set; }
    private readonly Queue<float> _kills = new();
    private string? _invalid;
    internal bool Valid => _invalid == null;

    internal static WeeklyBook Parse(string? json)
    {
        if (string.IsNullOrEmpty(json)) return new();
        try
        {
            if (JsonSerializer.Deserialize<WeeklyBook>(json) is { Counts.Length: <= 6, History: not null } b)
                return b;
        }
        catch (JsonException) { }
        // Never unlock already paid rewards by silently resetting an unreadable ledger.
        return new() { _invalid = json };
    }

    internal string Serialize() => _invalid ?? (Start == default ? "" : JsonSerializer.Serialize(this));
    internal void ResetLife() => _kills.Clear();
    internal bool Paid(int index) => (Claimed & (1 << index)) != 0;
    internal WeeklyTask TaskAt(WeeklyPlan plan, int index) => index == Rerolled &&
        plan.Reserves.FirstOrDefault(x => x.Id == Replacement) is { } alternative
        ? alternative with { Reward = plan.Tasks[index].Reward } : plan.Tasks[index];
    internal bool Done(WeeklyPlan plan, int i) => Counts[i] >= TaskAt(plan, i).Goal;
    internal bool Claimable(WeeklyPlan plan, int i) => Done(plan, i) && !Paid(i);
    internal bool BonusReady(WeeklyPlan plan) => Completed >= plan.Required && !BonusClaimed;
    internal WeeklyResult Result => new(Start, Race, Best, Counts.Length, Won);

    internal bool Sync(WeeklyPlan plan)
    {
        bool changed = Start != plan.Start || Revision != plan.Revision || Race != plan.Race || Counts.Length != plan.Tasks.Length;
        if (changed)
        {
            if (Start != plan.Start)
            {
                if (Start != default) History = History.Prepend(Result).Take(5).ToList();
                if (!Won || Start.AddDays(7) != plan.Start) Streak = 0;
                Won = BonusClaimed = false;
                Claimed = 0;
                Start = plan.Start;
            }
            // Admin redraws replace objectives, never the week's payout ledger.
            Race = plan.Race;
            Revision = plan.Revision;
            Counts = new int[plan.Tasks.Length];
            Best = 0;
            Rerolled = -1;
            Replacement = null;
            ResetLife();
        }
        Completed = 0;
        for (int i = 0; i < Counts.Length; i++)
        {
            if (Paid(i)) Counts[i] = TaskAt(plan, i).Goal;
            if (Done(plan, i)) Completed++;
        }
        Best = Math.Max(Completed, Best);
        return changed;
    }

    internal bool Reroll(WeeklyPlan plan, int i, ulong steamId)
    {
        if (Rerolled >= 0 || plan.Reserves.Length == 0 || (uint)i >= Counts.Length || Done(plan, i)) return false;
        Replacement = plan.Reserves[(int)(steamId % (ulong)plan.Reserves.Length)].Id;
        Rerolled = i;
        Counts[i] = 0;
        ResetLife();
        return true;
    }

    internal bool Record(WeeklyPlan plan, string kind, int amount = 1, float now = 0)
    {
        if (amount <= 0) return false;
        if (kind == "kills")
        {
            while (_kills.TryPeek(out float time) && (time > now || now - time > plan.WindowSeconds)) _kills.Dequeue();
            _kills.Enqueue(now);
        }
        bool changed = false;
        for (int i = 0; i < Counts.Length; i++)
        {
            var task = TaskAt(plan, i);
            if (Counts[i] >= task.Goal) continue;
            int threshold = task.Event switch { "double" => 2, "triple" => 3, "quad" => 4, _ => 0 };
            bool matches = kind == task.Event || (task.Event == "bomb" && kind is "plants" or "defuses");
            if (threshold == 0 ? !matches : kind != "kills" || _kills.Count != threshold) continue;
            Counts[i] += Math.Min(task.Goal - Counts[i], amount);
            changed = true;
            if (Counts[i] == task.Goal) Completed++;
        }
        Best = Math.Max(Best, Completed);
        if (!Won && Completed >= plan.Required)
        {
            Won = true;
            Wins++;
            Streak++;
        }
        return changed;
    }

    // -1 claims all, index 6 is reserved for the completion bonus.
    internal List<string> Claim(WeeklyPlan plan, int slot, PlayerSession s, RaceDefinition race, WcsConfig config)
    {
        List<string> receipts = [];
        if (!Valid || s.Weekly != this || !s.IsLoaded || s.IsBot || s.SteamId == 0 ||
            plan.Start != Start || plan.Revision != Revision || race.Key != Race) return receipts;
        for (int i = 0; i <= 6; i++)
        {
            if (slot != -1 && slot != i) continue;
            if (i == 6 ? !BonusReady(plan) : i >= Counts.Length || !Claimable(plan, i)) continue;
            var reward = i == 6 ? plan.Bonus : TaskAt(plan, i).Reward;
            int xp = 0;
            if (reward.Xp > 0)
            {
                var progress = s.GetOrCreateRaceProgress(race.Key);
                xp = ProgressionService.ApplyXp(s, race.MaxLevel, reward.Xp, 1, false, config, progress).Total;
            }
            int cap = config.RestedXpPoolCap > 0 ? Math.Max(s.RestedXp, config.RestedXpPoolCap) : int.MaxValue;
            int rested = Math.Min(cap - s.RestedXp, reward.Rested + reward.Xp - xp);
            int bank = Math.Min(int.MaxValue - s.BankLevel, reward.Bank);
            int points = Math.Min(int.MaxValue - Points, reward.Points);
            if (xp + rested + bank + points == 0) continue;
            s.RestedXp += rested;
            s.BankLevel += bank;
            Points += points;
            if (i == 6) BonusClaimed = true;
            else Claimed |= 1 << i;
            s.IsDirty = true;
            receipts.Add(new WeeklyReward(xp, rested, bank, points).Label);
        }
        return receipts;
    }
}
