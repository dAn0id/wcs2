using WCS2.Core;
using CounterStrikeSharp.API;
using Microsoft.Extensions.Logging;

namespace WCS2;

public sealed partial class WcsPlugin
{
    private int _scheduledBackupRunning;

    // Session and race data must be captured on the game thread.
    private bool PrepareBackup()
    {
        _progression.SaveAllDirty();
        _raceStats.Flush();
        return !_progression.HasUnsavedPlayers && !_raceStats.HasPendingStats;
    }

    private void SaveAndCheckBackupTimer()
    {
        if (!PrepareBackup()) return;
        int hours = _config.DatabaseBackupIntervalHours;
        if (hours == 0 || _repo.IsDegraded || Interlocked.Exchange(ref _scheduledBackupRunning, 1) != 0) return;
        int keep = _config.DatabaseBackupKeep;
        _ = Task.Run(async () =>
        {
            try
            {
                await _repo.BackupIfDueAsync(keep, hours, DateTime.UtcNow);
            }
            catch (Exception ex) { _log.LogError(ex, "[WCS2] Scheduled backup failed."); }
            finally { Interlocked.Exchange(ref _scheduledBackupRunning, 0); }
        });
    }

    private async Task BackupBeforeUpdateAsync()
    {
        var ready = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Server.NextWorldUpdate(() =>
        {
            try
            {
                if (_unloaded || _repo.RestorePending || !PrepareBackup())
                    throw new InvalidOperationException("Update blocked by a pending restore, shutdown or unsaved data.");
                ready.TrySetResult(_config.DatabaseBackupKeep);
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        });
        int keep = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await _repo.CreateBackupAsync(keep);
        if (_unloaded || _repo.RestorePending)
            throw new InvalidOperationException("Update cancelled due to shutdown or a pending database restore.");
    }

    private void RegisterDatabaseCommands()
    {
        foreach (var command in new[] { "status", "check", "backups", "verify", "restore", "cancel_restore" })
        {
            string name = "wcs_db_" + command;
            GuardedAddCommand(name, "SQLite database management (root only)", (p, info) =>
            {
                if (p != null && !_updater.IsRootAdmin(p))
                {
                    _effects.PrintChat(p, PluginReplyLogic.RootAdminDenied("run " + name));
                    return;
                }
                int slot = p?.Slot ?? -1;
                ulong id = p?.SteamID ?? 0;
                void Reply(string msg) => ScheduleCallerReply(slot, id, msg);
                string file = info.ArgCount > 1 ? info.GetArg(1) : "";
                if (command == "restore" && (info.ArgCount != 3 || info.GetArg(2) != "confirm"))
                {
                    Reply("Replaces all progress at next server start. Use wcs_db_restore <filename> confirm");
                    return;
                }
                int keep = _config.DatabaseBackupKeep;
                int hours = _config.DatabaseBackupIntervalHours;
                AuditAdminAction(p, name, 0UL, file);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        switch (command)
                        {
                            case "status":
                                Reply($"SQLite: {(_repo.IsDegraded ? _repo.DegradedReason : "online")}, " +
                                    $"backups={_repo.ListBackups().Count}, keep={keep}, interval={hours}h, restore pending={_repo.RestorePending}");
                                break;
                            case "check":
                                await _repo.CheckDatabaseAsync();
                                Reply("Database integrity and foreign keys OK.");
                                break;
                            case "backups":
                                var names = _repo.ListBackups();
                                Reply($"{names.Count} backup(s), newest first:");
                                foreach (string entry in names) Reply(entry);
                                break;
                            case "cancel_restore":
                                await _repo.CancelRestoreAsync();
                                Reply("No restore pending.");
                                break;
                            default:
                                await _repo.VerifyBackupAsync(file, command == "restore");
                                Reply(command == "restore" ? "Restore staged. Restart the server to apply." : "Backup verified.");
                                break;
                        }
                    }
                    catch (Exception ex) { Reply($"{name} failed: {ex.Message}"); }
                });
            });
        }
    }
}
