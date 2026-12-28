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

    private void WeeklySpawn(CCSPlayerController p)
    {
        if (!_weeklyRound || !p.IsValid || p.IsBot || p.IsHLTV || p.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) return;
        if (_progression.GetTypedSession(p) is not { IsLoaded: true } s) return;
        s.Weekly.ResetLife();
        _weeklyPlayers[p.Slot] = (s, s.CurrentRaceKey, p.Team);
    }

    private void WeeklyRoundEnd(CsTeam winner, bool warmup)
    {
        if (_weeklyRound && !warmup && winner is CsTeam.Terrorist or CsTeam.CounterTerrorist)
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (!p.IsValid || !_weeklyPlayers.TryGetValue(p.Slot, out var entry) ||
                    _progression.GetTypedSession(p) != entry.Session || entry.Team != p.Team ||
                    entry.Race != entry.Session.CurrentRaceKey) continue;
                WeeklyEvent(p, "rounds");
                if (winner == p.Team) WeeklyEvent(p, "wins");
                if (winner == p.Team && p.PawnIsAlive) WeeklyEvent(p, "win_alive");
                if (p.PawnIsAlive) WeeklyEvent(p, "survived");
            }
        }
        _weeklyRound = false;
        _weeklyPlayers.Clear();
    }

    private void WeeklySkill(SkillContext ctx)
    {
        if (!_weeklyRound || ctx.Skill == null || _weekly?.Current?.Race != ctx.Race.Key) return;
        var opponent = ctx.Trigger switch
        {
            SkillTrigger.PlayerAttacker or SkillTrigger.PlayerKill => ctx.Victim,
            SkillTrigger.PlayerVictim or SkillTrigger.PlayerDeath => ctx.Attacker,
            _ => null
        };
        if (opponent == null && ctx.Trigger is not (SkillTrigger.PlayerAbility or SkillTrigger.PlayerUltimate)) return;
        WeeklyEvent(ctx.Owner, "skill:" + ctx.Skill.Key, victim: opponent);
    }

    internal void WeeklyEvent(CCSPlayerController? player, string kind, int amount = 1, CCSPlayerController? victim = null)
    {
        if (!_weeklyRound || amount <= 0 || player is not { IsValid: true, IsBot: false, IsHLTV: false } ||
            player.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist) ||
            _progression.GetTypedSession(player) is not { IsLoaded: true, IsBot: false, SteamId: > 0 } s ||
            _weekly?.Current is not { } plan || plan.Race != s.CurrentRaceKey || !s.Weekly.Valid) return;
        bool bots = _config.WeeklyCountBots ?? plan.CountBots;
        if (victim != null)
        {
            if (!victim.IsValid || victim.IsHLTV || victim.Slot == player.Slot || (victim.IsBot && !bots) ||
                (!_config.FfaEnabled && player.Team == victim.Team)) return;
        }
        else if (!bots && !_weeklyPlayers.Values.Any(x => x.Session != s && (_config.FfaEnabled || x.Team != player.Team))) return;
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
        if (attacker is not { IsValid: true } || attacker.Slot == victim.Slot ||
            (!_config.FfaEnabled && attacker.Team == victim.Team)) return;
        WeeklyEvent(attacker, "kills", 1, victim);
        if (headshot) WeeklyEvent(attacker, "headshots", 1, victim);
        if (weapon.Contains("knife") || weapon.Contains("bayonet")) WeeklyEvent(attacker, "knife", 1, victim);
        if (weapon == "hegrenade") WeeklyEvent(attacker, "grenade", 1, victim);
        if (assist is { IsValid: true } && assist.Slot != attacker.Slot) WeeklyEvent(assist, "assists", 1, victim);
    }
}
