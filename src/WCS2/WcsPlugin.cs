using System.Drawing;
using Vector3 = System.Numerics.Vector3;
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
using WCS2.Skills.Primitives;

namespace WCS2;

// Main CounterStrikeSharp entry point and composition root for WCS2.
// Wires services, Source 2 listeners, game events, native hooks, user messages, commands, and timers,
// and implements ISkillServices as the runtime facade passed into the skill execution engine.
public sealed partial class WcsPlugin : BasePlugin, ISkillServices
{
    public override string ModuleName => "WCS2";
    public override string ModuleVersion => "4.0.3";
    public override string ModuleAuthor => "dAn!EL";
    public override string ModuleDescription => "Warcraft:Source (WCS) RPG mod for CS2 CounterStrikeSharp";

    private Hud.PanoramaMenus _panorama = null!;
    private readonly DamageNumbers _damageNumbers = new();
    private readonly Hud.SkillHud _skillHud = new();
    private readonly SkillPreviewTracker _skillPreview = new();
    private bool _hudFailed;

    private void StartSkillPreview(CCSPlayerController player, string raceKey = "orcish_horde")
    {
        var race = _hudFailed ? null : _registry.GetRace(raceKey);
        switch (PluginEventDecisions.DecideSkillPreview(_hudFailed, race != null, race?.Skills.Count ?? 0))
        {
            case SkillPreviewOutcome.HudUnavailable:
                player.PrintToChat(PluginEventDecisions.PreviewHudUnavailable);
                return;
            case SkillPreviewOutcome.UnknownRace:
                player.PrintToChat(PluginEventDecisions.PreviewUnknownRace);
                return;
        }
        _skillPreview.Start(player.Slot, race!.Key, Server.CurrentTime);
        DrawSkillHud();
        player.PrintToChat(_hudFailed
            ? PluginEventDecisions.PreviewHudError
            : PluginEventDecisions.FormatPreviewStarted(race.Name));
    }

    private bool HasSkillHud(CCSPlayerController p) =>
        !_hudFailed && _skillHud.Ready && _menus.UsesPanorama(p);

    private bool ShowToast(CCSPlayerController p, string title, string body, int seconds, bool recap = false)
    {
        if (!HasSkillHud(p)) return false;
        _skillHud.ShowToast(p, title, body, seconds, recap);
        return true;
    }

    private bool _matchPanelVisible;

    private readonly PlayerModels _models = new();

    private void RefreshPlayerModels()
    {
        if (_unloaded || !_models.NeedsUpdate) return;
        foreach (var p in Utilities.GetPlayers())
        {
            if (!p.IsValid) continue;
            var session = _progression.GetTypedSession(p);
            if (!PluginEventDecisions.ShouldRefreshModel(
                    true, p.PawnIsAlive, p.IsHLTV, session != null,
                    session?.IsBot ?? false, session?.IsLoaded ?? false)) continue;
            _models.Apply(p, _registry.GetRace(session!.CurrentRaceKey), _config.CustomPlayerModelsEnabled, _config, Logger);
        }
    }

