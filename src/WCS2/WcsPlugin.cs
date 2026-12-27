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
public sealed class WcsPlugin : BasePlugin, ISkillServices
{
    public override string ModuleName => "WCS2";
    public override string ModuleVersion => "3.6.11";
    public override string ModuleAuthor => "dAn!EL";
    public override string ModuleDescription => "Warcraft:Source (WCS) RPG mod for CS2 CounterStrikeSharp";

    private Hud.PanoramaMenus _panorama = null!;
    private readonly DamageNumbers _damageNumbers = new();
    private readonly Hud.SkillHud _skillHud = new();
    private readonly Dictionary<int, (string Key, float End)> _skillDemo = new();
    private bool _hudFailed;
    private int _demoRequests;
    private int _demoFrames;

    private void StartSkillPreview(CCSPlayerController player, string raceKey = "orcish_horde")
    {
        if (_hudFailed)
        {
            player.PrintToChat("[WCS2] HUD unavailable. See server logs.");
            return;
        }
        var race = _registry.GetRace(raceKey);
        if (race == null || race.Skills.Count == 0)
        {
            player.PrintToChat("[WCS2] Unknown race or no skills. Use !skillpreview <race_key>.");
            return;
        }
        _demoRequests++;
        _skillDemo[player.Slot] = (race.Key, Server.CurrentTime + 15f);
        DrawSkillHud();
        player.PrintToChat(_hudFailed ? "[WCS2] HUD error." : $"[WCS2] {race.Name} HUD preview started (15s).");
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
            if (!p.IsValid || !p.PawnIsAlive || p.IsHLTV) continue;
            var session = _progression.GetTypedSession(p);
            if (session == null || (!session.IsBot && !session.IsLoaded)) continue;
            _models.Apply(p, _registry.GetRace(session.CurrentRaceKey), _config.CustomPlayerModelsEnabled, _config, Logger);
        }
    }

    private void DrawSkillHud()
    {
        if (_unloaded || _hudFailed) return;
        try
        {
            foreach (var p in Utilities.GetPlayers())
            {
                if (!p.IsValid || p.IsBot || p.IsHLTV || p.Connected != PlayerConnectedState.Connected) continue;
                _skillHud.Start();
                bool preview = _panorama.Previewing(p.Slot);
                if (_matchPanelVisible || (!preview && _panorama.IsOpen(p.Slot)) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null)
                {
                    _skillHud.Draw(p, null, hideToasts: true);
                    continue;
                }
                Hud.SkillBarState? bar = null;
                if (!preview && _skillDemo.TryGetValue(p.Slot, out var demo) && demo.End > Server.CurrentTime
                    && _registry.GetRace(demo.Key) is { } previewRace)
                {
                    bar = Hud.SkillBarState.Demo(previewRace, Hud.SkillBarState.Countdown(demo.End - Server.CurrentTime - 3f));
                    _demoFrames++;
                }
                else if (Hud.SkillHud.ShowLiveBar(_matchPanelVisible, p.PawnIsAlive, preview) && _progression.GetSessionBySlot(p.Slot) is { IsLoaded: true } session
                    && _registry.GetRace(session.CurrentRaceKey) is { } race)
                    bar = Hud.SkillBarState.Capture(session, race, _progression.GetRequiredXp(session.RaceLevel), _config.ItemHudEnabled);
                var shield = _state.GetCustomData<EnergyShield>(p, EnergyShield.Key);
                _skillHud.Draw(p, bar, hideToasts: preview || !_menus.UsesPanorama(p),
                    shield: shield != null && shield.Active(Server.CurrentTime)
                        ? Hud.SkillHud.Percent(shield.Value(Server.CurrentTime), shield.Capacity) : -1);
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
        bool? warmupPeriod = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
            .FirstOrDefault()?.GameRules?.WarmupPeriod;
        if (!PluginEventLogic.ShouldTrackMultikill(_multikills != null, warmupPeriod)) return;
        bool valid = attacker is { IsValid: true, IsBot: false, IsHLTV: false };
        var (bonus, label) = _multikills!.Death(victim.Slot, valid ? attacker!.Slot : -1,
            valid && (_config.FfaEnabled || attacker!.Team != victim.Team), victim.IsBot,
            _config.FfaEnabled, Server.CurrentTime, _config.MultikillXp,
            _config.MultikillWindowSeconds, _config.MultikillCountBots);
        if (label == null || attacker == null) return;
        if (bonus > 0)
            _progression.GiveXp(attacker, bonus, label, applyEventMultiplier: false, enforceMinPlayers: true);
        foreach (var p in Utilities.GetPlayers())
            if (PluginEventLogic.ShouldAnnounceMultikill(
                    p.IsValid, p.IsBot, p.IsHLTV, p.Slot, attacker.Slot,
                    _config.FfaEnabled, p.Team, attacker.Team))
                _effects.PrintChat(p, $"{attacker.PlayerName}: {label}!");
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
    private readonly Dictionary<int, string> _lastSpectatorInfoBySlot = new();
    private int _spectatorCheckTick;
    private sealed class TrackedFireballThrow
    {
        public uint HandleRaw;
        public bool IsExcluded;
        public float ThrownAt;
        public CMolotovProjectile? Entity;
    }

    private readonly record struct PendingPoisonSmoke(
        int OwnerSlot,
        ulong OwnerSteamId,
        bool OwnerIsBot,
        CsTeam OwnerTeam,
        PoisonSmokeConfig Config,
        float ThrownAt);

    private readonly Random _rng = new();
    // Per-slot tracking correlating explosive molotov/fireball throws with their detonation events
    private readonly HashSet<uint> _processedFireballs = new();
    private readonly Dictionary<int, List<TrackedFireballThrow>> _activeFireballThrows = new();
    // Pending thrown poison smokes (by entity index) and active detonated cloud timers (by EventSmokegrenadeDetonate.Entityid)
    private readonly Dictionary<int, PendingPoisonSmoke> _pendingPoisonSmokes = new();
    private readonly Dictionary<int, CounterStrikeSharp.API.Modules.Timers.Timer> _activePoisonClouds = new();
    // Deduplicates decoy teleport triggers by decoy entity index across EventDecoyStarted / EventDecoyDetonate
    private readonly HashSet<int> _teleportedDecoys = new();
    // Pre-allocated per-tick buffers reused inside OnCheckTransmit to keep visibility filtering allocation-free
    private readonly List<int> _ctHiddenSlots = new(8);
    private readonly List<(int Slot, CsTeam Team, int StartIdx, int Count)> _ctHiddenEntries = new(8);
    private readonly List<int> _ctHiddenEntityIndices = new(64);
    private readonly List<(int OwnerSlot, CDynamicProp Prop)> _ctDisguiseProps = new(8);
    private CounterStrikeSharp.API.Modules.Timers.Timer? _restedXpTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _saveTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _botAbilityTimer;
    private CounterStrikeSharp.API.Modules.Timers.Timer? _xpMultiplierTimer;
    private bool _unloaded;
    private int _roundGeneration;
    private readonly TeamStreakTracker _teamStreaks = new();
    private bool _traceVerifiedThisMap;
    private bool _traceVerifyScheduled;
    private int _traceGeneration;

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
    void ISkillServices.NotifyTeammateRevived(CCSPlayerController reviver, CCSPlayerController revived)
        => _progression.RecordReviveContract(reviver, revived);

    // --- Plugin Lifecycle (Load / Unload) ---

    public override void Load(bool hotReload)
    {
        _unloaded = false;
        _traceGeneration++;
        _traceVerifiedThisMap = false;
        _traceVerifyScheduled = false;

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
            (_registry.GetRace(key) ?? _registry.DisabledRaces.FirstOrDefault(r =>
                string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase)))?.Skills.Sum(s => s.MaxLevel) ?? 32);
        _repo.InitializeAsync().GetAwaiter().GetResult();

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
        _updater = new UpdateService(this, _config, _log);
        _telemetry = new TelemetryService(this, _config, _log, EnsureServerTag, () => _registry.Races.Count);
        ReloadMenuManagerConfig();
        _menus = new WcsMenuService(this, _config, _registry, _progression, _shop, _repo, _effects, _updater, ReloadWcs, ValidateWcsConfig);

        _menus.Numbers = _damageNumbers;
        _panorama = new(_skillHud, _progression, _registry, _menus, Logger, () =>
        {
            DrawSkillHud();
            // Re-evaluate the current view so an earlier click cannot hide a newer preview.
            AddTimer(Hud.PanoramaMenus.PreviewSeconds, DrawSkillHud, TimerFlags.STOP_ON_MAPCHANGE);
        });
        _menus.PanoramaAvailable = _panorama.Available;
        _menus.ShowList = _panorama.OpenList;
        _menus.ShowSpendPanel = _panorama.Open;
        try { RegisterListener<Listeners.OnCustomHudClicked>(_panorama.Click); }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Panorama input unavailable, using classic menus");
            _menus.PanoramaAvailable = _ => false;
        }
        RegisterListener<Listeners.OnClientDisconnect>(_panorama.Forget);
        RegisterListener<Listeners.OnMapEnd>(_panorama.Dispose);
        AddTimer(0.25f, _panorama.Tick, TimerFlags.REPEAT);
        _engine = new SkillExecutionEngine(this) { HasSkillHud = HasSkillHud, OnSkillTriggered = _skillHud.OnSkillTriggered };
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
        AddTimer(0.25f, DrawSkillHud, TimerFlags.REPEAT);
        AddTimer(0.5f, RefreshPlayerModels, TimerFlags.REPEAT);
        RegisterListener<Listeners.OnMapEnd>(_models.Reset);
        RegisterListener<Listeners.OnMapEnd>(() => { _skillHud.Reset(); _skillHud.ClearToasts(); _skillDemo.Clear(); _hudFailed = false; });
        RegisterListener<Listeners.OnClientDisconnect>(slot => { _skillHud.Forget(slot); _skillDemo.Remove(slot); });
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) =>
        {
            if (ev.Userid is { IsValid: true, IsBot: false })
                AddTimer(1.5f, () => { if (!_unloaded) { _skillHud.Dispose(); _panorama.ResetIfIdle(); } }, TimerFlags.STOP_ON_MAPCHANGE);
            return HookResult.Continue;
        });
        AddCommand("css_orcpreview", "Show the Orcish Horde HUD for 15 seconds", (p, _) =>
        {
            if (p is { IsValid: true, IsBot: false }) StartSkillPreview(p);
        });
        AddCommand("css_skillpreview", "Preview a race skill bar for 15 seconds", (p, info) =>
        {
            if (p is not { IsValid: true, IsBot: false }) return;
            var key = PluginCommandLogic.SkillPreviewKey(
                info.ArgCount,
                info.ArgCount > 1 ? info.GetArg(1) : null,
                _progression.GetSessionBySlot(p.Slot)?.CurrentRaceKey);
            if (!string.IsNullOrWhiteSpace(key)) StartSkillPreview(p, key);
        });
        AddCommand("css_rifttest", "Compare stock and Workshop particles in front of you", (p, info) =>
        {
            if (p == null || !_updater.IsRootAdmin(p)) return;
            if (info.ArgCount > 1 && info.GetArg(1).Equals("shake", StringComparison.OrdinalIgnoreCase))
            {
                if (!p.PawnIsAlive) info.ReplyToCommand("[WCS2] Run the shake test while alive.");
                else info.ReplyToCommand(_effects.TrySendShake(p, 10, 14, .9f)
                    ? "[WCS2] Sent a 0.9s Belly Stomp shake to you only."
                    : "[WCS2] Shake failed. Check the server log.");
                return;
            }
            if (!_effects.RiftPrecached)
            {
                info.ReplyToCommand("[WCS2] Human Rift not precached. Check mm_extra_addons and restart CS2.");
                return;
            }
            if (!PlayerStateManager.TryGetAlivePawn(p, out var pawn) || pawn.AbsOrigin is not { } origin)
            {
                info.ReplyToCommand("[WCS2] Run this test while alive in an open area.");
                return;
            }
            float yaw = pawn.EyeAngles.Y * (MathF.PI / 180f);
            var (sin, cos) = MathF.SinCos(yaw);
            Vector Offset(float left) => new(origin.X + 128 * cos - left * sin,
                origin.Y + 128 * sin + left * cos, origin.Z + 48);
            if (info.ArgCount > 1)
            {
                string key = info.GetArg(1);
                Vector Spot(float left, float up = 0) => new(origin.X + 128 * cos - left * sin,
                    origin.Y + 128 * sin + left * cos, origin.Z + up);
                if (key.Equals("teleport", StringComparison.OrdinalIgnoreCase))
                {
                    if (_effects.TryHumanRift(Spot(60), Spot(-60))) _effects.EmitSound(p, HumanRift.Sound);
                    return;
                }
                if (!SkillEffects.TrySelect(key, out var fx))
                {
                    foreach (var group in Enum.GetNames<SkillFx>().Prepend("Teleport").Prepend("Shake").Chunk(9))
                        info.ReplyToCommand("[WCS2] !rifttest " + string.Join(" | ", group).ToLowerInvariant());
                    return;
                }
                if (!_effects.SkillFxPrecached)
                {
                    info.ReplyToCommand("[WCS2] Skill effects were not precached. Restart CS2 and reconnect.");
                    return;
                }
                switch (fx)
                {
                    case SkillFx.Vortex:
                        float seconds = 2f;
                        if (info.ArgCount > 2 && !PluginCommandLogic.TryParseVortexSeconds(info.GetArg(2), out seconds))
                        {
                            info.ReplyToCommand("[WCS2] !rifttest vortex [seconds, 0.25 to 5]");
                            return;
                        }
                        _effects.PreviewVortex(Spot(0), p, seconds);
                        break;
                    case SkillFx.Locust:
                    case SkillFx.Mana:
                    case SkillFx.Bolt:
                    case SkillFx.Reflect:
                        _effects.PlaySkillFx(fx, Spot(70), p, Spot(-70));
                        break;
                    case SkillFx.Soul:
                    case SkillFx.Blood:
                        _effects.PlaySkillFx(fx, Spot(70, 38), p, Spot(-70, 38));
                        break;
                    case SkillFx.Rewind:
                        _effects.PlaySkillFx(fx, Spot(72), p, history: [Spot(48), Spot(24, 10), Spot(0, 15), Spot(-24, 10), Spot(-48), Spot(-72)]);
                        break;
                    case SkillFx.Swap:
                        _effects.PlaySkillFx(fx, Spot(60), p);
                        _effects.PlaySkillFx(fx, Spot(-60));
                        break;
                    default:
                        _effects.PlaySkillFx(fx, Spot(0, fx == SkillFx.Strike ? 42 : 0), p);
                        break;
                }
                info.ReplyToCommand($"[WCS2] Requested {fx} preview.");
                return;
            }
            _effects.TrySpawnBurst(Offset(56), HumanRift.DepartureGlow, out string stock);
            _effects.TrySpawnBurst(Offset(-56), HumanRift.Arrive, out string custom);
            info.ReplyToCommand($"[WCS2] Left (CS2): {stock} | Right (Human Rift): {custom}");
        });
        AddCommand("wcs_hud_status", "Check the Skill HUD layout", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p)) return;
            if (!_hudFailed) _skillHud.Start();
            if (info.ArgCount > 1 && _registry.GetRace(info.GetArg(1)) is { } selected)
            {
                var demo = Hud.SkillBarState.Demo(selected, 12);
                info.ReplyToCommand($"[WCS2] {demo.RaceName}: " + string.Join(", ", demo.Slots.Select(x => $"{x.Name} ({x.Icon})")));
            }
            info.ReplyToCommand($"[WCS2] Skill effects precache requested={_effects.SkillFxPrecached}");
            info.ReplyToCommand($"[WCS2] Human Rift precache requested={_effects.RiftPrecached}");
            info.ReplyToCommand($"[WCS2] HUD races={_registry.Races.Count(r => r.Skills.Count > 0)} skills={_registry.Races.Sum(r => r.Skills.Count)}");
            _panorama.Start();
            info.ReplyToCommand($"[WCS2] Skills ready={_panorama.Ready} open={_panorama.OpenCount} clicks={_panorama.Clicks}");
            info.ReplyToCommand($"[WCS2] Requests={_demoRequests} frames={_demoFrames} failed={_hudFailed}");
            info.ReplyToCommand($"[WCS2] Custom player models enabled={_config.CustomPlayerModelsEnabled} {_models.Status}");
            info.ReplyToCommand($"[WCS2] {_models.Detail}");
            if (_config.CustomPlayerModelsEnabled) info.ReplyToCommand($"[WCS2] {_models.Advice}");
            info.ReplyToCommand($"[WCS2] Skill HUD ready={_skillHud.Ready}, layout={Hud.SkillHud.Layout}");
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
            AddTimer(3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
        }

        _telemetry.Start();

        _registry.ValidateAgainstEngine(_engine.RegisteredPrimitives, _engine.RegisteredHandlers);

        Logger.LogInformation("[WCS2] Loaded cleanly: {Races} races, {Items} items, {Prims} primitives, {Handlers} custom handlers.",
            _registry.Races.Count, _registry.Items.Count, _engine.RegisteredPrimitives.Count, _engine.RegisteredHandlers.Count);
    }

    public override void Unload(bool hotReload)
    {
        // Flip unload guards first so pending NextFrame/timer callbacks exit before services are torn down
        _unloaded = true;
        _panorama?.Dispose();
        _damageNumbers.Clear();
        _skillHud.Dispose();
        _progression?.MarkUnloaded();
        _teleport?.MarkUnloaded();
        try { _restedXpTimer?.Kill(); } catch { }
        _restedXpTimer = null;
        try { _saveTimer?.Kill(); } catch { }
        _saveTimer = null;
        try { _botAbilityTimer?.Kill(); } catch { }
        _botAbilityTimer = null;
        try { _xpMultiplierTimer?.Kill(); } catch { }
        _xpMultiplierTimer = null;
        ClearAllPoisonSmokes();
        _teleportedDecoys.Clear();

        // Release native hooks and background resources before restoring online players
        try { VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnCanAcquire, HookMode.Pre); } catch { }
        try { UnhookUserMessage(118, OnPrestigeChat, HookMode.Pre); } catch { }
        try { UnhookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre); } catch { }
        _telemetry?.Dispose();
        StripChallengeTagsFromSvTags();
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
                    _models.Apply(p, null, false, _config, Logger);
                    _state.ResetTransientState(p, isDisconnect: false);
                    _weapons.ClearRestrictions(p);
                }
            }

            _progression.SaveAllDirty();
        }
        _models.Reset();
        _raceStats?.Flush();

        // Synchronously drain queued SQLite writes before closing the connection
        if (_repo != null)
        {
            try { _repo.FlushAsync().GetAwaiter().GetResult(); } catch { }
            _repo.Dispose();
        }
    }

    // --- Engine Listeners ---

    // WCS-33: while dead/spectating, show the observed player's race, level and prestige once
    // per target change (default on, opt-out in !settings). Throttled to ~2 checks/sec; the
    // signature is only recorded when actually shown, so an open menu defers instead of eating it.
    private void CheckSpectatorInfo()
    {
        if (++_spectatorCheckTick < 32) return;
        _spectatorCheckTick = 0;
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
                _lastSpectatorInfoBySlot.Remove(slot);
                continue;
            }

            var targetPawn = player.ObserverPawn?.Value?.ObserverServices?.ObserverTarget.Value as CCSPlayerPawn;
            var target = targetPawn?.Controller?.Value?.As<CCSPlayerController>();
            bool hasValidTarget = target != null && target.IsValid && target.Slot != slot && target.PawnIsAlive;
            bool menuOpen = hasValidTarget
                && (_panorama.IsOpen(player.Slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(player) != null);
            bool? clearOrDefer = PluginEventLogic.SpectatorInfoClearOrDefer(
                hasValidTarget, target?.IsBot ?? false, menuOpen);
            if (clearOrDefer != null)
            {
                if (clearOrDefer.Value)
                    _lastSpectatorInfoBySlot.Remove(slot);
                continue;
            }

            var targetSession = _progression.GetTypedSession(target);
            if (targetSession == null) continue;
            string raceName = _registry.GetRace(targetSession.CurrentRaceKey)?.Name ?? targetSession.CurrentRaceKey;
            string signature = PluginEventLogic.SpectatorSignature(
                target!.Slot, targetSession.CurrentRaceKey, targetSession.RaceLevel, targetSession.CurrentRacePrestige);
            if (_lastSpectatorInfoBySlot.TryGetValue(slot, out string? last) && last == signature)
                continue;
            _lastSpectatorInfoBySlot[slot] = signature;
            _effects.PrintChat(player, ProgressionService.FormatSpectatorInfo(
                target!.PlayerName ?? "?", raceName, targetSession.RaceLevel, targetSession.CurrentRacePrestige));
        }
    }

    private void RegisterListeners()
    {
        // Precache disguise models and skill/fireball particles so clients never render missing-asset errors
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            _models.Precache(path => manifest.AddResource(path), Logger);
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
            manifest.AddResource(HumanRift.DepartureGlow);
            manifest.AddResource("particles/explosions_fx/explosion_smokegrenade_distort.vpcf");
            manifest.AddResource("particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf");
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
        });

        // Core per-frame, combat pre-damage, visibility filtering, and footstep audio suppression hooks
        RegisterListener<Listeners.OnTick>(() =>
        {
            _state.OnTick();
            CheckInspectUltimate();
            _damageNumbers.Tick(_config.DamageNumbersEnabled);
            CheckSpectatorInfo();
        });

        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);

        RegisterListener<Listeners.CheckTransmit>(OnCheckTransmit);
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _effects.RiftPrecached = false;
            _effects.SkillFxPrecached = false;
            _damageNumbers.Clear();
        });
        RegisterListener<Listeners.OnClientDisconnect>(slot => _damageNumbers.Clear(slot));
        RegisterEventHandler<EventPlayerHurt>((ev, _) =>
        {
            if (_config.DamageNumbersEnabled && !_combat.IsApplyingSkillDamage) _damageNumbers.Show(ev, _config.DamageNumbersSize, Logger);
            return HookResult.Continue;
        });

        HookUserMessage(118, OnPrestigeChat, HookMode.Pre);
        HookUserMessage(208, OnFootstepSoundMessage, HookMode.Pre);

        RegisterListener<Listeners.OnEntitySpawned>(OnEntitySpawned);

        // Reset all map-scoped entities, caches, and timers across map transitions
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _matchPanelVisible = false;
            _traceGeneration++;
            _traceVerifiedThisMap = false;
            _traceVerifyScheduled = false;
            _processedFireballs.Clear();
            _activeFireballThrows.Clear();
            ClearAllPoisonSmokes();
            _teleportedDecoys.Clear();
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
            foreach (var delay in new[] { 2f, 10f, 30f, 90f })
                AddTimer(delay, () =>
                {
                    if (!_unloaded) _models.CheckAfterStart(Logger, retry: delay == 10f, report: delay >= 10f);
                }, TimerFlags.STOP_ON_MAPCHANGE);
            // Re-apply after server.cfg / gamemode_*.cfg executes on map start
            AddTimer(3.0f, EnsureServerTag, TimerFlags.STOP_ON_MAPCHANGE);
        });

        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _processedFireballs.Clear();
            _activeFireballThrows.Clear();
            ClearAllPoisonSmokes();
            _teleportedDecoys.Clear();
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
        });

        // Slot-based disconnect fallback in case EventPlayerDisconnect fires after controller invalidation or is skipped
        RegisterListener<Listeners.OnClientDisconnect>(slot =>
        {
            _models.Forget(slot);
            _activeFireballThrows.Remove(slot);
            var existingSession = _progression.GetSessionBySlot(slot);
            ulong steamId = existingSession?.SteamId ?? 0UL;
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p != null && p.IsValid)
            {
                if (steamId == 0UL) steamId = p.SteamID;
                var session = _progression.GetTypedSession(p) ?? existingSession;
                if (session != null) _engine.CleanupPlayer(p, session, isDisconnect: true);
            }
            if (steamId > 0UL)
            {
                _menus.ClearPlayerState(steamId);
                _shop.OnPlayerDisconnect(steamId);
            }
            _multikills?.Leave(slot);
            _state.ResetTransientStateBySlot(slot);
            _weapons.ClearRestrictionsBySlot(slot);
            _progression.OnPlayerDisconnectBySlot(slot);
        });
    }

    // --- Game Events ---

    private void RegisterGameEvents()
    {
        // Connection, disconnect, and team-change session lifecycle hooks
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
                _multikills?.Leave(player.Slot);
                _activeFireballThrows.Remove(player.Slot);
                var session = _progression.GetTypedSession(player);
                ulong steamId = session?.SteamId ?? player.SteamID;
                if (session != null) _engine.CleanupPlayer(player, session, isDisconnect: true);
                if (steamId > 0UL)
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

        RegisterEventHandler<EventPlayerTeam>((ev, _) =>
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
                if (!player.IsBot && (ev.Team == (int)CsTeam.Terrorist || ev.Team == (int)CsTeam.CounterTerrorist))
                {
                    int slot = player.Slot;
                    ulong steamId = player.SteamID;
                    AddTimer(1.5f, () =>
                    {
                        if (_unloaded) return;
                        var p = Utilities.GetPlayerFromSlot(slot);
                        if (p != null && p.IsValid && !p.IsBot && p.SteamID == steamId)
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

            if (!player.IsBot && !player.IsHLTV) _multikills?.Join(player.Slot, player.Team);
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
                if (!session.IsBot && !session.IsLoaded)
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
                if (!session.IsBot)
                    _raceStats.RecordPick(race.Key);

                // WCS-96: remember first spawn race of the round for the team diversity bonus
                if (!session.IsBot && _config.TeamDiversityBonus)
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    _progression.RecordSpawnRaceForDiversity(p!, race.Key, race.Enabled, isWarmup);
                }

                UpdateRewindTracking(p!, session, race);

                // Apply race weapon restrictions
                switch (PluginEventLogic.RestrictionMode(race.AllowedWeapons.Count, race.RestrictedWeapons.Count))
                {
                    case WeaponRestrictionMode.Allowlist:
                        _weapons.RestrictAllExcept(p!, race.AllowedWeapons);
                        break;
                    case WeaponRestrictionMode.Blocklist:
                        _weapons.RestrictWeapons(p!, race.RestrictedWeapons);
                        break;
                }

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
                            if (_unloaded || _roundGeneration != expectedRound) return;
                            var live = Utilities.GetPlayerFromSlot(slot);
                            if (!PluginEventLogic.IsSameHuman(spawnSteamId, live != null, live?.IsValid ?? false, live?.IsBot ?? true, live?.SteamID ?? 0UL) || !live!.PawnIsAlive)
                                return;
                            if (live.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist))
                                return;

                            var liveSession = _progression.GetTypedSession(live);
                            if (liveSession == null || !liveSession.IsLoaded || !liveSession.ShopAutoBuyEnabled || liveSession.LastPurchasedItems.Count == 0)
                                return;

                            _shop.TryRebuy(live, isAutoBuy: true);
                        }, repeat: false, tag: "shop_auto_buy");
                    }
                    if (ProgressionService.ShouldShowSpawnText(_config.SpawnText, session.SpawnTextEnabled, session.TotalLevel, _config.SpawnTextDisableLevel))
                    {
                        _effects.PrintChat(p!, $"Playing {ChatColors.Green}{race.Name}{ChatColors.Default} (Lvl {session.RaceLevel}). Type {ChatColors.Yellow}!wcs{ChatColors.Default} for menu.");
                    }
                }
            });

            return HookResult.Continue;
        });

        var syntheticDeaths = new HashSet<int>();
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

        RegisterEventHandler<EventPlayerDeath>((ev, _) =>
        {
            var victim = ev.Userid;
            var attacker = ev.Attacker;
            var assister = ev.Assister;

            bool syntheticKill = victim is { IsValid: true } && syntheticDeaths.Remove(victim.Slot);

            // Victim death handling: record death origin for resurrection skills, run death triggers, and clear transient state
            if (victim != null && victim.IsValid)
            {
                _activeFireballThrows.Remove(victim.Slot);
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

                if (attacker != null && PluginEventLogic.ShouldScheduleKillRecap(
                        _config.KillRecapEnabled, vSession != null, vSession?.KillRecapEnabled ?? false,
                        victim.IsBot, attacker.IsValid, attacker.Slot, victim.Slot))
                {
                    ScheduleKillRecapToast(victim, attacker, ev.Weapon ?? string.Empty, ev.Headshot, wcsBonusDmg, totalAttackerDmg, lastSkillSource);
                }
            }

            if (victim is { IsValid: true }) TrackMultikill(attacker, victim);

            // Killer XP and on-kill skill triggers (respecting FFA toggle and excluding suicides)
            if (attacker != null && victim != null && PluginEventLogic.ShouldCreditKill(
                    attacker.IsValid, victim.IsValid, attacker.Slot, victim.Slot,
                    _config.FfaEnabled, attacker.Team, victim.Team))
            {
                // Balance stats: human-vs-human only; bots, suicides and world deaths never reach this gate
                if (!attacker.IsBot && !victim.IsBot)
                {
                    _raceStats.RecordKill(_progression.GetTypedSession(attacker)?.CurrentRaceKey);
                    _raceStats.RecordDeath(_progression.GetTypedSession(victim)?.CurrentRaceKey);
                    _progression.GetTypedSession(attacker)?.MapSession.RecordKill();
                    _progression.GetTypedSession(victim)?.MapSession.RecordDeath();

                    if (_config.DailyQuestXp > 0)
                    {
                        bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                            .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                        if (ev.Headshot)
                            _progression.RecordDailyQuestEvent(attacker, DailyQuestEvent.HeadshotKill, isWarmup);
                        if (WeaponService.IsKnifeName(ev.Weapon))
                            _progression.RecordDailyQuestEvent(attacker, DailyQuestEvent.KnifeKill, isWarmup);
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
                if (_config.PredictionXp > 0 && !victim.IsBot)
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    // Print concise chat hint (never collides with the HTML Kill Recap toast; delayed if recap is active)
                    bool waitForRecap = _config.KillRecapEnabled && (_progression.GetTypedSession(victim)?.KillRecapEnabled ?? false);
                    if (waitForRecap)
                    {
                        int vSlot = victim.Slot;
                        ulong vSteamId = victim.SteamID;
                        int capturedGen = _roundGeneration;
                        AddTimer(Hud.ToastState.Duration(_progression.GetTypedSession(victim)?.KillRecapSeconds ?? 7) + 0.5f, () =>
                        {
                            if (_unloaded || capturedGen != _roundGeneration) return;
                            var live = Utilities.GetPlayerFromSlot(vSlot);
                            if (PluginEventLogic.IsSameHuman(vSteamId, live != null, live?.IsValid ?? false, live?.IsBot ?? true, live?.SteamID ?? 0UL) && !live!.PawnIsAlive)
                                _progression.MaybeHintPredictionOnDeath(live, isWarmup);
                        }, TimerFlags.STOP_ON_MAPCHANGE);
                    }
                    else
                    {
                        _progression.MaybeHintPredictionOnDeath(victim, isWarmup);
                    }
                }
            }

            if (assister != null && victim != null && PluginEventLogic.ShouldAwardAssist(
                    assister.IsValid, victim.IsValid, assister.Slot, victim.Slot, _config.AssistXp,
                    _config.FfaEnabled, assister.Team, victim.Team))
            {
                _progression.GiveXp(assister, _config.AssistXp, "assist");
            }

            if (assister != null && victim != null && PluginEventLogic.ShouldRecordDailyQuestAssist(
                    _config.DailyQuestXp,
                    assister.IsValid, assister.IsBot, victim.IsValid, victim.IsBot,
                    assister.Slot, victim.Slot,
                    _config.FfaEnabled, assister.Team, victim.Team))
            {
                bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                    .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                _progression.RecordDailyQuestEvent(assister, DailyQuestEvent.Assist, isWarmup);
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
                if (_state.IsSpiritWalking(player.Slot) && _state.ShouldBreakSpiritWalkOnAttack(player.Slot))
                {
                    _state.CancelSpiritWalk(player);
                    _effects.PrintChat(player, $"{ChatColors.LightBlue}Spirit Walk{ChatColors.Default} ended!");
                }

                _state.OnWeaponFire(player);

                // Roll infinite-ammo clip refund for firearms (excluding melee, throwables, utility, and taser)
                float infChance = _state.GetInfiniteAmmoChance(player.Slot);
                if (infChance > 0f && PlayerStateManager.TryGetAlivePawn(player, out var firePawn))
                {
                    if (InfiniteAmmoLogic.RollRefund(infChance, _rng.NextDouble()))
                    {
                        var weapon = firePawn.WeaponServices?.ActiveWeapon?.Value;
                        if (weapon != null && weapon.IsValid)
                        {
                            if (!InfiniteAmmoLogic.IsExcludedWeapon(weapon.DesignerName))
                            {
                                int maxClip = weapon.VData?.MaxClip1 ?? 0;
                                if (InfiniteAmmoLogic.ShouldRefundClip(maxClip, weapon.Clip1))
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

        // Re-sync invisibility alpha on newly picked-up/equipped weapons and refresh Reincarnation weapon snapshots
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
            {
                _state.ReapplyRenderState(player);
                if (_state.IsHexKnifeOnly(player.Slot))
                {
                    string equipped = !string.IsNullOrEmpty(ev.Item)
                        ? ev.Item
                        : player.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName ?? string.Empty;
                    if (!WeaponService.IsKnifeName(equipped))
                    {
                        int slot = player.Slot;
                        Server.NextFrame(() =>
                        {
                            if (_unloaded) return;
                            var p = Utilities.GetPlayerFromSlot(slot);
                            if (p != null && p.IsValid && !p.IsBot && p.PawnIsAlive && _state.IsHexKnifeOnly(p.Slot))
                                p.ExecuteClientCommand("slot3");
                        });
                    }
                }
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventCsWinPanelMatch>((_, _) =>
        {
            _matchPanelVisible = true;
            DrawSkillHud();
            return HookResult.Continue;
        });

        RegisterEventHandler<EventRoundStart>((ev, _) =>
        {
            _matchPanelVisible = false;
            _damageNumbers.Clear();
            _roundGeneration++;
            _skillHud.ClearToasts();
            _progression.OnRoundStart();
            _multikills = _config.MultikillXp > 0 ? new MultikillTracker() : null;
            if (_multikills != null)
                foreach (var p in Utilities.GetPlayers())
                    if (p.IsValid && !p.IsBot && !p.IsHLTV && p.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist)
                        _multikills.Join(p.Slot, p.Team);
            _processedFireballs.Clear();
            _activeFireballThrows.Clear();
            ClearAllPoisonSmokes();
            _teleportedDecoys.Clear();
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
                AddTimer(1.2f, () =>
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
                        if (p == null || !PluginEventLogic.ShouldShowRoundStartQuestToast(
                                p.IsValid, p.IsBot, p.IsHLTV,
                                p.Connected == PlayerConnectedState.Connected, p.Team, menuOpen))
                            continue;

                        string? html = _progression.BuildRoundStartQuestToastHtml(p);
                        if (!string.IsNullOrEmpty(html))
                        {
                            var lines = Hud.ToastState.Plain(html).Split('\n', 2);
                            if (lines.Length != 2 || !ShowToast(p, lines[0].Replace("DAILY QUEST", "Daily Quest"), lines[1], 5))
                                p.PrintToCenterHtml(html, 5);
                        }
                    }
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventRoundEnd>((ev, _) =>
        {
            _damageNumbers.Clear();
            _roundGeneration++;
            _multikills = null;
            _engine.OnRoundEnd();
            CsTeam winner = (CsTeam)ev.Winner;
            bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
            bool awardComeback = _teamStreaks.RecordRoundResult(
                (int)winner,
                _config.ComebackAfterLosses,
                _config.FfaEnabled,
                isWarmup,
                out int comebackTeam,
                out int comebackStreak) && _config.ComebackXp > 0;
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
                    _progression.GiveXp(p, _config.ComebackXp, $"comeback bonus ({comebackStreak}L streak)", applyEventMultiplier: false, enforceMinPlayers: true);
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
        RegisterEventHandler<EventGrenadeThrown>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;

            var grenadeKind = FireballLogic.ClassifyWeapon(ev.Weapon);
            if (grenadeKind == GrenadeKind.Other)
                return HookResult.Continue;

            bool isExcluded = FireballLogic.IsExcludedThrow(grenadeKind, cfg.IncludeIncendiary);
            float now = Server.CurrentTime;
            if (!_activeFireballThrows.TryGetValue(player.Slot, out var throws))
            {
                throws = new List<TrackedFireballThrow>(4);
                _activeFireballThrows[player.Slot] = throws;
            }
            else
            {
                // Prune smoke-extinguished / expired projectiles so they never desync subsequent throws
                var prune = FireballLogic.IndicesToPruneOnThrow(throws.Select(SnapshotThrow).ToList(), now);
                for (int i = prune.Count - 1; i >= 0; i--)
                    throws.RemoveAt(prune[i]);
            }

            var tracked = new TrackedFireballThrow
            {
                IsExcluded = isExcluded,
                ThrownAt = now
            };
            throws.Add(tracked);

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
                        if (ent != null)
                            projectileCandidates.Add(ent);
                int selectedProjectile = FireballLogic.SelectProjectileIndex(
                    projectileCandidates.Select(ent => new FireballProjectileCandidate(
                        (int)ent.Index, ent.EntityHandle.Raw,
                        ent.Thrower?.Value is { } thrower ? (int)thrower.Index : null,
                        ent.IsValid)).ToList(),
                    _processedFireballs, (int)pawn.Index);
                CMolotovProjectile? molotov = selectedProjectile >= 0
                    ? projectileCandidates[selectedProjectile]
                    : null;

                if (molotov == null || !molotov.IsValid) return;
                uint molotovHandle = molotov.EntityHandle.Raw;
                _processedFireballs.Add(molotovHandle);
                tracked.HandleRaw = molotovHandle;
                tracked.Entity = molotov;

                if (tracked.IsExcluded) return;

                // Override launch vector from eye position along aim direction when custom fireball speed is configured
                if (activeCfg.LaunchSpeed > 0f && pawn.AbsOrigin is { } pawnOrigin)
                {
                    float eyeZ = pawn.CameraServices?.OldPlayerViewOffsetZ > 0f
                        ? pawn.CameraServices.OldPlayerViewOffsetZ
                        : 64f;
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

        // Explosive molotov / fireball detonation: match back to tracked throw, deal radial falloff damage, and spawn impact VFX
        RegisterEventHandler<EventMolotovDetonate>((ev, _) =>
        {
            var player = ev.Userid;
            if (player == null || !player.IsValid) return HookResult.Continue;
            if (!_state.TryGetExplosiveMolotov(player.Slot, out var cfg)) return HookResult.Continue;

            bool throwExcluded = false;
            if (_activeFireballThrows.TryGetValue(player.Slot, out var throws) && throws.Count > 0)
            {
                var match = FireballLogic.MatchDetonation(
                    throws.Select(SnapshotThrow).ToList(), Server.CurrentTime,
                    new Vector3(ev.X, ev.Y, ev.Z));
                throwExcluded = match.IsExcluded;
                // Drop expired throws and the matched one (descending keeps indices valid)
                var remove = match.ExpiredIndices
                    .Concat(match.Index >= 0 ? [match.Index] : Array.Empty<int>())
                    .OrderByDescending(i => i);
                foreach (int i in remove)
                    throws.RemoveAt(i);
            }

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
        RegisterEventHandler<EventSmokegrenadeDetonate>((ev, _) =>
        {
            int entityId = ev.Entityid;
            if (!_pendingPoisonSmokes.Remove(entityId, out var pending))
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
            float expiresAt = Server.CurrentTime + cfg.MaxCloudDuration;

            var (toxR, toxG, toxB) = PoisonSmokeLogic.ClampColor(cfg.ColorR, cfg.ColorG, cfg.ColorB);
            var toxicColor = Color.FromArgb(210, toxR, toxG, toxB);
            _effects.DrawShockwave(
                center,
                35f,
                MathF.Min(cfg.Radius, 220f),
                toxicColor,
                waves: 2,
                waveInterval: 0.14f,
                ringLife: 0.45f,
                width: 2.5f,
                zOffset: 12f);

            StopPoisonCloud(entityId);
            _activePoisonClouds[entityId] = AddTimer(
                cfg.Interval,
                () => TickPoisonCloud(entityId, center, pending, expiresAt),
                TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);

            return HookResult.Continue;
        });

        RegisterEventHandler<EventSmokegrenadeExpired>((ev, _) =>
        {
            int entityId = ev.Entityid;
            StopPoisonCloud(entityId);
            _pendingPoisonSmokes.Remove(entityId);
            return HookResult.Continue;
        });

        // Decoy teleportation: trigger on decoy landing (default) or detonation, deduplicated per entity
        RegisterEventHandler<EventDecoyStarted>((ev, _) =>
        {
            HandleDecoyTeleport(ev.Userid, ev.Entityid, ev.X, ev.Y, ev.Z, isDetonate: false);
            return HookResult.Continue;
        });

        RegisterEventHandler<EventDecoyDetonate>((ev, _) =>
        {
            HandleDecoyTeleport(ev.Userid, ev.Entityid, ev.X, ev.Y, ev.Z, isDetonate: true);
            return HookResult.Continue;
        });

        // Objective XP awards (bomb plant/detonation/defuse and hostage rescue)
        RegisterEventHandler<EventBombPlanted>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid)
            {
                if (_config.BombPlantXp > 0)
                    _progression.GiveXp(ev.Userid, _config.BombPlantXp, "planting the bomb");
                if (_config.DailyQuestXp > 0)
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    _progression.RecordDailyQuestEvent(ev.Userid, DailyQuestEvent.ObjectivePlantOrDefuse, isWarmup);
                }
            }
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
            if (ev.Userid != null && ev.Userid.IsValid)
            {
                if (_config.BombDefuseXp > 0)
                    _progression.GiveXp(ev.Userid, _config.BombDefuseXp, "defusing the bomb");
                if (_config.DailyQuestXp > 0)
                {
                    bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                        .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
                    _progression.RecordDailyQuestEvent(ev.Userid, DailyQuestEvent.ObjectivePlantOrDefuse, isWarmup);
                }
            }
            return HookResult.Continue;
        });

        RegisterEventHandler<EventHostageRescued>((ev, _) =>
        {
            if (ev.Userid != null && ev.Userid.IsValid && _config.HostageRescueXp > 0)
                _progression.GiveXp(ev.Userid, _config.HostageRescueXp, "rescuing a hostage");
            return HookResult.Continue;
        });

        // Opt-in round MVP XP (WCS-86): CS2 fires round_mvp once per round for its
        // picked MVP; award through the same GiveXp path as the objective awards
        // (event multiplier, min_players_for_xp and bot handling included).
        RegisterEventHandler<EventRoundMvp>((ev, _) =>
        {
            bool isWarmup = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules?.WarmupPeriod ?? false;
            if (MvpXpHelper.ShouldAward(_config.MvpXp, isWarmup, ev.Userid != null && ev.Userid.IsValid))
                _progression.GiveXp(ev.Userid!, _config.MvpXp, "round MVP");
            return HookResult.Continue;
        });
    }

    // --- Poison Smoke Tracking & Cloud Ticks ---

    // Engine-free view of a tracked throw for FireballLogic correlation
    private static FireballThrowSnapshot SnapshotThrow(TrackedFireballThrow t)
        => new(t.IsExcluded, t.ThrownAt, t.HandleRaw,
            t.Entity != null,
            t.Entity?.IsValid ?? false,
            t.Entity is { IsValid: true } ent && ent.AbsOrigin is { } pos
                ? new Vector3(pos.X, pos.Y, pos.Z)
                : null);

    private void OnEntitySpawned(CEntityInstance entity)
    {
        if (_unloaded || entity == null || !entity.IsValid) return;
        if (!string.Equals(entity.DesignerName, "smokegrenade_projectile", StringComparison.Ordinal))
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
            PruneStalePendingPoisonSmokes(now);
            _pendingPoisonSmokes[(int)smoke.Index] = new PendingPoisonSmoke(
                owner.Slot,
                owner.SteamID,
                owner.IsBot,
                owner.Team,
                cfg,
                now);
        });
    }

    private void TickPoisonCloud(int entityId, Vector center, PendingPoisonSmoke pending, float expiresAt)
    {
        if (_unloaded || Server.CurrentTime >= expiresAt)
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
                _state.SetSpeedMultiplier(target, "poison_smoke", PoisonSmokeLogic.SlowMultiplier(cfg.SlowAmount), cfg.Interval + 0.15f);
        }
    }

    private void StopPoisonCloud(int entityId)
    {
        if (_activePoisonClouds.Remove(entityId, out var timer))
        {
            try { timer.Kill(); } catch { }
        }
    }

    private void PruneStalePendingPoisonSmokes(float now)
    {
        if (_pendingPoisonSmokes.Count == 0) return;
        var keys = _pendingPoisonSmokes.Keys.ToList();
        var stale = PoisonSmokeLogic.StalePendingIndices(
            keys.Select(k => _pendingPoisonSmokes[k].ThrownAt).ToList(), now);
        foreach (int i in stale)
            _pendingPoisonSmokes.Remove(keys[i]);
    }

    private void ClearAllPoisonSmokes()
    {
        foreach (var timer in _activePoisonClouds.Values)
        {
            try { timer.Kill(); } catch { }
        }
        _activePoisonClouds.Clear();
        _pendingPoisonSmokes.Clear();
    }

    private static CCSPlayerController? ResolvePlayerByIdentity(int slot, ulong steamId, bool isBot)
    {
        if (slot < 0) return null;
        var candidate = Utilities.GetPlayerFromSlot(slot);
        if (candidate == null || !candidate.IsValid || candidate.Connected != PlayerConnectedState.Connected)
            return null;
        if (candidate.IsBot != isBot)
            return null;
        if (!isBot && candidate.SteamID != steamId)
            return null;
        return candidate;
    }

    private void HandleDecoyTeleport(CCSPlayerController? player, int entityId, float x, float y, float z, bool isDetonate)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (!_state.TryGetDecoyTeleport(player!.Slot, out var cfg)) return;
        if (cfg.OnDetonate != isDetonate) return;
        if (entityId <= 0 || !_teleportedDecoys.Add(entityId)) return;

        var oldPos = pawn.AbsOrigin;
        if (oldPos == null) return;

        var startSnapshot = new Vector(oldPos.X, oldPos.Y, oldPos.Z);
        var destPos = DecoyLogic.Destination(x, y, z);
        var dest = new Vector(destPos.X, destPos.Y, destPos.Z);

        if (!DecoyLogic.IsWithinMaxDistance(
                new Vector3(startSnapshot.X, startSnapshot.Y, startSnapshot.Z), x, y, z, cfg.MaxDistance))
        {
            _effects.PrintChat(player, $"Decoy is too far to teleport (max {cfg.MaxDistance:F0} units).");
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
                if (decoyEnt != null && decoyEnt.IsValid
                    && string.Equals(decoyEnt.DesignerName, "decoy_projectile", StringComparison.OrdinalIgnoreCase))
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
            if (attackerEnt is CCSPlayerPawn existingAttPawn)
            {
                attacker = existingAttPawn.OriginalController?.Value;
            }
            else if (attackerEnt is CCSPlayerController existingAttCtrl)
            {
                attacker = existingAttCtrl;
            }
            else if (attackerEnt.DesignerName == "player")
            {
                var attPawn = new CCSPlayerPawn(attackerEnt.Handle);
                attacker = attPawn.OriginalController?.Value;
            }
            else if (attackerEnt.DesignerName == "cs_player_controller")
            {
                attacker = new CCSPlayerController(attackerEnt.Handle);
            }
        }

        bool isPvp = attacker != null && DamagePipelineLogic.IsPvp(
            attacker.IsValid, attacker == victim, attacker.Slot, victim.Slot,
            _config.FfaEnabled, attacker.TeamNum, victim.TeamNum);
        if (!isPvp) return HookResult.Continue;

        // 3c. Finite headshot-block charges (e.g. Helm of Excellence) — only consumed on actual PvP enemy hits
        if (isHeadshot && info.Damage > 0f && _state.TryConsumeHeadshotBlock(victim))
        {
            info.Damage = 0f;
            _effects.PlayNotificationSound(victim, "Player.DamageHeadShotArmor.Victim");
            _effects.PrintChat(victim, $"{ChatColors.Gold}Helm of Excellence{ChatColors.Default} blocked a headshot!");
            return HookResult.Handled;
        }

        // Hex knife-only enforcement: block non-melee attacks while hexed and force knife slot
        if (_state.IsHexKnifeOnly(attacker!.Slot))
        {
            string attWeapon = info.Ability?.Value?.DesignerName
                ?? info.Inflictor?.Value?.DesignerName
                ?? attacker.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName
                ?? string.Empty;
            bool isAllowedMelee = DamagePipelineLogic.IsAllowedHexMelee(attWeapon);
            if (!isAllowedMelee)
            {
                info.Damage = 0f;
                if (!attacker.IsBot)
                    attacker.ExecuteClientCommand("slot3");
                return HookResult.Handled;
            }
        }

        // Spirit Walk break-on-attack (covers melee/grenade hits that do not trigger EventWeaponFire)
        if (_state.IsSpiritWalking(attacker.Slot) && _state.ShouldBreakSpiritWalkOnAttack(attacker.Slot))
        {
            _state.CancelSpiritWalk(attacker);
            _effects.PrintChat(attacker, $"{ChatColors.LightBlue}Spirit Walk{ChatColors.Default} ended!");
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
            ? (info.Ability?.Value?.DesignerName
               ?? info.Inflictor?.Value?.DesignerName
               ?? attacker!.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value?.DesignerName
               ?? string.Empty)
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
            if (estimatedHpDamage >= victimPawn.Health)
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

        if (attacker != null && attacker.IsValid && attacker.Slot != victim.Slot && info.Damage > 0.5f)
        {
            _state.RecordTotalDamageDealt(victim.Slot, attacker.Slot, info.Damage);
        }

        if (pipeline.WcsBonusDamage > 0.5f && attacker != null && attacker.IsValid)
        {
            var attSession = _progression.GetTypedSession(attacker);
            var attRace = attSession != null ? _registry.GetRace(attSession.CurrentRaceKey) : null;
            string sourceLabel = !string.IsNullOrWhiteSpace(attRace?.Name) ? $"{attRace.Name} Bonus" : "WCS Bonus";
            _state.RecordWcsDamageDealt(victim.Slot, attacker.Slot, pipeline.WcsBonusDamage, sourceLabel);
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
                    if (abilityEnt != null && abilityEnt.IsValid && abilityEnt.Handle != nint.Zero
                        && (abilityEnt.DesignerName?.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) ?? false))
                    {
                        csWeapon = abilityEnt is CCSWeaponBase existing ? existing : new CCSWeaponBase(abilityEnt.Handle);
                    }
                    else if (attacker.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon?.Value is { IsValid: true } activeWep)
                    {
                        csWeapon = activeWep is CCSWeaponBase existingActive ? existingActive : new CCSWeaponBase(activeWep.Handle);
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
        _ctHiddenEntries.Clear();
        _ctHiddenEntityIndices.Clear();

        for (int i = 0; i < _ctHiddenSlots.Count; i++)
        {
            int hiddenSlot = _ctHiddenSlots[i];
            var p = Utilities.GetPlayerFromSlot(hiddenSlot);
            if (p == null || !p.IsValid || !p.PawnIsAlive) continue;
            var pawn = p.PlayerPawn?.Value;
            if (pawn == null || !pawn.IsValid) continue;

            int start = _ctHiddenEntityIndices.Count;
            _ctHiddenEntityIndices.Add((int)pawn.Index);

            if (pawn.WeaponServices?.MyWeapons != null)
            {
                foreach (var w in pawn.WeaponServices.MyWeapons)
                {
                    if (w?.Value is { IsValid: true } weapon)
                        _ctHiddenEntityIndices.Add((int)weapon.Index);
                }
            }
            if (pawn.MyWearables != null)
            {
                foreach (var w in pawn.MyWearables)
                {
                    if (w?.Value is { IsValid: true } wear)
                        _ctHiddenEntityIndices.Add((int)wear.Index);
                }
            }

            _ctHiddenEntries.Add((hiddenSlot, p.Team, start, _ctHiddenEntityIndices.Count - start));
        }

        // Fill active disguise props into reusable buffer (also prunes externally destroyed props)
        _state.FillActiveDisguiseProps(_ctDisguiseProps);

        if (_ctHiddenEntries.Count == 0 && _ctDisguiseProps.Count == 0)
            return;

        foreach ((CCheckTransmitInfo info, CCSPlayerController? viewer) in infoList)
        {
            if (viewer == null || !viewer.IsValid) continue;
            int viewerSlot = viewer.Slot;
            CsTeam viewerTeam = viewer.Team;

            // Hide alpha==0 invisible players & their weapons/wearables from enemies
            for (int h = 0; h < _ctHiddenEntries.Count; h++)
            {
                var (hiddenSlot, hiddenTeam, start, count) = _ctHiddenEntries[h];
                if (!PluginEventLogic.ShouldHideFromViewer(
                        hiddenSlot, hiddenTeam, viewerSlot, viewerTeam, _config.FfaEnabled))
                    continue;

                int end = start + count;
                for (int idx = start; idx < end; idx++)
                {
                    info.TransmitEntities.Remove(_ctHiddenEntityIndices[idx]);
                }
            }

            // Hide prop disguises from their own wearer so first-person view stays clear
            for (int d = 0; d < _ctDisguiseProps.Count; d++)
            {
                var (ownerSlot, prop) = _ctDisguiseProps[d];
                if (PluginEventLogic.ShouldHideDisguiseProp(ownerSlot, viewerSlot))
                {
                    info.TransmitEntities.Remove((int)prop.Index);
                }
            }
        }
    }

    // Virtual hook on CCSPlayer_ItemServices::CanAcquire enforcing per-race weapon allowlists and blocklists on buy/pickup
    private HookResult OnCanAcquire(DynamicHook hook)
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
        if (vdata == null || string.IsNullOrEmpty(vdata.Name)) return HookResult.Continue;

        if (!_weapons.IsWeaponAllowed(player, vdata.Name))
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

    // WCS-100: !gift opens a 2-stage menu (teammate -> item); !gift <player> <item> is an optional shortcut.
    private void HandleGiftCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid || player.IsBot) return;

        string raw = CleanChatQuery(info);
        bool splitOk = ShopGiftHelper.TrySplitShortcutArgs(raw, out string targetQuery, out string itemQuery);
        switch (PluginCommandLogic.ClassifyGift(_config.ShopGiftEnabled, raw, splitOk))
        {
            case GiftCommandAction.Disabled:
                _effects.PrintChat(player, "Shop gifting is currently disabled on this server.");
                return;
            case GiftCommandAction.OpenMenu:
                _menus.OpenGiftMenu(player);
                return;
            case GiftCommandAction.Usage:
                _effects.PrintChat(player, "Usage: !gift (opens menu) or !gift <teammate> <item>");
                return;
        }

        var teammates = Utilities.GetPlayers()
            .Where(t => t != null && PluginEventLogic.IsGiftTeammateCandidate(
                t.IsValid, t.IsBot, t.IsHLTV,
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
        if (_shop.TryGiftItem(player, recipient, matchedItem!.Key, _config.ShopGiftEnabled, out string payerMsg, out string? recMsg))
        {
            _effects.PrintChat(player, payerMsg);
            if (!string.IsNullOrEmpty(recMsg))
                _effects.PrintChat(recipient, recMsg);
        }
        else
        {
            _effects.PrintChat(player, payerMsg);
        }
    }

    // WCS-69: !shop without argument opens the menu (unchanged); !shop <query> quick-buys.
    private void HandleShopCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null) return;
        string query = CleanChatQuery(info);
        if (string.IsNullOrEmpty(query))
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
            if (_progression.GetSessionBySlot(slot) is not { IsLoaded: true, IsBot: false, InspectUltimate: true } session)
                continue;
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p is not { IsValid: true, PawnIsAlive: true } || p.SteamID != session.SteamId) continue;

            // Consume the edge while menus are open so holding confirm cannot fire on close.
            bool down = (p.Buttons & PlayerButtons.Inspect) != 0;
            bool menuOpen = down && (_panorama.IsOpen(slot) || CS2MenuManager.API.Class.MenuManager.GetActiveMenu(p) != null);
            if (!session.PressedInspect(down, menuOpen)) continue;
            _engine.TryActivateUltimate(p, session);
        }
    }

    private void RegisterCommands()
    {
        AddCommand("css_wcsclose", "Close the active WCS Panorama menu", (p, _) =>
        {
            if (p is { IsValid: true }) _panorama.Close(p);
        });

        // Menus & Information
        void MainMenuCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null || !p.IsValid || p.IsBot) return;
            if (!_menus.UsesPanorama(p) || !_panorama.OpenMain(p)) _menus.OpenMainMenu(p);
            DrawSkillHud();
        }
        AddCommand("css_wcs", "Open WCS main menu", MainMenuCmd);
        AddCommand("css_wcsmenu", "Open WCS main menu", MainMenuCmd);
        void ChangeRaceCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null) return;
            string q = CleanChatQuery(info);
            _menus.OpenChangeRaceCategories(p, null, string.IsNullOrEmpty(q) ? null : q);
        }
        AddCommand("css_changerace", "Change WCS race", ChangeRaceCmd);
        AddCommand("css_cr", "Change WCS race", ChangeRaceCmd);
        void SpendSkillsCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null || !p.IsValid || p.IsBot) return;
            if (PluginCommandLogic.IsSpendAll(info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null))
            {
                int spent = _progression.SpendAllSkillsEvenly(p, out string summary);
                if (spent > 0)
                    _effects.PrintChat(p, $"Spent {ChatColors.Green}{spent} pts{ChatColors.Default}: {summary}");
                else
                    _effects.PrintChat(p, string.IsNullOrWhiteSpace(summary) ? "No skill points could be spent." : summary);
                return;
            }
            if (!_menus.UsesPanorama(p) || !_panorama.Open(p)) _menus.OpenSpendSkillsMenu(p);
            DrawSkillHud();
        }
        AddCommand("css_spendskills", "Spend WCS skill points", SpendSkillsCmd);
        AddCommand("css_spend", "Spend WCS skill points", SpendSkillsCmd);
        AddCommand("css_prestige", "Prestige your maxed current race", (p, _) => { if (p != null) _menus.OpenPrestigeMenu(p); });
        AddCommand("css_showskills", "Show current race skills", (p, _) => { if (p != null) _menus.PrintMySkills(p); });
        AddCommand("css_resetskills", "Reset current race skills", (p, _) => { if (p != null) _progression.ResetSkills(p); });
        AddCommand("css_reset", "Reset current race skills", (p, _) => { if (p != null) _progression.ResetSkills(p); });
        AddCommand("css_shopmenu", "Open WCS shop menu (or quick-buy: !shop <item>)", HandleShopCommand);
        AddCommand("css_shop", "Open WCS shop menu (or quick-buy: !shop <item>)", HandleShopCommand);
        AddCommand("css_shopinfo", "Show WCS shop item info (or one item: !shopinfo <item>)", (p, info) => { if (p != null) _menus.PrintShopInfo(p, CleanChatQuery(info)); });
        AddCommand("css_rebuy", "Rebuy your last non-instant shop items", (p, _) => { if (p != null) _shop.TryRebuy(p, isAutoBuy: false); });
        AddCommand("css_gift", "Gift a shop item to an alive human teammate (!gift or !gift <player> <item>)", HandleGiftCommand);
        void RaceInfoCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p == null) return;
            string q = CleanChatQuery(info);
            _menus.OpenRaceInfoCategories(p, null, string.IsNullOrEmpty(q) ? null : q);
        }
        AddCommand("css_raceinfo", "View race details", RaceInfoCmd);
        AddCommand("css_ri", "View race details", RaceInfoCmd);
        AddCommand("css_myraceinfo", "Show info for your current race", (p, _) =>
        {
            if (p == null) return;
            var s = _progression.GetTypedSession(p);
            var r = s != null ? _registry.GetRace(s.CurrentRaceKey) : null;
            if (r != null) _menus.PrintRaceInfo(p, r);
        });
        AddCommand("css_myinfo", "Show your skills and XP (optionally for another race: !myinfo <race>)", (p, info) =>
        {
            if (p == null) return;
            _menus.PrintMyInfo(p, CleanChatQuery(info));
        });
        AddCommand("css_showxp", "Show your XP and rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_playerinfo", "Inspect online players", (p, _) => { if (p != null) _menus.OpenPlayerInfoMenu(p); });
        AddCommand("css_wcstop", "Show WCS top 10 (optionally for a specific race: !wcstop <race>)", (p, info) =>
        {
            if (p == null) return;
            string query = CleanChatQuery(info);
            if (string.IsNullOrEmpty(query))
                _menus.ShowTopPlayers(p);
            else
                _menus.ShowTopPlayersByRace(p, query);
        });
        AddCommand("css_wcssession", "Show your map session summary (kills/deaths, XP and level-ups this map)", (p, _) => { if (p != null) _progression.ShowMapSessionStats(p); });
        AddCommand("css_wcsrank", "Show your WCS rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_rank", "Show your WCS rank", (p, _) => { if (p != null) _menus.ShowMyRank(p); });
        AddCommand("css_wcshelp", "Show WCS help", (p, _) => { if (p != null) _menus.PrintHelp(p); });
        AddCommand("css_predict", "Predict round winner while dead/spectating: !predict t|ct", (p, info) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: null, rawArg: CleanChatQuery(info));
        });
        AddCommand("css_twin", "Predict Terrorists win this round (while dead/spectating)", (p, _) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: PredictionTracker.TeamTerrorist, rawArg: null);
        });
        AddCommand("css_ctwin", "Predict Counter-Terrorists win this round (while dead/spectating)", (p, _) =>
        {
            if (p != null) _progression.HandlePrediction(p, explicitTeam: PredictionTracker.TeamCounterTerrorist, rawArg: null);
        });
        AddCommand("css_quest", "Show your Daily Quest progress and reward", (p, _) => { if (p != null) _progression.ShowDailyQuestStatus(p); });
        AddCommand("css_wcsbank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        AddCommand("css_levelbank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        AddCommand("css_bank", "Open WCS Level Bank (or withdraw directly: !bank <amount|all>)", HandleBankCommand);
        AddCommand("css_settings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        AddCommand("css_wcssettings", "Open WCS player settings", (p, _) => { if (p != null) _menus.OpenSettingsMenu(p); });
        AddCommand("css_wcsadmin", "Open WCS Admin menu", (p, _) =>
        {
            if (p == null) return;
            if (!_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Admin only.");
                return;
            }
            _menus.OpenAdminMenu(p);
        });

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

        AddCommand("wcs_workshop", "Check or fix Workshop downloads, or reload the current map", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                info.ReplyToCommand("[WCS2] WCS admin permission required.");
                return;
            }
            var workshopAction = PluginCommandLogic.ParseWorkshop(
                info.ArgCount,
                info.ArgCount > 1 ? info.GetArg(1) : null,
                info.ArgCount > 2 ? info.GetArg(2) : null);
            if (workshopAction is WorkshopCommandAction.Status or WorkshopCommandAction.Fix)
            {
                info.ReplyToCommand($"[WCS2] {WorkshopDownloads.Key}: {WorkshopDownloads.Check(ModuleDirectory, workshopAction == WorkshopCommandAction.Fix)}");
                return;
            }
            if (workshopAction == WorkshopCommandAction.Reload)
            {
                info.ReplyToCommand("[WCS2] " + WorkshopDownloads.Reload(Server.MapName));
                return;
            }
            info.ReplyToCommand($"[WCS2] wcs_workshop [status|fix|reload CONFIRM]. Reload ends the round on {Server.MapName}.");
        });

        // Admin reload command (server console or WCS admin); 'validate' performs a side-effect-free dry-run
        AddCommand("wcs_reload", "Reload WCS configs, gamedata, races, and items (use 'validate' for dry-run)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p)) return;
            switch (PluginCommandLogic.ParseReload(
                        info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null))
            {
                case ReloadCommandAction.Validate:
                    ValidateWcsConfig(p);
                    return;
                case ReloadCommandAction.Usage:
                    const string usage = "Usage: wcs_reload [validate]";
                    if (p != null) _effects.PrintChat(p, usage);
                    else Server.PrintToConsole($"[WCS2] {usage}");
                    return;
                default:
                    ReloadWcs(p);
                    return;
            }
        });

        // Console/RCON (or WCS admin) XP and level-bank grants for events/support (WCS-50);
        // same guard as wcs_reload, same grant semantics as the !wcsadmin menu
        AddCommand("wcs_give_xp", "Give XP to an online player: wcs_give_xp <name|steamid64> <amount> (WCS admin/console/RCON)", (p, info) =>
            HandleAdminGrantCommand(p, info, "wcs_give_xp", AdminGrantCommand.MaxXpAmount, isBank: false));
        AddCommand("wcs_give_bank", "Give level-bank levels to an online player: wcs_give_bank <name|steamid64> <levels> (WCS admin/console/RCON)", (p, info) =>
            HandleAdminGrantCommand(p, info, "wcs_give_bank", AdminGrantCommand.MaxBankAmount, isBank: true));
        AddCommand("wcs_set_race", "Force-change an online player's active race: wcs_set_race <name|steamid64> <race_key> (WCS admin/console/RCON)", HandleAdminSetRaceCommand);
        AddCommand("wcs_reset_skills", "Immediately reset an online player's skills (admin override, ignores resetskills_next_round): wcs_reset_skills <name|steamid64> (WCS admin/console/RCON)", HandleAdminResetSkillsCommand);
        AddCommand("wcs_set_level", "Set an online player's active-race level exactly (clamped to the race cap, XP reset to 0): wcs_set_level <name|steamid64> <level> (WCS admin/console/RCON)", HandleAdminSetLevelCommand);
        AddCommand("wcs_give_prestige", "Grant or revoke prestige for an online player's active race", (caller, info) => HandleAdminSetValue(caller, info, prestige: true));
        AddCommand("wcs_set_bank", "Set an online player's level-bank balance exactly (0-10000): wcs_set_bank <name|steamid64> <levels> (WCS admin/console/RCON)", (caller, info) => HandleAdminSetValue(caller, info, prestige: false));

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
            {
                Logger.LogInformation("[WCS2] Checking GitHub for updates...");
                Server.PrintToConsole("[WCS2] Checking GitHub for updates...");
            }

            _updater.TriggerManualCheck(p);
        });

        // Root-Admin / console / RCON command to check (if needed) and install the latest WCS2 GitHub release
        void UpdateInstallCmd(CCSPlayerController? p, CommandInfo info)
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                const string denied = "Only Root Admins (@css/root or admin_steam_ids) can install updates.";
                _effects.PrintChat(p, denied);
                info.ReplyToCommand($"[WCS2] {denied}");
                return;
            }

            if (_updater.IsUpdating)
            {
                const string busy = "An update is already in progress.";
                if (p != null)
                {
                    _effects.PrintChat(p, busy);
                    info.ReplyToCommand($"[WCS2] {busy}");
                }
                else
                {
                    Logger.LogWarning("[WCS2] {Msg}", busy);
                    Server.PrintToConsole($"[WCS2] {busy}");
                }
                return;
            }

            if (!PluginCommandLogic.IsValidUpdateInstallArgs(
                    info.ArgCount, info.ArgCount > 1 ? info.GetArg(1) : null))
            {
                info.ReplyToCommand("Usage: wcs_update [stable]");
                return;
            }
            const string starting = "Starting WCS2 update check/install...";
            if (p != null)
            {
                _effects.PrintChat(p, starting);
                info.ReplyToCommand($"[WCS2] {starting}");
            }
            else
            {
                Logger.LogInformation("[WCS2] {Msg}", starting);
                Server.PrintToConsole($"[WCS2] {starting}");
            }

            _updater.TriggerInstallUpdate(p);
        }
        AddCommand("wcs_update", "Check GitHub and install the latest WCS2 release (console/root-admin only)", UpdateInstallCmd);
        AddCommand("wcs_update_install", "Check GitHub and install the latest WCS2 release (console/root-admin only)", UpdateInstallCmd);

        // Root-Admin / console / RCON command to list or sync default configs from defaults/configs/
        AddCommand("wcs_sync_defaults", "List/install default configs or patch missing wcs.json keys (console/root-admin only)", HandleSyncDefaultsCommand);

        // Root-Admin / console / RCON commands for WCS2 server statistics telemetry
        AddCommand("wcs_telemetry_status", "Show WCS2 telemetry status (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                const string denied = "Only Root Admins (@css/root or admin_steam_ids) can view telemetry status.";
                _effects.PrintChat(p, denied);
                info.ReplyToCommand($"[WCS2] {denied}");
                return;
            }

            string summary = _telemetry.GetStatusSummary();
            if (p != null)
            {
                _effects.PrintChat(p, summary);
                info.ReplyToCommand($"[WCS2] {summary}");
            }
            else
            {
                Logger.LogInformation("[WCS2] {Msg}", summary);
                Server.PrintToConsole($"[WCS2] {summary}");
            }
        });

        AddCommand("wcs_telemetry_report", "Trigger an immediate WCS2 telemetry report (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                const string denied = "Only Root Admins (@css/root or admin_steam_ids) can trigger telemetry reports.";
                _effects.PrintChat(p, denied);
                info.ReplyToCommand($"[WCS2] {denied}");
                return;
            }

            bool started = _telemetry.TryTriggerManualReport(out string message);
            if (p != null)
            {
                _effects.PrintChat(p, message);
                info.ReplyToCommand($"[WCS2] {message}");
            }
            else
            {
                if (started)
                    Logger.LogInformation("[WCS2] {Msg}", message);
                else
                    Logger.LogWarning("[WCS2] {Msg}", message);
                Server.PrintToConsole($"[WCS2] {message}");
            }
        });

        // Diagnostic command (server console or Root Admin) to safely verify aligned Source2TraceEngine live
        AddCommand("wcs_tracetest", "Run Source2TraceEngine line+hull self-test (console/root-admin only)", (p, _) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_tracetest.");
                return;
            }
            var (origin, pawn) = TraceCandidates().FirstOrDefault();
            string msg = pawn == null
                ? "[WCS2] wcs_tracetest needs a living T or CT player or bot."
                : $"[WCS2] wcs_tracetest @ ({origin.X:F0},{origin.Y:F0},{origin.Z:F0}): {_tracer.RunDiagnosticSelfTest(origin, pawn)}";
            Logger.LogInformation("{Msg}", msg);
            if (p != null) _effects.PrintChat(p, msg);
            else Server.PrintToConsole(msg);
        });

        // Race balance statistics (server console or Root Admin); local SQLite data only
        AddCommand("wcs_race_stats", "Show, export (csv), or reset per-race picks/kills/deaths/K-D (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_race_stats.");
                return;
            }

            string rawArg = info.ArgCount > 1 ? info.GetArg(1) : string.Empty;
            string mode = "table";
            string parseError = string.Empty;
            if (info.ArgCount > 2 || !RaceStatsService.TryParseMode(rawArg, out mode, out parseError))
            {
                string usage = string.IsNullOrEmpty(parseError) ? "Usage: wcs_race_stats [csv|reset]" : parseError;
                if (p != null) _effects.PrintChat(p, usage);
                else Server.PrintToConsole($"[WCS2] {usage}");
                return;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;

            if (mode == "reset")
            {
                AuditAdminAction(p, "race_stats_reset", 0UL, "wcs_race_stats reset");
                bool queued = _raceStats.Reset();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (queued)
                            await _repo.FlushAsync();
                        string msg = PluginCommandLogic.FormatRaceStatsResetMessage(queued);
                        Logger.LogInformation("[WCS2] {Msg}", msg);
                        Server.NextWorldUpdate(() =>
                        {
                            if (_unloaded) return;
                            if (slot >= 0)
                            {
                                var player = Utilities.GetPlayerFromSlot(slot);
                                if (!PluginEventLogic.IsSameHuman(steamId, player != null, player?.IsValid ?? false, player?.IsBot ?? true, player?.SteamID ?? 0UL))
                                    return;
                                _effects.PrintChat(player!, msg);
                                player!.PrintToConsole($"[WCS2] {msg}");
                            }
                            else
                            {
                                Server.PrintToConsole($"[WCS2] {msg}");
                            }
                        });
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
                        if (slot >= 0)
                        {
                            var player = Utilities.GetPlayerFromSlot(slot);
                            if (!PluginEventLogic.IsSameHuman(steamId, player != null, player?.IsValid ?? false, player?.IsBot ?? true, player?.SteamID ?? 0UL))
                                return;
                            if (mode == "csv")
                            {
                                _effects.PrintChat(player!, $"[WCS2] Race stats CSV ({rows.Count} race(s)) printed to your console.");
                                foreach (string line in lines)
                                    player!.PrintToConsole(line);
                            }
                            else
                            {
                                _effects.PrintChat(player!, "[WCS2] Race stats (picks/kills/deaths/K-D), full table in console:");
                                foreach (string line in lines)
                                    player!.PrintToConsole($"[WCS2] {line}");
                                if (rows.Count == 0)
                                    _effects.PrintChat(player!, "No race stats recorded yet.");
                            }
                        }
                        else
                        {
                            if (mode == "csv")
                            {
                                foreach (string line in lines)
                                    Server.PrintToConsole(line);
                            }
                            else
                            {
                                Server.PrintToConsole("[WCS2] Race stats (picks/kills/deaths/K-D):");
                                foreach (string line in lines)
                                    Server.PrintToConsole($"[WCS2] {line}");
                                if (rows.Count == 0)
                                    Server.PrintToConsole("[WCS2] No race stats recorded yet.");
                            }
                        }
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_race_stats query failed.");
                }
            });
        });

        // Online SQLite backup with rotation (console/root-admin only, like wcs_race_stats)
        AddCommand("wcs_db_backup", "Create a timestamped online backup of the WCS2 database (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_db_backup.");
                return;
            }

            int slot = p?.Slot ?? -1;
            ulong steamId = p?.SteamID ?? 0UL;
            int keep = _config.DatabaseBackupKeep;
            AuditAdminAction(p, "db_backup", 0UL, $"wcs_db_backup keep={keep}");

            void Reply(string message)
            {
                Server.NextWorldUpdate(() =>
                {
                    if (_unloaded) return;
                    if (slot >= 0)
                    {
                        var player = Utilities.GetPlayerFromSlot(slot);
                        if (!PluginEventLogic.IsSameHuman(steamId, player != null, player?.IsValid ?? false, player?.IsBot ?? true, player?.SteamID ?? 0UL))
                            return;
                        _effects.PrintChat(player!, message);
                        player!.PrintToConsole($"[WCS2] {message}");
                    }
                    else
                    {
                        Server.PrintToConsole($"[WCS2] {message}");
                    }
                });
            }

            // VACUUM INTO off the game thread; reply marshalled back via
            // Server.NextWorldUpdate so console/RCON also answers on a
            // hibernating empty server (same pattern as wcs_race_stats).
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await _repo.CreateBackupAsync(keep);
                    Reply(PluginCommandLogic.FormatDbBackupSuccess(result.Path, result.SizeBytes, result.PrunedCount, keep));
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_db_backup failed.");
                    Reply(PluginCommandLogic.FormatDbBackupFailure(ex.Message));
                }
            });
        });

        // Runtime XP multiplier event command (console/root-admin only); survives map changes & wcs_reload, resets on restart
        AddCommand("wcs_xp_multiplier", "Get, set, or reset the runtime XP multiplier event: wcs_xp_multiplier [<0.1..10.0> [minutes]|reset]", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_xp_multiplier.");
                return;
            }

            var args = new List<string>(Math.Max(0, info.ArgCount - 1));
            for (int i = 1; i < info.ArgCount; i++)
                args.Add(info.GetArg(i));

            if (!XpMultiplierState.TryParseArgs(args, out var cmd, out string error))
            {
                if (p != null) _effects.PrintChat(p, error);
                else Server.PrintToConsole($"[WCS2] {error}");
                return;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            switch (cmd.Action)
            {
                case XpMultiplierAction.Status:
                {
                    string status = _progression.XpMultiplier.FormatStatus(now);
                    if (p != null) _effects.PrintChat(p, status);
                    else Server.PrintToConsole($"[WCS2] {status}");
                    break;
                }
                case XpMultiplierAction.Reset:
                {
                    bool wasActive = _progression.XpMultiplier.Reset();
                    string msg = PluginCommandLogic.FormatXpResetMessage(wasActive);
                    Logger.LogInformation("[WCS2] {Msg}", msg);
                    if (wasActive)
                    {
                        AuditAdminAction(p, "xp_multiplier", 0UL, "reset to 1x");
                        Server.PrintToChatAll(PluginCommandLogic.FormatXpResetChatAll(_config.ChatPrefix));
                        if (p == null) Server.PrintToConsole($"[WCS2] {msg}");
                    }
                    else
                    {
                        if (p != null) _effects.PrintChat(p, msg);
                        else Server.PrintToConsole($"[WCS2] {msg}");
                    }
                    break;
                }
                case XpMultiplierAction.Set:
                {
                    _progression.XpMultiplier.Set(cmd.Multiplier, cmd.DurationMinutes, now);
                    AuditAdminAction(p, "xp_multiplier", 0UL,
                        PluginCommandLogic.FormatXpSetAuditDetails(cmd.Multiplier, cmd.DurationMinutes));
                    string plainMsg = PluginCommandLogic.FormatXpSetMessage(cmd.Multiplier, cmd.DurationMinutes);
                    Logger.LogInformation("[WCS2] {Msg}", plainMsg);
                    Server.PrintToChatAll(PluginCommandLogic.FormatXpSetChatAll(
                        _config.ChatPrefix, cmd.Multiplier, cmd.DurationMinutes));
                    if (p == null) Server.PrintToConsole($"[WCS2] {plainMsg}");
                    break;
                }
            }
        });

        // Admin audit log viewer (server console or Root Admin); local SQLite data only
        AddCommand("wcs_admin_log", "Show recent admin audit log entries: wcs_admin_log [action] [count] (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_admin_log.");
                return;
            }

            var (actionFilter, limit) = SqliteWcsRepository.ParseAdminLogArgs(
                info.ArgCount > 1 ? info.GetArg(1) : null,
                info.ArgCount > 2 ? info.GetArg(2) : null);
            string emptyMessage = actionFilter == null
                ? "No admin audit log entries recorded yet."
                : "No entries for this action. Check the action name with wcs_admin_log.";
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
                        if (slot >= 0)
                        {
                            var player = Utilities.GetPlayerFromSlot(slot);
                            if (!PluginEventLogic.IsSameHuman(steamId, player != null, player?.IsValid ?? false, player?.IsBot ?? true, player?.SteamID ?? 0UL))
                                return;
                            if (lines.Count == 0)
                            {
                                _effects.PrintChat(player!, emptyMessage);
                                return;
                            }
                            _effects.PrintChat(player!, $"[WCS2] Showing last {lines.Count} admin log entry(s) in your console.");
                            foreach (string line in lines)
                                player!.PrintToConsole($"[WCS2] {line}");
                        }
                        else
                        {
                            if (lines.Count == 0)
                            {
                                Server.PrintToConsole($"[WCS2] {emptyMessage}");
                                return;
                            }
                            Server.PrintToConsole($"[WCS2] Last {lines.Count} admin audit log entry(s):");
                            foreach (string line in lines)
                                Server.PrintToConsole($"[WCS2] {line}");
                        }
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
        AddCommand("wcs_playerinfo", "Show player progression: wcs_playerinfo <name|steamid64> (WCS admin/console only)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin, @css/root or admin_steam_ids) can run wcs_playerinfo.");
                return;
            }

            void Reply(string message)
            {
                if (p != null)
                {
                    _effects.PrintChat(p, message);
                    info.ReplyToCommand($"[WCS2] {message}");
                }
                else
                {
                    Server.PrintToConsole($"[WCS2] {message}");
                }
            }

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply("Usage: wcs_playerinfo <name|steamid64>");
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
                    Reply($"No WCS session loaded for {target.PlayerName} ({target.SteamID}).");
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
                                    if (!PluginEventLogic.IsSameHuman(callerSteamId, caller != null, caller?.IsValid ?? false, caller?.IsBot ?? true, caller?.SteamID ?? 0UL))
                                        return;
                                    _effects.PrintChat(caller!, message);
                                    caller!.PrintToConsole($"[WCS2] {message}");
                                }
                                else
                                {
                                    Server.PrintToConsole($"[WCS2] {message}");
                                }
                            }

                            if (data.Player == null)
                            {
                                ReplyAsync($"No player record found for SteamID64 {steamId}.");
                                return;
                            }
                            var rec = data.Player;
                            var raceRec = data.Races.FirstOrDefault(r =>
                                r.RaceKey.Equals(rec.CurrentRace, StringComparison.OrdinalIgnoreCase));
                            string raceName = _registry.GetRace(rec.CurrentRace)?.Name ?? rec.CurrentRace;
                            foreach (string line in PlayerInfo.FormatPlayerInfo(
                                steamId, rec.Name, online: false, raceName,
                                raceRec?.Level ?? 0, raceRec?.Xp ?? 0, raceRec?.Unused ?? 0,
                                rec.TotalLevel, raceRec == null ? 0 : (int)Math.Min(int.MaxValue, (long)raceRec.Prestige + raceRec.PrestigeGranted),
                                (int)Math.Min(int.MaxValue, data.Races.Sum(r => (long)r.Prestige + r.PrestigeGranted)), rec.BankLevel))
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

        // List all loaded and disabled races with keys, categories, required levels, and skill counts (WCS admin/console/RCON, WCS-74)
        AddCommand("wcs_list_races", "List loaded and disabled WCS2 races with keys and requirements (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin) or the server console can run wcs_list_races.");
                return;
            }

            var lines = RaceListFormatter.FormatLines(_registry.Races, _registry.DisabledRaces);
            if (p != null)
            {
                foreach (string line in lines)
                    info.ReplyToCommand(line);
                _effects.PrintChat(p, $"Listed {_registry.Races.Count} active and {_registry.DisabledRaces.Count} disabled race(s) in your console.");
            }
            else
            {
                foreach (string line in lines)
                    Server.PrintToConsole(line);
            }
        });

        // List all loaded shop items with keys, costs, required levels, durations, limits, and categories (WCS admin/console/RCON, WCS-80)
        AddCommand("wcs_list_items", "List loaded WCS2 shop items with keys, costs, durations and limits (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin) or the server console can run wcs_list_items.");
                return;
            }

            var lines = ItemListFormatter.FormatLines(_registry.Items, _registry.SkippedItemCount);
            if (p != null)
            {
                foreach (string line in lines)
                    info.ReplyToCommand(line);
                _effects.PrintChat(p, $"Listed {_registry.Items.Count} loaded shop item(s) in your console.");
            }
            else
            {
                foreach (string line in lines)
                    Server.PrintToConsole(line);
            }
        });

        // Global/per-race leaderboard for console/RCON and WCS admins (WCS-87):
        // wcs_top [limit] | wcs_top <race> [limit]; no SteamID64 in the output.
        AddCommand("wcs_top", "Show WCS leaderboard: wcs_top [limit|race] [limit] (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin) or the server console can run wcs_top.");
                return;
            }

            var args = new List<string>();
            for (int i = 1; i < info.ArgCount; i++)
                args.Add(info.GetArg(i));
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
                        if (slot >= 0)
                        {
                            var player = Utilities.GetPlayerFromSlot(slot);
                            if (!PluginEventLogic.IsSameHuman(steamId, player != null, player?.IsValid ?? false, player?.IsBot ?? true, player?.SteamID ?? 0UL))
                                return;
                            foreach (string line in lines)
                                player!.PrintToConsole(line);
                            _effects.PrintChat(player!, "[WCS2] Leaderboard printed to your console.");
                        }
                        else
                        {
                            foreach (string line in lines)
                                Server.PrintToConsole(line);
                        }
                    });
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "[WCS2] wcs_top query failed.");
                }
            });
        });

        // Compact diagnostic summary for support reports (console/root-admin only, like wcs_race_stats)
        AddCommand("wcs_status", "Show compact WCS2 diagnostic status (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_status.");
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
                _effects.PrintChat(p, $"WCS2 v{ModuleVersion}: {_registry.Races.Count} races, {_registry.Items.Count} items, tracer={WcsStatusFormatter.FormatTracerState(_config.UseNativeTrace, _tracer.IsAvailable)}, sessions={loadedSessions}/{totalSessions} (details in console).");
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
        AddCommand("wcs_forget_player", "Delete a player's stored WCS2 data: wcs_forget_player <steamid64> [confirm] (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_forget_player.");
                return;
            }

            var args = new List<string>(Math.Max(0, info.ArgCount - 1));
            for (int i = 1; i < info.ArgCount; i++)
                args.Add(info.GetArg(i));

            if (!ForgetPlayerCommand.TryParse(args, out ulong targetSteamId, out bool confirmed, out string parseError))
            {
                if (p != null) _effects.PrintChat(p, parseError);
                else Server.PrintToConsole($"[WCS2] {parseError}");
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
                    if (PluginEventLogic.IsSameHuman(callerSteamId, caller != null, caller?.IsValid ?? false, caller?.IsBot ?? true, caller?.SteamID ?? 0UL))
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
                        ReplyAsync($"[WCS2] Failed to inspect stored data for {targetSteamId}: {ex.Message}");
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
                    string details = $"Deleted stored data (online={unloadedOnline}): players={deleted.Players}, races={deleted.Races}, skills={deleted.Skills}";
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
                    ReplyAsync($"[WCS2] Failed to delete stored data for {targetSteamId}: {ex.Message}");
                }
            });
        });

        // Read-only JSON export of one player's stored data (console/root-admin only, WCS-70):
        // support/migration counterpart to wcs_forget_player, e.g. as a backup before deletion.
        AddCommand("wcs_export_player", "Export a player's stored WCS2 data as JSON: wcs_export_player <steamid64> (console/root-admin only)", (p, info) =>
        {
            if (p != null && !_updater.IsRootAdmin(p))
            {
                _effects.PrintChat(p, "Only Root Admins (@css/root or admin_steam_ids) can run wcs_export_player.");
                return;
            }

            string query = info.ArgCount > 1 ? info.ArgString.Trim() : string.Empty;
            if (!PlayerInfo.TryParseSteamId64(query, out ulong targetSteamId))
            {
                string usage = "Usage: wcs_export_player <steamid64>";
                if (p != null) _effects.PrintChat(p, usage);
                else Server.PrintToConsole($"[WCS2] {usage}");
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
                            if (!PluginEventLogic.IsSameHuman(callerSteamId, caller != null, caller?.IsValid ?? false, caller?.IsBot ?? true, caller?.SteamID ?? 0UL))
                                return;
                        }

                        void PrintLine(string line)
                        {
                            if (caller != null) caller.PrintToConsole(line);
                            else Server.PrintToConsole(line);
                        }

                        if (data.Player == null)
                        {
                            string notFound = $"[WCS2] No player record found for SteamID64 {targetSteamId}.";
                            PrintLine(notFound);
                            if (caller != null) _effects.PrintChat(caller, notFound);
                            return;
                        }

                        string json = PlayerExport.Serialize(data, DateTimeOffset.UtcNow);
                        PrintLine($"[WCS2] BEGIN wcs_export_player {targetSteamId}");
                        foreach (string line in json.Split('\n'))
                            PrintLine(line.TrimEnd('\r'));
                        PrintLine($"[WCS2] END wcs_export_player {targetSteamId}");
                        if (caller != null)
                            _effects.PrintChat(caller, $"Export for {targetSteamId} written to your console.");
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
        AddCommand("wcs_export_race", "Export a loaded race definition as JSON: wcs_export_race <race_key> (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin, @css/root or admin_steam_ids) can run wcs_export_race.");
                return;
            }

            void Reply(string message)
            {
                if (p != null)
                {
                    _effects.PrintChat(p, message);
                    info.ReplyToCommand($"[WCS2] {message}");
                }
                else
                {
                    Server.PrintToConsole($"[WCS2] {message}");
                }
            }

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply("Usage: wcs_export_race <race_key> (see wcs_list_races)");
                return;
            }

            var race = _registry.GetRace(query)
                ?? _registry.DisabledRaces.FirstOrDefault(r =>
                    string.Equals(r.Key, query, StringComparison.OrdinalIgnoreCase));
            if (race == null)
            {
                Reply($"No loaded race matches '{query}'. Run wcs_list_races to see race keys.");
                return;
            }

            string json = RaceExport.SerializeRace(race, DateTimeOffset.UtcNow);
            if (RaceExport.ExceedsOutputCap(json))
            {
                // Never truncate silently: a cut document would be invalid JSON (WCS-102).
                Reply($"Race '{race.Key}' export is {json.Length} chars and exceeds the {RaceExport.MaxOutputChars}-char console cap; not printed. Open races/{race.Key}.json on the server instead.");
                return;
            }

            void PrintLine(string line)
            {
                if (p != null) p.PrintToConsole(line);
                else Server.PrintToConsole(line);
            }

            PrintLine($"[WCS2] BEGIN wcs_export_race {race.Key}");
            foreach (string line in json.Split('\n'))
                PrintLine(line.TrimEnd('\r'));
            PrintLine($"[WCS2] END wcs_export_race {race.Key}");
            if (p != null)
                _effects.PrintChat(p, $"Export for race '{race.Key}' written to your console.");
        });

        // Live session dump (race + invested skills + active shop items) for
        // troubleshooting a skill/item combination on an online player (WCS-102).
        AddCommand("wcs_dump_player", "Dump an online player's live race/skills/items as JSON: wcs_dump_player <name|steamid64> (WCS admin/console/RCON)", (p, info) =>
        {
            if (p != null && !_menus.IsWcsAdmin(p))
            {
                _effects.PrintChat(p, "Only WCS Admins (@wcs/admin, @css/root or admin_steam_ids) can run wcs_dump_player.");
                return;
            }

            void Reply(string message)
            {
                if (p != null)
                {
                    _effects.PrintChat(p, message);
                    info.ReplyToCommand($"[WCS2] {message}");
                }
                else
                {
                    Server.PrintToConsole($"[WCS2] {message}");
                }
            }

            string query = CleanChatQuery(info);
            if (query.Length == 0)
            {
                Reply("Usage: wcs_dump_player <name|steamid64> (online players only; offline: wcs_export_player <steamid64>)");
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
                Reply($"No WCS session loaded for {target.PlayerName} ({target.SteamID}).");
                return;
            }

            string json = RaceExport.SerializePlayerDump(
                session, _registry.GetRace(session.CurrentRaceKey), _registry.GetItem, DateTimeOffset.UtcNow);
            if (RaceExport.ExceedsOutputCap(json))
            {
                Reply($"Dump for {target.PlayerName} is {json.Length} chars and exceeds the {RaceExport.MaxOutputChars}-char console cap; not printed.");
                return;
            }

            void PrintLine(string line)
            {
                if (p != null) p.PrintToConsole(line);
                else Server.PrintToConsole(line);
            }

            PrintLine($"[WCS2] BEGIN wcs_dump_player {target.SteamID}");
            foreach (string line in json.Split('\n'))
                PrintLine(line.TrimEnd('\r'));
            PrintLine($"[WCS2] END wcs_dump_player {target.SteamID}");
            if (p != null)
                _effects.PrintChat(p, $"Dump for {target.PlayerName} written to your console.");
        });
    }

    private static readonly string[] RequiredServerTags = ["wcs", "wcs2"];

    // Handles 'wcs_sync_defaults [list|patch|all|<name>]' for root admins and server console/RCON
    private void HandleSyncDefaultsCommand(CCSPlayerController? p, CommandInfo info)
    {
        void Reply(string message, bool isWarning = false)
        {
            if (p != null)
            {
                _effects.PrintChat(p, message);
                info.ReplyToCommand($"[WCS2] {message}");
            }
            else
            {
                if (isWarning)
                    Logger.LogWarning("[WCS2] {Msg}", message);
                else
                    Logger.LogInformation("[WCS2] {Msg}", message);
                Server.PrintToConsole($"[WCS2] {message}");
            }
        }

        if (p != null && !_updater.IsRootAdmin(p))
        {
            Reply("Only Root Admins (@css/root or admin_steam_ids) can sync default configs.", isWarning: true);
            return;
        }

        string arg = CleanChatQuery(info);

        var action = DefaultConfigSync.Classify(arg);
        if (action == SyncDefaultsAction.List)
        {
            var diffs = _registry.GetDefaultConfigDiffs(ModuleDirectory);
            if (diffs.Count == 0)
            {
                Reply("All default configs are up to date.");
                return;
            }

            Reply(DefaultConfigSync.FormatPendingHeader(diffs.Count));
            foreach (var diff in diffs)
                Reply(DefaultConfigSync.FormatPendingLine(diff));
            Reply(DefaultConfigSync.PendingListFooter);
            return;
        }

        if (action == SyncDefaultsAction.Patch)
        {
            // WCS-90: only wcs.json is patched (missing top-level keys from the
            // bundled default); races/items keep the install/sync behavior.
            bool patchOk = _registry.PatchWcsJsonWithMissingDefaults(
                ModuleDirectory, $"WCS2 v{ModuleVersion}", out var addedKeys, out string? patchError);
            if (!patchOk)
            {
                Reply(DefaultConfigSync.FormatPatchFailed(patchError), isWarning: true);
                return;
            }
            if (addedKeys.Count == 0)
            {
                Reply("All default keys are present. Checked inline help for missing comments.");
                return;
            }
            ReloadWcs(p);
            Reply(DefaultConfigSync.FormatPatchSuccess(addedKeys));
            return;
        }

        if (action == SyncDefaultsAction.InstallAll)
        {
            var diffs = _registry.GetDefaultConfigDiffs(ModuleDirectory);
            if (diffs.Count == 0)
            {
                Reply("All default configs are up to date.");
                return;
            }

            int installed = _registry.InstallAllDefaultConfigs(ModuleDirectory);
            if (installed == 0)
            {
                Reply("Failed to install default configs (check server logs).", isWarning: true);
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
            Reply(DefaultConfigSync.FormatInstallOneFailed(match.RelativePath), isWarning: true);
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
            string? activeChallengeTag = _telemetry?.ActiveChallengeTag;
            if (!TelemetryService.IsValidChallengeTag(activeChallengeTag))
                activeChallengeTag = null;

            var desiredTags = ServerTagMerger.DesiredTags(_config.ServerTag, RequiredServerTags, activeChallengeTag);

            var svTags = ConVar<string>.Find("sv_tags");
            if (svTags == null)
            {
                if (desiredTags.Count > 0)
                    _log.LogWarning("[WCS2] Could not find sv_tags ConVar to append '{Tags}'.", string.Join(",", desiredTags));
                return;
            }

            var merge = ServerTagMerger.Merge(svTags.Value, desiredTags, activeChallengeTag);
            if (!merge.Changed)
                return;

            // Execute via server console so Source 2 triggers the sv_tags change callback / Steam master update
            Server.ExecuteCommand($"sv_tags \"{merge.Updated}\"");
            if (merge.Added.Count > 0 && merge.Removed.Count > 0)
                _log.LogInformation("[WCS2] Updated sv_tags (+'{Added}', -'{Removed}'; now: '{Tags}').", string.Join(",", merge.Added), string.Join(",", merge.Removed), merge.Updated);
            else if (merge.Added.Count > 0)
                _log.LogInformation("[WCS2] Added '{Added}' to sv_tags (now: '{Tags}').", string.Join(",", merge.Added), merge.Updated);
            else
                _log.LogInformation("[WCS2] Stripped stale '{Removed}' from sv_tags (now: '{Tags}').", string.Join(",", merge.Removed), merge.Updated);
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

            Server.ExecuteCommand($"sv_tags \"{updated}\"");
            _log.LogInformation("[WCS2] Stripped temporary telemetry challenge tag(s) from sv_tags on unload.");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[WCS2] Failed to strip telemetry challenge tag(s) from sv_tags on unload.");
        }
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
            else Server.PrintToConsole($"[WCS2] {message}");
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply($"Only WCS Admins (@wcs/admin) or the server console can run {commandName}.");
            return;
        }

        var args = new List<string>(Math.Max(0, info.ArgCount - 1));
        for (int i = 1; i < info.ArgCount; i++)
            args.Add(info.GetArg(i));

        if (!AdminGrantCommand.TryParse(args, commandName, maxAmount, out string query, out int amount, out string error))
        {
            Reply(error);
            return;
        }

        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            return;
        }
        var target = online[resolved.Index];

        var session = _progression.GetTypedSession(target);
        if (session == null || !session.IsLoaded)
        {
            Reply($"{target.PlayerName}'s WCS data is not loaded yet; try again in a moment.");
            return;
        }

        if (isBank)
        {
            session.BankLevel += amount;
            session.IsDirty = true;
            _progression.SaveSession(session);
            AuditAdminAction(caller, "give_bank", target.SteamID, $"+{amount} bank levels to {target.PlayerName} (now {session.BankLevel}) via {commandName}");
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
                AuditAdminAction(caller, "give_xp", target.SteamID, $"+{awarded} XP to {target.PlayerName} via {commandName} (requested +{amount} XP)");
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
            else Server.PrintToConsole($"[WCS2] {message}");
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply("Only WCS Admins (@wcs/admin) or the server console can run wcs_set_race.");
            return;
        }

        var args = new List<string>(Math.Max(0, info.ArgCount - 1));
        for (int i = 1; i < info.ArgCount; i++)
            args.Add(info.GetArg(i));

        if (!AdminSetRaceCommand.TryParse(args, out string query, out string raceKey, out string error))
        {
            Reply(error);
            return;
        }

        var race = _registry.GetRace(raceKey);
        if (race == null)
        {
            Reply($"Unknown or disabled race key '{raceKey}'.");
            return;
        }

        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            return;
        }
        var target = online[resolved.Index];

        var session = _progression.GetTypedSession(target);
        if (session == null || !session.IsLoaded)
        {
            Reply($"{target.PlayerName}'s WCS data is not loaded yet; try again in a moment.");
            return;
        }

        if (!_progression.TryChangeRace(target, race.Key, forceAdmin: true, out string feedback))
        {
            Reply($"Failed to set {target.PlayerName}'s race to {race.Name}: {feedback}");
            return;
        }

        AuditAdminAction(caller, "set_race", target.SteamID, $"{target.PlayerName} -> {race.Key} via wcs_set_race");
        Reply(PluginCommandLogic.FormatSetRaceReply(target.PlayerName, race.Name, race.Key));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
            _effects.PrintChat(target, $"An admin changed your race: {feedback}");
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
            else Server.PrintToConsole($"[WCS2] {message}");
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply("Only WCS Admins (@wcs/admin) or the server console can run wcs_reset_skills.");
            return;
        }

        var args = new List<string>(Math.Max(0, info.ArgCount - 1));
        for (int i = 1; i < info.ArgCount; i++)
            args.Add(info.GetArg(i));

        if (!AdminResetSkillsCommand.TryParse(args, out string query, out string error))
        {
            Reply(error);
            return;
        }

        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            return;
        }
        var target = online[resolved.Index];

        var session = _progression.GetTypedSession(target);
        if (session == null || !session.IsLoaded)
        {
            Reply($"{target.PlayerName}'s WCS data is not loaded yet; try again in a moment.");
            return;
        }

        _progression.ApplySkillResetNow(target, session);
        AuditAdminAction(caller, "reset_skills", target.SteamID, $"reset skills for {target.PlayerName} via wcs_reset_skills");
        Reply(PluginCommandLogic.FormatResetSkillsReply(target.PlayerName));
        if (PluginCommandLogic.ShouldNotifyAdminTarget(caller?.Slot, target.Slot))
            _effects.PrintChat(target, "An admin reset your skills; spend your points with !spendskills.");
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
            else Server.PrintToConsole($"[WCS2] {message}");
        }

        if (caller != null && !_menus.IsWcsAdmin(caller))
        {
            Reply("Only WCS Admins (@wcs/admin) or the server console can run wcs_set_level.");
            return;
        }

        var args = new List<string>(Math.Max(0, info.ArgCount - 1));
        for (int i = 1; i < info.ArgCount; i++)
            args.Add(info.GetArg(i));

        if (!AdminSetLevelCommand.TryParse(args, out string query, out int requestedLevel, out string error))
        {
            Reply(error);
            return;
        }

        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            return;
        }
        var target = online[resolved.Index];

        var session = _progression.GetTypedSession(target);
        if (session == null || !session.IsLoaded)
        {
            Reply($"{target.PlayerName}'s WCS data is not loaded yet; try again in a moment.");
            return;
        }

        if (!_progression.TrySetRaceLevel(target, requestedLevel,
                out int oldLevel, out int newLevel, out int removedPoints, out string raceName))
        {
            Reply($"Failed to set {target.PlayerName}'s level (unknown active race?).");
            return;
        }

        string clampNote = PluginCommandLogic.FormatLevelClampNote(requestedLevel, newLevel);
        string trimNote = PluginCommandLogic.FormatLevelTrimNote(removedPoints);
        AuditAdminAction(caller, "set_level", target.SteamID,
            $"{target.PlayerName} {raceName} level {oldLevel} -> {newLevel}{clampNote}{trimNote} via wcs_set_level");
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
            else Server.PrintToConsole($"[WCS2] {message}");
        }

        if (!AdminGivePrestigeCommand.CanRun(caller == null, caller != null && _menus.IsWcsAdmin(caller)))
        {
            string command = prestige ? "wcs_give_prestige" : "wcs_set_bank";
            Reply($"Only WCS Admins (@wcs/admin) or the server console can run {command}.");
            return;
        }

        var args = new List<string>(Math.Max(0, info.ArgCount - 1));
        for (int i = 1; i < info.ArgCount; i++)
            args.Add(info.GetArg(i));

        bool parsed = prestige
            ? AdminGivePrestigeCommand.TryParse(args, out string query, out int levels, out string error)
            : AdminSetBankCommand.TryParse(args, out query, out levels, out error);
        if (!parsed)
        {
            Reply(error);
            return;
        }

        var online = Utilities.GetPlayers()
            .Where(pl => pl != null && pl.IsValid && !pl.IsBot && pl.Connected == PlayerConnectedState.Connected)
            .ToList();

        var resolved = OnlineTargetResolver.Resolve(
            online.Select(pl => (pl.SteamID, pl.PlayerName ?? string.Empty)).ToList(), query);
        if (!resolved.Found)
        {
            Reply(OnlineTargetResolver.FormatError(query, resolved, OnlineTargetErrorStyle.Admin));
            return;
        }
        var target = online[resolved.Index];

        var session = _progression.GetTypedSession(target);
        if (session == null || !session.IsLoaded)
        {
            Reply($"{target.PlayerName}'s WCS data is not loaded yet; try again in a moment.");
            return;
        }

        if (prestige)
        {
            if (!session.AllRaces.TryGetValue(session.CurrentRaceKey, out var race))
            {
                Reply("No active race progress found.");
                return;
            }
            int previous = race.PrestigeGranted;
            race.GrantPrestige(levels);
            session.MarkRaceDirty(race.RaceKey);
            _progression.SaveSession(session);
            _progression.ApplyClanTag(target, session);
            AuditAdminAction(caller, "give_prestige", target.SteamID,
                $"{target.PlayerName} {race.RaceKey} granted prestige {previous} -> {race.PrestigeGranted}");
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
            $"{target.PlayerName} bank {oldBank} -> {levels} via wcs_set_bank");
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
        AuditAdminAction(caller, "reload", 0UL, "wcs_reload");
        string configDir = Path.Combine(ModuleDirectory, "configs");
        _registry.EnsureConfigsSeeded(ModuleDirectory);
        _config = _registry.LoadConfig(configDir, fallback: _config);
        if (_config.MultikillXp == 0) _multikills = null;
        _log.SetMinimumLevel(_config.LogLevel);
        _updater.UpdateConfig(_config);
        _telemetry.UpdateConfig(_config);
        _progression.UpdateConfig(_config);
        _effects.UpdateConfig(_config);
        _bots.UpdateConfig(_config);
        _menus.UpdateConfig(_config);
        _shop.MaxItems = _config.ShopMaxItems;
        _registry.LoadAll(configDir);
        _progression.ValidateSessionRacesAfterReload();
        _engine.OnConfigReloaded();
        var gamedata = GamedataConfig.Load(configDir, _log);
        bool wasNative = _tracer.IsAvailable;
        _tracer.Reload(_config.UseNativeTrace, gamedata);
        if (wasNative && !_tracer.IsAvailable) AnnounceDashTeleport();
        _traceGeneration++;
        _traceVerifiedThisMap = false;
        _traceVerifyScheduled = false;
        ScheduleTraceProbe();
        ReloadMenuManagerConfig();
        EnsureServerTag();
        RestartRestedXpTimer();
        _registry.ValidateAgainstEngine(_engine.RegisteredPrimitives, _engine.RegisteredHandlers);
        string msg = PluginCommandLogic.FormatReloadSummary(
            _registry.Races.Count, _registry.Items.Count, _config.LogLevel,
            _config.UseNativeTrace, gamedata.ResolutionMode, _tracer.IsAvailable);
        if (caller != null) _effects.PrintChat(caller, msg);
        else Logger.LogInformation("[WCS2] {Msg}", msg);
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
        {
            string chatSummary = report.IsClean
                ? lines[0]
                : $"{lines[0]} Full list printed to your console.";
            _effects.PrintChat(caller, chatSummary);
            for (int i = 0; i < lines.Count; i++)
                caller.PrintToConsole($"[WCS2] {lines[i]}");
        }
        else
        {
            for (int i = 0; i < lines.Count; i++)
                Server.PrintToConsole($"[WCS2] {lines[i]}");
        }
    }

    private void AnnounceDashTeleport()
    {
        Server.PrintToChatAll($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}Teleport has switched to {ChatColors.Yellow}Dash-Teleport{ChatColors.Default} for all players.");
    }

    private void ScheduleTraceProbe(int attempt = 1, TraceProbePolicy? series = null)
    {
        if (_unloaded || _traceVerifiedThisMap || _traceVerifyScheduled || !_config.UseNativeTrace || !_tracer.IsAvailable)
            return;

        int generation = _traceGeneration;
        _traceVerifyScheduled = true;
        AddTimer(attempt == 1 ? 0.5f : 1f, () =>
        {
            if (_unloaded || generation != _traceGeneration) return;
            _traceVerifyScheduled = false;
            if (!_tracer.IsAvailable || _traceVerifiedThisMap) return;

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
            _traceVerifiedThisMap = true;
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
        if (_config.RestedXpEnabled && _config.RestedXpOnlineIntervalSeconds > 0)
        {
            _restedXpTimer = AddTimer(_config.RestedXpOnlineIntervalSeconds, () => _progression.TickOnlineRestedXp(), TimerFlags.REPEAT);
        }
    }

    private void RegisterTimers()
    {
        RestartRestedXpTimer();

        // Periodic background flush of dirty player sessions
        try { _saveTimer?.Kill(); } catch { }
        _saveTimer = AddTimer(60f, () => { _progression.SaveAllDirty(); _raceStats.Flush(); }, TimerFlags.REPEAT);

        // Periodic bot ability / ultimate triggers
        try { _botAbilityTimer?.Kill(); } catch { }
        _botAbilityTimer = AddTimer(8f, () => _bots.TryTriggerBotAbilities(), TimerFlags.REPEAT);

        // Periodic check for timed XP multiplier event expiry (survives map changes and wcs_reload)
        try { _xpMultiplierTimer?.Kill(); } catch { }
        _xpMultiplierTimer = AddTimer(5f, () =>
        {
            if (_unloaded) return;
            if (_progression.XpMultiplier.CheckAndExpire(DateTimeOffset.UtcNow))
            {
                _log.LogInformation("[WCS2] Timed XP multiplier event expired — returned to 1x.");
                Server.PrintToChatAll($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}XP event ended — XP multiplier returned to {ChatColors.Yellow}1x{ChatColors.Default}.");
            }
        }, TimerFlags.REPEAT);
    }

    // --- Race/Skill Lifecycle & Audio Hooks ---

    // Enables per-tick position history recording only when the player's race or active shop items use rewind
    private void UpdateRewindTracking(CCSPlayerController player, PlayerSession session, RaceDefinition? race)
    {
        bool needsRewind = race?.HasRewindSkill == true;
        if (!needsRewind && session.HasActiveItems)
        {
            for (int i = 0; i < session.ActiveItemCount; i++)
            {
                var (itemKey, count) = session.GetActiveItemAt(i);
                if (count > 0 && _registry.GetItem(itemKey)?.HasRewind == true)
                {
                    needsRewind = true;
                    break;
                }
            }
        }
        _state.SetRewindTracking(player.Slot, needsRewind);
    }

    private void ResetWithinLife(CCSPlayerController player, PlayerSession session)
    {
        var shield = player.PawnIsAlive
            ? _state.GetCustomData<EnergyShield>(player, EnergyShield.Key)?.ForSameLife(session.ActiveItems)
            : null;
        _engine.CleanupPlayer(player, session);
        _state.ResetTransientState(player, isDisconnect: false);
        if (shield != null)
            _state.SetCustomData(player, EnergyShield.Key, shield);
    }

    // Tears down the previous race's effects and immediately applies the new race if the player is currently alive
    private void HandleRaceChanged(CCSPlayerController player, PlayerSession session, RaceDefinition newRace)
    {
        if (!player.IsValid) return;
        ResetWithinLife(player, session);
        _weapons.ClearRestrictions(player);

        if (player.PawnIsAlive)
        {
            UpdateRewindTracking(player, session, newRace);

            // Slay or re-apply cleanly on immediate race change (classic WCS behavior when changerace_next_round=0)
            switch (PluginEventLogic.RestrictionMode(newRace.AllowedWeapons.Count, newRace.RestrictedWeapons.Count))
            {
                case WeaponRestrictionMode.Allowlist:
                    _weapons.RestrictAllExcept(player, newRace.AllowedWeapons);
                    break;
                case WeaponRestrictionMode.Blocklist:
                    _weapons.RestrictWeapons(player, newRace.RestrictedWeapons);
                    break;
            }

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
        var activeItems = _shop.GetActiveItemSummaries(session);
        bool isFeaturedRace = _progression.IsFeaturedRace(session.CurrentRaceKey);
        if (!KillRecapFormatter.ShouldScheduleSpawnSummary(
                player.IsBot, player.IsValid, activeSkills.Count, activeItems.Count, isFeaturedRace))
            return;

        int slot = player.Slot;
        ulong steamId = player.SteamID;
        var skillsSnapshot = activeSkills.ToList();
        var itemsSnapshot = activeItems;
        string? featuredNote = isFeaturedRace
            ? $"Featured Race of the Week ({FeaturedRaceHelper.FormatBonusPercent(_config.FeaturedRaceXpFactor)} XP)"
            : null;

        // Short debounce avoids duplicate summaries when CS2 triggers back-to-back spawns on team join/round restart
        _state.CancelPlayerTimers(player, "spawn_summary");
        _state.SchedulePlayerTimer(player, 0.35f, () =>
        {
            if (_unloaded) return;
            var live = Utilities.GetPlayerFromSlot(slot);
            if (!PluginEventLogic.IsSameHuman(steamId, live != null, live?.IsValid ?? false, live?.IsBot ?? true, live?.SteamID ?? 0UL) || !live!.PawnIsAlive)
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
        int attHp = (attacker.PawnIsAlive && attPawn != null && attPawn.IsValid) ? Math.Max(0, attPawn.Health) : 0;

        return KillRecapFormatter.BuildHtml(
            attacker.PlayerName, rawWeapon, isHeadshot,
            attRace?.Name ?? attSession?.CurrentRaceKey ?? "Unknown",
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

        AddTimer(0.4f, () =>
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
                string body = Hud.ToastState.Plain(html.Replace("KILLED BY</b>", "Killed by</b>"));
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
                switch (PluginEventLogic.RestrictionMode(race.AllowedWeapons.Count, race.RestrictedWeapons.Count))
                {
                    case WeaponRestrictionMode.Allowlist:
                        _weapons.RestrictAllExcept(player, race.AllowedWeapons);
                        break;
                    case WeaponRestrictionMode.Blocklist:
                        _weapons.RestrictWeapons(player, race.RestrictedWeapons);
                        break;
                }

                UpdateRewindTracking(player, session, race);
                _engine.TriggerRaceLifecycleActions(SkillTrigger.PlayerSpawn, player, session, race);
            }
            _shop.ReapplySpawnItems(player, session, sameLife: true);
        }
    }

    // SayText2 carries the sender separately from the chat text and recipients.
    private HookResult OnPrestigeChat(UserMessage message)
    {
        if (_unloaded || !PrestigeDisplay.IsPlayerChat(message.ReadString("messagename")))
            return HookResult.Continue;

        int index = message.ReadInt("entityindex");
        if (index <= 0 || index > Server.MaxPlayers) return HookResult.Continue;
        var player = Utilities.GetPlayerFromIndex(index);
        if (player is not { IsValid: true, IsBot: false } ||
            _progression.GetTypedSession(player) is not { IsLoaded: true } session ||
            session.SteamId != player.SteamID) return HookResult.Continue;

        string name = message.ReadString("param1");
        string display = PrestigeDisplay.Name(name, session.TotalPrestige);
        if (display != name) message.SetString("param1", display);
        return HookResult.Continue;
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

    // Intercepts UserMessage 208 (soundevent) and drops footstep audio packets emitted by silent-footstep players
    private HookResult OnFootstepSoundMessage(UserMessage um)
    {
        if (!_state.HasAnySilentFootsteps())
            return HookResult.Continue;

        uint soundEvent = um.ReadUInt("soundevent_hash");
        if (!FootstepSoundEvents.Contains(soundEvent))
            return HookResult.Continue;

        int entityIndex = um.ReadInt("source_entity_index");
        if (entityIndex <= 0 || !_state.IsSilentFootstepsEntity(entityIndex))
            return HookResult.Continue;

        var pawn = Utilities.GetEntityFromIndex<CCSPlayerPawn>(entityIndex);
        if (pawn == null || !pawn.IsValid)
            return HookResult.Continue;

        var controller = pawn.OriginalController?.Value ?? pawn.Controller?.Value?.As<CCSPlayerController>();
        if (controller == null || !controller.IsValid || !_state.IsSilentFootsteps(controller.Slot))
            return HookResult.Continue;

        um.Recipients.Clear();
        return HookResult.Stop;
    }
}
