using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using WCS2.Menus;
using WCS2.Services;
using WCS2.Skills;

namespace WCS2;

public sealed class WcsPlugin : BasePlugin, ISkillServices
{
    public override string ModuleName => "WCS2";
    public override string ModuleVersion => "1.3.4";
    public override string ModuleAuthor => "dAn!EL";
    public override string ModuleDescription => "Warcraft:Source (WCS) RPG mod for CS2 CounterStrikeSharp";

    private WcsConfig _config = new();
    private RaceRegistry _registry = null!;
    private SqliteWcsRepository _repo = null!;
    private PlayerStateManager _state = null!;
    private EffectsService _effects = null!;
    private WeaponService _weapons = null!;
    private ProgressionService _progression = null!;
    private CombatService _combat = null!;
    private Source2TraceEngine _tracer = null!;
    private TeleportService _teleport = null!;
    private ShopService _shop = null!;
    private BotRaceService _bots = null!;
    private UpdateService _updater = null!;
    private WcsMenuService _menus = null!;
    private ISkillExecutionEngine _engine = null!;
    private readonly Random _rng = new();
    private readonly HashSet<uint> _processedFireballs = new();
    private readonly Dictionary<int, Queue<bool>> _fireballThrowQueue = new();
    private CounterStrikeSharp.API.Modules.Timers.Timer? _restedXpTimer;
    private bool _unloaded;

    // ISkillServices implementation
    WcsConfig ISkillServices.Config => _config;
    IPlayerStateManager ISkillServices.State => _state;
    ICombatService ISkillServices.Combat => _combat;
    IWeaponService ISkillServices.Weapons => _weapons;
    IEffectsService ISkillServices.Effects => _effects;
    ITeleportService ISkillServices.Teleport => _teleport;
    ISessionProvider ISkillServices.Sessions => _progression;
    Random ISkillServices.Rng => _rng;
    CounterStrikeSharp.API.Modules.Timers.Timer ISkillServices.AddTimer(float delaySeconds, Action callback, TimerFlags? flags)
        => AddTimer(delaySeconds, callback, flags);
    void ISkillServices.RunNextFrame(Action action) => Server.NextFrame(action);

    public override void Load(bool hotReload)
    {
        string configDir = Path.Combine(ModuleDirectory, "configs");
        _registry = new RaceRegistry(Logger);
        _registry.EnsureConfigsSeeded(ModuleDirectory);
        _config = _registry.LoadConfig(configDir);
        _registry.LoadAll(configDir);

        string dbPath = Path.Combine(ModuleDirectory, "data", _config.DatabaseFile);
        _repo = new SqliteWcsRepository(dbPath, Logger);
        _repo.InitializeAsync().GetAwaiter().GetResult();

        _effects = new EffectsService(this, _config);
        _weapons = new WeaponService();
        _state = new PlayerStateManager(this);
        _progression = new ProgressionService(this, _config, _registry, _repo, _effects, Logger);
        _combat = new CombatService(_state, _effects, _progression);
        var gamedata = GamedataConfig.Load(configDir, Logger);
        _tracer = new Source2TraceEngine(Logger, _config.UseNativeTrace, gamedata);
        _teleport = new TeleportService(_weapons, _tracer, _rng);
        _shop = new ShopService(_registry, _progression, _effects);
        _bots = new BotRaceService(_config, _registry, _progression, _rng);
        _updater = new UpdateService(this, _config, Logger);
        ReloadMenuManagerConfig();
        _menus = new WcsMenuService(this, _config, _registry, _progression, _shop, _repo, _effects, _updater, ReloadWcs);

        _engine = new SkillExecutionEngine(this);
        _shop.BindEngine(_engine);
        _bots.BindEngine(_engine);

        _progression.OnRaceChanged += HandleRaceChanged;
        _progression.OnSkillsReset += HandleSkillsReset;

        RegisterListeners();
        RegisterGameEvents();
        RegisterCommands();
        RegisterTimers();

        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnCanAcquire, HookMode.Pre);

