using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;

namespace WCS2;

public sealed partial class WcsPlugin
{
    private WeeklyCalendar? _weekly;
    private bool _weeklyRound;
    private readonly Dictionary<int, (PlayerSession Session, string Race, CsTeam Team)> _weeklyPlayers = new();

    private void WeeklyRoundStart(bool warmup)
    {
        _weeklyPlayers.Clear();
        _weeklyRound = !warmup;
        if (!_weeklyRound || _weekly?.Current == null) return;
        foreach (var p in Utilities.GetPlayers()) WeeklySpawn(p);
    }

    private PlayerSession? WeeklySession(CCSPlayerController player, int amount)
    {
        // Native fields require a valid controller. Session lookup can rebind a slot.
        if (!WeeklyEventRules.EligiblePlayer(_weeklyRound, amount, player,
                static p => p.IsValid, static p => p.IsBot, static p => p.IsHLTV, static p => p.Team))
            return null;
        return _progression.GetTypedSession(player) is { IsLoaded: true } s ? s : null;
    }

    private void WeeklySpawn(CCSPlayerController p)
    {
        if (WeeklySession(p, 1) is not { } s) return;
        s.Weekly.ResetLife();
        _weeklyPlayers[p.Slot] = (s, s.CurrentRaceKey, p.Team);
    }

    private void WeeklyRoundEnd(CsTeam winner, bool warmup)
    {
        if (_weeklyRound && !warmup && WeeklyEventRules.Playable(winner))
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (!p.IsValid || !_weeklyPlayers.TryGetValue(p.Slot, out var entry) ||
                    _progression.GetTypedSession(p) != entry.Session || entry.Team != p.Team ||
                    entry.Race != entry.Session.CurrentRaceKey) continue;
                foreach (string kind in WeeklyEventRules.RoundEndEvents(
                             _weeklyRound, warmup, winner, p.Team, p.PawnIsAlive))
                    WeeklyEvent(p, kind);
            }
        }
        _weeklyRound = false;
        _weeklyPlayers.Clear();
    }

    private void WeeklySkill(SkillContext ctx)
    {
        var opponent = WeeklyEventRules.SkillOpponent(ctx.Trigger) switch
        {
            WeeklyOpponent.Victim => ctx.Victim,
            WeeklyOpponent.Attacker => ctx.Attacker,
            _ => null
        };
        bool raceMatches = _weeklyRound && ctx.Skill != null && _weekly?.Current?.Race == ctx.Race.Key;
        if (!WeeklyEventRules.SkillCounts(_weeklyRound, ctx.Skill != null,
                raceMatches, ctx.Trigger, opponent != null) || ctx.Skill == null) return;
        WeeklyEvent(ctx.Owner, "skill:" + ctx.Skill.Key, victim: opponent);
    }

    internal void WeeklyEvent(CCSPlayerController? player, string kind, int amount = 1, CCSPlayerController? victim = null)
    {
        // Reading Current can generate and persist a draw. Check the session first.
        if (player == null || WeeklySession(player, amount) is not { } s ||
            !WeeklyEventRules.SessionCounts(s.IsLoaded, s.IsBot, s.SteamId) ||
            _weekly?.Current is not { } plan ||
            !WeeklyEventRules.TrackerActive(plan.Race == s.CurrentRaceKey, s.Weekly.Valid)) return;
        bool bots = _config.WeeklyCountBots ?? plan.CountBots;
        if (victim != null)
        {
            if (!victim.IsValid || !WeeklyEventRules.VictimCounts(true, victim.IsHLTV, victim.Slot == player.Slot,
                    victim.IsBot, bots, _config.FfaEnabled, !_config.FfaEnabled && player.Team == victim.Team)) return;
        }
        else if (!WeeklyEventRules.HasEligibleOpponent(bots, _config.FfaEnabled, player.Team,
                     _weeklyPlayers.Values.Select(x => (x.Session == s, x.Team)))) return;
        if (s.Weekly.Sync(plan)) s.IsDirty = true;
        int previous = s.Weekly.Completed;
        if (!s.Weekly.Record(plan, kind, amount, Server.CurrentTime)) return;
        s.IsDirty = true;
        if (s.Weekly.Completed > previous)
        {
            _progression.SaveSession(s);
            _effects.PrintChat(player, $"Weekly Challenge: {s.Weekly.Completed}/{plan.Tasks.Length} complete. Open !weekly to claim.");
        }
    }

    private void WeeklyDeath(CCSPlayerController? attacker, CCSPlayerController? victim, CCSPlayerController? assist,
        string weapon, bool headshot)
    {
        if (victim is not { IsValid: true }) return;
        _progression.GetTypedSession(victim)?.Weekly.ResetLife();
        if (attacker is not { IsValid: true } ||
            !WeeklyEventRules.DeathCounts(true, attacker.Slot == victim.Slot, _config.FfaEnabled,
                !_config.FfaEnabled && attacker.Team == victim.Team)) return;
        foreach (string kind in WeeklyEventRules.KillEvents(weapon, headshot))
            WeeklyEvent(attacker, kind, 1, victim);
        if (assist is { IsValid: true } && WeeklyEventRules.AssistCounts(true, assist.Slot == attacker.Slot))
            WeeklyEvent(assist, "assists", 1, victim);
    }
}

