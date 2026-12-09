using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills.CustomHandlers;
using WCS2.Skills.Primitives;

namespace WCS2.Skills;

public sealed class SkillExecutionEngine : ISkillExecutionEngine
{
    private readonly ISkillServices _services;
    private readonly ISkillServices _quietServices;
    private readonly RoundTracker _roundTracker = new();
    private readonly EvasionHistory _evasionHistory = new();
    private readonly Dictionary<string, ISkillPrimitive> _primitives = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISkillHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);

    private readonly BloodMagePhoenixHandler _phoenixHandler;
    private readonly ShadowHunterWardHandler _wardHandler;
    private readonly SuccubusSkullsHandler _succubusHandler;
    private readonly DefiladedDestructorHandler _destructorHandler;

    public SkillExecutionEngine(ISkillServices services)
    {
        _services = services;
        _quietServices = new QuietSkillServices(services);

        // Register all composable Phase 1 skill primitives
        RegisterPrimitive(new HealthPrimitive());
        RegisterPrimitive(new SpeedPrimitive());
        RegisterPrimitive(new GravityPrimitive());
        RegisterPrimitive(new LongjumpPrimitive());
        RegisterPrimitive(new InvisibilityPrimitive());
        RegisterPrimitive(new EvasionPrimitive(_evasionHistory, _roundTracker));
        RegisterPrimitive(new DamageAbsorbPrimitive());
        RegisterPrimitive(new UltimateImmunityPrimitive());
        RegisterPrimitive(new BurnImmunityPrimitive());
        RegisterPrimitive(new FreezeImmunityPrimitive());
        RegisterPrimitive(new SilentFootstepsPrimitive());
        RegisterPrimitive(new FallDmgImmunityPrimitive());
        RegisterPrimitive(new RegenPrimitive(_roundTracker));
        RegisterPrimitive(new SetUltimateCooldownPrimitive());
        RegisterPrimitive(new GiveLevelsPrimitive());
        RegisterPrimitive(new PlayerScalePrimitive());
        RegisterPrimitive(new InfiniteAmmoPrimitive());
        RegisterPrimitive(new AuraPrimitive(_roundTracker));
        RegisterPrimitive(new ArchonPrimitive(_roundTracker));

        RegisterPrimitive(new BonusDamagePrimitive());
        RegisterPrimitive(new ReflectDamagePrimitive());
        RegisterPrimitive(new VampiricPrimitive());
        RegisterPrimitive(new AoEDamagePrimitive());
        RegisterPrimitive(new BurnDotPrimitive(_roundTracker));
        RegisterPrimitive(new StealCashPrimitive());
        RegisterPrimitive(new CashToHealthPrimitive());
        RegisterPrimitive(new RandomEnemyDrainPrimitive());
        RegisterPrimitive(new CheatDeathPrimitive());
        RegisterPrimitive(new SplashDamagePrimitive());
        RegisterPrimitive(new AimExplosionPrimitive());

        RegisterPrimitive(new FreezePrimitive());
        RegisterPrimitive(new AoEFreezePrimitive());
        RegisterPrimitive(new PushPrimitive());
        RegisterPrimitive(new TeleportPrimitive());
        RegisterPrimitive(new TeleportDashPrimitive());
        RegisterPrimitive(new AirDashPrimitive());
        RegisterPrimitive(new RespawnPrimitive(_roundTracker));
        RegisterPrimitive(new ReviveTeammatePrimitive(_roundTracker));
        RegisterPrimitive(new ShakePrimitive());
        RegisterPrimitive(new FadePrimitive());
        RegisterPrimitive(new RewindPrimitive());
        RegisterPrimitive(new VortexPrimitive(_roundTracker));
        RegisterPrimitive(new ShadowStepPrimitive());

        RegisterPrimitive(new GiveWeaponPrimitive());
        RegisterPrimitive(new DropWeaponPrimitive());
        RegisterPrimitive(new SetClipAmmoPrimitive());
        RegisterPrimitive(new InstantRestockPrimitive(_roundTracker));
        RegisterPrimitive(new ExplosiveMolotovPrimitive());
        RegisterPrimitive(new BeamPrimitive());
        RegisterPrimitive(new BeamRingPrimitive());
        RegisterPrimitive(new SoundPrimitive());
        RegisterPrimitive(new MessagePrimitive());

        // Register all bespoke Phase 1 custom handlers
        _phoenixHandler = new BloodMagePhoenixHandler(_roundTracker);
        _wardHandler = new ShadowHunterWardHandler(_roundTracker, _services.Sessions);
        _succubusHandler = new SuccubusSkullsHandler(_services.Sessions);
        _destructorHandler = new DefiladedDestructorHandler(_roundTracker, _services.Sessions);

        RegisterHandler(new ArchmageLiftOffHandler());
        RegisterHandler(_phoenixHandler);
        RegisterHandler(_wardHandler);
        RegisterHandler(new WardenRestorationHandler());
        RegisterHandler(_succubusHandler);
        RegisterHandler(_destructorHandler);
    }

    public IReadOnlyCollection<string> RegisteredPrimitives => _primitives.Keys;
    public IReadOnlyCollection<string> RegisteredHandlers => _handlers.Keys;

    private void RegisterPrimitive(ISkillPrimitive primitive)
    {
        _primitives[primitive.Type] = primitive;
    }

    private void RegisterHandler(ISkillHandler handler)
    {
        _handlers[handler.Key] = handler;
    }

    public void TriggerEvent(SkillTrigger trigger, SkillContext ctx)
    {
        if (!SkillHelpers.IsValidPlayer(ctx.Owner))
            return;

        // On PlayerVictim pre-damage: process passive evasion, damage absorption, and Spiked Carapace reflection
        if (trigger == SkillTrigger.PlayerVictim)
        {
            if (ctx.OwnerSession.SkillsDisabled)
                return;

            // Avoid friendly fire & self-damage procs unless FFA enabled
            if (ctx.Attacker != null && !IsValidCombatPair(ctx.Attacker, ctx.Owner))
                return;

            if (!ctx.IsLethalSavePhase && ProcessVictimPassives(ctx))
                return; // Damage was completely evaded — skip victim skills
        }

        if (trigger == SkillTrigger.PlayerAttacker)
        {
            if (ctx.OwnerSession.SkillsDisabled || ctx.IsSkillDamage)
                return;

            if (!SkillHelpers.IsAlive(ctx.Owner) || !SkillHelpers.IsAlive(ctx.Victim))
                return;

            if (!IsValidCombatPair(ctx.Owner, ctx.Victim!))
                return;
        }

        if (trigger == SkillTrigger.PlayerKill)
        {
            if (ctx.Victim == null || !IsValidCombatPair(ctx.Owner, ctx.Victim))
                return;
        }

        if (trigger == SkillTrigger.PlayerVictim && ctx.IsSkillDamage)
        {
            // Prevent infinite reflection loops on skill-sourced damage
            return;
        }

        if (trigger == SkillTrigger.PlayerSpawn && !SkillHelpers.IsAlive(ctx.Owner))
            return;

        // Suppress per-skill chat spam during PlayerSpawn; active skills are collected into ctx.SpawnSummaryEntries
        var execCtx = trigger == SkillTrigger.PlayerSpawn
            ? new SkillContext
            {
                Services = _quietServices,
                Owner = ctx.Owner,
                OwnerSession = ctx.OwnerSession,
                Race = ctx.Race,
                Trigger = trigger,
                SpawnSummaryEntries = ctx.SpawnSummaryEntries
            }
            : ctx;

        if (trigger == SkillTrigger.PlayerDeath)
        {
            // Save evasion count in engine-owned history so ResetTransientState doesn't wipe it before next spawn
            int evaded = _services.State.GetCustomData<int>(ctx.Owner, SkillStateKeys.EvasionCount);
            _evasionHistory.Record(ctx.Owner, ctx.OwnerSession, evaded);
        }

        // Execute matching skills on the owner's active race
        if (!execCtx.OwnerSession.SkillsDisabled || trigger == SkillTrigger.PlayerDeath)
        {
            foreach (var skill in execCtx.Race.Skills)
            {
                if (skill.Trigger != trigger)
                    continue;

                if (trigger == SkillTrigger.PlayerVictim)
                {
                    bool isLethalSaveSkill = skill.Actions.Any(a =>
                        string.Equals(a.Type, "cheat_death", StringComparison.OrdinalIgnoreCase));
                    if (execCtx.IsLethalSavePhase != isLethalSaveSkill)
                        continue;
                }

                int level = execCtx.OwnerSession.GetSkillLevel(skill.Key);
                if (level <= 0)
                    continue;

                // Weapon filter check (e.g. knife, hegrenade)
                if (skill.Weapons.Count > 0 && !SkillHelpers.MatchesWeaponFilter(_services.Weapons, skill.Weapons, execCtx.WeaponName))
                    continue;

                // Cooldown check
                if (execCtx.OwnerSession.IsOnCooldown(skill.Key, out _))
                    continue;

                // Prepare context for this skill
                execCtx.Skill = skill;
                execCtx.SkillLevel = level;
                execCtx.Activated = true;

                // Resolve custom handler (if configured)
                ISkillHandler? handler = null;
                if (!string.IsNullOrWhiteSpace(skill.CustomHandler))
                    _handlers.TryGetValue(skill.CustomHandler, out handler);

                // Chance roll (skip if custom handler explicitly manages its own chance/state guard)
                if (handler is not IHandlesOwnChance)
                {
                    float chance = skill.GetChance(level);
                    if (!SkillHelpers.RollChance(_services.Rng, chance))
                        continue;
                }

                if (handler != null)
                {
                    handler.Execute(execCtx);
                }
                else
                {
                    ExecuteActionList(execCtx, skill.Actions);
                }

                if (trigger == SkillTrigger.PlayerSpawn && execCtx.Activated && execCtx.SpawnSummaryEntries != null)
                {
                    string summary = FormatSpawnSkillSummary(skill, level);
                    if (!string.IsNullOrEmpty(summary))
                        execCtx.SpawnSummaryEntries.Add(summary);
                }

                float cd = skill.GetCooldown(level);
                if (cd > 0f && execCtx.Activated)
                {
                    execCtx.OwnerSession.SetCooldown(skill.Key, cd);
                }

                if (trigger == SkillTrigger.PlayerVictim && execCtx.CancelDamage)
                    break;
            }
        }

        // Execute owned event-driven shop items (e.g. PlayerAttacker / PlayerVictim / PlayerKill / PlayerDeath)
        if (trigger != SkillTrigger.PlayerSpawn
            && trigger != SkillTrigger.PlayerBuy
            && !ctx.OwnerSession.SkillsDisabled
            && ctx.OwnerSession.ActiveItems.Count > 0
            && !(trigger == SkillTrigger.PlayerVictim && (ctx.IsLethalSavePhase || ctx.CancelDamage)))
        {
            foreach (var (itemKey, count) in ctx.OwnerSession.ActiveItems)
            {
                if (count <= 0) continue;
                var item = _services.Sessions.GetItem(itemKey);
                if (item == null || item.Trigger != trigger || item.Actions.Count == 0) continue;

                ctx.Skill = null;
                ctx.SkillLevel = 1;
                for (int i = 0; i < count; i++)
                {
                    if (!SkillHelpers.RollChance(_services.Rng, item.Chance))
                        continue;
                    ctx.Activated = true;
                    ExecuteActionList(ctx, item.Actions);
                    if (trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage)
                        break;
                }
                if (trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage)
                    break;
            }
        }

        // Global Blood Mage Phoenix team revival check on EVERY player death (regardless of victim's race)
        if (trigger == SkillTrigger.PlayerDeath)
        {
            _phoenixHandler.TryConsumeTeamPhoenix(ctx);
        }
    }

    public void TriggerRaceLifecycleActions(SkillTrigger trigger, CCSPlayerController player, IPlayerSession session, RaceDefinition race)
    {
        if (!SkillHelpers.IsValidPlayer(player))
            return;

        if (trigger == SkillTrigger.PlayerSpawn)
        {
            if (!SkillHelpers.IsAlive(player))
                return;

            // Enforce declarative weapon allowlist / denylist
            if (race.AllowedWeapons.Count > 0)
            {
                _services.Weapons.RestrictAllExcept(player, race.AllowedWeapons);
            }
            else if (race.RestrictedWeapons.Count > 0)
            {
                _services.Weapons.RestrictWeapons(player, race.RestrictedWeapons);
            }

            // Ensure Shadow Hunter Serpent Ward charges initialize on spawn even if custom_handler is only on skill
            if (race.Skills.Any(s => string.Equals(s.CustomHandler, _wardHandler.Key, StringComparison.OrdinalIgnoreCase))
                && !string.Equals(race.CustomHandler, _wardHandler.Key, StringComparison.OrdinalIgnoreCase))
            {
                int charges = ShadowHunterWardHandler.ResolveConfiguredCharges(race, session);
                _wardHandler.InitializeSpawnCharges(player, _services, charges);
            }
        }
        else if (trigger == SkillTrigger.PlayerRoundEnd && SkillHelpers.IsAlive(player))
        {
            // Record round evasion count for survivors as well so next spawn reflects their actual round
            int evaded = _services.State.GetCustomData<int>(player, SkillStateKeys.EvasionCount);
            _evasionHistory.Record(player, session, evaded);
        }

        var actions = trigger switch
        {
            SkillTrigger.PlayerSpawn => race.SpawnActions,
            SkillTrigger.PlayerDeath => race.DeathActions,
            SkillTrigger.PlayerRoundStart => race.RoundStartActions,
            SkillTrigger.PlayerRoundEnd => race.RoundEndActions,
            _ => null
        };

        var ctx = new SkillContext
        {
            Services = trigger == SkillTrigger.PlayerSpawn ? _quietServices : _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = null,
            SkillLevel = 1,
            Trigger = trigger
        };

        if (actions is { Count: > 0 })
        {
            ExecuteActionList(ctx, actions);
        }

        if (!string.IsNullOrWhiteSpace(race.CustomHandler) && _handlers.TryGetValue(race.CustomHandler, out var raceHandler))
        {
            raceHandler.Execute(ctx);
        }
        else if (race.Skills.Any(s => string.Equals(s.CustomHandler, _succubusHandler.Key, StringComparison.OrdinalIgnoreCase)))
        {
            // Safety fallback: ensure Succubus Hunter spawn skull status & 33% death skull loss run
            if (trigger == SkillTrigger.PlayerSpawn)
                _succubusHandler.HandleRaceSpawn(ctx);
            else if (trigger == SkillTrigger.PlayerDeath)
                _succubusHandler.HandleRaceDeath(ctx);
        }
    }

    public void ExecuteItemActions(CCSPlayerController player, IPlayerSession session, ItemDefinition item, bool suppressChat = false)
    {
        if (!SkillHelpers.IsValidPlayer(player))
            return;

        if (item.BuyMode == ItemBuyMode.AliveOnly && !SkillHelpers.IsAlive(player))
            return;

        var race = _services.Sessions.GetRace(session.CurrentRaceKey) ?? new RaceDefinition
        {
            Key = session.CurrentRaceKey,
            Name = session.CurrentRaceKey
        };

        var ctx = new SkillContext
        {
            Services = suppressChat ? _quietServices : _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = null,
            SkillLevel = 1,
            Trigger = item.Trigger
        };

        ExecuteActionList(ctx, item.Actions);
    }

    public bool TryActivateUltimate(CCSPlayerController player, IPlayerSession session)
        => TryActivateActiveSkill(player, session, SkillTrigger.PlayerUltimate, "ultimate");

    public bool TryActivateAbility(CCSPlayerController player, IPlayerSession session)
        => TryActivateActiveSkill(player, session, SkillTrigger.PlayerAbility, "ability");

    private bool UseInfoboxUltimateNotifications(IPlayerSession session)
    {
        string pref = session.UltimateNotifications;
        if (string.Equals(pref, "infobox", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(pref, "chat", StringComparison.OrdinalIgnoreCase))
            return false;
        return !string.Equals(_services.Config.UltimateNotifications, "chat", StringComparison.OrdinalIgnoreCase);
    }

    private void NotifyActiveSkill(CCSPlayerController player, IPlayerSession session, string message, string? soundEvent = null)
    {
        if (!SkillHelpers.IsValidPlayer(player) || player.IsBot)
            return;

        if (UseInfoboxUltimateNotifications(session))
        {
            _services.Effects.PrintCenter(player, message);
            if (session.UltimateSounds && !string.IsNullOrEmpty(soundEvent))
                _services.Effects.PlaySound(player, soundEvent);
        }
        else
        {
            _services.Effects.PrintChat(player, message);
        }
    }

    private void ScheduleCooldownReadyNotification(CCSPlayerController player, IPlayerSession session, SkillDefinition skill, float cooldown)
    {
        if (player.IsBot || cooldown <= 0f)
            return;

        int slot = player.Slot;
        ulong steamId = player.SteamID;
        string raceKey = session.CurrentRaceKey;
        string skillKey = skill.Key;
        string skillName = skill.Name;
        int capturedRound = _roundTracker.CurrentRoundId;
        string tag = $"cd_ready_{skillKey}";

        _services.State.CancelPlayerTimers(player, tag);
        _services.State.SchedulePlayerTimer(player, cooldown, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                return;

            var live = Utilities.GetPlayerFromSlot(slot);
            if (!SkillHelpers.IsAlive(live) || live!.IsBot || live.SteamID != steamId)
                return;

            var liveSession = _services.Sessions.GetSession(live);
            if (liveSession == null
                || !liveSession.CurrentRaceKey.Equals(raceKey, StringComparison.OrdinalIgnoreCase)
                || liveSession.GetSkillLevel(skillKey) <= 0)
                return;

            if (liveSession.IsOnCooldown(skillKey, out float rem) && rem > 0.15f)
                return;

            if (liveSession.UltimateSounds)
                _services.Effects.PlaySound(live, "sounds/weapons/taser/taser_charge_ready.vsnd");

            if (UseInfoboxUltimateNotifications(liveSession))
                _services.Effects.PrintCenter(live, $"{skillName} is ready!");
            else
                _services.Effects.PrintChat(live, $"{skillName} is ready!");
        }, repeat: false, tag: tag);
    }

    private bool TryActivateActiveSkill(CCSPlayerController player, IPlayerSession session, SkillTrigger trigger, string label)
    {
        if (!SkillHelpers.IsAlive(player))
        {
            if (SkillHelpers.IsValidPlayer(player))
                NotifyActiveSkill(player, session, $"You must be alive to use your {label}.", "sounds/common/talk.vsnd");
            return false;
        }

        if (session.SkillsDisabled)
        {
            NotifyActiveSkill(player, session, "Your skills are currently disabled.", "sounds/common/talk.vsnd");
            return false;
        }

        if (trigger == SkillTrigger.PlayerUltimate && session.UltimateBlocked)
        {
            NotifyActiveSkill(player, session, "Your ultimate is currently blocked.", "sounds/common/talk.vsnd");
            return false;
        }

        var race = _services.Sessions.GetRace(session.CurrentRaceKey);
        if (race == null)
            return false;

        var skill = race.Skills.FirstOrDefault(s => s.Trigger == trigger);
        if (skill == null)
        {
            NotifyActiveSkill(player, session, $"Your race ({race.Name}) does not have an {label}.", "sounds/common/talk.vsnd");
            return false;
        }

        int level = session.GetSkillLevel(skill.Key);
        if (level <= 0)
        {
            NotifyActiveSkill(player, session, $"{skill.Name} is not leveled yet! (!spendskills)", "sounds/common/talk.vsnd");
            return false;
        }

        if (session.IsOnCooldown(skill.Key, out float remaining))
        {
            NotifyActiveSkill(player, session, $"{skill.Name} ready in {remaining:0.0}s", "sounds/common/talk.vsnd");
            return false;
        }

        var ctx = new SkillContext
        {
            Services = _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = skill,
            SkillLevel = level,
            Trigger = trigger,
            Activated = true
        };

        if (!string.IsNullOrWhiteSpace(skill.CustomHandler) && _handlers.TryGetValue(skill.CustomHandler, out var handler))
        {
            handler.Execute(ctx);
        }
        else
        {
            ExecuteActionList(ctx, skill.Actions);
        }

        float cooldown = skill.GetCooldown(level);
        if (ctx.Activated && cooldown > 0f)
        {
            session.SetCooldown(skill.Key, cooldown);
            ScheduleCooldownReadyNotification(player, session, skill, cooldown);
        }

        return ctx.Activated;
    }

    public void CleanupPlayer(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false)
    {
        if (player == null) return;

        if (isDisconnect || SkillHelpers.IsAlive(player))
        {
            if (player.IsValid)
                _roundTracker.ClearPendingRespawn(player.Slot);
        }

        var race = _services.Sessions.GetRace(session.CurrentRaceKey);
        bool raceHasEvasion = race != null && race.Skills.Any(s =>
            s.Actions.Any(a => string.Equals(a.Type, "evasion", StringComparison.OrdinalIgnoreCase)));

        if (isDisconnect || !SkillHelpers.IsValidPlayer(player) || !raceHasEvasion)
        {
            _evasionHistory.Clear(player, session);
        }

        foreach (var handler in _handlers.Values)
        {
            handler.OnCleanup(player, session, isDisconnect);
        }
    }

    public void OnRoundStart()
    {
        _roundTracker.MarkRoundStart();
        foreach (var handler in _handlers.Values)
        {
            handler.OnRoundStart();
        }
    }

    public void OnRoundEnd()
    {
        _roundTracker.MarkRoundEnd();
        foreach (var handler in _handlers.Values)
        {
            handler.OnRoundEnd();
        }
    }

    /// <summary>
    /// Processes passive victim modifiers (Evasion, Damage Absorb, Spiked Carapace mirror) during OnPlayerTakeDamagePre.
    /// Returns true if incoming damage was completely evaded.
    /// </summary>
    private bool ProcessVictimPassives(SkillContext ctx)
    {
        var victim = ctx.Owner;
        if (!SkillHelpers.IsAlive(victim))
            return false;

        // Only evaluate pre-damage evasion/absorb when DamageInfo is present (prevents double-execution if called on Post)
        if (ctx.DamageInfo == null)
            return false;

        // 1. Evasion (Night Elves passive Evasion & Shadow Hunter Big Bad Voodoo 75%)
        float evasionChance = _services.State.GetCustomData<float>(victim, SkillStateKeys.EvasionChance);
        if (evasionChance > 0f && !ctx.IsSkillDamage && SkillHelpers.RollChance(_services.Rng, evasionChance))
        {
            ctx.CancelDamage = true;

            int count = _services.State.GetCustomData<int>(victim, SkillStateKeys.EvasionCount) + 1;
            _services.State.SetCustomData(victim, SkillStateKeys.EvasionCount, count);

            if (_services.State.GetCustomData<bool>(victim, SkillStateKeys.VoodooActive))
            {
                int vCount = _services.State.GetCustomData<int>(victim, SkillStateKeys.VoodooEvaded) + 1;
                _services.State.SetCustomData(victim, SkillStateKeys.VoodooEvaded, vCount);
            }

            _services.Effects.PrintCenter(victim, "Evaded attack!");
            return true;
        }

        // 2. Damage absorption (passive Spiked Carapace / Frost Armor + timed Archon form)
        float passiveAbsorb = _services.State.GetCustomData<float>(victim, SkillStateKeys.DamageAbsorb);
        float timedAbsorb = _services.State.GetTimedDamageAbsorb(victim);
        float absorb = MathF.Max(passiveAbsorb, timedAbsorb);
        if (absorb > 0f)
        {
            ctx.DamageMultiplier *= Math.Clamp(1.0f - absorb, 0.05f, 1.0f);
        }

        // 3. Spiked Carapace passive mirror damage (3..7 damage back to attacker)
        if (!ctx.IsSkillDamage && ctx.Attacker != null && SkillHelpers.IsAlive(ctx.Attacker) && ctx.Attacker.Slot != victim.Slot)
        {
            int mirrorMin = _services.State.GetCustomData<int>(victim, SkillStateKeys.SpikedCarapaceMin);
            int mirrorMax = _services.State.GetCustomData<int>(victim, SkillStateKeys.SpikedCarapaceMax);
            if (mirrorMax > 0)
            {
                int mirrorDmg = SkillHelpers.RollInclusive(_services.Rng, Math.Max(1, mirrorMin), mirrorMax);
                string reflectLabel = _services.State.GetCustomData<string>(victim, SkillStateKeys.DamageAbsorbLabel) ?? "Spiked Carapace";
                _services.Combat.DealDamage(ctx.Attacker, victim, mirrorDmg, "world", ignoreArmor: false, isSkillDamage: true);
                _services.Effects.PrintCenter(ctx.Attacker, $"{reflectLabel} reflected {mirrorDmg} damage!");
            }
        }

        return false;
    }

    private void ExecuteActionList(SkillContext ctx, IReadOnlyList<SkillActionConfig> actions)
    {
        if (actions.Count == 0)
            return;

        int capturedRound = _roundTracker.CurrentRoundId;
        List<(SkillActionConfig Action, ISkillPrimitive Primitive)>? pendingDelayed = null;

        foreach (var action in actions)
        {
            if (string.IsNullOrWhiteSpace(action.Type))
                continue;

            if (!_primitives.TryGetValue(action.Type, out var primitive))
                continue;

            if (action.Delay > 0.001f)
            {
                pendingDelayed ??= new List<(SkillActionConfig, ISkillPrimitive)>();
                pendingDelayed.Add((action, primitive));
            }
            else
            {
                primitive.Execute(ctx, action);
                // If a primary action rejected activation (e.g. insufficient HP/cash, target immune, already frozen/slowed),
                // stop executing trailing visual/secondary actions in this skill's action pipeline.
                if (!ctx.Activated)
                    return;
            }
        }

        if (pendingDelayed == null || !ctx.Activated)
            return;

        int ownerSlot = ctx.Owner.Slot;
        ulong ownerSteamId = ctx.Owner.SteamID;
        bool ownerIsBot = ctx.Owner.IsBot;

        foreach (var (capturedAction, capturedPrimitive) in pendingDelayed)
        {
            var capturedSkill = ctx.Skill;
            int capturedLevel = ctx.SkillLevel;
            var owner = ctx.Owner;

            void RunDelayed()
            {
                if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                    return;
                var liveOwner = Utilities.GetPlayerFromSlot(ownerSlot);
                if (!SkillHelpers.IsValidPlayer(liveOwner)
                    || liveOwner!.IsBot != ownerIsBot
                    || (!ownerIsBot && liveOwner.SteamID != ownerSteamId))
                    return;

                var delayedCtx = new SkillContext
                {
                    Services = ctx.Services,
                    Owner = liveOwner,
                    OwnerSession = ctx.OwnerSession,
                    Race = ctx.Race,
                    Skill = capturedSkill,
                    SkillLevel = capturedLevel,
                    Trigger = ctx.Trigger,
                    Attacker = ctx.Attacker,
                    Victim = ctx.Victim,
                    DamageDealt = ctx.DamageDealt,
                    WeaponName = ctx.WeaponName,
                    IsHeadshot = ctx.IsHeadshot,
                    IsSkillDamage = ctx.IsSkillDamage
                };

                capturedPrimitive.Execute(delayedCtx, capturedAction);
            }

            if (ctx.Trigger == SkillTrigger.PlayerDeath)
            {
                // PlayerDeath is followed immediately by ResetTransientState, so use a round-guarded plugin timer
                _services.AddTimer(capturedAction.Delay, RunDelayed, TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                _services.State.SchedulePlayerTimer(owner, capturedAction.Delay, RunDelayed,
                    repeat: false, tag: $"action_{capturedSkill?.Key ?? "race"}_{capturedAction.Type}");
            }
        }
    }

    private bool IsValidCombatPair(CCSPlayerController attacker, CCSPlayerController victim)
    {
        bool ffa = _services.Sessions.IsFriendlyFireAllowed();
        return SkillHelpers.IsEnemy(attacker, victim, ffa);
    }

    private static string FormatSpawnSkillSummary(SkillDefinition skill, int level)
    {
        var tags = new List<string>(2);
        foreach (var action in skill.Actions)
        {
            string type = action.Type.Trim().ToLowerInvariant();
            string mode = action.GetString("mode", "set").Trim().ToLowerInvariant();
            switch (type)
            {
                case "health":
                {
                    int amt = action.GetLevelInt("amount", level, 0);
                    if (amt != 0)
                        tags.Add(mode == "add" ? $"{(amt > 0 ? "+" : "")}{amt} HP" : $"{amt} HP");
                    break;
                }
                case "speed":
                {
                    float val = action.GetLevelFloat("value", level, 1.0f);
                    if (mode == "add")
                        tags.Add($"+{(int)MathF.Round(val * 100f)}% Speed");
                    else if (val > 1.01f)
                        tags.Add($"+{(int)MathF.Round((val - 1f) * 100f)}% Speed");
                    break;
                }
                case "gravity":
                {
                    float val = action.GetLevelFloat("value", level, 1.0f);
                    if (mode == "subtract")
                        tags.Add($"-{(int)MathF.Round(val * 100f)}% Gravity");
                    else if (mode == "multiply")
                        tags.Add($"{(int)MathF.Round(val * 100f)}% Gravity");
                    else
                        tags.Add($"{(int)MathF.Round(val * 100f)}% Gravity");
                    break;
                }
                case "invisibility":
                {
                    int alpha = action.GetLevelInt("alpha", level, 255);
                    int pct = (int)MathF.Round((255 - alpha) / 255f * 100f);
                    if (pct > 0) tags.Add($"{pct}% Invis");
                    break;
                }
                case "evasion":
                {
                    float ch = action.GetLevelFloat("chance", level, 0f);
                    if (ch > 0f) tags.Add($"{(int)MathF.Round(ch)}% Evasion");
                    break;
                }
                case "damage_absorb":
                {
                    float ab = action.GetLevelFloat("absorb", level, 0f);
                    if (ab > 0f) tags.Add($"{(int)MathF.Round(ab * 100f)}% Absorb");
                    break;
                }
                case "ultimate_immunity":
                    tags.Add("Ult Immune");
                    break;
                case "burn_immunity":
                    tags.Add("Burn Immune");
                    break;
                case "freeze_immunity":
                    tags.Add("Freeze Immune");
                    break;
                case "silent_footsteps":
                    tags.Add("Silent");
                    break;
                case "fall_dmg_immunity":
                    tags.Add("No Fall Dmg");
                    break;
                case "explosive_molotov":
                {
                    int dmg = action.GetLevelInt("damage", level, 0);
                    if (dmg > 0) tags.Add($"{dmg} AoE");
                    break;
                }
                case "instant_restock":
                {
                    float iv = action.GetLevelFloat("interval", level, 0f);
                    if (iv > 0f) tags.Add($"{iv:0.#}s");
                    break;
                }
                case "player_scale":
                {
                    float sc = action.GetLevelFloat("scale", level, 1.0f);
                    tags.Add($"{sc:0.##}x Scale");
                    break;
                }
            }
            if (tags.Count >= 2) break;
        }

        string text = tags.Count > 0 ? $"{skill.Name} ({string.Join(", ", tags)})" : skill.Name;
        char color = GetActionBuffColor(skill.Actions);
        return $"{color}{text}{ChatColors.Default}";
    }

    internal static char GetActionBuffColor(IReadOnlyList<SkillActionConfig> actions)
    {
        foreach (var action in actions)
        {
            string type = action.Type.Trim().ToLowerInvariant();
            if (type is "message" or "beam" or "beam_ring" or "sound" or "fade" or "shake")
                continue;

            return type switch
            {
                "health" or "regen" => ChatColors.Lime,
                "speed" or "longjump" or "air_dash" or "teleport_dash" => ChatColors.Yellow,
                "gravity" or "freeze_immunity" or "fall_dmg_immunity" or "rewind" => ChatColors.LightBlue,
                "invisibility" or "silent_footsteps" => ChatColors.Silver,
                "evasion" or "ultimate_immunity" or "damage_absorb" or "vortex" or "shadow_step" or "archon" => ChatColors.LightPurple,
                "vampiric" or "bonus_damage" or "burn_dot" or "explosive_molotov" or "burn_immunity" => ChatColors.LightRed,
                "give_levels" or "give_weapon" or "instant_restock" or "steal_cash" => ChatColors.Gold,
                "player_scale" or "infinite_ammo" => ChatColors.Orange,
                "aura" => action.GetString("effect", "burn").Trim().ToLowerInvariant() switch
                {
                    "heal" => ChatColors.Lime,
                    "slow" or "freeze" => ChatColors.LightBlue,
                    "poison" => ChatColors.Green,
                    _ => ChatColors.LightRed
                },
                _ => ChatColors.Default
            };
        }
        return ChatColors.Default;
    }

    private sealed class QuietEffectsService(IEffectsService inner) : IEffectsService
    {
        public void DrawBeamPoints(Vector start, Vector end, Color color, float width = 2f, float duration = 1f)
            => inner.DrawBeamPoints(start, end, color, width, duration);
        public void DrawBeamRing(Vector center, float radius, Color color, float width = 2f, float duration = 1f, int segments = 16, float zOffset = 10f)
            => inner.DrawBeamRing(center, radius, color, width, duration, segments, zOffset);
        public void SpawnParticle(string effectName, Vector origin, float duration = 2f)
            => inner.SpawnParticle(effectName, origin, duration);
        public void SpawnParticle(Vector origin, string particlePath, float durationSeconds = 3f, CBaseEntity? parent = null)
            => inner.SpawnParticle(origin, particlePath, durationSeconds, parent);
        public void SendFade(CCSPlayerController player, Color color, int durationMs, int holdTimeMs, int flags = 0x0001)
            => inner.SendFade(player, color, durationMs, holdTimeMs, flags);
        public void SendShake(CCSPlayerController player, float amplitude, float frequency, float duration)
            => inner.SendShake(player, amplitude, frequency, duration);
        public void PlaySound(CCSPlayerController player, string soundEvent)
            => inner.PlaySound(player, soundEvent);
        public void EmitSound(CCSPlayerController player, string soundEvent, float volume = 1.0f)
            => inner.EmitSound(player, soundEvent, volume);
        public void PlaySoundAll(string soundEvent)
            => inner.PlaySoundAll(soundEvent);
        public CBreakableProp? SpawnPhysicsProp(Vector origin, QAngle angles, string modelPath, bool explosive = false, float explosionDamage = 90f, float explosionRadius = 220f, CCSPlayerController? owner = null, float lifetime = 30f)
            => inner.SpawnPhysicsProp(origin, angles, modelPath, explosive, explosionDamage, explosionRadius, owner, lifetime);
        public void PrintChat(CCSPlayerController player, string message) { /* suppressed during consolidated spawn summary */ }
        public void PrintCenter(CCSPlayerController player, string message)
            => inner.PrintCenter(player, message);
    }

    private sealed class QuietSkillServices(ISkillServices inner) : ISkillServices
    {
        private readonly IEffectsService _quietEffects = new QuietEffectsService(inner.Effects);

        public WcsConfig Config => inner.Config;
        public IPlayerStateManager State => inner.State;
        public ICombatService Combat => inner.Combat;
        public IWeaponService Weapons => inner.Weapons;
        public IEffectsService Effects => _quietEffects;
        public ITeleportService Teleport => inner.Teleport;
        public ISessionProvider Sessions => inner.Sessions;
        public Random Rng => inner.Rng;
        public CounterStrikeSharp.API.Modules.Timers.Timer AddTimer(float delaySeconds, Action callback, TimerFlags? flags = null)
            => inner.AddTimer(delaySeconds, callback, flags);
        public void RunNextFrame(Action action) => inner.RunNextFrame(action);
    }
}
