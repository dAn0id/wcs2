using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Data;
using WCS2.Skills;

namespace WCS2.Core;

// Per-race XP, level, unspent skill points, prestige tier, and allocated skill levels for a single player.
public sealed class RaceProgress
{
    public string RaceKey { get; set; } = string.Empty;
    public int Xp { get; set; }
    public int Level { get; set; }
    public int Unused { get; set; }
    public int Prestige { get; set; }
    public int PrestigeGranted { get; set; }
    public int PrestigeLevels { get; set; }
    public int DisplayPrestige => (int)Math.Min(int.MaxValue, (long)Prestige + PrestigeGranted);

    // Uncapped races can earn more points than their unlocked skills can accept.
    internal int SpendablePoints(Config.RaceDefinition race)
    {
        int points = 0;
        foreach (var skill in race.Skills)
        {
            if (points >= Unused) break;
            if (Level < skill.RequiredLevel) continue;
            int rank = Skills.GetValueOrDefault(skill.Key);
            if (rank < skill.MaxLevel)
                points += Math.Min(Unused - points, skill.MaxLevel - rank);
        }
        return points;
    }

    public void GrantPrestige(int delta)
        => PrestigeGranted = (int)Math.Clamp((long)PrestigeGranted + delta, 0, int.MaxValue);

    public void CompletePrestige()
    {
        PrestigeLevels = (int)Math.Min(int.MaxValue, (long)PrestigeLevels + Level);
        Level = Xp = Unused = 0;
        Skills.Clear();
        Prestige++;
    }

    public bool AtPrestigeCap(int max) => max > 0 && Prestige >= max;

    /// <summary>Lifetime human-vs-human kills with this race (WCS-57 mastery).</summary>
    public int MasteryKills { get; set; }
    /// <summary>Highest mastery tier already rewarded (WCS-57).</summary>
    public int MasteryTier { get; set; }
    public Dictionary<string, int> Skills { get; } = new(StringComparer.OrdinalIgnoreCase);
}

// Runtime session cache for a connected player or bot, holding race progression, active shop items,
// skill cooldowns, combat markers, and dirty-race tracking for incremental database saves.
public sealed class PlayerSession : IPlayerSession
{
    private readonly Dictionary<string, RaceProgress> _races = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dirtyRaces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _cooldownExpiresAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _roundPurchases = new(StringComparer.OrdinalIgnoreCase);

