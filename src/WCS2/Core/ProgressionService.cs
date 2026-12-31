using System.Globalization;
using System.Text;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Data;
using WCS2.Skills;
using WCS2.Skills.Primitives;

namespace WCS2.Core;

/// <summary>Parsed action for the <c>wcs_xp_multiplier</c> command.</summary>
public enum XpMultiplierAction
{
    Status,
    Reset,
    Set
}

/// <summary>Parsed arguments for <c>wcs_xp_multiplier [&lt;factor&gt; [minutes]|reset]</c>.</summary>
public readonly record struct XpMultiplierCommand(XpMultiplierAction Action, float Multiplier, int DurationMinutes);

/// <summary>
/// Thread-safe runtime XP multiplier event state (0.1x–10.0x) with optional wall-clock UTC duration.
/// Survives map changes and <c>wcs_reload</c>; resets to 1.0x on server/plugin restart.
/// </summary>
public sealed class XpMultiplierState
{
    public const float MinMultiplier = 0.1f;
    public const float MaxMultiplier = 10.0f;
    public const int MaxDurationMinutes = 10080; // 7 days

    private float _multiplier = 1.0f;
    private DateTimeOffset? _expiresUtc;

    /// <summary>
    /// Pure XP scaling helper: exact identity at 1.0x, zero/negative unchanged, and small positive
    /// gains clamped to at least 1 XP so fractional multipliers never silently zero out earned XP.
    /// </summary>
    public static int Apply(int baseXp, float multiplier)
    {
        if (baseXp <= 0) return 0;
        if (!float.IsFinite(multiplier) || MathF.Abs(multiplier - 1.0f) < 0.0001f)
            return baseXp;
        return Math.Max(1, (int)Math.Round(baseXp * multiplier, MidpointRounding.AwayFromZero));
    }

    public static string FormatMultiplier(float multiplier)
        => $"{multiplier.ToString("0.##", CultureInfo.InvariantCulture)}x";

    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero) return "0s";
        if (remaining.TotalMinutes < 1.0)
            return $"{Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))}s";
        int totalMinutes = (int)Math.Ceiling(remaining.TotalMinutes);
        int hours = totalMinutes / 60;
        int mins = totalMinutes % 60;
        return hours > 0
            ? (mins > 0 ? $"{hours}h {mins}m" : $"{hours}h")
            : $"{mins}m";
    }

    public static bool TryParseArgs(IReadOnlyList<string> args, out XpMultiplierCommand command, out string error)
    {
        command = new XpMultiplierCommand(XpMultiplierAction.Status, 1.0f, 0);
        error = string.Empty;

        if (args.Count == 0)
            return true;

        string first = args[0].Trim();
        if (first.Equals("reset", StringComparison.OrdinalIgnoreCase)
            || first.Equals("off", StringComparison.OrdinalIgnoreCase)
            || first.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count > 1)
            {
                error = "Usage: wcs_xp_multiplier [<factor 0.1..10.0> [minutes] | reset]";
                return false;
            }
            command = new XpMultiplierCommand(XpMultiplierAction.Reset, 1.0f, 0);
            return true;
        }

        if (args.Count > 2)
        {
            error = "Usage: wcs_xp_multiplier [<factor 0.1..10.0> [minutes] | reset]";
            return false;
        }

        if (!float.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out float factor)
            || !float.IsFinite(factor)
            || factor < MinMultiplier
            || factor > MaxMultiplier)
        {
            error = $"Invalid XP multiplier '{first}'. Expected a number between {MinMultiplier.ToString("0.0", CultureInfo.InvariantCulture)} and {MaxMultiplier.ToString("0.0", CultureInfo.InvariantCulture)}.";
            return false;
        }

        int minutes = 0;
        if (args.Count == 2)
        {
            string second = args[1].Trim();
            if (!int.TryParse(second, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes)
                || minutes < 0
                || minutes > MaxDurationMinutes)
            {
                error = $"Invalid duration '{second}'. Expected integer minutes between 0 (unlimited) and {MaxDurationMinutes}.";
                return false;
            }
        }

        if (MathF.Abs(factor - 1.0f) < 0.0001f)
        {
            command = new XpMultiplierCommand(XpMultiplierAction.Reset, 1.0f, 0);
            return true;
        }

        command = new XpMultiplierCommand(XpMultiplierAction.Set, factor, minutes);
        return true;
    }

    public float GetEffectiveMultiplier(DateTimeOffset utcNow)
    {
        CheckAndExpire(utcNow);
        return _multiplier;
    }

    public (float Multiplier, TimeSpan? Remaining) GetStatus(DateTimeOffset utcNow)
    {
        CheckAndExpire(utcNow);
        TimeSpan? remaining = _expiresUtc.HasValue ? _expiresUtc.Value - utcNow : null;
        if (remaining.HasValue && remaining.Value < TimeSpan.Zero)
            remaining = TimeSpan.Zero;
        return (_multiplier, remaining);
    }

    /// <summary>
    /// Checks whether a timed event has expired at <paramref name="utcNow"/>.
    /// Returns <c>true</c> once on the transition back to 1.0x so callers can broadcast expiry.
    /// </summary>
    public bool CheckAndExpire(DateTimeOffset utcNow)
    {
        if (_expiresUtc.HasValue && utcNow >= _expiresUtc.Value)
        {
            bool wasActive = MathF.Abs(_multiplier - 1.0f) >= 0.0001f;
            _multiplier = 1.0f;
            _expiresUtc = null;
            return wasActive;
        }
        return false;
    }

    public bool Reset()
    {
        bool wasActive = MathF.Abs(_multiplier - 1.0f) >= 0.0001f || _expiresUtc.HasValue;
        _multiplier = 1.0f;
        _expiresUtc = null;
        return wasActive;
    }

    public void Set(float multiplier, int durationMinutes, DateTimeOffset utcNow)
    {
        float clamped = float.IsFinite(multiplier)
            ? Math.Clamp(multiplier, MinMultiplier, MaxMultiplier)
            : 1.0f;
        if (MathF.Abs(clamped - 1.0f) < 0.0001f)
        {
            Reset();
            return;
        }

        int clampedMinutes = Math.Clamp(durationMinutes, 0, MaxDurationMinutes);
        _multiplier = clamped;
        _expiresUtc = clampedMinutes > 0 ? utcNow.AddMinutes(clampedMinutes) : null;
    }

    public string FormatStatus(DateTimeOffset utcNow)
    {
        var (mult, remaining) = GetStatus(utcNow);
        if (MathF.Abs(mult - 1.0f) < 0.0001f)
            return "XP multiplier is 1x (default).";

        string durationText = remaining.HasValue
            ? $"{FormatRemaining(remaining.Value)} remaining"
            : "no time limit (resets on command or server restart)";
        return $"XP multiplier is {FormatMultiplier(mult)} ({durationText}).";
    }
}

// Coordinates player session caching, async database hydration/persistence, XP and rested-XP
// progression, level-bank withdrawals, skill spending/resets, and race-change validation.
public sealed class ProgressionService : ISessionProvider
{
    internal SkillWorld World { get; init; } = SkillWorld.Live;
    private static readonly TimeSpan DbLoadRetryCooldown = TimeSpan.FromSeconds(15);

    private readonly XpMultiplierState _xpMultiplier = new();
    private readonly NemesisTracker _nemesis = new();
    private readonly MostWantedTracker _mostWanted = new();
    private readonly ReviveContractTracker _reviveContracts = new();
    private readonly PredictionTracker _predictions = new();
    private readonly HashSet<ulong> _predictHintShownThisRound = new();
    // First spawn race per human player this round (WCS-96); cleared at round end / map change.
    private readonly Dictionary<ulong, TeamDiversityBonusHelper.Entry> _spawnRacesThisRound = new();
    private readonly HashSet<ulong> _minPlayersNotifiedThisRound = new();
    private readonly ForgottenSessionTombstone _forgottenSessions = new();
    private readonly BasePlugin _plugin;
    private WcsConfig _config;
    private readonly RaceRegistry _registry;
    private readonly IWcsRepository _repo;
    private readonly IEffectsService _effects;
    private readonly ILogger _logger;
    private readonly Dictionary<int, PlayerSession> _sessionsBySlot = new();
    private readonly Dictionary<ulong, PlayerSession> _sessionsBySteam = new();
    private volatile bool _unloaded;

    public ProgressionService(
        BasePlugin plugin,
        WcsConfig config,
        RaceRegistry registry,
        IWcsRepository repo,
        IEffectsService effects,
        ILogger logger)
    {
        _plugin = plugin;
        _config = config;
        _registry = registry;
        _repo = repo;
        _effects = effects;
        _logger = logger;

        if (_repo is SqliteWcsRepository sqliteRepo)
        {
            sqliteRepo.OnSaveFailed += HandleSaveFailed;
        }
    }

    // --- Lifecycle & Reload Maintenance ---

    public void MarkUnloaded() => _unloaded = true;

    // Re-marks failed race writes dirty on the game thread, or triggers bounded snapshot recovery if the player disconnected
    private void HandleSaveFailed(ulong steamId, IReadOnlyList<string> failedRaceKeys, Action retryDisconnectedSnapshot)
    {
        if (_unloaded)
        {
            retryDisconnectedSnapshot();
            return;
        }
        World.NextFrame(() =>
        {
            if (_unloaded)
            {
                retryDisconnectedSnapshot();
                return;
            }
            if (_sessionsBySteam.TryGetValue(steamId, out var session))
            {
                session.MarkRacesDirty(failedRaceKeys);
            }
            else
            {
                retryDisconnectedSnapshot();
            }
        });
    }

    public void OnRoundStart(bool warmup = false)
    {
        foreach (var session in _sessionsBySlot.Values)
            if (session.IsLoaded && !session.IsBot && !warmup) session.MapSession.StartRound();
        _minPlayersNotifiedThisRound.Clear();
        _reviveContracts.Clear();
        _predictions.Clear();
        _predictHintShownThisRound.Clear();
    }

    public void OnMapChange()
    {
        _nemesis.Clear();
        _mostWanted.Clear();
        _reviveContracts.Clear();
        _predictions.Clear();
        _predictHintShownThisRound.Clear();
        _spawnRacesThisRound.Clear();
        _minPlayersNotifiedThisRound.Clear();
        foreach (var session in _sessionsBySlot.Values)
        {
            session.ResetAllCooldowns();
            session.ClearItems();
            session.ClearRoundPurchases();
            session.LastDeathOrigin = null;
            session.LastDeathWeapons.Clear();
            session.LastSafeOrigin = null;
            session.UltimateBlocked = false;
            session.SkillsDisabled = false;
            session.LastBotRandomizedRound = -1;
            session.MapSession.Reset();
        }
    }

    // Reconciles active sessions after a config hot-reload, migrating players off removed races onto the default race
    public void ValidateSessionRacesAfterReload()
    {
        string fallbackKey = _registry.GetDefaultRace(_config.DefaultRace)?.Key ?? _config.DefaultRace;
        // Snapshot: OnRaceChanged runs full lifecycle/primitive execution, which can add or
        // remove sessions (spawn/disconnect) while this loop is enumerating.
        foreach (var session in _sessionsBySlot.Values.ToArray())
        {
            if (!string.IsNullOrEmpty(session.PendingRaceKey) && _registry.GetRace(session.PendingRaceKey) == null)
            {
                session.PendingRaceKey = null;
            }

            if (_registry.GetRace(session.CurrentRaceKey) == null && !string.IsNullOrEmpty(fallbackKey))
            {
                session.CurrentRaceKey = fallbackKey;
                session.GetOrCreateRaceProgress(fallbackKey);
                session.ResetAllCooldowns();
                if (!session.IsBot && session.IsLoaded)
                {
                    session.MarkRaceDirty(fallbackKey);
                    SaveSession(session);
                }

                var player = World.Find(session.Slot);
                if (player != null && World.EntityValid(player))
                {
                    ApplyClanTag(player, session);
                    var fallbackRace = _registry.GetRace(fallbackKey);
                    if (fallbackRace != null)
                        OnRaceChanged?.Invoke(player, session, fallbackRace);
                }
            }
        }
    }

