using CounterStrikeSharp.API.Core;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Interface;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using System.Globalization;

namespace WCS2.Menus;

public sealed partial class WcsMenuService
{
    private void ReturnTo(CCSPlayerController p, IMenu? parent)
    {
        if (parent is PanoramaList list)
        {
            if (list.Reopen != null) list.Reopen();
            else list.Display(p, 30);
        }
        else OpenHome(p);
    }

    private void Confirm(CCSPlayerController p, PanoramaList parent, string title, string target,
        string message, Action<CCSPlayerController> apply)
    {
        var list = Board(p, title, "admin_confirm", parent, "WCS2   /   Review action", parent.Admin);
        Card(list, target, "report", null, message, "red");
        Card(list, "Cancel", "back", a => ReturnTo(a, parent), "Keep current state", "blue");
        Card(list, "Confirm", "next", a =>
        {
            if (!list.Admin || IsWcsAdmin(a)) apply(a);
        }, target, "red");
        list.Display(p, 30);
    }

    private List<CCSPlayerController> Online() => World.Players()
        .Where(x => x != null && World.EntityValid(x) && !World.IsBot(x) && World.Connected(x)).ToList();

    private void AdminHome(CCSPlayerController p, IMenu? prev, bool console)
    {
        if (!IsWcsAdmin(p)) return;
        bool root = Runtime.IsRoot(_updater, p);
        var list = Board(p, "WCS Admin", console ? "admin_console" : "admin_hub", prev,
            $"{Runtime.MapName}   /   {Online().Count} players", true);
        list.Reopen = () => AdminHome(p, prev, console);
        void Players() => Card(list, "Players", "guild", a => Roster(a, list), "Manage individual players", "blue", $"{Online().Count} ONLINE");
        void Event()
        {
            var opt = Card(list, "XP Event", "calendar", root ? a => OpenXpMultiplierMenu(a, list) : null,
                root ? _progression.XpMultiplier.FormatStatus(DateTimeOffset.UtcNow) : "Root only", "gold");
            if (root) list.BeforeRender = () => list.Details[opt] = _progression.XpMultiplier.FormatStatus(DateTimeOffset.UtcNow);
        }
        void Settings() => Card(list, "Server Settings", "settings", a => OpenAdminSettingsMenu(a, list), "Models, sounds and damage");
        void Updates() => Card(list, "Updates", "refresh", root ? a => OpenUpdatesMenu(a, list) : null, root ? "Check stable release" : "Root only");
        void Configs() => Card(list, "Configs", "report", root ? a => OpenSyncDefaultConfigsMenu(a, list) : null, root ? "Validate and sync" : "Root only");
        void Maintenance() => Card(list, "Maintenance", "map", a => MaintenanceBoard(a, list), "Backup, Workshop & reload");
        if (console) { Updates(); Configs(); Settings(); Maintenance(); Players(); Event(); }
        else { Players(); Event(); Settings(); Updates(); Configs(); Maintenance(); }
        list.Display(p, AdminMenuTime);
    }

    private void MaintenanceBoard(CCSPlayerController p, PanoramaList prev)
    {
        if (!IsWcsAdmin(p)) return;
        var list = Board(p, "Maintenance", "admin_backup", prev, "WCS2   /   Server tools", true);
        bool root = Runtime.IsRoot(_updater, p);
        ItemOption? backup = null;
        backup = Card(list, "SQLite Backup", "bank", root ? a => StartAdminDbBackup(a, backup!) : null,
            root ? "Create a database copy" : "Root only", "blue");
        backup.PostSelectAction = PostSelectAction.Nothing;
        Card(list, "Database Management", "bank", root ? a => OpenDatabaseMenu(a, list) : null,
            root ? "Check, verify or restore" : "Root only");
        Card(list, "Performance Profiler", "stats", root ? a => OpenProfiler(a, list) : null,
            root ? "Inspect slow ticks and SQLite" : "Root only");
        Card(list, "Validate Configs", "report", a => { if (IsWcsAdmin(a)) _validateConfigs(a); }, "Dry run");
        Card(list, "Workshop", "map", a => OpenWorkshopDownloads(a, list), "Download settings");
        Card(list, "Reload WCS Mod", "refresh", a => Confirm(a, list, "Reload WCS Mod?", "WCS2", "Reload server configuration", q =>
        {
            if (!IsWcsAdmin(q)) return;
            _reloadWcs(q);
            AdminHome(q, prev.PrevMenu, true);
        }), "Review reload", "gold");
        list.Display(p, AdminMenuTime);
    }

