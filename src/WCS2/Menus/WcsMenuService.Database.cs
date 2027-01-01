using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Interface;
using WCS2.Data;

namespace WCS2.Menus;

public sealed partial class WcsMenuService
{
    private void OpenDatabaseMenu(CCSPlayerController admin, IMenu parent)
    {
        if (!Runtime.IsRoot(_updater, admin) || _repo is not SqliteWcsRepository db) return;
        var menu = CreateMenu(admin, "Database Management", parent);
        menu.AddItem("Check Database", (p, _) => RunDatabaseAction(p, "db_check", "", db.CheckDatabaseAsync, "Database check OK."));
        if (db.RestorePending)
            menu.AddItem("Cancel Pending Restore", (p, _) =>
                RunDatabaseAction(p, "db_cancel_restore", "", db.CancelRestoreAsync, "Restore cancelled."));
        foreach (string file in db.ListBackups())
        {
            menu.AddItem(file, (p, _) =>
            {
                if (!Runtime.IsRoot(_updater, p)) return;
                var details = CreateMenu(p, file, menu);
                details.AddItem("Verify Backup", (a, _) =>
                    RunDatabaseAction(a, "db_verify", file, () => db.VerifyBackupAsync(file), "Backup verified."));
                details.AddItem("Restore on Server Restart", (a, _) =>
                {
                    if (!Runtime.IsRoot(_updater, a)) return;
                    var confirm = CreateMenu(a, "Replace ALL progress on restart?", details);
                    confirm.AddItem("Cancel", (q, _) => DisplayAdminMenu(details, q));
                    confirm.AddItem("Confirm " + file, (q, _) =>
                        RunDatabaseAction(q, "db_restore", file, () => db.VerifyBackupAsync(file, true), "Restore staged. Restart the server to apply."));
                    DisplayAdminMenu(confirm, a);
                });
                DisplayAdminMenu(details, p);
            });
        }
        DisplayAdminMenu(menu, admin);
    }

    private void RunDatabaseAction(CCSPlayerController admin, string action, string file, Func<Task> work, string success)
    {
        if (!Runtime.IsRoot(_updater, admin)) return;
        int slot = World.Slot(admin);
        ulong id = World.SteamId(admin);
        AuditAdminAction(admin, action, 0UL, file);
        _ = Task.Run(async () =>
        {
            string message;
            try { await work(); message = success; }
            catch (Exception ex) { message = $"Database operation failed: {ex.Message}"; }
            Runtime.NextWorldUpdate(() =>
            {
                var player = World.Find(slot);
                if (player != null && World.EntityValid(player) && World.SteamId(player) == id && Runtime.IsRoot(_updater, player))
                    _effects.PrintChat(player, message);
            });
        });
    }
}
