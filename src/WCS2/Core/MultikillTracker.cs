using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

// One streak per life. Ace eligibility uses distinct human opponents across the entire life.
internal sealed class MultikillTracker
{
    private sealed class Life
    {
        public readonly Queue<float> Kills = new();
        public readonly HashSet<int> Victims = new();
        public bool AnnouncedAce;
    }

    private readonly Dictionary<int, Life> _lives = new();
    private readonly Dictionary<int, CsTeam> _humans = new();
    private bool _stableRoster = true;

    public void Join(int slot, CsTeam team) => _humans[slot] = team;

    public void Leave(int slot)
    {
        _lives.Remove(slot);
        // Never shrink the required opponent set into an accidental ace.
        if (_humans.Remove(slot)) _stableRoster = false;
    }

    public void Reset()
    {
        _lives.Clear();
        _humans.Clear();
        _stableRoster = true;
    }

    public (int Xp, string? Label) Death(int victim, int attacker, bool enemy, bool botVictim,
        bool ffa, float now, int xp, int window, bool countBots)
    {
        _lives.Remove(victim);
        if (xp <= 0 || attacker == victim || !_humans.TryGetValue(attacker, out var team)) return default;
        if (!enemy)
        {
            _lives.Remove(attacker);
            return default;
        }
        if (botVictim && !countBots) return default;
        if (!_lives.TryGetValue(attacker, out var life))
            _lives[attacker] = life = new Life();
        while (life.Kills.TryPeek(out float time) && now - time > window)
            life.Kills.Dequeue();
        life.Kills.Enqueue(now);
        int count = life.Kills.Count;
        string? label = count switch
        {
            1 => null, 2 => "Double kill", 3 => "Triple kill", 4 => "Quad kill", _ => $"{count} kills"
        };
        if (!botVictim && life.Victims.Add(victim) && _stableRoster && !life.AnnouncedAce &&
            life.Victims.Count >= 5)
        {
            var enemies = _humans.Where(p => p.Key != attacker && (ffa || p.Value != team)).ToArray();
            if (enemies.Length >= 5 && enemies.All(p => life.Victims.Contains(p.Key)))
            {
                label = "Ace";
                life.AnnouncedAce = true;
            }
        }
        return (xp * Math.Min(count - 1, 5), label);
    }
}