internal enum WeeklyOpponent { None, Victim, Attacker }

/// <summary>
/// Pure eligibility/event decisions for the weekly tracker, extracted from the
/// plugin glue above so they can be unit-tested without a CS2 server. The
/// plugin only supplies native reads (validity, team, slots) and performs the
/// side effects; every guard that decides whether progress counts lives here.
/// </summary>
internal static class WeeklyEventRules
{
    internal static bool Playable(CsTeam team) => team is CsTeam.Terrorist or CsTeam.CounterTerrorist;

    internal static bool EligiblePlayer<T>(bool roundActive, int amount, T player,
        Func<T, bool> valid, Func<T, bool> bot, Func<T, bool> hltv, Func<T, CsTeam> team)
        => roundActive && amount > 0 && valid(player) && !bot(player) && !hltv(player) && Playable(team(player));

    /// <summary>Events a snapshotted player earns at round end, in award order.</summary>
    internal static IReadOnlyList<string> RoundEndEvents(bool roundActive, bool warmup,
        CsTeam winner, CsTeam team, bool alive)
    {
        if (!roundActive || warmup || !Playable(winner)) return [];
        List<string> events = ["rounds"];
        if (winner == team) events.Add("wins");
        if (winner == team && alive) events.Add("win_alive");
        if (alive) events.Add("survived");
        return events;
    }

    /// <summary>Whose eligibility a skill trigger is judged against.</summary>
    internal static WeeklyOpponent SkillOpponent(SkillTrigger trigger) => trigger switch
    {
        SkillTrigger.PlayerAttacker or SkillTrigger.PlayerKill => WeeklyOpponent.Victim,
        SkillTrigger.PlayerVictim or SkillTrigger.PlayerDeath => WeeklyOpponent.Attacker,
        _ => WeeklyOpponent.None
    };

    internal static bool SkillCounts(bool roundActive, bool hasSkill, bool raceMatches,
        SkillTrigger trigger, bool hasOpponent)
        => roundActive && hasSkill && raceMatches &&
           (hasOpponent || trigger is SkillTrigger.PlayerAbility or SkillTrigger.PlayerUltimate);

    internal static bool SessionCounts(bool loaded, bool sessionBot, ulong steamId)
        => loaded && !sessionBot && steamId > 0;

    internal static bool TrackerActive(bool raceMatches, bool bookValid) => raceMatches && bookValid;

    /// <summary>Whether an event against a concrete victim may count.</summary>
    internal static bool VictimCounts(bool valid, bool hltv, bool sameSlot, bool bot,
        bool countBots, bool ffa, bool sameTeam)
        => valid && !hltv && !sameSlot && (!bot || countBots) && (ffa || !sameTeam);

    /// <summary>
    /// Victim-less events (rounds, plants, ability skills, ...) only count when
    /// bots count anyway or another snapshotted opponent is actually present,
    /// so an empty/team-only server cannot farm them.
    /// </summary>
    internal static bool HasEligibleOpponent(bool countBots, bool ffa, CsTeam playerTeam,
        IEnumerable<(bool IsSelf, CsTeam Team)> snapshot)
        => countBots || snapshot.Any(x => !x.IsSelf && (ffa || x.Team != playerTeam));

    internal static bool DeathCounts(bool attackerValid, bool sameSlot, bool ffa, bool sameTeam)
        => attackerValid && !sameSlot && (ffa || !sameTeam);

    /// <summary>Kill-derived events for one death, in award order.</summary>
    internal static IReadOnlyList<string> KillEvents(string weapon, bool headshot)
    {
        List<string> events = ["kills"];
        if (headshot) events.Add("headshots");
        if (weapon.Contains("knife") || weapon.Contains("bayonet")) events.Add("knife");
        if (weapon == "hegrenade") events.Add("grenade");
        return events;
    }

    internal static bool AssistCounts(bool valid, bool sameAsAttacker) => valid && !sameAsAttacker;
}
