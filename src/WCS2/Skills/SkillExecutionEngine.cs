using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills.CustomHandlers;
using WCS2.Skills.Primitives;

namespace WCS2.Skills;

/// <summary>
/// Resolved delivery channels for an active skill's <c>cooldown -&gt; ready</c> transition alert.
/// </summary>
public readonly record struct UltimateReadyDecision(bool SendInfobox, bool SendChat, bool PlaySound);

/// <summary>
/// Core skill execution runtime that wires declarative primitives and stateful custom handlers
/// to game triggers, manages pre-damage victim passives and lethal-save partitioning, dispatches
/// event-driven shop items, and handles active ultimate/ability activation and cooldown notifications.
/// </summary>
public sealed class SkillExecutionEngine : ISkillExecutionEngine
{
    internal PerformanceProfiler? Profiler { get; init; }

    /// <summary>
    /// Sound event played when an active ultimate or ability transitions from cooldown to ready.
    /// Must pass <see cref="WCS2.Services.EffectsService.IsValidSoundEvent"/>.
    /// </summary>
    public const string CooldownReadySoundEvent = "Weapon_Taser.ChargeReady";

    internal Func<CCSPlayerController, bool>? HasSkillHud { get; set; }
    internal Action<int, string, string>? OnSkillTriggered { get; set; }

    internal Action<SkillContext>? OnWeeklySkill { get; set; }

    internal static bool ShouldPulse(SkillTrigger trigger, bool activated, bool applied) =>
        activated && applied && trigger is SkillTrigger.PlayerAttacker or SkillTrigger.PlayerVictim or SkillTrigger.PlayerKill;

    private void PulseDefense(SkillContext ctx, string source)
    {
        if (OnSkillTriggered == null || ctx.OwnerSession.IsBot) return;
        var skill = _services.State.GetCustomData<string>(ctx.Owner, source);
        if (!string.IsNullOrEmpty(skill) && ctx.OwnerSession.GetSkillLevel(skill) > 0)
            NotifySkillTriggered(World.Slot(ctx.Owner), ctx.Race.Key, skill);
    }

    // Weekly/HUD notification hooks run outside the per-skill try/catch; a
    // throwing hook must not skip the remaining skills or the cooldown
    // bookkeeping that follows it (audit M14).
    private void NotifyWeekly(SkillContext ctx)
    {
        try { OnWeeklySkill?.Invoke(ctx); }
        catch (Exception ex)
        {
            LogWarning($"[WCS2] Weekly skill hook failed (race='{ctx.Race.Key}'): {ex.Message}");
        }
    }

    private void NotifySkillTriggered(int slot, string raceKey, string skillKey)
    {
        try { OnSkillTriggered?.Invoke(slot, raceKey, skillKey); }
        catch (Exception ex)
        {
            LogWarning($"[WCS2] Skill-triggered HUD hook failed (race='{raceKey}', skill='{skillKey}'): {ex.Message}");
        }
    }

