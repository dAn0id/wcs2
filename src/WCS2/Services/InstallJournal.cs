using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace WCS2.Services;

/// <summary>
/// Crash-safe install journal for self-updates (audit finding H6).
///
/// Before the first destination file is touched, the full install plan
/// (destination, planned backup path, planned stage path for every file) is
/// written to <see cref="JournalFileName"/> in the module directory, fsynced,
/// and the containing directory is fsynced. Only then may files be renamed.
/// After every file landed, the journal is rewritten with state
/// <c>committed</c> (again fsynced) before any backup is deleted; the journal
/// itself is deleted last, once no backup remains.
///
/// If the process is killed or the machine loses power mid-install, the
/// journal survives and <see cref="Recover"/> at the next plugin load rolls
/// the partial install back to the previous file set (state
/// <c>installing</c>) or merely removes leftover backups (state
/// <c>committed</c>). Orphaned <c>.wcs2upd_*.bak</c> files without a journal
/// (left by versions predating the journal, or by an incomplete in-process
/// rollback) are restored over their destination as well; orphaned stage
/// files are deleted.
///
/// The destination is never moved aside: the backup is a copy taken while
/// the original stays in place, and the staged file then replaces it with a
/// single atomic rename. A crash at any point therefore leaves either the
/// old or the new WCS2.dll under its final name, so the plugin can always
/// load far enough for this recovery to run. (Journals/backups left by
/// older versions that did move the destination aside are still recovered
/// below, including a destination that is missing entirely.)
/// </summary>
internal static class InstallJournal
{
    internal const string JournalFileName = ".wcs2-install-journal.json";
    internal const string StateInstalling = "installing";
    internal const string StateCommitted = "committed";
    private const int JournalVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    internal sealed record Entry(string DestPath, string? BackupPath, string StagePath);

    // ProcessId + ProcessStartUtcTicks identify the process running the
    // install: recovery in the same process (hot reload while an update is
    // still applying files) must not roll back an install that is
    // legitimately in progress, while a journal from a dead process means
    // the install was interrupted. The start time distinguishes that dead
    // process from a later process that merely reused its PID: same PID
    // but a different start time is a reused PID, and recovery proceeds.
    // Journals written before the start time was recorded deserialize it
    // as 0; those keep the old PID-only behaviour.
    internal sealed record Journal(
        int Version, string Id, string State, DateTimeOffset StartedUtc, int ProcessId,
        List<Entry> Entries, long ProcessStartUtcTicks = 0);

    internal sealed record RecoveryResult(
        int Restored, int RemovedNewFiles, int CleanedLeftovers, IReadOnlyList<string> Errors)
    {
        internal bool DidAnything => Restored > 0 || RemovedNewFiles > 0 || CleanedLeftovers > 0;
    }

    internal static string JournalPath(string moduleDir) => Path.Combine(moduleDir, JournalFileName);

    internal static string BackupPathFor(string destPath, string installId) =>
        $"{destPath}.wcs2upd_{installId}.bak";

    internal static string StagePathFor(string destPath, string installId) =>
        $"{destPath}.wcs2upd_{installId}.tmp";

    internal static long OwnProcessStartUtcTicks()
    {
        try
        {
            return System.Diagnostics.Process.GetCurrentProcess().StartTime
                .ToUniversalTime().Ticks;
        }
        catch
        {
            return 0; // unknown: recovery falls back to the PID-only check
        }
    }