        if (hotReload)
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (p != null && p.IsValid && p.Connected == PlayerConnectedState.Connected)
                    _progression.EnsureSession(p);
            }
            EnsureServerTag();
        }
        else
        {
            AddTimer(3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
        }

        Logger.LogInformation("[WCS2] Loaded cleanly: {Races} races, {Items} items, {Prims} primitives, {Handlers} custom handlers.",
            _registry.Races.Count, _registry.Items.Count, _engine.RegisteredPrimitives.Count, _engine.RegisteredHandlers.Count);
    }

    public override void Unload(bool hotReload)
    {
        _unloaded = true;
        _restedXpTimer?.Kill();
        _restedXpTimer = null;

        try { VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnCanAcquire, HookMode.Pre); } catch { }
        try { UnhookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre); } catch { }
        _updater?.Dispose();
        _combat?.ClearPendingSkillKills();

        if (_progression != null && _engine != null && _state != null && _weapons != null)
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (p != null && p.IsValid)
                {
                    var s = _progression.GetTypedSession(p);
                    if (s != null) _engine.CleanupPlayer(p, s);
                    _state.ResetTransientState(p, isDisconnect: false);
                    _weapons.ClearRestrictions(p);
                }
            }

            _progression.SaveAllDirty();
        }

        if (_repo != null)
        {
            try { _repo.FlushAsync().GetAwaiter().GetResult(); } catch { }
            _repo.Dispose();
        }
    }

    private void RegisterListeners()
    {
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            if (!string.IsNullOrWhiteSpace(_config.DefaultBarrelModel))
                manifest.AddResource(_config.DefaultBarrelModel);
            if (!string.IsNullOrWhiteSpace(_config.DefaultTAgentModel))
                manifest.AddResource(_config.DefaultTAgentModel);
            if (!string.IsNullOrWhiteSpace(_config.DefaultCtAgentModel))
                manifest.AddResource(_config.DefaultCtAgentModel);
            manifest.AddResource("models/chicken/chicken.vmdl");
            manifest.AddResource("models/weapons/w_muzzlefireshape.vmdl");
            manifest.AddResource("particles/inferno_fx/molotov_fire01.vpcf");
            manifest.AddResource("particles/survival_fx/gas_cannister_impact.vpcf");
            manifest.AddResource("particles/ui/ui_electric_exp_glow.vpcf");
            manifest.AddResource("particles/explosions_fx/explosion_smokegrenade_distort.vpcf");
            manifest.AddResource("particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf");
        });

        RegisterListener<Listeners.OnTick>(() => _state.OnTick());

        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);

        RegisterListener<Listeners.CheckTransmit>(OnCheckTransmit);

        HookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre);

        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _processedFireballs.Clear();
            _fireballThrowQueue.Clear();
            _combat.ClearPendingSkillKills();
            _state.ResetAllOnMapChange();
            _weapons.ClearAllRestrictions();
            _effects.OnMapStart();
            _engine.OnRoundEnd();
            _updater.OnMapStart();
            // Re-apply after server.cfg / gamemode_*.cfg executes on map start
            AddTimer(3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
        });

        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _engine.OnRoundEnd();
            _combat.ClearPendingSkillKills();
            _state.ResetAllOnMapChange();
            _weapons.ClearAllRestrictions();
            _progression.SaveAllDirty();
        });

        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            _fireballThrowQueue.Remove(slot);
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p != null && p.IsValid)
            {
                var session = _progression.GetTypedSession(p);
                if (session != null) _engine.CleanupPlayer(p, session, isDisconnect: true);
            }
            _state.ResetTransientStateBySlot(slot);
            _weapons.ClearRestrictionsBySlot(slot);
            _progression.OnPlayerDisconnectBySlot(slot);
        });
    }

    private void RegisterGameEvents()
    {
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
                _progression.EnsureSession(player);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerDisconnect>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                _fireballThrowQueue.Remove(player.Slot);
                var session = _progression.GetTypedSession(player);
                if (session != null) _engine.CleanupPlayer(player, session, isDisconnect: true);
                _state.ResetTransientState(player, isDisconnect: true);
                _weapons.ClearRestrictions(player);
                _progression.OnPlayerDisconnect(player);
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerTeam>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                var session = _progression.GetTypedSession(player);
                if (session != null) _engine.CleanupPlayer(player, session);
                _state.ResetTransientState(player, isDisconnect: false);
                _weapons.ClearRestrictions(player);

                if (!player.IsBot && (ev.Team == (int)CsTeam.Terrorist || ev.Team == (int)CsTeam.CounterTerrorist))
                {
                    int slot = player.Slot;
                    AddTimer(1.5f, () =>
                    {
                        var p = Utilities.GetPlayerFromSlot(slot);
                        if (p != null && p.IsValid && !p.IsBot)
                            _updater.NotifyRootAdminOnTeamJoin(p);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerSpawn>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (player.Team != CsTeam.Terrorist && player.Team != CsTeam.CounterTerrorist)
                return HookResult.Continue;

            _progression.EnsureSession(player);
            int slot = player.Slot;

            // Defer 1 frame so pawn, health, and spawn weapons are fully initialized by CS2
            Server.NextFrame(() =>
            {
                if (_unloaded) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (!PlayerStateManager.TryGetAlivePawn(p, out var _)) return;

                var session = _progression.GetTypedSession(p);
                if (session == null) return;

                _engine.CleanupPlayer(p!, session);
                _state.ResetTransientState(p!, isDisconnect: false);
                _weapons.ClearRestrictions(p!);
                session.UltimateBlocked = false;
                session.SkillsDisabled = false;

                if (session.IsBot)
                {
                    _bots.SetupBotOnSpawn(p!, session);
                }
                else
                {
                    _progression.TryApplyPendingRaceOnSpawn(p!, session);
                    if (session.PendingSkillReset)
                    {
                        _progression.ApplySkillResetNow(p!, session);
                    }
                }

                var race = _registry.GetRace(session.CurrentRaceKey) ?? _registry.GetDefaultRace(_config.DefaultRace);
                if (race == null) return;

                // Apply race weapon restrictions
                if (race.AllowedWeapons.Count > 0)
                    _weapons.RestrictAllExcept(p!, race.AllowedWeapons);
                else if (race.RestrictedWeapons.Count > 0)
                    _weapons.RestrictWeapons(p!, race.RestrictedWeapons);

                _progression.ApplyClanTag(p!, session);

                // Fire race lifecycle spawn actions + skill player_spawn triggers (chat consolidated into 2 summary lines)
                _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, p!, session, race);
                var spawnSkills = new List<string>();
                var spawnCtx = new SkillContext
                {
                    Services = this,
                    Owner = p!,
                    OwnerSession = session,
                    Race = race,
                    Trigger = SkillTrigger.PlayerSpawn,
                    SpawnSummaryEntries = spawnSkills
                };
                _engine.TriggerEvent(SkillTrigger.PlayerSpawn, spawnCtx);

                // Re-apply active UntilDeath shop items
                _shop.ReapplySpawnItems(p!, session);

                // Snapshot spawn weapons for Reincarnation
                session.LastDeathWeapons = _weapons.SnapshotWeapons(p!);

                if (!session.IsBot)
                {
                    ScheduleSpawnSummary(p!, session, spawnSkills);
                    if (_config.SpawnText && session.TotalLevel < _config.SpawnTextDisableLevel)
                    {
                        _effects.PrintChat(p!, $"Playing {ChatColors.Green}{race.Name}{ChatColors.Default} (Lvl {session.RaceLevel}). Type {ChatColors.Yellow}!wcs{ChatColors.Default} for menu.");
                    }
                }
            });

            return HookResult.Continue;
        });

        // Pre-hook rewrites CommitSuicide deaths from lethal WCS2 skill damage into a single cleanly attributed EventPlayerDeath
        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var victim = ev.Userid;
            if (victim != null && victim.IsValid && _combat.TryConsumePendingSkillKill(victim.Slot, out var pending))
            {
                var att = Utilities.GetPlayerFromSlot(pending.AttackerSlot);
                if (att != null && att.IsValid
                    && att.IsBot == pending.AttackerIsBot
                    && (pending.AttackerIsBot || att.SteamID == pending.AttackerSteamId))
                {
                    ev.Attacker = att;
                    ev.Weapon = pending.WeaponHint;
                    ev.Headshot = false;

                    // Compensate CommitSuicide's -1 kill penalty on victim and credit +1 kill to attacker
                    if (victim.ActionTrackingServices?.MatchStats != null)
                    {
                        victim.ActionTrackingServices.MatchStats.Kills++;
                        Utilities.SetStateChanged(victim, "CCSPlayerController", "m_pActionTrackingServices");
                    }
                    if (att.ActionTrackingServices?.MatchStats != null)
                    {
                        att.ActionTrackingServices.MatchStats.Kills++;
                        Utilities.SetStateChanged(att, "CCSPlayerController", "m_pActionTrackingServices");
                    }
                }
            }
            return HookResult.Continue;
        }, HookMode.Pre);

        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var victim = ev.Userid;
            var attacker = ev.Attacker;
            var assister = ev.Assister;

            if (victim != null && victim.IsValid)
            {
                var vSession = _progression.GetTypedSession(victim);
                var vRace = vSession != null ? _registry.GetRace(vSession.CurrentRaceKey) : null;

                if (vSession != null && victim.PlayerPawn?.Value?.AbsOrigin is { } deathPos)
                {
                    vSession.LastDeathOrigin = new Vector(deathPos.X, deathPos.Y, deathPos.Z);
                }

                if (vSession != null && vRace != null)
                {
                    // ALWAYS invoke PlayerDeath on every death (even if victim has no death skills) so Blood Mage Phoenix pool can run!
                    var deathCtx = new SkillContext
                    {
                        Services = this,
                        Owner = victim,
                        OwnerSession = vSession,
                        Race = vRace,
                        Trigger = SkillTrigger.PlayerDeath,
                        Attacker = attacker,
                        Victim = victim,
                        WeaponName = ev.Weapon ?? string.Empty,
                        IsHeadshot = ev.Headshot
                    };
                    _engine.TriggerEvent(SkillTrigger.PlayerDeath, deathCtx);
                    _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerDeath, victim, vSession, vRace);
                    _shop.OnPlayerDeath(vSession);
                    _engine.CleanupPlayer(victim, vSession);
                }

                _state.ResetTransientState(victim, isDisconnect: false);
                _weapons.ClearRestrictions(victim);
            }

            if (attacker != null && attacker.IsValid && victim != null && victim.IsValid
                && attacker.Slot != victim.Slot
                && (_config.FfaEnabled || attacker.Team != victim.Team))
            {
                _progression.AwardKillXp(attacker, victim, ev.Weapon ?? string.Empty, ev.Headshot);

                var aSession = _progression.GetTypedSession(attacker);
                var aRace = aSession != null ? _registry.GetRace(aSession.CurrentRaceKey) : null;
                if (aSession != null && aRace != null)
                {
                    var killCtx = new SkillContext
                    {
                        Services = this,
                        Owner = attacker,
                        OwnerSession = aSession,
                        Race = aRace,
                        Trigger = SkillTrigger.PlayerKill,
                        Attacker = attacker,
                        Victim = victim,
                        WeaponName = ev.Weapon ?? string.Empty,
                        IsHeadshot = ev.Headshot
                    };
                    _engine.TriggerEvent(SkillTrigger.PlayerKill, killCtx);
                }
            }

            if (assister != null && assister.IsValid && victim != null && victim.IsValid
                && assister.Slot != victim.Slot && _config.AssistXp > 0
                && (_config.FfaEnabled || assister.Team != victim.Team))
            {
                _progression.GiveXp(assister, _config.AssistXp, "assist");
            }

            return HookResult.Continue;
        });

        RegisterEventHandler<EventPlayerJump>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid)
                _state.OnPlayerJump(ev.Userid);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventWeaponFire>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                _state.OnWeaponFire(player);

                float infChance = _state.GetInfiniteAmmoChance(player.Slot);
                if (infChance > 0f && PlayerStateManager.TryGetAlivePawn(player, out var firePawn))
                {
                    if (_rng.NextDouble() * 100.0 < infChance)
                    {
                        var weapon = firePawn.WeaponServices?.ActiveWeapon?.Value;
                        if (weapon != null && weapon.IsValid)
                        {
                            string wName = weapon.DesignerName ?? string.Empty;
                            bool isExcluded = wName.Contains("knife", StringComparison.OrdinalIgnoreCase)
                                              || wName.Contains("bayonet", StringComparison.OrdinalIgnoreCase)
                                              || wName.Contains("grenade", StringComparison.OrdinalIgnoreCase)
                                              || wName.Contains("molotov", StringComparison.OrdinalIgnoreCase)
                                              || wName.Contains("flashbang", StringComparison.OrdinalIgnoreCase)
                                              || wName.Contains("decoy", StringComparison.OrdinalIgnoreCase)
                                              || wName.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase)
                                              || wName.Equals("weapon_taser", StringComparison.OrdinalIgnoreCase)
                                              || wName.Equals("weapon_healthshot", StringComparison.OrdinalIgnoreCase);

                            if (!isExcluded)
                            {
                                int maxClip = weapon.VData?.MaxClip1 ?? 0;
                                if (maxClip > 0 && weapon.Clip1 >= 0 && weapon.Clip1 < maxClip)
                                {
                                    weapon.Clip1 += 1;
                                    Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
                                }
                            }
                        }
                    }
                }
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventItemPickup>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                int slot = player.Slot;
                Server.NextFrame(() =>
                {
                    if (_unloaded) return;
                    var p = Utilities.GetPlayerFromSlot(slot);
                    if (p == null || !p.IsValid) return;
                    _state.ReapplyRenderState(p);
                    var s = _progression.GetTypedSession(p);
                    if (s != null && p.PawnIsAlive)
                        s.LastDeathWeapons = _weapons.SnapshotWeapons(p);
                });
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventItemEquip>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
                _state.ReapplyRenderState(player);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventRoundStart>((ev, _) =>
        {
            _processedFireballs.Clear();
            _fireballThrowQueue.Clear();
            _combat.ClearPendingSkillKills();
            _state.ClearAllRoundProcCounts();
            _bots.OnRoundStart();
            _engine.OnRoundStart();
            foreach (var p in Utilities.GetPlayers())
            {
                if (p == null || !p.IsValid) continue;
                var s = _progression.GetTypedSession(p);
                if (s == null) continue;
                s.ResetAllCooldowns();
                var r = _registry.GetRace(s.CurrentRaceKey);
                if (r != null)
                    _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerRoundStart, p, s, r);
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventRoundEnd>((ev, _) =>
        {
            _engine.OnRoundEnd();
            CsTeam winner = (CsTeam)ev.Winner;
            var sessions = new List<PlayerSession>();

            foreach (var p in Utilities.GetPlayers())
            {
                if (p == null || !p.IsValid || p.Connected != PlayerConnectedState.Connected) continue;
                var s = _progression.GetTypedSession(p);
                if (s == null) continue;
                sessions.Add(s);

                var r = _registry.GetRace(s.CurrentRaceKey);
                if (r != null)
                    _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerRoundEnd, p, s, r);

                if (p.Team == winner && _config.RoundWinXp > 0)
                    _progression.GiveXp(p, _config.RoundWinXp, "round win");
                else if (p.PawnIsAlive && p.Team != winner && (p.Team == CsTeam.Terrorist || p.Team == CsTeam.CounterTerrorist) && _config.RoundSurvivalXp > 0)
                    _progression.GiveXp(p, _config.RoundSurvivalXp, "surviving the round");

                _engine.CleanupPlayer(p, s);
            }

            _shop.OnRoundEnd(sessions);
            _progression.SaveAllDirty();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventGrenadeThrown>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;

            string weapon = (ev.Weapon ?? string.Empty).Trim();
            bool isMolotov = weapon.Equals("molotov", StringComparison.OrdinalIgnoreCase)
                             || weapon.Equals("weapon_molotov", StringComparison.OrdinalIgnoreCase);
            bool isIncendiary = weapon.Equals("incgrenade", StringComparison.OrdinalIgnoreCase)
                                || weapon.Equals("weapon_incgrenade", StringComparison.OrdinalIgnoreCase);
            if (!isMolotov && !isIncendiary)
                return HookResult.Continue;

            if (!_fireballThrowQueue.TryGetValue(player.Slot, out var throwQueue))
            {
                throwQueue = new Queue<bool>();
                _fireballThrowQueue[player.Slot] = throwQueue;
            }
            if (!isMolotov && !cfg.IncludeIncendiary)
            {
                throwQueue.Enqueue(true);
                return HookResult.Continue;
            }
            throwQueue.Enqueue(false);

            int slot = player.Slot;
            Server.NextFrame(() =>
            {
                if (_unloaded) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (!PlayerStateManager.TryGetAlivePawn(p, out var pawn)) return;
                if (!_state.TryGetExplosiveMolotov(slot, out var activeCfg)) return;

                CMolotovProjectile? molotov = null;
                foreach (var name in new[] { "molotov_projectile", "incgrenade_projectile" })
                {
                    foreach (var ent in Utilities.FindAllEntitiesByDesignerName<CMolotovProjectile>(name))
                    {
                        if (ent == null || !ent.IsValid) continue;
                        if (_processedFireballs.Contains(ent.Index)) continue;
                        if (ent.Thrower?.Value?.Index != pawn.Index) continue;
                        if (molotov == null || ent.Index > molotov.Index)
                            molotov = ent;
                    }
                }

                if (molotov == null || !molotov.IsValid) return;
                _processedFireballs.Add(molotov.Index);

                if (activeCfg.LaunchSpeed > 0f && pawn.AbsOrigin is { } pawnOrigin)
                {
                    float eyeZ = pawn.CameraServices?.OldPlayerViewOffsetZ > 0f
                        ? pawn.CameraServices.OldPlayerViewOffsetZ
                        : 64f;
                    var eyePos = new Vector(pawnOrigin.X, pawnOrigin.Y, pawnOrigin.Z + eyeZ);
                    var angles = pawn.EyeAngles;
                    float pitchRad = angles.X * (MathF.PI / 180f);
                    float yawRad = angles.Y * (MathF.PI / 180f);
                    float cosPitch = MathF.Cos(pitchRad);
                    var forward = new Vector(
                        cosPitch * MathF.Cos(yawRad),
                        cosPitch * MathF.Sin(yawRad),
                        -MathF.Sin(pitchRad));

                    var spawnPos = new Vector(
                        eyePos.X + forward.X * 16f,
                        eyePos.Y + forward.Y * 16f,
                        eyePos.Z + forward.Z * 16f);
                    float speed = Math.Clamp(activeCfg.LaunchSpeed, 50f, 3500f);
                    var velocity = new Vector(forward.X * speed, forward.Y * speed, forward.Z * speed);
                    molotov.Teleport(spawnPos, molotov.AbsRotation ?? QAngle.Zero, velocity);
                }

                if (activeCfg.FireballVisuals)
                {
                    if (!string.IsNullOrWhiteSpace(activeCfg.FireballModel))
                        molotov.SetModel(activeCfg.FireballModel);

                    molotov.Render = Color.OrangeRed;
                    Utilities.SetStateChanged(molotov, "CBaseModelEntity", "m_clrRender");

                    if (!string.IsNullOrWhiteSpace(activeCfg.TrailParticle) && molotov.AbsOrigin is { } mPos)
                    {
                        _effects.SpawnParticle(mPos, activeCfg.TrailParticle, 5f, molotov);
                    }
                }
            });

            return HookResult.Continue;
        });

        RegisterEventHandler<EventMolotovDetonate>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;
            bool throwExcluded = _fireballThrowQueue.TryGetValue(player.Slot, out var throwQueue)
                                 && throwQueue.Count > 0
                                 && throwQueue.Dequeue();
            if (!cfg.IncludeIncendiary && throwExcluded)
                return HookResult.Continue;

            var origin = new Vector(ev.X, ev.Y, ev.Z);
            float radius = MathF.Max(1f, cfg.Radius);

            foreach (var enemy in _combat.GetPlayersInRadius(origin, radius, teamFilter: null, exclude: player, aliveOnly: true))
            {
                if (enemy.Team != CsTeam.Terrorist && enemy.Team != CsTeam.CounterTerrorist) continue;
                if (!_config.FfaEnabled && enemy.Team == player.Team) continue;
                if (!PlayerStateManager.TryGetAlivePawn(enemy, out var enemyPawn) || enemyPawn.AbsOrigin is not { } enemyOrigin) continue;

                float dx = enemyOrigin.X - origin.X;
                float dy = enemyOrigin.Y - origin.Y;
                float dz = enemyOrigin.Z - origin.Z;
                float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist > radius) continue;

                float falloff = MathF.Max(0f, 1f - (dist / radius));
                float dmg = MathF.Max(cfg.MinDamage, MathF.Floor(cfg.BaseDamage * falloff));
                if (dmg > 0f)
                {
                    _combat.DealDamage(enemy, player, dmg, "molotov", ignoreArmor: false, isSkillDamage: true);
                }
            }

            if (!string.IsNullOrWhiteSpace(cfg.ImpactParticle1))
            {
                _effects.SpawnParticle(new Vector(origin.X, origin.Y, origin.Z + 10f), cfg.ImpactParticle1, 3f);
            }
            if (!string.IsNullOrWhiteSpace(cfg.ImpactParticle2))
            {
                _effects.SpawnParticle(origin, cfg.ImpactParticle2, 3f);
            }

            return HookResult.Continue;
        });

        RegisterEventHandler<EventBombPlanted>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && _config.BombPlantXp > 0)
                _progression.GiveXp(ev.Userid, _config.BombPlantXp, "planting the bomb");
            return HookResult.Continue;
        });

        RegisterEventHandler<EventBombExploded>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && _config.BombExplodeXp > 0)
                _progression.GiveXp(ev.Userid, _config.BombExplodeXp, "bomb detonation");
            return HookResult.Continue;
        });

        RegisterEventHandler<EventBombDefused>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && _config.BombDefuseXp > 0)
                _progression.GiveXp(ev.Userid, _config.BombDefuseXp, "defusing the bomb");
            return HookResult.Continue;
        });

        RegisterEventHandler<EventHostageRescued>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && _config.HostageRescueXp > 0)
                _progression.GiveXp(ev.Userid, _config.HostageRescueXp, "rescuing a hostage");
            return HookResult.Continue;
        });
    }

    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn victimPawn, CTakeDamageInfo info)
    {
        if (victimPawn == null || !victimPawn.IsValid) return HookResult.Continue;
        if (_combat.IsApplyingSkillDamage) return HookResult.Continue;

        var victim = victimPawn.OriginalController?.Value;
        if (victim == null || !victim.IsValid) return HookResult.Continue;

        // 1. Godmode check
        if (_state.IsGodMode(victim))
        {
            info.Damage = 0f;
            return HookResult.Handled;
        }

        // 2. Fall damage immunity
        if (((DamageTypes_t)info.BitsDamageType & DamageTypes_t.DMG_FALL) != 0 && _state.IsFallDamageImmune(victim))
        {
            info.Damage = 0f;
            return HookResult.Handled;
        }

        // 3. Headshot immunity
        bool isHeadshot = info.GetHitGroup() == HitGroup_t.HITGROUP_HEAD;
        if (isHeadshot && _state.IsHeadshotImmune(victim))
        {
            info.Damage = 0f;
            return HookResult.Handled;
        }

        // 3b. Burn / fire immunity (runs BEFORE isPvp check so it also blocks the player's own Molotov/Incendiary fire)
        if (_state.IsBurnImmune(victim))
        {
            bool isBurnDamage = ((DamageTypes_t)info.BitsDamageType & DamageTypes_t.DMG_BURN) != 0;
            if (!isBurnDamage)
            {
                string infName = info.Inflictor?.Value?.DesignerName ?? string.Empty;
                string abName = info.Ability?.Value?.DesignerName ?? string.Empty;
                isBurnDamage = infName.Equals("inferno", StringComparison.OrdinalIgnoreCase)
                               || infName.Equals("entityflame", StringComparison.OrdinalIgnoreCase)
                               || infName.Equals("env_fire", StringComparison.OrdinalIgnoreCase)
                               || abName.Equals("inferno", StringComparison.OrdinalIgnoreCase);
            }
            if (isBurnDamage)
            {
                info.Damage = 0f;
                return HookResult.Handled;
            }
        }

        // Resolve attacker controller
        CCSPlayerController? attacker = null;
        var attackerEnt = info.Attacker?.Value;
        if (attackerEnt != null && attackerEnt.IsValid)
        {
            if (attackerEnt.DesignerName == "player")
            {
                var attPawn = new CCSPlayerPawn(attackerEnt.Handle);
                attacker = attPawn.OriginalController?.Value;
            }
            else if (attackerEnt.DesignerName == "cs_player_controller")
            {
                attacker = new CCSPlayerController(attackerEnt.Handle);
            }
        }

        bool isPvp = attacker != null && attacker.IsValid && attacker.Slot != victim.Slot
                     && (_config.FfaEnabled || attacker.Team != victim.Team);
        if (!isPvp) return HookResult.Continue;

        string weaponName = info.Ability?.Value?.DesignerName
                            ?? info.Inflictor?.Value?.DesignerName
                            ?? attacker!.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName
                            ?? string.Empty;

        bool modified = false;

        // 4. Victim triggers (evasion, damage absorb, thorns, mirror, etc.)
        var vSession = _progression.GetTypedSession(victim);
        var vRace = vSession != null ? _registry.GetRace(vSession.CurrentRaceKey) : null;
        if (vSession != null && vRace != null)
        {
            var victimCtx = new SkillContext
            {
                Services = this,
                Owner = victim,
                OwnerSession = vSession,
                Race = vRace,
                Trigger = SkillTrigger.PlayerVictim,
                Attacker = attacker,
                Victim = victim,
                DamageInfo = info,
                DamageDealt = info.Damage,
                WeaponName = weaponName,
                IsHeadshot = isHeadshot,
                IsSkillDamage = false
            };
            _engine.TriggerEvent(SkillTrigger.PlayerVictim, victimCtx);

            if (victimCtx.CancelDamage)
            {
                info.Damage = 0f;
                return HookResult.Handled;
            }
            if (MathF.Abs(victimCtx.DamageMultiplier - 1.0f) > 0.001f)
            {
                info.Damage = MathF.Max(0f, info.Damage * victimCtx.DamageMultiplier);
                modified = true;
            }
        }

        // 5. Attacker triggers (fires ONCE on Pre-damage so bonus damage/vampiric/crit/slow/freeze/burn never double-fire!)
        var aSession = _progression.GetTypedSession(attacker!);
        var aRace = aSession != null ? _registry.GetRace(aSession.CurrentRaceKey) : null;
        if (aSession != null && aRace != null)
        {
            var attackerCtx = new SkillContext
            {
                Services = this,
                Owner = attacker!,
                OwnerSession = aSession,
                Race = aRace,
                Trigger = SkillTrigger.PlayerAttacker,
                Attacker = attacker,
                Victim = victim,
                DamageInfo = info,
                DamageDealt = info.Damage,
                WeaponName = weaponName,
                IsHeadshot = isHeadshot,
                IsSkillDamage = false
            };
            _engine.TriggerEvent(SkillTrigger.PlayerAttacker, attackerCtx);

            if (MathF.Abs(attackerCtx.DamageMultiplier - 1.0f) > 0.001f || attackerCtx.BonusDamage > 0f)
            {
                info.Damage = MathF.Max(0f, info.Damage * attackerCtx.DamageMultiplier + attackerCtx.BonusDamage);
                modified = true;
            }
        }

        // Timed attacker damage multiplier (e.g. Archon form)
        float timedAttDmgMult = _state.GetDamageMultiplier(attacker!);
        if (MathF.Abs(timedAttDmgMult - 1.0f) > 0.001f)
        {
            info.Damage = MathF.Max(0f, info.Damage * timedAttDmgMult);
            modified = true;
        }

        // 6. Post-attacker lethal-save phase (e.g. cheat_death) evaluated against FINAL post-absorb + post-attacker damage
        if (vSession != null && vRace != null && info.Damage >= victimPawn.Health)
        {
            var lethalCtx = new SkillContext
            {
                Services = this,
                Owner = victim,
                OwnerSession = vSession,
                Race = vRace,
                Trigger = SkillTrigger.PlayerVictim,
                Attacker = attacker,
                Victim = victim,
                DamageInfo = info,
                DamageDealt = info.Damage,
                WeaponName = weaponName,
                IsHeadshot = isHeadshot,
                IsSkillDamage = false,
                IsLethalSavePhase = true
            };
            _engine.TriggerEvent(SkillTrigger.PlayerVictim, lethalCtx);

            if (lethalCtx.CancelDamage)
            {
                info.Damage = 0f;
                return HookResult.Handled;
            }
        }

        return modified ? HookResult.Changed : HookResult.Continue;
    }

    private void OnCheckTransmit(CCheckTransmitInfoList infoList)
    {
        if (!_state.HasAnyCheckTransmitFilters()) return;

        // Cache players once per CheckTransmit batch
        var hiddenPawns = new List<(CCSPlayerController Player, CCSPlayerPawn Pawn)>();
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive) continue;
            if (_state.IsPlayerHiddenFromEnemies(p.Slot) && p.PlayerPawn?.Value is { IsValid: true } pawn)
            {
                hiddenPawns.Add((p, pawn));
            }
        }

        // Cache disguise props once per CheckTransmit batch (avoid FindAllEntitiesByDesignerName inside viewer loop)
        var disguiseProps = _state.GetActiveDisguiseProps();

        foreach ((CCheckTransmitInfo info, CCSPlayerController? viewer) in infoList)
        {
            if (viewer == null || !viewer.IsValid) continue;

            // Hide alpha==0 invisible players & their weapons/wearables from enemies
            foreach (var (hiddenPlayer, hiddenPawn) in hiddenPawns)
            {
                if (hiddenPlayer.Slot == viewer.Slot) continue;
                if (!_config.FfaEnabled && hiddenPlayer.Team == viewer.Team) continue;

                info.TransmitEntities.Remove(hiddenPawn);
                if (hiddenPawn.WeaponServices?.MyWeapons != null)
                {
                    foreach (var w in hiddenPawn.WeaponServices.MyWeapons)
                    {
                        if (w?.Value is { IsValid: true } weapon)
                            info.TransmitEntities.Remove(weapon);
                    }
                }
                if (hiddenPawn.MyWearables != null)
                {
                    foreach (var w in hiddenPawn.MyWearables)
                    {
                        if (w?.Value is { IsValid: true } wear)
                            info.TransmitEntities.Remove(wear);
                    }
                }
            }

            // Hide prop disguises from their own wearer so first-person view stays clear
            foreach (var (ownerSlot, prop) in disguiseProps)
            {
                if (ownerSlot == viewer.Slot)
                {
                    info.TransmitEntities.Remove(prop);
                }
            }
        }
    }

    private HookResult OnCanAcquire(DynamicHook hook)
    {
        var itemServices = hook.GetParam<CCSPlayer_ItemServices>(0);
        var econView = hook.GetParam<CEconItemView>(1);
        if (itemServices == null || econView == null) return HookResult.Continue;

        var pawn = itemServices.Pawn?.Value;
        var player = pawn?.Controller?.Value?.As<CCSPlayerController>();
        if (player == null || !player.IsValid) return HookResult.Continue;

        var vdata = VirtualFunctions.GetCSWeaponDataFromKey(-1, econView.ItemDefinitionIndex.ToString());
        if (vdata == null || string.IsNullOrEmpty(vdata.Name)) return HookResult.Continue;

        if (!_weapons.IsWeaponAllowed(player, vdata.Name))
        {
            hook.SetReturn(AcquireResult.NotAllowedByProhibition);
            return HookResult.Handled;
        }
        return HookResult.Continue;
    }

    private void RegisterCommands()
    {
        // Menus & Information
        AddCommand("css_wcs", "Open WCS main menu", (p, _) => { if (p != null) _menus.OpenMainMenu(p); });
        AddCommand("css_wcsmenu", "Open WCS main menu", (p, _) => { if (p != null) _menus.OpenMainMenu(p); });
        AddCommand("css_changerace", "Change WCS race", (p, info) =>
        {
            if (p == null) return;
            string? query = info.ArgCount > 1 ? info.ArgString.Trim() : null;
            _menus.OpenChangeRaceCategories(p, null, query);
        });
        AddCommand("css_spendskills", "Spend WCS skill points", (p, _) => { if (p != null) _menus.OpenSpendSkillsMenu(p); });
        AddCommand("css_showskills", "Show current race skills", (p, _) => { if (p != null) _menus.PrintMySkills(p); });
        AddCommand("css_resetskills", "Reset current race skills", (p, _) => { if (p != null) _progression.ResetSkills(p); });
        AddCommand("css_shopmenu", "Open WCS shop menu", (p, _) => { if (p != null) _menus.OpenShopMenu(p); });
        AddCommand("css_shopinfo", "Show WCS shop item info", (p, _) => { if (p != null) _menus.PrintShopInfo(p); });
        AddCommand("css_raceinfo", "View race details", (p, info) =>
        {
            if (p == null) return;
            string? query = info.ArgCount > 1 ? info.ArgString.Trim() : null;
            _menus.OpenRaceInfoCategories(p, null, query);
        });
        AddCommand("css_myraceinfo", "Show info for your current race", (p, _) =>
        {
            if (p == null) return;
            var s = _progression.GetTypedSession(p);
            var r = s != null ? _registry.GetRace(s.CurrentRaceKey) : null;
            if (r != null) _menus.PrintRaceInfo(p, r);
        });
        AddCommand("css_myinfo", "Show your skills and XP", (p, _) => { if (p != null) _menus.PrintMySkills(p); });
        AddCommand("css_showxp", "Show your XP and rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_playerinfo", "Inspect online players", (p, _) => { if (p != null) _menus.OpenPlayerInfoMenu(p); });
        AddCommand("css_wcstop", "Show WCS top 10", (p, _) => { if (p != null) _menus.ShowTopPlayers(p); });
        AddCommand("css_wcsrank", "Show your WCS rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_rank", "Show your WCS rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_wcshelp", "Show WCS help", (p, _) => { if (p != null) _menus.PrintHelp(p); });
        AddCommand("css_wcsbank", "Open WCS Level Bank", (p, _) => { if (p != null) _menus.OpenLevelBankMenu(p); });
        AddCommand("css_levelbank", "Open WCS Level Bank", (p, _) => { if (p != null) _menus.OpenLevelBankMenu(p); });
        AddCommand("css_settings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        AddCommand("css_wcssettings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        AddCommand("css_wcsadmin", "Open WCS Admin menu", (p, _) => { if (p != null) _menus.OpenAdminMenu(p); });

        // Active Ultimate & Ability Binds (console & chat!)
        void TriggerUlt(CCSPlayerController? p, CommandInfo _)
        {
            if (p == null || !p.IsValid) return;
            var s = _progression.GetTypedSession(p);
            if (s != null) _engine.TryActivateUltimate(p, s);
        }
        void TriggerAbil(CCSPlayerController? p, CommandInfo _)
        {
            if (p == null || !p.IsValid) return;
            var s = _progression.GetTypedSession(p);
            if (s != null) _engine.TryActivateAbility(p, s);
        }

        AddCommand("ultimate", "Activate WCS Ultimate", TriggerUlt);
        AddCommand("css_ultimate", "Activate WCS Ultimate", TriggerUlt);
        AddCommand("ability", "Activate WCS Ability", TriggerAbil);
        AddCommand("css_ability", "Activate WCS Ability", TriggerAbil);

        // Optional Inspect-key (F / +lookatweapon) ultimate trigger for players who enable it in Settings
        AddCommandListener("+lookatweapon", (player, _) =>
        {
            if (_config.AllowInspectUltimateBind && player != null && player.IsValid && player.PawnIsAlive)
            {
                // Do not trigger ultimate while a WCS/CS2MenuManager menu is open (F is used to confirm menu items)
                if (CS2MenuManager.API.Class.MenuManager.GetActiveMenu(player) != null)
                    return HookResult.Continue;

                var s = _progression.GetTypedSession(player);
                if (s != null && s.InspectUltimate)
                    _engine.TryActivateUltimate(player, s);
            }
            return HookResult.Continue;
        }, HookMode.Pre);

        // Admin reload command (server console or WCS admin)
        AddCommand("wcs_reload", "Reload WCS configs, gamedata, races, and items", (p, _) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p)) return;
            ReloadWcs(p);
        });

        // Root-Admin / console command to trigger an immediate async GitHub update check
        AddCommand("wcs_update_check", "Check GitHub for WCS2 updates (console/root-admin only)", (p, _) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can check for updates.");
                return;
            }
            if (p != null)
                _effects.PrintChat(p, "Checking GitHub for WCS2 updates...");
            else
                Logger.LogInformation("[WCS2] Checking GitHub for updates...");

            _updater.TriggerManualCheck(p);
        });

        // Diagnostic command (server console or WCS admin) to safely verify aligned Source2TraceEngine live
        AddCommand("wcs_tracetest", "Run Source2TraceEngine line+hull self-test (console/admin only)", (p, _) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p)) return;
            var spawnOrigin = _teleport.GetRandomTeamSpawn(CsTeam.CounterTerrorist)
                              ?? _teleport.GetRandomTeamSpawn(CsTeam.Terrorist)
                              ?? new Vector(0f, 0f, 64f);
            var origin3 = new System.Numerics.Vector3(spawnOrigin.X, spawnOrigin.Y, spawnOrigin.Z);
            string report = _tracer.RunDiagnosticSelfTest(origin3);
            string msg = $"[WCS2] wcs_tracetest @ ({origin3.X:F0},{origin3.Y:F0},{origin3.Z:F0}): {report}";
            Logger.LogInformation("{Msg}", msg);
            if (p != null) _effects.PrintChat(p, msg);
            else Server.PrintToConsole(msg);
        });

        // Version query command (server console, RCON, or player console)
        AddCommand("wcs2_version", "Print the currently running WCS2 version", (p, info) =>
        {
            string msg = $"[WCS2] Version {ModuleVersion}";
            if (p != null)
            {
                _effects.PrintChat(p, $"Version {ModuleVersion}");
                info.ReplyToCommand(msg);
            }
            else
            {
                Logger.LogInformation("{Msg}", msg);
                Server.PrintToConsole(msg);
            }
        });
    }

    private void EnsureServerTag()
    {
        try
        {
            string rawTag = _config.ServerTag ?? string.Empty;
            string tag = rawTag
                .Replace("\"", string.Empty)
                .Replace(";", string.Empty)
                .Replace(",", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty)
                .Trim();

            if (string.IsNullOrEmpty(tag))
                return;

            var svTags = ConVar<string>.Find("sv_tags");
            if (svTags == null)
            {
                Logger.LogWarning("[WCS2] Could not find sv_tags ConVar to append '{Tag}'.", tag);
                return;
            }

            string current = svTags.Value ?? string.Empty;
            var tags = current
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();

            if (tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
                return;

            tags.Add(tag);
            string updated = string.Join(",", tags)
                .Replace("\"", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty);
            // Execute via server console so Source 2 triggers the sv_tags change callback / Steam master update
            Server.ExecuteCommand($"sv_tags \"{updated}\"");
            Logger.LogInformation("[WCS2] Added '{Tag}' to sv_tags (now: '{Tags}').", tag, updated);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[WCS2] Failed to update sv_tags.");
        }
    }

    internal void ReloadWcs(CCSPlayerController? caller = null)
    {
        if (caller != null && !_menus.IsWcsAdmin(caller)) return;
        string configDir = Path.Combine(ModuleDirectory, "configs");
        _registry.EnsureConfigsSeeded(ModuleDirectory);
        _config = _registry.LoadConfig(configDir, fallback: _config);
        _updater.UpdateConfig(_config);
        _progression.UpdateConfig(_config);
        _effects.UpdateConfig(_config);
        _bots.UpdateConfig(_config);
        _menus.UpdateConfig(_config);
        _registry.LoadAll(configDir);
        var gamedata = GamedataConfig.Load(configDir, Logger);
        _tracer.Reload(_config.UseNativeTrace, gamedata);
        ReloadMenuManagerConfig();
        EnsureServerTag();
        RestartRestedXpTimer();
        string msg = $"Reloaded WCS: {_registry.Races.Count} races, {_registry.Items.Count} items (use_native_trace={_config.UseNativeTrace}, gamedata_mode={gamedata.ResolutionMode}, tracer_available={_tracer.IsAvailable}).";
        if (caller != null) _effects.PrintChat(caller, msg);
        else Logger.LogInformation("[WCS2] {Msg}", msg);
    }

    private void ReloadMenuManagerConfig()
    {
        try
        {
            // CS2MenuManager does not auto-load shared/CS2MenuManager/config.toml unless
            // ReloadConfig() is invoked; without it, [Buttons]/[WasdMenu]/[Lang] stay empty
            // and WasdMenu renders raw "ScrollKey | SelectKey | ExitKey" instead of W/S, E, Tab.
            CS2MenuManager.API.Class.MenuManager.ReloadConfig();
            Logger.LogInformation("[WCS2] Loaded CS2MenuManager config.toml cleanly.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "[WCS2] Could not load shared/CS2MenuManager/config.toml; menu key hints may use defaults.");
        }
    }

    private void RestartRestedXpTimer()
    {
        _restedXpTimer?.Kill();
        _restedXpTimer = null;
        if (_config.RestedXpEnabled && _config.RestedXpOnlineIntervalSeconds > 0)
        {
            _restedXpTimer = AddTimer(_config.RestedXpOnlineIntervalSeconds, () => _progression.TickOnlineRestedXp(), TimerFlags.REPEAT);
        }
    }

    private void RegisterTimers()
    {
        RestartRestedXpTimer();

        // Periodic background flush of dirty player sessions
        AddTimer(60f, () => _progression.SaveAllDirty(), TimerFlags.REPEAT);

        // Periodic bot ability / ultimate triggers
        AddTimer(8f, () => _bots.TryTriggerBotAbilities(), TimerFlags.REPEAT);
    }

    private void HandleRaceChanged(CCSPlayerController player, PlayerSession session, RaceDefinition newRace)
    {
        if (!player.IsValid) return;
        _engine.CleanupPlayer(player, session);
        _state.ResetTransientState(player, isDisconnect: false);
        _weapons.ClearRestrictions(player);

        if (player.PawnIsAlive)
        {
            // Slay or re-apply cleanly on immediate race change (classic WCS behavior when changerace_next_round=0)
            if (newRace.AllowedWeapons.Count > 0)
                _weapons.RestrictAllExcept(player, newRace.AllowedWeapons);
            else if (newRace.RestrictedWeapons.Count > 0)
                _weapons.RestrictWeapons(player, newRace.RestrictedWeapons);

            _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, player, session, newRace);
            var spawnSkills = new List<string>();
            var ctx = new SkillContext
            {
                Services = this,
                Owner = player,
                OwnerSession = session,
                Race = newRace,
                Trigger = SkillTrigger.PlayerSpawn,
                SpawnSummaryEntries = spawnSkills
            };
            _engine.TriggerEvent(SkillTrigger.PlayerSpawn, ctx);
            _shop.ReapplySpawnItems(player, session);
            if (!session.IsBot)
                ScheduleSpawnSummary(player, session, spawnSkills);
        }
    }

    private void ScheduleSpawnSummary(CCSPlayerController player, PlayerSession session, List<string> activeSkills)
    {
        if (player.IsBot || !player.IsValid) return;

        var activeItems = _shop.GetActiveItemSummaries(session);
        if (activeSkills.Count == 0 && activeItems.Count == 0) return;

        int slot = player.Slot;
        ulong steamId = player.SteamID;
        var skillsSnapshot = activeSkills.ToList();
        var itemsSnapshot = activeItems;

        // Short debounce avoids duplicate summaries when CS2 triggers back-to-back spawns on team join/round restart
        _state.CancelPlayerTimers(player, "spawn_summary");
        _state.SchedulePlayerTimer(player, 0.35f, () =>
        {
            if (_unloaded) return;
            var live = Utilities.GetPlayerFromSlot(slot);
            if (live == null || !live.IsValid || live.IsBot || live.SteamID != steamId || !live.PawnIsAlive)
                return;

            if (skillsSnapshot.Count > 0)
                _effects.PrintChat(live, $"{ChatColors.White}Skills:{ChatColors.Default} {string.Join(", ", skillsSnapshot)}");
            if (itemsSnapshot.Count > 0)
                _effects.PrintChat(live, $"{ChatColors.White}Items:{ChatColors.Default} {string.Join(", ", itemsSnapshot)}");
        }, repeat: false, tag: "spawn_summary");
    }

    private void HandleSkillsReset(CCSPlayerController player, PlayerSession session)
    {
        if (!player.IsValid) return;
        _engine.CleanupPlayer(player, session);
        _state.ResetTransientState(player, isDisconnect: false);
    }

    // CS2 footstep and movement soundevent hashes (UserMessage 208) for silent_footsteps / Amulet of the Cat
    private static readonly HashSet<uint> FootstepSoundEvents =
    [
        3109879199, 70939233, 1342713723, 2722081556, 1909915699, 3193435079, 2300993891, 3847761506,
        4084367249, 2026488395, 2745524735, 2684452812, 2265091453, 1269567645, 520432428, 3266483468,
        1346129716, 2061955732, 2240518199, 2829617974, 1194677450, 1803111098, 3749333696, 29217150,
        1692050905, 2207486967, 2633527058, 3342414459, 988265811, 540697918, 1763490157, 3755338324,
        3161194970, 3753692454, 3166948458, 3997353267, 809738584, 3368720745, 3295206520, 3184465677,
        123085364, 3123711576, 737696412, 1403457606, 1770765328, 892882552, 3023174225, 4163677892,
        3952104171, 4082928848, 1019414932, 1485322532, 1161855519, 1557420499, 1163426340, 2708661994,
        2479376962, 1404198078, 1194093029, 1253503839, 2189706910, 1218015996, 96240187, 1116700262,
        84876002, 1598540856, 2231399653,
        2551626319, 765706800, 2860219006, 2162652424, 117596568, 740474905, 1661204257, 3009312615,
        1506215040, 115843229, 3299941720, 1016523349, 2067683805, 4160462271, 1543118744, 585390608,
        3802757032, 2302139631, 2546391140, 144629619, 4152012084, 4113422219, 1627020521, 2899365092,
        819435812, 3218103073, 961838155, 1535891875, 1826799645, 3460445620, 1818046345, 3666896632,
        3099536373, 1440734007, 1409986305, 1939055066, 782454593, 4074593561, 1540837791, 3257325156
    ];

    private HookResult OnFootstepSoundMessage(UserMessage um)
    {
        if (!_state.HasAnySilentFootsteps())
            return HookResult.Continue;

        uint soundEvent = um.ReadUInt("soundevent_hash");
        if (!FootstepSoundEvents.Contains(soundEvent))
            return HookResult.Continue;

        int entityIndex = um.ReadInt("source_entity_index");
        if (entityIndex <= 0)
            return HookResult.Continue;

        var entity = Utilities.GetEntityFromIndex<CBaseEntity>(entityIndex);
        if (entity == null || !entity.IsValid)
            return HookResult.Continue;

        string designerName = entity.DesignerName ?? string.Empty;
        if (designerName != "player" && !designerName.Contains("player_pawn", StringComparison.Ordinal))
            return HookResult.Continue;

        var pawn = entity.As<CCSPlayerPawn>();
        if (pawn == null || !pawn.IsValid)
            return HookResult.Continue;

        var controller = pawn.Controller?.Value?.As<CCSPlayerController>();
        if (controller == null || !controller.IsValid || !_state.IsSilentFootsteps(controller.Slot))
            return HookResult.Continue;

        um.Recipients.Clear();
        return HookResult.Stop;
    }
}
