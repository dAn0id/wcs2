using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace WCS2.Data;

/// <summary>
/// SQLite-backed <see cref="IWcsRepository"/> using WAL mode, a single-writer background queue
/// for non-blocking saves, transient SQLITE_BUSY/LOCKED retries, and incremental per-race persistence.
/// The queue coalesces pending saves per player (at most one pending save per SteamID, merged
/// race/skill subsets) and is bounded, so a stalled writer cannot grow memory without limit
/// or replay a backlog of stale snapshots.
/// </summary>
public sealed class SqliteWcsRepository : IWcsRepository
{
    private const int MaxDisconnectedRecoveryAttempts = 2;
    // Hard bounds for the write queue: far above any server's player/race count, so hitting
    // them means the writer is stalled; new-player saves are then rejected (caller keeps the
    // session dirty) instead of queueing without limit. Merging into an already-pending save
    // always succeeds, even at capacity.
    internal const int MaxPendingPlayers = 512;
    internal const int MaxPendingRaceStatKeys = 256;
    internal const int MaxPendingAdminLogs = 512;
    /// <summary>Schema version this build writes; newer databases are refused, never downgraded.</summary>
    internal const int CurrentSchemaVersion = 13;
    // Generous sanity bound for reconciling persisted progression values: far above
    // anything reachable through gameplay, low enough to keep sums overflow-safe.
    internal const int MaxSaneProgressionValue = 1_000_000;
    private static int _nativeResolverRegistered;

    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly ILogger _logger;
    private readonly int _backupKeep;
    private string? _lastAutoBackupPath;

    /// <summary>
    /// True when persistence is disabled because the database is corrupt without a
    /// usable backup, belongs to a newer schema, or initialization failed. The plugin
    /// keeps running (gameplay without persistence) instead of dying in Load(), and
    /// the database file is left untouched for manual recovery.
    /// </summary>
    public bool IsDegraded { get; private set; }
    public string? DegradedReason { get; private set; }

    internal void EnterDegradedMode(string reason)
    {
        if (IsDegraded) return;
        IsDegraded = true;
        DegradedReason = reason;
        _logger.LogError(
            "[WCS2] DATABASE DEGRADED MODE: {Reason} Persistence is disabled; player progress " +
            "will NOT be saved and existing data was left untouched at '{Path}'. Fix the problem " +
            "and restart the plugin/server to re-enable persistence.",
            reason, _databasePath);
    }
    private readonly Task _writerTask;
    private readonly object _queueGate = new();
    // Only forgotten IDs need a nonzero generation. Access exclusively under _queueGate.
    private readonly Dictionary<ulong, long> _forgetGeneration = new();
    internal Action<Action>? ScheduleRecoveryForTest { get; set; }
    private readonly Queue<WriteJob> _writeQueue = new();
    private readonly Dictionary<ulong, PendingPlayerSave> _pendingPlayers = new();
    private Dictionary<string, RaceStatsRecord> _pendingRaceStats = new(StringComparer.OrdinalIgnoreCase);
    private int _pendingAdminLogCount;
    private bool _raceStatsQueued;
    private readonly SemaphoreSlim _writeSignal = new(0);
    // Serializes online backups so menu and console triggers can never race
    // the same-second file-name suffix check or the rotation prune.
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private readonly List<(long Seq, long FailedBaseline, TaskCompletionSource<bool> Tcs)> _flushWaiters = new();
    private long _nextSeq;
    private long _completedSeq;
    // Number of queued jobs that finished without persisting (save failed after
    // retries, admin-log/stats insert failed, forget failed). Flush waiters compare
    // against their baseline so a flush never reports success over a dropped write.
    private long _failedWriteCount;
    // Disconnected-recovery snapshots scheduled but not yet re-queued. A flush
    // must not report success while one is outstanding: its data is not in the
    // database yet, so a load/backup would silently miss it (M7).
    private int _pendingRecoveries;
    // Floor for pruned _forgetGeneration tombstones (see PruneForgetGenerationsLocked).
    private long _forgetGenerationFloor;
    // admin_log retention: rows beyond this are pruned on insert (audit trail is
    // operational data, not player progress). Internal seam for tests.
    internal int AdminLogKeepLimit = 10_000;
    // Shutdown drain caps; internal seams so tests can exercise the dropped-work
    // path without waiting out the production timeouts.
    internal TimeSpan WriterDrainTimeout = TimeSpan.FromSeconds(10);
    internal TimeSpan WriterCancelTimeout = TimeSpan.FromSeconds(2);
    private bool _accepting = true;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    // One queued unit of work for the background writer. Player jobs reference the pending
    // save by SteamID; the writer claims (removes) it from _pendingPlayers before executing,
    // so saves arriving during execution start a fresh pending entry behind it.
    private sealed class WriteJob
    {
        public required long Seq { get; init; }
        public ulong? PlayerSteamId { get; init; }
        public long Generation { get; init; }
        public bool IsRaceStats { get; init; }
        public bool IsRaceStatsReset { get; init; }
        public AdminLogRecord? AdminLogEntry { get; init; }
        public ulong? ForgetPlayerSteamId { get; init; }
        public TaskCompletionSource<PlayerDataRowCounts>? ForgetCompletion { get; init; }
    }

    public sealed record PlayerDataRowCounts(int Players, int Races, int Skills)
    {
        public int Total => Players + Races + Skills;
    }

    /// <summary>
    /// A not-yet-started player save that later saves for the same player merge into.
    /// Internal (not private) so the merge rules can be unit-tested without a database.
    /// </summary>
    internal sealed class PendingPlayerSave
    {
        public required PlayerRecord Player { get; set; }
        public List<RaceRecord> Races { get; } = new();
        public List<SkillRecord> Skills { get; } = new();
        public int RecoveryAttempt { get; set; }
        public long Generation { get; init; }
    }

    /// <summary>
    /// Merges an incremental save into a pending one. Saves only carry dirty races, so the
    /// merge is a union by race key, never a wholesale replace: with
    /// <paramref name="incomingWins"/> the incoming profile and its races (including their
    /// complete skill sets, where an empty set means a skill reset) replace the pending ones,
    /// while races only in the pending save keep their data. Without it (disconnected-recovery
    /// snapshots re-queued behind a newer save) the pending newer data wins and the incoming
    /// save only contributes races the pending save does not touch.
    /// </summary>
    internal static void MergeIntoPending(
        PendingPlayerSave target,
        PlayerRecord player,
        IReadOnlyCollection<RaceRecord> races,
        IReadOnlyCollection<SkillRecord> skills,
        bool incomingWins)
    {
        if (incomingWins)
        {
            target.Player = player;
            var incomingRaceKeys = new HashSet<string>(races.Select(r => r.RaceKey), StringComparer.OrdinalIgnoreCase);
            target.Races.RemoveAll(r => incomingRaceKeys.Contains(r.RaceKey));
            target.Races.AddRange(races);
            // Skill sets of replaced races are replaced wholesale (empty = reset)
            target.Skills.RemoveAll(s => incomingRaceKeys.Contains(s.RaceKey));
            foreach (var skill in skills)
            {
                target.Skills.RemoveAll(s =>
                    string.Equals(s.RaceKey, skill.RaceKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.SkillKey, skill.SkillKey, StringComparison.OrdinalIgnoreCase));
                target.Skills.Add(skill);
            }
        }
        else
        {
            var existingRaceKeys = new HashSet<string>(target.Races.Select(r => r.RaceKey), StringComparer.OrdinalIgnoreCase);
            foreach (var race in races)
            {
                if (existingRaceKeys.Contains(race.RaceKey)) continue;
                target.Races.Add(race);
                target.Skills.AddRange(skills.Where(s =>
                    string.Equals(s.RaceKey, race.RaceKey, StringComparison.OrdinalIgnoreCase)));
            }
        }
    }

    /// <summary>
    /// Fired on a background thread if a queued player save fails after transient retries,
    /// passing the player's SteamID, failed race keys, and a bounded recovery callback to invoke
    /// when the player has already disconnected and no live session remains to mark dirty.
    /// </summary>
    public event Action<ulong, IReadOnlyList<string>, Action>? OnSaveFailed;

    public string DatabasePath => _databasePath;

    private readonly Func<string, int>? _legacySkillCost;

    public SqliteWcsRepository(string databasePath, ILogger logger, Func<string, int>? legacySkillCost = null, int backupKeep = 5)
    {
        _legacySkillCost = legacySkillCost;
        _databasePath = databasePath;
        _logger = logger;
        _backupKeep = Math.Clamp(backupKeep, 1, 100);
        EnsureNativeLibraryResolver(databasePath, logger);

        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default
        };
        _connectionString = builder.ToString();