    /// <summary>
    /// Refuses a destination whose directory chain below the module root
    /// contains a symlink (or other reparse point). A linked file itself is
    /// safe because installs and rollbacks rename over it instead of
    /// writing through it, but a linked directory would redirect the staged
    /// file, the backup and the final rename outside the module directory.
    /// Components above the module root are the operator's own layout and
    /// stay untouched. Shared by the install path and every rollback /
    /// recovery path, which re-check right before writing so a directory
    /// swapped for a link after validation still cannot redirect them.
    /// </summary>
    internal static void EnsureNoLinkedDirectoryComponents(
        string fullModuleRoot, string destPath, string relPath)
    {
        string? dir = Path.GetDirectoryName(destPath);
        while (dir != null && dir.Length >= fullModuleRoot.Length)
        {
            if (new DirectoryInfo(dir).LinkTarget != null)
                throw new InvalidOperationException(
                    $"Refused write through linked directory '{Path.GetRelativePath(fullModuleRoot, dir)}' " +
                    $"inside module directory: '{relPath}'. Remove the link or replace it with a real directory, then retry the update.");
            if (dir.Length == fullModuleRoot.Length || dir.Length == fullModuleRoot.Length - 1)
                break;
            dir = Path.GetDirectoryName(dir);
        }
    }

    /// <summary>
    /// Destination checks for one journal entry before recovery writes
    /// through it. The backup/stage paths must be exactly the siblings the
    /// journal id implies, so a tampered or torn journal cannot redirect a
    /// restore (or a delete) to an arbitrary path. Destinations inside the
    /// module get the full linked-directory check; the few destinations
    /// outside it (staged config migrations, which carry their own link
    /// checks at install time) must at least not sit directly in a linked
    /// directory. Throws <see cref="InvalidOperationException"/> on refusal;
    /// the caller records it and keeps the journal for the next start.
    /// </summary>
    internal static void EnsureRecoverableDestination(string moduleDir, Journal journal, Entry entry)
    {
        string destPath = Path.GetFullPath(entry.DestPath);
        if (entry.StagePath != StagePathFor(destPath, journal.Id) ||
            (entry.BackupPath != null && entry.BackupPath != BackupPathFor(destPath, journal.Id)))
        {
            throw new InvalidOperationException(
                $"Refused recovery of '{entry.DestPath}': its backup/stage paths do not " +
                "match the install journal, so the journal may be corrupt or tampered with.");
        }

        string fullModuleRoot = Path.GetFullPath(moduleDir);
        if (!fullModuleRoot.EndsWith(Path.DirectorySeparatorChar))
            fullModuleRoot += Path.DirectorySeparatorChar;
        if (destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
        {
            EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath,
                Path.GetRelativePath(fullModuleRoot, destPath));
        }
        else
        {
            string? dir = Path.GetDirectoryName(destPath);
            if (dir != null && new DirectoryInfo(dir).LinkTarget != null)
            {
                throw new InvalidOperationException(
                    $"Refused recovery through linked directory '{dir}' for '{destPath}'. " +
                    "Remove the link or replace it with a real directory, then restart.");
            }
        }
    }

    /// <summary>
    /// Writes the install plan journal (state <c>installing</c>) and fsyncs it
    /// plus its directory. Must complete before any destination is renamed.
    /// Throws if a journal from an earlier, unrecovered install still exists:
    /// starting a second install on top of a partial one would mix versions.
    /// </summary>
    internal static Journal Begin(string journalPath, IReadOnlyList<(string DestPath, bool Existed)> plan,
        int? processId = null, long? processStartUtcTicks = null)
    {
        if (File.Exists(journalPath))
        {
            throw new IOException(
                $"Refusing to start an update install: '{journalPath}' from an earlier " +
                "interrupted install still exists. Restart the server so startup recovery " +
                "can roll it back, or restore the .wcs2upd_*.bak files manually.");
        }

        string id = Guid.NewGuid().ToString("N");
        var entries = plan
            .Select(p =>
            {
                // Absolute paths only: recovery runs in a later process whose
                // working directory may differ.
                string destPath = Path.GetFullPath(p.DestPath);
                return new Entry(
                    destPath,
                    p.Existed ? BackupPathFor(destPath, id) : null,
                    StagePathFor(destPath, id));
            })
            .ToList();
        var journal = new Journal(JournalVersion, id, StateInstalling, DateTimeOffset.UtcNow,
            processId ?? Environment.ProcessId, entries,
            processStartUtcTicks ?? OwnProcessStartUtcTicks());
        Write(journalPath, journal);
        return journal;
    }

