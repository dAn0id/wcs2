using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace WCS2.Data;

public sealed partial class SqliteWcsRepository
{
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
    internal static List<string> SelectBackupsToPrune(
        IEnumerable<string> fileNames, string databaseFileName, int keep)
        => OrderedSnapshots(fileNames, databaseFileName).SkipLast(Math.Max(1, keep)).ToList();

    private static List<string> OrderedSnapshots(IEnumerable<string> fileNames, string databaseFileName)
    {
        string name = Regex.Escape(Path.GetFileNameWithoutExtension(databaseFileName));
        string ext = Regex.Escape(Path.GetExtension(databaseFileName));
        var pattern = new Regex(
            $@"^{name}\.backup-(?<stamp>[0-9]{{8}}-[0-9]{{6}}Z)(?:-(?<suffix>[0-9]+))*{ext}\z",
            RegexOptions.CultureInvariant);

        // Older versions generated nested suffixes (-2-3). Sort by the final numeric suffix.
        var backups = fileNames.Select(f => (File: f, Match: pattern.Match(Path.GetFileName(f))))
            .Where(item => item.Match.Success)
            .OrderBy(item => item.Match.Groups["stamp"].Value, StringComparer.Ordinal)
            .ThenBy(item => int.TryParse(item.Match.Groups["suffix"].Value, out var n) ? n : 1)
            .Select(item => item.File).ToList();
        return backups;
    }

