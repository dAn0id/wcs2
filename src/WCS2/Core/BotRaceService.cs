using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Core;

// Manages bot race assignment, starter level/skill allocation on spawn, and periodic ability activation.
public sealed class BotRaceService
{
    private WcsConfig _config;
    private readonly RaceRegistry _registry;
    private readonly ProgressionService _progression;
    private readonly Random _rng;
    private ISkillExecutionEngine? _engine;
    private int _roundCounter;

    public BotRaceService(WcsConfig config, RaceRegistry registry, ProgressionService progression, Random rng)
    {
        _config = config;
        _registry = registry;
        _progression = progression;
        _rng = rng;
    }

    public void UpdateConfig(WcsConfig config) => _config = config;

    public void BindEngine(ISkillExecutionEngine engine) => _engine = engine;

    public void OnRoundStart() => _roundCounter++;

    public void SetupBotOnSpawn(CCSPlayerController bot, PlayerSession session)
    {
        if (!bot.IsValid || !bot.IsBot || bot.IsHLTV) return;

        // Only randomize a bot's race once per round (never switch races mid-round on Phoenix/Reincarnation revives)
        if (_config.BotRandomRace && _registry.Races.Count > 0 && session.LastBotRandomizedRound != _roundCounter)
        {
            // Prefer races matching both level and team constraints; fall back to team-only if none qualify
            var eligible = _registry.Races
                .Where(r => (_config.BotIgnoreLevelRequirement || r.RequiredLevel == 0)
                            && _progression.CheckTeamConstraintsForBot(bot, r))
                .ToList();

            if (eligible.Count == 0)
            {
                eligible = _registry.Races
                    .Where(r => _progression.CheckTeamConstraintsForBot(bot, r))
                    .ToList();
            }

            if (eligible.Count > 0)
            {
                var pick = eligible[_rng.Next(eligible.Count)];
                bool changed = !session.CurrentRaceKey.Equals(pick.Key, StringComparison.OrdinalIgnoreCase);
                session.CurrentRaceKey = pick.Key;
                session.LastBotRandomizedRound = _roundCounter;
                if (changed)
                    session.ResetAllCooldowns();
            }
        }

        // Resolve the active race (falling back to default if removed by hot-reload) and ensure progress exists
        var activeRace = _registry.GetRace(session.CurrentRaceKey) ?? _registry.GetDefaultRace(_config.DefaultRace);
        if (activeRace == null) return;
        session.CurrentRaceKey = activeRace.Key;
        var prog = session.GetOrCreateRaceProgress(activeRace.Key);

        // Give bots reasonable skill levels so bot fights showcase WCS abilities (works even when BotRandomRace == false)
        if (prog.Level <= 1 && prog.Skills.Count == 0)
        {
            int skillSumCap = Math.Max(4, activeRace.ComputedMaxLevel);
            int cap = activeRace.MaxLevel > 0 ? Math.Min(activeRace.MaxLevel, skillSumCap) : skillSumCap;
            int targetLvl = Math.Min(cap, _rng.Next(4, 14));
            prog.Level = targetLvl;
            prog.Unused = targetLvl;
        }

        // Auto-spend bot skill points randomly (initial points + XP level-ups)
        AutoSpendBotSkills(session, activeRace);
        _progression.ApplyClanTag(bot, session);
    }

    // Distribute unspent points randomly across eligible skills; guard caps iterations if points remain unspendable
    private void AutoSpendBotSkills(PlayerSession session, RaceDefinition race)
    {
        var prog = session.CurrentProgress;
        int guard = 100;
        while (prog.Unused > 0 && guard-- > 0)
        {
            var upgradable = race.Skills
                .Where(s => session.GetSkillLevel(s.Key) < s.MaxLevel && prog.Level >= s.RequiredLevel)
                .ToList();
            if (upgradable.Count == 0) break;
            var s = upgradable[_rng.Next(upgradable.Count)];
            prog.Unused--;
            session.SetSkillLevel(s.Key, session.GetSkillLevel(s.Key) + 1);
        }
    }

    // Periodically rolls alive bots to trigger their ultimate (70%) or secondary ability (30%)
    public void TryTriggerBotAbilities()
    {
        if (_engine == null || _config.BotAbilityChance <= 0f) return;

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.IsBot || p.IsHLTV || !p.PawnIsAlive) continue;
            if (_rng.NextDouble() > _config.BotAbilityChance) continue;

            var session = _progression.GetTypedSession(p);
            if (session == null) continue;

            if (_rng.NextDouble() < 0.7)
                _engine.TryActivateUltimate(p, session);
            else
                _engine.TryActivateAbility(p, session);
        }
    }
}