    private readonly ISkillServices _services;
    private readonly PickpocketPrimitive _pickpocket = new();
    private readonly RoundTracker _roundTracker = new();
    private readonly EvasionHistory _evasionHistory = new();
    private readonly Dictionary<int, int> _playerLifeGeneration = new();
    private readonly Dictionary<int, HashSet<string>> _pendingReadyTimerTags = new();
    private readonly Dictionary<string, ISkillPrimitive> _primitives = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISkillHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);
    private int _reloadGeneration;

    private readonly BloodMagePhoenixHandler _phoenixHandler;
    private readonly ShadowHunterWardHandler _wardHandler;
    private readonly SuccubusSkullsHandler _succubusHandler;
    private readonly DefiladedDestructorHandler _destructorHandler;

    // --- Registration & Initialization ---

    // Native operations used at the two ends of a delayed action. Only identities
    // are retained across frames, never a controller from the original event.
    internal readonly record struct Identity(int Slot, ulong SteamId, bool IsBot);

    internal class DelayedPlayers(ISkillServices services, SkillWorld? world = null)
    {
        internal SkillWorld World { get; } = world ?? SkillWorld.Live;
        public virtual Identity Capture(CCSPlayerController player) =>
            new(World.Slot(player), World.SteamId(player), World.IsBot(player));

        public virtual CCSPlayerController? Find(int slot) => World.Find(slot);
        public virtual bool Valid(CCSPlayerController player) => World.IsValidPlayer(player);
        public virtual bool Alive(CCSPlayerController player) => World.IsAlive(player);
        public virtual bool Enemies(CCSPlayerController owner, CCSPlayerController target) =>
            World.IsEnemy(owner, target, services.Sessions.IsFriendlyFireAllowed());

        public virtual void Schedule(CCSPlayerController owner, float delay, Action run, string tag) =>
            services.State.SchedulePlayerTimer(owner, delay, run, repeat: false, tag: tag);

        public CCSPlayerController? Resolve(Identity id)
        {
            var player = Find(id.Slot);
            if (player == null || !Valid(player)) return null;
            var live = Capture(player);
            return live.IsBot == id.IsBot && (id.IsBot || live.SteamId == id.SteamId) ? player : null;
        }
    }

    private readonly DelayedPlayers _delayed;
    private SkillWorld World => _delayed.World;

    public SkillExecutionEngine(ISkillServices services) : this(services, new DelayedPlayers(services)) { }

    internal SkillExecutionEngine(ISkillServices services, DelayedPlayers delayed)
    {
        _delayed = delayed;
        _services = services;

        // Register all composable Phase 1 skill primitives
        RegisterPrimitive(new HealthPrimitive());
        RegisterPrimitive(new ArmorPrimitive());
        RegisterPrimitive(new SpeedPrimitive());
        RegisterPrimitive(new GravityPrimitive());
        RegisterPrimitive(new LongjumpPrimitive());
        RegisterPrimitive(new InvisibilityPrimitive());
        RegisterPrimitive(new EvasionPrimitive(_evasionHistory, _roundTracker));
        RegisterPrimitive(new DamageAbsorbPrimitive());
        RegisterPrimitive(new DamageResistancePrimitive());
        RegisterPrimitive(new EnergyShieldPrimitive());
        RegisterPrimitive(new CleansePrimitive());
        RegisterPrimitive(new ElementalWeaponPrimitive());
        RegisterPrimitive(new BountyContractPrimitive());
        RegisterPrimitive(_pickpocket);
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
        RegisterPrimitive(new AttackSpeedPrimitive());
        RegisterPrimitive(new NoRecoilPrimitive());
        RegisterPrimitive(new GiveXpPrimitive());
        RegisterPrimitive(new HeadshotBlockPrimitive());

        RegisterPrimitive(new BonusDamagePrimitive());
        RegisterPrimitive(new ReflectDamagePrimitive(_roundTracker));
        RegisterPrimitive(new VampiricPrimitive());
        RegisterPrimitive(new AoEDamagePrimitive());
        RegisterPrimitive(new GroundSlamPrimitive(_roundTracker));
        RegisterPrimitive(new BurnDotPrimitive(_roundTracker));
        RegisterPrimitive(new StealCashPrimitive());
        RegisterPrimitive(new CashToHealthPrimitive());
        RegisterPrimitive(new RandomEnemyDrainPrimitive());
        RegisterPrimitive(new CheatDeathPrimitive());
        RegisterPrimitive(new SplashDamagePrimitive());
        RegisterPrimitive(new AimExplosionPrimitive());
        RegisterPrimitive(new ChainLightningPrimitive());
        RegisterPrimitive(new SoulHarvestPrimitive());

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
        RegisterPrimitive(new SwapPositionPrimitive());
        RegisterPrimitive(new HexChickenPrimitive());
        RegisterPrimitive(new SpiritWalkPrimitive());

        RegisterPrimitive(new GiveWeaponPrimitive());
        RegisterPrimitive(new DropWeaponPrimitive());
        RegisterPrimitive(new SetClipAmmoPrimitive());
        RegisterPrimitive(new InstantRestockPrimitive(_roundTracker));
        RegisterPrimitive(new ExplosiveMolotovPrimitive());
        RegisterPrimitive(new PoisonSmokePrimitive());
        RegisterPrimitive(new DecoyTeleportPrimitive());
        RegisterPrimitive(new BeamPrimitive());
        RegisterPrimitive(new BeamRingPrimitive());
        RegisterPrimitive(new SoundPrimitive());
        RegisterPrimitive(new MessagePrimitive());
        RegisterPrimitive(new SkillEffectPrimitive());

        // Register all bespoke Phase 1 custom handlers
        _phoenixHandler = new BloodMagePhoenixHandler(_roundTracker) { World = World };
        _wardHandler = new ShadowHunterWardHandler(_roundTracker, _services.Sessions) { World = World };
        _succubusHandler = new SuccubusSkullsHandler(_roundTracker, _services.Sessions) { World = World };
        _destructorHandler = new DefiladedDestructorHandler(_roundTracker, _services.Sessions) { World = World };

        RegisterHandler(new ArchmageLiftOffHandler() { World = World });
        RegisterHandler(_phoenixHandler);
        RegisterHandler(_wardHandler);
        RegisterHandler(new WardenRestorationHandler() { World = World });
        RegisterHandler(_succubusHandler);
        RegisterHandler(_destructorHandler);
    }

    internal ISkillPrimitive GetPrimitive(string type) => _primitives[type];
    public IReadOnlyCollection<string> RegisteredPrimitives => _primitives.Keys;
    public IReadOnlyCollection<string> RegisteredHandlers => _handlers.Keys;

    internal void RegisterPrimitive(ISkillPrimitive primitive)
    {
        _primitives[primitive.Type] = primitive;
    }

    internal void RegisterHandler(ISkillHandler handler)
    {
        _handlers[handler.Key] = handler;
    }

    // --- Event & Lifecycle Dispatch ---

    /// <summary>
    /// Evaluates passive defenses, matching race skills, event-driven shop items, and cross-race
    /// death hooks (e.g. Blood Mage team Phoenix) for a single gameplay trigger.
    /// </summary>
    public void TriggerEvent(SkillTrigger trigger, SkillContext ctx)
    {
        using var timing = Profiler?.Game("Skill.Trigger");
        if (!World.IsValidPlayer(ctx.Owner))
            return;

        // On PlayerVictim pre-damage: process passive evasion, damage absorption, and Spiked Carapace reflection
        if (trigger == SkillTrigger.PlayerVictim)
        {
            if (ctx.OwnerSession.SkillsDisabled)
                return;

            // Avoid friendly fire & self-damage procs unless FFA enabled
            if (ctx.Attacker != null && !IsValidCombatPair(ctx.Attacker, ctx.Owner))
                return;

            if (!ctx.IsLethalSavePhase)
            {
                try
                {
                    if (ProcessVictimPassives(ctx))
                        return; // Damage was completely evaded — skip victim skills
                }
                catch (Exception ex)
                {
                    LogWarning($"[WCS2] Passive victim processing failed for race '{ctx.Race.Key}': {ex.Message}");
                }
            }
        }

        if (trigger == SkillTrigger.PlayerAttacker)
        {
            if (ctx.OwnerSession.SkillsDisabled || ctx.IsSkillDamage)
                return;

            if (!World.IsAlive(ctx.Owner) || !World.IsAlive(ctx.Victim))
                return;

            if (!IsValidCombatPair(ctx.Owner, ctx.Victim!))
                return;
        }

        if (trigger == SkillTrigger.PlayerKill)
        {
            if (ctx.Victim == null || !IsValidCombatPair(ctx.Owner, ctx.Victim))
                return;
        }

        if (trigger == SkillTrigger.PlayerSpawn && !World.IsAlive(ctx.Owner))
            return;

        if (trigger == SkillTrigger.PlayerDeath)
        {
            // Save evasion count in engine-owned history so ResetTransientState doesn't wipe it before next spawn
            int evaded = _services.State.GetVictimEvasionCount(World.Slot(ctx.Owner));
            _evasionHistory.Record(ctx.Owner, ctx.OwnerSession, evaded);
        }

        DispatchEvent(ctx, trigger);

        // Global Blood Mage Phoenix team revival check on EVERY player death (regardless of victim's race)
        if (trigger == SkillTrigger.PlayerDeath)
        {
            try
            {
                _phoenixHandler.TryConsumeTeamPhoenix(ctx);
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{_phoenixHandler.Key}' failed during TryConsumeTeamPhoenix: {ex.Message}");
            }
        }
    }

    // Called after live player and combat-pair checks and victim passives.
    internal void DispatchEvent(SkillContext ctx, SkillTrigger trigger)
    {
        if (trigger == SkillTrigger.PlayerVictim && ctx.IsSkillDamage && !ctx.IsLethalSavePhase)
        {
            // Prevent infinite reflection loops on skill-sourced damage (still allow lethal-save phase)
            return;
        }

        // Suppress generic per-skill chat spam during PlayerSpawn while preserving explicit status/timer chat
        if (trigger == SkillTrigger.PlayerSpawn)
            ctx.SuppressGenericSpawnChat = true;

        // Execute matching skills on the owner's active race
        if (!ctx.OwnerSession.SkillsDisabled || trigger == SkillTrigger.PlayerDeath)
        {
            foreach (var skill in ctx.Race.Skills)
            {
                if (skill.Trigger != trigger)
                    continue;

                // Partition PlayerVictim between regular pre-damage skills and lethal-save (cheat_death) skills
                if (trigger == SkillTrigger.PlayerVictim && ctx.IsLethalSavePhase != skill.HasCheatDeath)
                    continue;

                int level = ctx.OwnerSession.GetSkillLevel(skill.Key);
                if (level <= 0)
                    continue;

                // Weapon filter check (e.g. knife, hegrenade) — zero-alloc precomputed match
                if (skill.Weapons.Count > 0 && !skill.MatchesWeapon(ctx.WeaponName))
                    continue;

                // Cooldown check
                if (ctx.OwnerSession.IsOnCooldown(skill.Key, out _))
                    continue;

                // Prepare context for this skill
                ctx.Skill = skill;
                ctx.SkillLevel = level;
                ctx.Activated = true;
                ctx.SuppressPulse = false;
                ctx.SpawnWeaponAttemptConsumed = false;

                // Spawn weapon grants are once per life, and the attempt is
                // consumed before the chance roll: otherwise cycling races
                // would re-roll e.g. Archmage Weapon of the Sorcerer until it
                // procs, then repeat it after dropping the weapons.
                if (trigger == SkillTrigger.PlayerSpawn
                    && skill.Actions.Any(a => string.Equals(a.Type, "give_weapon", StringComparison.OrdinalIgnoreCase)))
                {
                    string attemptKey = $"attempt:{ctx.Race.Key}:{skill.Key}";
                    ctx.SpawnWeaponAttemptConsumed = _services.State.IsSpawnGrantConsumed(ctx.Owner, attemptKey);
                    if (!ctx.SpawnWeaponAttemptConsumed)
                        _services.State.RecordSpawnGrant(ctx.Owner, attemptKey);
                }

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
                    try
                    {
                        using var actionTiming = Profiler?.Game("Handler", handler.Key);
                        handler.Execute(ctx);
                    }
                    catch (Exception ex)
                    {
                        ctx.Activated = false;
                        LogWarning($"[WCS2] Skill handler '{handler.Key}' failed on {trigger} (skill='{skill.Key}', race='{ctx.Race.Key}'): {ex.Message}");
                        continue;
                    }
                }
                else
                {
                    var result = ExecuteActionList(ctx, skill.Actions);
                    if (result.Succeeded == 0 || result.Failed > 0) ctx.SuppressPulse = true;
                }

                if (!ctx.OwnerSession.IsBot && ctx.Activated && !ctx.SuppressPulse &&
                    trigger is SkillTrigger.PlayerAttacker or SkillTrigger.PlayerVictim or SkillTrigger.PlayerKill or SkillTrigger.PlayerDeath)
                    NotifyWeekly(ctx);

                if (!ctx.OwnerSession.IsBot && ShouldPulse(trigger, ctx.Activated, !ctx.SuppressPulse))
                    NotifySkillTriggered(ctx.OwnerSession.Slot, ctx.Race.Key, skill.Key);

                if (trigger == SkillTrigger.PlayerSpawn && ctx.Activated && ctx.SpawnSummaryEntries != null)
                {
                    string summary = FormatSpawnSkillSummary(skill, level);
                    if (!string.IsNullOrEmpty(summary))
                        ctx.SpawnSummaryEntries.Add(summary);
                }

                float cd = skill.GetCooldown(level);
                if (cd > 0f && ctx.Activated)
                {
                    ctx.OwnerSession.SetCooldown(skill.Key, cd);
                }

                if (trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage)
                    break;
            }
        }

        // Execute owned event-driven shop items (e.g. PlayerAttacker / PlayerVictim / PlayerKill / PlayerDeath)
        if (trigger != SkillTrigger.PlayerSpawn
            && trigger != SkillTrigger.PlayerBuy
            && !ctx.OwnerSession.SkillsDisabled
            && ctx.OwnerSession.HasActiveItems
            && !(trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage))
        {
            int activeItemCount = ctx.OwnerSession.ActiveItemCount;
            for (int itemIdx = 0; itemIdx < activeItemCount; itemIdx++)
            {
                var (itemKey, count) = ctx.OwnerSession.GetActiveItemAt(itemIdx);
                if (count <= 0) continue;
                var item = _services.Sessions.GetItem(itemKey);
                if (item == null || item.Trigger != trigger || item.Actions.Count == 0) continue;
                if (trigger == SkillTrigger.PlayerVictim && ctx.IsLethalSavePhase != item.HasCheatDeath)
                    continue;

                ctx.Skill = null;
                ctx.SkillLevel = 1;
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        if (!SkillHelpers.RollChance(_services.Rng, item.Chance))
                            continue;
                        ctx.Activated = true;
                        ctx.IsShopAction = true;
                        try { ExecuteActionList(ctx, item.Actions); }
                        finally { ctx.IsShopAction = false; }
                    }
                    catch (Exception ex)
                    {
                        LogWarning($"[WCS2] Item action '{itemKey}' failed on {trigger}: {ex.Message}");
                    }
                    if (trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage)
                        break;
                }
                if (trigger == SkillTrigger.PlayerVictim && ctx.CancelDamage)
                    break;
            }
        }
    }

    /// <summary>
    /// Executes race-wide lifecycle effects (weapon restrictions, spawn/death/round actions, and
    /// race-level custom handlers) independent of individual skill point allocations.
    /// </summary>
    public void TriggerRaceLifecycleActions(SkillTrigger trigger, CCSPlayerController player, IPlayerSession session, RaceDefinition race)
    {
        using var timing = Profiler?.Game("Skill.Lifecycle");
        if (!World.IsValidPlayer(player))
            return;

        if (trigger == SkillTrigger.PlayerSpawn)
        {
            if (!World.IsAlive(player))
                return;

            // Always clear prior race restrictions before applying current race rules so switching to
            // an unrestricted race never retains stale blocks.
            _services.Weapons.ClearRestrictions(player);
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
                try
                {
                    int charges = ShadowHunterWardHandler.ResolveConfiguredCharges(race, session);
                    _wardHandler.InitializeSpawnCharges(player, _services, charges);
                }
                catch (Exception ex)
                {
                    LogWarning($"[WCS2] Skill handler '{_wardHandler.Key}' failed during InitializeSpawnCharges: {ex.Message}");
                }
            }
        }
        else if (trigger == SkillTrigger.PlayerRoundEnd && World.IsAlive(player))
        {
            // Record round evasion count for survivors as well so next spawn reflects their actual round
            int evaded = _services.State.GetVictimEvasionCount(World.Slot(player));
            _evasionHistory.Record(player, session, evaded);
        }

        DispatchLifecycle(trigger, player, session, race);
    }

    internal void DispatchLifecycle(SkillTrigger trigger, CCSPlayerController player, IPlayerSession session, RaceDefinition race)
    {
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
            World = World,
            Services = _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = null,
            SkillLevel = 1,
            Trigger = trigger,
            SuppressGenericSpawnChat = trigger == SkillTrigger.PlayerSpawn
        };

        if (actions is { Count: > 0 })
        {
            ExecuteActionList(ctx, actions);
        }

        if (!string.IsNullOrWhiteSpace(race.CustomHandler) && _handlers.TryGetValue(race.CustomHandler, out var raceHandler))
        {
            try
            {
                using var actionTiming = Profiler?.Game("Handler", raceHandler.Key);
                raceHandler.Execute(ctx);
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{raceHandler.Key}' failed on {trigger} (race='{race.Key}'): {ex.Message}");
            }
        }
        else if (race.Skills.Any(s => string.Equals(s.CustomHandler, _succubusHandler.Key, StringComparison.OrdinalIgnoreCase)))
        {
            // Safety fallback: ensure Succubus Hunter spawn skull status & 33% death skull loss run
            try
            {
                if (trigger == SkillTrigger.PlayerSpawn)
                    _succubusHandler.HandleRaceSpawn(ctx);
                else if (trigger == SkillTrigger.PlayerDeath)
                    _succubusHandler.HandleRaceDeath(ctx);
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{_succubusHandler.Key}' failed on {trigger} (race='{race.Key}'): {ex.Message}");
            }
        }
    }

    public ItemActionResult ExecuteItemActions(CCSPlayerController player, IPlayerSession session, ItemDefinition item, bool suppressChat = false, bool sameLife = false)
    {
        if (!World.IsValidPlayer(player))
            return ItemActionResult.TotalFailure;

        if (item.BuyMode == ItemBuyMode.AliveOnly && !World.IsAlive(player))
            return ItemActionResult.TotalFailure;

        return DispatchItem(player, session, item, suppressChat, sameLife);
    }

    internal ItemActionResult DispatchItem(CCSPlayerController player, IPlayerSession session, ItemDefinition item,
        bool suppressChat, bool sameLife)
    {
        var race = _services.Sessions.GetRace(session.CurrentRaceKey) ?? new RaceDefinition
        {
            Key = session.CurrentRaceKey,
            Name = session.CurrentRaceKey
        };

        var ctx = new SkillContext
        {
            World = World,
            Services = _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = null,
            SkillLevel = 1,
            Trigger = item.Trigger,
            IsShopAction = true,
            SpawnItemKey = item.Trigger == SkillTrigger.PlayerSpawn ? item.Key : null,
            SameLifeReapply = sameLife,
            SuppressGenericSpawnChat = suppressChat
        };

        try
        {
            var (succeeded, failed) = ExecuteActionList(ctx, item.Actions);
            var result = ClassifyItemActionResult(succeeded, failed);
            if (result != ItemActionResult.FullSuccess)
            {
                LogWarning($"[WCS2] Item action execution for '{item.Key}' on {item.Trigger}: {result} ({succeeded} applied, {failed} failed).");
            }
            return result;
        }
        catch (Exception ex)
        {
            LogWarning($"[WCS2] Item action execution for '{item.Key}' failed on {item.Trigger}: {ex.Message}");
            return ItemActionResult.TotalFailure;
        }
    }

    /// <summary>
    /// WCS-115 purchase semantics: no failure is a full success, failures with at
    /// least one applied action are a partial failure (purchase stands, honest
    /// feedback), and failures with nothing applied are a total failure (refund).
    /// An item without actions is a full success (passive/inventory-only item).
    /// </summary>
    internal static ItemActionResult ClassifyItemActionResult(int succeeded, int failed)
    {
        if (failed <= 0)
            return ItemActionResult.FullSuccess;
        return succeeded > 0 ? ItemActionResult.PartialFailure : ItemActionResult.TotalFailure;
    }

    // --- Active Skills (Ultimates & Abilities) & Notifications ---

    public bool TryActivateUltimate(CCSPlayerController player, IPlayerSession session)
        => TryActivateActiveSkill(player, session, SkillTrigger.PlayerUltimate, "ultimate");

    public bool TryActivateAbility(CCSPlayerController player, IPlayerSession session)
        => TryActivateActiveSkill(player, session, SkillTrigger.PlayerAbility, "ability");

    /// <summary>
    /// Resolves the effective ultimate notification mode (<c>"infobox"</c>, <c>"chat"</c>, or <c>"off"</c>)
    /// from a player preference and the server default, falling back to <c>"infobox"</c>.
    /// </summary>
    public static string ResolveUltimateNotificationMode(string? playerPref, string? serverDefault)
    {
        if (TryNormalizeNotificationMode(playerPref, out string normalizedPref))
            return normalizedPref;
        if (TryNormalizeNotificationMode(serverDefault, out string normalizedDefault))
            return normalizedDefault;
        return "infobox";
    }

    private static bool TryNormalizeNotificationMode(string? value, out string normalized)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            string trimmed = value.Trim();
            if (string.Equals(trimmed, "infobox", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "infobox";
                return true;
            }
            if (string.Equals(trimmed, "chat", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "chat";
                return true;
            }
            if (string.Equals(trimmed, "off", StringComparison.OrdinalIgnoreCase))
            {
                normalized = "off";
                return true;
            }
        }

        normalized = string.Empty;
        return false;
    }

    /// <summary>
    /// Evaluates whether a passive cooldown-ready notification should fire and which channels to emit.
    /// Fires strictly on a genuine <c>cooldown -&gt; ready</c> transition within the same round/life and race,
    /// and suppresses only text when the resolved mode is <c>"off"</c>.
    /// </summary>
    public static bool ShouldNotifyCooldownReady(
        bool wasOnCooldown,
        bool isNowReady,
        bool isPlayerAlive,
        bool isSameRace,
        bool isSameRoundOrLife,
        string? modePref,
        string? serverDefaultMode,
        bool soundEnabled,
        out UltimateReadyDecision decision)
    {
        decision = default;

        if (!wasOnCooldown || !isNowReady || !isPlayerAlive || !isSameRace || !isSameRoundOrLife)
            return false;

        string mode = ResolveUltimateNotificationMode(modePref, serverDefaultMode);

        decision = new UltimateReadyDecision(
            SendInfobox: mode == "infobox",
            SendChat: mode == "chat",
            PlaySound: soundEnabled);

        return decision.SendInfobox || decision.SendChat || decision.PlaySound;
    }

    /// <summary>
    /// Displays explicit feedback when a player actively presses an ultimate or ability key
    /// (e.g. cooldown remaining, not leveled, disabled). Per-player <c>"off"</c> suppresses only
    /// passive cooldown-ready alerts; explicit keypress feedback still renders via the server default channel.
    /// </summary>
    private void NotifyActiveSkill(CCSPlayerController player, IPlayerSession session, string message, string? soundEvent = null)
    {
        if (!World.IsValidPlayer(player) || World.IsBot(player))
            return;

        string mode = ResolveUltimateNotificationMode(session.UltimateNotifications, _services.Config.UltimateNotifications);
        if (mode == "off")
            mode = ResolveUltimateNotificationMode(null, _services.Config.UltimateNotifications);

        if (mode == "chat")
            _services.Effects.PrintChat(player, message);
        else
            _services.Effects.PrintCenter(player, message);

        if (!string.IsNullOrEmpty(soundEvent))
            _services.Effects.PlaySound(player, soundEvent);
    }

    private int GetLifeGeneration(int slot)
        => _playerLifeGeneration.TryGetValue(slot, out int gen) ? gen : 0;

    private void AdvanceLifeGeneration(int slot, bool remove)
    {
        if (remove)
            _playerLifeGeneration.Remove(slot);
        else
            _playerLifeGeneration[slot] = GetLifeGeneration(slot) + 1;
    }

    private void TrackPendingReadyTimer(int slot, string tag)
    {
        if (!_pendingReadyTimerTags.TryGetValue(slot, out var tags))
        {
            tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _pendingReadyTimerTags[slot] = tags;
        }
        tags.Add(tag);
    }

    private void UntrackPendingReadyTimer(int slot, string tag)
    {
        if (!_pendingReadyTimerTags.TryGetValue(slot, out var tags))
            return;
        tags.Remove(tag);
        if (tags.Count == 0)
            _pendingReadyTimerTags.Remove(slot);
    }

    private void CancelPendingReadyTimer(int slot, string tag)
    {
        _services.State.CancelPlayerTimersBySlot(slot, tag);
        UntrackPendingReadyTimer(slot, tag);
    }

    private void CancelPendingReadyTimers(int slot)
    {
        if (!_pendingReadyTimerTags.Remove(slot, out var tags))
            return;
        foreach (string tag in tags)
            _services.State.CancelPlayerTimersBySlot(slot, tag);
    }

    private void CancelPendingReadyTimers(IPlayerSession session)
    {
        if (!_pendingReadyTimerTags.Remove(session.Slot, out var tags))
            return;
        foreach (string tag in tags)
            _services.State.CancelPlayerTimersBySlot(session.Slot, tag, session.SteamId, session.IsBot);
    }

    private void CancelAllPendingReadyTimers()
    {
        if (_pendingReadyTimerTags.Count == 0)
            return;
        foreach (var (slot, tags) in _pendingReadyTimerTags)
        {
            foreach (string tag in tags)
                _services.State.CancelPlayerTimersBySlot(slot, tag);
        }
        _pendingReadyTimerTags.Clear();
    }

    internal readonly record struct ReadyCheck(int Slot, string Race, string Skill, bool Ultimate,
        int Round, int Reload, int Life);

    internal ReadyCheck CaptureReadyCheck(int slot, string race, SkillDefinition skill)
        => new(slot, race, skill.Key, skill.Trigger == SkillTrigger.PlayerUltimate,
            _roundTracker.CurrentRoundId, _reloadGeneration, GetLifeGeneration(slot));

    internal bool TryResolveReady(ReadyCheck check, IPlayerSession? liveSession, out UltimateReadyDecision decision)
    {
        decision = default;
        if (liveSession == null || liveSession.Slot != check.Slot) return false;

        bool sameLife = check.Round == _roundTracker.CurrentRoundId && _roundTracker.IsRoundActive
            && check.Reload == _reloadGeneration && check.Life == GetLifeGeneration(check.Slot);
        bool sameRace = liveSession.CurrentRaceKey.Equals(check.Race, StringComparison.OrdinalIgnoreCase)
            && liveSession.GetSkillLevel(check.Skill) > 0;
        bool ready = !liveSession.IsOnCooldown(check.Skill, out float remaining) || remaining <= 0.15f;
        // The native callback verifies identity and life before resolving the live session.
        return ShouldNotifyCooldownReady(
            wasOnCooldown: true, isNowReady: ready, isPlayerAlive: true,
            isSameRace: sameRace, isSameRoundOrLife: sameLife,
            modePref: liveSession.UltimateNotifications, serverDefaultMode: _services.Config.UltimateNotifications,
            soundEnabled: !check.Ultimate || (_services.Config.UltimateReadySound && liveSession.UltimateSounds),
            out decision);
    }

    /// <summary>
    /// Schedules a guarded ready toast/sound when an active skill's cooldown expires, verifying round,
    /// life/reload generation, player identity, active race, and cooldown state at fire time to suppress stale notifications.
    /// </summary>
    private void ScheduleCooldownReadyNotification(CCSPlayerController player, IPlayerSession session, SkillDefinition skill, float cooldown)
    {
        if (World.IsBot(player) || cooldown <= 0f)
            return;

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        var check = CaptureReadyCheck(slot, session.CurrentRaceKey, skill);
        string skillName = skill.Name;
        string tag = $"cd_ready_{check.Skill}";

        CancelPendingReadyTimer(slot, tag);
        TrackPendingReadyTimer(slot, tag);
        _services.State.SchedulePlayerTimer(player, cooldown, () =>
        {
            UntrackPendingReadyTimer(slot, tag);

            var live = World.Find(slot);
            if (!World.IsAlive(live) || World.IsBot(live!) || World.SteamId(live) != steamId) return;
            if (!TryResolveReady(check, _services.Sessions.GetSession(live), out var decision)) return;

            if (decision.PlaySound)
            {
                if (check.Ultimate) _services.Effects.PlayNotificationSound(live!, CooldownReadySoundEvent);
                else _services.Effects.PlaySound(live!, CooldownReadySoundEvent);
            }
            if (check.Ultimate && HasSkillHud?.Invoke(live!) == true) return;
            if (decision.SendInfobox)
                _services.Effects.PrintCenter(live!, $"{skillName} is ready!");
            if (decision.SendChat)
                _services.Effects.PrintChat(live!, $"{skillName} is ready!");
        }, repeat: false, tag: tag);
    }

    private bool TryActivateActiveSkill(CCSPlayerController player, IPlayerSession session, SkillTrigger trigger, string label)
    {
        if (!World.IsAlive(player))
        {
            if (World.IsValidPlayer(player))
                NotifyActiveSkill(player, session, $"You must be alive to use your {label}.", "HudChat.Message");
            return false;
        }

        return Activate(player, session, trigger, label,
            message => NotifyActiveSkill(player, session, message, "HudChat.Message"),
            (skill, seconds) => ScheduleCooldownReadyNotification(player, session, skill, seconds));
    }

    internal bool Activate(CCSPlayerController player, IPlayerSession session, SkillTrigger trigger, string label,
        Action<string> notify, Action<SkillDefinition, float> scheduleReady)
    {
        using var timing = Profiler?.Game("Skill.Active");
        if (session.SkillsDisabled)
        {
            notify("Your skills are currently disabled.");
            return false;
        }

        if (trigger == SkillTrigger.PlayerUltimate && session.UltimateBlocked)
        {
            notify("Your ultimate is currently blocked.");
            return false;
        }

        var race = _services.Sessions.GetRace(session.CurrentRaceKey);
        if (race == null)
            return false;

        var skill = race.Skills.FirstOrDefault(s => s.Trigger == trigger);
        if (skill == null)
        {
            notify($"Your race ({race.Name}) does not have an {label}.");
            return false;
        }

        int level = session.GetSkillLevel(skill.Key);
        if (level <= 0)
        {
            notify($"{skill.Name} is not leveled yet! (!spendskills)");
            return false;
        }

        if (session.IsOnCooldown(skill.Key, out float remaining))
        {
            notify($"{skill.Name} ready in {remaining:0.0}s");
            return false;
        }

        ISkillHandler? handler = null;
        if (!string.IsNullOrWhiteSpace(skill.CustomHandler))
            _handlers.TryGetValue(skill.CustomHandler, out handler);

        // Roll active skill chance when configured below 100%; apply normal cooldown on a failed roll
        // so players cannot spam-click a probabilistic ultimate/ability until it succeeds.
        if (handler is not IHandlesOwnChance)
        {
            float chance = skill.GetChance(level);
            if (chance < 100f && !SkillHelpers.RollChance(_services.Rng, chance))
            {
                notify($"{skill.Name} failed to activate.");
                float failCooldown = skill.GetCooldown(level);
                if (failCooldown > 0f)
                {
                    session.SetCooldown(skill.Key, failCooldown);
                    scheduleReady(skill, failCooldown);
                }
                return false;
            }
        }

        var ctx = new SkillContext
        {
            World = World,
            Services = _services,
            Owner = player,
            OwnerSession = session,
            Race = race,
            Skill = skill,
            SkillLevel = level,
            Trigger = trigger,
            Activated = true
        };

        if (handler != null)
        {
            try
            {
                using var actionTiming = Profiler?.Game("Handler", handler.Key);
                handler.Execute(ctx);
            }
            catch (Exception ex)
            {
                ctx.Activated = false;
                LogWarning($"[WCS2] Skill handler '{handler.Key}' failed on {trigger} (skill='{skill.Key}', race='{race.Key}'): {ex.Message}");
            }
        }
        else
        {
            var result = ExecuteActionList(ctx, skill.Actions);
            if (result.Succeeded == 0 || result.Failed > 0) ctx.SuppressPulse = true;
        }

        if (!session.IsBot && ctx.Activated && !ctx.SuppressPulse)
            NotifyWeekly(ctx);

        float cooldown = skill.GetCooldown(level);
        if (ctx.Activated && cooldown > 0f)
        {
            session.SetCooldown(skill.Key, cooldown);
            scheduleReady(skill, cooldown);
        }

        return ctx.Activated;
    }

    // --- Player & Round Lifecycle ---

    public void CleanupPlayer(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false)
    {
        AdvanceLifeGeneration(session.Slot, remove: isDisconnect);
        CancelPendingReadyTimers(session);

        if (isDisconnect)
        {
            _roundTracker.ClearPendingRespawn(session.Slot);
        }
        else if (player != null && World.IsAlive(player))
        {
            _roundTracker.ClearPendingRespawn(World.Slot(player));
        }

        if (player == null) return;

        var race = _services.Sessions.GetRace(session.CurrentRaceKey);
        bool raceHasEvasion = race != null && race.Skills.Any(s =>
            s.Actions.Any(a => string.Equals(a.Type, "evasion", StringComparison.OrdinalIgnoreCase)));

        if (isDisconnect || !World.IsValidPlayer(player) || !raceHasEvasion)
        {
            _evasionHistory.Clear(player, session);
        }

        foreach (var handler in _handlers.Values)
        {
            try
            {
                handler.OnCleanup(player, session, isDisconnect);
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{handler.Key}' failed during OnCleanup: {ex.Message}");
            }
        }
    }

    public void OnRoundStart()
    {
        _pickpocket.Reset();
        _roundTracker.MarkRoundStart();
        CancelAllPendingReadyTimers();
        foreach (var handler in _handlers.Values)
        {
            try
            {
                handler.OnRoundStart();
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{handler.Key}' failed during OnRoundStart: {ex.Message}");
            }
        }
    }

    public void OnRoundEnd()
    {
        _roundTracker.MarkRoundEnd();
        foreach (var handler in _handlers.Values)
        {
            try
            {
                handler.OnRoundEnd();
            }
            catch (Exception ex)
            {
                LogWarning($"[WCS2] Skill handler '{handler.Key}' failed during OnRoundEnd: {ex.Message}");
            }
        }
    }

    public void OnConfigReloaded()
    {
        _reloadGeneration++;
        CancelAllPendingReadyTimers();
    }

    // --- Victim Passives & Action Pipeline ---

    /// <summary>
    /// Processes passive victim modifiers (Evasion, Damage Absorb, Spiked Carapace mirror) during OnPlayerTakeDamagePre.
    /// Returns true if incoming damage was completely evaded.
    /// </summary>
    private bool ProcessVictimPassives(SkillContext ctx)
    {
        var victim = ctx.Owner;
        if (!World.IsAlive(victim))
            return false;

        // Only evaluate pre-damage evasion/absorb when DamageInfo is present (prevents double-execution if called on Post)
        if (ctx.DamageInfo == null)
            return false;

        int victimSlot = World.Slot(victim);

        // 1. Evasion (Night Elves passive Evasion & Shadow Hunter Big Bad Voodoo 75%)
        float evasionChance = _services.State.GetVictimEvasionChance(victimSlot);
        if (evasionChance > 0f && !ctx.IsSkillDamage && SkillHelpers.RollChance(_services.Rng, evasionChance))
        {
            ctx.CancelDamage = true;

            _services.State.IncrementVictimEvasionCount(victimSlot);
            PulseDefense(ctx, _services.State.IsVoodooActive(victimSlot)
                ? SkillStateKeys.TimedDodgeSource : SkillStateKeys.DodgeSource);

            if (_services.State.IsVoodooActive(victimSlot))
            {
                _services.State.IncrementVoodooEvadedCount(victimSlot);
            }

            if (World.CloneOrigin(victim) is { } dodge)
                _services.Effects.PlaySkillFx(SkillFx.Dodge, dodge, victim);
            _services.Effects.PrintCenter(victim, "Evaded attack!");
            return true;
        }

        if (!ctx.IsSkillDamage && ctx.Race.Key == "human_alliance" &&
            ctx.OwnerSession.GetSkillLevel("devotion_aura") > 0 && World.CloneOrigin(victim) is { } halo)
            _services.Effects.PlaySkillFx(SkillFx.Devotion, halo, victim);

        // 2. Damage absorption (passive Spiked Carapace / Frost Armor + timed Archon form)
        float passiveAbsorb = _services.State.GetVictimDamageAbsorb(victimSlot);
        float timedAbsorb = _services.State.GetTimedDamageAbsorb(victim);
        float absorb = MathF.Max(passiveAbsorb, timedAbsorb);
        if (absorb > 0f)
        {
            if (passiveAbsorb >= timedAbsorb) PulseDefense(ctx, SkillStateKeys.AbsorbSource);
            ctx.DamageMultiplier *= Math.Clamp(1.0f - absorb, 0.05f, 1.0f);
            if (World.CloneOrigin(victim) is { } shell)
            {
                var style = _services.Sessions.GetSession(victim)?.CurrentRaceKey == "cryomancer"
                    ? SkillFx.IceArmor : SkillFx.Shield;
                _services.Effects.PlaySkillFx(style, shell, victim);
            }
        }

        // 3. Spiked Carapace passive mirror damage (3..7 damage back to attacker).
        // Deferred via RunNextFrame so lethal reflection never invokes synchronous CommitSuicide + EventPlayerDeath
        // inside OnPlayerTakeDamagePre.
        if (!ctx.IsSkillDamage && ctx.Attacker != null && World.IsAlive(ctx.Attacker) && World.Slot(ctx.Attacker) != victimSlot)
        {
            _services.State.GetVictimMirror(victimSlot, out int mirrorMin, out int mirrorMax, out string reflectLabel, out bool mirrorBypass, out string mirrorType);
            if (mirrorMax > 0)
            {
                int mirrorDmg = SkillHelpers.RollInclusive(_services.Rng, Math.Max(1, mirrorMin), mirrorMax);
                int capturedRound = _roundTracker.CurrentRoundId;
                int attackerSlot = World.Slot(ctx.Attacker);
                ulong attackerSteamId = World.SteamId(ctx.Attacker);
                bool attackerIsBot = World.IsBot(ctx.Attacker);
                int mirrorVictimSlot = victimSlot;
                ulong victimSteamId = World.SteamId(victim);
                bool victimIsBot = World.IsBot(victim);
                string label = reflectLabel;

                _services.RunNextFrame(() =>
                {
                    try
                    {
                        if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                            return;

                        var liveAttacker = World.Find(attackerSlot);
                        if (!World.IsAlive(liveAttacker)
                            || World.IsBot(liveAttacker!) != attackerIsBot
                            || (!attackerIsBot && World.SteamId(liveAttacker) != attackerSteamId))
                            return;

                        var liveVictim = World.Find(mirrorVictimSlot);
                        if (!World.IsValidPlayer(liveVictim)
                            || World.IsBot(liveVictim!) != victimIsBot
                            || (!victimIsBot && World.SteamId(liveVictim) != victimSteamId))
                            return;

                        if (!IsValidCombatPair(liveVictim, liveAttacker))
                            return;

                        if (_services.Combat.DealDamage(liveAttacker, liveVictim, mirrorDmg, "world", ignoreArmor: mirrorBypass, damageType: mirrorType))
                        {
                            if (World.CloneOrigin(liveVictim) is { } from)
                                _services.Effects.PlaySkillFx(SkillFx.Reflect, from, liveVictim, World.CloneOrigin(liveAttacker));
                            _services.Effects.PrintCenter(liveAttacker, $"{label} reflected {mirrorDmg} damage!");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogWarning($"[WCS2] Deferred mirror damage failed: {ex.Message}");
                    }
                });
            }
        }

        return false;
    }

    /// <summary>
    /// Runs immediate primitives in order (aborting early if a primary action sets <c>ctx.Activated = false</c>)
    /// and schedules any delayed actions with captured slot/SteamID validation so stale controllers are never touched.
    /// </summary>
    private (int Succeeded, int Failed) ExecuteActionList(SkillContext ctx, IReadOnlyList<SkillActionConfig> actions)
    {
        int succeeded = 0;
        int failed = 0;
        if (actions.Count == 0)
            return (succeeded, failed);

        int capturedRound = _roundTracker.CurrentRoundId;
        List<(SkillActionConfig Action, ISkillPrimitive Primitive)>? pendingDelayed = null;

        foreach (var action in actions)
        {
            if (string.IsNullOrWhiteSpace(action.Type))
                continue;

            if (!_primitives.TryGetValue(action.Type, out var primitive))
            {
                LogWarning($"[WCS2] Unknown skill action primitive '{action.Type}' on {ctx.Trigger} (skill='{ctx.Skill?.Key ?? "none"}', race='{ctx.Race.Key}').");
                failed++;
                continue;
            }

            if (action.Delay > 0.001f)
            {
                pendingDelayed ??= new List<(SkillActionConfig, ISkillPrimitive)>();
                pendingDelayed.Add((action, primitive));
            }
            else
            {
                try
                {
                    using var actionTiming = Profiler?.Game("Primitive", action.Type);
                    primitive.Execute(ctx, action);
                }
                catch (Exception ex)
                {
                    LogWarning($"[WCS2] Skill action '{action.Type}' failed on {ctx.Trigger} (skill='{ctx.Skill?.Key ?? "none"}', race='{ctx.Race.Key}'): {ex.Message}");
                    failed++;
                    continue;
                }

                succeeded++;

                // If a primary action rejected activation (e.g. insufficient HP/cash, target immune, already frozen/slowed),
                // stop executing trailing visual/secondary actions in this skill's action pipeline.
                if (!ctx.Activated)
                    return (succeeded, failed);
            }
        }

        if (pendingDelayed == null || !ctx.Activated)
            return (succeeded, failed);

        // Delayed actions count as applied once scheduled (WCS-115); a failure
        // when they later run is logged there and cannot refund the purchase.
        succeeded += pendingDelayed.Count;

        // Capture value-type identities so delayed callbacks re-resolve live player handles safely
        var owner = _delayed.Capture(ctx.Owner);
        string capturedRaceKey = ctx.OwnerSession.CurrentRaceKey;
        var capturedServices = ctx.Services;
        var capturedRace = ctx.Race;
        var capturedTrigger = ctx.Trigger;
        float capturedDamageDealt = ctx.DamageDealt;
        string capturedWeaponName = ctx.WeaponName;
        bool capturedIsHeadshot = ctx.IsHeadshot;
        bool capturedIsSkillDamage = ctx.IsSkillDamage;
        bool capturedSuppressChat = ctx.SuppressGenericSpawnChat;

        Identity? CaptureTarget(CCSPlayerController? player) =>
            player != null && _delayed.Valid(player) ? _delayed.Capture(player) : null;

        var attacker = CaptureTarget(ctx.Attacker);
        var victim = CaptureTarget(ctx.Victim);

        bool isOffensiveTrigger = capturedTrigger is SkillTrigger.PlayerAttacker
            or SkillTrigger.PlayerVictim
            or SkillTrigger.PlayerUltimate
            or SkillTrigger.PlayerAbility;

        var scheduleOwner = ctx.Owner;

        foreach (var (capturedAction, capturedPrimitive) in pendingDelayed)
        {
            var capturedSkill = ctx.Skill;
            var spawnItemKey = ctx.SpawnItemKey;
            bool shop = ctx.IsShopAction;
            var buyer = ctx.OwnerSession as PlayerSession;
            var reservation = shop && buyer != null && capturedRace.TotalMaxHealth > 0
                ? buyer.ShopHealth.Reserve(capturedAction, World.Time) : null;
            bool sameLife = ctx.SameLifeReapply;
            bool attemptConsumed = ctx.SpawnWeaponAttemptConsumed;
            int capturedLevel = ctx.SkillLevel;

            void RunDelayed()
            {
                if (reservation != null) buyer!.ShopHealth.Release(reservation);
                if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                    return;

                var liveOwner = _delayed.Resolve(owner);
                if (liveOwner == null || (capturedTrigger != SkillTrigger.PlayerDeath && !_delayed.Alive(liveOwner)))
                    return;

                var liveSession = _services.Sessions.GetSession(liveOwner);
                if (liveSession == null)
                    return;

                // Abort if the player switched races (applies to both skill actions and race-lifecycle actions)
                if (!liveSession.CurrentRaceKey.Equals(capturedRaceKey, StringComparison.OrdinalIgnoreCase))
                    return;

                bool ResolveTarget(Identity? id, out CCSPlayerController? target)
                {
                    target = null;
                    if (id is not { } identity) return true;
                    var candidate = _delayed.Resolve(identity);
                    bool self = identity.Slot == owner.Slot;
                    if (candidate != null && (!isOffensiveTrigger ||
                        (_delayed.Alive(candidate) && (self || _delayed.Enemies(liveOwner, candidate)))))
                        target = candidate;

                    // Noncombat actions can still run without the original opponent.
                    return !isOffensiveTrigger || self || target != null;
                }

                if (!ResolveTarget(attacker, out var liveAttacker) || !ResolveTarget(victim, out var liveVictim))
                    return;

                var delayedCtx = new SkillContext
                {
                    World = World,
                    Services = capturedServices,
                    Owner = liveOwner,
                    OwnerSession = liveSession,
                    Race = capturedRace,
                    Skill = capturedSkill,
                    IsShopAction = shop,
                    SpawnItemKey = spawnItemKey,
                    SameLifeReapply = sameLife,
                    SpawnWeaponAttemptConsumed = attemptConsumed,
                    SkillLevel = capturedLevel,
                    Trigger = capturedTrigger,
                    Attacker = liveAttacker,
                    Victim = liveVictim,
                    DamageDealt = capturedDamageDealt,
                    WeaponName = capturedWeaponName,
                    IsHeadshot = capturedIsHeadshot,
                    IsSkillDamage = capturedIsSkillDamage,
                    SuppressGenericSpawnChat = capturedSuppressChat
                };

                try
                {
                    using var actionTiming = Profiler?.Game("Primitive", capturedAction.Type);
                    capturedPrimitive.Execute(delayedCtx, capturedAction);
                }
                catch (Exception ex)
                {
                    LogWarning($"[WCS2] Delayed skill action '{capturedAction.Type}' failed on {capturedTrigger} (skill='{capturedSkill?.Key ?? "none"}', race='{capturedRace.Key}'): {ex.Message}");
                }
            }

            if (capturedTrigger == SkillTrigger.PlayerDeath)
            {
                // PlayerDeath is followed immediately by ResetTransientState, so use a round-guarded plugin timer
                _services.AddTimer(capturedAction.Delay, RunDelayed, TimerFlags.STOP_ON_MAPCHANGE);
            }
            else
            {
                _delayed.Schedule(scheduleOwner, capturedAction.Delay, RunDelayed,
                    tag: $"action_{capturedSkill?.Key ?? "race"}_{capturedAction.Type}");
            }
        }

        return (succeeded, failed);
    }

    private bool IsValidCombatPair(CCSPlayerController attacker, CCSPlayerController victim)
    {
        bool ffa = _services.Sessions.IsFriendlyFireAllowed();
        return World.IsEnemy(attacker, victim, ffa);
    }

    private void LogWarning(string message) => _services.LogWarning(message);

    // --- Spawn Chat Summary Formatting ---

    /// <summary>
    /// Builds a compact color-coded summary tag (e.g. "Unholy Aura (+20% Speed)") for consolidated spawn chat output.
    /// </summary>
    internal static string FormatSpawnSkillSummary(SkillDefinition skill, int level)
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
                case "armor":
                {
                    int amt = action.GetLevelInt("amount", level, 0);
                    string armorMode = action.GetString("mode", "add").Trim().ToLowerInvariant();
                    if (amt != 0 || (armorMode == "set" && SkillHelpers.HasKey(action, "amount")))
                        tags.Add(armorMode == "set" ? $"{amt} Armor" : $"{(amt > 0 ? "+" : "")}{amt} Armor");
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
                    int pct;
                    if (SkillHelpers.HasKey(action, "alpha"))
                    {
                        int alpha = action.GetLevelInt("alpha", level, 255);
                        pct = (int)MathF.Round((255 - alpha) / 255f * 100f);
                    }
                    else
                    {
                        pct = (int)MathF.Round(action.GetLevelFloat("percent", level, 0f));
                    }
                    if (pct > 0) tags.Add($"{pct}% Invis");
                    break;
                }
                case "evasion":
                {
                    float ch = action.GetLevelFloat("chance", level, 0f);
                    if (ch > 0f) tags.Add($"{(int)MathF.Round(ch)}% Evasion");
                    break;
                }
                case "damage_resistance":
                {
                    float fraction = Math.Clamp(action.GetLevelFloat("resistance", level, 0f), 0f, 1f);
                    if (fraction > 0) tags.Add($"{MathF.Round(fraction * 100)}% {action.ResolveDamageType()} resistance");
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
                case "poison_smoke":
                {
                    float dmg = SkillHelpers.HasKey(action, "damage")
                        ? action.GetLevelFloat("damage", level, 5f)
                        : SkillHelpers.HasKey(action, "damage_per_tick")
                            ? action.GetLevelFloat("damage_per_tick", level, 5f)
                            : 5f;
                    float iv = action.GetLevelFloat("interval", level, 0.5f);
                    if (dmg > 0f) tags.Add($"{dmg:0.#}/{iv:0.##}s Poison");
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
                case "attack_speed":
                {
                    float mult = action.GetLevelFloat("multiplier", level, 1.0f);
                    if (mult > 1.01f) tags.Add($"+{(int)MathF.Round((mult - 1f) * 100f)}% Fire Rate");
                    break;
                }
                case "no_recoil":
                    tags.Add("No Recoil");
                    break;
                case "headshot_block":
                {
                    int charges = action.GetLevelInt("charges", level, 1);
                    if (charges > 0) tags.Add($"HS Block x{charges}");
                    break;
                }
                case "decoy_teleport":
                {
                    string trigOn = action.GetString("trigger_on", "land").Trim().ToLowerInvariant();
                    float maxDist = action.GetLevelFloat("max_distance", level, 2500f);
                    string modeTag = trigOn == "detonate" ? "Detonate" : "Land";
                    tags.Add(maxDist > 0f ? $"Decoy TP ({modeTag}, {(int)MathF.Round(maxDist)}u)" : $"Decoy TP ({modeTag})");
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
                "health" or "regen" or "respawn" or "revive_teammate" => ChatColors.Lime,
                "speed" or "longjump" or "air_dash" or "teleport_dash" or "attack_speed" => ChatColors.Yellow,
                "armor" or "gravity" or "freeze_immunity" or "fall_dmg_immunity" or "rewind" or "chain_lightning" or "spirit_walk" => ChatColors.LightBlue,
                "invisibility" or "silent_footsteps" => ChatColors.Silver,
                "evasion" or "ultimate_immunity" or "damage_absorb" or "vortex" or "shadow_step" or "archon" or "swap_position" or "headshot_block" or "hex_chicken" or "decoy_teleport" => ChatColors.LightPurple,
                "vampiric" or "bonus_damage" or "burn_dot" or "explosive_molotov" or "burn_immunity" => ChatColors.LightRed,
                "poison_smoke" or "soul_harvest" => ChatColors.Green,
                "give_levels" or "give_xp" or "give_weapon" or "instant_restock" or "steal_cash" => ChatColors.Gold,
                "player_scale" or "infinite_ammo" or "no_recoil" => ChatColors.Orange,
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
}