    // Use the newest file on disk so frequent plugin or server restarts cannot postpone backups forever.
    internal async Task BackupIfDueAsync(int keep, int hours, DateTime utcNow)
    {
        if (hours <= 0 || !await _backupGate.WaitAsync(0)) return;
        try
        {
            string? latest = ListBackups().FirstOrDefault();
            if (latest != null)
            {
                var age = utcNow - File.GetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(PendingPath)!, latest));
                if (age >= TimeSpan.Zero && age < TimeSpan.FromHours(hours)) return;
            }
            await CreateBackupCoreAsync(keep, TimeSpan.FromSeconds(5));
        }
        finally { _backupGate.Release(); }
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

    private async Task<DbBackupResult> CreateBackupCoreAsync(int keep, TimeSpan flushTimeout)
    {
        using var timing = Profiler?.Database("Backup");
        if (IsDegraded)
            throw new InvalidOperationException($"Database backup unavailable in degraded mode: {DegradedReason}");

        // Drain queued saves first so the snapshot includes everything accepted so far.
        // WCS-114: an unconfirmed flush (timeout / disposed) must fail the backup
        // explicitly - no snapshot and no rotation, so older complete backups are
        // never pruned by an incomplete one and success is never reported falsely.
        if (!await FlushAsync(flushTimeout))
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

        string stem = Path.GetFileNameWithoutExtension(BuildBackupFileName(dbFileName, DateTimeOffset.UtcNow));
        string ext = Path.GetExtension(dbFileName);
        string backupPath = Path.Combine(dir, stem + ext);
        // Never reuse a lower suffix while a newer file for this second exists.
        foreach (var existing in ListBackups())
        {
            if (!existing.StartsWith(stem, StringComparison.Ordinal)) continue;
            var parts = Path.GetFileNameWithoutExtension(existing).Split('-');
            int suffix = int.TryParse(parts[^1], out var n) ? n : 1;
            backupPath = Path.Combine(dir, $"{stem}-{checked(suffix + 1)}{ext}");
            break;
        }

        string temp = fullDbPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var conn = OpenExisting(fullDbPath))
                await conn.ExecuteAsync("VACUUM INTO @path;", new { path = temp });
            await VerifyDatabaseAsync(temp, standalone: true);
            RequireStandalone(temp);
            RequireStandalone(backupPath);
            File.Move(temp, backupPath);
        }
        finally
        {
            File.Delete(temp);
        }

        long size = new FileInfo(backupPath).Length;

        int pruned = 0;
        foreach (string stale in OrderedSnapshots(Directory.EnumerateFiles(dir), dbFileName)
                     .Where(f => f != backupPath).SkipLast(Math.Max(1, keep) - 1))
        {
            try
            {
                RequireStandalone(stale);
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

    private string PendingPath => Path.GetFullPath(_databasePath) + ".restore-pending";
    internal bool RestorePending => File.Exists(PendingPath);

    internal List<string> ListBackups()
    {
        string path = Path.GetFullPath(_databasePath);
        return OrderedSnapshots(Directory.EnumerateFiles(Path.GetDirectoryName(path)!), Path.GetFileName(path))
            .AsEnumerable().Reverse().Select(f => Path.GetFileName(f)).ToList();
    }

    private static SqliteConnection OpenExisting(string path)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        try
        {
            conn.Open();
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    private static void RequireStandalone(string path)
    {
        if (new FileInfo(path).LinkTarget != null ||
            File.Exists(path + "-wal") || File.Exists(path + "-shm") || File.Exists(path + "-journal"))
            throw new InvalidDataException("Expected a standalone SQLite file without links or sidecars.");
    }

    private static async Task VerifyDatabaseAsync(string path, bool standalone)
    {
        if (standalone) RequireStandalone(path);
        var probe = await ProbeDatabaseAsync(path);
        if (!probe.Healthy || !probe.HasWcsTables || probe.SchemaVersionUnparsable ||
            probe.SchemaVersion > CurrentSchemaVersion || probe.MissingCoreColumns.Count != 0)
            throw new InvalidDataException($"Invalid or incompatible WCS2 database ({probe.Detail}).");

        using var conn = OpenExisting(path);
        if (probe.SchemaVersion == CurrentSchemaVersion &&
            await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('players','races','skills');") != 3)
            throw new InvalidDataException("A core WCS2 table is missing.");
        var check = await conn.QueryAsync<string>("PRAGMA integrity_check;");
        if (!check.SequenceEqual(new[] { "ok" }) ||
            (await conn.QueryAsync("PRAGMA foreign_key_check;")).Any())
            throw new InvalidDataException("SQLite integrity or foreign key check failed.");
    }

    internal async Task CheckDatabaseAsync()
    {
        using var timing = Profiler?.Database("CheckDatabase");
        await VerifyDatabaseAsync(_databasePath, standalone: false);
    }

    internal async Task VerifyBackupAsync(string name, bool stageRestore = false)
    {
        using var timing = Profiler?.Database(stageRestore ? "StageRestore" : "VerifyBackup");
        await _backupGate.WaitAsync();
        try
        {
            if (!ListBackups().Contains(name, StringComparer.Ordinal))
                throw new InvalidDataException("Unknown backup. Use wcs_db_backups for exact filenames.");
            string source = Path.Combine(Path.GetDirectoryName(PendingPath)!, name);
            await VerifyDatabaseAsync(source, standalone: true);
            if (!stageRestore) return;
            if (IsDegraded || RestorePending)
                throw new InvalidOperationException("Database degraded or restore already pending.");
            // Independent copy survives rotation even with keep=1. Migrate only the copy.
            string temp = PendingPath + "." + Guid.NewGuid().ToString("N");
            try
            {
                RequireStandalone(source);
                File.Copy(source, temp);
                await VerifyDatabaseAsync(temp, standalone: true);
                await ApplySchemaAndMigrationsAsync(temp);
                await VerifyDatabaseAsync(temp, standalone: true);
                RequireStandalone(temp);
                File.Move(temp, PendingPath);
            }
            finally
            {
                File.Delete(temp);
            }
        }
        finally
        {
            _backupGate.Release();
        }
    }

    internal async Task CancelRestoreAsync()
    {
        await _backupGate.WaitAsync();
        try { File.Delete(PendingPath); }
        finally { _backupGate.Release(); }
    }

    private async Task ApplyRestoreAsync(string path)
    {
        using var timing = Profiler?.Database("ApplyRestore");
        await VerifyDatabaseAsync(PendingPath, standalone: true);
        if ((await ProbeDatabaseAsync(PendingPath)).MigrationNeeded)
            throw new InvalidDataException("Staged restore needs migration. Cancel and stage it again with this version.");
        RequireStandalone(PendingPath);
        await VerifyDatabaseAsync(path, standalone: false);
        using (var conn = OpenExisting(path))
        {
            if (await conn.ExecuteScalarAsync<int>("PRAGMA wal_checkpoint(TRUNCATE);") != 0)
                throw new IOException("Cannot restore while the database is busy.");
        }
        var safety = await CreateBackupAsync(BackupKeep);
        RequireStandalone(path);
        File.Move(PendingPath, path, overwrite: true);
        _logger.LogWarning("[WCS2] Applied requested restore. Previous database saved as {Path}.", safety.Path);
    }
}