    public void UpdateConfig(WcsConfig config) => _config = config;

    public event Action<CCSPlayerController, PlayerSession, RaceDefinition>? OnRaceChanged;
    public event Action<CCSPlayerController, PlayerSession>? OnSkillsReset;

    // --- Session Lookup & Queries ---

    public PlayerSession? GetSessionBySlot(int slot)
        => _sessionsBySlot.TryGetValue(slot, out var s) ? s : null;

    public (int Loaded, int Total) GetSessionCounts()
    {
        int total = _sessionsBySlot.Count;
        int loaded = 0;
        foreach (var session in _sessionsBySlot.Values)
        {
            if (session.IsLoaded) loaded++;
        }
        return (loaded, total);
    }

    // Resolves a player's session by slot (verifying identity) or falls back to SteamID and rebinds if the slot shifted
    public PlayerSession? GetTypedSession(CCSPlayerController? player)
    {
        if (player == null || !World.EntityValid(player)) return null;
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player) || World.IsHltv(player) || steamId == 0;

        if (_sessionsBySlot.TryGetValue(slot, out var s))
        {
            if (s.IsBot == isBot && (isBot || s.SteamId == steamId))
                return s;
        }

        if (!isBot && steamId > 0 && _sessionsBySteam.TryGetValue(steamId, out s))
        {
            if (s.Slot != slot && _sessionsBySlot.TryGetValue(s.Slot, out var oldSlotSession) && ReferenceEquals(oldSlotSession, s))
            {
                _sessionsBySlot.Remove(s.Slot);
            }
            s.Slot = slot;
            _sessionsBySlot[slot] = s;
            return s;
        }
        return null;
    }

    public IPlayerSession? GetSession(CCSPlayerController player) => GetTypedSession(player);

    public RaceDefinition? GetRace(string raceKey) => _registry.GetRace(raceKey);

    public ItemDefinition? GetItem(string itemKey) => _registry.GetItem(itemKey);

    public IReadOnlyList<CCSPlayerController> GetAlivePlayers(CsTeam? team = null)
    {
        var list = new List<CCSPlayerController>();
        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || !World.Connected(p)) continue;
            if (!World.PawnAlive(p)) continue;
            if (team.HasValue && World.Team(p) != team.Value) continue;
            list.Add(p);
        }
        return list;
    }

    public bool IsFriendlyFireAllowed() => _config.FfaEnabled;


    private static bool CanRetryDbLoad(PlayerSession session)
        => session.LastLoadFailedAt == null || (DateTimeOffset.UtcNow - session.LastLoadFailedAt.Value) >= DbLoadRetryCooldown;

    public int GetRequiredXp(int currentLevel)
        => RequiredXp(currentLevel, _config);

    private static int RequiredXp(int currentLevel, WcsConfig config)
    {
        int interval = Math.Max(WcsConfig.MinXpInterval, config.XpInterval);
        return interval * Math.Max(1, currentLevel);
    }

    // --- Session Creation, DB Hydration & Persistence ---

    // Ensures a valid session exists for the player, evicting stale slot occupants or triggering async DB hydration
    public void EnsureSession(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player)) return;
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player) || World.IsHltv(player) || steamId == 0;

        AttachSession(slot, steamId, isBot, World.Name(player), World.PawnAlive(player),
            session => LoadHumanFromDb(player, session, attempt: 0));
    }

    internal void AttachSession(int slot, ulong steamId, bool isBot, string? name, bool alive,
        Action<PlayerSession> load)
    {
        if (!isBot && _forgottenSessions.IsForgotten(steamId))
            return;

        if (_sessionsBySlot.TryGetValue(slot, out var existing))
        {
            if (existing.IsBot == isBot && (isBot || existing.SteamId == steamId))
            {
                existing.PlayerName = name ?? existing.PlayerName;
                if (!isBot && !existing.IsLoaded && !existing.IsLoadingFromDb && CanRetryDbLoad(existing))
                {
                    existing.SpawnedBeforeDbLoad |= alive;
                    load(existing);
                }
                return;
            }

            // Stale session from a previous occupant (e.g. missed disconnect or human authorized after steamId==0)
            if (!existing.IsBot)
            {
                if (existing.IsLoaded)
                    SaveSession(existing);
                if (_sessionsBySteam.TryGetValue(existing.SteamId, out var mapped) && ReferenceEquals(mapped, existing))
                    _sessionsBySteam.Remove(existing.SteamId);
            }
            _sessionsBySlot.Remove(slot);
        }

        // Reattach an existing human session if the player reconnected or moved to a different server slot
        if (!isBot && steamId > 0 && _sessionsBySteam.TryGetValue(steamId, out var existingSteam))
        {
            bool slotChanged = existingSteam.Slot != slot;
            if (slotChanged && _sessionsBySlot.TryGetValue(existingSteam.Slot, out var oldRef) && ReferenceEquals(oldRef, existingSteam))
                _sessionsBySlot.Remove(existingSteam.Slot);
            existingSteam.Slot = slot;
            existingSteam.PlayerName = name ?? existingSteam.PlayerName;
            _sessionsBySlot[slot] = existingSteam;

            // Restart DB hydration if still unloaded and either the slot changed (invalidating any in-flight load)
            // or no load is currently running and the failure retry cooldown has elapsed.
            if (!existingSteam.IsLoaded && (slotChanged || (!existingSteam.IsLoadingFromDb && CanRetryDbLoad(existingSteam))))
            {
                if (slotChanged)
                    existingSteam.LastLoadFailedAt = null;
                existingSteam.SpawnedBeforeDbLoad |= alive;
                load(existingSteam);
            }
            return;
        }

        // Allocate a placeholder session immediately; humans start unloaded until async DB hydration completes
        var defaultRace = _registry.GetDefaultRace(_config.DefaultRace)?.Key ?? _config.DefaultRace;
        var session = new PlayerSession
        {
            SteamId = steamId,
            Slot = slot,
            PlayerName = name ?? "Player",
            IsBot = isBot,
            CurrentRaceKey = defaultRace,
            MenuType = _config.DefaultMenuType,
            LastConnect = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            SpawnedBeforeDbLoad = !isBot && alive
        };
        session.GetOrCreateRaceProgress(defaultRace);

        _sessionsBySlot[slot] = session;
        if (!isBot && steamId > 0)
        {
            _sessionsBySteam[steamId] = session;
            load(session);
        }
        else
        {
            session.IsLoaded = true;
        }
    }

    internal bool RestoreProfile(PlayerSession cur, LoadedPlayerData data, long now)
    {
        ArgumentNullException.ThrowIfNull(data.Player);
        // Returning player: hydrate preferences, race levels, and skill allocations from DB records
        var validRace = _registry.GetRace(data.Player.CurrentRace)?.Key
                        ?? _registry.GetDefaultRace(_config.DefaultRace)?.Key
                        ?? _config.DefaultRace;
        cur.ClearRaces();
        cur.CurrentRaceKey = validRace;
        // Reconcile persisted values against sanity bounds and current config caps
        // (M11): corrupt/manipulated rows or a shrunk race config must not hydrate
        // negative or over-cap progression that then persists again on save.
        // Unknown/disabled races keep their values (generic bounds only) so
        // re-enabling a race restores its progress untouched.
        bool reconciled = false;
        int ClampTracked(int value, int min, int max)
        {
            int clamped = Math.Clamp(value, min, max);
            if (clamped != value) reconciled = true;
            return clamped;
        }
        cur.BankLevel = ClampTracked(data.Player.BankLevel, 0, Data.SqliteWcsRepository.MaxSaneProgressionValue);
        cur.RestedXp = _config.RestedXpPoolCap > 0
            ? ClampTracked(data.Player.RestedXp, 0, _config.RestedXpPoolCap)
            : ClampTracked(data.Player.RestedXp, 0, Data.SqliteWcsRepository.MaxSaneProgressionValue);
        cur.MenuType = string.IsNullOrWhiteSpace(data.Player.MenuType) ? _config.DefaultMenuType : data.Player.MenuType;
        cur.MenuSelectKey = string.Equals(data.Player.MenuSelectKey, "E", StringComparison.OrdinalIgnoreCase) ? "E" : "F";
        cur.InspectUltimate = data.Player.InspectUltimate;
        cur.UltimateNotifications = data.Player.UltimateNotifications ?? string.Empty;
        cur.UltimateSounds = data.Player.UltimateSounds;
        cur.SkillSounds = data.Player.SkillSounds;
        cur.SkillSoundVolume = data.Player.SkillSoundVolume is int volume
            ? ClampTracked(volume, 0, 100)
            : null;
        cur.EffectQuality = ClampTracked(data.Player.EffectQuality, 0, 3);
        cur.KillRecapEnabled = data.Player.KillRecapEnabled;
        cur.KillRecapSeconds = data.Player.KillRecapSeconds is 3 or 5 or 7 or 10 or 15
            ? data.Player.KillRecapSeconds
            : 7;
        cur.ShopAutoBuyEnabled = data.Player.ShopAutoBuyEnabled;
        cur.WeeklyHudEnabled = data.Player.WeeklyHudEnabled;
        cur.HudPreference = Hud.HudPreference.Parse(data.Player.HudPreference);
        cur.EffectsHudEnabled = data.Player.EffectsHudEnabled;
        cur.WeeklyHudPosition = data.Player.WeeklyHudPosition;
        cur.SkillHudPosition = data.Player.SkillHudPosition;
        cur.ItemHudEnabled = data.Player.ItemHudEnabled;
        cur.SpawnTextEnabled = data.Player.SpawnTextEnabled;
        cur.SpectatorInfoEnabled = data.Player.SpectatorInfoEnabled;
        cur.SetFavoriteRaceKeys(PlayerSession.ParseFavoriteRaceKeys(data.Player.FavoriteRaces));
        cur.Weekly = WeeklyBook.Parse(data.Player.WeeklyProgress);
        cur.DailyQuest = DailyQuestProgress.Parse(data.Player.QuestDate, data.Player.QuestProgress);
        cur.RecordRecentRace(cur.CurrentRaceKey);
        cur.LastConnect = data.Player.LastConnect;

        foreach (var r in data.Races)
        {
            var rp = cur.GetOrCreateRaceProgress(r.RaceKey, initializeAtLevelOne: false);
            var raceDef = _registry.GetRace(r.RaceKey);
            int effectiveMax = raceDef?.GetEffectiveMaxLevel() ?? 0;
            int levelCap = effectiveMax > 0
                ? Math.Min(effectiveMax, SqliteWcsRepository.MaxSaneProgressionValue)
                : SqliteWcsRepository.MaxSaneProgressionValue;
            rp.Xp = ClampTracked(r.Xp, 0, SqliteWcsRepository.MaxSaneProgressionValue);
            rp.Level = ClampTracked(r.Level, 0, levelCap);
            rp.Unused = ClampTracked(r.Unused, 0, SqliteWcsRepository.MaxSaneProgressionValue);
            rp.Prestige = _config.PrestigeMax > 0
                ? ClampTracked(r.Prestige, 0, _config.PrestigeMax)
                : ClampTracked(r.Prestige, 0, SqliteWcsRepository.MaxSaneProgressionValue);
            rp.PrestigeGranted = ClampTracked(r.PrestigeGranted, 0, SqliteWcsRepository.MaxSaneProgressionValue);
            rp.PrestigeLevels = ClampTracked(r.PrestigeLevels, 0, SqliteWcsRepository.MaxSaneProgressionValue);
            rp.MasteryKills = Math.Max(0, r.MasteryKills);
            int masteryTierCap = Math.Max(0, _config.MasteryKillThresholds?.Count ?? 0);
            rp.MasteryTier = masteryTierCap > 0
                ? ClampTracked(r.MasteryTier, 0, masteryTierCap)
                : Math.Max(0, r.MasteryTier);
            if (reconciled)
                cur.MarkRaceDirty(r.RaceKey);
        }
        foreach (var s in data.Skills)
        {
            var rp = cur.GetOrCreateRaceProgress(s.RaceKey, initializeAtLevelOne: false);
            var skillDef = _registry.GetRace(s.RaceKey)?.Skills
                .FirstOrDefault(sk => string.Equals(sk.Key, s.SkillKey, StringComparison.OrdinalIgnoreCase));
            int skillCap = skillDef != null
                ? Math.Clamp(skillDef.MaxLevel, 0, SqliteWcsRepository.MaxSaneProgressionValue)
                : SqliteWcsRepository.MaxSaneProgressionValue;
            rp.Skills[s.SkillKey] = ClampTracked(s.Level, 0, skillCap);
            if (reconciled)
                cur.MarkRaceDirty(s.RaceKey);
        }
        if (reconciled)
        {
            cur.IsDirty = true;
            _logger?.LogWarning(
                "[WCS2] Reconciled out-of-range persisted progression for SteamID {SteamId} " +
                "against current caps; corrected values will be saved.", cur.SteamId);
        }
        bool createdCurrentRace = !cur.AllRaces.ContainsKey(cur.CurrentRaceKey);
        cur.GetOrCreateRaceProgress(cur.CurrentRaceKey);

        // Offline Rested XP accrual (up to 7 days)
        if (_config.RestedXpEnabled && cur.LastConnect > 0 && _config.RestedXpOfflineIntervalSeconds > 0)
        {
            long elapsed = Math.Clamp(now - cur.LastConnect, 0, _config.RestedXpOfflineMaxSeconds);
            int gained = (int)(elapsed / _config.RestedXpOfflineIntervalSeconds);
            int capped = ApplyRestedXpAccrual(cur.RestedXp, gained, _config.RestedXpPoolCap);
            if (capped != cur.RestedXp)
            {
                cur.RestedXp = capped;
                cur.IsDirty = true;
            }
        }

        cur.LastConnect = now;
        cur.IsLoaded = true;
        cur.IsLoadingFromDb = false;
        cur.LastLoadFailedAt = null;
        if (createdCurrentRace)
            cur.MarkRaceDirty(cur.CurrentRaceKey);

        bool spawnedBeforeLoad = cur.SpawnedBeforeDbLoad;
        cur.SpawnedBeforeDbLoad = false;
        return spawnedBeforeLoad;
    }

    // Loads a human player's profile asynchronously, hydrates the live session on the game thread, and retries once on failure
    private void LoadHumanFromDb(CCSPlayerController player, PlayerSession session, int attempt)
    {
        if (_unloaded) return;
        session.IsLoadingFromDb = true;
        int loadGen = ++session.DbLoadGeneration;
        ulong steamId = session.SteamId;
        int slot = session.Slot;
        string playerName = session.PlayerName;
        string placeholderRace = session.CurrentRaceKey;

        _ = Task.Run(async () =>
        {
            try
            {
                var data = await _repo.LoadPlayerAsync(steamId);
                if (_unloaded) return;

                // Hydrate session immediately before running optional rank query so spawn skills are never delayed
                World.NextFrame(() =>
                {
                    if (_unloaded || session.DbLoadGeneration != loadGen) return;
                    if (!_sessionsBySlot.TryGetValue(slot, out var cur) || !ReferenceEquals(cur, session))
                    {
                        session.IsLoadingFromDb = false;
                        return;
                    }

                    var p = World.Find(slot);
                    if (p == null || !World.EntityValid(p) || World.IsBot(p) || World.SteamId(p) != steamId)
                    {
                        cur.IsLoadingFromDb = false;
                        return;
                    }

                    cur.PlayerName = World.Name(p) ?? playerName;

                    if (data.Player == null)
                    {
                        // Brand-new player: grant configured new_player_bank_bonus
                        cur.ClearRaces();
                        cur.BankLevel = _config.NewPlayerBankBonus;
                        cur.CurrentRaceKey = _registry.GetDefaultRace(_config.DefaultRace)?.Key ?? _config.DefaultRace;
                        cur.GetOrCreateRaceProgress(cur.CurrentRaceKey);
                        cur.IsLoaded = true;
                        cur.IsLoadingFromDb = false;
                        cur.LastLoadFailedAt = null;
                        cur.SpawnedBeforeDbLoad = false;
                        cur.MarkRaceDirty(cur.CurrentRaceKey);
                        SaveSession(cur);

                        if (_config.NewPlayerBankBonus > 0)
                        {
                            _effects.PrintChat(p, $"Welcome! You received {_config.NewPlayerBankBonus} bonus levels in your Level Bank (!wcsbank).");
                        }
                    }
                    else
                    {
                        bool spawnedBeforeLoad = RestoreProfile(cur, data, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

                        // If the player spawned before DB hydration finished (even if their saved race equals the default race),
                        // re-apply their real race skills, lifecycle actions, and shop items now.
                        if (World.PawnAlive(p) && (spawnedBeforeLoad || !cur.CurrentRaceKey.Equals(placeholderRace, StringComparison.OrdinalIgnoreCase)))
                        {
                            var loadedRace = _registry.GetRace(cur.CurrentRaceKey);
                            if (loadedRace != null)
                                OnRaceChanged?.Invoke(p, cur, loadedRace);
                        }
                    }

                    ApplyClanTag(p, cur);
                });

                // Run rank query AFTER session hydration so connect storms never stall gameplay hydration
                if (data.Player != null && _config.TopAnnouncementEnable && !_unloaded)
                {
                    try
                    {
                        var (rank, totalPlayers, _) = await _repo.GetPlayerRankAsync(steamId);
                        if (_unloaded) return;
                        if (rank > 0 && rank <= _config.TopAnnouncementLimit)
                        {
                            World.NextFrame(() =>
                            {
                                if (_unloaded) return;
                                if (!_sessionsBySlot.TryGetValue(slot, out var cur) || !ReferenceEquals(cur, session))
                                    return;
                                World.PrintToChatAll($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.LightBlue}{PrestigeDisplay.Name(cur.PlayerName, cur.TotalPrestige)} {ChatColors.Default}(Rank #{rank}/{totalPlayers}, Total Lvl {cur.TotalLevel}) connected!");
                            });
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // Plugin unloading
                    }
                    catch (Exception rankEx)
                    {
                        _logger.LogWarning(rankEx, "[WCS2] Failed fetching rank announcement for {SteamId}.", steamId);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                // Plugin unloading
            }
            catch (Exception ex)
            {
                if (_unloaded) return;
                _logger.LogError(ex, "[WCS2] Failed loading player {SteamId} (attempt {Attempt})", steamId, attempt + 1);
                // Retry once after 2s for transient DB errors before cooling down for automatic retry
                if (attempt < 1)
                {
                    await Task.Delay(2000);
                    if (_unloaded) return;
                    World.NextFrame(() =>
                    {
                        if (_unloaded || session.DbLoadGeneration != loadGen) return;
                        if (_sessionsBySlot.TryGetValue(slot, out var cur) && ReferenceEquals(cur, session) && !cur.IsLoaded)
                        {
                            var p = World.Find(slot);
                            if (p != null && World.EntityValid(p) && !World.IsBot(p) && World.SteamId(p) == steamId)
                            {
                                LoadHumanFromDb(p, cur, attempt + 1);
                                return;
                            }
                        }
                        session.IsLoadingFromDb = false;
                    });
                }
                else
                {
                    World.NextFrame(() =>
                    {
                        if (_unloaded || session.DbLoadGeneration != loadGen) return;
                        session.IsLoadingFromDb = false;
                        session.LastLoadFailedAt = DateTimeOffset.UtcNow;
                        var p = World.Find(slot);
                        if (p != null && World.EntityValid(p) && !World.IsBot(p) && World.SteamId(p) == steamId)
                            _effects.PrintChat(p, $"{ChatColors.LightRed}Warning: Failed to load your WCS2 profile from the database. Retrying automatically shortly.");
                    });
                }
            }
        });
    }

    // Enqueues an incremental DB save for dirty races only; clears dirty flags only when accepted by the write channel
    public void SaveSession(PlayerSession session)
    {
        if (session.IsBot || session.SteamId == 0 || !session.IsLoaded) return;
        var (p, r, s) = session.ToDbRecords(dirtyRacesOnly: true);
        if (_repo.EnqueueSavePlayer(p, r, s))
        {
            session.ClearDirtyRaces();
            session.IsDirty = false;
        }
        else
        {
            _logger.LogWarning("[WCS2] Failed to enqueue DB save for SteamID {SteamId}; keeping session dirty.", session.SteamId);
        }
    }

    public void SaveAllDirty()
    {
        foreach (var session in _sessionsBySlot.Values)
        {
            if (session.IsDirty && !session.IsBot)
                SaveSession(session);
        }
    }

    public void OnPlayerDisconnect(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player)) return;
        _forgottenSessions.ClearBySteamId(World.SteamId(player));
        OnPlayerDisconnectBySlot(World.Slot(player));
    }

    public void OnPlayerDisconnectBySlot(int slot)
    {
        _forgottenSessions.ClearBySlot(slot);
        if (_sessionsBySlot.Remove(slot, out var session))
        {
            _nemesis.RemovePlayer(session.SteamId);
            _mostWanted.RemovePlayer(session.SteamId);
            _reviveContracts.OnPlayerDisconnectOrTeamChange(session.SteamId);
            _predictions.RemovePlayer(session.SteamId);
            _spawnRacesThisRound.Remove(session.SteamId);
            session.MapSession.Reset();
            if (!session.IsBot)
            {
                SaveSession(session);
                if (_sessionsBySteam.TryGetValue(session.SteamId, out var mapped) && ReferenceEquals(mapped, session))
                    _sessionsBySteam.Remove(session.SteamId);
            }
        }
    }

    /// <summary>
    /// Unloads an online player's live session without saving back to SQLite (WCS-58),
    /// cancelling any in-flight DB load and clearing active race/skill effects via
    /// <see cref="OnSkillsReset"/> so deleted data cannot be re-persisted on disconnect.
    /// </summary>
    public bool UnloadForgottenOnlineSession(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return false;

        // Tombstone prevents subsequent EventPlayerSpawn -> EnsureSession calls in this
        // connection from re-loading pre-delete data or auto-creating a fresh profile.
        _forgottenSessions.MarkForgotten(World.SteamId(player), World.Slot(player));

        PlayerSession? removed = null;
        if (_sessionsBySlot.TryGetValue(World.Slot(player), out var bySlot) && !bySlot.IsBot && bySlot.SteamId == World.SteamId(player))
        {
            _sessionsBySlot.Remove(World.Slot(player));
            removed = bySlot;
        }
        if (_sessionsBySteam.TryGetValue(World.SteamId(player), out var bySteam))
        {
            _sessionsBySteam.Remove(World.SteamId(player));
            if (removed == null)
            {
                _sessionsBySlot.Remove(bySteam.Slot);
                removed = bySteam;
            }
        }

        _nemesis.RemovePlayer(World.SteamId(player));
        _mostWanted.RemovePlayer(World.SteamId(player));
        _reviveContracts.OnPlayerDisconnectOrTeamChange(World.SteamId(player));
        _predictions.RemovePlayer(World.SteamId(player));
        _spawnRacesThisRound.Remove(World.SteamId(player));
        if (removed == null) return false;

        removed.DbLoadGeneration++;
        removed.IsLoaded = false;
        removed.IsDirty = false;
        removed.ClearDirtyRaces();
        removed.CurrentProgress.Skills.Clear();
        OnSkillsReset?.Invoke(player, removed);
        _effects.PrintChat(player, $"{ChatColors.LightRed}Your stored WCS2 data has been deleted by an admin.{ChatColors.Default} Reconnect if you want to start a fresh profile.");
        return true;
    }

    // --- XP, Rested XP & Level Progression ---

    public void TickOnlineRestedXp()
    {
        if (!_config.RestedXpEnabled) return;
        foreach (var session in _sessionsBySlot.Values)
        {
            if (session.IsBot || !session.IsLoaded) continue;
            int capped = ApplyRestedXpAccrual(session.RestedXp, 1, _config.RestedXpPoolCap);
            // At (or above) the cap nothing changes: do not mark the session dirty, so the
            // periodic flush does not rewrite every online session every interval.
            if (capped == session.RestedXp) continue;
            session.RestedXp = capped;
            session.IsDirty = true;
        }
    }

    /// <summary>
    /// Adds <paramref name="gained"/> to a rested-XP pool, stopping at <paramref name="poolCap"/>
    /// (values &lt;= 0 mean unlimited). A pool already at or above the cap is returned unchanged,
    /// so lowering the cap never takes rested XP away from existing players.
    /// </summary>
    public static int ApplyRestedXpAccrual(int currentPool, int gained, int poolCap)
    {
        if (gained <= 0) return currentPool;
        if (poolCap <= 0) return currentPool + gained;
        if (currentPool >= poolCap) return currentPool;
        return Math.Min(poolCap, currentPool + gained);
    }

    public void ApplyClanTag(CCSPlayerController player, PlayerSession session)
    {
        if (!_config.RaceClanTag || !World.EntityValid(player)) return;
        player.Clan = PrestigeDisplay.ScoreboardTag(session.TotalPrestige);
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_szClan");
    }

    public XpMultiplierState XpMultiplier => _xpMultiplier;

    /// <summary>
    /// Pure gate for <c>min_players_for_xp</c> (WCS-61): returns <c>true</c> when the feature is
    /// disabled (<c>&lt;= 0</c>), when the caller explicitly bypasses the gate (admin grants or
    /// skill/item <c>give_xp</c>), or when at least <paramref name="minPlayersForXp"/> connected
    /// human players are online.
    /// </summary>
    public static bool ShouldAwardMatchXp(int minPlayersForXp, int connectedHumans, bool enforceMinPlayers = true)
        => !enforceMinPlayers || minPlayersForXp <= 0 || connectedHumans >= minPlayersForXp;

    private int CountConnectedHumanPlayers()
    {
        int count = 0;
        foreach (var pl in World.Players())
        {
            if (pl != null && World.EntityValid(pl) && !World.IsBot(pl) && !World.IsHltv(pl) && World.Connected(pl))
                count++;
        }
        return count;
    }

    // Returns the XP actually credited (0 when nothing was granted: invalid/unloaded
    // session, min_players_for_xp not met, or race already at max level; less than
    // requested when the cap discards surplus, more with a rested bonus), so callers
    // that announce a reward never claim XP that was not paid out (WCS-81, WCS-140).
    public int GiveXp(CCSPlayerController player, int baseXp, string? reason = null)
        => GiveXp(player, baseXp, reason, applyEventMultiplier: true, enforceMinPlayers: true);

    /// <summary>Returns the deterministic weekly Featured Race key, or null when disabled/no eligible races.</summary>
    public string? GetFeaturedRaceKey(DateTime? utcNow = null)
        => _config.FeaturedRaceEnabled
            ? FeaturedRaceHelper.SelectFeaturedRaceKey(_registry.Races, utcNow ?? DateTime.UtcNow, _config.FeaturedRaceMaxRequiredLevel)
            : null;

    /// <summary>Returns true when weekly Featured Race is enabled and <paramref name="raceKey"/> is this week's pick.</summary>
    public bool IsFeaturedRace(string? raceKey, DateTime? utcNow = null)
    {
        if (!_config.FeaturedRaceEnabled || string.IsNullOrWhiteSpace(raceKey))
            return false;
        string? featuredKey = GetFeaturedRaceKey(utcNow);
        return featuredKey != null && featuredKey.Equals(raceKey, StringComparison.OrdinalIgnoreCase);
    }

    public int GiveXp(CCSPlayerController player, int baseXp, string? reason, bool applyEventMultiplier)
        => GiveXp(player, baseXp, reason, applyEventMultiplier, enforceMinPlayers: true);

    public int GiveXp(CCSPlayerController player, int baseXp, string? reason, bool applyEventMultiplier, bool enforceMinPlayers)
    {
        if (baseXp <= 0 || player == null || !World.EntityValid(player)) return 0;
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return 0;

        if (enforceMinPlayers && _config.MinPlayersForXp > 0)
        {
            int humans = CountConnectedHumanPlayers();
            if (!ShouldAwardMatchXp(_config.MinPlayersForXp, humans, enforceMinPlayers: true))
            {
                if (!session.IsBot && _minPlayersNotifiedThisRound.Add(session.SteamId))
                {
                    _effects.PrintChat(player, $"Match XP is paused: at least {ChatColors.Gold}{_config.MinPlayersForXp}{ChatColors.Default} human players required (currently {humans}).");
                }
                return 0;
            }
        }

        var race = _registry.GetRace(session.CurrentRaceKey);
        if (race == null) return 0;

        float activeMult = applyEventMultiplier
            ? _xpMultiplier.GetEffectiveMultiplier(DateTimeOffset.UtcNow)
            : 1.0f;
        bool isFeatured = applyEventMultiplier && IsFeaturedRace(session.CurrentRaceKey);
        var (totalGain, scaledBaseXp, bonusRested, featuredApplied, levelsGained, oldTotalLevel) =
            ApplyXp(session, race.MaxLevel, baseXp, activeMult, isFeatured, _config);
        if (totalGain == 0) return 0;
        var prog = session.CurrentProgress;

        if (!session.IsBot)
        {
            string eventPart = applyEventMultiplier && MathF.Abs(activeMult - 1.0f) >= 0.0001f
                ? $" ({XpMultiplierState.FormatMultiplier(activeMult)} event)"
                : "";
            string featuredPart = featuredApplied
                ? $" ({FeaturedRaceHelper.FormatBonusPercent(_config.FeaturedRaceXpFactor)} featured)"
                : "";
            string restedPart = bonusRested > 0 ? $" (+{bonusRested} rested)" : "";
            string reasonPart = string.IsNullOrEmpty(reason) ? "" : $" for {reason}";
            // WCS-140: at the level cap part of the gain is discarded; report only
            // the XP actually credited instead of the scaled/rested components.
            string gainPart = totalGain < scaledBaseXp + bonusRested
                ? $"+{totalGain} XP (max level reached, surplus discarded)"
                : $"+{scaledBaseXp} XP{eventPart}{featuredPart}{restedPart}";
            _effects.PrintChat(player, $"You gained {ChatColors.Green}{gainPart}{ChatColors.Default}{reasonPart}. ({prog.Xp}/{GetRequiredXp(prog.Level)})");

            if (levelsGained > 0)
            {
                OnLevelUp(player, session, race, levelsGained, oldTotalLevel);
            }
        }

        return totalGain;
    }

    internal static (int Total, int Scaled, int Rested, bool Featured, int Levels, int OldTotal)
        ApplyXp(PlayerSession session, int maxLevel, int baseXp, float activeMult, bool isFeatured, WcsConfig config,
            RaceProgress? weeklyRace = null)
    {
        if (baseXp <= 0) return default;
        var prog = weeklyRace ?? session.CurrentProgress;
        if (maxLevel > 0 && prog.Level >= maxLevel) return default;
        var (scaledBaseXp, _, featuredApplied) = FeaturedRaceHelper.ScaleXp(baseXp, activeMult, isFeatured, config.FeaturedRaceEnabled, config.FeaturedRaceXpFactor);

        // Draw down rested XP pool (flat base + percentage of remainder) for human players;
        // rested XP is added after event scaling so the rested pool is not distorted by events.
        int bonusRested = 0;
        if (weeklyRace == null && config.RestedXpEnabled && !session.IsBot && session.RestedXp > 0)
        {
            int r = session.RestedXp;
            int basePart = Math.Min(config.RestedXpGainedBase, r);
            int pctPart = (int)Math.Floor(Math.Max(0, r - basePart) * config.RestedXpGainedPercent);
            bonusRested = Math.Min(r, Math.Max(1, basePart + pctPart));
            session.RestedXp -= bonusRested;
        }

        int totalGain = scaledBaseXp + bonusRested;
        int oldTotalLevel = session.TotalLevel;
        prog.Xp += totalGain;
        session.MarkRaceDirty(prog.RaceKey);

        // Roll over surplus XP across multiple level-ups until below threshold or race cap is reached
        int levelsGained = 0;
        while (maxLevel == 0 || prog.Level < maxLevel)
        {
            int req = RequiredXp(prog.Level, config);
            if (prog.Xp < req) break;
            prog.Xp -= req;
            prog.Level++;
            prog.Unused++;
            levelsGained++;
        }

        // WCS-140: surplus XP past the level cap is discarded, so only the remainder
        // of the gain counts as actually credited (callers report/audit this amount).
        int discarded = 0;
        if (maxLevel > 0 && prog.Level >= maxLevel)
        {
            discarded = prog.Xp;
            prog.Xp = 0;
        }
        int credited = Math.Max(0, totalGain - discarded);

        // WCS-98: count XP/level-ups actually granted (post multiplier/rested/min-players)
        if (!session.IsBot)
            session.MapSession.RecordXpAward(credited, levelsGained);

        return (credited, scaledBaseXp, bonusRested, featuredApplied, levelsGained, oldTotalLevel);
    }

    public void GiveLevels(CCSPlayerController player, int levels)
        => GiveLevelsInternal(player, levels, suppressVfx: false);

    private void GiveLevelsInternal(CCSPlayerController player, int levels, bool suppressVfx)
    {
        if (levels == 0 || player == null || !World.EntityValid(player)) return;
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        var race = _registry.GetRace(session.CurrentRaceKey);
        if (race == null) return;

        int oldTotal = session.TotalLevel;
        int applied = ApplyLevels(session, race.MaxLevel, levels);
        if (levels > 0 && applied == 0) return;
        if (applied > 0 && !session.IsBot)
            OnLevelUp(player, session, race, applied, oldTotal, suppressVfx);
        SaveSession(session);
    }

    internal static int ApplyLevels(PlayerSession session, int maxLevel, int levels)
    {
        if (levels == 0) return 0;
        var prog = session.CurrentProgress;
        int previous = prog.Level;
        if (levels > 0)
        {
            int add = maxLevel > 0 ? Math.Min(levels, Math.Max(0, maxLevel - prog.Level)) : levels;
            if (add <= 0) return 0;
            prog.Level += add;
            prog.Unused += add;
            if (maxLevel > 0 && prog.Level >= maxLevel) prog.Xp = 0;
            session.MarkRaceDirty(prog.RaceKey);
        }
        else
        {
            int newLevel = Math.Max(0, prog.Level + levels);
            prog.Level = newLevel;
            prog.Xp = 0;
            // Recompute unused cleanly if skills exceed level
            int spent = prog.Skills.Values.Sum();
            if (spent > newLevel)
            {
                prog.Skills.Clear();
                prog.Unused = newLevel;
            }
            else
            {
                prog.Unused = newLevel - spent;
            }
            session.MarkRaceDirty(prog.RaceKey);
        }

        return prog.Level - previous;
    }

    /// <summary>
    /// Admin override behind <c>wcs_set_level</c> (WCS-78): sets the active
    /// race's level exactly (clamped to the race cap), zeroes XP and restores
    /// the point balance via <see cref="AdminSetLevelCommand.ApplyToProgress"/>.
    /// Prestige and level bank are untouched. When skill points were trimmed,
    /// <see cref="OnSkillsReset"/> fires so active effects/cooldowns of removed
    /// points are cleaned up and spawn actions/items re-applied, exactly like a
    /// skill reset. Online, loaded sessions only (enforced by the caller too).
    /// </summary>
    public bool TrySetRaceLevel(
        CCSPlayerController player, int requestedLevel,
        out int oldLevel, out int newLevel, out int removedPoints, out string raceName)
    {
        oldLevel = 0;
        newLevel = 0;
        removedPoints = 0;
        raceName = string.Empty;

        if (player == null || !World.EntityValid(player)) return false;
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return false;
        var race = _registry.GetRace(session.CurrentRaceKey);
        if (race == null) return false;

        var prog = session.CurrentProgress;
        oldLevel = prog.Level;
        newLevel = AdminSetLevelCommand.ClampLevel(requestedLevel, race.ComputedMaxLevel);
        raceName = race.Name;
        removedPoints = AdminSetLevelCommand.ApplyToProgress(prog, race.Skills, newLevel);
        session.MarkRaceDirty(prog.RaceKey);
        SaveSession(session);

        if (removedPoints > 0)
            OnSkillsReset?.Invoke(player, session);
        return true;
    }

    private void OnLevelUp(CCSPlayerController player, PlayerSession session, RaceDefinition race, int levelsGained, int oldTotalLevel, bool suppressVfx = false)
    {
        int points = session.CurrentProgress.SpendablePoints(race);
        string hint = points > 0 ? $" ({points} skill points available - type !spendskills)" : "";
        _effects.PrintChat(player, $"{ChatColors.Gold}LEVEL UP! {ChatColors.Default}{race.Name} is now level {ChatColors.Green}{session.RaceLevel}{ChatColors.Default}{hint}.");

        if (_config.LevelUpEffect && World.PawnAlive(player) && World.PlayerOrigin(player) is { } origin)
        {
            if (!suppressVfx)
            {
                _effects.DrawHelix(origin, 48f, 88f, System.Drawing.Color.Gold, System.Drawing.Color.FromArgb(255, 255, 250, 200), 1.3f, 2.8f, doubleHelix: true);
                _effects.PlaySkillFx(SkillFx.Level, origin, player);
                _effects.SpawnParticle(origin, "particles/ui/ui_electric_exp_glow.vpcf", 1.8f);
            }
            _effects.PlayNotificationSound(player, "UI.XP.LevelUp");
        }

        if (_config.UnlockRaceNotification)
        {
            int newTotal = session.TotalLevel;
            foreach (var r in _registry.Races)
            {
                if (r.RequiredLevel > oldTotalLevel && r.RequiredLevel <= newTotal)
                {
                    _effects.PrintChat(player, $"{ChatColors.Gold}Unlocked new race: {ChatColors.Green}{r.Name}{ChatColors.Default} (Req Lvl {r.RequiredLevel})! Type !changerace.");
                }
            }
        }

        SaveSession(session);
    }

    // --- Skill Allocation & Reset ---

    public bool TrySpendSkill(CCSPlayerController player, string skillKey, out string feedback)
    {
        var session = GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null || (!session.IsBot && !session.IsLoaded))
        {
            feedback = "Player session not loaded.";
            return false;
        }

        if (!TryAllocatePoint(session, race, skillKey, out feedback)) return false;
        SaveSession(session);
        return true;
    }

    internal static bool TryAllocatePoint(PlayerSession session, RaceDefinition race, string skillKey, out string feedback)
    {
        var skill = race.Skills.FirstOrDefault(s => s.Key.Equals(skillKey, StringComparison.OrdinalIgnoreCase));
        if (skill == null)
        {
            feedback = "Skill not found.";
            return false;
        }

        if (session.UnusedPoints <= 0)
        {
            feedback = "You have no unspent skill points.";
            return false;
        }

        int curLvl = session.GetSkillLevel(skill.Key);
        if (curLvl >= skill.MaxLevel)
        {
            feedback = $"{skill.Name} is already at max level ({skill.MaxLevel}).";
            return false;
        }

        if (session.RaceLevel < skill.RequiredLevel)
        {
            feedback = $"{skill.Name} requires race level {skill.RequiredLevel}.";
            return false;
        }

        session.CurrentProgress.Unused--;
        session.SetSkillLevel(skill.Key, curLvl + 1);
        feedback = $"Upgraded {skill.Name} to level {curLvl + 1}/{skill.MaxLevel}. ({session.CurrentProgress.SpendablePoints(race)} points left)";
        return true;
    }

    // Distributes unspent skill points evenly via lowest-level-first round-robin (tie-breaking by skill order)
    public int SpendAllSkillsEvenly(CCSPlayerController player, out string summary)
    {
        summary = string.Empty;
        if (player == null || !World.EntityValid(player))
        {
            summary = "Player session not loaded.";
            return 0;
        }

        var session = GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null || (!session.IsBot && !session.IsLoaded))
        {
            summary = "Player session not loaded.";
            return 0;
        }

        int spent = AllocateEvenly(session, race, out summary);
        if (spent > 0) SaveSession(session);
        return spent;
    }

    internal static int AllocateEvenly(PlayerSession session, RaceDefinition race, out string summary)
    {
        var prog = session.CurrentProgress;
        if (prog.Unused <= 0)
        {
            summary = "You have no unspent skill points.";
            return 0;
        }

        int skillCount = race.Skills.Count;
        if (skillCount == 0)
        {
            summary = "Current race has no upgradable skills.";
            return 0;
        }

        var levels = new int[skillCount];
        var spentPerSkill = new int[skillCount];
        for (int i = 0; i < skillCount; i++)
            levels[i] = session.GetSkillLevel(race.Skills[i].Key);

        int totalSpent = 0;
        while (prog.Unused > 0)
        {
            int bestIdx = -1;
            int lowestLevel = int.MaxValue;
            for (int i = 0; i < skillCount; i++)
            {
                var skill = race.Skills[i];
                if (prog.Level < skill.RequiredLevel || levels[i] >= skill.MaxLevel)
                    continue;
                if (levels[i] < lowestLevel)
                {
                    lowestLevel = levels[i];
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
                break;

            levels[bestIdx]++;
            spentPerSkill[bestIdx]++;
            prog.Unused--;
            totalSpent++;
        }

        if (totalSpent == 0)
        {
            summary = "All available skills are already at max level.";
            return 0;
        }

        var parts = new List<string>(skillCount);
        for (int i = 0; i < skillCount; i++)
        {
            if (spentPerSkill[i] <= 0) continue;
            var skill = race.Skills[i];
            prog.Skills[skill.Key] = levels[i];
            parts.Add($"{skill.Name} {levels[i]}");
        }

        session.MarkRaceDirty(prog.RaceKey);
        summary = string.Join(", ", parts);
        return totalSpent;
    }

    // --- Prestige & Kill Recap Preferences ---

    public bool CanPrestigeCurrentRace(
        CCSPlayerController player,
        out string reason,
        out int currentPrestige,
        out int maxedSkills,
        out int totalSkills)
    {
        reason = string.Empty;
        currentPrestige = 0;
        maxedSkills = 0;
        totalSkills = 0;

        if (player == null || !World.EntityValid(player))
        {
            reason = "Invalid player.";
            return false;
        }

        var session = GetTypedSession(player);
        if (session == null || session.IsBot || !session.IsLoaded)
        {
            reason = session?.IsBot == true
                ? "Bots cannot prestige."
                : "Your profile is still loading, please try again in a moment.";
            return false;
        }

        var race = _registry.GetRace(session.CurrentRaceKey);
        return CanPrestige(session, race, _config.PrestigeMax, out reason, out currentPrestige, out maxedSkills, out totalSkills);
    }

    internal static bool CanPrestige(PlayerSession session, RaceDefinition? race, int prestigeMax,
        out string reason, out int currentPrestige, out int maxedSkills, out int totalSkills)
    {
        reason = string.Empty;
        currentPrestige = maxedSkills = totalSkills = 0;
        if (race == null || race.Skills.Count == 0)
        {
            reason = "Current race has no skills to prestige.";
            return false;
        }

        var prog = session.CurrentProgress;
        currentPrestige = prog.DisplayPrestige;
        totalSkills = race.Skills.Count;

        int maxed = 0;
        for (int i = 0; i < race.Skills.Count; i++)
        {
            var skill = race.Skills[i];
            if (session.GetSkillLevel(skill.Key) >= skill.MaxLevel)
                maxed++;
        }
        maxedSkills = maxed;

        if (prog.AtPrestigeCap(prestigeMax))
        {
            reason = $"{race.Name} has already reached maximum earned prestige (★{prestigeMax}).";
            return false;
        }

        if (maxedSkills < totalSkills)
        {
            reason = $"Max all skills in {race.Name} before prestiging ({maxedSkills}/{totalSkills} maxed).";
            return false;
        }

        return true;
    }

    // Resets the current race to Lv. 0, increments its prestige tier, and awards Level Bank levels (no XP multiplier)
    public bool TryPrestigeCurrentRace(
        CCSPlayerController player,
        out string message,
        out int newPrestige,
        out int bankAwarded)
    {
        newPrestige = 0;
        bankAwarded = 0;

        if (!CanPrestigeCurrentRace(player, out string reason, out _, out _, out _))
        {
            message = reason;
            return false;
        }

        var session = GetTypedSession(player)!;
        var race = _registry.GetRace(session.CurrentRaceKey)!;
        (newPrestige, bankAwarded) = ApplyPrestige(session, _config.PrestigeBankBonus);
        SaveSession(session);
        ApplyClanTag(player, session);

        // Tear down old maxed-out transient skills/handlers cleanly when alive
        OnSkillsReset?.Invoke(player, session);

        message = bankAwarded > 0
            ? $"Prestiged {race.Name} to ★{newPrestige}! Earned +{bankAwarded} Level Bank levels (Bank: {session.BankLevel})."
            : $"Prestiged {race.Name} to ★{newPrestige}!";
        return true;
    }

    internal static (int Prestige, int BankAwarded) ApplyPrestige(PlayerSession session, int bankBonus)
    {
        var prog = session.CurrentProgress;

        prog.CompletePrestige();
        int newPrestige = prog.DisplayPrestige;

        int bankAwarded = Math.Max(0, bankBonus);
        session.BankLevel += bankAwarded;
        session.PendingSkillReset = false;
        session.ResetAllCooldowns();
        session.MarkRaceDirty(prog.RaceKey);
        return (newPrestige, bankAwarded);
    }

    public void SetKillRecapEnabled(CCSPlayerController player, bool enabled)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        session.KillRecapEnabled = enabled;
        session.IsDirty = true;
        SaveSession(session);
    }

    public void SetShopAutoBuyEnabled(CCSPlayerController player, bool enabled)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        session.ShopAutoBuyEnabled = enabled;
        session.IsDirty = true;
        SaveSession(session);
    }

    public void SetItemHudEnabled(CCSPlayerController player, bool enabled)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        session.ItemHudEnabled = enabled;
        session.IsDirty = true;
        SaveSession(session);
    }

    public void SetSpawnTextEnabled(CCSPlayerController player, bool enabled)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        session.SpawnTextEnabled = enabled;
        session.IsDirty = true;
        SaveSession(session);
    }

    /// <summary>Toggles a favorite race for !changerace and persists it; returns true when now a favorite.</summary>
    public bool ToggleFavoriteRace(CCSPlayerController player, string raceKey)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return false;
        bool nowFavorite = session.ToggleFavoriteRace(raceKey);
        session.IsDirty = true;
        SaveSession(session);
        return nowFavorite;
    }

    public void SetSpectatorInfoEnabled(CCSPlayerController player, bool enabled)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;
        session.SpectatorInfoEnabled = enabled;
        session.IsDirty = true;
        SaveSession(session);
    }

    /// <summary>
    /// Pure gate for the spectator info line (WCS-33): on by default, per-player opt-out in
    /// <c>!settings</c>; never shown to bots, for bot targets, or while a menu is open.
    /// </summary>
    public static bool ShouldShowSpectatorInfo(bool playerEnabled, bool spectatorIsBot, bool targetIsBot, bool menuOpen)
        => playerEnabled && !spectatorIsBot && !targetIsBot && !menuOpen;

    /// <summary>Compact one-line spectator info: target name, race, race level and prestige (if any).</summary>
    public static string FormatSpectatorInfo(string targetName, string raceName, int raceLevel, int prestige)
    {
        string prestigePart = prestige > 0 ? $" \u2605{prestige}" : string.Empty;
        return $"Spectating {targetName} \u2014 {raceName} Lv. {Math.Max(0, raceLevel)}{prestigePart}";
    }

    /// <summary>
    /// Pure gate for the spawn chat hint: shown only when global <c>spawn_text</c> is enabled,
    /// the player has not opted out in <c>!settings</c>, and their total level is below the disable threshold.
    /// </summary>
    public static bool ShouldShowSpawnText(bool globalEnabled, bool playerEnabled, int totalLevel, int disableLevel)
        => globalEnabled && playerEnabled && totalLevel < disableLevel;

    public void ResetSkills(CCSPlayerController player)
    {
        var session = GetTypedSession(player);
        if (session == null || (!session.IsBot && !session.IsLoaded)) return;

        if (_config.ResetskillsNextRound && World.PawnAlive(player))
        {
            session.PendingSkillReset = true;
            _effects.PrintChat(player, "Your skills will be reset at the start of next round.");
            return;
        }

        ApplySkillResetNow(player, session);
    }

    public void ApplySkillResetNow(CCSPlayerController player, PlayerSession session, bool fireEvent = true)
    {
        if (!session.IsBot && !session.IsLoaded) return;
        ResetAllocation(session);
        SaveSession(session);
        if (fireEvent)
            OnSkillsReset?.Invoke(player, session);
        var race = _registry.GetRace(session.CurrentRaceKey);
        int points = race == null ? 0 : session.CurrentProgress.SpendablePoints(race);
        _effects.PrintChat(player, points > 0
            ? $"Skills reset! You have {ChatColors.Green}{points}{ChatColors.Default} skill points to spend (!spendskills)."
            : "Skills reset!");
    }

    internal static void ResetAllocation(PlayerSession session)
    {
        var prog = session.CurrentProgress;
        prog.Skills.Clear();
        prog.Unused = prog.Level;
        session.PendingSkillReset = false;
        session.MarkRaceDirty(prog.RaceKey);
    }

    /// <summary>
    /// Pure guard for single-skill-point refund (WCS-42): requires a loaded session, no pending full
    /// skill reset, and respects <c>resetskills_next_round</c> when the player is alive.
    /// </summary>
    public static bool CanRefundSkillNow(
        bool sessionLoaded,
        bool pendingSkillReset,
        bool resetskillsNextRound,
        bool pawnIsAlive,
        out string reason)
    {
        if (!sessionLoaded)
        {
            reason = "Your profile is still loading.";
            return false;
        }
        if (pendingSkillReset)
        {
            reason = "A full skill reset is already scheduled for next round.";
            return false;
        }
        if (resetskillsNextRound && pawnIsAlive)
        {
            reason = "You can only refund skill points while dead (resetskills_next_round is enabled).";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// Pure helper that refunds a single point from <paramref name="skillKey"/> on <paramref name="progress"/>
    /// back to <see cref="RaceProgress.Unused"/>, preserving <c>Unused + sum(Skills) == Level</c> without
    /// touching <see cref="RaceProgress.Level"/>, <see cref="RaceProgress.Xp"/>, or <see cref="RaceProgress.Prestige"/>.
    /// </summary>
    public static bool TryRefundSingleSkillPoint(
        RaceProgress progress,
        string skillKey,
        out int newLevel,
        out int newUnused)
    {
        newLevel = 0;
        newUnused = progress?.Unused ?? 0;

        if (progress == null || string.IsNullOrWhiteSpace(skillKey))
            return false;

        if (!progress.Skills.TryGetValue(skillKey, out int currentLevel) || currentLevel <= 0)
            return false;

        newLevel = currentLevel - 1;
        if (newLevel == 0)
            progress.Skills.Remove(skillKey);
        else
            progress.Skills[skillKey] = newLevel;

        progress.Unused++;
        newUnused = progress.Unused;
        return true;
    }

    public bool TryRefundSkill(CCSPlayerController player, string skillKey, out string feedback)
    {
        var session = GetTypedSession(player);
        if (session == null)
        {
            feedback = "Your profile is still loading.";
            return false;
        }

        bool loaded = session.IsBot || session.IsLoaded;
        if (!CanRefundSkillNow(loaded, session.PendingSkillReset, _config.ResetskillsNextRound, World.PawnAlive(player), out string guardReason))
        {
            feedback = guardReason;
            return false;
        }

        var race = _registry.GetRace(session.CurrentRaceKey);
        var skill = race?.Skills.FirstOrDefault(s => s.Key.Equals(skillKey, StringComparison.OrdinalIgnoreCase));
        if (race == null || skill == null)
        {
            feedback = "Skill not found on your current race.";
            return false;
        }

        if (!TryRefundSingleSkillPoint(session.CurrentProgress, skill.Key, out int newLevel, out _))
        {
            feedback = $"{skill.Name} is already at level 0.";
            return false;
        }

        session.MarkRaceDirty(race.Key);
        SaveSession(session);
        OnSkillsReset?.Invoke(player, session);

        feedback = $"Refunded 1 point from {ChatColors.Gold}{skill.Name}{ChatColors.Default} (now {newLevel}/{skill.MaxLevel}, {ChatColors.Green}{session.CurrentProgress.SpendablePoints(race)}{ChatColors.Default} pts available).";
        return true;
    }

    // --- Race Constraints & Race Switching ---

    public bool CheckTeamConstraintsForBot(CCSPlayerController bot, RaceDefinition targetRace)
    {
        if (targetRace.RestrictTeam > 0 && (int)World.Team(bot) == targetRace.RestrictTeam)
            return false;
        if (targetRace.TeamLimit > 0 && CountSameTeamUsingRace(bot, targetRace.Key) >= targetRace.TeamLimit)
            return false;
        return true;
    }

    // Counts teammates currently playing or queued (PendingRaceKey) for a race so team limits cannot be bypassed
    private int CountSameTeamUsingRace(CCSPlayerController player, string raceKey)
    {
        return _sessionsBySlot.Values.Count(s =>
        {
            if (s.Slot == World.Slot(player))
                return false;
            bool matchesCurrent = s.CurrentRaceKey.Equals(raceKey, StringComparison.OrdinalIgnoreCase);
            bool matchesPending = !string.IsNullOrEmpty(s.PendingRaceKey)
                                  && s.PendingRaceKey.Equals(raceKey, StringComparison.OrdinalIgnoreCase);
            if (!matchesCurrent && !matchesPending)
                return false;
            var other = World.Find(s.Slot);
            return other != null && World.EntityValid(other) && World.Connected(other) && World.Team(other) == World.Team(player);
        });
    }

    private bool ValidateRaceConstraints(CCSPlayerController player, PlayerSession session, RaceDefinition targetRace, out string reason)
    {
        if (targetRace.RequiredLevel > session.TotalLevel)
        {
            reason = $"{targetRace.Name} requires Total Level {targetRace.RequiredLevel} (you have {session.TotalLevel}).";
            return false;
        }
        if (targetRace.RestrictTeam > 0 && (int)World.Team(player) == targetRace.RestrictTeam)
        {
            reason = $"{targetRace.Name} is restricted for your team.";
            return false;
        }
        if (targetRace.TeamLimit > 0 && CountSameTeamUsingRace(player, targetRace.Key) >= targetRace.TeamLimit)
        {
            reason = $"{targetRace.Name} has reached its team limit ({targetRace.TeamLimit}).";
            return false;
        }
        reason = string.Empty;
        return true;
    }

    internal static bool IsMapRestricted(IReadOnlyDictionary<string, List<string>>? rules,
        string map, string raceKey, bool forceAdmin = false)
    {
        if (forceAdmin || rules == null || rules.Count == 0) return false;
        int longest = 0;
        bool blocked = false;
        foreach (var (prefix, keys) in rules)
        {
            if (prefix.Length <= longest || !map.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            longest = prefix.Length;
            blocked = keys.Contains(raceKey, StringComparer.OrdinalIgnoreCase);
        }
        return blocked;
    }

    internal bool RestrictedHere(string key, bool forceAdmin = false)
        => _config.MapRaceRestrictions.Count > 0 &&
           IsMapRestricted(_config.MapRaceRestrictions, World.MapName, key, forceAdmin);

    public bool TryChangeRace(CCSPlayerController player, string raceKey, bool forceAdmin, out string feedback)
    {
        var session = GetTypedSession(player);
        var targetRace = _registry.GetRace(raceKey);
        if (session == null || targetRace == null)
        {
            feedback = "Race not found.";
            return false;
        }

        if (!session.IsBot && !session.IsLoaded)
        {
            feedback = "Your profile is still loading, please try again in a moment.";
            return false;
        }

        if (RestrictedHere(targetRace.Key, forceAdmin))
        {
            feedback = $"{targetRace.Name} is disabled on {World.MapName}.";
            return false;
        }

        if (!forceAdmin)
        {
            if (session.CurrentRaceKey.Equals(targetRace.Key, StringComparison.OrdinalIgnoreCase))
            {
                feedback = $"You are already playing {targetRace.Name}.";
                return false;
            }
            if (!ValidateRaceConstraints(player, session, targetRace, out feedback))
            {
                return false;
            }
        }

        if (_config.ChangeraceNextRound && World.PawnAlive(player) && !forceAdmin)
        {
            session.PendingRaceKey = targetRace.Key;
            feedback = $"You will change to {targetRace.Name} on next spawn.";
            return true;
        }

        ApplyRaceChangeNow(player, session, targetRace);
        feedback = $"Changed race to {targetRace.Name} (Level {session.RaceLevel}).";
        return true;
    }

    public void TryApplyPendingRaceOnSpawn(CCSPlayerController player, PlayerSession session)
    {
        if (string.IsNullOrEmpty(session.PendingRaceKey)) return;
        string pendingKey = session.PendingRaceKey;
        session.PendingRaceKey = null;

        var targetRace = _registry.GetRace(pendingKey);
        if (targetRace == null) return;

        if (RestrictedHere(targetRace.Key))
        {
            _effects.PrintChat(player, $"Pending race change cancelled: {targetRace.Name} is disabled on {World.MapName}.");
            return;
        }

        if (!ValidateRaceConstraints(player, session, targetRace, out var reason))
        {
            _effects.PrintChat(player, $"Pending race change cancelled: {reason}");
            return;
        }

        ApplyRaceChangeNow(player, session, targetRace, fireEvent: false);
    }

    public void ApplyRaceChangeNow(CCSPlayerController player, PlayerSession session, RaceDefinition targetRace, bool fireEvent = true)
    {
        SwitchRace(session, targetRace);
        ApplyClanTag(player, session);
        SaveSession(session);
        if (fireEvent)
            OnRaceChanged?.Invoke(player, session, targetRace);
    }

    internal static void SwitchRace(PlayerSession session, RaceDefinition targetRace)
    {
        session.PendingRaceKey = null;
        session.ShowRaceArrival = !session.CurrentRaceKey.Equals(targetRace.Key, StringComparison.OrdinalIgnoreCase);
        session.CurrentRaceKey = targetRace.Key;
        session.RecordRecentRace(targetRace.Key);
        session.GetOrCreateRaceProgress(targetRace.Key);
        // Cooldowns are intentionally preserved across a race switch: the switch is
        // instant and bindable while alive, so clearing them would let players cycle
        // races to reuse ultimates/abilities without their configured cooldowns.
        // Round start, map change and prestige still reset cooldowns as before.
        session.MarkRaceDirty(targetRace.Key);
    }

    // --- Level Bank & Kill XP ---

    // Withdraws levels from the shared bank into the active race, clamped to remaining headroom before MaxLevel
    public bool TryWithdrawBankLevels(CCSPlayerController player, int amount, out string feedback)
    {
        var session = GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null || (!session.IsBot && !session.IsLoaded))
        {
            feedback = "Session not loaded.";
            return false;
        }

        return WithdrawLevels(session, race, amount,
            levels => GiveLevelsInternal(player, levels, suppressVfx: true), out feedback);
    }

    internal static bool WithdrawLevels(PlayerSession session, RaceDefinition race, int amount,
        Action<int> grant, out string feedback)
    {
        if (amount <= 0 || session.BankLevel < amount)
        {
            feedback = $"Not enough levels in bank (available: {session.BankLevel}).";
            return false;
        }

        int maxLevel = race.MaxLevel; // 0 = uncapped
        int room = maxLevel > 0 ? Math.Max(0, maxLevel - session.RaceLevel) : amount;
        int actual = Math.Min(amount, room);
        if (actual <= 0)
        {
            feedback = $"{race.Name} is already at max level ({maxLevel}).";
            return false;
        }

        session.BankLevel -= actual;
        grant(actual);
        feedback = $"Withdrew {actual} level(s) into {race.Name}. Bank remaining: {session.BankLevel}.";
        return true;
    }

    /// <summary>
    /// Withdraws up to the open skill points still needed to max all skills on the player's
    /// current race (bounded by race <c>max_level</c> and available bank balance) for <c>!bank all</c> (WCS-68).
    /// </summary>
    public bool TryWithdrawAllNeededBankLevels(CCSPlayerController player, out string feedback)
    {
        var session = GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null || (!session.IsBot && !session.IsLoaded))
        {
            feedback = "Session not loaded.";
            return false;
        }

        int toWithdraw = DebitNeededBankLevels(session, race, out feedback);
        if (toWithdraw == 0) return false;
        GiveLevelsInternal(player, toWithdraw, suppressVfx: true);
        return true;
    }

    internal static int DebitNeededBankLevels(PlayerSession session, RaceDefinition race, out string feedback)
    {
        if (session.BankLevel <= 0)
        {
            feedback = "Your Level Bank is empty (available: 0).";
            return 0;
        }

        int totalSkillMax = 0;
        int invested = 0;
        foreach (var sk in race.Skills)
        {
            totalSkillMax += sk.MaxLevel;
            invested += session.GetSkillLevel(sk.Key);
        }

        int toWithdraw = BankWithdrawCommand.ComputeAllWithdrawAmount(
            session.BankLevel,
            totalSkillMax,
            invested,
            session.UnusedPoints,
            session.RaceLevel,
            race.MaxLevel,
            out int openNeeded);

        if (toWithdraw <= 0)
        {
            feedback = openNeeded <= 0
                ? $"You already have enough skill points to max all skills on {race.Name} (Bank: {session.BankLevel})."
                : $"{race.Name} is already at max level ({race.MaxLevel}; Bank: {session.BankLevel}).";
            return 0;
        }

        int bankBefore = session.BankLevel;
        session.BankLevel -= toWithdraw;
        string capNote = toWithdraw < bankBefore
            ? $" (capped at {openNeeded} open skill point(s) needed for {race.Name})"
            : string.Empty;
        feedback = $"Withdrew {toWithdraw} level(s) into {race.Name}{capNote}. Bank remaining: {session.BankLevel}.";
        return toWithdraw;
    }

    internal static string KillXpReason(IEnumerable<string> parts, int levelBonus)
    {
        string reason = string.Join(" + ", parts);
        return levelBonus > 0 ? $"{reason} (level bonus: +{levelBonus} base XP)" : reason;
    }

    // Computes base kill/bot XP plus knife, headshot, and level-difference underdog bonuses
    internal (int Xp, List<string> Parts, int LevelBonus) CalculateKillXp(
        bool bot, string weapon, bool headshot, int attackerLevel, int victimLevel)
    {
        int xp = bot ? _config.KillBotXp : _config.KillXp;
        var parts = new List<string> { "a kill" };
        int levelBonus = 0;

        if (weapon.Contains("knife", StringComparison.OrdinalIgnoreCase) || weapon.Contains("bayonet", StringComparison.OrdinalIgnoreCase))
        {
            xp += _config.KnifeXp;
            parts.Add("knife");
        }
        if (headshot)
        {
            xp += _config.HeadshotXp;
            parts.Add("headshot");
        }
        if (victimLevel > attackerLevel && _config.BonusXpPerLevelDiff > 0)
        {
            int diff = Math.Min(victimLevel - attackerLevel, _config.BonusXpLevelCap);
            int bonus = diff * _config.BonusXpPerLevelDiff;
            if (bonus > 0)
            {
                xp += bonus;
                levelBonus = bonus;
            }
        }

        return (xp, parts, levelBonus);
    }

    public void AwardKillXp(CCSPlayerController attacker, CCSPlayerController victim, string weapon, bool headshot)
    {
        if (!World.EntityValid(attacker) || !World.EntityValid(victim) || World.Slot(attacker) == World.Slot(victim)) return;
        if (!_config.FfaEnabled && World.Team(attacker) == World.Team(victim)) return;

        var attSession = GetTypedSession(attacker);
        var vicSession = GetTypedSession(victim);
        if (attSession == null) return;

        var (xp, parts, levelBonus) = CalculateKillXp(World.IsBot(victim), weapon, headshot,
            attSession.RaceLevel, vicSession?.RaceLevel ?? 0);

        // Nemesis bounty (WCS-53): human-vs-human only; bots never build or pay a bounty.
        // nemesis_kills <= 0 disables tracking entirely inside the tracker.
        if (!World.IsBot(attacker) && !World.IsBot(victim))
        {
            switch (_nemesis.RecordKill(World.SteamId(attacker), World.SteamId(victim), _config.NemesisKills))
            {
                case NemesisKillResult.NemesisMarked:
                    _effects.PrintChat(victim,
                        $"{ChatColors.LightRed}{World.Name(attacker)} is your nemesis{ChatColors.Default} ({_config.NemesisKills} kills in a row). Kill them for +{_config.NemesisBonusXp} bonus XP!");
                    _effects.PrintChat(attacker,
                        $"You are now {ChatColors.LightRed}{World.Name(victim)}'s nemesis{ChatColors.Default}.");
                    break;
                case NemesisKillResult.Revenge:
                    if (_config.NemesisBonusXp > 0)
                    {
                        xp += _config.NemesisBonusXp;
                        parts.Add("nemesis revenge");
                    }
                    _effects.PrintChat(attacker,
                        $"{ChatColors.Green}Revenge!{ChatColors.Default} You killed your nemesis {World.Name(victim)}.");
                    _effects.PrintChat(victim,
                        $"{World.Name(attacker)} got their revenge on you. Nemesis streak reset.");
                    break;
            }
        }

        // Race mastery (WCS-57): human-vs-human kills with the active race only
        // (team kills already returned above, FFA counts as enemy kill). Counting
        // only marks the race dirty; the regular batched saves persist it, except
        // a tier-up, which saves immediately so the one-time reward cannot be
        // paid twice after a crash/reconnect.
        if (!World.IsBot(attacker) && !World.IsBot(victim) && attSession.IsLoaded
            && _config.MasteryKillThresholds.Count > 0)
        {
            var prog = attSession.CurrentProgress;
            prog.MasteryKills++;
            var (newTier, bankReward) = MasteryTiers.Evaluate(
                prog.MasteryKills, prog.MasteryTier,
                _config.MasteryKillThresholds, _config.MasteryBankRewards);
            attSession.MarkRaceDirty(prog.RaceKey);
            if (newTier > prog.MasteryTier)
            {
                prog.MasteryTier = newTier;
                attSession.BankLevel += bankReward;
                var race = _registry.GetRace(prog.RaceKey);
                _effects.PrintChat(attacker,
                    $"{ChatColors.Gold}Mastery unlocked:{ChatColors.Default} {MasteryTiers.Name(newTier)} {race?.Name ?? prog.RaceKey} ({prog.MasteryKills} kills)"
                    + (bankReward > 0 ? $" +{bankReward} Level Bank!" : "!"));
                SaveSession(attSession);
            }
        }

        GiveXp(attacker, xp, KillXpReason(parts, levelBonus));
    }

    // Only claims XP that GiveXp actually awarded; awardedXp <= 0 (bounty_xp disabled,
    // min_players_for_xp not met, unloaded session, max level) announces the streak
    // end without any XP claim.
    public static string FormatBountyClaimedMessage(
        string chatPrefix, string attackerName, string victimName, int victimStreak, int awardedXp)
    {
        string xpPart = awardedXp > 0 ? $" (+{awardedXp} XP)" : string.Empty;
        return $" {ChatColors.Green}{chatPrefix} {ChatColors.Yellow}Bounty claimed! {ChatColors.LightBlue}{attackerName}{ChatColors.Default} ended {ChatColors.LightRed}{victimName}{ChatColors.Default}'s {victimStreak}-kill streak{xpPart}!";
    }

    // Opt-in Most-Wanted bounty (WCS-81): tracks unbroken human kill streaks across the map,
    // resets on any death (including bots, suicides, world deaths, and TKs), announces once at
    // threshold, and pays flat bounty_xp once without XP-event multiplier stacking.
    public void HandleMostWantedDeath(CCSPlayerController? attacker, CCSPlayerController victim)
    {
        int threshold = _config.BountyStreakThreshold;
        if (threshold <= 0 || victim == null || !World.EntityValid(victim)) return;

        bool attackerValid = attacker != null && World.EntityValid(attacker);
        ulong attackerId = attackerValid ? World.SteamId(attacker!) : 0;
        bool attackerIsBot = !attackerValid || World.IsBot(attacker!);
        bool isTeamKill = attackerValid
            && World.Slot(attacker!) != World.Slot(victim)
            && !_config.FfaEnabled
            && World.Team(attacker!) == World.Team(victim);

        var outcome = _mostWanted.RecordKillEvent(
            attackerId,
            World.SteamId(victim),
            attackerIsBot,
            World.IsBot(victim),
            isTeamKill,
            threshold);

        if (outcome.BountyClaimed && attackerValid)
        {
            int bountyXp = _config.BountyXp;
            int awardedXp = bountyXp > 0
                ? GiveXp(attacker!, bountyXp, $"most-wanted bounty ({World.Name(victim)})", applyEventMultiplier: false)
                : 0;
            World.PrintToChatAll(FormatBountyClaimedMessage(
                _config.ChatPrefix, World.Name(attacker!), World.Name(victim),
                outcome.VictimStreakBeforeDeath, awardedXp));
        }

        if (outcome.AttackerBecameMostWanted && attackerValid)
        {
            string rewardHint = _config.BountyXp > 0
                ? $" Eliminate them for +{ChatColors.Green}{_config.BountyXp}{ChatColors.Default} bonus XP!"
                : string.Empty;
            World.PrintToChatAll(
                $" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.LightRed}MOST WANTED: {ChatColors.Yellow}{World.Name(attacker!)}{ChatColors.Default} is on a {outcome.AttackerNewStreak}-kill streak!{rewardHint}");
        }
    }

    // --- Opt-in Teammate Revive Support Contracts (WCS-88) ---

    public void RecordReviveContract(CCSPlayerController reviver, CCSPlayerController revived)
    {
        if (_config.ReviveContractXp <= 0 || reviver == null || !World.EntityValid(reviver) || revived == null || !World.EntityValid(revived))
            return;
        _reviveContracts.RecordRevive(World.SteamId(reviver), World.SteamId(revived), World.IsBot(reviver), World.IsBot(revived), _config.ReviveContractXp);
    }

    public void OnReviveContractPlayerDied(CCSPlayerController victim)
    {
        if (victim != null && World.EntityValid(victim) && !World.IsBot(victim))
            _reviveContracts.OnPlayerDeath(World.SteamId(victim));
    }

    public void OnReviveContractPlayerLeft(CCSPlayerController player)
    {
        if (player != null && World.EntityValid(player) && !World.IsBot(player))
            _reviveContracts.OnPlayerDisconnectOrTeamChange(World.SteamId(player));
    }

    public void ResetReviveContracts() => _reviveContracts.Clear();

    public void EvaluateReviveContractsAtRoundEnd(bool isWarmup)
    {
        if (isWarmup || _config.ReviveContractXp <= 0)
        {
            _reviveContracts.Clear();
            return;
        }

        var survivingHumans = new HashSet<ulong>();
        var teamBySteamId = new Dictionary<ulong, int>();
        var playerBySteamId = new Dictionary<ulong, CCSPlayerController>();

        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || World.IsBot(p) || World.IsHltv(p) || !World.Connected(p))
                continue;
            if (World.Team(p) != CsTeam.Terrorist && World.Team(p) != CsTeam.CounterTerrorist)
                continue;

            teamBySteamId[World.SteamId(p)] = (int)World.Team(p);
            playerBySteamId[World.SteamId(p)] = p;
            if (World.PawnAlive(p))
                survivingHumans.Add(World.SteamId(p));
        }

        var winners = _reviveContracts.EvaluateRoundEnd(survivingHumans, teamBySteamId);
        foreach (ulong reviverId in winners)
        {
            if (playerBySteamId.TryGetValue(reviverId, out var reviver))
            {
                GiveXp(reviver, _config.ReviveContractXp, "support contract (revived teammate survived)", applyEventMultiplier: false, enforceMinPlayers: true);
            }
        }
    }

    // --- Opt-in Dead/Spectator Round-Winner Predictions (WCS-94) ---

    public void HandlePrediction(CCSPlayerController player, int? explicitTeam, string? rawArg)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player))
            return;

        if (_config.PredictionXp <= 0)
        {
            _effects.PrintChat(player, "Round predictions are currently disabled on this server.");
            return;
        }

        int team;
        if (explicitTeam.HasValue)
        {
            team = explicitTeam.Value;
        }
        else if (string.IsNullOrWhiteSpace(rawArg))
        {
            if (_predictions.TryGetPrediction(World.SteamId(player), out int current))
                _effects.PrintChat(player, $"Your prediction is locked: {ChatColors.Gold}{PredictionTracker.FormatTeamName(current)}{ChatColors.Default} win this round.");
            else
                _effects.PrintChat(player, $"Usage: {ChatColors.Yellow}!twin{ChatColors.Default} or {ChatColors.Yellow}!ctwin{ChatColors.Default} (or !predict t | !predict ct) while dead/spectating for +{ChatColors.Green}{_config.PredictionXp} XP{ChatColors.Default}.");
            return;
        }
        else if (!PredictionTracker.TryParseTeam(rawArg, out team))
        {
            _effects.PrintChat(player, $"Invalid team '{rawArg.Trim()}'. Use {ChatColors.Yellow}!twin{ChatColors.Default}, {ChatColors.Yellow}!ctwin{ChatColors.Default}, or !predict t|ct.");
            return;
        }

        if (World.PawnAlive(player))
        {
            _effects.PrintChat(player, "Only dead players and spectators can predict the round winner.");
            return;
        }

        if (!_predictions.TryPlacePrediction(World.SteamId(player), team, World.IsBot(player), isAlive: false, _config.PredictionXp, out int existingTeam))
        {
            if (existingTeam != 0)
                _effects.PrintChat(player, $"Prediction already locked this round: {ChatColors.Gold}{PredictionTracker.FormatTeamName(existingTeam)}{ChatColors.Default}.");
            return;
        }

        _effects.PrintChat(player, $"Prediction locked: {ChatColors.Gold}{PredictionTracker.FormatTeamName(team)}{ChatColors.Default} win this round (+{ChatColors.Green}{_config.PredictionXp} XP{ChatColors.Default} if correct).");
    }

    public void MaybeHintPredictionOnDeath(CCSPlayerController victim, bool isWarmup)
    {
        if (isWarmup || _config.PredictionXp <= 0 || victim == null || !World.EntityValid(victim) || World.IsBot(victim) || World.IsHltv(victim))
            return;
        if (!_predictHintShownThisRound.Add(World.SteamId(victim)))
            return;
        _effects.PrintChat(victim, $"Predict the round winner while waiting: {ChatColors.Yellow}!twin{ChatColors.Default} or {ChatColors.Yellow}!ctwin{ChatColors.Default} (+{ChatColors.Green}{_config.PredictionXp} XP{ChatColors.Default}).");
    }

    public void EvaluatePredictionsAtRoundEnd(CsTeam winner, bool isWarmup)
    {
        if (isWarmup || _config.PredictionXp <= 0)
        {
            _predictions.Clear();
            return;
        }

        var winners = _predictions.EvaluateRoundEnd((int)winner);
        if (winners.Count == 0)
            return;

        var winnerSet = new HashSet<ulong>(winners);
        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || World.IsBot(p) || World.IsHltv(p) || !World.Connected(p))
                continue;
            if (!winnerSet.Remove(World.SteamId(p)))
                continue;

            int awarded = GiveXp(p, _config.PredictionXp, "correct round prediction", applyEventMultiplier: false, enforceMinPlayers: true);
            if (awarded > 0)
                _effects.PrintChat(p, $"{ChatColors.Green}Prediction correct!{ChatColors.Default} {PredictionTracker.FormatTeamName((int)winner)} won (+{awarded} XP).");
        }
    }

    // --- Opt-in Team Race-Diversity Bonus (WCS-96) ---

    /// <summary>
    /// Records a human player's first spawn race of the round. Later spawns
    /// (respawn/reincarnation, race switch) never overwrite it, so the bonus
    /// reflects the race actually played this round.
    /// </summary>
    public void RecordSpawnRaceForDiversity(CCSPlayerController player, string raceKey, bool raceEnabled, bool isWarmup)
    {
        if (!_config.TeamDiversityBonus || isWarmup || player == null || !World.EntityValid(player) || World.IsBot(player) || World.IsHltv(player))
            return;
        _spawnRacesThisRound.TryAdd(World.SteamId(player),
            new TeamDiversityBonusHelper.Entry(World.SteamId(player), (int)World.Team(player), raceKey, IsBot: false, RaceEnabled: raceEnabled));
    }

    public void EvaluateTeamDiversityAtRoundEnd(bool isWarmup)
    {
        var entries = _spawnRacesThisRound.Values.ToList();
        _spawnRacesThisRound.Clear();
        if (isWarmup || !_config.TeamDiversityBonus || _config.TeamDiversityBonusXp <= 0 || entries.Count == 0)
            return;

        var (eligible, distinctByTeam) = TeamDiversityBonusHelper.Evaluate(entries, _config.TeamDiversityMinRaces);
        if (eligible.Count == 0)
            return;

        var eligibleSet = new HashSet<ulong>(eligible);
        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || World.IsBot(p) || World.IsHltv(p) || !World.Connected(p))
                continue;
            if (!eligibleSet.Remove(World.SteamId(p)))
                continue;

            int distinct = distinctByTeam.TryGetValue((int)World.Team(p), out int d) ? d : _config.TeamDiversityMinRaces;
            int awarded = GiveXp(p, _config.TeamDiversityBonusXp, $"team race diversity ({distinct} races)",
                applyEventMultiplier: false, enforceMinPlayers: true);
            if (awarded > 0)
                _effects.PrintChat(p, $"{ChatColors.Green}Team diversity bonus!{ChatColors.Default} Your team fielded {distinct} different races (+{awarded} XP).");
        }
    }

    // --- Map Session Summary (WCS-98, !wcssession) ---

    public void ShowMapSessionStats(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player))
            return;

        var session = GetTypedSession(player);
        if (session == null || !session.IsLoaded)
        {
            _effects.PrintChat(player, "Your WCS profile is still loading — please try !wcssession again in a moment.");
            return;
        }

        string raceName = _registry.GetRace(session.CurrentRaceKey)?.Name ?? session.CurrentRaceKey;
        foreach (string line in session.MapSession.FormatChatLines(raceName, session.RaceLevel))
            _effects.PrintChat(player, line);
    }

    // --- Opt-in Daily Multi-Objective Quest (WCS-95) ---

    public void RecordDailyQuestEvent(CCSPlayerController player, DailyQuestEvent ev, bool isWarmup)
    {
        if (_config.DailyQuestXp <= 0 || isWarmup || player == null || !World.EntityValid(player) || World.IsBot(player) || World.IsHltv(player))
            return;

        if (_config.MinPlayersForXp > 0 && !ShouldAwardMatchXp(_config.MinPlayersForXp, CountConnectedHumanPlayers(), enforceMinPlayers: true))
            return;

        var session = GetTypedSession(player);
        if (session == null || !session.IsLoaded)
            return;

        var (changed, justCompleted) = session.DailyQuest.RecordEvent(ev, DateTime.UtcNow);
        if (!changed)
            return;

        if (justCompleted)
        {
            int awarded = GiveXp(player, _config.DailyQuestXp, "Daily Quest completed", applyEventMultiplier: false, enforceMinPlayers: true);
            SaveSession(session);
            _effects.PrintChat(player, $"{ChatColors.Gold}Daily Quest completed!{ChatColors.Default} Earned +{ChatColors.Green}{awarded} XP{ChatColors.Default}!");
        }
        else
        {
            session.MarkRaceDirty(session.CurrentRaceKey);
        }
    }

    public void ShowDailyQuestStatus(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player))
            return;

        if (_config.DailyQuestXp <= 0)
        {
            _effects.PrintChat(player, "Daily Quests are currently disabled on this server.");
            return;
        }

        var session = GetTypedSession(player);
        if (session == null || !session.IsLoaded)
        {
            _effects.PrintChat(player, "Your WCS profile is still loading — please try !quest again in a moment.");
            return;
        }

        foreach (string line in session.DailyQuest.FormatChatLines(_config.DailyQuestXp, DateTime.UtcNow))
            _effects.PrintChat(player, line);
    }

    public string? BuildRoundStartQuestToastHtml(CCSPlayerController player)
    {
        if (_config.DailyQuestXp <= 0 || player == null || !World.EntityValid(player) || World.IsBot(player) || World.IsHltv(player))
            return null;

        var session = GetTypedSession(player);
        if (session == null || !session.IsLoaded)
            return null;

        return session.DailyQuest.FormatRoundStartToastHtml(_config.DailyQuestXp, DateTime.UtcNow);
    }
}
