namespace WCS2.Data;

/// <summary>
/// Persisted top-level player profile, progression bank, and UI/notification preferences.
/// </summary>
public sealed class PlayerRecord
{
    public ulong SteamId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CurrentRace { get; set; } = "undead_scourge";
    public long LastConnect { get; set; }
    public int BankLevel { get; set; }
    public int RestedXp { get; set; }
    public int TotalLevel { get; set; }
    public string MenuType { get; set; } = "wasd";
    public string MenuSelectKey { get; set; } = "F";
    public bool InspectUltimate { get; set; }
    public string UltimateNotifications { get; set; } = string.Empty;
    public bool UltimateSounds { get; set; } = true;
    public bool SkillSounds { get; set; } = true;
    public int? SkillSoundVolume { get; set; }
    public int EffectQuality { get; set; } = 3;
    public bool KillRecapEnabled { get; set; } = true;
    public int KillRecapSeconds { get; set; } = 7;
    public bool ShopAutoBuyEnabled { get; set; } = false;
    public bool WeeklyHudEnabled { get; set; } = true;
    public string? HudPreference { get; set; }
    public bool EffectsHudEnabled { get; set; } = true;
    public int WeeklyHudPosition { get; set; }
    public int SkillHudPosition { get; set; }
    public bool ItemHudEnabled { get; set; } = true;
    public bool SpawnTextEnabled { get; set; } = true;
    public bool SpectatorInfoEnabled { get; set; } = true;
    /// <summary>Comma-separated favorite race keys for the !changerace Favorites category.</summary>
    public string FavoriteRaces { get; set; } = string.Empty;
    /// <summary>UTC date (yyyy-MM-dd) of the player's current Daily Quest progress (WCS-95).</summary>
    public string QuestDate { get; set; } = string.Empty;
    /// <summary>Serialized Daily Quest progress counters and completion flag (WCS-95).</summary>
    public string WeeklyProgress { get; set; } = string.Empty;
    public string QuestProgress { get; set; } = string.Empty;
}

/// <summary>
/// Persisted XP, level, unspent skill points, and prestige count for one (player, race) pair.
/// </summary>
public sealed class RaceRecord
{
    public ulong SteamId { get; set; }
    public string RaceKey { get; set; } = string.Empty;
    public int Xp { get; set; }
    public int Level { get; set; }
    public int Unused { get; set; }
    public int Prestige { get; set; }
    public int PrestigeGranted { get; set; }
    public int PrestigeLevels { get; set; }
    /// <summary>Lifetime human-vs-human kills with this race (WCS-57 mastery).</summary>
    public int MasteryKills { get; set; }
    /// <summary>Highest mastery tier already rewarded (WCS-57); prevents double payment.</summary>
    public int MasteryTier { get; set; }
}

/// <summary>
/// Persisted point allocation for a single skill within a player's race.
/// </summary>
public sealed class SkillRecord
{
    public ulong SteamId { get; set; }
    public string RaceKey { get; set; } = string.Empty;
    public string SkillKey { get; set; } = string.Empty;
    public int Level { get; set; }
}

/// <summary>
/// Leaderboard projection aggregating a player's total level across all races.
/// </summary>
public sealed class TopPlayerEntry
{
    public ulong SteamId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string CurrentRace { get; set; } = string.Empty;
    public int TotalLevel { get; set; }
    public int TotalPrestige { get; set; }
}

/// <summary>
/// Per-race leaderboard projection ordered by Prestige DESC, Level DESC, XP DESC (WCS-64).
/// </summary>
public sealed class RaceTopPlayerEntry
{
    public ulong SteamId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Prestige { get; set; }
    public int Level { get; set; }
    public int Xp { get; set; }
}

/// <summary>
/// Composite hydration payload returned when loading a player's full profile from storage.
/// </summary>
public sealed class LoadedPlayerData
{
    public PlayerRecord? Player { get; init; }
    public List<RaceRecord> Races { get; init; } = new();
    public List<SkillRecord> Skills { get; init; } = new();
}

/// <summary>
/// Aggregated per-race balance statistics (local only, no player identity attached).
/// Used both as a stored row and as an increment delta when flushing buffered counts.
/// </summary>
public sealed class RaceStatsRecord
{
    public string RaceKey { get; set; } = string.Empty;
    public long Picks { get; set; }
    public long Kills { get; set; }
    public long Deaths { get; set; }