    private void Roster(CCSPlayerController p, PanoramaList prev)
    {
        if (!IsWcsAdmin(p)) return;
        var players = Online();
        var list = Board(p, "Online Players", "admin_roster", prev, "WCS2   /   Select a player", true);
        list.Reopen = () => Roster(p, prev);
        for (int i = 0; i < Math.Max(1, players.Count); i += 5)
        {
            foreach (var target in players.Skip(i).Take(5))
            {
                var s = _progression.GetTypedSession(target);
                var r = s == null ? null : _registry.GetRace(s.CurrentRaceKey);
                int slot = World.Slot(target);
                ulong id = World.SteamId(target);
                Card(list, World.Name(target), r == null ? "info" : RaceIconClass(r, 2)!,
                    a => OpenAdminPlayerActions(a, slot, id, list), r?.Name ?? "Loading", badge: $"LVL {s?.RaceLevel ?? 0}");
            }
            Card(list, "All Online Players", "guild", a => OpenAdminAllPlayersActions(a, list),
                "Review group rewards", "gold", $"{players.Count} ONLINE");
        }
        list.Display(p, AdminMenuTime);
    }

    private void PlayerBoard(CCSPlayerController p, CCSPlayerController target, PanoramaList list,
        int slot, ulong id)
    {
        var options = list.ItemOptions.ToArray();
        list.ItemOptions.Clear();
        var s = _progression.GetTypedSession(target);
        var race = s == null ? null : _registry.GetRace(s.CurrentRaceKey);
        string name = World.Name(target);
        list.Layout = "admin_player";
        list.Context = "WCS2   /   One player selected";
        list.Title = "Player Actions";
        list.Admin = true;
        list.Reopen = () => OpenAdminPlayerActions(p, slot, id, list.PrevMenu);
        void Group(CCSPlayerController a, string title, params int[] indices)
        {
            if (!IsWcsAdmin(a) || ResolveVerifiedTarget(slot, id, false) == null) return;
            var group = Board(a, title, "tiles", list, name, true);
            foreach (int i in indices)
            {
                group.ItemOptions.Add(options[i]);
                group.ShopIcons[options[i]] = i < 3 ? "ui_icon_progress" : "ui_icon_bank";
            }
            group.Display(a, AdminMenuTime);
        }
        Card(list, name, race == null ? "info" : RaceIconClass(race, 2)!, null, $"{race?.Name} · Lv. {s?.RaceLevel}", "blue");
        Card(list, "Change Race", "next", a => OpenAdminForceRaceMenu(a, slot, id, list), "Choose a new race");
        Card(list, "XP & Levels", "progress", a => Group(a, "XP & Levels", 0, 1, 2), "Grant progression");
        Card(list, "Bank & Money", "bank", a => Group(a, "Bank & Money", 4, 5, 8, 9, 10, 11), "Grant bank levels or cash");
        void Review(string label, string icon, int i, string tone) =>
            Card(list, label, icon, a => Confirm(a, list, label + "?", name, options[i].Text, q =>
            {
                options[i].OnSelect?.Invoke(q, options[i]);
                if (ResolveVerifiedTarget(slot, id, false) != null) OpenAdminPlayerActions(q, slot, id, list.PrevMenu);
            }), "Review action", tone);
        Review("Reset Skills", "refresh", 7, "gold");
        Review("Take 1 Level", "rank", 3, "red");
        list.Display(p, AdminMenuTime);
    }

    private static void Decorate(PanoramaList list, string layout, params string[] icons)
    {
        list.Layout = layout;
        for (int i = 0; i < list.ItemOptions.Count; i++)
            list.ShopIcons[list.ItemOptions[i]] = "ui_icon_" + icons[i % icons.Length];
    }

    private void AdminLayout(CCSPlayerController p, BaseMenu menu, string layout, params string[] icons)
    {
        if (menu is not PanoramaList list || !Rich(p)) return;
        if (layout == "admin_confirm")
        {
            var cancel = list.ItemOptions.Single(o => o.Text == "Cancel");
            list.ItemOptions.Remove(cancel);
            list.ItemOptions.Insert(0, cancel);
            var prompt = Card(list, list.Title, "report", null, "Review this action before continuing", "red");
            list.ItemOptions.Remove(prompt);
            list.ItemOptions.Insert(0, prompt);
            list.Cards[cancel] = new("blue");
            list.Cards[list.ItemOptions[2]] = new("red");
        }
        Decorate(list, layout, icons);
    }
}