    private void DrawSkillHud()
    {
        if (_unloaded || _hudFailed) return;
        try
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (!p.IsValid || !PluginEventDecisions.IsHudViewer(
                        true, p.IsBot, p.IsHLTV, p.Connected == PlayerConnectedState.Connected)) continue;
                _skillHud.Start();
                bool panorama = _menus.UsesPanorama(p);
                bool liveMenus = _skillHud.ExtendedIcons && panorama;
                bool hudSettingsOpen = _panorama.IsHudSettingsOpen(p.Slot);
                bool preview = hudSettingsOpen || _panorama.Previewing(p.Slot);
                bool demoActive = _skillPreview.TryGetActive(p.Slot, Server.CurrentTime, out string demoKey, out float demoEnd);
                var previewRace = demoActive ? _registry.GetRace(demoKey) : null;
                var session = _progression.GetSessionBySlot(p.Slot) is { IsLoaded: true } loaded ? loaded : null;
                var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
                var (mode, hideToasts) = PluginEventDecisions.DecideHudBar(
                    _matchPanelVisible, preview, _panorama.IsOpen(p.Slot),
                    CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null,
                    demoActive, previewRace != null,
                    p.PawnIsAlive, session != null, race != null,
                    panorama, liveMenus);
                if (mode == HudBarMode.Hidden)
                {
                    _skillHud.Draw(p, null, hideToasts: true);
                    continue;
                }
                Hud.SkillBarState? bar = mode switch
                {
                    HudBarMode.Demo => Hud.SkillBarState.Demo(previewRace!,
                        Hud.SkillBarState.Countdown(demoEnd - Server.CurrentTime - 3f)),
                    HudBarMode.Live => Hud.SkillBarState.Capture(session!, race!,
                        _progression.GetRequiredXp(session!.RaceLevel), _config.ItemHudEnabled, _registry, _skillHud.ExtendedIcons, hudSettingsOpen),
                    _ => null,
                };
                if (mode == HudBarMode.Demo) _skillPreview.RecordFrame();
                var shield = _state.GetCustomData<EnergyShield>(p, EnergyShield.Key);
                int position = session?.SkillHudPosition ?? 0;
                if (mode == HudBarMode.Demo && position == PlayerSession.SkillHudOff) position = 0;
                Hud.MiniState? mini = null;
                var preference = session?.HudPreference ?? default;
                var design = preference.Style ?? _config.DefaultStyle;
                if (bar != null && design != Hud.HudDesign.Classic && liveMenus
                    && p.PawnIsAlive && p.PlayerPawn.Value is {IsValid:true} livePawn)
                {
                    try { mini = Hud.MiniState.Capture(p, livePawn, (mode == HudBarMode.Demo ? previewRace : race)?.Icon) with { Style = design }; }
                    catch (Exception ex) { Logger.LogWarning(ex, "[WCS2] HUD capture failed. Falling back to classic"); }
                }
                if (mini != null) position = preference.HideSkills ? PlayerSession.SkillHudOff : 0;
                bool showExtras = mode == HudBarMode.Live && _skillHud.ExtendedIcons
                    && (liveMenus ? panorama : preview || !hideToasts);
                bool previewOnly = preview && !liveMenus;
                _skillHud.Draw(p, bar, mini: mini, hideToasts: hideToasts, position: position,
                    shield: shield != null && shield.Active(Server.CurrentTime)
                        ? Hud.SkillHud.Percent(shield.Value(Server.CurrentTime), shield.Capacity) : -1,
                    effects: showExtras
                        ? Hud.EffectsHud.Capture(session!, _state.HudState(p.Slot,p.SteamID), race!, _registry, shield, Server.CurrentTime, previewOnly,
                            (!previewOnly || hudSettingsOpen) && _progression.World.GetAlivePawn(p) is { } pawn ? _progression.World.MaxHealthOf(pawn) : 100, hudSettingsOpen) : null,
                    weekly: showExtras && _weekly?.Current is { } plan
                        ? Hud.WeeklyHud.Capture(session!, plan,
                            previewOnly || session!.CurrentRaceKey != plan.Race ? _registry.GetRace(plan.Race)?.Name : null, previewOnly, mini == null ? null : preference.Radar.Resolve(mini.Style,session!.WeeklyHudEnabled)) : null);
            }
        }
        catch (Exception ex)
        {
            _hudFailed = true;
            Logger.LogError(ex, "[WCS2] Skill HUD disabled until next map.");
        }
    }

    private WcsConfig _config = new();
    private MultikillTracker? _multikills;

    private void TrackMultikill(CCSPlayerController? attacker, CCSPlayerController victim)
    {
        bool? warmupPeriod = _multikills == null ? null : Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
            .FirstOrDefault()?.GameRules?.WarmupPeriod;
        if (!PluginEventLogic.ShouldTrackMultikill(_multikills != null, warmupPeriod)) return;
        bool valid = attacker is { IsValid: true } && PluginEventDecisions.IsValidMultikillAttacker(
            true, attacker.IsBot, attacker.IsHLTV);
        var (bonus, label) = _multikills!.Death(victim.Slot, valid ? attacker!.Slot : -1,
            valid && PluginEventDecisions.IsMultikillEnemyKill(_config.FfaEnabled, attacker!.Team, victim.Team), victim.IsBot,
            _config.FfaEnabled, Server.CurrentTime, _config.MultikillXp,
            _config.MultikillWindowSeconds, _config.MultikillCountBots);
        if (label == null || attacker == null) return;
        if (bonus > 0)
            _progression.GiveXp(attacker, bonus, label, applyEventMultiplier: false, enforceMinPlayers: true);
        foreach (var p in Utilities.GetPlayers())
            if (p.IsValid && PluginEventLogic.ShouldAnnounceMultikill(
                    true, p.IsBot, p.IsHLTV, p.Slot, attacker.Slot,
                    _config.FfaEnabled, p.Team, attacker.Team))
                _effects.PrintChat(p, PluginEventDecisions.FormatMultikillAnnounce(attacker.PlayerName, label));
    }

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
    private RaceStatsService _raceStats = null!;
    private UpdateService _updater = null!;
    private TelemetryService _telemetry = null!;
    private WcsMenuService _menus = null!;
    private ISkillExecutionEngine _engine = null!;
    private FilteringLogger _log = null!;
    // WCS-33 spectator info: last shown signature per spectator slot, checked on a throttled tick
    private readonly SpectatorInfoTracker _spectatorInfo = new();
    private readonly Random _rng = new();
    // Per-slot tracking correlating explosive molotov/fireball throws with their detonation events
    private readonly FireballThrowTracker<CMolotovProjectile> _fireballs = new();
    // Pending thrown poison smokes (by entity index) and active detonated cloud timers (by EventSmokegrenadeDetonate.Entityid)
    private readonly PoisonSmokeTracker<CounterStrikeSharp.API.Modules.Timers.Timer> _poisonSmokes = new();
    // Deduplicates decoy teleport triggers by decoy entity index across EventDecoyStarted / EventDecoyDetonate
    private readonly DecoyTeleportTracker _decoyTeleports = new();
    // Pre-allocated per-tick buffers reused inside OnCheckTransmit to keep visibility filtering allocation-free
    private readonly List<int> _ctHiddenSlots = new(8);
    private readonly List<(int Slot, CsTeam Team, int StartIdx, int Count)> _ctHiddenEntries = new(8);
    private readonly List<int> _ctHiddenEntityIndices = new(64);
    private readonly List<(int OwnerSlot, CDynamicProp Prop)> _ctDisguiseProps = new(8);
    private readonly List<(int OwnerSlot, int PropIndex)> _ctDisguiseIndices = new(8);
    private readonly List<int> _ctRemovals = new(64);
    private CounterStrikeSharp.API.Modules.Timers.Timer? _restedXpTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _saveTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _botAbilityTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _xpMultiplierTimer;
    private bool _unloaded;
    private int _roundGeneration;
    private readonly TeamStreakTracker _teamStreaks = new();
    private readonly TraceProbeState _traceProbe = new();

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
        => GuardedAddTimer("skill timer", delaySeconds, callback, flags);
    void ISkillServices.RunNextFrame(Action action)
        => Server.NextFrame(() => HandlerGuard.Run("next-frame callback", action, Logger));

    // --- Handler guards (audit M14) ---
    // Every command/event/timer registered by the plugin runs inside
    // HandlerGuard: a throwing handler is logged (throttled for repeats)
    // and contained instead of aborting sibling logic. Timer delays are
    // sanitized so NaN/Infinity from config math never reach CSS timers.
    private void GuardedAddCommand(string name, string description,
        Action<CCSPlayerController?, CommandInfo> handler)
        => AddCommand(name, description,
            (player, info) => HandlerGuard.Run($"command {name}", () => handler(player, info), Logger));

    private void GuardedRegisterEventHandler<T>(
        Func<T, GameEventInfo, HookResult> handler, HookMode mode = HookMode.Post)
        where T : CounterStrikeSharp.API.Modules.Events.GameEvent
        => RegisterEventHandler<T>((ev, info) =>
            HandlerGuard.Run($"event {typeof(T).Name}", () => handler(ev, info), Logger, HookResult.Continue),
            mode);

    private CounterStrikeSharp.API.Modules.Timers.Timer GuardedAddTimer(
        string name, float delaySeconds, Action callback, TimerFlags? flags = null)
        => AddTimer(
            EffectsService.SafeDuration(delaySeconds, 0.01f, 86_400f, 0.01f),
            () => HandlerGuard.Run(name, callback, Logger), flags);

    void ISkillServices.NotifyTeammateRevived(CCSPlayerController reviver, CCSPlayerController revived)
        => _progression.RecordReviveContract(reviver, revived);

    // --- Plugin Lifecycle (Load / Unload) ---

    public override void Load(bool hotReload)
    {
        _unloaded = false;
        _traceProbe.ResetForMap();

        // Seed missing defaults, load wcs.json + race/item definitions, and initialize SQLite schema synchronously
        string configDir = Path.Combine(ModuleDirectory, "configs");
        _log = new FilteringLogger(Logger, LogLevel.Information);
        _registry = new RaceRegistry(_log);
        _registry.EnsureConfigsSeeded(ModuleDirectory);
        WorkshopMigration.OnLoad(Server.GameDirectory, ModuleDirectory, ModuleVersion, _log);
        _registry.PatchConfigOnVersionChange(ModuleDirectory, ModuleVersion);
        _config = _registry.LoadConfig(configDir);
        _log.SetMinimumLevel(_config.LogLevel);
        _registry.LoadAll(configDir);

        string dbPath = Path.Combine(ModuleDirectory, "data", _config.DatabaseFile);
        _repo = new SqliteWcsRepository(dbPath, _log, key =>
            PluginEventDecisions.MaxSkillPointsForRace(
                _registry.GetRace(key)?.Skills?.Sum(s => s?.MaxLevel ?? 0),
                _registry.DisabledRaces.FirstOrDefault(r =>
                    string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase))?.Skills?.Sum(s => s?.MaxLevel ?? 0)),
            _config.DatabaseBackupKeep);
        if (_config.LoadFailedDegraded)
        {
            // wcs.json was missing/corrupt at cold start with no valid .bak: the
            // defaults in _config must not silently select the default database
            // or admin list (H5). Run without persistence until it is fixed.
            _repo.EnterDegradedMode(
                "wcs.json could not be loaded at startup and no valid wcs.json.bak could be restored, " +
                "so the configured database_file is unknown.");
        }
        try
        {
            // InitializeAsync itself degrades instead of throwing on corrupt/newer
            // databases; this guard is belt-and-braces so Load() can never die here.
            _repo.InitializeAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[WCS2] Database initialization threw unexpectedly; continuing in degraded mode.");
            _repo.EnterDegradedMode($"database initialization failed unexpectedly ({ex.Message}).");
        }
        PrivateFilePermissions.RestrictDatabaseFiles(dbPath);

        // Construct core service graph and bind the skill execution engine back to shop/bot services
        _effects = new EffectsService(this, _config);
        _weapons = new WeaponService();
        _state = new PlayerStateManager(this, _effects);
        _progression = new ProgressionService(this, _config, _registry, _repo, _effects, _log);
        _effects.ResolveSession = _progression.GetTypedSession;
        _combat = new CombatService(_state, _effects, _progression);
        _combat.OnShieldHit = (attacker, victim, amount) =>
        {
            if (_config.DamageNumbersEnabled)
                _damageNumbers.ShowHit(attacker, victim, amount, _config.DamageNumbersSize, Logger, shield: true);
        };
        _combat.OnSkillHit = (attacker, victim, damage) =>
        {
            if (_config.DamageNumbersEnabled)
                _damageNumbers.ShowHit(attacker, victim, damage, _config.DamageNumbersSize, Logger);
        };
        _effects.OnCritical = _damageNumbers.MarkCritical;
        _effects.OnHealed = (p, amount) =>
        {
            if (_config.DamageNumbersEnabled) _damageNumbers.Healing(p, amount, _config.DamageNumbersSize, Logger);
        };
        var gamedata = GamedataConfig.Load(configDir, _log);
        _tracer = new Source2TraceEngine(_log, _config.UseNativeTrace, gamedata);
        _teleport = new TeleportService(_weapons, _tracer, _rng);
        _shop = new ShopService(_registry, _progression, _effects) { MaxItems = _config.ShopMaxItems };
        _bots = new BotRaceService(_config, _registry, _progression, _rng);
        _raceStats = new RaceStatsService(_repo);
        _updater = new UpdateService(this, _config, _log)
        {
            // Snapshot the database before an update installs (and possibly
            // migrates it on next load); a failed snapshot aborts the update.
            BeforeInstallAsync = async () =>
            {
                if (_repo.IsDegraded)
                {
                    Logger.LogWarning(
                        "[WCS2] Database is in degraded mode ({Reason}); skipping the pre-update " +
                        "backup snapshot. The update itself may be the fix.", _repo.DegradedReason);
                    return;
                }
                await _repo.CreateBackupAsync(_config.DatabaseBackupKeep);
            },
        };
        _telemetry = new TelemetryService(this, _config, _log, EnsureServerTag, () => _registry.Races.Count);
        ReloadMenuManagerConfig();
        _menus = new WcsMenuService(this, _config, _registry, _progression, _shop, _repo, _effects, _updater, ReloadWcs, ValidateWcsConfig);

        _menus.Numbers = _damageNumbers;
        _panorama = new(_skillHud, _progression, _registry, _menus, Logger, () =>
        {
            DrawSkillHud();
            // Re-evaluate the current view so an earlier click cannot hide a newer preview.
            GuardedAddTimer("timer", Hud.PanoramaMenus.PreviewSeconds, DrawSkillHud, TimerFlags.STOP_ON_MAPCHANGE);
        });
        _menus.PanoramaAvailable = _panorama.Available;
        _menus.ShowList = _panorama.OpenList;
        _menus.ShowSpendPanel = _panorama.Open;
        _menus.PreviewHud = _panorama.PreviewHud;
        _menus.ExtendedHud = () => _skillHud.ExtendedIcons;
        _menus.ClosePanel = _panorama.Close;
        _weekly = new WeeklyCalendar(ModuleDirectory, () => _registry.Races, message => Logger.LogWarning("[WCS2] {Message}", message));
        _weekly.Reload();
        _menus.Weekly = _weekly;
        LoadMenuDefinitions(configDir, null, startup: true);
        _menus.ResetPanels = _panorama.Dispose;
        try
        {
            RegisterListener<Listeners.OnCustomHudClicked>((player, layout, button) =>
                HandlerGuard.Run("listener OnCustomHudClicked",
                    () => _panorama.Click(player, layout, button), Logger));
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Panorama input unavailable, using classic menus");
            _menus.PanoramaAvailable = _ => false;
        }
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
            HandlerGuard.Run("listener OnClientDisconnect (panorama)", () => _panorama.Forget(slot), Logger));
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
            HandlerGuard.Run("listener OnClientDisconnect (menus)", () => _menus.ForgetMenu(slot), Logger));
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (menus)", _menus.ResetMenus, Logger));
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (panorama)", _panorama.Dispose, Logger));
        GuardedAddTimer("panorama tick timer", 0.25f, _panorama.Tick, TimerFlags.REPEAT);
        _engine = new SkillExecutionEngine(this)
        {
            HasSkillHud = HasSkillHud,
            OnSkillTriggered = _skillHud.OnSkillTriggered,
            OnWeeklySkill = WeeklySkill
        };
        _effects.ShowNotice = (p, message) => ShowToast(p, "WCS2", message, 3);
        _combat.LethalSaveHandler = TryLethalSaveAgainstSkillDamage;
        _shop.BindEngine(_engine);
        _bots.BindEngine(_engine);

        _progression.OnRaceChanged += HandleRaceChanged;
        _progression.OnSkillsReset += HandleSkillsReset;

        RegisterListeners();
        RegisterGameEvents();
        RegisterCommands();
        RegisterTimers();
        GuardedAddTimer("skill HUD timer", 0.25f, DrawSkillHud, TimerFlags.REPEAT);
        GuardedAddTimer("player model timer", 0.5f, RefreshPlayerModels, TimerFlags.REPEAT);
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (weekly)", () => WeeklyRoundStart(true), Logger));
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (models)", _models.Reset, Logger));
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (HUD)", () =>
            { _skillHud.Reset(); _skillHud.ClearToasts(); _skillPreview.Clear(); _hudFailed = false; }, Logger));
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
            HandlerGuard.Run("listener OnClientDisconnect (HUD)",
                () => { _skillHud.Forget(slot); _skillPreview.Forget(slot); }, Logger));
        GuardedRegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } joined && PluginEventDecisions.ShouldResetHudOnConnect(true, joined.IsBot))
                GuardedAddTimer("timer", 1.5f, () => { if (!_unloaded) { _skillHud.Dispose(); _panorama.ResetIfIdle(); } }, TimerFlags.STOP_ON_MAPCHANGE);
            return HookResult.Continue;
        });
        GuardedAddCommand("css_orcpreview", "Show the Orcish Horde HUD for 15 seconds", (p, _) =>
        {
            if (p is { IsValid: true } && PluginEventDecisions.IsValidHuman(true, p.IsBot)) StartSkillPreview(p);
        });
        GuardedAddCommand("css_skillpreview", "Preview a race skill bar for 15 seconds", (p, info) =>
        {
            if (p is not { IsValid: true } || !PluginEventDecisions.IsValidHuman(true, p.IsBot)) return;
            var key = PluginCommandLogic.SkillPreviewKey(
                info.ArgCount,
                info.ArgCount > 1 ? info.GetArg(1) : null,
                _progression.GetSessionBySlot(p.Slot)?.CurrentRaceKey);
            if (!string.IsNullOrWhiteSpace(key)) StartSkillPreview(p, key);
        });
        GuardedAddCommand("css_rifttest", "Compare stock and Workshop particles in front of you", (p, info) =>
        {
            if (p == null || !_updater.IsRootAdmin(p)) return;
            var action = RiftTestLogic.Classify(
                info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null, out var fx);
            if (action == RiftTestAction.Shake)
            {
                if (!p.PawnIsAlive) info.ReplyToCommand(RiftTestLogic.ShakeNeedsAlive);
                else info.ReplyToCommand(_effects.TrySendShake(p, 10, 14, .9f)
                    ? RiftTestLogic.ShakeSent
                    : RiftTestLogic.ShakeFailed);
                return;
            }
            if (!_effects.RiftPrecached)
            {
                info.ReplyToCommand(RiftTestLogic.RiftNotPrecached);
                return;
            }
            if (!PlayerStateManager.TryGetAlivePawn(p, out var pawn) || pawn.AbsOrigin is not { } origin)
            {
                info.ReplyToCommand(RiftTestLogic.NeedsOpenArea);
                return;
            }
            var origin3 = new Vector3(origin.X, origin.Y, origin.Z);
            float yawDegrees = pawn.EyeAngles.Y;
            static Vector V(Vector3 v) => new(v.X, v.Y, v.Z);
            switch (action)
            {
                case RiftTestAction.Teleport:
                {
                    var (from, to) = RiftTestLogic.TeleportSpots(origin3, yawDegrees);
                    if (_effects.TryHumanRift(V(from), V(to))) _effects.EmitSound(p, HumanRift.Sound);
                    return;
                }
                case RiftTestAction.Unknown:
                    foreach (string line in RiftTestLogic.HelpLines())
                        info.ReplyToCommand(line);
                    return;
                case RiftTestAction.Fx:
                {
                    if (!_effects.SkillFxPrecached)
                    {
                        info.ReplyToCommand(RiftTestLogic.FxNotPrecached);
                        return;
                    }
                    var spots = RiftTestLogic.FxSpots(fx, origin3, yawDegrees);
                    switch (RiftTestLogic.StagingFor(fx))
                    {
                        case RiftFxStaging.Vortex:
                            float seconds = 2f;
                            if (info.ArgCount > 2 && !PluginCommandLogic.TryParseVortexSeconds(info.GetArg(2), out seconds))
                            {
                                info.ReplyToCommand(RiftTestLogic.VortexUsage);
                                return;
                            }
                            _effects.PreviewVortex(V(spots[0]), p, seconds);
                            break;
                        case RiftFxStaging.Pair:
                            _effects.PlaySkillFx(fx, V(spots[0]), p, V(spots[1]));
                            break;
                        case RiftFxStaging.RewindHistory:
                            _effects.PlaySkillFx(fx, V(spots[0]), p,
                                history: spots.Skip(1).Select(V).ToList());
                            break;
                        case RiftFxStaging.Swap:
                            _effects.PlaySkillFx(fx, V(spots[0]), p);
                            _effects.PlaySkillFx(fx, V(spots[1]));
                            break;
                        default:
                            _effects.PlaySkillFx(fx, V(spots[0]), p);
                            break;
                    }
                    info.ReplyToCommand(RiftTestLogic.FormatRequested(fx));
                    return;
                }
                default:
                {
                    var (stockSpot, customSpot) = RiftTestLogic.BurstSpots(origin3, yawDegrees);
                    _effects.TrySpawnBurst(V(stockSpot), HumanRift.DepartureGlow, out string stock);
                    _effects.TrySpawnBurst(V(customSpot), HumanRift.Arrive, out string custom);
                    info.ReplyToCommand(RiftTestLogic.FormatBurstResult(stock, custom));
                    return;
                }
            }
        });
        GuardedAddCommand("wcs_ui_status", "Show menu configuration status", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p)) return;
            var catalog = _menus.Catalog;
            var ui = catalog.Settings;
            info.ReplyToCommand($"[WCS2] schema=1 ui={ui.UiVersion} pages={catalog.Pages.Count} main={(ui.UiVersion == 2 ? ui.Main ?? "original" : "original")} theme={ui.Theme} size={ui.Size} lastErrors={_menus.LastErrors} warnings={catalog.Issues.Count}. Client assets unverified.");
        });
        GuardedAddCommand("wcs_hud_status", "Check the Skill HUD layout", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p)) return;
            if (!_hudFailed) _skillHud.Start();
            string? selectedLine = null;
            if (info.ArgCount > 1 && _registry.GetRace(info.GetArg(1)) is { } selected)
            {
                var demo = Hud.SkillBarState.Demo(selected, 12);
                selectedLine = PluginReplyLogic.FormatHudDemoLine(
                    demo.RaceName, demo.Slots.Select(x => (x.Name, x.Icon)));
            }
            _panorama.Start();
            foreach (string line in PluginReplyLogic.HudStatusLines(
                         selectedLine,
                         _effects.SkillFxPrecached, _effects.RiftPrecached,
                         _registry.Races.Count(r => r.Skills.Count > 0),
                         _registry.Races.Sum(r => r.Skills.Count),
                         _panorama.Ready, _panorama.OpenCount, _panorama.Clicks,
                         _skillPreview.Requests, _skillPreview.Frames, _hudFailed,
                         _config.CustomPlayerModelsEnabled, _models.Status, _models.Detail,
                         _models.Advice, _skillHud.Ready, _skillHud.ActiveLayout))
                info.ReplyToCommand(line);
        });

        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnCanAcquire, HookMode.Pre);

        // On hot reload, hydrate active player sessions immediately; on cold start, defer sv_tags until startup configs run
        if (hotReload)
        {
            ScheduleTraceProbe();
            foreach (var p in Utilities.GetPlayers())
            {
                if (p != null && p.IsValid && p.Connected == PlayerConnectedState.Connected)
                    _progression.EnsureSession(p);
            }
            EnsureServerTag();
        }
        else
        {
            GuardedAddTimer("timer", 3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
        }

        _telemetry.Start();

        _registry.ValidateAgainstEngine(_engine.RegisteredPrimitives, _engine.RegisteredHandlers);

        Logger.LogInformation("[WCS2] Loaded cleanly: {Races} races, {Items} items, {Prims} primitives, {Handlers} custom handlers.",
            _registry.Races.Count, _registry.Items.Count, _engine.RegisteredPrimitives.Count, _engine.RegisteredHandlers.Count);
    }

    public override void Unload(bool hotReload)
    {
        // Flip unload guards first so pending NextFrame/timer callbacks exit before services are torn down.
        // Every phase is guarded and timed (audit M15): a throwing teardown
        // step must never skip the save/flush phases, and a slow phase (DB
        // stall) is named in the log instead of freezing silently. The DB
        // drain itself stays synchronous — disposing a live writer or
        // abandoning queued saves would trade a bounded freeze for data
        // loss — but its result and duration are now reported.
        _unloaded = true;
        var unloadWatch = System.Diagnostics.Stopwatch.StartNew();
        void Phase(string name, Action body)
        {
            long before = unloadWatch.ElapsedMilliseconds;
            HandlerGuard.Run($"unload phase {name}", body, Logger);
            long took = unloadWatch.ElapsedMilliseconds - before;
            if (took >= 1000)
                Logger.LogWarning("[WCS2] Unload phase '{Phase}' took {Ms} ms.", name, took);
        }

        Phase("menus/hud", () =>
        {
            _panorama?.Dispose();
            _damageNumbers.Clear();
            _skillHud.Dispose();
        });
        Phase("services", () =>
        {
            _progression?.MarkUnloaded();
            _teleport?.MarkUnloaded();
        });
        foreach (var timer in new[] { _restedXpTimer, _saveTimer, _botAbilityTimer, _xpMultiplierTimer })
        {
            try { timer?.Kill(); } catch { }
        }
        _restedXpTimer = _saveTimer = _botAbilityTimer = _xpMultiplierTimer = null;
        Phase("effects", () =>
        {
            ClearAllPoisonSmokes();
            _decoyTeleports.Clear();
        });

        // Release native hooks and background resources before restoring online players
        try { VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnCanAcquire, HookMode.Pre); } catch { }
        try { UnhookUserMessage(118, OnPrestigeChat, HookMode.Pre); } catch { }
        try { UnhookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre); } catch { }
        Phase("telemetry/updater", () =>
        {
            _telemetry?.Dispose();
            StripChallengeTagsFromSvTags();
            _updater?.Dispose();
            _combat?.ClearPendingSkillKills();
        });

        Phase("player restore + save", () =>
        {
            if (_progression != null && _engine != null && _state != null && _weapons != null)
            {
                foreach (var p in Utilities.GetPlayers())
                {
                    if (p == null || !p.IsValid) continue;
                    // One player's restore failure must not skip the rest.
                    HandlerGuard.Run("unload player restore", () =>
                    {
                        var session = _progression.GetTypedSession(p);
                        if (session != null) _engine.CleanupPlayer(p, session);
                        _models.Apply(p, null, false, _config, Logger);
                        _state.ResetTransientState(p, isDisconnect: false);
                        _weapons.ClearRestrictions(p);
                    }, Logger);
                }

                _progression.SaveAllDirty();
            }
            _models.Reset();
            _raceStats?.Flush();
        });

        // Synchronously drain queued SQLite writes before closing the connection
        if (_repo != null)
        {
            Phase("database flush", () =>
            {
                if (!_repo.FlushAsync().GetAwaiter().GetResult())
                    Logger.LogError(
                        "[WCS2] Shutdown flush could not be confirmed: queued database writes may " +
                        "not have been persisted (see writer log above for dropped work).");
            });
            Phase("database dispose", () => _repo.Dispose());
            PrivateFilePermissions.RestrictDatabaseFiles(
                Path.Combine(ModuleDirectory, "data", _config.DatabaseFile));
        }

        unloadWatch.Stop();
        if (unloadWatch.ElapsedMilliseconds >= 1000)
            Logger.LogWarning("[WCS2] Unload took {Ms} ms total (hotReload={HotReload}).",
                unloadWatch.ElapsedMilliseconds, hotReload);
    }

    // --- Engine Listeners ---

    // WCS-33: while dead/spectating, show the observed player's race, level and prestige once
    // per target change (default on, opt-out in !settings). Throttled to ~2 checks/sec; the
    // signature is only recorded when actually shown, so an open menu defers instead of eating it.
    private void CheckSpectatorInfo()
    {
        if (!_spectatorInfo.Tick()) return;
        if (_progression == null || _registry == null || _effects == null) return;

        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid) continue;
            int slot = player.Slot;
            var session = _progression.GetTypedSession(player);
            if (PluginEventLogic.ShouldClearSpectatorInfo(
                    player.IsBot, player.PawnIsAlive, session != null,
                    session?.SpectatorInfoEnabled ?? false))
            {
                _spectatorInfo.Clear(slot);
                continue;
            }

            var targetPawn = player.ObserverPawn?.Value?.ObserverServices?.ObserverTarget.Value as CCSPlayerPawn;
            var target = targetPawn?.Controller?.Value?.As<CCSPlayerController>();
            bool hasValidTarget = target is { IsValid: true } && PluginEventDecisions.IsValidSpectatorTarget(
                true, target.Slot, slot, target.PawnIsAlive);
            bool menuOpen = hasValidTarget
                && (_panorama.IsOpen(player.Slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(player) != null);
            bool? clearOrDefer = PluginEventLogic.SpectatorInfoClearOrDefer(
                hasValidTarget, hasValidTarget && target!.IsBot, menuOpen);
            if (clearOrDefer != null)
            {
                if (clearOrDefer.Value)
                    _spectatorInfo.Clear(slot);
                continue;
            }

            var targetSession = _progression.GetTypedSession(target);
            if (targetSession == null) continue;
            string raceName = _registry.GetRace(targetSession.CurrentRaceKey)?.Name ?? targetSession.CurrentRaceKey;
            string signature = PluginEventLogic.SpectatorSignature(
                target!.Slot, targetSession.CurrentRaceKey, targetSession.RaceLevel, targetSession.CurrentRacePrestige);
            if (!_spectatorInfo.TryRecordShown(slot, signature))
                continue;
            _effects.PrintChat(player, ProgressionService.FormatSpectatorInfo(
                target!.PlayerName ?? "?", raceName, targetSession.RaceLevel, targetSession.CurrentRacePrestige));
        }
    }

    private void RegisterListeners()
    {
        // Precache disguise models and skill/fireball particles so clients never render missing-asset errors
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
            HandlerGuard.Run("listener OnServerPrecacheResources", () =>
            {
            _models.Precache(path => manifest.AddResource(path), Logger);
            foreach (string path in PluginEventDecisions.BuildPrecacheResources(
                         _config.DefaultBarrelModel, _config.DefaultTAgentModel,
                         _config.DefaultCtAgentModel, HumanRift.DepartureGlow))
                manifest.AddResource(path);
            // Particle/model paths referenced by race/item configs are
            // precached too, so custom races do not spawn unprecached
            // assets (audit M5). Unsafe paths were filtered out already.
            foreach (string path in EffectsService.CollectConfigResources(
                         _registry.Races, _registry.Items))
                manifest.AddResource(path);
            _effects.RiftPrecached = false;
            _effects.SkillFxPrecached = false;
            try
            {
                if (HumanRift.AssetsAvailable())
                {
                    foreach (string path in HumanRift.Resources) manifest.AddResource(path);
                    _effects.RiftPrecached = true;
                    foreach (string path in SkillEffects.Resources) manifest.AddResource(path);
                    _effects.SkillFxPrecached = true;
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Workshop particle precache incomplete. Check wcs_hud_status.");
            }
            }, Logger));

        // Core per-frame, combat pre-damage, visibility filtering, and footstep audio suppression hooks
        RegisterListener<Listeners.OnTick>(() =>
            HandlerGuard.Run("listener OnTick", () =>
            {
                _state.OnTick();
                CheckInspectUltimate();
                _damageNumbers.Tick(_config.DamageNumbersEnabled);
                CheckSpectatorInfo();
            }, Logger));

        RegisterListener<Listeners.OnPlayerTakeDamagePre>((victim, info) =>
            HandlerGuard.Run("listener OnPlayerTakeDamagePre",
                () => OnPlayerTakeDamagePre(victim, info), Logger, HookResult.Continue));

        RegisterListener<Listeners.CheckTransmit>(infoList =>
            HandlerGuard.Run("listener CheckTransmit", () => OnCheckTransmit(infoList), Logger));
        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd (effects)", () =>
            {
                _effects.RiftPrecached = false;
                _effects.SkillFxPrecached = false;
                _effects.OnMapEnd();
                _damageNumbers.Clear();
            }, Logger));
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
            HandlerGuard.Run("listener OnClientDisconnect (damage numbers)",
                () => _damageNumbers.Clear(slot), Logger));
        GuardedRegisterEventHandler<EventPlayerHurt>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true } target) WeeklyEvent(ev.Attacker, "damage", ev.DmgHealth, target);
            if (_config.DamageNumbersEnabled && !_combat.IsApplyingSkillDamage) _damageNumbers.Show(ev, _config.DamageNumbersSize, Logger);
            return HookResult.Continue;
        });

        HookUserMessage(118, OnPrestigeChat, HookMode.Pre);
        HookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre);

        RegisterListener<Listeners.OnEntitySpawned>(entity =>
            HandlerGuard.Run("listener OnEntitySpawned", () => OnEntitySpawned(entity), Logger));

        // Reset all map-scoped entities, caches, and timers across map transitions
        RegisterListener<Listeners.OnMapStart>(_ =>
            HandlerGuard.Run("listener OnMapStart", OnMapStartCore, Logger));


        RegisterListener<Listeners.OnMapEnd>(() =>
            HandlerGuard.Run("listener OnMapEnd", OnMapEndCore, Logger));


        // Slot-based disconnect fallback in case EventPlayerDisconnect fires after controller invalidation or is skipped
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
            HandlerGuard.Run("listener OnClientDisconnect",
                () => OnClientDisconnectCore(slot), Logger));
    }

    private void OnMapStartCore()
    {
        _matchPanelVisible = false;
        _traceProbe.ResetForMap();
        _fireballs.Clear();
        ClearAllPoisonSmokes();
        _decoyTeleports.Clear();
        _combat.ClearPendingSkillKills();
        _state.ResetAllOnMapChange();
        _weapons.ClearAllRestrictions();
        _teamStreaks.Reset();
        _progression.OnMapChange();
        _shop.OnMapChange();
        _menus.ClearAllTransientState();
        _effects.OnMapStart();
        _multikills = null;
        _engine.OnRoundEnd();
        _updater.OnMapStart();
        foreach (var (delay, retry, report) in PluginEventDecisions.ModelCheckSchedule)
            GuardedAddTimer("timer", delay, () =>
            {
                if (!_unloaded) _models.CheckAfterStart(Logger, retry: retry, report: report);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        // Re-apply after server.cfg / gamemode_*.cfg executes on map start
        GuardedAddTimer("timer", 3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void OnMapEndCore()
    {
        _fireballs.Clear();
        ClearAllPoisonSmokes();
        _decoyTeleports.Clear();
        _multikills = null;
        _engine.OnRoundEnd();
        _combat.ClearPendingSkillKills();
        _state.ResetAllOnMapChange();
        _weapons.ClearAllRestrictions();
        _teamStreaks.Reset();
        _progression.OnMapChange();
        _shop.OnMapChange();
        _menus.ClearAllTransientState();
        _progression.SaveAllDirty();
        _raceStats.Flush();
    }

    private void OnClientDisconnectCore(int slot)
    {
        _models.Forget(slot);
        _fireballs.RemoveSlot(slot);
        var existingSession = _progression.GetSessionBySlot(slot);
        var p = Utilities.GetPlayerFromSlot(slot);
        ulong steamId = PluginEventDecisions.ResolveSlotDisconnectSteamId(
            existingSession?.SteamId ?? 0UL, p != null && p.IsValid, p is { IsValid: true } ? p.SteamID : 0UL);
        if (p != null && p.IsValid)
        {
            var session = _progression.GetTypedSession(p) ?? existingSession;
            if (session != null) _engine.CleanupPlayer(p, session, isDisconnect: true);
        }
        if (PluginEventDecisions.ShouldClearSteamIdState(steamId))
        {
            _menus.ClearPlayerState(steamId);
            _shop.OnPlayerDisconnect(steamId);
            _damageNumbers.Forget(steamId);
        }
        _multikills?.Leave(slot);
        _state.ResetTransientStateBySlot(slot);
        _weapons.ClearRestrictionsBySlot(slot);
        _weeklyPlayers.Remove(slot);
        _progression.OnPlayerDisconnectBySlot(slot);
    }

    // --- Game Events ---

    private void RegisterGameEvents()
    {
        // Connection, disconnect, and team-change session lifecycle hooks
        GuardedRegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
                _progression.EnsureSession(player);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventPlayerDisconnect>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                _multikills?.Leave(player.Slot);
                _fireballs.RemoveSlot(player.Slot);
                var session = _progression.GetTypedSession(player);
                ulong steamId = PluginEventDecisions.ResolveEventDisconnectSteamId(
                    session != null, session?.SteamId ?? 0UL, player.SteamID);
                if (session != null) _engine.CleanupPlayer(player, session, isDisconnect: true);
                if (PluginEventDecisions.ShouldClearSteamIdState(steamId))
                {
                    _menus.ClearPlayerState(steamId);
                    _shop.OnPlayerDisconnect(steamId);
                }
                _state.ResetTransientState(player, isDisconnect: true);
                _weapons.ClearRestrictions(player);
                _progression.OnPlayerDisconnect(player);
            }
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventPlayerTeam>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                var session = _progression.GetTypedSession(player);
                if (session != null) _engine.CleanupPlayer(player, session);
                _state.ResetTransientState(player, isDisconnect: false);
                _weapons.ClearRestrictions(player);
                _multikills?.Leave(player.Slot);
                _progression.OnReviveContractPlayerLeft(player);

                // Notify root admins of pending GitHub updates once they settle onto a playing team
                if (PluginEventDecisions.ShouldArmRootAdminNotice(player.IsBot, ev.Team))
                {
                    int slot = player.Slot;
                    ulong steamId = player.SteamID;
                    GuardedAddTimer("timer", 1.5f, () =>
                    {
                        if (_unloaded) return;
                        var p = Utilities.GetPlayerFromSlot(slot);
                        if (p is { IsValid: true } && PluginEventDecisions.ShouldNotifyRootAdmin(
                                true, p.IsBot, p.SteamID, steamId))
                            _updater.NotifyRootAdminOnTeamJoin(p);
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventPlayerSpawn>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!PluginEventLogic.IsPlayingTeam(player.Team))
                return HookResult.Continue;

            if (PluginEventDecisions.ShouldJoinMultikillOnSpawn(player.IsBot, player.IsHLTV))
                _multikills?.Join(player.Slot, player.Team);
            _models.BeginSpawn(player.Slot, player.PlayerPawn.Raw, player.Team, Server.CurrentTime);
            ScheduleTraceProbe();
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

                // Mark early spawns so ProgressionService can re-apply DB-loaded race/skills once async load completes
                if (PluginEventDecisions.ShouldMarkSpawnedBeforeDbLoad(session.IsBot, session.IsLoaded))
                    session.SpawnedBeforeDbLoad = true;

                // Clear prior life's transient effects/restrictions before applying the current spawn loadout
                _engine.CleanupPlayer(p!, session);
                _state.ResetTransientState(p!, isDisconnect: false);
                _weapons.ClearRestrictions(p!);
                session.UltimateBlocked = false;
                session.SkillsDisabled = false;

                // Assign bot race/skills or apply any deferred human race switch / skill reset queued during the last round
                if (session.IsBot)
                {
                    _bots.SetupBotOnSpawn(p!, session);
                }
                else
                {
                    _progression.TryApplyPendingRaceOnSpawn(p!, session);
                    WeeklySpawn(p!);
                    if (session.ShowRaceArrival)
                    {
                        session.ShowRaceArrival = false;
                        if (p!.PlayerPawn.Value?.AbsOrigin is { } arrival)
                            _effects.PlaySkillFx(SkillFx.Arrival, arrival, p);
                    }
                    if (session.PendingSkillReset)
                    {
                        _progression.ApplySkillResetNow(p!, session, fireEvent: false);
                    }
                }

                var race = _registry.GetRace(session.CurrentRaceKey) ?? _registry.GetDefaultRace(_config.DefaultRace);
                if (race == null) return;

                // RefreshPlayerModels resolves the latest race after the spawn delay.
                // Balance stats: one pick per human spawn with the race active (bots excluded)
                if (PluginEventDecisions.ShouldRecordRacePick(session.IsBot))
                    _raceStats.RecordPick(race.Key);

                // WCS-96: remember first spawn race of the round for the team diversity bonus
                if (PluginEventDecisions.ShouldRecordDiversity(session.IsBot, _config.TeamDiversityBonus))
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    _progression.RecordSpawnRaceForDiversity(p!, race.Key, race.Enabled, isWarmup);
                }

                UpdateRewindTracking(p!, session, race);

                ApplyWeaponRestrictions(p!, race);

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
                    if (PluginEventLogic.ShouldAutoBuyOnSpawn(
                            session.IsBot, session.IsLoaded, session.ShopAutoBuyEnabled,
                            session.LastPurchasedItems.Count))
                    {
                        ulong spawnSteamId = p!.SteamID;
                        int expectedRound = _roundGeneration;
                        _state.CancelPlayerTimers(p!, "shop_auto_buy");
                        // Slight delay ensures CS2 round-start money is awarded and spawn skills/items finish first
                        _state.SchedulePlayerTimer(p!, 0.15f, () =>
                        {
                            var live = Utilities.GetPlayerFromSlot(slot);
                            bool sameHuman = SkillWorld.Live.IsSameHuman(live, spawnSteamId);
                            var liveSession = sameHuman ? _progression.GetTypedSession(live) : null;
                            if (!PluginEventDecisions.ShouldAutoBuyRecheck(
                                    _unloaded, _roundGeneration == expectedRound, sameHuman,
                                    sameHuman && live!.PawnIsAlive,
                                    sameHuman ? live!.Team : CsTeam.None,
                                    liveSession != null, liveSession?.IsLoaded ?? false,
                                    liveSession?.ShopAutoBuyEnabled ?? false,
                                    liveSession?.LastPurchasedItems.Count ?? 0))
                                return;

                            _shop.TryRebuy(live!, isAutoBuy: true);
                        }, repeat: false, tag: "shop_auto_buy");
                    }
                    if (ProgressionService.ShouldShowSpawnText(_config.SpawnText, session.SpawnTextEnabled, session.TotalLevel, _config.SpawnTextDisableLevel))
                    {
                        _effects.PrintChat(p!, PluginEventDecisions.FormatSpawnText(race.Name, session.RaceLevel));
                    }
                }
            });

            return HookResult.Continue;
        });

        var syntheticDeaths = new HashSet<int>();
        // Pre-hook rewrites CommitSuicide deaths from lethal WCS2 skill damage into a single cleanly attributed EventPlayerDeath
        GuardedRegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var victim = ev.Userid;
            if (victim != null && victim.IsValid && _combat.TryConsumePendingSkillKill(victim.Slot, out var pending))
            {
                var att = Utilities.GetPlayerFromSlot(pending.AttackerSlot);
                if (att is { IsValid: true } && PluginEventDecisions.MatchesPendingAttacker(
                        true, att.IsBot, pending.AttackerIsBot,
                        pending.AttackerIsBot ? 0UL : att.SteamID, pending.AttackerSteamId))
                {
                    ev.Attacker = att;
                    syntheticDeaths.Add(victim.Slot);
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

        GuardedRegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var victim = ev.Userid;
            var attacker = ev.Attacker;
            var assister = ev.Assister;

            WeeklyDeath(attacker, victim, assister, ev.Weapon ?? "", ev.Headshot);
            bool syntheticKill = victim is { IsValid: true } && syntheticDeaths.Remove(victim.Slot);

            // Victim death handling: record death origin for resurrection skills, run death triggers, and clear transient state
            if (victim != null && victim.IsValid)
            {
                _fireballs.RemoveSlot(victim.Slot);
                var vSession = _progression.GetTypedSession(victim);
                var vRace = vSession != null ? _registry.GetRace(vSession.CurrentRaceKey) : null;

                // Always consume WCS bonus damage recap before ResetTransientState wipes victim state
                int recapAttackerSlot = attacker != null && attacker.IsValid ? attacker.Slot : -1;
                var (wcsBonusDmg, totalAttackerDmg, lastSkillSource) = _state.GetAndClearWcsDamageRecap(victim.Slot, recapAttackerSlot);

                if (vSession != null && victim.PlayerPawn?.Value?.AbsOrigin is { } deathPos)
                {
                    vSession.LastDeathOrigin = new Vector(deathPos.X, deathPos.Y, deathPos.Z);
                }

                if (vSession != null)
                {
                    if (vRace != null)
                    {
                        // ALWAYS invoke PlayerDeath on every death (even if victim has no death skills) so Blood Mage Phoenix pool & Scroll of Respawn can run before shop eviction!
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
                    }
                    _shop.OnPlayerDeath(vSession);
                    _engine.CleanupPlayer(victim, vSession);
                }

                _state.ResetTransientState(victim, isDisconnect: false);
                _weapons.ClearRestrictions(victim);

                if (attacker is { IsValid: true } && PluginEventLogic.ShouldScheduleKillRecap(
                        _config.KillRecapEnabled, vSession != null, vSession?.KillRecapEnabled ?? false,
                        victim.IsBot, true, attacker.Slot, victim.Slot))
                {
                    ScheduleKillRecapToast(victim, attacker, ev.Weapon ?? string.Empty, ev.Headshot, wcsBonusDmg, totalAttackerDmg, lastSkillSource);
                }
            }

            if (victim is { IsValid: true }) TrackMultikill(attacker, victim);

            // Killer XP and on-kill skill triggers (respecting FFA toggle and excluding suicides)
            if (attacker is { IsValid: true } && victim is { IsValid: true } && PluginEventLogic.ShouldCreditKill(
                    true, true, attacker.Slot, victim.Slot,
                    _config.FfaEnabled, attacker.Team, victim.Team))
            {
                // Balance stats: human-vs-human only; bots, suicides and world deaths never reach this gate
                if (!attacker.IsBot && !victim.IsBot)
                {
                    _raceStats.RecordKill(_progression.GetTypedSession(attacker)?.CurrentRaceKey);
                    _raceStats.RecordDeath(_progression.GetTypedSession(victim)?.CurrentRaceKey);
                    _progression.GetTypedSession(attacker)?.MapSession.RecordKill();
                    _progression.GetTypedSession(victim)?.MapSession.RecordDeath();

                    var questEvents = PluginEventDecisions.DeathQuestEvents(
                        _config.DailyQuestXp, attacker.IsBot, victim.IsBot,
                        ev.Headshot, WeaponService.IsKnifeName(ev.Weapon));
                    if (questEvents.Count > 0)
                    {
                        bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                            .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                        foreach (var questEvent in questEvents)
                            _progression.RecordDailyQuestEvent(attacker, questEvent, isWarmup);
                    }
                }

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
                        IsSkillDamage = syntheticKill,
                        Attacker = attacker,
                        Victim = victim,
                        WeaponName = ev.Weapon ?? string.Empty,
                        IsHeadshot = ev.Headshot
                    };
                    _engine.TriggerEvent(SkillTrigger.PlayerKill, killCtx);
                }
            }

            if (victim != null && victim.IsValid)
            {
                _progression.HandleMostWantedDeath(attacker, victim);
                _progression.OnReviveContractPlayerDied(victim);
                bool waitForRecap = PluginEventDecisions.ShouldWaitForRecap(
                    _config.KillRecapEnabled, _progression.GetTypedSession(victim)?.KillRecapEnabled ?? false);
                var (hint, delayed, hintDelay) = PluginEventDecisions.DecidePredictionHint(
                    _config.PredictionXp, victim.IsBot, waitForRecap,
                    Hud.ToastState.Duration(_progression.GetTypedSession(victim)?.KillRecapSeconds ?? 7));
                if (hint)
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    // Print concise chat hint (never collides with the HTML Kill Recap toast; delayed if recap is active)
                    if (delayed)
                    {
                        int vSlot = victim.Slot;
                        ulong vSteamId = victim.SteamID;
                        int capturedGen = _roundGeneration;
                        GuardedAddTimer("timer", hintDelay, () =>
                        {
                            if (_unloaded || capturedGen != _roundGeneration) return;
                            var live = Utilities.GetPlayerFromSlot(vSlot);
                            if (SkillWorld.Live.IsSameHuman(live, vSteamId) && !live!.PawnIsAlive)
                                _progression.MaybeHintPredictionOnDeath(live, isWarmup);
                        }, TimerFlags.STOP_ON_MAPCHANGE);
                    }
                    else
                    {
                        _progression.MaybeHintPredictionOnDeath(victim, isWarmup);
                    }
                }
            }

            if (assister is { IsValid: true } && victim is { IsValid: true } && PluginEventLogic.ShouldAwardAssist(
                    true, true, assister.Slot, victim.Slot, _config.AssistXp,
                    _config.FfaEnabled, assister.Team, victim.Team))
            {
                _progression.GiveXp(assister, _config.AssistXp, "assist");
            }

            if (assister is { IsValid: true } && victim is { IsValid: true } && PluginEventLogic.ShouldRecordDailyQuestAssist(
                    _config.DailyQuestXp,
                    true, assister.IsBot, true, victim.IsBot,
                    assister.Slot, victim.Slot,
                    _config.FfaEnabled, assister.Team, victim.Team))
            {
                bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                    .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                _progression.RecordDailyQuestEvent(assister, DailyQuestEvent.Assist, isWarmup);
            }

            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventPlayerJump>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid)
                _state.OnPlayerJump(ev.Userid);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventWeaponFire>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                if (_state.IsSpiritWalking(player.Slot) && _state.ShouldBreakSpiritWalkOnAttack(player.Slot))
                {
                    _state.CancelSpiritWalk(player);
                    _effects.PrintChat(player, PluginEventDecisions.SpiritWalkEndedLine);
                }

                _state.OnWeaponFire(player);

                // Roll infinite-ammo clip refund for firearms (excluding melee, throwables, utility, and taser)
                float infChance = _state.GetInfiniteAmmoChance(player.Slot);
                if (infChance > 0f && PlayerStateManager.TryGetAlivePawn(player, out var firePawn))
                {
                    double roll = _rng.NextDouble();
                    var weapon = PluginEventDecisions.RefundTarget(
                        infChance, roll, firePawn,
                        static pawn => pawn.WeaponServices?.ActiveWeapon?.Value,
                        static w => w.IsValid,
                        static w => InfiniteAmmoLogic.IsExcludedWeapon(w.DesignerName),
                        static w => w.VData?.MaxClip1 ?? 0, static w => w.Clip1);
                    if (weapon != null)
                    {
                        weapon.Clip1 += 1;
                        Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
                    }
                }
            }
            return HookResult.Continue;
        });

        // Re-sync invisibility alpha on newly picked-up/equipped weapons and refresh Reincarnation weapon snapshots
        GuardedRegisterEventHandler<EventItemPickup>((ev, _) =>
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
                    if (PluginEventDecisions.ShouldSnapshotWeaponsOnPickup(s != null, p.PawnIsAlive))
                        s!.LastDeathWeapons = _weapons.SnapshotWeapons(p);
                });
            }
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventItemEquip>((ev, _) =>
        {
            var player = ev.Userid;
            if (player != null && player.IsValid)
            {
                _state.ReapplyRenderState(player);
            }
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventCsWinPanelMatch>((_, _) =>
        {
            _matchPanelVisible = true;
            DrawSkillHud();
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventRoundStart>((ev, _) =>
        {
            _matchPanelVisible = false;
            _damageNumbers.Clear();
            _roundGeneration++;
            _skillHud.ClearToasts();
            WeeklyRoundStart(Skills.Primitives.SkillWorld.Live.Warmup);
            _progression.OnRoundStart(Skills.Primitives.SkillWorld.Live.Warmup);
            _multikills = _config.MultikillXp > 0 ? new MultikillTracker() : null;
            if (_multikills != null)
                foreach (var p in Utilities.GetPlayers())
                    if (p.IsValid && PluginEventDecisions.ShouldJoinMultikillOnRoundStart(true, p.IsBot, p.IsHLTV, p.Team))
                        _multikills.Join(p.Slot, p.Team);
            _fireballs.Clear();
            ClearAllPoisonSmokes();
            _decoyTeleports.Clear();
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

            ScheduleTraceProbe();

            // WCS-95: show round-start HTML toast listing remaining Daily Quest objectives for human players
            if (_config.DailyQuestXp > 0)
            {
                int capturedGen = _roundGeneration;
                GuardedAddTimer("timer", 1.2f, () =>
                {
                    if (_unloaded || capturedGen != _roundGeneration) return;
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    if (isWarmup) return;

                    foreach (var p in Utilities.GetPlayers())
                    {
                        bool menuOpen = p is { IsValid: true, IsBot: false, IsHLTV: false }
                            && p.Connected == PlayerConnectedState.Connected
                            && PluginEventLogic.IsPlayingTeam(p.Team)
                            && (_panorama.IsOpen(p.Slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null);
                        if (p is not { IsValid: true } || !PluginEventLogic.ShouldShowRoundStartQuestToast(
                                true, p.IsBot, p.IsHLTV,
                                p.Connected == PlayerConnectedState.Connected, p.Team, menuOpen))
                            continue;

                        string? html = _progression.BuildRoundStartQuestToastHtml(p);
                        if (!string.IsNullOrEmpty(html))
                        {
                            var (useToast, title, body) =
                                PluginEventDecisions.PlanQuestToast(Hud.ToastState.Plain(html));
                            if (!useToast || !ShowToast(p, title, body, 5))
                                p.PrintToCenterHtml(html, 5);
                        }
                    }
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventRoundEnd>((ev, _) =>
        {
            _damageNumbers.Clear();
            _roundGeneration++;
            _multikills = null;
            _engine.OnRoundEnd();
            CsTeam winner = (CsTeam)ev.Winner;
            bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
            WeeklyRoundEnd(winner, isWarmup);
            bool awardComeback = PluginEventDecisions.IsComebackAwardActive(
                _teamStreaks.RecordRoundResult(
                    (int)winner,
                    _config.ComebackAfterLosses,
                    _config.FfaEnabled,
                    isWarmup,
                    out int comebackTeam,
                    out int comebackStreak),
                _config.ComebackXp);
            HashSet<ulong>? comebackAwarded = awardComeback ? new HashSet<ulong>() : null;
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

                var award = PluginEventLogic.DecideRoundEndAward(
                    p.Team, winner, p.PawnIsAlive, p.IsBot, p.IsHLTV,
                    _config.RoundWinXp, _config.RoundSurvivalXp,
                    comebackAwarded != null, comebackTeam);
                if (award.WinXp)
                    _progression.GiveXp(p, _config.RoundWinXp, "round win");
                else if (award.SurvivalXp)
                    _progression.GiveXp(p, _config.RoundSurvivalXp, "surviving the round");

                // WCS-65: opt-in comeback XP bonus for human players on a losing streak (max 1x per round, no event-multiplier stacking)
                if (award.ComebackEligible && comebackAwarded!.Add(p.SteamID))
                {
                    _progression.GiveXp(p, _config.ComebackXp, PluginEventDecisions.FormatComebackReason(comebackStreak), applyEventMultiplier: false, enforceMinPlayers: true);
                }

                _engine.CleanupPlayer(p, s);
            }

            _progression.EvaluateReviveContractsAtRoundEnd(isWarmup);
            _progression.EvaluatePredictionsAtRoundEnd(winner, isWarmup);
            _progression.EvaluateTeamDiversityAtRoundEnd(isWarmup);
            _shop.OnRoundEnd(sessions);
            _progression.SaveAllDirty();
            return HookResult.Continue;
        });

        // Explosive molotov / fireball launch: track throw per slot, then resolve the projectile entity next frame to apply speed and VFX
        GuardedRegisterEventHandler<EventGrenadeThrown>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;

            var grenadeKind = FireballLogic.ClassifyWeapon(ev.Weapon);
            if (grenadeKind == GrenadeKind.Other)
                return HookResult.Continue;

            bool isExcluded = FireballLogic.IsExcludedThrow(grenadeKind, cfg.IncludeIncendiary);
            var tracked = _fireballs.BeginThrow(player.Slot, isExcluded, Server.CurrentTime, SnapshotThrow);

            int slot = player.Slot;
            Server.NextFrame(() =>
            {
                if (_unloaded) return;
                var p = Utilities.GetPlayerFromSlot(slot);
                if (!PlayerStateManager.TryGetAlivePawn(p, out var pawn)) return;
                if (!_state.TryGetExplosiveMolotov(slot, out var activeCfg)) return;

                var projectileCandidates = new List<CMolotovProjectile>();
                foreach (var name in new[] { "molotov_projectile", "incgrenade_projectile" })
                    foreach (var ent in Utilities.FindAllEntitiesByDesignerName<CMolotovProjectile>(name))
                        if (ent is { IsValid: true } && !_fireballs.IsProcessed(ent.EntityHandle.Raw))
                            projectileCandidates.Add(ent);
                int selectedProjectile = FireballLogic.SelectProjectileIndex(
                    projectileCandidates.Select(ent => new FireballProjectileCandidate(
                        (int)ent.Index, ent.EntityHandle.Raw,
                        ent.Thrower?.Value is { } thrower ? (int)thrower.Index : null,
                        ent.IsValid)).ToList(),
                    _fireballs.ProcessedHandles, (int)pawn.Index);
                CMolotovProjectile? molotov = selectedProjectile >= 0
                    ? projectileCandidates[selectedProjectile]
                    : null;

                if (molotov == null || !molotov.IsValid) return;
                _fireballs.ClaimProjectile(tracked, molotov.EntityHandle.Raw, molotov);

                if (tracked.IsExcluded) return;

                // Override launch vector from eye position along aim direction when custom fireball speed is configured
                if (PluginEventDecisions.ShouldOverrideFireballLaunch(
                        activeCfg.LaunchSpeed, pawn.AbsOrigin != null)
                    && pawn.AbsOrigin is { } pawnOrigin)
                {
                    float eyeZ = PluginEventDecisions.FireballEyeHeight(
                        pawn.CameraServices?.OldPlayerViewOffsetZ);
                    var eyePos = new Vector3(pawnOrigin.X, pawnOrigin.Y, pawnOrigin.Z + eyeZ);
                    var angles = pawn.EyeAngles;
                    var forward = FireballLogic.ForwardVector(angles.X, angles.Y);
                    var spawn = FireballLogic.SpawnPosition(eyePos, forward);
                    var velocity = FireballLogic.LaunchVelocity(forward, activeCfg.LaunchSpeed);
                    molotov.Teleport(
                        new Vector(spawn.X, spawn.Y, spawn.Z),
                        molotov.AbsRotation ?? QAngle.Zero,
                        new Vector(velocity.X, velocity.Y, velocity.Z));
                }

                if (activeCfg.FireballVisuals)
                {
                    if (EffectsService.IsSafeResourcePath(activeCfg.FireballModel, ".vmdl"))
                        molotov.SetModel(activeCfg.FireballModel.Trim());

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

        // Explosive molotov / fireball detonation: match back to tracked throw, deal radial falloff damage, and spawn impact VFX
        GuardedRegisterEventHandler<EventMolotovDetonate>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;

            bool throwExcluded = _fireballs.MatchDetonation(
                player.Slot, Server.CurrentTime, new Vector3(ev.X, ev.Y, ev.Z), SnapshotThrow);

            if (!cfg.IncludeIncendiary && throwExcluded)
                return HookResult.Continue;

            var origin = new Vector(ev.X, ev.Y, ev.Z);
            float radius = PluginEventDecisions.FireballSplashRadius(cfg.Radius);

            foreach (var enemy in _combat.GetPlayersInRadius(origin, radius, teamFilter: null, exclude: player, aliveOnly: true))
            {
                if (!PluginEventDecisions.ShouldDamageFireballEnemy(enemy.Team, player.Team, _config.FfaEnabled)) continue;
                if (!PlayerStateManager.TryGetAlivePawn(enemy, out var enemyPawn) || enemyPawn.AbsOrigin is not { } enemyOrigin) continue;

                float dist = PluginEventDecisions.Distance3D(
                    new Vector3(enemyOrigin.X, enemyOrigin.Y, enemyOrigin.Z),
                    new Vector3(origin.X, origin.Y, origin.Z));
                float dmg = FireballLogic.FalloffDamage(dist, radius, cfg.BaseDamage, cfg.MinDamage);
                if (dmg > 0f)
                {
                    _combat.DealDamage(enemy, player, dmg, "molotov", ignoreArmor: cfg.IgnoreArmor, damageType: cfg.DamageType);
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

        // Poison smoke cloud lifecycle: start periodic AoE poison ticks on detonation, stop immediately on expiry
        GuardedRegisterEventHandler<EventSmokegrenadeDetonate>((ev, _) =>
        {
            int entityId = ev.Entityid;
            if (!_poisonSmokes.TryTakePending(entityId, out var pending))
            {
                var thrower = ev.Userid;
                if (thrower == null || !thrower.IsValid || !_state.TryGetPoisonSmoke(thrower.Slot, out var fallbackCfg))
                    return HookResult.Continue;

                pending = new PendingPoisonSmoke(
                    thrower.Slot,
                    thrower.SteamID,
                    thrower.IsBot,
                    thrower.Team,
                    fallbackCfg,
                    Server.CurrentTime);
            }

            var center = new Vector(ev.X, ev.Y, ev.Z);
            var cfg = pending.Config;
            _effects.PlaySkillFx(SkillFx.Cloud, center, timing: new(cfg.MaxCloudDuration));
            float expiresAt = PluginEventDecisions.PoisonCloudExpiresAt(Server.CurrentTime, cfg.MaxCloudDuration);

            var (toxR, toxG, toxB) = PoisonSmokeLogic.ClampColor(cfg.ColorR, cfg.ColorG, cfg.ColorB);
            var toxicColor = Color.FromArgb(210, toxR, toxG, toxB);
            _effects.DrawShockwave(
                center,
                35f,
                cfg.Radius,
                toxicColor,
                waves: 2,
                waveInterval: 0.14f,
                ringLife: 0.45f,
                width: 2.5f,
                zOffset: 12f);

            _poisonSmokes.StartCloud(entityId, GuardedAddTimer("timer",
                cfg.Interval,
                () => TickPoisonCloud(entityId, center, pending, expiresAt),
                TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE), KillTimer);

            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventSmokegrenadeExpired>((ev, _) =>
        {
            int entityId = ev.Entityid;
            StopPoisonCloud(entityId);
            _poisonSmokes.RemovePending(entityId);
            return HookResult.Continue;
        });

        // Decoy teleportation: trigger on decoy landing (default) or detonation, deduplicated per entity
        GuardedRegisterEventHandler<EventDecoyStarted>((ev, _) =>
        {
            HandleDecoyTeleport(ev.Userid, ev.Entityid, ev.X, ev.Y, ev.Z, isDetonate: false);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventDecoyDetonate>((ev, _) =>
        {
            HandleDecoyTeleport(ev.Userid, ev.Entityid, ev.X, ev.Y, ev.Z, isDetonate: true);
            return HookResult.Continue;
        });

        // Objective XP awards (bomb plant/detonation/defuse and hostage rescue)
        GuardedRegisterEventHandler<EventBombPlanted>((ev, _) =>
        {
            WeeklyEvent(ev.Userid, "plants");
            AwardObjective(ev.Userid, ObjectiveKind.BombPlanted, _config.BombPlantXp);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventBombExploded>((ev, _) =>
        {
            AwardObjective(ev.Userid, ObjectiveKind.BombExploded, _config.BombExplodeXp);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventBombDefused>((ev, _) =>
        {
            WeeklyEvent(ev.Userid, "defuses");
            AwardObjective(ev.Userid, ObjectiveKind.BombDefused, _config.BombDefuseXp);
            return HookResult.Continue;
        });

        GuardedRegisterEventHandler<EventHostageRescued>((ev, _) =>
        {
            AwardObjective(ev.Userid, ObjectiveKind.HostageRescued, _config.HostageRescueXp);
            return HookResult.Continue;
        });

        // Opt-in round MVP XP (WCS-86): CS2 fires round_mvp once per round for its
        // picked MVP; award through the same GiveXp path as the objective awards
        // (event multiplier, min_players_for_xp and bot handling included).
        GuardedRegisterEventHandler<EventRoundMvp>((ev, _) =>
        {
            bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
            if (!isWarmup) WeeklyEvent(ev.Userid, "mvp");
            if (MvpXpHelper.ShouldAward(_config.MvpXp, isWarmup, ev.Userid != null && ev.Userid.IsValid))
                _progression.GiveXp(ev.Userid!, _config.MvpXp, "round MVP");
            return HookResult.Continue;
        });
    }

    private void AwardObjective(CCSPlayerController? player, ObjectiveKind kind, int configuredXp)
    {
        if (player == null || !player.IsValid) return;
        var award = PluginEventDecisions.DecideObjective(kind, configuredXp, _config.DailyQuestXp);
        if (award.Xp > 0)
            _progression.GiveXp(player, award.Xp, award.Reason);
        if (award.RecordQuest)
        {
            bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
            _progression.RecordDailyQuestEvent(player, DailyQuestEvent.ObjectivePlantOrDefuse, isWarmup);
        }
    }

    private static void KillTimer(CounterStrikeSharp.API.Modules.Timers.Timer timer)
    {
        try { timer.Kill(); } catch { }
    }

    // --- Poison Smoke Tracking & Cloud Ticks ---

    // Engine-free view of a tracked throw for FireballLogic correlation
    private static FireballThrowSnapshot SnapshotThrow(TrackedFireballThrow<CMolotovProjectile> t)
        => new(t.IsExcluded, t.ThrownAt, t.HandleRaw,
            t.Entity != null,
            t.Entity?.IsValid ?? false,
            t.Entity is { IsValid: true } ent && ent.AbsOrigin is { } pos
                ? new Vector3(pos.X, pos.Y, pos.Z)
                : null);

    private void OnEntitySpawned(CEntityInstance entity)
    {
        if (_unloaded || entity == null || !entity.IsValid) return;
        if (!PluginEventDecisions.IsSmokeProjectile(entity.DesignerName))
            return;

        var smoke = new CSmokeGrenadeProjectile(entity.Handle);
        Server.NextFrame(() =>
        {
            if (_unloaded || !smoke.IsValid) return;
            var throwerPawn = smoke.Thrower?.Value;
            if (throwerPawn == null || !throwerPawn.IsValid) return;
            var owner = throwerPawn.OriginalController?.Value ?? throwerPawn.Controller?.Value?.As<CCSPlayerController>();
            if (owner == null || !owner.IsValid) return;
            if (!_state.TryGetPoisonSmoke(owner.Slot, out var cfg)) return;

            if (smoke.SmokeColor != null)
            {
                smoke.SmokeColor.X = cfg.ColorR;
                smoke.SmokeColor.Y = cfg.ColorG;
                smoke.SmokeColor.Z = cfg.ColorB;
                Utilities.SetStateChanged(smoke, "CSmokeGrenadeProjectile", "m_vSmokeColor");
            }

            float now = Server.CurrentTime;
            _poisonSmokes.AddPending((int)smoke.Index, new PendingPoisonSmoke(
                owner.Slot,
                owner.SteamID,
                owner.IsBot,
                owner.Team,
                cfg,
                now), now);
        });
    }

    private void TickPoisonCloud(int entityId, Vector center, PendingPoisonSmoke pending, float expiresAt)
    {
        if (PluginEventDecisions.IsPoisonCloudExpired(_unloaded, Server.CurrentTime, expiresAt))
        {
            StopPoisonCloud(entityId);
            return;
        }

        var cfg = pending.Config;
        _effects.PlaySkillFx(SkillFx.Cloud, center, timing: new(expiresAt - Server.CurrentTime));
        var attacker = ResolvePlayerByIdentity(pending.OwnerSlot, pending.OwnerSteamId, pending.OwnerIsBot);
        bool allowFriendlyFire = PoisonSmokeLogic.AllowFriendlyFire(cfg.HitAllies, _config.FfaEnabled);

        foreach (var target in _combat.GetPlayersInRadius(center, cfg.Radius, aliveOnly: true))
        {
            bool isSelf = attacker != null && target.Slot == attacker.Slot;
            if (!PoisonSmokeLogic.ShouldHitTarget(
                    target.Team, pending.OwnerTeam, isSelf, cfg.AffectSelf, allowFriendlyFire))
                continue;

            if (_state.IsGodMode(target)) continue;
            if (!PlayerStateManager.TryGetAlivePawn(target, out var targetPawn)) continue;

            float dmg = PoisonSmokeLogic.TickDamage(cfg.DamagePerTick, cfg.CanKill, targetPawn.Health);

            if (dmg > 0f)
            {
                _combat.DealDamage(
                    target,
                    attacker,
                    dmg,
                    weaponHint: "smokegrenade",
                    ignoreArmor: cfg.IgnoreArmor,
                    isSkillDamage: true,
                    allowFriendlyFire: allowFriendlyFire,
                    damageType: cfg.DamageType);
            }

            if (!PlayerStateManager.TryGetAlivePawn(target, out _))
                continue;

            if (SkillHelpers.CloneOrigin(target) is { } victimOrigin)
                _effects.PlaySkillFx(SkillFx.Bubbles, victimOrigin, target, timing: new(cfg.Interval));
            if (cfg.Fade)
                _effects.SendFade(target, Color.FromArgb(45, cfg.ColorR, cfg.ColorG, cfg.ColorB), 250, 180);

            if (PoisonSmokeLogic.ShouldSlow(cfg.SlowAmount))
                _state.SetSpeedMultiplier(target, "poison_smoke", PoisonSmokeLogic.SlowMultiplier(cfg.SlowAmount), PluginEventDecisions.PoisonSlowDuration(cfg.Interval));
        }
    }

    private void StopPoisonCloud(int entityId)
        => _poisonSmokes.StopCloud(entityId, KillTimer);

    private void ClearAllPoisonSmokes()
        => _poisonSmokes.ClearAll(KillTimer);

    private static CCSPlayerController? ResolvePlayerByIdentity(int slot, ulong steamId, bool isBot)
    {
        if (slot < 0) return null;
        var candidate = Utilities.GetPlayerFromSlot(slot);
        if (candidate == null || !PluginEventDecisions.MatchesIdentity(
                slot, candidate.IsValid,
                candidate.IsValid && candidate.Connected == PlayerConnectedState.Connected,
                candidate.IsValid && candidate.IsBot, isBot,
                candidate.IsValid ? candidate.SteamID : 0UL, steamId))
            return null;
        return candidate;
    }

    private void HandleDecoyTeleport(CCSPlayerController? player, int entityId, float x, float y, float z, bool isDetonate)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (!_state.TryGetDecoyTeleport(player!.Slot, out var cfg)) return;
        if (!_decoyTeleports.TryClaim(entityId, cfg.OnDetonate, isDetonate)) return;

        var oldPos = pawn.AbsOrigin;
        if (oldPos == null) return;

        var startSnapshot = new Vector(oldPos.X, oldPos.Y, oldPos.Z);
        var destPos = DecoyLogic.Destination(x, y, z);
        var dest = new Vector(destPos.X, destPos.Y, destPos.Z);

        if (!DecoyLogic.IsWithinMaxDistance(
                new Vector3(startSnapshot.X, startSnapshot.Y, startSnapshot.Z), x, y, z, cfg.MaxDistance))
        {
            _effects.PrintChat(player, PluginEventDecisions.FormatDecoyTooFar(cfg.MaxDistance));
            return;
        }

        if (!_teleport.TeleportSafe(player, dest))
            return;

        var (beamR, beamG, beamB) = PoisonSmokeLogic.ClampColor(cfg.ColorR, cfg.ColorG, cfg.ColorB);
        var beamColor = Color.FromArgb(255, beamR, beamG, beamB);
        _effects.DrawJaggedLightning(
            new Vector(startSnapshot.X, startSnapshot.Y, startSnapshot.Z + 40f),
            new Vector(dest.X, dest.Y, dest.Z + 40f),
            beamColor,
            width: 3.2f,
            duration: 0.65f,
            segments: 6,
            jitter: 24f);
        _effects.PlaySkillFx(SkillFx.Decoy, startSnapshot, player);
        _effects.DrawHelix(dest, 42f, 82f, beamColor, Color.White, duration: 1.0f, width: 2.5f, doubleHelix: true);
        _effects.SpawnParticle(dest, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);

        if (!string.IsNullOrWhiteSpace(cfg.Sound))
            _effects.PlaySound(player, cfg.Sound);

        if (cfg.RemoveDecoy)
        {
            try
            {
                var decoyEnt = Utilities.GetEntityFromIndex<CBaseEntity>(entityId);
                if (decoyEnt is { IsValid: true } && PluginEventDecisions.ShouldRemoveDecoy(
                        cfg.RemoveDecoy, true, decoyEnt.DesignerName))
                {
                    decoyEnt.Remove();
                }
            }
            catch { /* entity may already be freed */ }
        }
    }

    // --- Combat Damage Pipeline ---

    // Pre-damage pipeline: re-entrancy guard -> immunities -> PvP resolution -> victim passives -> attacker skills -> post-armor lethal-save
    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn victimPawn, CTakeDamageInfo info)
    {
        if (victimPawn == null || !victimPawn.IsValid) return HookResult.Continue;
        // Skip recursive re-entry when WCS2 itself deals synthetic skill damage
        if (_combat.IsApplyingSkillDamage) return HookResult.Continue;

        var victim = victimPawn.OriginalController?.Value;
        if (victim == null || !victim.IsValid) return HookResult.Continue;

        // 1-3b. Pre-PvP immunities (godmode/fall/headshot/burn; burn before the
        // PvP check so it also blocks the player's own Molotov/Incendiary fire).
        // Finite headshot-block charges are evaluated after PvP validation below.
        bool isHeadshot = info.GetHitGroup() == HitGroup_t.HITGROUP_HEAD;
        bool burnImmune = _state.IsBurnImmune(victim);
        var block = DamagePipelineLogic.DecidePrePvpBlock(
            godMode: _state.IsGodMode(victim),
            isFallDamage: ((DamageTypes_t)info.BitsDamageType & DamageTypes_t.DMG_FALL) != 0,
            fallDamageImmune: _state.IsFallDamageImmune(victim),
            isHeadshot: isHeadshot,
            headshotImmune: _state.IsHeadshotImmune(victim),
            burnImmune: burnImmune,
            isBurnDamage: burnImmune && DamagePipelineLogic.IsBurnDamage(
                (DamageTypes_t)info.BitsDamageType,
                info.Inflictor?.Value?.DesignerName,
                info.Ability?.Value?.DesignerName));
        if (block != PreDamageBlock.None)
        {
            info.Damage = 0f;
            return HookResult.Handled;
        }

        // Resolve attacker controller
        CCSPlayerController? attacker = null;
        var attackerEnt = info.Attacker?.Value;
        if (attackerEnt != null && attackerEnt.IsValid)
        {
            attacker = PluginEventDecisions.ClassifyAttackerEntity(
                attackerEnt is CCSPlayerPawn, attackerEnt is CCSPlayerController,
                attackerEnt.DesignerName) switch
            {
                AttackerEntityKind.Pawn => ((CCSPlayerPawn)attackerEnt).OriginalController?.Value,
                AttackerEntityKind.Controller => (CCSPlayerController)attackerEnt,
                AttackerEntityKind.PlayerDesigner =>
                    new CCSPlayerPawn(attackerEnt.Handle).OriginalController?.Value,
                AttackerEntityKind.ControllerDesigner => new CCSPlayerController(attackerEnt.Handle),
                _ => null,
            };
        }

        bool isPvp = attacker is { IsValid: true } && DamagePipelineLogic.IsPvp(
            true, attacker == victim, attacker.Slot, victim.Slot,
            _config.FfaEnabled, attacker.TeamNum, victim.TeamNum);
        if (!isPvp) return HookResult.Continue;

        // 3c. Finite headshot-block charges (e.g. Helm of Excellence) — only consumed on actual PvP enemy hits
        if (PluginEventDecisions.ShouldTryHeadshotBlock(isHeadshot, info.Damage) && _state.TryConsumeHeadshotBlock(victim))
        {
            info.Damage = 0f;
            _effects.PlayNotificationSound(victim, "Player.DamageHeadShotArmor.Victim");
            _effects.PrintChat(victim, PluginEventDecisions.HelmBlockedLine);
            return HookResult.Handled;
        }

        // Block attacks that land before the next Hex weapon check.
        if (_state.IsHexKnifeOnly(attacker!.Slot))
        {
            string attWeapon = PluginEventDecisions.WeaponNameFallback(
                info.Ability?.Value?.DesignerName,
                info.Inflictor?.Value?.DesignerName,
                attacker.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName);
            bool isAllowedMelee = DamagePipelineLogic.IsAllowedHexMelee(attWeapon);
            if (!isAllowedMelee)
            {
                info.Damage = 0f;
                return HookResult.Handled;
            }
        }

        // Spirit Walk break-on-attack (covers melee/grenade hits that do not trigger EventWeaponFire)
        if (_state.IsSpiritWalking(attacker.Slot) && _state.ShouldBreakSpiritWalkOnAttack(attacker.Slot))
        {
            _state.CancelSpiritWalk(attacker);
            _effects.PrintChat(attacker, PluginEventDecisions.SpiritWalkEndedLine);
        }

        var vSession = _progression.GetTypedSession(victim);
        var vRace = vSession != null ? _registry.GetRace(vSession.CurrentRaceKey) : null;
        var aSession = _progression.GetTypedSession(attacker!);
        var aRace = aSession != null ? _registry.GetRace(aSession.CurrentRaceKey) : null;

        // Pre-check whether either side has relevant skills/items so standard gunfights avoid SkillContext allocations and weapon lookups
        bool needsVictimTrigger = DamagePipelineLogic.NeedsVictimTrigger(
            vSession != null, vRace != null, vSession?.SkillsDisabled ?? false,
            vRace?.HasNonLethalVictimSkills ?? false, vSession?.HasActiveItems ?? false,
            _state.HasAnyVictimPassives(victim.Slot));
        bool needsAttackerTrigger = DamagePipelineLogic.NeedsAttackerTrigger(
            aSession != null, aRace != null, aSession?.SkillsDisabled ?? false,
            aRace?.HasAttackerSkills ?? false, aSession?.HasActiveItems ?? false);
        bool canLethalSave = DamagePipelineLogic.CanLethalSave(
            vSession != null, vRace != null, vSession?.SkillsDisabled ?? false,
            vRace?.HasCheatDeathSkill ?? false, vSession?.HasActiveItems ?? false);

        string weaponName = (needsVictimTrigger || needsAttackerTrigger || canLethalSave)
            ? PluginEventDecisions.WeaponNameFallback(
                info.Ability?.Value?.DesignerName,
                info.Inflictor?.Value?.DesignerName,
                attacker!.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName)
            : string.Empty;

        var pipeline = new DamagePipelineState(info.Damage);

        // 4. Victim triggers (evasion, damage absorb, thorns, mirror, etc.)
        if (needsVictimTrigger)
        {
            var victimCtx = new SkillContext
            {
                Services = this,
                Owner = victim,
                OwnerSession = vSession!,
                Race = vRace!,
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
            pipeline.ApplyVictimMultiplier(victimCtx.DamageMultiplier);
            info.Damage = pipeline.Damage;
        }

        // 5. Attacker triggers (fires ONCE on Pre-damage so bonus damage/vampiric/crit/slow/freeze/burn never double-fire!)
        if (needsAttackerTrigger)
        {
            var attackerCtx = new SkillContext
            {
                Services = this,
                Owner = attacker!,
                OwnerSession = aSession!,
                Race = aRace!,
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

            pipeline.ApplyAttacker(attackerCtx.DamageMultiplier, attackerCtx.BonusDamage);
            info.Damage = pipeline.Damage;
        }

        // Timed attacker damage multiplier (e.g. Archon form)
        pipeline.ApplyTimedMultiplier(_state.GetDamageMultiplier(attacker!));

        // Incoming damage amplification on hexed victims
        pipeline.ApplyIncomingMultiplier(_state.GetIncomingDamageMultiplier(victim.Slot));
        info.Damage = pipeline.Damage;

        // Consume the shield before checking lethal damage, without draining it on blocked hits.
        int absorbed = _combat.AbsorbShield(victim, attacker, info.Damage);
        bool fullyAbsorbed = pipeline.ApplyShieldAbsorb(absorbed);
        info.Damage = pipeline.Damage;
        if (fullyAbsorbed) return HookResult.Handled;

        // 6. Post-attacker lethal-save phase (e.g. cheat_death) evaluated against FINAL post-absorb + post-attacker + estimated post-armor damage
        if (canLethalSave && info.Damage >= victimPawn.Health)
        {
            float estimatedHpDamage = EstimatePostArmorDamage(victimPawn, attacker!, info, isHeadshot);
            if (PluginEventDecisions.ShouldRunLethalSave(
                    canLethalSave, info.Damage, estimatedHpDamage, victimPawn.Health))
            {
                var lethalCtx = new SkillContext
                {
                    Services = this,
                    Owner = victim,
                    OwnerSession = vSession!,
                    Race = vRace!,
                    Trigger = SkillTrigger.PlayerVictim,
                    Attacker = attacker,
                    Victim = victim,
                    DamageInfo = info,
                    DamageDealt = estimatedHpDamage,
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
        }

        if (attacker is { IsValid: true } && PluginEventDecisions.ShouldRecordTotalDamage(
                true, attacker.Slot, victim.Slot, info.Damage))
        {
            _state.RecordTotalDamageDealt(victim.Slot, attacker.Slot, info.Damage);
        }

        if (attacker != null && PluginEventDecisions.ShouldRecordWcsDamage(
                pipeline.WcsBonusDamage, attacker.IsValid))
        {
            var attSession = _progression.GetTypedSession(attacker);
            var attRace = attSession != null ? _registry.GetRace(attSession.CurrentRaceKey) : null;
            _state.RecordWcsDamageDealt(victim.Slot, attacker.Slot, pipeline.WcsBonusDamage,
                PluginEventDecisions.WcsDamageSourceLabel(attRace?.Name));
        }

        return pipeline.Modified ? HookResult.Changed : HookResult.Continue;
    }

    // Lethal-save phase for synthetic skill damage (CombatService.DealDamage): runs only
    // cheat_death skills/items so a 1-HP burn/ward/chain tick cannot bypass Cheat Death,
    // while normal weapon evasion/absorb remain bypassed for skill damage.
    private bool TryLethalSaveAgainstSkillDamage(CCSPlayerController victim, CCSPlayerController? attacker, int damage, string weaponHint)
    {
        var vSession = _progression.GetTypedSession(victim);
        var vRace = vSession != null ? _registry.GetRace(vSession.CurrentRaceKey) : null;
        if (!DamagePipelineLogic.CanLethalSave(
                vSession != null, vRace != null, vSession?.SkillsDisabled ?? false,
                vRace?.HasCheatDeathSkill ?? false, vSession?.HasActiveItems ?? false))
        {
            return false;
        }

        var lethalCtx = new SkillContext
        {
            Services = this,
            Owner = victim,
            OwnerSession = vSession!,
            Race = vRace!,
            Trigger = SkillTrigger.PlayerVictim,
            Attacker = attacker,
            Victim = victim,
            DamageDealt = damage,
            WeaponName = weaponHint,
            IsSkillDamage = true,
            IsLethalSavePhase = true
        };
        _engine.TriggerEvent(SkillTrigger.PlayerVictim, lethalCtx);
        return lethalCtx.CancelDamage;
    }

    // Approximates CS2's post-armor HP loss so lethal-save skills (e.g. cheat_death) only trigger when a hit would actually kill.
    // Native inputs (helmet, weapon ArmorRatio) are gathered here; the math is DamagePipelineLogic.
    private static float EstimatePostArmorDamage(CCSPlayerPawn victimPawn, CCSPlayerController attacker, CTakeDamageInfo info, bool isHeadshot)
    {
        return DamagePipelineLogic.EstimatePostArmorDamage(
            info.Damage, victimPawn.ArmorValue, (DamageTypes_t)info.BitsDamageType,
            info.GetHitGroup(), isHeadshot,
            hasHelmet: () => victimPawn.ItemServices != null
                && new CCSPlayer_ItemServices(victimPawn.ItemServices.Handle).HasHelmet,
            weaponArmorRatio: () =>
            {
                try
                {
                    CCSWeaponBase? csWeapon = null;
                    var abilityEnt = info.Ability?.Value;
                    var activeWep = attacker.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value;
                    switch (PluginEventDecisions.DecideArmorRatioSource(
                                abilityEnt != null && abilityEnt.IsValid,
                                abilityEnt != null && abilityEnt.Handle != nint.Zero,
                                abilityEnt is { IsValid: true } && abilityEnt.Handle != nint.Zero ? abilityEnt.DesignerName : null,
                                activeWep is { IsValid: true }))
                    {
                        case ArmorRatioSource.AbilityWeapon:
                            csWeapon = abilityEnt is CCSWeaponBase existing
                                ? existing
                                : new CCSWeaponBase(abilityEnt!.Handle);
                            break;
                        case ArmorRatioSource.ActiveWeapon:
                            csWeapon = activeWep is CCSWeaponBase existingActive
                                ? existingActive
                                : new CCSWeaponBase(activeWep!.Handle);
                            break;
                    }

                    return csWeapon?.VData?.ArmorRatio;
                }
                catch { return null; /* fallback to conservative 0.5f in DamagePipelineLogic */ }
            });
    }

    // --- Visibility & Weapon Acquisition Hooks ---

    // Hot-path per-tick transmit filter: hides alpha==0 invisible players from enemies and hides disguise props from their wearer
    private void OnCheckTransmit(CCheckTransmitInfoList infoList)
    {
        _damageNumbers.Filter(infoList);
        _effects.FilterVisuals(infoList);
        if (!_state.HasAnyCheckTransmitFilters()) return;

        // Pre-collect hidden players' (Slot, Team, entity indices) ONCE per tick before the viewer loop
        _state.FillHiddenFromEnemySlots(_ctHiddenSlots);
        var builder = new PluginEventDecisions.HiddenEntryBuilder(_ctHiddenEntries, _ctHiddenEntityIndices);

        for (int i = 0; i < _ctHiddenSlots.Count; i++)
        {
            int hiddenSlot = _ctHiddenSlots[i];
            var p = Utilities.GetPlayerFromSlot(hiddenSlot);
            if (p is not { IsValid: true, PawnIsAlive: true } ||
                p.PlayerPawn?.Value is not { IsValid: true } pawn ||
                !builder.BeginPlayer(hiddenSlot, p.Team, true, true, true, (int)pawn.Index))
                continue;

            if (pawn!.WeaponServices?.MyWeapons != null)
            {
                foreach (var w in pawn.WeaponServices.MyWeapons)
                {
                    if (w?.Value is { IsValid: true } weapon)
                        builder.AddEntityIndex((int)weapon.Index);
                }
            }
            if (pawn.MyWearables != null)
            {
                foreach (var w in pawn.MyWearables)
                {
                    if (w?.Value is { IsValid: true } wear)
                        builder.AddEntityIndex((int)wear.Index);
                }
            }
            builder.EndPlayer();
        }

        // Fill active disguise props into reusable buffer (also prunes externally destroyed props)
        _state.FillActiveDisguiseProps(_ctDisguiseProps);

        if (_ctHiddenEntries.Count == 0 && _ctDisguiseProps.Count == 0)
            return;

        // Disguise props as (owner, index) pairs for the pure removal planner
        _ctDisguiseIndices.Clear();
        foreach (var (ownerSlot, prop) in _ctDisguiseProps)
            _ctDisguiseIndices.Add((ownerSlot, (int)prop.Index));

        foreach ((CCheckTransmitInfo info, CCSPlayerController? viewer) in infoList)
        {
            if (viewer == null || !viewer.IsValid) continue;
            PluginEventDecisions.CollectTransmitRemovals(
                _ctHiddenEntries, _ctHiddenEntityIndices, _ctDisguiseIndices,
                viewer.Slot, viewer.Team, _config.FfaEnabled,
                _ctRemovals);
            foreach (int index in _ctRemovals)
                info.TransmitEntities.Remove(index);
        }
    }

    // Virtual hook on CCSPlayer_ItemServices::CanAcquire enforcing per-race weapon allowlists and blocklists on buy/pickup
    private HookResult OnCanAcquire(DynamicHook hook)
        => HandlerGuard.Run("hook CanAcquire", () => OnCanAcquireCore(hook),
            Logger, HookResult.Continue);

    private HookResult OnCanAcquireCore(DynamicHook hook)
    {
        if (!_weapons.HasAnyRestrictions) return HookResult.Continue;

        var itemServices = hook.GetParam<CCSPlayer_ItemServices>(0);
        var econView = hook.GetParam<CEconItemView>(1);
        if (itemServices == null || econView == null) return HookResult.Continue;

        var pawn = itemServices.Pawn?.Value;
        var player = pawn?.Controller?.Value?.As<CCSPlayerController>();
        if (player == null || !player.IsValid) return HookResult.Continue;

        if (!_weapons.HasRestrictions(player.Slot)) return HookResult.Continue;

        var vdata = VirtualFunctions.GetCSWeaponDataFromKey(-1, econView.ItemDefinitionIndex.ToString());
        if (PluginEventDecisions.DecideAcquire(
                hasAnyRestrictions: true, hasItemServices: true, hasEconView: true,
                playerValid: true, playerRestricted: true,
                weaponName: vdata?.Name,
                weaponAllowed: vdata != null && !string.IsNullOrEmpty(vdata.Name)
                               && _weapons.IsWeaponAllowed(player, vdata.Name))
            == AcquireDecision.Block)
        {
            hook.SetReturn(AcquireResult.NotAllowedByProhibition);
            return HookResult.Handled;
        }
        return HookResult.Continue;
    }

    // --- Commands & Default Config Sync ---

    // WCS-68: !bank without argument opens the menu (unchanged); !bank <n|all> withdraws directly.
    private void HandleBankCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot) return;
        string rawArg = info.ArgCount > 1 ? info.ArgString : string.Empty;
        if (!BankWithdrawCommand.TryParse(rawArg, out var mode, out int amount, out string error))
        {
            _effects.PrintChat(player, error);
            return;
        }

        switch (mode)
        {
            case BankWithdrawMode.Menu:
                _menus.OpenLevelBankMenu(player);
                break;
            case BankWithdrawMode.Amount:
                _progression.TryWithdrawBankLevels(player, amount, out string feedback);
                _effects.PrintChat(player, feedback);
                break;
            case BankWithdrawMode.All:
                _progression.TryWithdrawAllNeededBankLevels(player, out string allFeedback);
                _effects.PrintChat(player, allFeedback);
                break;
        }
    }

    private static string CleanChatQuery(CommandInfo info)
        => PluginCommandLogic.CleanQuery(info.ArgCount, info.ArgString);

    private static List<string> CollectArgs(CommandInfo info)
        => CollectCommandArguments(info.ArgCount, i => info.GetArg(i));

    internal static List<string> CollectCommandArguments(int count, Func<int,string> getArg)
    {
        var args = new List<string>(Math.Max(0, count - 1));
        for (int i = 1; i < count; i++) args.Add(getArg(i));
        return args;
    }

    // WCS-100: !gift opens a 2-stage menu (teammate -> item); !gift <player> <item> is an optional shortcut.
    private void HandleGiftCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot) return;

        string raw = CleanChatQuery(info);
        bool splitOk = ShopGiftHelper.TrySplitShortcutArgs(raw, out string targetQuery, out string itemQuery);
        switch (PluginCommandLogic.ClassifyGift(_config.ShopGiftEnabled, raw, splitOk))
        {
            case GiftCommandAction.Disabled:
                _effects.PrintChat(player, PluginReplyLogic.GiftDisabled);
                return;
            case GiftCommandAction.OpenMenu:
                _menus.OpenGiftMenu(player);
                return;
            case GiftCommandAction.Usage:
                _effects.PrintChat(player, PluginReplyLogic.GiftUsage);
                return;
        }

        var teammates = Utilities.GetPlayers()
            .Where(t => t is { IsValid: true } && PluginEventLogic.IsGiftTeammateCandidate(
                true, t.IsBot, t.IsHLTV,
                t.Connected == PlayerConnectedState.Connected,
                t.Slot, player.Slot, t.Team, player.Team, t.PawnIsAlive))
            .ToList();

        var resolved = OnlineTargetResolver.ResolveByName(
            teammates.Select(t => t.PlayerName).ToList(), targetQuery);
        if (!resolved.Found)
        {
            _effects.PrintChat(player,
                OnlineTargetResolver.FormatError(targetQuery, resolved, OnlineTargetErrorStyle.GiftTeammate));
            return;
        }

        if (!ShopQuickBuyHelper.ResolveItem(_registry.Items, itemQuery, out var matchedItem, out var ambiguousItems))
        {
            _effects.PrintChat(player, ambiguousItems.Count > 1
                ? ShopInfoFormatter.FormatAmbiguous(itemQuery, ambiguousItems)
                : ShopInfoFormatter.FormatUnknown(itemQuery));
            return;
        }

        var recipient = teammates[resolved.Index];
        bool gifted = _shop.TryGiftItem(player, recipient, matchedItem!.Key, _config.ShopGiftEnabled, out string payerMsg, out string? recMsg);
        _effects.PrintChat(player, payerMsg);
        if (PluginEventDecisions.ShouldNotifyGiftRecipient(gifted, recMsg))
            _effects.PrintChat(recipient, recMsg!);
    }

    // WCS-69: !shop without argument opens the menu (unchanged); !shop <query> quick-buys.
    private void HandleShopCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null) return;
        string query = CleanChatQuery(info);
        if (PluginEventDecisions.ShopOpensMenu(query))
            _menus.OpenShopMenu(player);
        else
            _menus.QuickBuyItem(player, query);
    }

    private void CheckInspectUltimate()
    {
        if (!_config.AllowInspectUltimateBind || _unloaded) return;
        int max = Server.MaxPlayers;
        for (int slot = 0; slot < max; slot++)
        {
            var session = _progression.GetSessionBySlot(slot);
            if (session is not { IsLoaded: true, IsBot: false, InspectUltimate: true }) continue;
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p is not { IsValid: true } || !PluginEventDecisions.IsInspectUltimateEligible(
                    true, session.IsLoaded, session.IsBot, session.InspectUltimate,
                    true, p.PawnIsAlive, p.SteamID, session.SteamId))
                continue;

            // Consume the edge while menus are open so holding confirm cannot fire on close.
            bool down = (p.Buttons & PlayerButtons.Inspect) != 0;
            bool menuOpen = down && (_panorama.IsOpen(slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null);
            if (!session.PressedInspect(down, menuOpen)) continue;
            _engine.TryActivateUltimate(p, session);
        }
    }

    // Emits a planned command output (PluginReplyLogic) on the native surfaces.
    private void EmitReplyLines(CCSPlayerController? player, CommandInfo? info, IReadOnlyList<ReplyLine> lines)
    {
        foreach (var line in lines)
        {
            switch (line.Channel)
            {
                case ReplyChannel.Chat:
                    if (player != null) _effects.PrintChat(player, line.Text);
                    break;
                case ReplyChannel.Reply:
                    info?.ReplyToCommand(line.Text);
                    break;
                default:
                    if (player != null) player.PrintToConsole(line.Text);
                    else Server.PrintToConsole(line.Text);
                    break;
            }
        }
    }

    private void EmitNotice(CCSPlayerController? player, CommandInfo info, string message, NoticeLog consoleLog)
    {
        var (lines, log) = PluginReplyLogic.NoticePlan(message, player != null, consoleLog);
        if (log == NoticeLog.Info) Logger.LogInformation("[WCS2] {Msg}", message);
        else if (log == NoticeLog.Warning) Logger.LogWarning("[WCS2] {Msg}", message);
        EmitReplyLines(player, info, lines);
    }

    // Marshals an async command reply back to the caller (chat + their
    // console), or to the server console for console/RCON callers. Runs via
    // NextWorldUpdate so it also answers on a hibernating empty server.
    private void ScheduleCallerReply(int slot, ulong steamId, string message)
    {
        Server.NextWorldUpdate(() =>
        {
            if (_unloaded) return;
            if (slot >= 0)
            {
                var player = Utilities.GetPlayerFromSlot(slot);
                if (!SkillWorld.Live.IsSameHuman(player, steamId))
                    return;
                _effects.PrintChat(player!, message);
                player!.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
            }
            else
            {
                Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
            }
        });
    }

    private void RegisterCommands()
    {
        GuardedAddCommand("css_wcsclose", "Close the active WCS Panorama menu", (p, _) =>
        {
            if (p is { IsValid: true })
            {
                _panorama.Close(p);
                _menus.CloseConfigured(p);
            }
        });

        // Menus & Information
        void MainMenuCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null || !p.IsValid || p.IsBot) return;
            if (!_menus.UsesPanorama(p))
            {
                if (!_menus.OpenHome(p)) _menus.OpenMainMenu(p);
            }
            else if (!_panorama.OpenMain(p)) _menus.OpenMainMenu(p);
            DrawSkillHud();
        }
        GuardedAddCommand("css_wcs", "Open WCS main menu", MainMenuCmd);
        GuardedAddCommand("css_wcsinfo", "Open configured player information", (p, _) =>
        {
            if (p != null && !_menus.OpenConfigured(p, "player_info")) _menus.OpenPlayerInfoMenu(p);
        });
        GuardedAddCommand("css_wcsmenu", "Open WCS main menu", MainMenuCmd);
        void ChangeRaceCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null) return;
            string q = CleanChatQuery(info);
            _menus.OpenChangeRaceCategories(p, null, PluginEventDecisions.NullIfEmptyQuery(q));
        }
        GuardedAddCommand("css_changerace", "Change WCS race", ChangeRaceCmd);
        GuardedAddCommand("css_cr", "Change WCS race", ChangeRaceCmd);
        void SpendSkillsCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null || !p.IsValid || p.IsBot) return;
            if (PluginCommandLogic.IsSpendAll(info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null))
            {
                int spent = _progression.SpendAllSkillsEvenly(p, out string summary);
                _effects.PrintChat(p, PluginReplyLogic.FormatSpendAllReply(spent, summary));
                return;
            }
            if (!_menus.UsesPanorama(p) || !_panorama.Open(p)) _menus.OpenSpendSkillsMenu(p);
            DrawSkillHud();
        }
        GuardedAddCommand("css_spendskills", "Spend WCS skill points", SpendSkillsCmd);
        GuardedAddCommand("css_spend", "Spend WCS skill points", SpendSkillsCmd);
        GuardedAddCommand("css_prestige", "Prestige your maxed current race", (p, _) => { if (p != null) _menus.OpenPrestigeMenu(p); });
        GuardedAddCommand("css_showskills", "Show current race skills", (p, _) => { if (p != null) _menus.PrintMySkills(p); });
        GuardedAddCommand("css_resetskills", "Reset current race skills", (p, _) => { if (p != null) _progression.ResetSkills(p); });
        GuardedAddCommand("css_reset", "Reset current race skills", (p, _) => { if (p != null) _progression.ResetSkills(p); });
        GuardedAddCommand("css_shopmenu", "Open WCS shop menu (or quick-buy: !shop <item>)", HandleShopCommand);
        GuardedAddCommand("css_shop", "Open WCS shop menu (or quick-buy: !shop <item>)", HandleShopCommand);
        GuardedAddCommand("css_shopinfo", "Show WCS shop item info (or one item: !shopinfo <item>)", (p, info) => { if (p != null) _menus.PrintShopInfo(p, CleanChatQuery(info)); });
        GuardedAddCommand("css_rebuy", "Rebuy your last non-instant shop items", (p, _) => { if (p != null) _shop.TryRebuy(p, isAutoBuy: false); });
        GuardedAddCommand("css_gift", "Gift a shop item to an alive human teammate (!gift or !gift <player> <item>)", HandleGiftCommand);
        void RaceInfoCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null) return;
            string q = CleanChatQuery(info);
            _menus.OpenRaceInfoCategories(p, null, PluginEventDecisions.NullIfEmptyQuery(q));
        }
        GuardedAddCommand("css_raceinfo", "View race details", RaceInfoCmd);
        GuardedAddCommand("css_ri", "View race details", RaceInfoCmd);
        GuardedAddCommand("css_myraceinfo", "Show info for your current race", (p, _) =>
        {
            if (p == null) return;
            var s = _progression.GetTypedSession(p);
            var r = s != null ? _registry.GetRace(s.CurrentRaceKey) : null;
            if (r != null) _menus.PrintRaceInfo(p, r);
        });
        GuardedAddCommand("css_myinfo", "Show your skills and XP (optionally for another race: !myinfo <race>)", (p, info) =>
        {
            if (p == null) return;
            _menus.PrintMyInfo(p, CleanChatQuery(info));
        });
        GuardedAddCommand("css_showxp", "Show your XP and rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        GuardedAddCommand("css_playerinfo", "Inspect online players", (p, _) => { if (p != null) _menus.OpenPlayerInfoMenu(p); });
        GuardedAddCommand("css_wcstop", "Show WCS top 10 (optionally for a specific race: !wcstop <race>)", (p, info) =>
        {
            if (p == null) return;
            string query = CleanChatQuery(info);
            if (PluginEventDecisions.ShopOpensMenu(query))
                _menus.ShowTopPlayers(p);
            else
                _menus.ShowTopPlayersByRace(p, query);
        });
        GuardedAddCommand("css_weekly", "Weekly Challenge", (p, _) => { if (p != null) _menus.OpenWeekly(p); });
        GuardedAddCommand("css_challenge", "Weekly Challenge", (p, _) => { if (p != null) _menus.OpenWeekly(p); });
        GuardedAddCommand("css_wcssession", "Show your map session summary (kills/deaths, XP and level-ups this map)", (p, _) => { if (p != null) _menus.SessionView(p); });
        if (_menus.Catalog.Settings.SessionAlias)
            GuardedAddCommand("css_session", "Show your WCS map session", (p, _) => { if (p != null) _menus.SessionView(p); });
        // Deliberately no css_rank alias: !rank collides with stats plugins
        // (gameWE, HLstatsX). Players use !wcsrank (or !showxp) instead.
        GuardedAddCommand("css_wcsrank", "Show your WCS rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        GuardedAddCommand("css_wcshelp", "Show WCS help", (p, _) => { if (p != null) _menus.PrintHelp(p); });
        GuardedAddCommand("css_predict", "Predict round winner while dead/spectating: !predict t|ct", (p, info) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: null, rawArg: CleanChatQuery(info));
        });
        GuardedAddCommand("css_twin", "Predict Terrorists win this round (while dead/spectating)", (p, _) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: PredictionTracker.TeamTerrorist, rawArg: null);
        });
        GuardedAddCommand("css_ctwin", "Predict Counter-Terrorists win this round (while dead/spectating)", (p, _) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: PredictionTracker.TeamCounterTerrorist, rawArg: null);
        });
        GuardedAddCommand("css_quest", "Show your Daily Quest progress and reward", (p, _) => { if (p != null) _progression.ShowDailyQuestStatus(p); });
        GuardedAddCommand("css_wcsbank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        GuardedAddCommand("css_levelbank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        GuardedAddCommand("css_bank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        GuardedAddCommand("css_settings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        GuardedAddCommand("css_wcssettings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        GuardedAddCommand("css_wcsadmin", "Open WCS Admin menu", (p, _) =>
        {
            if (p == null) return;
            if (!_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.AdminMenuDenied);
                return;
            }
            _menus.OpenAdminMenu(p);
        });

        // Active Ultimate & Ability Binds (console & chat!)
        void TriggerUlt(CCSPlayerController? p, CommandInfo _)
        {
            if (p == null || !p.IsValid) return;
            var s = _progression.GetTypedSession(p);
            if (PluginEventDecisions.ShouldTriggerBind(p.IsValid, s != null))
                _engine.TryActivateUltimate(p, s!);
        }
        void TriggerAbil(CCSPlayerController? p, CommandInfo _)
        {
            if (p == null || !p.IsValid) return;
            var s = _progression.GetTypedSession(p);
            if (PluginEventDecisions.ShouldTriggerBind(p.IsValid, s != null))
                _engine.TryActivateAbility(p, s!);
        }

        GuardedAddCommand("ultimate", "Activate WCS Ultimate", TriggerUlt);
        GuardedAddCommand("css_ultimate", "Activate WCS Ultimate", TriggerUlt);
        GuardedAddCommand("ability", "Activate WCS Ability", TriggerAbil);
        GuardedAddCommand("css_ability", "Activate WCS Ability", TriggerAbil);

        GuardedAddCommand("wcs_workshop", "Check or fix Workshop downloads, or reload the current map", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                info.ReplyToCommand(PluginReplyLogic.WorkshopAdminDenied);
                return;
            }
            var workshopAction = PluginCommandLogic.ParseWorkshop(
                info.ArgCount,
                info.ArgCount > 1 ? info.GetArg(1) : null,
                info.ArgCount > 2 ? info.GetArg(2) : null);
            if (workshopAction is WorkshopCommandAction.Status or WorkshopCommandAction.Fix)
            {
                info.ReplyToCommand(PluginReplyLogic.FormatWorkshopCheck(
                    WorkshopDownloads.Key,
                    WorkshopDownloads.Check(ModuleDirectory, workshopAction == WorkshopCommandAction.Fix)));
                return;
            }
            if (workshopAction == WorkshopCommandAction.Reload)
            {
                info.ReplyToCommand(PluginReplyLogic.FormatWorkshopReload(WorkshopDownloads.Reload(Server.MapName)));
                return;
            }
            info.ReplyToCommand(PluginReplyLogic.FormatWorkshopUsage(Server.MapName));
        });

        // Admin reload command (server console or WCS admin); 'validate' performs a side-effect-free dry-run
        GuardedAddCommand("wcs_reload", "Reload WCS configs, gamedata, races, and items (use 'validate' for dry-run)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p)) return;
            switch (PluginCommandLogic.ParseReload(
                        info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null))
            {
                case ReloadCommandAction.Validate:
                    ValidateWcsConfig(p);
                    return;
                case ReloadCommandAction.Usage:
                    if (p != null) _effects.PrintChat(p, PluginReplyLogic.ReloadUsage);
                    else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(PluginReplyLogic.ReloadUsage));
                    return;
                default:
                    ReloadWcs(p);
                    return;
            }
        });

        // Console/RCON (or WCS admin) XP and level-bank grants for events/support (WCS-50);
        // same guard as wcs_reload, same grant semantics as the !wcsadmin menu
        GuardedAddCommand("wcs_give_xp", "Give XP to an online player: wcs_give_xp <name|steamid64> <amount> (WCS admin/console/RCON)", (p, info) =>
            HandleAdminGrantCommand(p, info, "wcs_give_xp", AdminGrantCommand.MaxXpAmount, isBank: false));
        GuardedAddCommand("wcs_give_money", "Give cash: wcs_give_money <name|steamid64> <amount> (WCS admin/console/RCON)", (p, info) =>
            HandleAdminGrantCommand(p, info, "wcs_give_money", int.MaxValue, isBank: false));
        GuardedAddCommand("wcs_give_bank", "Give level-bank levels to an online player: wcs_give_bank <name|steamid64> <levels> (WCS admin/console/RCON)", (p, info) =>
            HandleAdminGrantCommand(p, info, "wcs_give_bank", AdminGrantCommand.MaxBankAmount, isBank: true));
        GuardedAddCommand("wcs_set_race", "Force-change an online player's active race: wcs_set_race <name|steamid64> <race_key> (WCS admin/console/RCON)", HandleAdminSetRaceCommand);
        GuardedAddCommand("wcs_reset_skills", "Immediately reset an online player's skills (admin override, ignores resetskills_next_round): wcs_reset_skills <name|steamid64> (WCS admin/console/RCON)", HandleAdminResetSkillsCommand);
        GuardedAddCommand("wcs_set_level", "Set an online player's active-race level exactly (clamped to the race cap, XP reset to 0): wcs_set_level <name|steamid64> <level> (WCS admin/console/RCON)", HandleAdminSetLevelCommand);
        GuardedAddCommand("wcs_give_prestige", "Grant or revoke prestige for an online player's active race", (caller, info) => HandleAdminSetValue(caller, info, prestige: true));
        GuardedAddCommand("wcs_set_bank", "Set an online player's level-bank balance exactly (0-10000): wcs_set_bank <name|steamid64> <levels> (WCS admin/console/RCON)", (caller, info) => HandleAdminSetValue(caller, info, prestige: false));

        // Root-Admin / console command to trigger an immediate async GitHub update check
        GuardedAddCommand("wcs_update_check", "Check GitHub for WCS2 updates (console/root-admin only)", (p, _) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("check for updates"));
                return;
            }
            if (p != null)
                _effects.PrintChat(p, PluginReplyLogic.UpdateCheckStarting);
            else
            {
                Logger.LogInformation("{Msg}", PluginReplyLogic.UpdateCheckConsoleLine);
                Server.PrintToConsole(PluginReplyLogic.UpdateCheckConsoleLine);
            }

            _updater.TriggerManualCheck(p);
        });

        // Root-Admin / console / RCON command to check (if needed) and install the latest WCS2 GitHub release
        void UpdateInstallCmd(CCSPlayerController? p, CommandInfo info)
        {
            bool argsValid = PluginCommandLogic.IsValidUpdateInstallArgs(
                info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null);
            switch (PluginReplyLogic.DecideUpdateInstall(
                        p == null || _updater.IsRootAdmin(p), _updater.IsUpdating, argsValid))
            {
                case PluginReplyLogic.UpdateInstallDecision.Denied:
                    EmitNotice(p, info, PluginReplyLogic.RootAdminDenied("install updates"), NoticeLog.None);
                    return;
                case PluginReplyLogic.UpdateInstallDecision.Busy:
                    EmitNotice(p, info, PluginReplyLogic.UpdateBusy, NoticeLog.Warning);
                    return;
                case PluginReplyLogic.UpdateInstallDecision.Usage:
                    info.ReplyToCommand(PluginReplyLogic.UpdateUsage);
                    return;
            }
            EmitNotice(p, info, PluginReplyLogic.UpdateStarting, NoticeLog.Info);
            _updater.TriggerInstallUpdate(p);
        }
        GuardedAddCommand("wcs_update", "Check GitHub and install the latest WCS2 release (console/root-admin only)", UpdateInstallCmd);
        GuardedAddCommand("wcs_update_install", "Check GitHub and install the latest WCS2 release (console/root-admin only)", UpdateInstallCmd);

        // Root-Admin / console / RCON command to list or sync default configs from defaults/configs/
        GuardedAddCommand("wcs_sync_defaults", "List/install default configs or patch missing wcs.json keys (console/root-admin only)", HandleSyncDefaultsCommand);

        // Root-Admin / console / RCON commands for WCS2 server statistics telemetry
        GuardedAddCommand("wcs_telemetry_status", "Show WCS2 telemetry status (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                EmitNotice(p, info, PluginReplyLogic.RootAdminDenied("view telemetry status"), NoticeLog.None);
                return;
            }
            EmitNotice(p, info, _telemetry.GetStatusSummary(), NoticeLog.Info);
        });

        GuardedAddCommand("wcs_telemetry_report", "Trigger an immediate WCS2 telemetry report (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                EmitNotice(p, info, PluginReplyLogic.RootAdminDenied("trigger telemetry reports"), NoticeLog.None);
                return;
            }
            bool started = _telemetry.TryTriggerManualReport(out string message);
            EmitNotice(p, info, message, PluginReplyLogic.TelemetryReportLog(started));
        });

        // Diagnostic command (server console or Root Admin) to safely verify aligned Source2TraceEngine live
        GuardedAddCommand("wcs_tracetest", "Run Source2TraceEngine line+hull self-test (console/root-admin only)", (p, _) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_tracetest"));
                return;
            }
            var (origin, pawn) = TraceCandidates().FirstOrDefault();
            string msg = PluginReplyLogic.FormatTraceTestMessage(
                pawn != null, origin.X, origin.Y, origin.Z,
                pawn == null ? null : _tracer.RunDiagnosticSelfTest(origin, pawn));
            Logger.LogInformation("{Msg}", msg);
            if (p != null) _effects.PrintChat(p, msg);
            else Server.PrintToConsole(msg);
        });

        // Race balance statistics (server console or Root Admin); local SQLite data only
        GuardedAddCommand("wcs_race_stats", "Show, export (csv), or reset per-race picks/kills/deaths/K-D (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_race_stats"));
                return;
            }

            string rawArg = info.ArgCount > 1 ? info.GetArg(1) : string.Empty;
            bool modeParsed = RaceStatsService.TryParseMode(rawArg, out string mode, out string parseError);
            if (PluginReplyLogic.IsRaceStatsUsage(info.ArgCount, modeParsed))
            {
                string usage = PluginReplyLogic.FormatRaceStatsUsage(parseError);
                if (p != null) _effects.PrintChat(p, usage);
                else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(usage));
                return;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;

            if (mode == "reset")
            {
                AuditAdminAction(p, "race_stats_reset", 0UL, PluginReplyLogic.AuditRaceStatsReset);
                bool queued = _raceStats.Reset();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (queued)
                            await _repo.FlushAsync();
                        string msg = PluginCommandLogic.FormatRaceStatsResetMessage(queued);
                        Logger.LogInformation("[WCS2] {Msg}", msg);
                        ScheduleCallerReply(slot, steamId, msg);
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "[WCS2] wcs_race_stats reset failed.");
                    }
                });
                return;
            }

            _raceStats.Flush();

            // Query off the game thread, then marshal output back via Server.NextWorldUpdate
            // (runs even when the empty server is hibernating, unlike NextFrame, so console/RCON
            // output is not deferred until the first player connects)
            _ = Task.Run(async () =>
            {
                try
                {
                    await _repo.FlushAsync();
                    var rows = await _repo.GetRaceStatsAsync();
                    var lines = mode == "csv"
                        ? RaceStatsService.FormatCsv(rows)
                        : RaceStatsService.FormatTable(rows);
                    Server.NextWorldUpdate(() =>
                    {
                        if (_unloaded) return;
                        CCSPlayerController? player = null;
                        if (slot >= 0)
                        {
                            player = Utilities.GetPlayerFromSlot(slot);
                            if (!SkillWorld.Live.IsSameHuman(player, steamId))
                                return;
                        }
                        EmitReplyLines(player, null, PluginReplyLogic.RaceStatsOutput(
                            mode == "csv", player != null, rows.Count, lines));
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_race_stats query failed.");
                }
            });
        });

        // Online SQLite backup with rotation (console/root-admin only, like wcs_race_stats)
        GuardedAddCommand("wcs_db_backup", "Create a timestamped online backup of the WCS2 database (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_db_backup"));
                return;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;
            int keep = _config.DatabaseBackupKeep;
            AuditAdminAction(p, "db_backup", 0UL, PluginReplyLogic.AuditDbBackup(keep));

            void Reply(string message) => ScheduleCallerReply(slot, steamId, message);

            // VACUUM INTO off the game thread; reply marshalled back via
            // Server.NextWorldUpdate so console/RCON also answers on a
            // hibernating empty server (same pattern as wcs_race_stats).
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await _repo.CreateBackupAsync(keep);
                    PrivateFilePermissions.TryRestrict(result.Path);
                    Reply(PluginCommandLogic.FormatDbBackupSuccess(result.Path, result.SizeBytes, result.PrunedCount, keep));
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_db_backup failed.");
                    Reply(PluginCommandLogic.FormatDbBackupFailure(ex.Message));
                }
            });
        });

        // Stage a database restore from a backup snapshot (console/root-admin only).
        // Conservative by design: the live file is never swapped under the running
        // writer; the validated snapshot is staged and applied on next plugin load,
        // quarantining the then-current database instead of deleting it.
        AddCommand("wcs_db_restore", "Stage a database restore from a wcs_db_backup snapshot (newest, or named file); applies on next plugin load/restart (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_db_restore"));
                return;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;
            string? backupFileName = info.ArgCount > 1 ? info.GetArg(1) : null;
            AuditAdminAction(p, "db_restore", 0UL, PluginReplyLogic.AuditDbRestore(backupFileName));

            void Reply(string message) => ScheduleCallerReply(slot, steamId, message);

            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await _repo.RestoreBackupAsync(backupFileName);
                    Reply(PluginCommandLogic.FormatDbRestoreStaged(result.SourcePath));
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_db_restore failed.");
                    Reply(PluginCommandLogic.FormatDbRestoreFailure(ex.Message));
                }
            });
        });

        // Runtime XP multiplier event command (console/root-admin only); survives map changes & wcs_reload, resets on restart
        GuardedAddCommand("wcs_xp_multiplier", "Get, set, or reset the runtime XP multiplier event: wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_xp_multiplier"));
                return;
            }

            var args = CollectArgs(info);

            if (!XpMultiplierState.TryParseArgs(args, out var cmd, out string error))
            {
                if (p != null) _effects.PrintChat(p, error);
                else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(error));
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            var plan = cmd.Action switch
            {
                XpMultiplierAction.Reset => PluginReplyLogic.XpResetPlan(
                    _progression.XpMultiplier.Reset(), p == null, _config.ChatPrefix),
                XpMultiplierAction.Set => SetXpMultiplierPlan(),
                _ => PluginReplyLogic.XpStatusPlan(_progression.XpMultiplier.FormatStatus(now)),
            };
            if (plan.LogInfo) Logger.LogInformation("[WCS2] {Msg}", plan.Message);
            if (plan.Audit) AuditAdminAction(p, "xp_multiplier", 0UL, plan.AuditDetails!);
            if (plan.Broadcast) Server.PrintToChatAll(plan.BroadcastMessage!);
            if (plan.ReplyToCaller)
            {
                if (p != null) _effects.PrintChat(p, plan.Message);
                else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(plan.Message));
            }

            PluginReplyLogic.XpOutcomePlan SetXpMultiplierPlan()
            {
                _progression.XpMultiplier.Set(cmd.Multiplier, cmd.DurationMinutes, now);
                return PluginReplyLogic.XpSetPlan(
                    cmd.Multiplier, cmd.DurationMinutes, p == null, _config.ChatPrefix);
            }
        });

        // Admin audit log viewer (server console or Root Admin); local SQLite data only
        GuardedAddCommand("wcs_admin_log", "Show recent admin audit log entries: wcs_admin_log [action] [count] (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_admin_log"));
                return;
            }

            var (actionFilter, limit) = SqliteWcsRepository.ParseAdminLogArgs(
                info.ArgCount > 1 ? info.GetArg(1) : null,
                info.ArgCount > 2 ? info.GetArg(2) : null);
            string emptyMessage = PluginReplyLogic.AdminLogEmptyMessage(actionFilter != null);
            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;

            _ = Task.Run(async () =>
            {
                try
                {
                    await _repo.FlushAsync();
                    var rows = await _repo.GetRecentAdminLogsAsync(limit, actionFilter);
                    var lines = SqliteWcsRepository.FormatAdminLogLines(rows);
                    Server.NextWorldUpdate(() =>
                    {
                        if (_unloaded) return;
                        CCSPlayerController? player = null;
                        if (slot >= 0)
                        {
                            player = Utilities.GetPlayerFromSlot(slot);
                            if (!SkillWorld.Live.IsSameHuman(player, steamId))
                                return;
                        }
                        EmitReplyLines(player, null, PluginReplyLogic.AdminLogOutput(
                            player != null, emptyMessage, lines));
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_admin_log query failed.");
                }
            });
        });

        // Player inspection for support cases (WCS-34): online by name/SteamID64 from the live
        // session, offline by SteamID64 from SQLite. WCS admins and server console/RCON only.
        GuardedAddCommand("wcs_playerinfo", "Show player progression: wcs_playerinfo <name|steamid64> (WCS admin/console only)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDeniedWithRoot("wcs_playerinfo"));
                return;
            }

            void Reply(string message) => EmitNotice(p, info, message, NoticeLog.None);

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply(PluginReplyLogic.PlayerInfoUsage);
                return;
            }

            var online = Utilities.GetPlayers()
                .Where(pl => pl != null && pl.IsValid && pl.Connected == PlayerConnectedState.Connected)
                .ToList();

            void ReplyOnline(CCSPlayerController target)
            {
                var session = _progression.GetTypedSession(target);
                if (session == null)
                {
                    Reply(PluginReplyLogic.FormatNoSession(target.PlayerName, target.SteamID));
                    return;
                }
                string raceName = _registry.GetRace(session.CurrentRaceKey)?.Name ?? session.CurrentRaceKey;
                foreach (string line in PlayerInfo.FormatPlayerInfo(
                    target.SteamID, target!.PlayerName ?? "?", online: true, raceName,
                    session.RaceLevel, session.RaceXp, session.UnusedPoints,
                    session.TotalLevel, session.CurrentRacePrestige, session.TotalPrestige, session.BankLevel))
                    Reply(line);
            }

            var resolved = OnlineTargetResolver.Resolve(
                online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
            if (resolved.Found)
            {
                ReplyOnline(online[resolved.Index]);
                return;
            }
            if (resolved.Outcome == OnlineTargetOutcome.SteamIdNotOnline)
            {
                ulong steamId = resolved.SteamId;

                int slot = p?.Slot ?? -1;
                ulong callerSteamId = p?.SteamID ?? 0UL;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await _repo.FlushAsync();
                        var data = await _repo.LoadPlayerAsync(steamId);
                        Server.NextWorldUpdate(() =>
                        {
                            if (_unloaded) return;
                            void ReplyAsync(string message)
                            {
                                if (slot >= 0)
                                {
                                    var caller = Utilities.GetPlayerFromSlot(slot);
                                    if (!SkillWorld.Live.IsSameHuman(caller, callerSteamId))
                                        return;
                                    _effects.PrintChat(caller!, message);
                                    caller!.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
                                }
                                else
                                {
                                    Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
                                }
                            }

                            if (data.Player == null)
                            {
                                ReplyAsync(PluginReplyLogic.FormatNoPlayerRecordPlain(steamId));
                                return;
                            }
                            var rec = data.Player;
                            var raceRec = data.Races.FirstOrDefault(r =>
                                r.RaceKey.Equals(rec.CurrentRace, StringComparison.OrdinalIgnoreCase));
                            string raceName = _registry.GetRace(rec.CurrentRace)?.Name ?? rec.CurrentRace;
                            var (currentPrestige, totalPrestige) = PluginReplyLogic.OfflinePrestige(
                                rec.CurrentRace,
                                data.Races.Select(r => (r.RaceKey, r.Prestige, r.PrestigeGranted)).ToList());
                            foreach (string line in PlayerInfo.FormatPlayerInfo(
                                steamId, rec.Name, online: false, raceName,
                                raceRec?.Level ?? 0, raceRec?.Xp ?? 0, raceRec?.Unused ?? 0,
                                rec.TotalLevel, currentPrestige, totalPrestige, rec.BankLevel))
                                ReplyAsync(line);
                        });
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "[WCS2] wcs_playerinfo offline lookup failed for {SteamId}.", steamId);
                    }
                });
                return;
            }

            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.PlayerInfo));
        });

        // Version query command (server console, RCON, or player console)
        GuardedAddCommand("wcs2_version", "Print the currently running WCS2 version", (p, info) =>
        {
            string msg = PluginReplyLogic.FormatVersionConsole(ModuleVersion);
            if (p != null)
            {
                _effects.PrintChat(p, PluginReplyLogic.FormatVersionChat(ModuleVersion));
                info.ReplyToCommand(msg);
            }
            else
            {
                Logger.LogInformation("{Msg}", msg);
                Server.PrintToConsole(msg);
            }
        });

        // List all loaded and disabled races with keys, categories, required levels, and skill counts (WCS admin/console/RCON, WCS-74)
        GuardedAddCommand("wcs_list_races", "List loaded and disabled WCS2 races with keys and requirements (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDenied("wcs_list_races"));
                return;
            }

            var lines = RaceListFormatter.FormatLines(_registry.Races, _registry.DisabledRaces);
            EmitReplyLines(p, info, lines
                .Select(line => p != null ? ReplyLine.Reply(line) : ReplyLine.Console(line))
                .Concat(p != null
                    ? [ReplyLine.Chat(PluginReplyLogic.FormatListedRaces(
                        _registry.Races.Count, _registry.DisabledRaces.Count))]
                    : Array.Empty<ReplyLine>())
                .ToList());
        });

        // List all loaded shop items with keys, costs, required levels, durations, limits, and categories (WCS admin/console/RCON, WCS-80)
        GuardedAddCommand("wcs_list_items", "List loaded WCS2 shop items with keys, costs, durations and limits (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDenied("wcs_list_items"));
                return;
            }

            var lines = ItemListFormatter.FormatLines(_registry.Items, _registry.SkippedItemCount);
            EmitReplyLines(p, info, lines
                .Select(line => p != null ? ReplyLine.Reply(line) : ReplyLine.Console(line))
                .Concat(p != null
                    ? [ReplyLine.Chat(PluginReplyLogic.FormatListedItems(_registry.Items.Count))]
                    : Array.Empty<ReplyLine>())
                .ToList());
        });

        // Global/per-race leaderboard for console/RCON and WCS admins (WCS-87):
        // wcs_top [limit] | wcs_top <race> [limit]; no SteamID64 in the output.
        GuardedAddCommand("wcs_top", "Show WCS leaderboard: wcs_top [limit|race] [limit] (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDenied("wcs_top"));
                return;
            }

            var args = CollectArgs(info);
            var (raceQuery, limit) = TopConsoleFormatter.ParseArgs(args);

            string? raceKey = null;
            string? raceName = null;
            if (raceQuery != null)
            {
                if (!RaceLeaderboardHelper.ResolveRace(_registry.Races, raceQuery, out var race, out var ambiguous))
                {
                    string message = PluginCommandLogic.FormatTopRaceError(
                        raceQuery, ambiguous.Select(r => r.Name).ToList());
                    if (p != null) info.ReplyToCommand(message);
                    else Server.PrintToConsole(message);
                    return;
                }
                raceKey = race!.Key;
                raceName = race.Name;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;
            _ = Task.Run(async () =>
            {
                try
                {
                    await _repo.FlushAsync();
                    IReadOnlyList<string> lines = raceKey == null
                        ? TopConsoleFormatter.FormatGlobalLines(
                            await _repo.GetTopPlayersAsync(limit),
                            key => _registry.GetRace(key)?.Name)
                        : TopConsoleFormatter.FormatRaceLines(
                            await _repo.GetTopPlayersByRaceAsync(raceKey, limit),
                            raceName!);
                    Server.NextWorldUpdate(() =>
                    {
                        if (_unloaded) return;
                        CCSPlayerController? player = null;
                        if (slot >= 0)
                        {
                            player = Utilities.GetPlayerFromSlot(slot);
                            if (!SkillWorld.Live.IsSameHuman(player, steamId))
                                return;
                        }
                        EmitReplyLines(player, null,
                            PluginReplyLogic.TopOutput(player != null, lines));
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_top query failed.");
                }
            });
        });

        // Compact diagnostic summary for support reports (console/root-admin only, like wcs_race_stats)
        GuardedAddCommand("wcs_status", "Show compact WCS2 diagnostic status (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_status"));
                return;
            }

            var (loadedSessions, totalSessions) = _progression.GetSessionCounts();
            string defaultRaceKey = _config.DefaultRace ?? string.Empty;
            bool defaultRacePresent = !string.IsNullOrWhiteSpace(defaultRaceKey)
                && _registry.GetRace(defaultRaceKey) != null;

            var snapshot = new WcsStatusSnapshot(
                Version: ModuleVersion,
                RaceCount: _registry.Races.Count,
                CategoryCount: _registry.Categories.Count,
                ItemCount: _registry.Items.Count,
                DefaultRaceKey: defaultRaceKey,
                DefaultRacePresent: defaultRacePresent,
                DatabaseFileName: WcsStatusFormatter.SafeDatabaseFileName(_repo.DatabasePath),
                DatabaseSizeBytes: WcsStatusFormatter.TryStatFileSize(_repo.DatabasePath),
                NativeTraceEnabled: _config.UseNativeTrace,
                NativeTraceAvailable: _tracer.IsAvailable,
                LoadedSessions: loadedSessions,
                TotalSessions: totalSessions);

            var lines = WcsStatusFormatter.FormatLines(snapshot);
            if (p != null)
            {
                foreach (string line in lines)
                    info.ReplyToCommand(line);
                _effects.PrintChat(p, PluginReplyLogic.FormatStatusChatSummary(
                    ModuleVersion, _registry.Races.Count, _registry.Items.Count,
                    WcsStatusFormatter.FormatTracerState(_config.UseNativeTrace, _tracer.IsAvailable),
                    loadedSessions, totalSessions));
            }
            else
            {
                foreach (string line in lines)
                {
                    Logger.LogInformation("{Line}", line);
                    Server.PrintToConsole(line);
                }
            }
        });

        // Delete a player's stored SQLite data with mandatory 2-step confirmation (console/root-admin only, WCS-58)
        GuardedAddCommand("wcs_forget_player", "Delete a player's stored WCS2 data: wcs_forget_player <steamid64> [confirm] (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_forget_player"));
                return;
            }

            var args = CollectArgs(info);

            if (!ForgetPlayerCommand.TryParse(args, out ulong targetSteamId, out bool confirmed, out string parseError))
            {
                if (p != null) _effects.PrintChat(p, parseError);
                else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(parseError));
                return;
            }

            int callerSlot = p?.Slot ?? -1;
            ulong callerSteamId = p?.SteamID ?? 0UL;
            string callerName = p != null ? (p.PlayerName ?? string.Empty) : "CONSOLE";

            void ReplyAsync(string msg)
            {
                if (callerSlot < 0)
                {
                    Logger.LogInformation("{Msg}", msg);
                    Server.PrintToConsole(msg);
                    return;
                }
                Server.NextFrame(() =>
                {
                    if (_unloaded) return;
                    var caller = Utilities.GetPlayerFromSlot(callerSlot);
                    if (SkillWorld.Live.IsSameHuman(caller, callerSteamId))
                        _effects.PrintChat(caller!, msg);
                });
            }

            var onlineTarget = Utilities.GetPlayers()
                .FirstOrDefault(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected && pl.SteamID == targetSteamId);
            bool isOnline = onlineTarget != null;

            if (!confirmed)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var counts = await _repo.CountPlayerDataAsync(targetSteamId);
                        ReplyAsync(PluginCommandLogic.FormatForgetPreview(
                            targetSteamId, isOnline, counts.Players, counts.Races, counts.Skills, counts.Total));
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "[WCS2] wcs_forget_player preview failed for {SteamId}.", targetSteamId);
                        ReplyAsync(PluginReplyLogic.FormatForgetPreviewFailed(targetSteamId, ex.Message));
                    }
                });
                return;
            }

            // Unload live session synchronously on the game thread BEFORE enqueueing DB deletion
            // so no new dirty saves can be queued after the delete.
            bool unloadedOnline = onlineTarget != null && _progression.UnloadForgottenOnlineSession(onlineTarget);

            _ = Task.Run(async () =>
            {
                try
                {
                    var deleted = await _repo.ForgetPlayerAsync(targetSteamId);
                    string details = PluginReplyLogic.FormatForgetAuditDetails(
                        unloadedOnline, deleted.Players, deleted.Races, deleted.Skills);
                    _repo.EnqueueAdminLog(PluginCommandLogic.BuildAuditRecord(
                        callerSlot < 0 ? null : callerSteamId, callerName,
                        "forget_player", targetSteamId, details,
                        DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                    ReplyAsync(PluginCommandLogic.FormatForgetDeleted(
                        targetSteamId, deleted.Players, deleted.Races, deleted.Skills, unloadedOnline));
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_forget_player failed for {SteamId}.", targetSteamId);
                    ReplyAsync(PluginReplyLogic.FormatForgetDeleteFailed(targetSteamId, ex.Message));
                }
            });
        });

        // Read-only JSON export of one player's stored data (console/root-admin only, WCS-70):
        // support/migration counterpart to wcs_forget_player, e.g. as a backup before deletion.
        GuardedAddCommand("wcs_export_player", "Export a player's stored WCS2 data as JSON: wcs_export_player <steamid64> (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run wcs_export_player"));
                return;
            }

            string query = info.ArgCount > 1 ? info.ArgString.Trim() : string.Empty;
            if (!PlayerInfo.TryParseSteamId64(query, out ulong targetSteamId))
            {
                if (p != null) _effects.PrintChat(p, PluginReplyLogic.ExportPlayerUsage);
                else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(PluginReplyLogic.ExportPlayerUsage));
                return;
            }

            int callerSlot = p?.Slot ?? -1;
            ulong callerSteamId = p?.SteamID ?? 0UL;

            _ = Task.Run(async () =>
            {
                try
                {
                    await _repo.FlushAsync();
                    var data = await _repo.LoadPlayerAsync(targetSteamId);
                    Server.NextWorldUpdate(() =>
                    {
                        if (_unloaded) return;

                        CCSPlayerController? caller = null;
                        if (callerSlot >= 0)
                        {
                            caller = Utilities.GetPlayerFromSlot(callerSlot);
                            if (!SkillWorld.Live.IsSameHuman(caller, callerSteamId))
                                return;
                        }

                        if (data.Player == null)
                        {
                            string notFound = PluginReplyLogic.FormatNoPlayerRecord(targetSteamId);
                            EmitReplyLines(caller, null, caller != null
                                ? [ReplyLine.Console(notFound), ReplyLine.Chat(notFound)]
                                : [ReplyLine.Console(notFound)]);
                            return;
                        }

                        string json = PlayerExport.Serialize(data, DateTimeOffset.UtcNow);
                        EmitReplyLines(caller, null, PluginReplyLogic
                            .ExportLines("wcs_export_player", targetSteamId.ToString(), json)
                            .Select(ReplyLine.Console)
                            .Concat(caller != null
                                ? [ReplyLine.Chat(PluginReplyLogic.FormatExportWritten(targetSteamId))]
                                : Array.Empty<ReplyLine>())
                            .ToList());
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_export_player failed for {SteamId}.", targetSteamId);
                }
            });
        });

        // Loaded race definition as JSON for support/custom-race troubleshooting (WCS-102).
        // Race definitions carry no secrets, so WCS admin (not only root) is enough.
        GuardedAddCommand("wcs_export_race", "Export a loaded race definition as JSON: wcs_export_race <race_key> (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDeniedWithRoot("wcs_export_race"));
                return;
            }

            void Reply(string message) => EmitNotice(p, info, message, NoticeLog.None);

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply(PluginReplyLogic.ExportRaceUsage);
                return;
            }

            var race = _registry.GetRace(query)
                ?? _registry.DisabledRaces.FirstOrDefault(r =>
                    string.Equals(r.Key, query, StringComparison.OrdinalIgnoreCase));
            if (race == null)
            {
                Reply(PluginReplyLogic.FormatUnknownRaceQuery(query));
                return;
            }

            string json = RaceExport.SerializeRace(race, DateTimeOffset.UtcNow);
            if (RaceExport.ExceedsOutputCap(json))
            {
                // Never truncate silently: a cut document would be invalid JSON (WCS-102).
                Reply(PluginReplyLogic.FormatRaceExportCap(race.Key, json.Length, RaceExport.MaxOutputChars));
                return;
            }

            EmitReplyLines(p, info, PluginReplyLogic
                .ExportLines("wcs_export_race", race.Key, json)
                .Select(ReplyLine.Console)
                .Concat(p != null
                    ? [ReplyLine.Chat(PluginReplyLogic.FormatRaceExportWritten(race.Key))]
                    : Array.Empty<ReplyLine>())
                .ToList());
        });

        // Live session dump (race + invested skills + active shop items) for
        // troubleshooting a skill/item combination on an online player (WCS-102).
        GuardedAddCommand("wcs_dump_player", "Dump an online player's live race/skills/items as JSON: wcs_dump_player <name|steamid64> (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, PluginReplyLogic.WcsAdminDeniedWithRoot("wcs_dump_player"));
                return;
            }

            void Reply(string message) => EmitNotice(p, info, message, NoticeLog.None);

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply(PluginReplyLogic.DumpPlayerUsage);
                return;
            }

            var online = Utilities.GetPlayers()
                .Where(pl => pl != null && pl.IsValid && pl.Connected == PlayerConnectedState.Connected)
                .ToList();

            var resolved = OnlineTargetResolver.Resolve(
                online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
            if (!resolved.Found)
            {
                Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.DumpPlayer));
                return;
            }
            var target = online[resolved.Index];

            var session = _progression.GetTypedSession(target);
            if (session == null)
            {
                Reply(PluginReplyLogic.FormatNoSession(target.PlayerName, target.SteamID));
                return;
            }

            string json = RaceExport.SerializePlayerDump(
                session, _registry.GetRace(session.CurrentRaceKey), _registry.GetItem, DateTimeOffset.UtcNow);
            if (RaceExport.ExceedsOutputCap(json))
            {
                Reply(PluginReplyLogic.FormatDumpCap(target.PlayerName, json.Length, RaceExport.MaxOutputChars));
                return;
            }

            EmitReplyLines(p, info, PluginReplyLogic
                .ExportLines("wcs_dump_player", target.SteamID.ToString(), json)
                .Select(ReplyLine.Console)
                .Concat(p != null
                    ? [ReplyLine.Chat(PluginReplyLogic.FormatDumpWritten(target.PlayerName))]
                    : Array.Empty<ReplyLine>())
                .ToList());
        });
    }

    private static readonly string[] RequiredServerTags = ["wcs", "wcs2"];

    // Handles 'wcs_sync_defaults [list|patch|all|<name>]' for root admins and server console/RCON
    private void HandleSyncDefaultsCommand(CCSPlayerController? p, CommandInfo info)
    {
        void Reply(string message, bool isWarning = false)
            => EmitNotice(p, info, message, isWarning ? NoticeLog.Warning : NoticeLog.Info);

        void ApplyOutcome(PluginReplyLogic.SyncOutcome outcome)
        {
            if (outcome.ReloadFirst) ReloadWcs(p);
            Reply(outcome.Message, outcome.IsWarning);
        }

        if (p != null && !_updater.IsRootAdmin(p))
        {
            Reply(PluginReplyLogic.RootAdminDenied("sync default configs"), isWarning: true);
            return;
        }

        string arg = CleanChatQuery(info);

        var action = DefaultConfigSync.Classify(arg);
        if (action == SyncDefaultsAction.List)
        {
            var diffs = _registry.GetDefaultConfigDiffs(ModuleDirectory);
            foreach (string reply in PluginReplyLogic.SyncListReplies(
                         diffs.Count,
                         DefaultConfigSync.FormatPendingHeader(diffs.Count),
                         diffs.Select(DefaultConfigSync.FormatPendingLine).ToList(),
                         DefaultConfigSync.PendingListFooter))
                Reply(reply);
            return;
        }

        if (action == SyncDefaultsAction.Patch)
        {
            // WCS-90: only wcs.json is patched (missing top-level keys from the
            // bundled default); races/items keep the install/sync behavior.
            bool patchOk = _registry.PatchWcsJsonWithMissingDefaults(
                ModuleDirectory, $"WCS2 v{ModuleVersion}", out var addedKeys, out string? patchError);
            ApplyOutcome(PluginReplyLogic.SyncPatchOutcome(
                patchOk,
                DefaultConfigSync.FormatPatchFailed(patchError),
                addedKeys.Count,
                DefaultConfigSync.FormatPatchSuccess(addedKeys)));
            return;
        }

        if (action == SyncDefaultsAction.InstallAll)
        {
            var diffs = _registry.GetDefaultConfigDiffs(ModuleDirectory);
            if (PluginReplyLogic.SyncInstallAllPreCheck(diffs.Count) is { } preCheck)
            {
                ApplyOutcome(preCheck);
                return;
            }

            int installed = _registry.InstallAllDefaultConfigs(ModuleDirectory);
            // Success wording reads race/item counts after the reload.
            if (installed == 0)
            {
                ApplyOutcome(PluginReplyLogic.SyncInstallAllOutcome(installed, string.Empty));
                return;
            }
            ReloadWcs(p);
            Reply(DefaultConfigSync.FormatInstallAllSuccess(installed, _registry.Races.Count, _registry.Items.Count));
            return;
        }

        if (action == SyncDefaultsAction.InvalidName)
        {
            Reply(DefaultConfigSync.FormatInvalidName(arg), isWarning: true);
            return;
        }

        var pendingDiffs = _registry.GetDefaultConfigDiffs(ModuleDirectory);
        var match = DefaultConfigSync.FindMatching(arg, pendingDiffs)
                    ?? DefaultConfigSync.FindMatching(arg, DefaultConfigSync.EnumerateSyncable(ModuleDirectory));

        if (match == null)
        {
            Reply(DefaultConfigSync.FormatNoMatch(arg), isWarning: true);
            return;
        }

        bool ok = _registry.InstallDefaultConfig(ModuleDirectory, match);
        if (!ok)
        {
            ApplyOutcome(PluginReplyLogic.SyncInstallOneOutcome(
                ok, DefaultConfigSync.FormatInstallOneFailed(match.RelativePath), string.Empty));
            return;
        }

        ReloadWcs(p);
        Reply(DefaultConfigSync.FormatInstallOneSuccess(match.RelativePath, _registry.Races.Count, _registry.Items.Count));
    }

    // --- Server Tags, Reload & Timers ---

    // Merges required ("wcs", "wcs2"), configured, and active telemetry challenge tags into sv_tags while stripping stale wcs2v-* tokens.
    // The tag bookkeeping itself is pure (ServerTagMerger); only the ConVar read/write stays here.
    private void EnsureServerTag()
    {
        try
        {
            string? activeChallengeTag = PluginEventDecisions.ValidChallengeTagOrNull(
                _telemetry?.ActiveChallengeTag,
                TelemetryService.IsValidChallengeTag(_telemetry?.ActiveChallengeTag));

            var desiredTags = ServerTagMerger.DesiredTags(_config.ServerTag, RequiredServerTags, activeChallengeTag);

            var svTags = ConVar<string>.Find("sv_tags");
            if (svTags == null)
            {
                if (PluginEventDecisions.ShouldWarnMissingSvTags(desiredTags.Count))
                    _log.LogWarning("[WCS2] Could not find sv_tags ConVar to append '{Tags}'.", string.Join(",", desiredTags));
                return;
            }

            var merge = ServerTagMerger.Merge(svTags.Value, desiredTags, activeChallengeTag);
            if (!merge.Changed)
                return;

            // Execute via server console so Source 2 triggers the sv_tags change callback / Steam master update
            Server.ExecuteCommand(PluginEventDecisions.FormatSvTagsCommand(merge.Updated));
            switch (PluginEventDecisions.DecideServerTagLog(merge.Added.Count, merge.Removed.Count))
            {
                case ServerTagLogKind.AddedAndRemoved:
                    _log.LogInformation("[WCS2] Updated sv_tags (+'{Added}', -'{Removed}'; now: '{Tags}').", string.Join(",", merge.Added), string.Join(",", merge.Removed), merge.Updated);
                    break;
                case ServerTagLogKind.Added:
                    _log.LogInformation("[WCS2] Added '{Added}' to sv_tags (now: '{Tags}').", string.Join(",", merge.Added), merge.Updated);
                    break;
                default:
                    _log.LogInformation("[WCS2] Stripped stale '{Removed}' from sv_tags (now: '{Tags}').", string.Join(",", merge.Removed), merge.Updated);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[WCS2] Failed to update sv_tags.");
        }
    }

    // Strips any temporary wcs2v-* verification tags from sv_tags during plugin unload
    private void StripChallengeTagsFromSvTags()
    {
        try
        {
            var svTags = ConVar<string>.Find("sv_tags");
            if (svTags == null)
                return;

            string? updated = ServerTagMerger.StripChallengeTags(svTags.Value);
            if (updated == null)
                return;

            Server.ExecuteCommand(PluginEventDecisions.FormatSvTagsCommand(updated));
            _log.LogInformation("[WCS2] Stripped temporary telemetry challenge tag(s) from sv_tags on unload.");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[WCS2] Failed to strip telemetry challenge tag(s) from sv_tags on unload.");
        }
    }

    // Shared admin-command target resolution: online human by SteamID64 or
    // unique name (OnlineTargetResolver), with a loaded session required.
    // Replies with the exact rejection wording and returns false on failure.
    private bool TryResolveAdminTarget(
        string query, Action<string> reply,
        out CCSPlayerController target, out PlayerSession session)
    {
        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            target = null!;
            session = null!;
            return false;
        }
        target = online[resolved.Index];

        var found = _progression.GetTypedSession(target);
        if (found == null || !found.IsLoaded)
        {
            reply(PluginReplyLogic.FormatTargetNotLoaded(target.PlayerName));
            session = null!;
            return false;
        }
        session = found;
        return true;
    }

    // wcs_give_xp / wcs_give_bank (WCS-50): console/RCON or WCS admin only, online
    // target resolved by SteamID64 or unique name (exact match wins over substring,
    // via OnlineTargetResolver). XP grants skip the event multiplier and bank
    // grants save immediately, exactly like the !wcsadmin menu actions.
    private void HandleAdminGrantCommand(CCSPlayerController? caller, CommandInfo info, string commandName, int maxAmount, bool isBank)
    {
        void Reply(string message)
        {
            if (caller != null) _effects.PrintChat(caller, message);
            else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply(PluginReplyLogic.WcsAdminDenied(commandName));
            return;
        }

        var args = CollectArgs(info);

        if (!AdminGrantCommand.TryParse(args, commandName, maxAmount, out string query, out int amount, out string error))
        {
            Reply(error);
            return;
        }

        if (!TryResolveAdminTarget(query, Reply, out var target, out var session))
            return;

        if (commandName == "wcs_give_money")
        {
            int credit = AdminGrantCommand.GiveMoney(_progression.World, target, amount);
            string result = AdminGrantCommand.MoneyResult(target.PlayerName, credit);
            if (credit > 0)
            {
                AuditAdminAction(caller, "give_money", target.SteamID, $"{result} (requested ${amount})");
                if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
                    _effects.PrintChat(target, $"An admin gave you ${credit}.");
            }
            Reply(result);
        }
        else if (isBank)
        {
            session.BankLevel += amount;
            session.IsDirty = true;
            _progression.SaveSession(session);
            AuditAdminAction(caller, "give_bank", target.SteamID, PluginReplyLogic.AuditGiveBank(amount, target.PlayerName, session.BankLevel, commandName));
            Reply(PluginCommandLogic.FormatGiveBankReply(amount, target.PlayerName, session.BankLevel));
            if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
                _effects.PrintChat(target, PluginCommandLogic.FormatGiveBankTargetNotice(amount, session.BankLevel));
        }
        else
        {
            // WCS-140: GiveXp credits 0 at max level / unknown race; only audit and
            // report success for XP actually credited. The target already gets the
            // GiveXp chat message, so no extra (possibly overstated) notice here.
            int awarded = _progression.GiveXp(target, amount, "admin grant", applyEventMultiplier: false, enforceMinPlayers: false);
            if (AdminXpGrantOutcome.IsSuccess(awarded))
                AuditAdminAction(caller, "give_xp", target.SteamID, PluginReplyLogic.AuditGiveXp(awarded, target.PlayerName, commandName, amount));
            Reply(AdminXpGrantOutcome.FormatSingle(target.PlayerName, amount, awarded));
        }
    }

    // wcs_set_race (WCS-67): console/RCON or WCS admin only; resolves an online human target
    // and force-switches their race via ProgressionService.TryChangeRace(forceAdmin: true).
    private void HandleAdminSetRaceCommand(CCSPlayerController? caller, CommandInfo info)
    {
        void Reply(string message)
        {
            if (caller != null) _effects.PrintChat(caller, message);
            else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply(PluginReplyLogic.WcsAdminDenied("wcs_set_race"));
            return;
        }

        var args = CollectArgs(info);

        if (!AdminSetRaceCommand.TryParse(args, out string query, out string raceKey, out string error))
        {
            Reply(error);
            return;
        }

        var race = _registry.GetRace(raceKey);
        if (race == null)
        {
            Reply(PluginReplyLogic.FormatUnknownRaceKey(raceKey));
            return;
        }

        if (!TryResolveAdminTarget(query, Reply, out var target, out var session))
            return;

        if (!_progression.TryChangeRace(target, race.Key, forceAdmin: true, out string feedback))
        {
            Reply(PluginReplyLogic.FormatSetRaceFailed(target.PlayerName, race.Name, feedback));
            return;
        }

        AuditAdminAction(caller, "set_race", target.SteamID, PluginReplyLogic.AuditSetRace(target.PlayerName, race.Key));
        Reply(PluginCommandLogic.FormatSetRaceReply(target.PlayerName, race.Name, race.Key));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
                _effects.PrintChat(target, PluginReplyLogic.FormatSetRaceTargetNotice(feedback));
    }

    // wcs_reset_skills (WCS-75): console/RCON or WCS admin only; resolves an online human
    // target and resets their skills immediately. This is a deliberate admin override:
    // ApplySkillResetNow bypasses resetskills_next_round (unlike the player's own
    // !resetskills), exactly like the !wcsadmin "Reset Target Skills" action. A target
    // whose session is not loaded yet is rejected instead of being reset empty.
    private void HandleAdminResetSkillsCommand(CCSPlayerController? caller, CommandInfo info)
    {
        void Reply(string message)
        {
            if (caller != null) _effects.PrintChat(caller, message);
            else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply(PluginReplyLogic.WcsAdminDenied("wcs_reset_skills"));
            return;
        }

        var args = CollectArgs(info);

        if (!AdminResetSkillsCommand.TryParse(args, out string query, out string error))
        {
            Reply(error);
            return;
        }

        if (!TryResolveAdminTarget(query, Reply, out var target, out var session))
            return;

        _progression.ApplySkillResetNow(target, session);
        AuditAdminAction(caller, "reset_skills", target.SteamID, PluginReplyLogic.AuditResetSkills(target.PlayerName));
        Reply(PluginCommandLogic.FormatResetSkillsReply(target.PlayerName));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
            _effects.PrintChat(target, PluginReplyLogic.ResetSkillsTargetNotice);
    }

    // wcs_set_level (WCS-78): console/RCON or WCS admin only; resolves an online
    // human target (offline players are rejected) and sets the active race's
    // level exactly via ProgressionService.TrySetRaceLevel. Lowering trims
    // invested skill points deterministically (see AdminSetLevelCommand) and
    // cleans up active effects through the OnSkillsReset path; prestige and
    // level bank stay untouched.
    private void HandleAdminSetLevelCommand(CCSPlayerController? caller, CommandInfo info)
    {
        void Reply(string message)
        {
            if (caller != null) _effects.PrintChat(caller, message);
            else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply(PluginReplyLogic.WcsAdminDenied("wcs_set_level"));
            return;
        }

        var args = CollectArgs(info);

        if (!AdminSetLevelCommand.TryParse(args, out string query, out int requestedLevel, out string error))
        {
            Reply(error);
            return;
        }

        if (!TryResolveAdminTarget(query, Reply, out var target, out var session))
            return;

        if (!_progression.TrySetRaceLevel(target, requestedLevel,
                out int oldLevel, out int newLevel, out int removedPoints, out string raceName))
        {
            Reply(PluginReplyLogic.FormatSetLevelFailed(target.PlayerName));
            return;
        }

        string clampNote = PluginCommandLogic.FormatLevelClampNote(requestedLevel, newLevel);
        string trimNote = PluginCommandLogic.FormatLevelTrimNote(removedPoints);
        AuditAdminAction(caller, "set_level", target.SteamID,
            PluginReplyLogic.AuditSetLevel(target.PlayerName, raceName, oldLevel, newLevel, clampNote, trimNote));
        Reply(PluginCommandLogic.FormatSetLevelReply(target.PlayerName, raceName, newLevel, oldLevel, clampNote, trimNote));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
            _effects.PrintChat(target, PluginCommandLogic.FormatSetLevelTargetNotice(raceName, newLevel, oldLevel, trimNote));
    }

    // Shared online target lookup and authorization for bank and prestige adjustments.
    private void HandleAdminSetValue(CCSPlayerController? caller, CommandInfo info, bool prestige)
    {
        void Reply(string message)
        {
            if (caller != null) _effects.PrintChat(caller, message);
            else Server.PrintToConsole(PluginReplyLogic.ConsoleLine(message));
        }

        if (!AdminGivePrestigeCommand.CanRun(caller == null, caller != null && _menus.IsWcsAdmin(caller)))
        {
            string command = prestige ? "wcs_give_prestige" : "wcs_set_bank";
            Reply(PluginReplyLogic.WcsAdminDenied(command));
            return;
        }

        var args = CollectArgs(info);

        bool parsed = prestige
            ? AdminGivePrestigeCommand.TryParse(args, out string query, out int levels, out string error)
            : AdminSetBankCommand.TryParse(args, out query, out levels, out error);
        if (!parsed)
        {
            Reply(error);
            return;
        }

        if (!TryResolveAdminTarget(query, Reply, out var target, out var session))
            return;

        if (prestige)
        {
            if (!session.AllRaces.TryGetValue(session.CurrentRaceKey, out var race))
            {
                Reply(PluginReplyLogic.NoActiveRaceProgress);
                return;
            }
            int previous = race.PrestigeGranted;
            race.GrantPrestige(levels);
            session.MarkRaceDirty(race.RaceKey);
            _progression.SaveSession(session);
            _progression.ApplyClanTag(target, session);
            AuditAdminAction(caller, "give_prestige", target.SteamID,
                PluginReplyLogic.AuditGivePrestige(target.PlayerName, race.RaceKey, previous, race.PrestigeGranted));
            Reply(PluginCommandLogic.FormatGivePrestigeReply(
                target.PlayerName, race.RaceKey, race.PrestigeGranted, previous, race.DisplayPrestige));
            if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
                _effects.PrintChat(target, PluginCommandLogic.FormatGivePrestigeTargetNotice(
                    race.RaceKey, race.PrestigeGranted, previous, race.DisplayPrestige));
            return;
        }

        int oldBank = session.BankLevel;
        session.BankLevel = levels;
        session.IsDirty = true;
        _progression.SaveSession(session);
        AuditAdminAction(caller, "set_bank", target.SteamID,
            PluginReplyLogic.AuditSetBank(target.PlayerName, oldBank, levels));
        Reply(PluginCommandLogic.FormatSetBankReply(target.PlayerName, levels, oldBank));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
            _effects.PrintChat(target, PluginCommandLogic.FormatSetBankTargetNotice(levels, oldBank));
    }

    // Best-effort local audit log for admin console commands and ReloadWcs (never blocks or throws)
    private void AuditAdminAction(CCSPlayerController? caller, string action, ulong targetSteamId, string details)
    {
        try
        {
            _repo?.EnqueueAdminLog(PluginCommandLogic.BuildAuditRecord(
                caller?.SteamID, caller?.PlayerName, action, targetSteamId, details,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        catch
        {
            // Audit logging is strictly best-effort
        }
    }

    // Hot-reloads configs, races, items, gamedata, native tracer, CS2MenuManager config, sv_tags, and rested-XP timer
    internal void ReloadWcs(CCSPlayerController? caller = null)
    {
        if (caller != null && !_menus.IsWcsAdmin(caller)) return;
        AuditAdminAction(caller, "reload", 0UL, PluginReplyLogic.AuditReload);
        string configDir = Path.Combine(ModuleDirectory, "configs");
        _registry.EnsureConfigsSeeded(ModuleDirectory);
        string previousDatabaseFile = _config.DatabaseFile;
        _config = _registry.LoadConfig(configDir, fallback: _config);
        // M6: a database_file change cannot be applied to the live repository
        // safely; never ignore it silently behind a success message.
        string? databaseFileNote = null;
        if (!string.Equals(previousDatabaseFile, _config.DatabaseFile, StringComparison.Ordinal))
        {
            databaseFileNote =
                $"database_file changed ('{previousDatabaseFile}' -> '{_config.DatabaseFile}') but the " +
                $"running database is still '{previousDatabaseFile}'; restart the server/plugin to switch. " +
                "Progress keeps saving to the old file until then.";
            Logger.LogWarning("[WCS2] {Note}", databaseFileNote);
        }
        if (_config.MultikillXp == 0) _multikills = null;
        _log.SetMinimumLevel(_config.LogLevel);
        _updater.UpdateConfig(_config);
        _telemetry.UpdateConfig(_config);
        _progression.UpdateConfig(_config);
        _effects.UpdateConfig(_config);
        _bots.UpdateConfig(_config);
        _menus.UpdateConfig(_config);
        LoadMenuDefinitions(configDir, caller);
        _shop.MaxItems = _config.ShopMaxItems;
        _registry.LoadAll(configDir);
        _weekly?.Reload();
        _progression.ValidateSessionRacesAfterReload();
        _engine.OnConfigReloaded();
        var gamedata = GamedataConfig.Load(configDir, _log);
        bool wasNative = _tracer.IsAvailable;
        _tracer.Reload(_config.UseNativeTrace, gamedata);
        if (PluginEventDecisions.ShouldAnnounceDashTeleport(wasNative, _tracer.IsAvailable))
            AnnounceDashTeleport();
        _traceProbe.ResetForMap();
        ScheduleTraceProbe();
        ReloadMenuManagerConfig();
        EnsureServerTag();
        RestartRestedXpTimer();
        _registry.ValidateAgainstEngine(_engine.RegisteredPrimitives, _engine.RegisteredHandlers);
        string msg = PluginCommandLogic.FormatReloadSummary(
            _registry.Races.Count, _registry.Items.Count, _config.LogLevel,
            _config.UseNativeTrace, gamedata.ResolutionMode, _tracer.IsAvailable);
        if (databaseFileNote != null)
            msg += " WARNING: " + databaseFileNote;
        if (_repo.IsDegraded)
            msg += $" WARNING: database is in degraded mode ({_repo.DegradedReason})";
        if (caller != null) _effects.PrintChat(caller, msg);
        else Logger.LogInformation("[WCS2] {Msg}", msg);
    }

    private void LoadMenuDefinitions(string configDir, CCSPlayerController? caller, bool startup = false)
    {
        var next = startup
            ? UiVersionMigration.LoadForStartup(configDir,
                message => Logger.LogInformation("[WCS2] {Message}", message),
                ex => Logger.LogWarning(ex, "[WCS2] UI migration incomplete. Using the current file and retrying on next startup."))
            : MenuCatalog.Load(configDir);
        foreach (var issue in next.Issues)
            Logger.LogWarning("[WCS2] {Issue}", issue.FormatLine());
        if (_menus.InstallMenus(next))
            _skillHud.SelectLayout(next.Settings.UiVersion == 2);
        else
        {
            const string text = "Invalid menus. Keeping previous definitions. Run wcs_reload validate.";
            Logger.LogWarning("[WCS2] {Message}", text);
            if (caller != null) _effects.PrintChat(caller, text);
        }
    }

    // Dry-run config validation using a disposable RaceRegistry; never seeds files or mutates live state/sessions
    internal void ValidateWcsConfig(CCSPlayerController? caller = null)
    {
        if (caller != null && !_menus.IsWcsAdmin(caller)) return;
        string configDir = Path.Combine(ModuleDirectory, "configs");
        ConfigValidationReport report = RaceRegistry.ValidateConfigDirectory(
            configDir,
            _engine.RegisteredPrimitives,
            _engine.RegisteredHandlers);

        IReadOnlyList<string> lines = report.FormatLines();
        if (report.IsClean)
            Logger.LogInformation("[WCS2] {Msg}", lines[0]);
        else
            Logger.LogWarning("[WCS2] {Msg}", lines[0]);

        if (caller != null)
            _effects.PrintChat(caller, PluginReplyLogic.FormatValidateChatSummary(lines[0], report.IsClean));
        EmitReplyLines(caller, null,
            lines.Select(line => ReplyLine.Console(PluginReplyLogic.ConsoleLine(line))).ToList());
    }

    private void AnnounceDashTeleport()
        => Server.PrintToChatAll(PluginEventDecisions.FormatDashTeleportAnnounce(_config.ChatPrefix));

    private void ScheduleTraceProbe(int attempt = 1, TraceProbePolicy? series = null)
    {
        if (!_traceProbe.TrySchedule(_unloaded, _config.UseNativeTrace, _tracer.IsAvailable, out int generation))
            return;

        GuardedAddTimer("timer", TraceProbeState.DelayForAttempt(attempt), () =>
        {
            if (_traceProbe.OnTimerFired(generation, _unloaded, _tracer.IsAvailable)
                != TraceProbeTimerAction.Probe)
                return;

            series ??= new TraceProbePolicy();
            string summary = "";
            IEnumerable<(System.Numerics.Vector3 Position, ProbeResult Result)> ProbeCurrentPlayers()
            {
                foreach (var (position, pawn) in TraceCandidates())
                    yield return (position, _tracer.VerifyAtOrigin(position, pawn, out summary));
            }

            switch (series.Evaluate(ProbeCurrentPlayers(), attempt))
            {
                case ProbeDecision.WaitForSpawn:
                    return;
                case ProbeDecision.Retry:
                    ScheduleTraceProbe(attempt + 1, series);
                    return;
                case ProbeDecision.Fallback:
                    _tracer.DisableAfterFailedProbes(summary);
                    AnnounceDashTeleport();
                    break;
            }
            _traceProbe.MarkVerified();
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static IEnumerable<(Vector3 Position, CCSPlayerPawn Pawn)> TraceCandidates()
    {
        var snapshots = new List<(bool, bool, int, Vector3?)>();
        var pawns = new List<CCSPlayerPawn?>();
        foreach (var player in Utilities.GetPlayers())
        {
            bool eligible = player is { IsValid: true }
                && TraceProbePolicy.Eligible(player.Team, player.Connected == PlayerConnectedState.Connected,
                    player.IsHLTV, player.PawnIsAlive);
            CCSPlayerPawn? pawn = null;
            bool hasPawn = eligible && PlayerStateManager.TryGetAlivePawn(player, out pawn);
            snapshots.Add((eligible, hasPawn, hasPawn ? pawn!.Health : 0,
                hasPawn && pawn!.AbsOrigin is { } pos ? new Vector3(pos.X, pos.Y, pos.Z) : null));
            pawns.Add(hasPawn ? pawn : null);
        }

        foreach (int i in PluginEventLogic.SelectTraceCandidateIndices(snapshots))
            yield return (snapshots[i].Item4!.Value, pawns[i]!);
    }

    private void ReloadMenuManagerConfig()
    {
        try
        {
            // CS2MenuManager does not auto-load shared/CS2MenuManager/config.toml unless
            // ReloadConfig() is invoked; without it, [Buttons]/[WasdMenu]/[Lang] stay empty
            // and WasdMenu renders raw "ScrollKey | SelectKey | ExitKey" instead of W/S, E, Tab.
            CS2MenuManager.API.Class.MenuManager.ReloadConfig();
            _log.LogInformation("[WCS2] Loaded CS2MenuManager config.toml cleanly.");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[WCS2] Could not load shared/CS2MenuManager/config.toml; menu key hints may use defaults.");
        }
    }

    private void RestartRestedXpTimer()
    {
        try { _restedXpTimer?.Kill(); } catch { }
        _restedXpTimer = null;
        if (PluginEventDecisions.ShouldRunRestedXpTimer(_config.RestedXpEnabled, _config.RestedXpOnlineIntervalSeconds))
        {
            _restedXpTimer = GuardedAddTimer("rested xp timer", _config.RestedXpOnlineIntervalSeconds, () => _progression.TickOnlineRestedXp(), TimerFlags.REPEAT);
        }
    }

    private void RegisterTimers()
    {
        RestartRestedXpTimer();

        // Periodic background flush of dirty player sessions
        try { _saveTimer?.Kill(); } catch { }
        _saveTimer = GuardedAddTimer("save timer", 60f, () => { _progression.SaveAllDirty(); _raceStats.Flush(); }, TimerFlags.REPEAT);

        // Periodic bot ability / ultimate triggers
        try { _botAbilityTimer?.Kill(); } catch { }
        _botAbilityTimer = GuardedAddTimer("bot ability timer", 8f, () => _bots.TryTriggerBotAbilities(), TimerFlags.REPEAT);

        // Periodic check for timed XP multiplier event expiry (survives map changes and wcs_reload)
        try { _xpMultiplierTimer?.Kill(); } catch { }
        _xpMultiplierTimer = GuardedAddTimer("xp multiplier timer", 5f, () =>
        {
            if (_unloaded) return;
            if (_progression.XpMultiplier.CheckAndExpire(DateTimeOffset.UtcNow))
            {
                _log.LogInformation("[WCS2] Timed XP multiplier event expired — returned to 1x.");
                Server.PrintToChatAll(PluginEventDecisions.FormatXpExpiredChatAll(_config.ChatPrefix));
            }
        }, TimerFlags.REPEAT);
    }

    // --- Race/Skill Lifecycle & Audio Hooks ---

    // Enables per-tick position history recording only when the player's race or active shop items use rewind
    private void UpdateRewindTracking(CCSPlayerController player, PlayerSession session, RaceDefinition? race)
    {
        var items = new List<(int Count, bool ItemHasRewind)>(session.ActiveItemCount);
        for (int i = 0; i < session.ActiveItemCount; i++)
        {
            var (itemKey, count) = session.GetActiveItemAt(i);
            items.Add((count, _registry.GetItem(itemKey)?.HasRewind == true));
        }
        _state.SetRewindTracking(player.Slot, PluginEventDecisions.NeedsRewindTracking(
            race?.HasRewindSkill == true, session.HasActiveItems, items));
    }

    // Applies a race's weapon allowlist/blocklist (allowlist wins, see PluginEventLogic).
    private void ApplyWeaponRestrictions(CCSPlayerController player, RaceDefinition race)
    {
        switch (PluginEventLogic.RestrictionMode(race.AllowedWeapons.Count, race.RestrictedWeapons.Count))
        {
            case WeaponRestrictionMode.Allowlist:
                _weapons.RestrictAllExcept(player, race.AllowedWeapons);
                break;
            case WeaponRestrictionMode.Blocklist:
                _weapons.RestrictWeapons(player, race.RestrictedWeapons);
                break;
        }
    }

    private void ResetWithinLife(CCSPlayerController player, PlayerSession session)
    {
        var shield = player.PawnIsAlive
            ? _state.GetCustomData<EnergyShield>(player, EnergyShield.Key)?.ForSameLife(session.ActiveItems)
            : null;
        _engine.CleanupPlayer(player, session);
        // Same life: temporary HP and the previous spawn HP/armor contribution
        // are removed before the new loadout is applied, so race switches and
        // skill resets can neither stack spawn bonuses nor heal for free.
        _state.ResetTransientState(player, isDisconnect: false, sameLife: true);
        if (shield != null)
            _state.SetCustomData(player, EnergyShield.Key, shield);
    }

    // Tears down the previous race's effects and immediately applies the new race if the player is currently alive
    private void HandleRaceChanged(CCSPlayerController player, PlayerSession session, RaceDefinition newRace)
    {
        if (!player.IsValid) return;
        session.Weekly.ResetLife();
        ResetWithinLife(player, session);
        _weapons.ClearRestrictions(player);

        if (player.PawnIsAlive)
        {
            UpdateRewindTracking(player, session, newRace);

            ApplyWeaponRestrictions(player, newRace);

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
            _shop.ReapplySpawnItems(player, session, sameLife: true);
            if (!session.IsBot)
                ScheduleSpawnSummary(player, session, spawnSkills);
        }
    }

    // Consolidates spawn-time active skills and shop items into at most two debounced chat lines
    private void ScheduleSpawnSummary(CCSPlayerController player, PlayerSession session, List<string> activeSkills)
    {
        if (!player.IsValid) return;
        var activeItems = _shop.GetActiveItemSummaries(session);
        bool isFeaturedRace = _progression.IsFeaturedRace(session.CurrentRaceKey);
        if (!KillRecapFormatter.ShouldScheduleSpawnSummary(
                player.IsBot, true, activeSkills.Count, activeItems.Count, isFeaturedRace))
            return;

        int slot = player.Slot;
        ulong steamId = player.SteamID;
        var skillsSnapshot = activeSkills.ToList();
        var itemsSnapshot = activeItems;
        string? featuredNote = PluginEventDecisions.FeaturedRaceNote(
            isFeaturedRace, FeaturedRaceHelper.FormatBonusPercent(_config.FeaturedRaceXpFactor));

        // Short debounce avoids duplicate summaries when CS2 triggers back-to-back spawns on team join/round restart
        _state.CancelPlayerTimers(player, "spawn_summary");
        _state.SchedulePlayerTimer(player, 0.35f, () =>
        {
            if (_unloaded) return;
            var live = Utilities.GetPlayerFromSlot(slot);
            if (!SkillWorld.Live.IsSameHuman(live, steamId) || !live!.PawnIsAlive)
                return;

            bool showItems = KillRecapFormatter.ShouldShowSpawnSummaryItems(
                itemsSnapshot.Count, _config.ItemHudEnabled, session.ItemHudEnabled,
                _hudFailed, _skillHud.Ready,
                _registry.GetRace(session.CurrentRaceKey)?.Skills.Count ?? 0);
            foreach (string line in KillRecapFormatter.BuildSpawnSummaryLines(
                         featuredNote, skillsSnapshot, itemsSnapshot, showItems))
                _effects.PrintChat(live, line);
        }, repeat: false, tag: "spawn_summary");
    }

    /// <summary>
    /// Formats the optional WCS skill damage share line for the Kill Recap HTML toast.
    /// Returns an empty string when no skill damage (&lt; 1) was recorded so non-skill deaths stay unchanged.
    /// </summary>
    public static string BuildKillRecapSkillLine(float wcsSkillDamage, float totalDamage, string? lastSkillSource)
        => KillRecapFormatter.BuildSkillLine(wcsSkillDamage, totalDamage, lastSkillSource);

    // Builds the Kill Recap toast HTML from the death-tick snapshot (attacker may die or
    // disconnect before the deferred toast is shown, so nothing is read live later).
    private string BuildKillRecapHtml(
        CCSPlayerController attacker,
        string rawWeapon,
        bool isHeadshot,
        float wcsBonusDamage,
        float totalDamage,
        string? lastSkillSource)
    {
        var attSession = _progression.GetTypedSession(attacker);
        var attRace = attSession != null ? _registry.GetRace(attSession.CurrentRaceKey) : null;
        var attPawn = attacker.PlayerPawn?.Value;
        int attHp = PluginEventDecisions.KillRecapAttackerHp(
            attacker.PawnIsAlive, attPawn != null && attPawn.IsValid, attacker.PawnIsAlive && attPawn is { IsValid: true } ? attPawn.Health : 0);

        return KillRecapFormatter.BuildHtml(
            attacker.PlayerName, rawWeapon, isHeadshot,
            PluginEventDecisions.KillRecapRaceName(attRace?.Name, attSession?.CurrentRaceKey),
            attSession?.RaceLevel ?? 0,
            attSession?.CurrentRacePrestige ?? 0,
            attHp, wcsBonusDamage, totalDamage, lastSkillSource);
    }

    // WCS-55: defer the toast briefly so death-tick center messages cannot overwrite it.
    // Suppressed if the victim respawned (Phoenix/Scroll), disconnected, opened a menu,
    // or the round changed in the meantime (see KillRecapGuard).
    private void ScheduleKillRecapToast(
        CCSPlayerController victim,
        CCSPlayerController attacker,
        string rawWeapon,
        bool isHeadshot,
        float wcsBonusDamage,
        float totalDamage,
        string? lastSkillSource)
    {
        string html = BuildKillRecapHtml(attacker, rawWeapon, isHeadshot, wcsBonusDamage, totalDamage, lastSkillSource);
        int slot = victim.Slot;
        ulong steamId = victim.SteamID;
        int expectedRound = _roundGeneration;

        GuardedAddTimer("timer", 0.4f, () =>
        {
            var p = Utilities.GetPlayerFromSlot(slot);
            bool valid = p != null && p.IsValid && !p.IsBot;
            bool show = KillRecapGuard.ShouldShow(
                pluginUnloaded: _unloaded,
                victimStillValid: valid,
                sameSteamId: valid && p!.SteamID == steamId,
                victimPawnAlive: valid && p!.PawnIsAlive,
                menuOpen: valid && (_panorama.IsOpen(p!.Slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null),
                sameRound: _roundGeneration == expectedRound);
            if (show && _config.KillRecapEnabled && _progression.GetTypedSession(p!) is { KillRecapEnabled: true } session)
            {
                int duration = Hud.ToastState.Duration(session.KillRecapSeconds);
                string body = Hud.ToastState.Plain(PluginEventDecisions.KillRecapToastHtml(html));
                if (!ShowToast(p!, "Kill Recap", body, duration, recap: true))
                    p!.PrintToCenterHtml(html, duration);
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void HandleSkillsReset(CCSPlayerController player, PlayerSession session)
    {
        if (!player.IsValid) return;
        ResetWithinLife(player, session);
        _weapons.ClearRestrictions(player);

        if (player.PawnIsAlive)
        {
            var race = _registry.GetRace(session.CurrentRaceKey) ?? _registry.GetDefaultRace(_config.DefaultRace);
            if (race != null)
            {
                ApplyWeaponRestrictions(player, race);
                UpdateRewindTracking(player, session, race);
                _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, player, session, race);
            }
            _shop.ReapplySpawnItems(player, session, sameLife: true);
        }
    }

    // SayText2 carries the sender separately from the chat text and recipients.
    private HookResult OnPrestigeChat(UserMessage message)
        => HandlerGuard.Run("user message prestige chat",
            () => OnPrestigeChatCore(message), Logger, HookResult.Continue);

    private HookResult OnPrestigeChatCore(UserMessage message)
    {
        if (_unloaded || !PrestigeDisplay.IsPlayerChat(message.ReadString("messagename")))
            return HookResult.Continue;

        int index = message.ReadInt("entityindex");
        if (!PluginEventDecisions.IsPrestigeChatIndexValid(index, Server.MaxPlayers))
            return HookResult.Continue;
        var player = Utilities.GetPlayerFromIndex(index);
        var session = player is { IsValid: true } ? _progression.GetTypedSession(player) : null;
        if (player == null || session == null || !PluginEventDecisions.ShouldRewritePrestigeName(
                player.IsValid, player.IsBot, true, session.IsLoaded,
                session.SteamId, player.IsValid ? player.SteamID : 0UL))
            return HookResult.Continue;

        string name = message.ReadString("param1");
        string display = PrestigeDisplay.Name(name, session.TotalPrestige);
        if (display != name) message.SetString("param1", display);
        return HookResult.Continue;
    }

    // Intercepts UserMessage 208 (soundevent) and drops footstep audio packets emitted by silent-footstep players
    private HookResult OnFootstepSoundMessage(UserMessage um)
        => HandlerGuard.Run("user message footstep sound",
            () => OnFootstepSoundMessageCore(um), Logger, HookResult.Continue);

    private HookResult OnFootstepSoundMessageCore(UserMessage um)
    {
        if (!_state.HasAnySilentFootsteps())
            return HookResult.Continue;

        uint soundEvent = um.ReadUInt("soundevent_hash");
        if (!PluginEventDecisions.FootstepSoundEvents.Contains(soundEvent))
            return HookResult.Continue;

        int entityIndex = um.ReadInt("source_entity_index");
        if (!PluginEventDecisions.IsSilentFootstepSource(
                entityIndex, entityIndex > 0 && _state.IsSilentFootstepsEntity(entityIndex)))
            return HookResult.Continue;

        var pawn = Utilities.GetEntityFromIndex<CCSPlayerPawn>(entityIndex);
        var controller = pawn is { IsValid: true }
            ? pawn.OriginalController?.Value ?? pawn.Controller?.Value?.As<CCSPlayerController>()
            : null;
        if (!PluginEventDecisions.ShouldDropFootstep(
                pawn != null && pawn.IsValid,
                controller != null && controller.IsValid,
                controller is { IsValid: true } && _state.IsSilentFootsteps(controller.Slot)))
            return HookResult.Continue;

        um.Recipients.Clear();
        return HookResult.Stop;
    }
}