    /// <summary>Kills per death; deaths are floored at 1 so a flawless race shows its kill count.</summary>
    public double KdRatio => (double)Kills / Math.Max(1, Deaths);
}

/// <summary>
/// Result of an online database backup: snapshot path, its size, and how many
/// older snapshots rotation pruned to stay within the keep limit.
/// </summary>
public sealed record DbBackupResult(string Path, long SizeBytes, int PrunedCount);

/// <summary>
/// Result of staging a database restore: the validated backup that will be
/// swapped in on the next plugin load, and where it is staged meanwhile.
/// </summary>
public sealed record DbRestoreResult(string SourcePath, string PendingPath);

/// <summary>
/// Single local audit log entry for an admin menu action or <c>wcs_*</c> admin command.
/// Stored strictly in the server's local SQLite database; never sent to telemetry.
/// </summary>
public sealed class AdminLogRecord
{
    public long Id { get; set; }
    public long TimestampUtc { get; set; }
    public ulong AdminSteamId { get; set; }
    public string AdminName { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public ulong TargetSteamId { get; set; }
    public string Details { get; set; } = string.Empty;
}

/// <summary>
/// Persistence abstraction for player progression, skill allocations, and leaderboard queries.
/// Writes are queued asynchronously via <see cref="EnqueueSavePlayer"/> to avoid blocking the game thread.
/// </summary>
public interface IWcsRepository : IDisposable
{
    Task InitializeAsync();
    Task<LoadedPlayerData> LoadPlayerAsync(ulong steamId);
    bool EnqueueSavePlayer(PlayerRecord player, IReadOnlyCollection<RaceRecord> races, IReadOnlyCollection<SkillRecord> skills);
    Task<List<TopPlayerEntry>> GetTopPlayersAsync(int limit = 10);
    Task<List<RaceTopPlayerEntry>> GetTopPlayersByRaceAsync(string raceKey, int limit = 10);
    Task<(int Rank, int TotalPlayers, int TotalLevel)> GetPlayerRankAsync(ulong steamId);
    /// <summary>
    /// Waits until every write enqueued before this call has finished.
    /// Returns <c>false</c> when the flush could not be confirmed (timeout, or the
    /// repository is already disposed / no longer accepting writes), so callers that
    /// need a complete snapshot (e.g. backups) can fail instead of assuming success.
    /// </summary>
    Task<bool> FlushAsync();

    /// <summary>Queues per-race stat increments on the background writer; never blocks the caller.</summary>
    bool EnqueueRaceStats(IReadOnlyCollection<RaceStatsRecord> deltas);

    /// <summary>Queues a full reset of <c>race_stats</c> on the background writer (idempotent).</summary>
    bool EnqueueResetRaceStats();

    /// <summary>All stored race stats, most-picked first.</summary>
    Task<List<RaceStatsRecord>> GetRaceStatsAsync();

    /// <summary>Queues a best-effort admin audit log entry on the background writer; never blocks the caller.</summary>
    bool EnqueueAdminLog(AdminLogRecord entry);

    /// <summary>Returns the most recent <paramref name="limit"/> admin audit log entries, newest first.</summary>
    Task<List<AdminLogRecord>> GetRecentAdminLogsAsync(int limit = 20, string? actionFilter = null);

    /// <summary>
    /// Creates a consistent online snapshot of the database next to it (timestamped
    /// file name) without stopping the server, then prunes older snapshots beyond
    /// <paramref name="keep"/>. Only files matching the backup naming pattern are pruned.
    /// Throws when queued writes could not be flushed first, so an incomplete snapshot
    /// is never reported as success and never rotates older, complete snapshots away.
    /// </summary>
    Task<DbBackupResult> CreateBackupAsync(int keep);

    /// <summary>
    /// Validates a backup snapshot (newest when <paramref name="backupFileName"/>
    /// is null) and stages it to replace the live database on the next plugin
    /// load; the current database is quarantined at that point, never deleted.
    /// Throws when the candidate is missing, corrupt, from a newer schema, or
    /// queued writes cannot be flushed first.
    /// </summary>
    Task<DbRestoreResult> RestoreBackupAsync(string? backupFileName = null);
}