    /// <summary>
    /// Marks the journal <c>committed</c> after every file landed. From here
    /// on, recovery only cleans up backups instead of rolling back.
    /// </summary>
    internal static void MarkCommitted(string journalPath, Journal journal) =>
        Write(journalPath, journal with { State = StateCommitted });

    /// <summary>Deletes the journal and fsyncs its directory. Best effort.</summary>
    internal static void Delete(string journalPath)
    {
        try
        {
            if (File.Exists(journalPath))
                File.Delete(journalPath);
            FsyncDirectory(Path.GetDirectoryName(journalPath));
        }
        catch
        {
            // A leftover committed journal is cleaned up by startup recovery;
            // a leftover installing journal after a completed in-process
            // rollback replays as a no-op there. Neither must fail the update.
        }
    }

    internal static Journal? TryRead(string journalPath)
    {
        if (!File.Exists(journalPath))
            return null;
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(journalPath), JsonOptions);
        if (journal == null || journal.Version != JournalVersion || journal.Entries == null ||
            (journal.State != StateInstalling && journal.State != StateCommitted))
        {
            throw new InvalidDataException($"Install journal '{journalPath}' has an unsupported format.");
        }
        return journal;
    }

    private static void Write(string journalPath, Journal journal)
    {
        string? dir = Path.GetDirectoryName(journalPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // Write to a sibling temp file, fsync, then rename over the journal so
        // a crash mid-write can never leave a torn journal behind.
        string tmpPath = journalPath + ".tmp";
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal, JsonOptions);
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmpPath, journalPath, overwrite: true);
        FsyncDirectory(dir);
    }

    /// <summary>
    /// Startup recovery: rolls back an interrupted install described by the
    /// journal, cleans up after a committed one, and restores orphaned
    /// <c>.wcs2upd_*.bak</c> files that have no journal. Never throws; the
    /// plugin must load even if recovery hits a problem, and a journal that
    /// could not be fully recovered is kept so the next start retries.
    /// </summary>
    /// <param name="processId">
    /// Test seam simulating a restart: recovery treats an installing journal
    /// written by this process id (and start time) as an install still in
    /// progress and leaves it (and its stage/backup files) alone. Production
    /// passes null, which uses the current process id and start time.
    /// </param>
    /// <param name="processStartUtcTicks">
    /// Test seam paired with <paramref name="processId"/>: a journal whose
    /// recorded start time differs from this one was written by a dead
    /// process whose PID was reused, so recovery proceeds.
    /// </param>
    internal static RecoveryResult Recover(string moduleDir, ILogger? logger, int? processId = null,
        long? processStartUtcTicks = null)
    {
        int ownProcessId = processId ?? Environment.ProcessId;
        long ownStartTicks = processStartUtcTicks ?? OwnProcessStartUtcTicks();
        int restored = 0, removed = 0, cleaned = 0;
        var errors = new List<string>();
        var journalBackups = new HashSet<string>(StringComparer.Ordinal);
        string journalPath = JournalPath(moduleDir);

        try
        {
            Journal? journal = null;
            try
            {
                journal = TryRead(journalPath);
            }
            catch (Exception ex)
            {
                // An unreadable journal cannot drive a rollback. Keep it for
                // manual inspection under a new name and fall through to the
                // orphan scan, which still restores every .bak it finds.
                errors.Add($"Install journal unreadable: {ex.Message}");
                logger?.LogError(ex,
                    "[WCS2] Install journal {Journal} is unreadable; keeping it as .corrupt " +
                    "and falling back to orphan backup recovery.", journalPath);
                try { File.Move(journalPath, journalPath + ".corrupt", overwrite: true); }
                catch { /* orphan scan below is the important part */ }
            }

            if (journal != null && journal.State == StateInstalling &&
                journal.ProcessId == ownProcessId &&
                (journal.ProcessStartUtcTicks == 0 || ownStartTicks == 0 ||
                 journal.ProcessStartUtcTicks == ownStartTicks))
            {
                // Hot reload while this process is still applying the update:
                // the journal, backups and stage files belong to the running
                // install and must not be touched. Same PID but a different
                // recorded start time means the installing process died and
                // its PID was reused by this one, so recovery proceeds below
                // instead of deferring forever. Start time 0 (journal from
                // before it was recorded, or unreadable own start time)
                // keeps the old PID-only behaviour.
                logger?.LogInformation(
                    "[WCS2] Update install in progress in this process; skipping install recovery.");
                return new RecoveryResult(0, 0, 0, errors);
            }

            if (journal != null)
            {
                foreach (var entry in journal.Entries)
                {
                    if (entry.BackupPath != null)
                        journalBackups.Add(entry.BackupPath);
                }

                if (journal.State == StateCommitted)
                {
                    foreach (var entry in journal.Entries)
                    {
                        try { EnsureRecoverableDestination(moduleDir, journal, entry); }
                        catch (Exception ex)
                        {
                            errors.Add($"Cleanup of '{entry.DestPath}' refused: {ex.Message}");
                            continue;
                        }
                        cleaned += DeleteLeftover(entry.BackupPath, errors);
                        cleaned += DeleteLeftover(entry.StagePath, errors);
                    }
                    if (errors.Count == 0)
                        Delete(journalPath);
                }
                else
                {
                    logger?.LogWarning(
                        "[WCS2] Found install journal from an interrupted update " +
                        "(started {StartedUtc:u}, {Count} file(s)); rolling back to the previous version.",
                        journal.StartedUtc, journal.Entries.Count);
                    for (int i = journal.Entries.Count - 1; i >= 0; i--)
                    {
                        var entry = journal.Entries[i];
                        try
                        {
                            EnsureRecoverableDestination(moduleDir, journal, entry);
                            if (entry.BackupPath != null)
                            {
                                if (File.Exists(entry.BackupPath))
                                {
                                    string? destDir = Path.GetDirectoryName(entry.DestPath);
                                    if (!string.IsNullOrEmpty(destDir))
                                        Directory.CreateDirectory(destDir);
                                    File.Move(entry.BackupPath, entry.DestPath, overwrite: true);
                                    FsyncDirectory(destDir);
                                    restored++;
                                }
                                else if (!File.Exists(entry.DestPath))
                                {
                                    errors.Add(
                                        $"Both '{entry.DestPath}' and its backup '{entry.BackupPath}' are missing.");
                                }
                                // Backup missing but destination present: the crash
                                // happened before this file was moved aside, so the
                                // destination is still the original. Nothing to do.
                            }
                            else if (File.Exists(entry.DestPath))
                            {
                                // File did not exist before the interrupted install.
                                File.Delete(entry.DestPath);
                                FsyncDirectory(Path.GetDirectoryName(entry.DestPath));
                                removed++;
                            }
                            cleaned += DeleteLeftover(entry.StagePath, errors);
                        }
                        catch (Exception ex)
                        {
                            errors.Add($"Rollback of '{entry.DestPath}' failed: {ex.Message}");
                        }
                    }
                    if (errors.Count == 0)
                        Delete(journalPath);
                }
            }

            // Orphaned backups/stage files without (or beyond) the journal:
            // left by pre-journal versions or an incomplete in-process
            // rollback. A .bak next to an existing destination means the
            // install that created it never finished cleaning up; restoring
            // it returns that file to the pre-update version, which is the
            // only consistent state reachable without a journal.
            foreach (string orphan in EnumerateOrphans(moduleDir))
            {
                if (journalBackups.Contains(orphan))
                    continue; // handled (or reported) via the journal above
                try
                {
                    string fullModuleRoot = Path.GetFullPath(moduleDir);
                    if (!fullModuleRoot.EndsWith(Path.DirectorySeparatorChar))
                        fullModuleRoot += Path.DirectorySeparatorChar;
                    EnsureNoLinkedDirectoryComponents(fullModuleRoot, orphan,
                        Path.GetRelativePath(fullModuleRoot, orphan));
                    if (orphan.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                    {
                        string destPath = orphan[..orphan.LastIndexOf(".wcs2upd_", StringComparison.Ordinal)];
                        File.Move(orphan, destPath, overwrite: true);
                        FsyncDirectory(Path.GetDirectoryName(destPath));
                        restored++;
                        logger?.LogWarning(
                            "[WCS2] Restored orphaned update backup {Backup} over {Dest}.", orphan, destPath);
                    }
                    else
                    {
                        File.Delete(orphan);
                        cleaned++;
                    }
                }
                catch (Exception ex)
                {
                    errors.Add($"Orphan recovery for '{orphan}' failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Install recovery failed: {ex.Message}");
            logger?.LogError(ex, "[WCS2] Install recovery failed; continuing startup.");
        }

        var result = new RecoveryResult(restored, removed, cleaned, errors);
        if (result.DidAnything || errors.Count > 0)
        {
            logger?.LogWarning(
                "[WCS2] Install recovery: restored {Restored} file(s), removed {Removed} new file(s), " +
                "cleaned {Cleaned} leftover(s), {ErrorCount} error(s). Restart the server if WCS2.dll " +
                "was restored, so the running assembly matches the files on disk.",
                restored, removed, cleaned, errors.Count);
            foreach (string error in errors)
                logger?.LogError("[WCS2] Install recovery error: {Error}", error);
        }
        return result;
    }

    private static int DeleteLeftover(string? path, List<string> errors)
    {
        if (path == null || !File.Exists(path))
            return 0;
        try
        {
            File.Delete(path);
            FsyncDirectory(Path.GetDirectoryName(path));
            return 1;
        }
        catch (Exception ex)
        {
            errors.Add($"Deleting leftover '{path}' failed: {ex.Message}");
            return 0;
        }
    }

    private static IEnumerable<string> EnumerateOrphans(string moduleDir)
    {
        if (!Directory.Exists(moduleDir))
            yield break;

        // Backups only ever sit next to install destinations, which exclude
        // the protected configs/ and data/ trees and the staging directory.
        var pending = new Stack<string>();
        pending.Push(moduleDir);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] files;
            string[] subDirs;
            try
            {
                files = Directory.GetFiles(dir);
                subDirs = Directory.GetDirectories(dir);
            }
            catch
            {
                continue; // unreadable directory: recovery stays best effort
            }

            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (name.Contains(".wcs2upd_", StringComparison.Ordinal) &&
                    (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                     name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
                {
                    yield return file;
                }
            }

            foreach (string subDir in subDirs)
            {
                // Never descend through a linked directory: its .bak files
                // live outside the module, and restoring them would write
                // through the link (the install path refuses such
                // destinations, so no legitimate backup sits behind one).
                if (new DirectoryInfo(subDir).LinkTarget != null)
                    continue;
                string name = Path.GetFileName(subDir);
                bool isTopLevel = string.Equals(
                    Path.GetDirectoryName(subDir), moduleDir, StringComparison.Ordinal);
                if (isTopLevel &&
                    (name.Equals("configs", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("data", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals(".update_tmp", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                pending.Push(subDir);
            }
        }
    }

    /// <summary>fsyncs a file's data and metadata. Best effort.</summary>
    internal static void FsyncFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Flush(flushToDisk: true);
        }
        catch
        {
            // Durability is best effort; a failed fsync must not abort an
            // install that would otherwise succeed.
        }
    }

    /// <summary>
    /// fsyncs a directory so renames/deletions inside it survive power loss.
    /// Linux only (the update asset targets linux-x64); a no-op elsewhere.
    /// Best effort.
    /// </summary>
    internal static void FsyncDirectory(string? dir)
    {
        if (string.IsNullOrEmpty(dir) || !OperatingSystem.IsLinux())
            return;
        try
        {
            byte[] pathBytes = Encoding.UTF8.GetBytes(dir + '\0');
            int fd = Open(pathBytes, ODirectory);
            if (fd < 0)
                return;
            try { Fsync(fd); }
            finally { Close(fd); }
        }
        catch
        {
            // Best effort, see FsyncFile.
        }
    }

    private const int ODirectory = 0x10000; // O_DIRECTORY on Linux (O_RDONLY is 0)

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open(byte[] path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int fd);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int fd);
}