        // Single background writer serializes all writes off the game thread
        _writerTask = Task.Run(ProcessWritesAsync);
    }

    /// <summary>
    /// Registers a one-time fallback <see cref="NativeLibrary"/> resolver for <c>e_sqlite3</c> so cold-boot
    /// loads resolve <c>libe_sqlite3.so</c> even if <c>WCS2.deps.json</c> lacks a RID-specific asset mapping.
    /// </summary>
    private static void EnsureNativeLibraryResolver(string databasePath, ILogger logger)
    {
        if (Interlocked.Exchange(ref _nativeResolverRegistered, 1) != 0)
            return;

        var searchRoots = new List<string>(2);
        var assemblyDir = Path.GetDirectoryName(typeof(SqliteWcsRepository).Assembly.Location);
        if (!string.IsNullOrEmpty(assemblyDir))
            searchRoots.Add(assemblyDir);

        var dataDir = Path.GetDirectoryName(databasePath);
        var pluginDir = !string.IsNullOrEmpty(dataDir) ? Path.GetDirectoryName(dataDir) : null;
        if (!string.IsNullOrEmpty(pluginDir) && !searchRoots.Contains(pluginDir, StringComparer.Ordinal))
            searchRoots.Add(pluginDir);

        if (searchRoots.Count == 0)
            return;

        try
        {
            NativeLibrary.SetDllImportResolver(
                typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly,
                (libraryName, _, _) =>
                {
                    if (!string.Equals(libraryName, "e_sqlite3", StringComparison.OrdinalIgnoreCase))
                        return IntPtr.Zero;

                    foreach (var root in searchRoots)
                    {
                        string flatCandidate = Path.Combine(root, "libe_sqlite3.so");
                        if (File.Exists(flatCandidate) && NativeLibrary.TryLoad(flatCandidate, out IntPtr handle))
                            return handle;

                        string ridCandidate = Path.Combine(root, "runtimes", "linux-x64", "native", "libe_sqlite3.so");
                        if (File.Exists(ridCandidate) && NativeLibrary.TryLoad(ridCandidate, out handle))
                            return handle;
                    }

                    return IntPtr.Zero;
                });
        }
        catch (InvalidOperationException)
        {
            // Resolver already registered for this assembly (e.g. shared ALC across hot-reloads)
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[WCS2] Failed to register fallback native resolver for e_sqlite3.");
        }
    }

    // --- Initialization & Schema Migrations ---

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        // Set busy_timeout FIRST so any concurrent writer/checkpoint waits instead of failing immediately with SQLITE_BUSY
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    /// <summary>
    /// Startup sequence, ordered so a damaged database can never kill plugin load:
    /// apply a staged restore, <c>quick_check</c> before any schema/migration work,
    /// schema-version/downgrade check, auto-backup before migrating an existing
    /// database, then WAL + schema + migrations. Corruption quarantines the file
    /// and restores the newest valid backup; without one (or on any other init
    /// failure) the repository enters degraded mode instead of throwing.
    /// </summary>
    public async Task InitializeAsync()
    {
        if (IsDegraded)
        {
            _logger.LogError("[WCS2] Skipping database initialization: {Reason}", DegradedReason);
            return;
        }

        try
        {
            await InitializeCoreAsync();
        }
        catch (Exception ex)
        {
            // Read-only directory, disk full, migration failure, ...: never let this
            // escape into plugin Load(). The file is left as-is for manual recovery;
            // a pre-migration backup (if one was taken) is named in the log.
            _logger.LogError(ex, "[WCS2] Database initialization failed for '{Path}'.", _databasePath);
            EnterDegradedMode(
                $"database initialization failed ({ex.Message})." +
                (_lastAutoBackupPath != null ? $" A pre-migration backup exists at '{_lastAutoBackupPath}'." : string.Empty));
        }
    }

    private async Task InitializeCoreAsync()
    {
        string fullPath = Path.GetFullPath(_databasePath);
        string dir = Path.GetDirectoryName(fullPath) ?? ".";
        Directory.CreateDirectory(dir);

        ApplyPendingRestore(fullPath);

        bool exists = File.Exists(fullPath);
        long length = exists ? new FileInfo(fullPath).Length : 0;
        if (exists && length > 0)
        {
            var probe = await ProbeDatabaseAsync(fullPath);
            if (!probe.Healthy && probe.Failure != ProbeFailure.Corrupt)
            {
                EnterDegradedMode(
                    $"the database could not be opened for its startup check ({probe.Detail}). " +
                    "The file was left untouched; check file permissions, disk space, and that " +
                    "no other server instance is using the same database.");
                return;
            }
            if (!probe.Healthy)
            {
                _logger.LogError(
                    "[WCS2] Database '{Path}' failed its startup integrity check: {Detail}",
                    fullPath, probe.Detail);
                if (!TryQuarantineAndRestore(fullPath, probe.Detail))
                {
                    EnterDegradedMode(
                        "the database file is corrupt and no valid backup could be restored. " +
                        "The corrupt file was quarantined next to the database (see log above).");
                    return;
                }
                probe = await ProbeDatabaseAsync(fullPath);
                if (!probe.Healthy)
                {
                    EnterDegradedMode($"the restored database still fails its integrity check: {probe.Detail}");
                    return;
                }
            }

            if (probe.SchemaVersion is int version && version > CurrentSchemaVersion)
            {
                // Downgrade protection: a newer plugin wrote this database. Migrating
                // "backwards" and re-stamping would silently corrupt newer data.
                EnterDegradedMode(
                    $"the database schema_version is {version}, newer than this build supports " +
                    $"({CurrentSchemaVersion}). Refusing to downgrade or modify it; run the newer " +
                    "plugin version or restore a backup taken before the upgrade.");
                return;
            }
            if (probe.SchemaVersionUnparsable)
            {
                EnterDegradedMode(
                    "the database settings.schema_version value is not a number, so compatibility " +
                    "cannot be verified. Refusing to modify the database.");
                return;
            }
            if (probe.HasTables && !probe.HasWcsTables)
            {
                EnterDegradedMode(
                    "the database file contains tables but none of them are WCS2 tables; it looks " +
                    "like a foreign SQLite file. Refusing to migrate it. Check database_file in wcs.json.");
                return;
            }
            if (probe.MissingCoreColumns.Count > 0)
            {
                EnterDegradedMode(
                    "the database is missing core column(s) " +
                    string.Join(", ", probe.MissingCoreColumns) +
                    ", which migrations cannot recreate. Refusing to modify it; restore a backup.");
                return;
            }

            if (probe.HasWcsTables && probe.MigrationNeeded)
            {
                // Snapshot before touching an existing database (H7). If the snapshot
                // cannot be taken, do not migrate unprotected.
                try
                {
                    var backup = await CreateBackupCoreAsync(_backupKeep, TimeSpan.FromSeconds(5), skipFlush: true);
                    _lastAutoBackupPath = backup.Path;
                    _logger.LogInformation(
                        "[WCS2] Pre-migration database backup written to '{Path}' before applying schema migrations.",
                        backup.Path);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[WCS2] Pre-migration database backup failed; refusing to migrate unprotected.");
                    EnterDegradedMode(
                        $"a pre-migration backup could not be created ({ex.Message}), so schema " +
                        "migrations were not applied.");
                    return;
                }
            }
        }
        else if (exists && length == 0 && ListBackupFiles(dir, Path.GetFileName(fullPath)).Count > 0)
        {
            // A zero-byte database next to existing backups is a truncated copy, not a
            // fresh install: quarantine it and restore instead of starting empty.
            _logger.LogError("[WCS2] Database '{Path}' is empty (0 bytes) but backups exist; treating it as damaged.", fullPath);
            if (!TryQuarantineAndRestore(fullPath, "zero-byte database file"))
            {
                EnterDegradedMode("the database file is empty and no valid backup could be restored.");
                return;
            }
        }

        await ApplySchemaAndMigrationsAsync();
    }

    private async Task ApplySchemaAndMigrationsAsync()
    {
        using var conn = OpenConnection();
        await conn.ExecuteAsync("PRAGMA journal_mode=WAL;");
        const string schema = """
            CREATE TABLE IF NOT EXISTS players (
                steamid INTEGER PRIMARY KEY,
                name TEXT NOT NULL DEFAULT '',
                current_race TEXT NOT NULL DEFAULT 'undead_scourge',
                lastconnect INTEGER NOT NULL DEFAULT 0,
                bank_level INTEGER NOT NULL DEFAULT 0,
                rested_xp INTEGER NOT NULL DEFAULT 0,
                menu_type TEXT NOT NULL DEFAULT 'wasd',
                menu_select_key TEXT NOT NULL DEFAULT 'F',
                inspect_ultimate INTEGER NOT NULL DEFAULT 0,
                ultimate_notifications TEXT NOT NULL DEFAULT '',
                ultimate_sounds INTEGER NOT NULL DEFAULT 1,
                skill_sounds INTEGER NOT NULL DEFAULT 1,
                skill_sound_volume INTEGER NULL,
                effect_quality INTEGER NOT NULL DEFAULT 3,
                kill_recap_enabled INTEGER NOT NULL DEFAULT 1,
                kill_recap_seconds INTEGER NOT NULL DEFAULT 7,
                shop_auto_buy INTEGER NOT NULL DEFAULT 0,
                weekly_hud_enabled INTEGER NOT NULL DEFAULT 1,
                hud_preference TEXT,
                effects_hud_enabled INTEGER NOT NULL DEFAULT 1,
                weekly_hud_position INTEGER NOT NULL DEFAULT 0,
                skill_hud_position INTEGER NOT NULL DEFAULT 0,
                item_hud_enabled INTEGER NOT NULL DEFAULT 1,
                spawn_text_enabled INTEGER NOT NULL DEFAULT 1,
                spectator_info_enabled INTEGER NOT NULL DEFAULT 1,
                favorite_races TEXT NOT NULL DEFAULT '',
                quest_date TEXT NOT NULL DEFAULT '',
                weekly_progress TEXT NOT NULL DEFAULT '',
                quest_progress TEXT NOT NULL DEFAULT '',
                total_level INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS races (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                xp INTEGER NOT NULL DEFAULT 0,
                level INTEGER NOT NULL DEFAULT 0,
                unused INTEGER NOT NULL DEFAULT 0,
                prestige INTEGER NOT NULL DEFAULT 0,
                prestige_granted INTEGER NOT NULL DEFAULT 0,
                prestige_levels INTEGER NOT NULL DEFAULT 0,
                mastery_kills INTEGER NOT NULL DEFAULT 0,
                mastery_tier INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key)
            );

            CREATE TABLE IF NOT EXISTS skills (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                skill_key TEXT NOT NULL,
                level INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (steamid, race_key, skill_key)
            );

            CREATE TABLE IF NOT EXISTS settings (
                setting TEXT PRIMARY KEY NOT NULL,
                value TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS race_stats (
                race_key TEXT PRIMARY KEY,
                picks INTEGER NOT NULL DEFAULT 0,
                kills INTEGER NOT NULL DEFAULT 0,
                deaths INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS admin_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc INTEGER NOT NULL,
                admin_steamid INTEGER NOT NULL DEFAULT 0,
                admin_name TEXT NOT NULL DEFAULT '',
                action TEXT NOT NULL,
                target_steamid INTEGER NOT NULL DEFAULT 0,
                details TEXT NOT NULL DEFAULT ''
            );

            CREATE INDEX IF NOT EXISTS idx_races_steamid ON races(steamid);
            CREATE INDEX IF NOT EXISTS idx_skills_steamid_race ON skills(steamid, race_key);
            CREATE INDEX IF NOT EXISTS idx_admin_log_ts ON admin_log(timestamp_utc DESC, id DESC);
            """;

        await conn.ExecuteAsync(schema);

        // Idempotent schema migrations for existing databases
        var existingCols = (await conn.QueryAsync<string>("SELECT name FROM pragma_table_info('players');"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existingCols.Contains("ultimate_notifications"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN ultimate_notifications TEXT NOT NULL DEFAULT '';");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added ultimate_notifications column.");
        }
        if (!existingCols.Contains("skill_sounds"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN skill_sounds INTEGER NOT NULL DEFAULT 1;");
        if (!existingCols.Contains("effect_quality"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN effect_quality INTEGER NOT NULL DEFAULT 3;");
        if (!existingCols.Contains("skill_sound_volume"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN skill_sound_volume INTEGER NULL;");
        if (!existingCols.Contains("ultimate_sounds"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN ultimate_sounds INTEGER NOT NULL DEFAULT 1;");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added ultimate_sounds column.");
        }
        if (!existingCols.Contains("menu_select_key"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN menu_select_key TEXT NOT NULL DEFAULT 'F';");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added menu_select_key column.");
        }
        if (!existingCols.Contains("kill_recap_seconds"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN kill_recap_seconds INTEGER NOT NULL DEFAULT 7;");
        if (!existingCols.Contains("kill_recap_enabled"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN kill_recap_enabled INTEGER NOT NULL DEFAULT 1;");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added kill_recap_enabled column.");
        }
        if (!existingCols.Contains("shop_auto_buy"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN shop_auto_buy INTEGER NOT NULL DEFAULT 0;");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added shop_auto_buy column.");
        }
        if (!existingCols.Contains("weekly_hud_enabled"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN weekly_hud_enabled INTEGER NOT NULL DEFAULT 1;");
        if (!existingCols.Contains("hud_preference"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN hud_preference TEXT;");
        if (!existingCols.Contains("effects_hud_enabled"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN effects_hud_enabled INTEGER NOT NULL DEFAULT 1;");
        if (!existingCols.Contains("weekly_hud_position"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN weekly_hud_position INTEGER NOT NULL DEFAULT 0;");
        if (!existingCols.Contains("skill_hud_position"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN skill_hud_position INTEGER NOT NULL DEFAULT 0;");
        if (!existingCols.Contains("item_hud_enabled"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN item_hud_enabled INTEGER NOT NULL DEFAULT 1;");

        if (!existingCols.Contains("spawn_text_enabled"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN spawn_text_enabled INTEGER NOT NULL DEFAULT 1;");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added spawn_text_enabled column.");
        }
        if (!existingCols.Contains("spectator_info_enabled"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN spectator_info_enabled INTEGER NOT NULL DEFAULT 1;");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added spectator_info_enabled column.");
        }
        if (!existingCols.Contains("favorite_races"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN favorite_races TEXT NOT NULL DEFAULT '';");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added favorite_races column.");
        }
        if (!existingCols.Contains("quest_date"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN quest_date TEXT NOT NULL DEFAULT '';");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added quest_date column.");
        }
        if (!existingCols.Contains("weekly_progress"))
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN weekly_progress TEXT NOT NULL DEFAULT '';");
        if (!existingCols.Contains("quest_progress"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN quest_progress TEXT NOT NULL DEFAULT '';");
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added quest_progress column.");
        }

        var existingRaceCols = (await conn.QueryAsync<string>("SELECT name FROM pragma_table_info('races');"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existingRaceCols.Contains("prestige"))
        {
            await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN prestige INTEGER NOT NULL DEFAULT 0;");
            _logger.LogInformation("[WCS2] Migrated SQLite races table: added prestige column.");
        }
        if (!existingRaceCols.Contains("prestige_granted"))
            await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN prestige_granted INTEGER NOT NULL DEFAULT 0;");
        if (!existingRaceCols.Contains("mastery_kills"))
        {
            await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN mastery_kills INTEGER NOT NULL DEFAULT 0;");
            _logger.LogInformation("[WCS2] Migrated SQLite races table: added mastery_kills column.");
        }
        if (!existingRaceCols.Contains("mastery_tier"))
        {
            await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN mastery_tier INTEGER NOT NULL DEFAULT 0;");
            _logger.LogInformation("[WCS2] Migrated SQLite races table: added mastery_tier column.");
        }

        bool migrateLevels = !existingRaceCols.Contains("prestige_levels");
        bool addTotal = !existingCols.Contains("total_level");
        if (migrateLevels || addTotal)
        {
            using var tx = conn.BeginTransaction();
            if (addTotal)
                await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN total_level INTEGER NOT NULL DEFAULT 0;", transaction: tx);
            if (migrateLevels)
            {
                await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN prestige_levels INTEGER NOT NULL DEFAULT 0;", transaction: tx);
                // Old records lack reset history. Estimate once from the skill cost, never the level cap.
                var keys = await conn.QueryAsync<string>("SELECT DISTINCT race_key FROM races WHERE prestige > 0", transaction: tx);
                foreach (string key in keys)
                {
                    int cost = _legacySkillCost?.Invoke(key) ?? 32;
                    // Overflow-safe: MIN() alone does not protect the multiplication
                    // itself, which throws on extreme/manipulated prestige values and
                    // would fail every startup. Compare before multiplying instead.
                    await conn.ExecuteAsync("""
                        UPDATE races SET prestige_levels =
                            CASE WHEN prestige > 2147483647 / @cost THEN 2147483647
                                 ELSE prestige * @cost END
                        WHERE race_key = @key AND prestige > 0
                        """,
                        new { key, cost = cost > 0 ? cost : 32 }, tx);
                }
            }
            // Overflow-safe total: clamp each row, sum as REAL (integer SUM throws on
            // overflow), then clamp the cast back into int range.
            await conn.ExecuteAsync("""
                UPDATE players SET total_level = CAST(MIN(2147483647.0, MAX(0.0, COALESCE(
                    (SELECT SUM(MIN(2147483647.0,
                                    MAX(0.0, CAST(r.level AS REAL)) + MAX(0.0, CAST(r.prestige_levels AS REAL))))
                     FROM races r WHERE r.steamid = players.steamid), 0.0))) AS INTEGER)
                WHERE total_level = 0 OR EXISTS (SELECT 1 FROM races r WHERE r.steamid = players.steamid AND r.prestige > 0)
                """, transaction: tx);
            tx.Commit();
        }

        // Stamp the schema version only after schema + migrations succeeded. The
        // startup probe already refused databases stamped newer than this build,
        // so this can never stamp a newer database down.
        await conn.ExecuteAsync(
            "INSERT INTO settings (setting, value) VALUES ('schema_version', @version) ON CONFLICT(setting) DO UPDATE SET value = @version;",
            new { version = CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture) });

        // A failed integrity check must not hard-block startup: reads may still be
        // partially possible, and the admin needs the log line plus a restore hint.
        try
        {
            string checkResult = await CheckIntegrityAsync(conn);
            if (string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("[WCS2] SQLite database initialized cleanly (quick_check: ok).");
            }
            else
            {
                _logger.LogError(
                    "[WCS2] SQLite quick_check reported: {Result}. The database file may be damaged; " +
                    "consider restoring the newest wcs_db_backup snapshot before players lose progress.",
                    checkResult);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[WCS2] SQLite quick_check failed to run; the database file may be damaged. " +
                "Consider restoring the newest wcs_db_backup snapshot before players lose progress.");
        }
    }

    /// <summary>
    /// Runs <c>PRAGMA quick_check</c> against the database and returns its result:
    /// <c>"ok"</c> for a healthy database, otherwise every reported problem joined
    /// with <c>"; "</c> (quick_check can return more than one row). Throws if the
    /// file cannot be read as SQLite at all; callers decide how to react.
    /// </summary>
    public async Task<string> CheckIntegrityAsync()
    {
        using var conn = OpenConnection();
        return await CheckIntegrityAsync(conn);
    }

    private static async Task<string> CheckIntegrityAsync(SqliteConnection conn)
    {
        var rows = (await conn.QueryAsync<string>("PRAGMA quick_check;"))
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .ToList();
        return rows.Count == 0 ? "<no result>" : string.Join("; ", rows);
    }

    // --- Startup probe, quarantine, restore (H4/H7/M9) ---

    private enum ProbeFailure { None, Corrupt, Transient, Access }

    private sealed record DatabaseProbe(
        bool Healthy,
        string Detail,
        ProbeFailure Failure,
        int? SchemaVersion,
        bool SchemaVersionUnparsable,
        bool HasTables,
        bool HasWcsTables,
        bool MigrationNeeded,
        List<string> MissingCoreColumns);

    // Columns migrations cannot recreate; a table missing one is incompatible.
    private static readonly (string Table, string[] CoreColumns)[] CoreSchema =
    {
        ("players", new[] { "steamid", "name", "current_race", "lastconnect", "bank_level", "rested_xp", "menu_type" }),
        ("races", new[] { "steamid", "race_key", "xp", "level", "unused" }),
        ("skills", new[] { "steamid", "race_key", "skill_key", "level" }),
    };

    // Columns added by idempotent migrations; missing ones mean "migration needed"
    // (and therefore a pre-migration backup first).
    private static readonly (string Table, string[] Columns)[] MigratedColumns =
    {
        ("players", new[]
        {
            "ultimate_notifications", "skill_sounds", "effect_quality", "skill_sound_volume",
            "ultimate_sounds", "menu_select_key", "kill_recap_seconds", "kill_recap_enabled",
            "shop_auto_buy", "weekly_hud_enabled", "hud_preference", "effects_hud_enabled",
            "weekly_hud_position", "skill_hud_position", "item_hud_enabled", "spawn_text_enabled",
            "spectator_info_enabled", "favorite_races", "quest_date", "weekly_progress",
            "quest_progress", "total_level",
        }),
        ("races", new[] { "prestige", "prestige_granted", "mastery_kills", "mastery_tier", "prestige_levels" }),
    };

    /// <summary>
    /// Read-only-in-effect inspection of an existing database file before any schema
    /// or migration work: integrity, schema version, table/column compatibility.
    /// Opens the file read/write (so WAL recovery works) but issues no writes.
    /// </summary>
    private static async Task<DatabaseProbe> ProbeDatabaseAsync(string path)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            };
            using var conn = new SqliteConnection(builder.ToString());
            await conn.OpenAsync();
            await conn.ExecuteAsync("PRAGMA busy_timeout=5000;");

            string check = await CheckIntegrityAsync(conn);
            bool healthy = string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase);

            var tables = (await conn.QueryAsync<string>(
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';"))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool hasWcs = tables.Contains("players") || tables.Contains("races") || tables.Contains("skills");

            int? schemaVersion = null;
            bool unparsable = false;
            if (tables.Contains("settings"))
            {
                string? raw = await conn.QuerySingleOrDefaultAsync<string>(
                    "SELECT value FROM settings WHERE setting = 'schema_version';");
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                        schemaVersion = parsed;
                    else
                        unparsable = true;
                }
            }

            var missingCore = new List<string>();
            bool migrationNeeded = schemaVersion == null || schemaVersion < CurrentSchemaVersion;
            foreach (var (table, coreColumns) in CoreSchema)
            {
                if (!tables.Contains(table)) continue;
                var cols = (await conn.QueryAsync<string>($"SELECT name FROM pragma_table_info('{table}');"))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string col in coreColumns)
                    if (!cols.Contains(col))
                        missingCore.Add($"{table}.{col}");
            }
            foreach (var (table, columns) in MigratedColumns)
            {
                if (!tables.Contains(table)) continue;
                var cols = (await conn.QueryAsync<string>($"SELECT name FROM pragma_table_info('{table}');"))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (columns.Any(c => !cols.Contains(c)))
                    migrationNeeded = true;
            }

            return new DatabaseProbe(healthy, check,
                healthy ? ProbeFailure.None : ProbeFailure.Corrupt,
                schemaVersion, unparsable,
                tables.Count > 0, hasWcs, migrationNeeded, missingCore);
        }
        catch (Exception ex)
        {
            // Classify before anyone touches the file: only genuine corruption
            // (SQLITE_CORRUPT/NOTADB) may quarantine it. A transient lock or a
            // permission/IO problem must degrade with the file left exactly as-is,
            // or a healthy database could be quarantined under a running server.
            var failure = ex switch
            {
                SqliteException { SqliteErrorCode: 5 or 6 } => ProbeFailure.Transient, // BUSY / LOCKED
                SqliteException { SqliteErrorCode: 11 or 26 } => ProbeFailure.Corrupt, // CORRUPT / NOTADB
                SqliteException => ProbeFailure.Access, // READONLY / IOERR / CANTOPEN / ...
                UnauthorizedAccessException or IOException => ProbeFailure.Access,
                _ => ProbeFailure.Corrupt,
            };
            return new DatabaseProbe(false, ex.Message, failure, null, false, false, false, false, new List<string>());
        }
    }

    private static string UniqueSiblingPath(string path)
    {
        if (!File.Exists(path)) return path;
        for (int suffix = 2; ; suffix++)
        {
            string candidate = $"{path}-{suffix}";
            if (!File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Moves the database and its -wal/-shm sidecars aside under
    /// <paramref name="quarantineBase"/> (sidecars keep their suffixes so the set
    /// stays recognizable). Returns the quarantine path of the main file.
    /// </summary>
    private string QuarantineDatabaseFiles(string fullPath, string quarantineBase)
    {
        // Pooled connections would keep the old file open across the move.
        SqliteConnection.ClearAllPools();
        string target = UniqueSiblingPath(quarantineBase);
        if (File.Exists(fullPath))
            File.Move(fullPath, target);
        foreach (string sidecar in new[] { "-wal", "-shm" })
        {
            string sidecarPath = fullPath + sidecar;
            if (File.Exists(sidecarPath))
                File.Move(sidecarPath, UniqueSiblingPath(target + sidecar));
        }
        return target;
    }

    private static void DeleteSidecars(string fullPath)
    {
        foreach (string sidecar in new[] { "-wal", "-shm" })
        {
            try { if (File.Exists(fullPath + sidecar)) File.Delete(fullPath + sidecar); }
            catch { /* best-effort: a leftover sidecar next to a restored file is logged by caller paths */ }
        }
    }

    /// <summary>
    /// Quarantines a corrupt database and restores the newest backup that passes
    /// <c>quick_check</c>. Returns false when no usable backup exists (the corrupt
    /// file stays quarantined either way; nothing is silently overwritten).
    /// </summary>
    private bool TryQuarantineAndRestore(string fullPath, string reason)
    {
        string stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string quarantined;
        try
        {
            quarantined = QuarantineDatabaseFiles(fullPath, $"{fullPath}.corrupt-{stamp}Z");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Could not quarantine corrupt database '{Path}'.", fullPath);
            return false;
        }
        _logger.LogError(
            "[WCS2] Quarantined corrupt database to '{Quarantined}' (reason: {Reason}).",
            quarantined, reason);

        string dir = Path.GetDirectoryName(fullPath) ?? ".";
        var backups = ListBackupFiles(dir, Path.GetFileName(fullPath));
        for (int i = backups.Count - 1; i >= 0; i--)
        {
            string candidate = backups[i];
            var probe = ProbeDatabaseAsync(candidate).GetAwaiter().GetResult();
            if (!probe.Healthy || (probe.SchemaVersion is int v && v > CurrentSchemaVersion))
            {
                _logger.LogWarning(
                    "[WCS2] Backup '{Candidate}' is not usable for restore ({Detail}); trying older snapshots.",
                    candidate, probe.Healthy ? $"schema_version {probe.SchemaVersion} is newer than supported" : probe.Detail);
                continue;
            }
            try
            {
                SqliteConnection.ClearAllPools();
                DeleteSidecars(fullPath);
                File.Copy(candidate, fullPath, overwrite: false);
                _logger.LogError(
                    "[WCS2] Restored database from backup '{Candidate}'. Progress saved after that " +
                    "snapshot is lost; the corrupt file remains quarantined at '{Quarantined}'.",
                    candidate, quarantined);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[WCS2] Failed restoring database from backup '{Candidate}'.", candidate);
                return false;
            }
        }

        _logger.LogError("[WCS2] No usable database backup found in '{Dir}' to restore from.", dir);
        return false;
    }

    /// <summary>Path of a staged restore waiting for the next plugin load.</summary>
    internal string PendingRestorePath => Path.GetFullPath(_databasePath) + ".restore-pending";

    /// <summary>
    /// Applies a restore staged by <see cref="RestoreBackupAsync"/>: validates the
    /// staged file, quarantines the current database (with sidecars) as
    /// <c>.pre-restore-*</c>, then moves the staged file into place. Runs before any
    /// connection to the live database exists, so no writer can race the swap.
    /// </summary>
    private void ApplyPendingRestore(string fullPath)
    {
        string pending = fullPath + ".restore-pending";
        if (!File.Exists(pending))
            return;

        var probe = ProbeDatabaseAsync(pending).GetAwaiter().GetResult();
        if (!probe.Healthy && probe.Failure != ProbeFailure.Corrupt)
        {
            // Locked/unreadable right now: keep the staged restore for the next
            // load and degrade instead of discarding it.
            throw new InvalidOperationException(
                $"staged database restore could not be checked ({probe.Detail}); it was kept for the next load.");
        }
        if (!probe.Healthy || (probe.SchemaVersion is int v && v > CurrentSchemaVersion))
        {
            string stamp = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string rejected = UniqueSiblingPath($"{pending}.corrupt-{stamp}Z");
            try { File.Move(pending, rejected); } catch { /* best-effort */ }
            _logger.LogError(
                "[WCS2] Staged database restore '{Pending}' is not usable ({Detail}); moved it to " +
                "'{Rejected}' and kept the current database.",
                pending, probe.Healthy ? $"schema_version {probe.SchemaVersion} is newer than supported" : probe.Detail, rejected);
            return;
        }

        string stamp2 = DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string? quarantined = null;
        if (File.Exists(fullPath))
            quarantined = QuarantineDatabaseFiles(fullPath, $"{fullPath}.pre-restore-{stamp2}Z");
        SqliteConnection.ClearAllPools();
        DeleteSidecars(fullPath);
        File.Move(pending, fullPath);
        _logger.LogWarning(
            "[WCS2] Applied staged database restore. Previous database quarantined at '{Quarantined}'.",
            quarantined ?? "<none>");
    }

    /// <summary>
    /// Stages a backup restore for the next plugin load (conservative: the live
    /// file is never swapped under the running writer). With no
    /// <paramref name="backupFileName"/> the newest snapshot is used; an explicit
    /// name must be a plain backup file name in the database directory. The
    /// candidate must pass <c>quick_check</c> and schema-version checks, queued
    /// writes must flush first, and a safety backup of the current database is
    /// taken before staging (skipped in degraded mode, where the current file is
    /// quarantined at apply time instead).
    /// </summary>
    public async Task<DbRestoreResult> RestoreBackupAsync(string? backupFileName = null)
    {
        string fullPath = Path.GetFullPath(_databasePath);
        string dir = Path.GetDirectoryName(fullPath) ?? ".";
        string dbFileName = Path.GetFileName(fullPath);
        var backups = ListBackupFiles(dir, dbFileName);

        string candidate;
        if (string.IsNullOrWhiteSpace(backupFileName))
        {
            if (backups.Count == 0)
                throw new InvalidOperationException($"No database backup found in '{dir}' to restore.");
            candidate = backups[^1];
        }
        else
        {
            string name = backupFileName.Trim();
            if (name != Path.GetFileName(name) || !BackupFilePattern(dbFileName).IsMatch(name))
                throw new InvalidOperationException(
                    $"'{backupFileName}' is not a valid backup file name for '{dbFileName}' " +
                    "(expected a plain file name like the wcs_db_backup snapshots in the database directory).");
            candidate = Path.Combine(dir, name);
            if (!File.Exists(candidate))
                throw new InvalidOperationException($"Backup '{name}' does not exist in '{dir}'.");
        }

        var probe = await ProbeDatabaseAsync(candidate);
        if (!probe.Healthy)
            throw new InvalidOperationException(
                $"Backup '{Path.GetFileName(candidate)}' failed its integrity check ({probe.Detail}); restore refused.");
        if (probe.SchemaVersion is int version && version > CurrentSchemaVersion)
            throw new InvalidOperationException(
                $"Backup '{Path.GetFileName(candidate)}' has schema_version {version}, newer than this " +
                $"build supports ({CurrentSchemaVersion}); restore refused.");

        if (!IsDegraded)
        {
            if (!await FlushAsync())
                throw new InvalidOperationException(
                    "Queued database writes could not be flushed; restore refused so no save is lost silently. Retry when write load settles.");
            // Safety snapshot of the current state before staging the restore.
            await CreateBackupAsync(_backupKeep);
        }

        string pending = PendingRestorePath;
        string tmp = pending + ".tmp";
        File.Copy(candidate, tmp, overwrite: true);
        File.Move(tmp, pending, overwrite: true);
        _logger.LogWarning(
            "[WCS2] Database restore staged from '{Candidate}'; it takes effect on the next plugin " +
            "load/server restart. The current database will be quarantined as .pre-restore-* at that point.",
            candidate);
        return new DbRestoreResult(candidate, pending);
    }

    // --- Player Reads & Incremental Saves ---

    public async Task<LoadedPlayerData> LoadPlayerAsync(ulong steamId)
    {
        if (IsDisposed)
            throw new ObjectDisposedException(nameof(SqliteWcsRepository));
        if (IsDegraded)
            throw new InvalidOperationException($"Database degraded mode: {DegradedReason}");

        // Drain any queued background writes first so fast reconnects (e.g. `retry`)
        // never read stale pre-disconnect data. If the flush cannot be confirmed
        // (timeout, or a queued write failed), refuse the stale read: the caller
        // retries the load instead of hydrating a session on outdated progress
        // that a later save would then roll back (M7).
        if (!await FlushAsync())
            throw new InvalidOperationException(
                "Queued database writes could not be flushed before loading the player; " +
                "refusing to read potentially stale progress. The load will be retried.");

        if (IsDisposed)
            throw new ObjectDisposedException(nameof(SqliteWcsRepository));

        // Read profile, races, and skills under one transaction for a point-in-time snapshot
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        long sid = unchecked((long)steamId);

        var player = await conn.QuerySingleOrDefaultAsync<PlayerRecord>(
            """
            SELECT steamid AS SteamId, name AS Name, current_race AS CurrentRace,
                   lastconnect AS LastConnect, bank_level AS BankLevel,
                   rested_xp AS RestedXp, menu_type AS MenuType,
                   menu_select_key AS MenuSelectKey,
                   inspect_ultimate AS InspectUltimate,
                   ultimate_notifications AS UltimateNotifications,
                   ultimate_sounds AS UltimateSounds,
                   skill_sounds AS SkillSounds,
                   skill_sound_volume AS SkillSoundVolume,
                   effect_quality AS EffectQuality,
                   kill_recap_enabled AS KillRecapEnabled,
                   kill_recap_seconds AS KillRecapSeconds,
                   shop_auto_buy AS ShopAutoBuyEnabled,
                   weekly_hud_enabled AS WeeklyHudEnabled,
                   hud_preference AS HudPreference, effects_hud_enabled AS EffectsHudEnabled,
                   weekly_hud_position AS WeeklyHudPosition,
                   skill_hud_position AS SkillHudPosition,
                   item_hud_enabled AS ItemHudEnabled,
                   spawn_text_enabled AS SpawnTextEnabled,
                   spectator_info_enabled AS SpectatorInfoEnabled,
                   favorite_races AS FavoriteRaces,
                   quest_date AS QuestDate,
                   weekly_progress AS WeeklyProgress,
                   quest_progress AS QuestProgress,
                   total_level AS TotalLevel
            FROM players WHERE steamid = @sid
            """,
            new { sid },
            tx);

        var races = (await conn.QueryAsync<RaceRecord>(
            """
            SELECT steamid AS SteamId, race_key AS RaceKey, xp AS Xp, level AS Level, unused AS Unused, prestige AS Prestige, prestige_granted AS PrestigeGranted, prestige_levels AS PrestigeLevels, mastery_kills AS MasteryKills, mastery_tier AS MasteryTier
            FROM races WHERE steamid = @sid
            """,
            new { sid },
            tx)).ToList();

        var skills = (await conn.QueryAsync<SkillRecord>(
            """
            SELECT steamid AS SteamId, race_key AS RaceKey, skill_key AS SkillKey, level AS Level
            FROM skills WHERE steamid = @sid
            """,
            new { sid },
            tx)).ToList();

        tx.Commit();

        // Generic reconciliation of persisted values (M11): a corrupt or manipulated
        // row must not hydrate negative/exploded progression. Race-config-specific
        // caps are applied again in ProgressionService.RestoreProfile.
        if (player != null)
        {
            player.BankLevel = Math.Clamp(player.BankLevel, 0, MaxSaneProgressionValue);
            player.RestedXp = Math.Clamp(player.RestedXp, 0, MaxSaneProgressionValue);
            player.TotalLevel = Math.Clamp(player.TotalLevel, 0, MaxSaneProgressionValue);
            player.SkillSoundVolume = player.SkillSoundVolume is int volume
                ? Math.Clamp(volume, 0, 100)
                : null;
            player.EffectQuality = Math.Clamp(player.EffectQuality, 0, 3);
            player.KillRecapSeconds = player.KillRecapSeconds is 3 or 5 or 7 or 10 or 15
                ? player.KillRecapSeconds
                : 7;
        }
        foreach (var race in races)
        {
            race.Xp = Math.Clamp(race.Xp, 0, MaxSaneProgressionValue);
            race.Level = Math.Clamp(race.Level, 0, MaxSaneProgressionValue);
            race.Unused = Math.Clamp(race.Unused, 0, MaxSaneProgressionValue);
            race.Prestige = Math.Clamp(race.Prestige, 0, MaxSaneProgressionValue);
            race.PrestigeGranted = Math.Clamp(race.PrestigeGranted, 0, MaxSaneProgressionValue);
            race.PrestigeLevels = Math.Clamp(race.PrestigeLevels, 0, MaxSaneProgressionValue);
            race.MasteryKills = Math.Max(0, race.MasteryKills);
            race.MasteryTier = Math.Max(0, race.MasteryTier);
        }
        foreach (var skill in skills)
            skill.Level = Math.Clamp(skill.Level, 0, MaxSaneProgressionValue);

        return new LoadedPlayerData
        {
            Player = player,
            Races = races,
            Skills = skills
        };
    }

    public bool EnqueueSavePlayer(
        PlayerRecord player,
        IReadOnlyCollection<RaceRecord> races,
        IReadOnlyCollection<SkillRecord> skills)
    {
        if (IsDisposed || IsDegraded) return false;

        long generation;
        lock (_queueGate)
            generation = CurrentForgetGenerationLocked(player.SteamId);

        // Snapshot copies so caller mutations never race with async DB write
        var pCopy = new PlayerRecord
        {
            SteamId = player.SteamId,
            Name = player.Name,
            CurrentRace = player.CurrentRace,
            LastConnect = player.LastConnect,
            // Save-side reconciliation (M11): never persist negative/exploded values,
            // even if a runtime bug or manipulated session produced them.
            BankLevel = Math.Clamp(player.BankLevel, 0, MaxSaneProgressionValue),
            RestedXp = Math.Clamp(player.RestedXp, 0, MaxSaneProgressionValue),
            TotalLevel = Math.Clamp(player.TotalLevel, 0, MaxSaneProgressionValue),
            MenuType = player.MenuType,
            MenuSelectKey = player.MenuSelectKey,
            InspectUltimate = player.InspectUltimate,
            UltimateNotifications = player.UltimateNotifications,
            UltimateSounds = player.UltimateSounds,
            SkillSounds = player.SkillSounds,
            SkillSoundVolume = player.SkillSoundVolume,
            EffectQuality = player.EffectQuality,
            KillRecapEnabled = player.KillRecapEnabled,
            KillRecapSeconds = player.KillRecapSeconds,
            ShopAutoBuyEnabled = player.ShopAutoBuyEnabled,
            WeeklyHudEnabled = player.WeeklyHudEnabled,
            HudPreference = player.HudPreference, EffectsHudEnabled = player.EffectsHudEnabled,
            WeeklyHudPosition = player.WeeklyHudPosition,
            SkillHudPosition = player.SkillHudPosition,
            ItemHudEnabled = player.ItemHudEnabled,
            SpawnTextEnabled = player.SpawnTextEnabled,
            SpectatorInfoEnabled = player.SpectatorInfoEnabled,
            FavoriteRaces = player.FavoriteRaces ?? string.Empty,
            QuestDate = player.QuestDate ?? string.Empty,
            WeeklyProgress = player.WeeklyProgress ?? string.Empty,
            QuestProgress = player.QuestProgress ?? string.Empty
        };
        var rCopy = races.Select(r => new RaceRecord
        {
            SteamId = r.SteamId,
            RaceKey = r.RaceKey,
            Xp = Math.Clamp(r.Xp, 0, MaxSaneProgressionValue),
            Level = Math.Clamp(r.Level, 0, MaxSaneProgressionValue),
            Unused = Math.Clamp(r.Unused, 0, MaxSaneProgressionValue),
            Prestige = Math.Clamp(r.Prestige, 0, MaxSaneProgressionValue),
            PrestigeGranted = Math.Clamp(r.PrestigeGranted, 0, MaxSaneProgressionValue),
            PrestigeLevels = Math.Clamp(r.PrestigeLevels, 0, MaxSaneProgressionValue),
            MasteryKills = Math.Max(0, r.MasteryKills),
            MasteryTier = Math.Max(0, r.MasteryTier)
        }).ToList();
        var sCopy = skills.Select(s => new SkillRecord
        {
            SteamId = s.SteamId,
            RaceKey = s.RaceKey,
            SkillKey = s.SkillKey,
            Level = Math.Clamp(s.Level, 0, MaxSaneProgressionValue)
        }).ToList();

        return EnqueueSaveJob(pCopy, rCopy, sCopy, generation, recoveryAttempt: 0);
    }

    // Caller must hold _queueGate. Players without a tombstone report the pruning
    // floor, so a stale pre-delete snapshot (older generation) still mismatches
    // after its tombstone was pruned, while fresh saves stamp the floor value.
    private long CurrentForgetGenerationLocked(ulong steamId)
        => _forgetGeneration.TryGetValue(steamId, out long generation) ? generation : _forgetGenerationFloor;

    // Caller must hold _queueGate. Bounds tombstone growth: entries whose forget
    // job already completed can be dropped once the floor covers them, because
    // any snapshot stamped before the forget carries a smaller generation.
    private void PruneForgetGenerationsLocked()
    {
        if (_forgetGeneration.Count <= 4096)
            return;
        var prunable = _forgetGeneration
            .Where(kv => kv.Value <= _completedSeq)
            .Select(kv => kv.Key)
            .ToList();
        foreach (ulong id in prunable)
        {
            _forgetGenerationFloor = Math.Max(_forgetGenerationFloor, _forgetGeneration[id]);
            _forgetGeneration.Remove(id);
        }
    }

    private bool EnqueueSaveJob(
        PlayerRecord pCopy,
        List<RaceRecord> rCopy,
        List<SkillRecord> sCopy,
        long generation,
        int recoveryAttempt,
        bool mergeUnderExisting = false)
    {
        lock (_queueGate)
        {
            if (!_accepting || IsDisposed) return false;

            if (generation != CurrentForgetGenerationLocked(pCopy.SteamId))
            {
                _logger.LogWarning("[WCS2] Discarded stale save after player deletion.");
                return false;
            }

            if (_pendingPlayers.TryGetValue(pCopy.SteamId, out var pending))
            {
                // Coalesce into the not-yet-started save instead of queueing a second,
                // soon-stale snapshot behind it. Always accepted, even at capacity.
                MergeIntoPending(pending, pCopy, rCopy, sCopy, incomingWins: !mergeUnderExisting);
                if (!mergeUnderExisting)
                    pending.RecoveryAttempt = recoveryAttempt;
                return true;
            }

            if (_pendingPlayers.Count >= MaxPendingPlayers)
            {
                _logger.LogError(
                    "[WCS2] SQLite write queue full ({Max} pending players); rejecting save for SteamID {SteamId}.",
                    MaxPendingPlayers, pCopy.SteamId);
                return false;
            }

            var entry = new PendingPlayerSave { Player = pCopy, Generation = generation, RecoveryAttempt = recoveryAttempt };
            entry.Races.AddRange(rCopy);
            entry.Skills.AddRange(sCopy);
            _pendingPlayers[pCopy.SteamId] = entry;
            _writeQueue.Enqueue(new WriteJob { Seq = ++_nextSeq, PlayerSteamId = pCopy.SteamId, Generation = generation });
        }
        _writeSignal.Release();
        return true;
    }

    private async Task<bool> ExecutePlayerSaveAsync(PendingPlayerSave save)
    {
        var pCopy = save.Player;
        var rCopy = save.Races;
        var sCopy = save.Skills;
        int recoveryAttempt = save.RecoveryAttempt;
        try
        {
            await SavePlayerWithRetryAsync(pCopy, rCopy, sCopy);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "[WCS2] SQLite save failed for SteamID {SteamId} after retries (recoveryAttempt={Attempt}).",
                pCopy.SteamId, recoveryAttempt);

            var failedRaces = rCopy.Count > 0
                ? rCopy.Select(r => r.RaceKey).ToList()
                : (IReadOnlyList<string>)Array.Empty<string>();

            int recoveryScheduled = 0;
            void ScheduleDisconnectedRecovery()
            {
                if (Interlocked.Exchange(ref recoveryScheduled, 1) != 0 || IsDisposed)
                    return;

                if (recoveryAttempt >= MaxDisconnectedRecoveryAttempts)
                {
                    _logger.LogError(
                        "[WCS2] Exhausted {Max} disconnected recovery attempt(s) for SteamID {SteamId}; dropping snapshot.",
                        MaxDisconnectedRecoveryAttempts, pCopy.SteamId);
                    return;
                }

                int nextAttempt = recoveryAttempt + 1;
                Interlocked.Increment(ref _pendingRecoveries);
                void Retry()
                {
                    bool queued = EnqueueSaveJob(pCopy, rCopy, sCopy, save.Generation, nextAttempt, mergeUnderExisting: true);
                    lock (_queueGate)
                    {
                        Interlocked.Decrement(ref _pendingRecoveries);
                        if (!queued)
                            _failedWriteCount++;
                        ReleaseFlushWaitersLocked();
                    }
                }
                if (ScheduleRecoveryForTest is { } schedule)
                {
                    schedule(Retry);
                    return;
                }
                int delayMs = nextAttempt * 1500;
                _logger.LogWarning(
                    "[WCS2] Player {SteamId} already disconnected; scheduling delayed save recovery {Attempt}/{Max} in {Delay}ms.",
                    pCopy.SteamId, nextAttempt, MaxDisconnectedRecoveryAttempts, delayMs);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(delayMs, _cts.Token);
                        if (!IsDisposed)
                        {
                            // Merge under any newer pending save so the stale recovery
                            // snapshot cannot overwrite fresher data for the same races.
                            Retry();
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Shutting down
                    }
                    catch (ObjectDisposedException)
                    {
                        // Shutting down
                    }
                });
            }

            var handler = OnSaveFailed;
            if (handler != null)
            {
                try
                {
                    handler.Invoke(pCopy.SteamId, failedRaces, ScheduleDisconnectedRecovery);
                }
                catch
                {
                    ScheduleDisconnectedRecovery();
                }
            }
            else
            {
                ScheduleDisconnectedRecovery();
            }
            // Not persisted (a recovery snapshot may still land later): flush
            // waiters covering this job must not report success (M7).
            return false;
        }
    }

    private async Task SavePlayerWithRetryAsync(PlayerRecord player, List<RaceRecord> races, List<SkillRecord> skills)
    {
        const int maxAttempts = 4;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await SavePlayerInternalAsync(player, races, skills);
                return;
            }
            catch (SqliteException ex) when (attempt < maxAttempts && (ex.SqliteErrorCode == 5 || ex.SqliteErrorCode == 6))
            {
                // Transient SQLITE_BUSY (5) or SQLITE_LOCKED (6) — brief backoff and retry
                int delayMs = attempt * 100;
                _logger.LogWarning("[WCS2] Transient SQLite error ({Code}) saving {SteamId}; retry {Attempt}/{Max} in {Delay}ms.",
                    ex.SqliteErrorCode, player.SteamId, attempt, maxAttempts - 1, delayMs);
                await Task.Delay(delayMs);
            }
        }
    }

    /// <summary>
    /// Atomically upserts the player profile alongside the dirty race/skill subset passed by the caller.
    /// Untouched races remain intact in SQLite, enabling low-overhead incremental saves.
    /// </summary>
    private async Task SavePlayerInternalAsync(PlayerRecord player, List<RaceRecord> races, List<SkillRecord> skills)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        long sid = unchecked((long)player.SteamId);

        await conn.ExecuteAsync(
            """
            INSERT INTO players (steamid, name, current_race, lastconnect, bank_level, rested_xp, menu_type, menu_select_key, inspect_ultimate, ultimate_notifications, ultimate_sounds, skill_sounds, skill_sound_volume, effect_quality, kill_recap_enabled, kill_recap_seconds, shop_auto_buy, item_hud_enabled, weekly_hud_enabled, effects_hud_enabled, hud_preference, weekly_hud_position, skill_hud_position, spawn_text_enabled, spectator_info_enabled, favorite_races, quest_date, quest_progress, weekly_progress, total_level)
            VALUES (@sid, @Name, @CurrentRace, @LastConnect, @BankLevel, @RestedXp, @MenuType, @MenuSelectKey, @InspectUltimate, @UltimateNotifications, @UltimateSounds, @SkillSounds, @SkillSoundVolume, @EffectQuality, @KillRecapEnabled, @KillRecapSeconds, @ShopAutoBuyEnabled, @ItemHudEnabled, @WeeklyHudEnabled, @EffectsHudEnabled, @HudPreference, @WeeklyHudPosition, @SkillHudPosition, @SpawnTextEnabled, @SpectatorInfoEnabled, @FavoriteRaces, @QuestDate, @QuestProgress, @WeeklyProgress, @TotalLevel)
            ON CONFLICT(steamid) DO UPDATE SET
                name = excluded.name,
                current_race = excluded.current_race,
                lastconnect = excluded.lastconnect,
                bank_level = excluded.bank_level,
                rested_xp = excluded.rested_xp,
                menu_type = excluded.menu_type,
                menu_select_key = excluded.menu_select_key,
                inspect_ultimate = excluded.inspect_ultimate,
                ultimate_notifications = excluded.ultimate_notifications,
                ultimate_sounds = excluded.ultimate_sounds,
                skill_sounds = excluded.skill_sounds,
                skill_sound_volume = excluded.skill_sound_volume,
                effect_quality = excluded.effect_quality,
                kill_recap_enabled = excluded.kill_recap_enabled,
                kill_recap_seconds = excluded.kill_recap_seconds,
                shop_auto_buy = excluded.shop_auto_buy,
                weekly_hud_enabled = excluded.weekly_hud_enabled,
                hud_preference = excluded.hud_preference,
                effects_hud_enabled = excluded.effects_hud_enabled,
                weekly_hud_position = excluded.weekly_hud_position,
                skill_hud_position = excluded.skill_hud_position,
                item_hud_enabled = excluded.item_hud_enabled,
                spawn_text_enabled = excluded.spawn_text_enabled,
                spectator_info_enabled = excluded.spectator_info_enabled,
                favorite_races = excluded.favorite_races,
                quest_date = excluded.quest_date,
                weekly_progress = excluded.weekly_progress,
                quest_progress = excluded.quest_progress,
                total_level = excluded.total_level;
            """,
            new
            {
                sid,
                player.Name,
                player.CurrentRace,
                player.LastConnect,
                player.BankLevel,
                player.RestedXp,
                player.MenuType,
                MenuSelectKey = string.Equals(player.MenuSelectKey, "E", StringComparison.OrdinalIgnoreCase) ? "E" : "F",
                InspectUltimate = player.InspectUltimate ? 1 : 0,
                UltimateNotifications = player.UltimateNotifications ?? string.Empty,
                UltimateSounds = player.UltimateSounds ? 1 : 0,
                SkillSounds = player.SkillSounds ? 1 : 0,
                SkillSoundVolume = player.SkillSoundVolume,
                EffectQuality = player.EffectQuality,
                KillRecapEnabled = player.KillRecapEnabled ? 1 : 0,
                KillRecapSeconds = player.KillRecapSeconds,
                ShopAutoBuyEnabled = player.ShopAutoBuyEnabled ? 1 : 0,
                WeeklyHudEnabled = player.WeeklyHudEnabled ? 1 : 0,
                HudPreference = player.HudPreference, EffectsHudEnabled = player.EffectsHudEnabled ? 1 : 0,
                WeeklyHudPosition = player.WeeklyHudPosition,
                SkillHudPosition = player.SkillHudPosition,
                ItemHudEnabled = player.ItemHudEnabled ? 1 : 0,
                SpawnTextEnabled = player.SpawnTextEnabled ? 1 : 0,
                SpectatorInfoEnabled = player.SpectatorInfoEnabled ? 1 : 0,
                FavoriteRaces = player.FavoriteRaces ?? string.Empty,
                QuestDate = player.QuestDate ?? string.Empty,
                WeeklyProgress = player.WeeklyProgress ?? string.Empty,
                QuestProgress = player.QuestProgress ?? string.Empty,
                TotalLevel = Math.Max(0, player.TotalLevel)
            },
            tx);

        foreach (var r in races)
        {
            await conn.ExecuteAsync(
                """
                INSERT INTO races (steamid, race_key, xp, level, unused, prestige, prestige_granted, prestige_levels, mastery_kills, mastery_tier)
                VALUES (@sid, @RaceKey, @Xp, @Level, @Unused, @Prestige, @PrestigeGranted, @PrestigeLevels, @MasteryKills, @MasteryTier)
                ON CONFLICT(steamid, race_key) DO UPDATE SET
                    xp = excluded.xp,
                    level = excluded.level,
                    unused = excluded.unused,
                    prestige = excluded.prestige,
                    prestige_granted = excluded.prestige_granted,
                    prestige_levels = excluded.prestige_levels,
                    mastery_kills = excluded.mastery_kills,
                    mastery_tier = excluded.mastery_tier;
                """,
                new { sid, r.RaceKey, r.Xp, r.Level, r.Unused, r.Prestige, r.PrestigeGranted, r.PrestigeLevels, MasteryKills = Math.Max(0, r.MasteryKills), MasteryTier = Math.Max(0, r.MasteryTier) },
                tx);

            // Clear old skill rows for this race before upserting so !resetskills / level removals persist cleanly
            await conn.ExecuteAsync(
                "DELETE FROM skills WHERE steamid = @sid AND race_key = @RaceKey;",
                new { sid, r.RaceKey },
                tx);
        }

        foreach (var s in skills)
        {
            if (s.Level <= 0) continue;
            await conn.ExecuteAsync(
                """
                INSERT INTO skills (steamid, race_key, skill_key, level)
                VALUES (@sid, @RaceKey, @SkillKey, @Level)
                ON CONFLICT(steamid, race_key, skill_key) DO UPDATE SET
                    level = excluded.level;
                """,
                new { sid, s.RaceKey, s.SkillKey, s.Level },
                tx);
        }

        tx.Commit();
    }

    // --- Leaderboards & Ranking ---

    public async Task<List<TopPlayerEntry>> GetTopPlayersAsync(int limit = 10)
    {
        if (IsDisposed || IsDegraded)
            return new List<TopPlayerEntry>();

        limit = Math.Clamp(limit, 1, 100);

        using var conn = OpenConnection();
        var rows = await conn.QueryAsync<TopPlayerEntry>(
            """
            SELECT p.steamid AS SteamId,
                   p.name AS Name,
                   p.current_race AS CurrentRace,
                   CASE
                       WHEN p.total_level > 0 THEN p.total_level
                       ELSE CAST(MIN(2147483647.0, MAX(0.0, COALESCE(SUM(MIN(2147483647.0, MAX(0.0, CAST(r.level AS REAL)) + MAX(0.0, CAST(r.prestige_levels AS REAL)))), 0.0))) AS INTEGER)
                   END AS TotalLevel,
                   CAST(MIN(2147483647.0, MAX(0.0, COALESCE(SUM(MAX(0.0, CAST(r.prestige AS REAL))), 0.0))) AS INTEGER) AS TotalPrestige
            FROM players p
            LEFT JOIN races r ON r.steamid = p.steamid
            GROUP BY p.steamid
            ORDER BY TotalLevel DESC, TotalPrestige DESC, p.lastconnect DESC
            LIMIT @limit;
            """,
            new { limit });
        return rows.ToList();
    }

    /// <summary>
    /// Returns the top players for a single race, ordered strictly by
    /// <c>prestige DESC, level DESC, xp DESC, lastconnect DESC</c> (WCS-64).
    /// Excludes rows with zero progress (<c>prestige = 0 AND level = 0 AND xp = 0</c>).
    /// </summary>
    public async Task<List<RaceTopPlayerEntry>> GetTopPlayersByRaceAsync(string raceKey, int limit = 10)
    {
        if (IsDisposed || IsDegraded || string.IsNullOrWhiteSpace(raceKey))
            return new List<RaceTopPlayerEntry>();

        limit = Math.Clamp(limit, 1, 100);

        using var conn = OpenConnection();
        var rows = await conn.QueryAsync<RaceTopPlayerEntry>(
            """
            SELECT p.steamid AS SteamId,
                   p.name AS Name,
                   r.prestige AS Prestige,
                   r.level AS Level,
                   r.xp AS Xp
            FROM races r
            INNER JOIN players p ON p.steamid = r.steamid
            WHERE LOWER(r.race_key) = LOWER(@raceKey)
              AND (r.prestige > 0 OR r.level > 0 OR r.xp > 0)
            ORDER BY r.prestige DESC, r.level DESC, r.xp DESC, p.lastconnect DESC
            LIMIT @limit;
            """,
            new { raceKey = raceKey.Trim(), limit });
        return rows.ToList();
    }

    public async Task<(int Rank, int TotalPlayers, int TotalLevel)> GetPlayerRankAsync(ulong steamId)
    {
        if (IsDisposed || IsDegraded)
            return (1, 1, 0);

        // Compute rank, player count, and total level under a single read transaction for consistency
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        long sid = unchecked((long)steamId);

        int totalLevel = await conn.ExecuteScalarAsync<int>(
            """
            SELECT CASE
                       WHEN p.total_level > 0 THEN p.total_level
                       ELSE CAST(MIN(2147483647.0, MAX(0.0, COALESCE(SUM(MIN(2147483647.0, MAX(0.0, CAST(r.level AS REAL)) + MAX(0.0, CAST(r.prestige_levels AS REAL)))), 0.0))) AS INTEGER)
                   END
            FROM players p
            LEFT JOIN races r ON r.steamid = p.steamid
            WHERE p.steamid = @sid
            GROUP BY p.steamid;
            """,
            new { sid },
            tx);

        int totalPlayers = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM players;", transaction: tx);

        int higherCount = await conn.ExecuteScalarAsync<int>(
            """
            SELECT COUNT(*) FROM (
                SELECT p.steamid,
                       CASE
                           WHEN p.total_level > 0 THEN p.total_level
                           ELSE CAST(MIN(2147483647.0, MAX(0.0, COALESCE(SUM(MIN(2147483647.0, MAX(0.0, CAST(r.level AS REAL)) + MAX(0.0, CAST(r.prestige_levels AS REAL)))), 0.0))) AS INTEGER)
                       END AS tl
                FROM players p
                LEFT JOIN races r ON r.steamid = p.steamid
                GROUP BY p.steamid
                HAVING tl > @totalLevel
            );
            """,
            new { totalLevel },
            tx);

        tx.Commit();
        return (higherCount + 1, Math.Max(1, totalPlayers), totalLevel);
    }

    // --- Race Statistics (local balance data, no player identity) ---

    public bool EnqueueRaceStats(IReadOnlyCollection<RaceStatsRecord> deltas)
    {
        if (IsDisposed || IsDegraded || deltas.Count == 0) return false;

        bool accepted = false;
        bool signal = false;
        lock (_queueGate)
        {
            if (!_accepting) return false;

            // Coalesce into one pending accumulator (additive, never latest-wins) with a
            // single queued job, instead of one closure per flush.
            foreach (var d in deltas)
            {
                if (string.IsNullOrWhiteSpace(d.RaceKey) || (d.Picks == 0 && d.Kills == 0 && d.Deaths == 0))
                    continue;
                if (!_pendingRaceStats.TryGetValue(d.RaceKey, out var acc))
                {
                    if (_pendingRaceStats.Count >= MaxPendingRaceStatKeys)
                    {
                        _logger.LogWarning(
                            "[WCS2] Race stats queue full ({Max} keys); dropping delta for {RaceKey}.",
                            MaxPendingRaceStatKeys, d.RaceKey);
                        continue;
                    }
                    acc = new RaceStatsRecord { RaceKey = d.RaceKey };
                    _pendingRaceStats[d.RaceKey] = acc;
                }
                acc.Picks += d.Picks;
                acc.Kills += d.Kills;
                acc.Deaths += d.Deaths;
                accepted = true;
            }

            if (accepted && !_raceStatsQueued)
            {
                _raceStatsQueued = true;
                _writeQueue.Enqueue(new WriteJob { Seq = ++_nextSeq, IsRaceStats = true });
                signal = true;
            }
        }
        if (signal)
            _writeSignal.Release();
        return accepted;
    }

    public async Task<PlayerDataRowCounts> CountPlayerDataAsync(ulong steamId)
    {
        long id = unchecked((long)steamId);
        using var conn = OpenConnection();
        int players = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM players WHERE steamid = @Id;", new { Id = id });
        int races = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM races WHERE steamid = @Id;", new { Id = id });
        int skills = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM skills WHERE steamid = @Id;", new { Id = id });
        return new PlayerDataRowCounts(players, races, skills);
    }

    /// <summary>
    /// Drops any buffered pre-delete save for <paramref name="steamId"/> and deletes all
    /// rows for that player across <c>skills</c>, <c>races</c>, and <c>players</c> inside
    /// a single transaction on the single-writer queue (WCS-58).
    /// </summary>
    public Task<PlayerDataRowCounts> ForgetPlayerAsync(ulong steamId)
    {
        if (IsDisposed)
            return Task.FromException<PlayerDataRowCounts>(new ObjectDisposedException(nameof(SqliteWcsRepository)));
        if (IsDegraded)
            return Task.FromException<PlayerDataRowCounts>(
                new InvalidOperationException($"Database degraded mode: {DegradedReason}"));

        var tcs = new TaskCompletionSource<PlayerDataRowCounts>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_queueGate)
        {
            if (!_accepting)
                return Task.FromException<PlayerDataRowCounts>(new ObjectDisposedException(nameof(SqliteWcsRepository)));

            // Discard any queued save for this SteamID so stale data cannot be written after deletion.
            _forgetGeneration[steamId] = _nextSeq + 1;
            _pendingPlayers.Remove(steamId);
            _writeQueue.Enqueue(new WriteJob
            {
                Seq = ++_nextSeq,
                ForgetPlayerSteamId = steamId,
                ForgetCompletion = tcs
            });
        }
        _writeSignal.Release();
        return tcs.Task;
    }

    private async Task<bool> ExecuteForgetPlayerAsync(ulong steamId, TaskCompletionSource<PlayerDataRowCounts> tcs)
    {
        try
        {
            long id = unchecked((long)steamId);
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            int skills = await conn.ExecuteAsync("DELETE FROM skills WHERE steamid = @Id;", new { Id = id }, tx);
            int races = await conn.ExecuteAsync("DELETE FROM races WHERE steamid = @Id;", new { Id = id }, tx);
            int players = await conn.ExecuteAsync("DELETE FROM players WHERE steamid = @Id;", new { Id = id }, tx);
            tx.Commit();
            tcs.TrySetResult(new PlayerDataRowCounts(players, races, skills));
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Failed to forget stored data for SteamID {SteamId}.", steamId);
            tcs.TrySetException(ex);
            return false;
        }
    }

    public bool EnqueueResetRaceStats()
    {
        if (IsDisposed || IsDegraded) return false;

        bool signal = false;
        lock (_queueGate)
        {
            if (!_accepting) return false;

            // Discard any buffered pre-reset deltas so they cannot be written after the reset.
            _pendingRaceStats.Clear();
            _writeQueue.Enqueue(new WriteJob { Seq = ++_nextSeq, IsRaceStatsReset = true });
            signal = true;
        }
        if (signal)
            _writeSignal.Release();
        return true;
    }

    private async Task<bool> ExecuteResetRaceStatsAsync()
    {
        try
        {
            using var conn = OpenConnection();
            await conn.ExecuteAsync("DELETE FROM race_stats;");
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Race stats reset failed.");
            return false;
        }
    }

    private async Task<bool> ExecuteRaceStatsAsync(List<RaceStatsRecord> copy)
    {
        try
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();
            foreach (var d in copy)
            {
                await conn.ExecuteAsync(
                    """
                    INSERT INTO race_stats (race_key, picks, kills, deaths)
                    VALUES (@RaceKey, @Picks, @Kills, @Deaths)
                    ON CONFLICT(race_key) DO UPDATE SET
                        picks = picks + excluded.picks,
                        kills = kills + excluded.kills,
                        deaths = deaths + excluded.deaths;
                    """,
                    d,
                    tx);
            }
            tx.Commit();
            return true;
        }
        catch (Exception ex)
        {
            // Stats are best-effort balance data; a failed flush must never affect gameplay
            _logger.LogWarning(ex, "[WCS2] Race stats flush failed; dropping {Count} delta row(s).", copy.Count);
            return false;
        }
    }

    public async Task<List<RaceStatsRecord>> GetRaceStatsAsync()
    {
        if (IsDisposed || IsDegraded)
            return new List<RaceStatsRecord>();

        using var conn = OpenConnection();
        var rows = await conn.QueryAsync<RaceStatsRecord>(
            """
            SELECT race_key AS RaceKey, picks AS Picks, kills AS Kills, deaths AS Deaths
            FROM race_stats
            ORDER BY picks DESC, kills DESC, race_key ASC;
            """);
        return rows.ToList();
    }

    // --- Admin Action Audit Log (local SQLite only) ---

    public bool EnqueueAdminLog(AdminLogRecord entry)
    {
        if (IsDisposed || IsDegraded || entry == null || string.IsNullOrWhiteSpace(entry.Action)) return false;

        var copy = new AdminLogRecord
        {
            TimestampUtc = entry.TimestampUtc > 0 ? entry.TimestampUtc : DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            AdminSteamId = entry.AdminSteamId,
            AdminName = entry.AdminName ?? string.Empty,
            Action = entry.Action.Trim(),
            TargetSteamId = entry.TargetSteamId,
            Details = entry.Details ?? string.Empty
        };

        bool signal = false;
        lock (_queueGate)
        {
            if (!_accepting) return false;
            if (_pendingAdminLogCount >= MaxPendingAdminLogs)
            {
                _logger.LogWarning("[WCS2] Admin audit log queue full ({Max}); dropping entry '{Action}'.",
                    MaxPendingAdminLogs, copy.Action);
                return false;
            }
            _pendingAdminLogCount++;
            _writeQueue.Enqueue(new WriteJob { Seq = ++_nextSeq, AdminLogEntry = copy });
            signal = true;
        }
        if (signal)
            _writeSignal.Release();
        return true;
    }

    private async Task<bool> ExecuteAdminLogAsync(AdminLogRecord entry)
    {
        try
        {
            using var conn = OpenConnection();
            await conn.ExecuteAsync(
                """
                INSERT INTO admin_log (timestamp_utc, admin_steamid, admin_name, action, target_steamid, details)
                VALUES (@TimestampUtc, @AdminSid, @AdminName, @Action, @TargetSid, @Details);
                """,
                new
                {
                    entry.TimestampUtc,
                    AdminSid = unchecked((long)entry.AdminSteamId),
                    entry.AdminName,
                    entry.Action,
                    TargetSid = unchecked((long)entry.TargetSteamId),
                    entry.Details
                });
            // Retention pruning: keep only the newest AdminLogKeepLimit rows so the
            // audit table cannot grow without bound. Admin actions are rare, so
            // pruning on insert is cheap.
            await conn.ExecuteAsync(
                "DELETE FROM admin_log WHERE id NOT IN (SELECT id FROM admin_log ORDER BY id DESC LIMIT @keep);",
                new { keep = Math.Max(1, AdminLogKeepLimit) });
            return true;
        }
        catch (Exception ex)
        {
            // Best-effort audit logging: never disrupt admin actions
            _logger.LogWarning(ex, "[WCS2] Admin audit log insert failed for action '{Action}'.", entry.Action);
            return false;
        }
    }

    public async Task<List<AdminLogRecord>> GetRecentAdminLogsAsync(int limit = 20, string? actionFilter = null)
    {
        if (IsDisposed || IsDegraded)
            return new List<AdminLogRecord>();

        int clamped = Math.Clamp(limit, 1, 200);
        using var conn = OpenConnection();
        var rows = await conn.QueryAsync<AdminLogRecord>(
            """
            SELECT id AS Id,
                   timestamp_utc AS TimestampUtc,
                   admin_steamid AS AdminSteamId,
                   admin_name AS AdminName,
                   action AS Action,
                   target_steamid AS TargetSteamId,
                   details AS Details
            FROM admin_log
            WHERE @actionFilter IS NULL OR action = @actionFilter COLLATE NOCASE
            ORDER BY id DESC
            LIMIT @limit;
            """,
            new { limit = clamped, actionFilter });
        return rows.ToList();
    }

    public static (string? Action, int Limit) ParseAdminLogArgs(string? first, string? second)
    {
        if (string.IsNullOrWhiteSpace(first) ||
            int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            return (null, ParseAdminLogLimit(first));

        return (first.Trim(), ParseAdminLogLimit(second));
    }

    /// <summary>Parses the optional count argument for <c>wcs_admin_log [n]</c> (1..200, default 20).</summary>
    public static int ParseAdminLogLimit(string? rawArg, int defaultLimit = 20)
    {
        if (string.IsNullOrWhiteSpace(rawArg))
            return Math.Clamp(defaultLimit, 1, 200);
        return int.TryParse(rawArg.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? Math.Clamp(parsed, 1, 200)
            : Math.Clamp(defaultLimit, 1, 200);
    }

    /// <summary>Formats admin audit log entries for console output, newest first.</summary>
    public static List<string> FormatAdminLogLines(IReadOnlyList<AdminLogRecord> rows)
    {
        var lines = new List<string>(rows.Count);
        foreach (var r in rows)
        {
            // A corrupt/manipulated timestamp outside the DateTimeOffset range must
            // not throw and take the whole admin-log listing down with it.
            string ts = r.TimestampUtc is >= -62135596800L and <= 253402300799L
                ? DateTimeOffset.FromUnixTimeSeconds(r.TimestampUtc)
                    .UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                : $"ts={r.TimestampUtc.ToString(CultureInfo.InvariantCulture)} (out of range)";
            string actor = r.AdminSteamId == 0
                ? (string.IsNullOrWhiteSpace(r.AdminName) ? "CONSOLE" : r.AdminName)
                : (string.IsNullOrWhiteSpace(r.AdminName) ? r.AdminSteamId.ToString(CultureInfo.InvariantCulture) : $"{r.AdminName} ({r.AdminSteamId})");
            string targetPart = r.TargetSteamId != 0
                ? $" target={r.TargetSteamId}"
                : string.Empty;
            string detailPart = string.IsNullOrWhiteSpace(r.Details)
                ? string.Empty
                : $" | {r.Details}";
            lines.Add($"{ts} [{actor}] {r.Action}{targetPart}{detailPart}");
        }
        return lines;
    }

    // --- Background Writer Queue & Shutdown ---

    private async Task ProcessWritesAsync()
    {
        try
        {
            while (true)
            {
                await _writeSignal.WaitAsync(_cts.Token);

                WriteJob? job;
                PendingPlayerSave? playerSave = null;
                List<RaceStatsRecord>? raceStats = null;
                AdminLogRecord? adminLog = null;
                bool resetRaceStats = false;
                ulong? forgetSteamId = null;
                TaskCompletionSource<PlayerDataRowCounts>? forgetCompletion = null;
                lock (_queueGate)
                {
                    if (_writeQueue.Count == 0)
                    {
                        if (!_accepting)
                            break; // Dispose signalled and queue drained
                        continue;
                    }
                    job = _writeQueue.Dequeue();
                    if (job.PlayerSteamId is ulong steamId)
                    {
                        // Claim before executing: saves arriving during execution create a
                        // fresh pending entry that runs after this one (single writer), so
                        // an older snapshot can never overwrite a newer one.
                        if (job.Generation == CurrentForgetGenerationLocked(steamId) &&
                            _pendingPlayers.Remove(steamId, out var claimed))
                            playerSave = claimed;
                    }
                    else if (job.ForgetPlayerSteamId is ulong forgetId && job.ForgetCompletion != null)
                    {
                        forgetSteamId = forgetId;
                        forgetCompletion = job.ForgetCompletion;
                    }
                    else if (job.AdminLogEntry != null)
                    {
                        adminLog = job.AdminLogEntry;
                        _pendingAdminLogCount = Math.Max(0, _pendingAdminLogCount - 1);
                    }
                    else if (job.IsRaceStatsReset)
                    {
                        resetRaceStats = true;
                    }
                    else if (job.IsRaceStats)
                    {
                        raceStats = _pendingRaceStats.Values.ToList();
                        _pendingRaceStats = new Dictionary<string, RaceStatsRecord>(StringComparer.OrdinalIgnoreCase);
                        _raceStatsQueued = false;
                    }
                }

                bool persisted = true;
                try
                {
                    if (playerSave != null)
                        persisted = await ExecutePlayerSaveAsync(playerSave);
                    else if (forgetSteamId is ulong delId && forgetCompletion != null)
                        persisted = await ExecuteForgetPlayerAsync(delId, forgetCompletion);
                    else if (adminLog != null)
                        persisted = await ExecuteAdminLogAsync(adminLog);
                    else if (resetRaceStats)
                        persisted = await ExecuteResetRaceStatsAsync();
                    else if (raceStats is { Count: > 0 })
                        persisted = await ExecuteRaceStatsAsync(raceStats);
                    // A player job whose pending save was discarded by a forget is
                    // intentionally a no-op, not a failed write.
                }
                catch (Exception ex)
                {
                    persisted = false;
                    _logger.LogError(ex, "[WCS2] SQLite background write failed.");
                }

                lock (_queueGate)
                {
                    if (!persisted)
                        _failedWriteCount++;
                    if (job.Seq > _completedSeq)
                        _completedSeq = job.Seq;
                    PruneForgetGenerationsLocked();
                    ReleaseFlushWaitersLocked();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown with work still queued: the finally block reports the loss.
        }
        finally
        {
            lock (_queueGate)
            {
                long unfinished = _nextSeq - _completedSeq;
                if (unfinished > 0 || _writeQueue.Count > 0 || _pendingPlayers.Count > 0)
                {
                    // M8: never silently drop queued work on shutdown, and never let
                    // a flush waiter covering dropped jobs report success (M7).
                    _logger.LogError(
                        "[WCS2] SQLite writer stopped with unfinished work: {Jobs} queued job(s), " +
                        "{Players} pending player save(s), {AdminLogs} pending admin log(s), " +
                        "{RaceStats} pending race-stat key(s). That data was NOT persisted.",
                        _writeQueue.Count, _pendingPlayers.Count, _pendingAdminLogCount, _pendingRaceStats.Count);
                    _failedWriteCount++;
                }
                _completedSeq = Math.Max(_completedSeq, _nextSeq);
                ReleaseFlushWaitersLocked(force: true);
            }
        }
    }

    private void ReleaseFlushWaitersLocked(bool force = false)
    {
        for (int i = _flushWaiters.Count - 1; i >= 0; i--)
        {
            if (_flushWaiters[i].Seq <= _completedSeq
                && (force || Volatile.Read(ref _pendingRecoveries) == 0))
            {
                // Honest result: false when any job covered by this flush failed
                // to persist or was dropped at shutdown.
                _flushWaiters[i].Tcs.TrySetResult(_failedWriteCount == _flushWaiters[i].FailedBaseline);
                _flushWaiters.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Waits until every write enqueued before this call has finished (up to 5 seconds).
    /// Sequence-number based, so flushing never adds items to the bounded queue; saves that
    /// merge into a pre-flush pending entry afterwards are included as a harmless superset.
    /// Returns <c>false</c> on timeout and when the repository is already disposed or no
    /// longer accepting writes, so a caller needing a complete snapshot (backup) can fail
    /// loudly instead of silently snapshotting without the queued saves (WCS-114).
    /// </summary>
    public Task<bool> FlushAsync() => FlushAsync(TimeSpan.FromSeconds(5));

    // Internal timeout seam so tests can exercise the blocked-writer path without
    // waiting out the production 5s flush timeout.
    internal async Task<bool> FlushAsync(TimeSpan timeout)
    {
        TaskCompletionSource<bool> tcs;
        lock (_queueGate)
        {
            if (IsDisposed || IsDegraded || !_accepting) return false;
            if (_completedSeq >= _nextSeq && Volatile.Read(ref _pendingRecoveries) == 0) return true;
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _flushWaiters.Add((_nextSeq, _failedWriteCount, tcs));
        }

        try
        {
            bool persisted = await tcs.Task.WaitAsync(timeout);
            if (!persisted)
            {
                _logger.LogWarning(
                    "[WCS2] SQLite FlushAsync completed but at least one queued write failed to persist; " +
                    "the database may be missing the latest save(s).");
            }
            return persisted;
        }
        catch (TimeoutException)
        {
            lock (_queueGate)
                _flushWaiters.RemoveAll(w => ReferenceEquals(w.Tcs, tcs));
            _logger.LogWarning(
                "[WCS2] SQLite FlushAsync timed out after {TimeoutSeconds}s; queued writes may not be persisted yet.",
                timeout.TotalSeconds);
            return false;
        }
    }

    // --- Online Backup (wcs_db_backup) ---

    /// <summary>
    /// Snapshot file name for a database file at a point in time, e.g.
    /// <c>wcs2.backup-20261218-223700Z.sqlite</c>. The UTC timestamp sorts
    /// lexicographically, which the rotation below relies on.
    /// </summary>
    internal static string BuildBackupFileName(string databaseFileName, DateTimeOffset utcNow)
    {
        string name = Path.GetFileNameWithoutExtension(databaseFileName);
        string ext = Path.GetExtension(databaseFileName);
        return $"{name}.backup-{utcNow.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}Z{ext}";
    }

    /// <summary>
    /// Picks the snapshots to delete so only the newest <paramref name="keep"/>
    /// remain. Only files matching this database's exact backup naming pattern
    /// are considered; anything else in the directory is never touched.
    /// </summary>
    internal static Regex BackupFilePattern(string databaseFileName)
    {
        string name = Regex.Escape(Path.GetFileNameWithoutExtension(databaseFileName));
        string ext = Regex.Escape(Path.GetExtension(databaseFileName));
        return new Regex(
            $"^{name}\\.backup-\\d{{8}}-\\d{{6}}Z(-\\d+)?{ext}$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>All snapshots for this database in <paramref name="dir"/>, oldest first.</summary>
    internal static List<string> ListBackupFiles(string dir, string databaseFileName)
    {
        if (!Directory.Exists(dir))
            return new List<string>();
        var pattern = BackupFilePattern(databaseFileName);
        return Directory.EnumerateFiles(dir)
            .Where(f => pattern.IsMatch(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static List<string> SelectBackupsToPrune(
        IEnumerable<string> fileNames, string databaseFileName, int keep)
    {
        var pattern = BackupFilePattern(databaseFileName);

        var backups = fileNames
            .Where(f => pattern.IsMatch(Path.GetFileName(f)))
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
            .ToList();

        int excess = backups.Count - Math.Max(1, keep);
        return excess <= 0 ? new List<string>() : backups.Take(excess).ToList();
    }

    public Task<DbBackupResult> CreateBackupAsync(int keep)
        => CreateBackupAsync(keep, TimeSpan.FromSeconds(5));

    // Internal flush-timeout seam for the blocked-writer test (see FlushAsync).
    internal async Task<DbBackupResult> CreateBackupAsync(int keep, TimeSpan flushTimeout)
    {
        await _backupGate.WaitAsync();
        try
        {
            return await CreateBackupCoreAsync(keep, flushTimeout);
        }
        finally
        {
            _backupGate.Release();
        }
    }

    private async Task<DbBackupResult> CreateBackupCoreAsync(int keep, TimeSpan flushTimeout, bool skipFlush = false)
    {
        if (IsDegraded)
            throw new InvalidOperationException($"Database backup unavailable in degraded mode: {DegradedReason}");

        // Drain queued saves first so the snapshot includes everything accepted so far.
        // WCS-114: an unconfirmed flush (timeout / disposed) must fail the backup
        // explicitly - no snapshot and no rotation, so older complete backups are
        // never pruned by an incomplete one and success is never reported falsely.
        // skipFlush is only for the pre-migration snapshot at startup, when the
        // writer queue is still empty by construction.
        if (!skipFlush && !await FlushAsync(flushTimeout))
        {
            _logger.LogWarning(
                "[WCS2] Database backup aborted: queued writes could not be flushed within {TimeoutSeconds}s, snapshot would be incomplete. Existing backups were left untouched.",
                flushTimeout.TotalSeconds);
            throw new InvalidOperationException(
                $"Database backup aborted: queued writes could not be flushed within {flushTimeout.TotalSeconds:0.#}s, " +
                "so the snapshot would be incomplete. No snapshot was written and existing backups were not rotated; retry when write load settles.");
        }

        string fullDbPath = Path.GetFullPath(_databasePath);
        string dir = Path.GetDirectoryName(fullDbPath) ?? ".";
        string dbFileName = Path.GetFileName(fullDbPath);
        Directory.CreateDirectory(dir);

        string backupPath = Path.Combine(dir, BuildBackupFileName(dbFileName, DateTimeOffset.UtcNow));
        // VACUUM INTO refuses an existing target; same-second repeats get a suffix.
        for (int suffix = 2; File.Exists(backupPath); suffix++)
        {
            string ext = Path.GetExtension(backupPath);
            backupPath = backupPath[..^ext.Length] + $"-{suffix}{ext}";
        }

        try
        {
            // Own connection: in WAL mode the read snapshot does not block the
            // single writer, and VACUUM INTO produces a consistent standalone
            // copy (unlike copying the file while the WAL is active).
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "VACUUM INTO $path;";
            cmd.Parameters.AddWithValue("$path", backupPath);
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { /* best-effort cleanup */ }
            throw;
        }

        long size = new FileInfo(backupPath).Length;

        int pruned = 0;
        foreach (string stale in SelectBackupsToPrune(Directory.EnumerateFiles(dir), dbFileName, keep))
        {
            try
            {
                File.Delete(stale);
                pruned++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WCS2] Failed to prune old database backup '{Path}'.", stale);
            }
        }

        _logger.LogInformation(
            "[WCS2] Database backup written to '{Path}' ({Size} bytes, {Pruned} old backup(s) pruned).",
            backupPath, size, pruned);
        return new DbBackupResult(backupPath, size, pruned);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Stop accepting new writes (atomically vs. enqueue) and give queued writes time
        // to drain before forcing cancellation
        lock (_queueGate)
            _accepting = false;
        _writeSignal.Release();

        bool writerFinished = false;
        try
        {
            writerFinished = _writerTask.Wait(WriterDrainTimeout);
            if (!writerFinished)
            {
                int queuedJobs, pendingPlayers, pendingAdminLogs, pendingRaceStats;
                lock (_queueGate)
                {
                    queuedJobs = _writeQueue.Count;
                    pendingPlayers = _pendingPlayers.Count;
                    pendingAdminLogs = _pendingAdminLogCount;
                    pendingRaceStats = _pendingRaceStats.Count;
                }
                // M8: the drain cap must never drop work silently.
                _logger.LogError(
                    "[WCS2] SQLite writer did not drain within {DrainSeconds}s on shutdown; cancelling with " +
                    "{Jobs} queued job(s), {Players} pending player save(s), {AdminLogs} pending admin " +
                    "log(s), {RaceStats} pending race-stat key(s), {Recoveries} pending recovery " +
                    "snapshot(s). Unfinished data will NOT be persisted.",
                    WriterDrainTimeout.TotalSeconds, queuedJobs, pendingPlayers, pendingAdminLogs, pendingRaceStats,
                    Volatile.Read(ref _pendingRecoveries));
                _cts.Cancel();
                writerFinished = _writerTask.Wait(WriterCancelTimeout);
            }
        }
        catch { /* ignore on shutdown */ }

        if (!writerFinished && !_writerTask.IsCompleted)
        {
            // Do not checkpoint in parallel with a still-running writer.
            _logger.LogError(
                "[WCS2] SQLite writer still running after shutdown cancellation; skipping WAL " +
                "checkpoint. The -wal file next to the database must be kept for recovery.");
            return;
        }

        // Checkpoint and truncate the WAL file so the main database file is self-contained on exit
        try
        {
            using var conn = new SqliteConnection(_connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA wal_checkpoint(TRUNCATE);";
            cmd.ExecuteNonQuery();
            SqliteConnection.ClearPool(conn);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] SQLite WAL checkpoint on shutdown failed.");
        }

        if (writerFinished || _writerTask.IsCompleted)
            _cts.Dispose();
    }
}