    // Parallel dictionary + list keeps O(1) lookup while allowing allocation-free indexed scans on hot combat paths
    private readonly Dictionary<string, int> _activeItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string ItemKey, int Count)> _activeItemsList = new();

    // Identity and DB hydration lifecycle
    public ulong SteamId { get; set; }
    public int Slot { get; set; }
    public string PlayerName { get; set; } = string.Empty;
    public bool IsBot { get; set; }
    public bool IsLoaded { get; set; }
    public bool IsLoadingFromDb { get; set; }
    public DateTimeOffset? LastLoadFailedAt { get; set; }
    public int DbLoadGeneration { get; set; }
    public bool IsDirty { get; set; }
    public bool SpawnedBeforeDbLoad { get; set; }

    // Persistent progression and user preferences
    public string CurrentRaceKey { get; set; } = "undead_scourge";
    public string? PendingRaceKey { get; set; }
    public bool PendingSkillReset { get; set; }
    public int BankLevel { get; set; }
    public int RestedXp { get; set; }
    public long LastConnect { get; set; }
    public string MenuType { get; set; } = "wasd";
    public string MenuSelectKey { get; set; } = "F";
    public bool InspectUltimate { get; set; }
    private bool _inspectHeld;
    internal bool PressedInspect(bool down, bool menuOpen)
    {
        bool pressed = down && !_inspectHeld;
        _inspectHeld = down;
        return pressed && InspectUltimate && !menuOpen;
    }
    public string UltimateNotifications { get; set; } = string.Empty;
    public bool UltimateSounds { get; set; } = true;
    public bool SkillSounds { get; set; } = true;
    public int? SkillSoundVolume { get; set; }
    public bool ShowRaceArrival { get; set; }
    public int EffectQuality { get; set; } = 3;
    public bool KillRecapEnabled { get; set; } = true;
    public int KillRecapSeconds { get; set; } = 7;
    public bool ShopAutoBuyEnabled { get; set; } = false;
    public bool WeeklyHudEnabled { get; set; } = true;
    public bool EffectsHudEnabled { get; set; } = true;
    internal Hud.HudPreference HudPreference { get; set; }
    public int WeeklyHudPosition { get; set; }
    public int SkillHudPosition { get; set; }

    internal const int SkillHudOff = 3;

    internal void CycleSkillPosition(bool extended)
    {
        SkillHudPosition = SkillHudPosition switch { 0 => 1, 1 when extended => 2, 1 or 2 => SkillHudOff, _ => 0 };
        if (SkillHudPosition == 2 && WeeklyHudEnabled && WeeklyHudPosition == 3) WeeklyHudPosition = 0;
    }

    internal void CycleWeeklyPosition()
    {
        if (!WeeklyHudEnabled || WeeklyHudPosition == 3)
        {
            WeeklyHudEnabled = !WeeklyHudEnabled;
            WeeklyHudPosition = 0;
            return;
        }
        WeeklyHudPosition++;
        if (WeeklyHudPosition == 3 && SkillHudPosition == 2) SkillHudPosition = 0;
    }
    public bool ItemHudEnabled { get; set; } = true;
    public bool SpawnTextEnabled { get; set; } = true;
    public bool SpectatorInfoEnabled { get; set; } = true;

    // Favorite races (persistent, !changerace) and recently played races (session only, max 3)
    private readonly List<string> _favoriteRaceKeys = new();
    private readonly List<string> _recentRaceKeys = new();
    public IReadOnlyList<string> FavoriteRaceKeys => _favoriteRaceKeys;
    public IReadOnlyList<string> RecentRaceKeys => _recentRaceKeys;

    public bool IsFavoriteRace(string raceKey)
        => _favoriteRaceKeys.Contains(raceKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>Toggles a favorite race; returns true when it is a favorite afterwards.</summary>
    public bool ToggleFavoriteRace(string raceKey)
    {
        if (string.IsNullOrWhiteSpace(raceKey)) return false;
        int idx = _favoriteRaceKeys.FindIndex(k => k.Equals(raceKey, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _favoriteRaceKeys.RemoveAt(idx);
            return false;
        }
        _favoriteRaceKeys.Add(raceKey.Trim());
        return true;
    }

    public void SetFavoriteRaceKeys(IEnumerable<string> raceKeys)
    {
        _favoriteRaceKeys.Clear();
        foreach (string key in raceKeys)
        {
            if (!string.IsNullOrWhiteSpace(key) && !IsFavoriteRace(key.Trim()))
                _favoriteRaceKeys.Add(key.Trim());
        }
    }

    public string SerializeFavoriteRaceKeys() => string.Join(",", _favoriteRaceKeys);

    /// <summary>Parses the persisted comma-separated favorite race keys, dropping blanks and duplicates.</summary>
    public static List<string> ParseFavoriteRaceKeys(string? stored)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(stored)) return result;
        foreach (string part in stored.Split(','))
        {
            string key = part.Trim();
            if (key.Length > 0 && !result.Contains(key, StringComparer.OrdinalIgnoreCase))
                result.Add(key);
        }
        return result;
    }

    /// <summary>Records a played race at the front of the session recent list (distinct, max 3).</summary>
    public void RecordRecentRace(string raceKey)
    {
        if (string.IsNullOrWhiteSpace(raceKey)) return;
        _recentRaceKeys.RemoveAll(k => k.Equals(raceKey, StringComparison.OrdinalIgnoreCase));
        _recentRaceKeys.Insert(0, raceKey.Trim());
        if (_recentRaceKeys.Count > 3)
            _recentRaceKeys.RemoveRange(3, _recentRaceKeys.Count - 3);
    }

    // Round/match transient flags
    public bool UltimateBlocked { get; set; }
    public bool SkillsDisabled { get; set; }
    public int LastBotRandomizedRound { get; set; } = -1;
    // In-memory map-session counters for !wcssession (WCS-98); never persisted.
    public MapSessionStats MapSession { get; } = new();
    internal WeeklyBook Weekly { get; set; } = new();
    public DailyQuestProgress DailyQuest { get; set; } = new();

    // Combat/respawn tracking
    public Vector? LastDeathOrigin { get; set; }
    public List<string> LastDeathWeapons { get; set; } = new();
    public Vector? LastSafeOrigin { get; set; }
    public List<string> LastPurchasedItems { get; } = new();

    public IReadOnlyDictionary<string, RaceProgress> AllRaces => _races;
    public IReadOnlyDictionary<string, int> ActiveItems => _activeItems;
    public bool HasActiveItems => _activeItemsList.Count > 0;
    internal int EquippedCount => _activeItemsList.Sum(entry => entry.Count);
    public int ActiveItemCount => _activeItemsList.Count;
    public (string ItemKey, int Count) GetActiveItemAt(int index) => _activeItemsList[index];

    // --- Dirty Tracking & Race Progress ---

    public void ClearRaces()
    {
        _races.Clear();
        _dirtyRaces.Clear();
    }

    public void MarkRaceDirty(string raceKey)
    {
        if (!string.IsNullOrWhiteSpace(raceKey))
            _dirtyRaces.Add(raceKey);
        IsDirty = true;
    }

    public void MarkRacesDirty(IEnumerable<string> raceKeys)
    {
        foreach (var k in raceKeys)
        {
            if (!string.IsNullOrWhiteSpace(k))
                _dirtyRaces.Add(k);
        }
        IsDirty = true;
    }

    public void ClearDirtyRaces() => _dirtyRaces.Clear();

    // Returns cached progress or seeds a new entry; DB hydration passes initializeAtLevelOne=false to preserve stored zeros
    public RaceProgress GetOrCreateRaceProgress(string raceKey, bool initializeAtLevelOne = true)
    {
        if (!_races.TryGetValue(raceKey, out var prog))
        {
            prog = new RaceProgress
            {
                RaceKey = raceKey,
                Level = initializeAtLevelOne ? 1 : 0,
                Unused = initializeAtLevelOne ? 1 : 0
            };
            _races[raceKey] = prog;
            if (IsLoaded && !IsBot)
                _dirtyRaces.Add(raceKey);
        }
        return prog;
    }

    /// <summary>
    /// Read-only peek at stored progress for <paramref name="raceKey"/> (WCS-76):
    /// returns the stored entry, or a transient level-0 progress for a race the
    /// player has not played yet. Unlike <see cref="GetOrCreateRaceProgress"/> this
    /// never inserts into the session and never marks anything dirty, so merely
    /// inspecting a race (e.g. <c>!myinfo &lt;race&gt;</c>) creates no DB entry.
    /// </summary>
    public RaceProgress GetOrPeekRaceProgress(string raceKey)
    {
        if (!string.IsNullOrWhiteSpace(raceKey) && _races.TryGetValue(raceKey, out var prog))
            return prog;
        return new RaceProgress { RaceKey = raceKey ?? string.Empty, Level = 0, Unused = 0 };
    }

    public RaceProgress CurrentProgress => GetOrCreateRaceProgress(CurrentRaceKey);

    public int RaceLevel => CurrentProgress.Level;
    public int RaceXp => CurrentProgress.Xp;
    public int UnusedPoints => CurrentProgress.Unused;
    public int CurrentRacePrestige => CurrentProgress.DisplayPrestige;
    public int TotalPrestige => (int)Math.Min(int.MaxValue, _races.Values.Sum(r => (long)r.DisplayPrestige));
    public int TotalLevel => (int)Math.Min(int.MaxValue, _races.Values.Sum(r => (long)r.Level + r.PrestigeLevels));

    public int GetRacePrestige(string raceKey)
        => _races.TryGetValue(raceKey, out var rp) ? rp.DisplayPrestige : 0;

    public IReadOnlyDictionary<string, int> SkillLevels => CurrentProgress.Skills;

    public int GetSkillLevel(string skillKey)
    {
        return CurrentProgress.Skills.TryGetValue(skillKey, out var lvl) ? lvl : 0;
    }

    public void SetSkillLevel(string skillKey, int level)
    {
        var prog = CurrentProgress;
        prog.Skills[skillKey] = Math.Max(0, level);
        MarkRaceDirty(prog.RaceKey);
    }

    // --- Skill Cooldowns ---

    internal Func<float> CooldownClock { get; init; } = static () => Server.CurrentTime;

    // Checks remaining cooldown against Server.CurrentTime and lazily prunes expired entries
    public bool IsOnCooldown(string skillKey, out float remainingSeconds)
    {
        if (_cooldownExpiresAt.TryGetValue(skillKey, out var expiresAt))
        {
            float rem = expiresAt - CooldownClock();
            if (rem > 0.01f)
            {
                remainingSeconds = rem;
                return true;
            }
            _cooldownExpiresAt.Remove(skillKey);
        }
        remainingSeconds = 0f;
        return false;
    }

    private readonly Dictionary<string,float> _hudDurations = new(StringComparer.OrdinalIgnoreCase);
    internal float HudDuration(string key) => _hudDurations.GetValueOrDefault(key);
    public void SetCooldown(string skillKey, float seconds)
    {
        if (seconds <= 0f)
        {
            _cooldownExpiresAt.Remove(skillKey);
            return;
        }
        _hudDurations[skillKey] = seconds;
        _cooldownExpiresAt[skillKey] = CooldownClock() + seconds;
    }

    public void ResetCooldown(string skillKey) => _cooldownExpiresAt.Remove(skillKey);
    public void ResetAllCooldowns() { _cooldownExpiresAt.Clear(); _hudDurations.Clear(); }

    // --- Active Shop Items & Per-Round Purchase Caps ---

    public int GetRoundPurchaseCount(string itemKey)
        => _roundPurchases.TryGetValue(itemKey, out var c) ? c : 0;

    public void RecordRoundPurchase(string itemKey)
    {
        if (string.IsNullOrWhiteSpace(itemKey)) return;
        _roundPurchases[itemKey] = GetRoundPurchaseCount(itemKey) + 1;
    }

    public void RevertRoundPurchase(string itemKey)
    {
        if (string.IsNullOrWhiteSpace(itemKey)) return;
        int cur = GetRoundPurchaseCount(itemKey);
        if (cur <= 1)
            _roundPurchases.Remove(itemKey);
        else
            _roundPurchases[itemKey] = cur - 1;
    }

    public void ClearRoundPurchases() => _roundPurchases.Clear();

    internal ShopHealthLimit ShopHealth { get; } = new();

    public int GetItemCount(string itemKey) => _activeItems.TryGetValue(itemKey, out var c) ? c : 0;

    // Updates item stack count while keeping the parallel lookup map and iteration list in sync
    public void AddItemCount(string itemKey, int delta = 1)
    {
        int next = GetItemCount(itemKey) + delta;
        if (next <= 0)
        {
            _activeItems.Remove(itemKey);
            for (int i = _activeItemsList.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_activeItemsList[i].ItemKey, itemKey, StringComparison.OrdinalIgnoreCase))
                {
                    _activeItemsList.RemoveAt(i);
                    break;
                }
            }
            return;
        }

        _activeItems[itemKey] = next;
        for (int i = 0; i < _activeItemsList.Count; i++)
        {
            if (string.Equals(_activeItemsList[i].ItemKey, itemKey, StringComparison.OrdinalIgnoreCase))
            {
                _activeItemsList[i] = (itemKey, next);
                return;
            }
        }
        _activeItemsList.Add((itemKey, next));
    }

    public void ClearItems(Func<string, bool>? predicate = null)
    {
        if (predicate == null)
        {
            _activeItems.Clear();
            _activeItemsList.Clear();
            return;
        }
        for (int i = _activeItemsList.Count - 1; i >= 0; i--)
        {
            string k = _activeItemsList[i].ItemKey;
            if (predicate(k))
            {
                _activeItems.Remove(k);
                _activeItemsList.RemoveAt(i);
            }
        }
    }

    // --- Database Serialization ---

    // Snapshots session state into DB records; dirtyRacesOnly limits writes to races mutated since the last save
    public (PlayerRecord Player, List<RaceRecord> Races, List<SkillRecord> Skills) ToDbRecords(bool dirtyRacesOnly = false)
    {
        var p = new PlayerRecord
        {
            SteamId = SteamId,
            Name = PlayerName,
            CurrentRace = CurrentRaceKey,
            LastConnect = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            BankLevel = BankLevel,
            RestedXp = RestedXp,
            TotalLevel = TotalLevel,
            MenuType = MenuType,
            MenuSelectKey = MenuSelectKey,
            InspectUltimate = InspectUltimate,
            UltimateNotifications = UltimateNotifications,
            UltimateSounds = UltimateSounds,
            SkillSounds = SkillSounds,
            SkillSoundVolume = SkillSoundVolume,
            EffectQuality = EffectQuality,
            KillRecapEnabled = KillRecapEnabled,
            KillRecapSeconds = KillRecapSeconds,
            ShopAutoBuyEnabled = ShopAutoBuyEnabled,
            WeeklyHudEnabled = WeeklyHudEnabled,
            EffectsHudEnabled = EffectsHudEnabled,
            HudPreference = HudPreference.Save(),
            WeeklyHudPosition = WeeklyHudPosition,
            SkillHudPosition = SkillHudPosition,
            ItemHudEnabled = ItemHudEnabled,
            SpawnTextEnabled = SpawnTextEnabled,
            SpectatorInfoEnabled = SpectatorInfoEnabled,
            FavoriteRaces = SerializeFavoriteRaceKeys(),
            WeeklyProgress = Weekly.Serialize(),
            QuestDate = DailyQuest.Date,
            QuestProgress = string.IsNullOrEmpty(DailyQuest.Date) ? string.Empty : DailyQuest.SerializeProgress()
        };

        var raceRecs = new List<RaceRecord>(dirtyRacesOnly ? _dirtyRaces.Count : _races.Count);
        var skillRecs = new List<SkillRecord>();

        if (dirtyRacesOnly)
        {
            foreach (var raceKey in _dirtyRaces)
            {
                if (!_races.TryGetValue(raceKey, out var rp)) continue;
                AppendRaceRecords(rp, raceRecs, skillRecs);
            }
        }
        else
        {
            foreach (var rp in _races.Values)
            {
                AppendRaceRecords(rp, raceRecs, skillRecs);
            }
        }
        return (p, raceRecs, skillRecs);
    }

    private void AppendRaceRecords(RaceProgress rp, List<RaceRecord> raceRecs, List<SkillRecord> skillRecs)
    {
        raceRecs.Add(new RaceRecord
        {
            SteamId = SteamId,
            RaceKey = rp.RaceKey,
            Xp = rp.Xp,
            Level = rp.Level,
            Unused = rp.Unused,
            Prestige = rp.Prestige,
            PrestigeGranted = rp.PrestigeGranted,
            PrestigeLevels = rp.PrestigeLevels,
            MasteryKills = rp.MasteryKills,
            MasteryTier = rp.MasteryTier
        });
        foreach (var (sk, lvl) in rp.Skills)
        {
            skillRecs.Add(new SkillRecord
            {
                SteamId = SteamId,
                RaceKey = rp.RaceKey,
                SkillKey = sk,
                Level = lvl
            });
        }
    }
}
