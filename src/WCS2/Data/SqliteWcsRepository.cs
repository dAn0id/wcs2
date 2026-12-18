using System.Runtime.InteropServices;
using System.Threading.Channels;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace WCS2.Data;

/// <summary>
/// SQLite-backed <see cref="IWcsRepository"/> using WAL mode, a single-writer background channel
/// for non-blocking saves, transient SQLITE_BUSY/LOCKED retries, and incremental per-race persistence.
/// </summary>
public sealed class SqliteWcsRepository : IWcsRepository
{
    private const int MaxDisconnectedRecoveryAttempts = 2;
    private static int _nativeResolverRegistered;

    private readonly string _connectionString;
    private readonly ILogger _logger;
    private readonly Channel<Func<Task>> _writeChannel;
    private readonly Task _writerTask;
    private readonly CancellationTokenSource _cts = new();
    private int _disposed;

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    /// <summary>
    /// Fired on a background thread if a queued player save fails after transient retries,
    /// passing the player's SteamID, failed race keys, and a bounded recovery callback to invoke
    /// when the player has already disconnected and no live session remains to mark dirty.
    /// </summary>
    public event Action<ulong, IReadOnlyList<string>, Action>? OnSaveFailed;

    public SqliteWcsRepository(string databasePath, ILogger logger)
    {
        _logger = logger;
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

        // Single-reader unbounded channel serializes all writes off the game thread
        _writeChannel = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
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
    /// Enables WAL journaling, creates missing tables/indexes, applies idempotent column migrations,
    /// and verifies database integrity via <c>PRAGMA quick_check</c>.
    /// </summary>
    public async Task InitializeAsync()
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
                kill_recap_enabled INTEGER NOT NULL DEFAULT 1,
                shop_auto_buy INTEGER NOT NULL DEFAULT 0,
                total_level INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS races (
                steamid INTEGER NOT NULL,
                race_key TEXT NOT NULL,
                xp INTEGER NOT NULL DEFAULT 0,
                level INTEGER NOT NULL DEFAULT 0,
                unused INTEGER NOT NULL DEFAULT 0,
                prestige INTEGER NOT NULL DEFAULT 0,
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

            CREATE INDEX IF NOT EXISTS idx_races_steamid ON races(steamid);
            CREATE INDEX IF NOT EXISTS idx_skills_steamid_race ON skills(steamid, race_key);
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

        var existingRaceCols = (await conn.QueryAsync<string>("SELECT name FROM pragma_table_info('races');"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existingRaceCols.Contains("prestige"))
        {
            await conn.ExecuteAsync("ALTER TABLE races ADD COLUMN prestige INTEGER NOT NULL DEFAULT 0;");
            _logger.LogInformation("[WCS2] Migrated SQLite races table: added prestige column.");
        }

        // Run total_level migration after races.prestige exists so older databases backfill cleanly
        if (!existingCols.Contains("total_level"))
        {
            await conn.ExecuteAsync("ALTER TABLE players ADD COLUMN total_level INTEGER NOT NULL DEFAULT 0;");
            await conn.ExecuteAsync(
                """
                UPDATE players
                SET total_level = COALESCE(
                    (SELECT SUM(r.level + r.prestige * 32) FROM races r WHERE r.steamid = players.steamid),
                    0
                );
                """);
            _logger.LogInformation("[WCS2] Migrated SQLite players table: added and backfilled total_level column.");
        }

        // Stamp current schema version and run a fast integrity check on startup
        await conn.ExecuteAsync(
            "INSERT INTO settings (setting, value) VALUES ('schema_version', '5') ON CONFLICT(setting) DO UPDATE SET value = '5';");

        string? checkResult = await conn.ExecuteScalarAsync<string>("PRAGMA quick_check;");
        if (string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("[WCS2] SQLite database initialized cleanly (quick_check: ok).");
        }
        else
        {
            _logger.LogError("[WCS2] SQLite quick_check reported: {Result}", checkResult ?? "<null>");
        }
    }

    // --- Player Reads & Incremental Saves ---

    public async Task<LoadedPlayerData> LoadPlayerAsync(ulong steamId)
    {
        if (IsDisposed)
            throw new ObjectDisposedException(nameof(SqliteWcsRepository));

        // Drain any queued background writes first so fast reconnects (e.g. `retry`) never read stale pre-disconnect data
        await FlushAsync();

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
                   kill_recap_enabled AS KillRecapEnabled,
                   shop_auto_buy AS ShopAutoBuyEnabled,
                   total_level AS TotalLevel
            FROM players WHERE steamid = @sid
            """,
            new { sid },
            tx);

        var races = (await conn.QueryAsync<RaceRecord>(
            """
            SELECT steamid AS SteamId, race_key AS RaceKey, xp AS Xp, level AS Level, unused AS Unused, prestige AS Prestige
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
        if (IsDisposed) return false;

        // Snapshot copies so caller mutations never race with async DB write
        var pCopy = new PlayerRecord
        {
            SteamId = player.SteamId,
            Name = player.Name,
            CurrentRace = player.CurrentRace,
            LastConnect = player.LastConnect,
            BankLevel = player.BankLevel,
            RestedXp = player.RestedXp,
            TotalLevel = player.TotalLevel,
            MenuType = player.MenuType,
            MenuSelectKey = player.MenuSelectKey,
            InspectUltimate = player.InspectUltimate,
            UltimateNotifications = player.UltimateNotifications,
            UltimateSounds = player.UltimateSounds,
            KillRecapEnabled = player.KillRecapEnabled,
            ShopAutoBuyEnabled = player.ShopAutoBuyEnabled
        };
        var rCopy = races.Select(r => new RaceRecord
        {
            SteamId = r.SteamId,
            RaceKey = r.RaceKey,
            Xp = r.Xp,
            Level = r.Level,
            Unused = r.Unused,
            Prestige = r.Prestige
        }).ToList();
        var sCopy = skills.Select(s => new SkillRecord
        {
            SteamId = s.SteamId,
            RaceKey = s.RaceKey,
            SkillKey = s.SkillKey,
            Level = s.Level
        }).ToList();

        return EnqueueSaveJob(pCopy, rCopy, sCopy, recoveryAttempt: 0);
    }

    private bool EnqueueSaveJob(PlayerRecord pCopy, List<RaceRecord> rCopy, List<SkillRecord> sCopy, int recoveryAttempt)
    {
        if (IsDisposed) return false;

        return _writeChannel.Writer.TryWrite(async () =>
        {
            try
            {
                await SavePlayerWithRetryAsync(pCopy, rCopy, sCopy);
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
                                EnqueueSaveJob(pCopy, rCopy, sCopy, nextAttempt);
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
            }
        });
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
            INSERT INTO players (steamid, name, current_race, lastconnect, bank_level, rested_xp, menu_type, menu_select_key, inspect_ultimate, ultimate_notifications, ultimate_sounds, kill_recap_enabled, shop_auto_buy, total_level)
            VALUES (@sid, @Name, @CurrentRace, @LastConnect, @BankLevel, @RestedXp, @MenuType, @MenuSelectKey, @InspectUltimate, @UltimateNotifications, @UltimateSounds, @KillRecapEnabled, @ShopAutoBuyEnabled, @TotalLevel)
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
                kill_recap_enabled = excluded.kill_recap_enabled,
                shop_auto_buy = excluded.shop_auto_buy,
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
                KillRecapEnabled = player.KillRecapEnabled ? 1 : 0,
                ShopAutoBuyEnabled = player.ShopAutoBuyEnabled ? 1 : 0,
                TotalLevel = Math.Max(0, player.TotalLevel)
            },
            tx);

        foreach (var r in races)
        {
            await conn.ExecuteAsync(
                """
                INSERT INTO races (steamid, race_key, xp, level, unused, prestige)
                VALUES (@sid, @RaceKey, @Xp, @Level, @Unused, @Prestige)
                ON CONFLICT(steamid, race_key) DO UPDATE SET
                    xp = excluded.xp,
                    level = excluded.level,
                    unused = excluded.unused,
                    prestige = excluded.prestige;
                """,
                new { sid, r.RaceKey, r.Xp, r.Level, r.Unused, r.Prestige },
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
        if (IsDisposed)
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
                       ELSE COALESCE(SUM(r.level + r.prestige * 32), 0)
                   END AS TotalLevel,
                   COALESCE(SUM(r.prestige), 0) AS TotalPrestige
            FROM players p
            LEFT JOIN races r ON r.steamid = p.steamid
            GROUP BY p.steamid
            ORDER BY TotalLevel DESC, TotalPrestige DESC, p.lastconnect DESC
            LIMIT @limit;
            """,
            new { limit });
        return rows.ToList();
    }

    public async Task<(int Rank, int TotalPlayers, int TotalLevel)> GetPlayerRankAsync(ulong steamId)
    {
        if (IsDisposed)
            return (1, 1, 0);

        // Compute rank, player count, and total level under a single read transaction for consistency
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        long sid = unchecked((long)steamId);

        int totalLevel = await conn.ExecuteScalarAsync<int>(
            """
            SELECT CASE
                       WHEN p.total_level > 0 THEN p.total_level
                       ELSE COALESCE(SUM(r.level + r.prestige * 32), 0)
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
                           ELSE COALESCE(SUM(r.level + r.prestige * 32), 0)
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
        if (IsDisposed || deltas.Count == 0) return false;

        // Snapshot so caller-side buffer reuse never races with the async write
        var copy = deltas
            .Where(d => !string.IsNullOrWhiteSpace(d.RaceKey) && (d.Picks != 0 || d.Kills != 0 || d.Deaths != 0))
            .Select(d => new RaceStatsRecord { RaceKey = d.RaceKey, Picks = d.Picks, Kills = d.Kills, Deaths = d.Deaths })
            .ToList();
        if (copy.Count == 0) return false;

        return _writeChannel.Writer.TryWrite(async () =>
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
            }
            catch (Exception ex)
            {
                // Stats are best-effort balance data; a failed flush must never affect gameplay
                _logger.LogWarning(ex, "[WCS2] Race stats flush failed; dropping {Count} delta row(s).", copy.Count);
            }
        });
    }

    public async Task<List<RaceStatsRecord>> GetRaceStatsAsync()
    {
        if (IsDisposed)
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

    // --- Background Writer Queue & Shutdown ---

    private async Task ProcessWritesAsync()
    {
        try
        {
            await foreach (var work in _writeChannel.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    await work();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[WCS2] SQLite background write failed.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    /// <summary>
    /// Enqueues a completion sentinel on the FIFO write channel and waits until all preceding
    /// writes have finished (up to 5 seconds).
    /// </summary>
    public async Task FlushAsync()
    {
        if (IsDisposed) return;
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_writeChannel.Writer.TryWrite(() =>
        {
            tcs.TrySetResult();
            return Task.CompletedTask;
        }))
        {
            try
            {
                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (TimeoutException)
            {
                _logger.LogWarning("[WCS2] SQLite FlushAsync timed out after 5s.");
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        // Close the channel and give queued writes time to drain before forcing cancellation
        _writeChannel.Writer.TryComplete();

        bool writerFinished = false;
        try
        {
            writerFinished = _writerTask.Wait(TimeSpan.FromSeconds(10));
            if (!writerFinished)
            {
                _cts.Cancel();
                writerFinished = _writerTask.Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch { /* ignore on shutdown */ }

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
