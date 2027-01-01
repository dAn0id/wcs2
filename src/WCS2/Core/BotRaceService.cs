using CounterStrikeSharp.API.Core;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;

namespace WCS2.Core;

// Manages bot race assignment, starter level/skill allocation on spawn, and periodic ability activation.
public sealed class BotRaceService
{
    internal PerformanceProfiler? Profiler { get; init; }

    private WcsConfig _config;
    private readonly RaceRegistry _registry;
    private readonly ProgressionService _progression;
    private readonly Random _rng;
    private ISkillExecutionEngine? _engine;
    internal SkillWorld World { get; init; } = SkillWorld.Live;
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

    /// <summary>
    /// Removes races listed in <c>bot_excluded_races</c> (case-insensitive, surrounding
    /// whitespace ignored) from the bot random-race pool. Null/empty exclusion list
    /// returns the pool unchanged; excluding everything returns an empty pool, which
    /// the caller treats as "bot keeps its current race".
    /// </summary>
    public static List<RaceDefinition> FilterExcludedRaces(
        IEnumerable<RaceDefinition> races, IEnumerable<string>? excludedKeys)
    {
        var excluded = new HashSet<string>(
            (excludedKeys ?? Enumerable.Empty<string>())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim()),
            StringComparer.OrdinalIgnoreCase);
        if (excluded.Count == 0)
            return races.ToList();
        return races.Where(r => !excluded.Contains(r.Key)).ToList();
    }

    public void SetupBotOnSpawn(CCSPlayerController bot, PlayerSession session)
    {
        using var timing = Profiler?.Game("Bot.Spawn");
        if (!World.EntityValid(bot) || !World.IsBot(bot) || World.IsHltv(bot)) return;


        // Only randomize a bot's race once per round (never switch races mid-round on Phoenix/Reincarnation revives)
        if (_config.BotRandomRace && _registry.Races.Count > 0 && session.LastBotRandomizedRound != _roundCounter)
        {
            // Excluded races (bot_excluded_races) leave the pool before team/level
            // filtering, so the level fallback below can never re-admit one. If the
            // pool ends up empty the bot simply keeps its current race.
            var teamAllowed = FilterExcludedRaces(
                _registry.Races.Where(r => _progression.CheckTeamConstraintsForBot(bot, r)),
                _config.BotExcludedRaces);

            List<RaceDefinition> eligible;
            if (_config.BotIgnoreLevelRequirement)
            {
                eligible = teamAllowed;
            }
            else
            {
                int botTotalLevel = session.TotalLevel;
                eligible = teamAllowed
                    .Where(r => r.RequiredLevel <= botTotalLevel)
                    .ToList();

                if (eligible.Count == 0 && teamAllowed.Count > 0)
                {
                    // Fall back only to the lowest-requirement team-allowed race(s) rather than ignoring level gates
                    int minReq = teamAllowed.Min(r => r.RequiredLevel);
                    eligible = teamAllowed.Where(r => r.RequiredLevel == minReq).ToList();
                }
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
            int effectiveMax = Math.Max(1, activeRace.GetEffectiveMaxLevel());
            int cap = activeRace.MaxLevel > 0 ? Math.Min(activeRace.MaxLevel, effectiveMax) : effectiveMax;
            int targetLvl = Math.Min(Math.Max(1, cap), _rng.Next(4, 14));
            prog.Level = targetLvl;
            prog.Unused = targetLvl;
        }

        // Auto-spend bot skill points randomly (initial points + XP level-ups)
        AutoSpendBotSkills(session, activeRace);
        _progression.ApplyClanTag(bot, session);
    }

    // Distribute unspent points randomly across eligible skills; guard scales with unspent points so large banks finish
    private void AutoSpendBotSkills(PlayerSession session, RaceDefinition race)
    {
        var prog = session.CurrentProgress;
        int guard = Math.Max(100, session.UnusedPoints + 16);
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
        using var timing = Profiler?.Game("Bot.Abilities");
        float chance = float.IsFinite(_config.BotAbilityChance) ? Math.Clamp(_config.BotAbilityChance, 0f, 1f) : 0f;
        if (_engine == null || chance <= 0f) return;

        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || !World.IsBot(p) || World.IsHltv(p) || !World.PawnAlive(p)) continue;
            if (_rng.NextDouble() >= chance) continue;

            var session = _progression.GetTypedSession(p);
            if (session == null) continue;

            if (_rng.NextDouble() < 0.7)
                _engine.TryActivateUltimate(p, session);
            else
                _engine.TryActivateAbility(p, session);
        }
    }
}
