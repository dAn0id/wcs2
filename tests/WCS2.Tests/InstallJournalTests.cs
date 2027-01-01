using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// H6: an update install interrupted by a kill or power loss must not leave a
// silent mix of old and new files. The install journal records the full plan
// before the first rename; startup recovery rolls a partial install back,
// cleans up after a committed one, and restores orphaned .bak files.
public sealed class InstallJournalTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-journal-" + Guid.NewGuid().ToString("N"));
    private readonly string _srcDir;
    private readonly string _moduleDir;

    public InstallJournalTests()
    {
        _srcDir = Path.Combine(_root, "src");
        _moduleDir = Path.Combine(_root, "module");
        Directory.CreateDirectory(_srcDir);
        Directory.CreateDirectory(_moduleDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private string Src(string name, string content)
    {
        string path = Path.Combine(_srcDir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Dest(string name, string? content)
    {
        string path = Path.Combine(_moduleDir, name);
        if (content != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return path;
    }

    private string JournalPath => InstallJournal.JournalPath(_moduleDir);

    private void AssertNoLeftovers()
    {
        string[] leftovers = Directory.EnumerateFiles(_moduleDir, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains(".wcs2upd_", StringComparison.Ordinal)
                     || f.EndsWith(InstallJournal.JournalFileName, StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(leftovers);
    }

    [Fact]
    public void Journal_BeginWriteReadAndCommitRoundtrip()
    {
        string existing = Dest("WCS2.dll", "old");
        string created = Dest("new.txt", null);

        var journal = InstallJournal.Begin(JournalPath, new[]
        {
            (existing, true),
            (created, false),
        });

        Assert.True(File.Exists(JournalPath));
        var read = InstallJournal.TryRead(JournalPath);
        Assert.NotNull(read);
        Assert.Equal(InstallJournal.StateInstalling, read.State);
        Assert.Equal(journal.Id, read.Id);
        Assert.Equal(2, read.Entries.Count);
        Assert.Equal(existing, read.Entries[0].DestPath);
        Assert.Equal(InstallJournal.BackupPathFor(existing, journal.Id), read.Entries[0].BackupPath);
        Assert.Equal(InstallJournal.StagePathFor(existing, journal.Id), read.Entries[0].StagePath);
        Assert.Null(read.Entries[1].BackupPath);

        // A second install must not start on top of an unrecovered journal.
        Assert.Throws<IOException>(() =>
            InstallJournal.Begin(JournalPath, new[] { (existing, true) }));

        InstallJournal.MarkCommitted(JournalPath, journal);
        Assert.Equal(InstallJournal.StateCommitted, InstallJournal.TryRead(JournalPath)!.State);
    }

    [Fact]
    public void Apply_SuccessLeavesNoJournalOrBackups()
    {
        string existing = Dest("WCS2.dll", "old-dll");

        int count = UpdateService.ApplyFilesWithRollback(
            new[] { (Src("WCS2.dll", "new-dll"), existing) },
            journalPath: JournalPath);

        Assert.Equal(1, count);
        Assert.Equal("new-dll", File.ReadAllText(existing));
        AssertNoLeftovers();
    }

    [Fact]
    public void Apply_RefusesToStartWhileJournalExists()
    {
        string existing = Dest("WCS2.dll", "old-dll");
        InstallJournal.Begin(JournalPath, new[] { (existing, true) });

        Assert.Throws<IOException>(() => UpdateService.ApplyFilesWithRollback(
            new[] { (Src("WCS2.dll", "new-dll"), existing) },
            journalPath: JournalPath));
        Assert.Equal("old-dll", File.ReadAllText(existing));
    }

    [Fact]
    public void CrashMidInstall_RecoveryRollsBackToPreviousVersion()
    {
        string dep = Dest("dep.dll", "old-dep");
        string created = Dest("brand-new.dll", null);
        string main = Dest("WCS2.dll", "old-main");

        // Simulated kill after the second of three files landed: no rollback,
        // no cleanup, journal and backups stay exactly as a crash leaves them.
        var crash = Assert.Throws<InvalidOperationException>(() =>
            UpdateService.ApplyFilesWithRollback(new[]
            {
                (Src("dep.dll", "new-dep"), dep),
                (Src("brand-new.dll", "new-file"), created),
                (Src("WCS2.dll", "new-main"), main),
            },
            journalPath: JournalPath,
            simulateCrashAfterFile: applied =>
            {
                if (applied == 2)
                    throw new InvalidOperationException("simulated kill");
            }));
        Assert.Equal("simulated kill", crash.Message);

        // The version mix a crash used to leave behind silently:
        Assert.Equal("new-dep", File.ReadAllText(dep));
        Assert.True(File.Exists(created));
        Assert.Equal("old-main", File.ReadAllText(main));
        Assert.True(File.Exists(JournalPath));

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Restored);
        Assert.Equal(1, result.RemovedNewFiles);
        Assert.Equal("old-dep", File.ReadAllText(dep));
        Assert.False(File.Exists(created));
        Assert.Equal("old-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void CrashAfterLastFileBeforeCommit_RecoveryStillRollsBack()
    {
        string dep = Dest("dep.dll", "old-dep");
        string main = Dest("WCS2.dll", "old-main");

        Assert.Throws<InvalidOperationException>(() =>
            UpdateService.ApplyFilesWithRollback(new[]
            {
                (Src("dep.dll", "new-dep"), dep),
                (Src("WCS2.dll", "new-main"), main),
            },
            journalPath: JournalPath,
            simulateCrashAfterFile: applied =>
            {
                if (applied == 2)
                    throw new InvalidOperationException("simulated kill");
            }));

        Assert.Equal("new-main", File.ReadAllText(main));

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Restored);
        Assert.Equal("old-dep", File.ReadAllText(dep));
        Assert.Equal("old-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void CrashBetweenBackupAndStageMove_RecoveryRestoresMissingDestination()
    {
        // The narrow window from the audit: destination already renamed to
        // .bak, replacement not yet renamed in, so WCS2.dll is missing.
        string main = Dest("WCS2.dll", "old-main");
        var journal = InstallJournal.Begin(JournalPath, new[] { (main, true) });
        File.Move(main, journal.Entries[0].BackupPath!);
        File.WriteAllText(journal.Entries[0].StagePath, "new-main");
        Assert.False(File.Exists(main));

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Restored);
        Assert.Equal("old-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void CrashBetweenBackupCopyAndAtomicReplace_DestinationNeverMissing()
    {
        // The exact boundary Daniel flagged: backup created, staged file not
        // yet renamed in. The backup is a copy and the replace is one atomic
        // rename, so WCS2.dll must still be the original -- the plugin can
        // load and journal recovery can run.
        string main = Dest("WCS2.dll", "old-main");

        var crash = Assert.Throws<InvalidOperationException>(() =>
            UpdateService.ApplyFilesWithRollback(new[]
            {
                (Src("WCS2.dll", "new-main"), main),
            },
            journalPath: JournalPath,
            simulateCrashBeforeReplace: file =>
            {
                Assert.Equal(1, file);
                // At the boundary itself the destination is present and old,
                // and the durable backup copy already exists next to it.
                Assert.Equal("old-main", File.ReadAllText(main));
                var journal = InstallJournal.TryRead(JournalPath)!;
                Assert.Equal("old-main", File.ReadAllText(journal.Entries[0].BackupPath!));
                throw new InvalidOperationException("simulated kill");
            }));
        Assert.Equal("simulated kill", crash.Message);
        Assert.Equal("old-main", File.ReadAllText(main));
        Assert.True(File.Exists(JournalPath));

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Restored);
        Assert.Equal("old-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void Recover_ReusedPidWithDifferentStartTime_StillRecovers()
    {
        // The installing process died and this process reused its PID: same
        // PID, different start time. Recovery must not mistake the journal
        // for an install still running in this process.
        string main = Dest("WCS2.dll", "new-main");
        long ownStart = InstallJournal.OwnProcessStartUtcTicks();
        var journal = InstallJournal.Begin(JournalPath, new[] { (main, true) },
            processId: Environment.ProcessId,
            processStartUtcTicks: ownStart - TimeSpan.TicksPerHour);
        File.WriteAllText(journal.Entries[0].BackupPath!, "old-main");

        var result = InstallJournal.Recover(_moduleDir, logger: null);

        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Restored);
        Assert.Equal("old-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void Recover_RefusesRestoreThroughSymlinkedSubdirectory()
    {
        // Destination check from #144 on the recovery path: the subdirectory
        // was swapped for a link after the crash, so restoring would write
        // outside the module. Refuse, keep the journal, touch nothing.
        string sub = Path.Combine(_moduleDir, "sub");
        Directory.CreateDirectory(sub);
        string dest = Path.Combine(sub, "dep.dll");
        File.WriteAllText(dest, "new-dep");
        var journal = InstallJournal.Begin(JournalPath, new[] { (dest, true) });
        File.WriteAllText(journal.Entries[0].BackupPath!, "old-dep");

        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "dep.dll"), "outside-dep");
        File.WriteAllText(Path.Combine(outside, Path.GetFileName(journal.Entries[0].BackupPath!)), "outside-bak");
        string orphanBak = Path.Combine(outside, "other.dll.wcs2upd_0123456789abcdef.bak");
        File.WriteAllText(orphanBak, "outside-orphan");
        Directory.Delete(sub, recursive: true);
        Directory.CreateSymbolicLink(sub, outside);

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.NotEmpty(result.Errors);
        Assert.Equal(0, result.Restored);
        Assert.Equal("outside-dep", File.ReadAllText(Path.Combine(outside, "dep.dll")));
        Assert.True(File.Exists(orphanBak)); // orphan scan must not descend through the link
        Assert.True(File.Exists(JournalPath)); // kept for the next start / manual repair
    }

    [Fact]
    public void Rollback_RefusesRestoreThroughSymlinkedSubdirectory()
    {
        // Same check on the in-process rollback: the first file landed in
        // sub/, then sub/ is swapped for a link and the second file fails.
        // Rolling the first file back through the link would write outside
        // the module, so it must refuse and keep backup + journal.
        string sub = Path.Combine(_moduleDir, "sub");
        Directory.CreateDirectory(sub);
        string dest = Path.Combine(sub, "dep.dll");
        File.WriteAllText(dest, "old-dep");
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "dep.dll"), "outside-dep");
        string moduleRoot = _moduleDir + Path.DirectorySeparatorChar;

        var ex = Assert.Throws<AggregateException>(() =>
            UpdateService.ApplyFilesWithRollback(new[]
            {
                (Src("dep.dll", "new-dep"), dest),
                (Path.Combine(_srcDir, "missing.dll"), Dest("WCS2.dll", "old-main")),
            },
            fullModuleRoot: moduleRoot,
            journalPath: JournalPath,
            simulateCrashAfterFile: applied =>
            {
                if (applied != 1)
                    return;
                // Swap the real directory (with the landed file and its
                // backup) aside and put a link in its place. No throw: the
                // install continues and fails on the missing second source.
                Directory.Move(sub, sub + "-real");
                Directory.CreateSymbolicLink(sub, outside);
            }));

        Assert.Contains(ex.InnerExceptions, e => e.Message.Contains("Rollback of"));
        Assert.Equal("outside-dep", File.ReadAllText(Path.Combine(outside, "dep.dll")));
        Assert.True(File.Exists(JournalPath));
        Assert.True(Directory.EnumerateFiles(sub + "-real", "*.bak").Any());
    }

    [Fact]
    public void CommittedJournal_RecoveryCleansBackupsAndKeepsNewFiles()
    {
        string main = Dest("WCS2.dll", "new-main");
        var journal = InstallJournal.Begin(JournalPath, new[] { (main, true) });
        File.WriteAllText(journal.Entries[0].BackupPath!, "old-main");
        InstallJournal.MarkCommitted(JournalPath, journal);

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(0, result.Restored);
        Assert.Equal("new-main", File.ReadAllText(main));
        AssertNoLeftovers();
    }

    [Fact]
    public void OrphanBackupsWithoutJournal_AreRestoredAndStageFilesDeleted()
    {
        // Leftovers from a pre-journal version: one destination replaced, one
        // missing entirely, plus a stage file that never landed.
        string replaced = Dest("dep.dll", "new-dep");
        File.WriteAllText(replaced + ".wcs2upd_0123456789abcdef.bak", "old-dep");
        string missing = Dest("WCS2.dll", null);
        File.WriteAllText(missing + ".wcs2upd_0123456789abcdef.bak", "old-main");
        string stage = Dest("other.dll.wcs2upd_0123456789abcdef.tmp", "staged");
        // Protected trees are never install destinations; leave them alone.
        string inData = Dest(Path.Combine("data", "keep.dll.wcs2upd_0123456789abcdef.bak"), "user-data");

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Restored);
        Assert.Equal("old-dep", File.ReadAllText(replaced));
        Assert.Equal("old-main", File.ReadAllText(missing));
        Assert.False(File.Exists(stage));
        Assert.True(File.Exists(inData));
    }

    [Fact]
    public void CorruptJournal_FallsBackToOrphanRecoveryAndKeepsJournalAside()
    {
        string main = Dest("WCS2.dll", "new-main");
        File.WriteAllText(main + ".wcs2upd_0123456789abcdef.bak", "old-main");
        File.WriteAllText(JournalPath, "{ this is not json");

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.NotEmpty(result.Errors);
        Assert.Equal(1, result.Restored);
        Assert.Equal("old-main", File.ReadAllText(main));
        Assert.False(File.Exists(JournalPath));
        Assert.True(File.Exists(JournalPath + ".corrupt"));
    }

    [Fact]
    public void MissingDestinationAndBackup_KeepsJournalForNextStart()
    {
        string main = Dest("WCS2.dll", null);
        InstallJournal.Begin(JournalPath, new[] { (main, true) });

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.NotEmpty(result.Errors);
        Assert.True(File.Exists(JournalPath));
    }

    [Fact]
    public void Recover_SkipsInstallStillRunningInThisProcess()
    {
        // Hot reload mid-update: the journal belongs to the install this
        // process is still applying, so recovery must not touch anything.
        string main = Dest("WCS2.dll", "new-main");
        var journal = InstallJournal.Begin(JournalPath, new[] { (main, true) });
        File.WriteAllText(journal.Entries[0].BackupPath!, "old-main");
        File.WriteAllText(journal.Entries[0].StagePath, "staged");

        var result = InstallJournal.Recover(_moduleDir, logger: null);

        Assert.False(result.DidAnything);
        Assert.Empty(result.Errors);
        Assert.Equal("new-main", File.ReadAllText(main));
        Assert.True(File.Exists(JournalPath));
        Assert.True(File.Exists(journal.Entries[0].BackupPath));
        Assert.True(File.Exists(journal.Entries[0].StagePath));
    }

    [Fact]
    public void Recover_CleanDirectoryIsNoOp()
    {
        Dest("WCS2.dll", "current");

        var result = InstallJournal.Recover(_moduleDir, logger: null, processId: -1);

        Assert.False(result.DidAnything);
        Assert.Empty(result.Errors);
        Assert.Equal("current", File.ReadAllText(Path.Combine(_moduleDir, "WCS2.dll")));
    }
}
