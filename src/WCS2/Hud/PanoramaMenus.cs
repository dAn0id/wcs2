using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;
using CS2MenuManager.API.Class;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Menus;
using WCS2.Skills;

namespace WCS2.Hud;

internal sealed class MenuHealth
{
    private readonly HashSet<int> _failed = new();
    public bool Available(int slot) => !_failed.Contains(slot);
    public void Fail(int slot) => _failed.Add(slot);
    public void Forget(int slot) => _failed.Remove(slot);
    public void Reset() => _failed.Clear();
}

internal sealed partial class PanoramaMenus(SkillHud hud, ProgressionService progression, RaceRegistry registry,
    WcsMenuService menus, ILogger log, Action refreshHud) : IDisposable
{
    internal const string Layout = "panorama/layout/custom_game/wcs2_spend.xml";
    private readonly MenuHealth _health = new();
    public bool Available(int slot) => _health.Available(slot);

    private void Fail(CCSPlayerController p, string reason)
    {
        _health.Fail(p.Slot);
        Close(p);
        log.LogWarning("Classic menu fallback for slot {Slot}: {Reason}", p.Slot, reason);
    }

    private void Fallback(CCSPlayerController p, View view, string reason)
    {
        Fail(p, reason);
        if (view.List != null) menus.ShowClassicList(p, view.List);
        else if (view.Main) menus.OpenMainMenu(p);
        else menus.OpenSpendSkillsMenu(p);
    }

    private const int Size = 4;
    private readonly Dictionary<(int Slot, int Row), string> _icons = new();
    private sealed class View(PlayerSession session, RaceDefinition race)
    {
        public readonly PlayerSession Session = session;
        public readonly RaceDefinition Race = race;
        public bool Main;
        public float PreviewUntil;
        public PanoramaList? List;
        public string Window => List != null ? "listWindow" : Main ? "mainWindow" : "spWindow";
        public int Page;
        public float Deadline = Server.CurrentTime + 30;
        public float NextClick;
        public int Points = -1;
        public int Level = -1;
        public int[] Ranks = new int[race.Skills.Count];
    }

    private readonly Dictionary<int, View> _views = new();
    private CCSCustomHudLayout? _layout;
    public bool Ready => _layout is { IsValid: true };
    internal const float PreviewSeconds = 1.5f;
    internal static bool PreviewVisible(bool main, float deadline, float now) => main && now < deadline;
    public bool Previewing(int slot) => _views.TryGetValue(slot, out var view) &&
        PreviewVisible(view.Main, view.PreviewUntil, Server.CurrentTime);

    public bool IsOpen(int slot) => _views.ContainsKey(slot);
    public int OpenCount => _views.Count;
    public int Clicks { get; private set; }
    public int CancelButtons { get; private set; }
    public int CancelCommands { get; private set; }

    internal static bool CancelPressed(PlayerButtons buttons) => (buttons & PlayerButtons.Cancel) != 0;

    // ESC may be consumed locally by CS2. Only react to cancellation delivered by the engine.
    public void PollCancel()
    {
        if (_views.Count == 0) return;
        List<CCSPlayerController>? pending = null;
        foreach (int slot in _views.Keys)
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (player is { IsValid: true } && player.PlayerPawn?.Value is { IsValid: true } &&
                CancelPressed(player.Buttons))
                (pending ??= new()).Add(player);
        }
        if (pending == null) return;
        foreach (var player in pending)
        {
            CancelButtons++;
            Close(player);
        }
    }

    public void CancelCommand(CCSPlayerController? player)
    {
        if (player is not { IsValid: true } || !IsOpen(player.Slot)) return;
        CancelCommands++;
        Close(player);
    }

    internal static string Icon(SkillDefinition skill) => SkillVisual.Resolve(skill).Icon;

    internal static string ActionLabel(int points, int level, int rank, SkillDefinition skill)
        => rank >= skill.MaxLevel ? "Max" : level < skill.RequiredLevel ? $"Lvl {skill.RequiredLevel}"
            : points <= 0 ? "No Points" : "+ 1";

    internal static int SkillIndex(string button, int page, int count)
    {
        if (page < 0 || count <= 0 || page > (count - 1) / Size ||
            button.Length != 6 || !button.StartsWith("spAdd", StringComparison.Ordinal)
            || button[5] is < '0' or > '3') return -1;
        int idx = page * Size + (button[5] - '0');
        return idx < count ? idx : -1;
    }

    public void Start()
    {
        if (Ready) return;
        _layout = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")
            ?? throw new InvalidOperationException("No spend layout entity");
        _layout.StrLayout = Layout;
        _layout.DispatchSpawn();
    }

    public bool Open(CCSPlayerController p) => OpenScreen(p, false);
    public bool OpenMain(CCSPlayerController p) => OpenScreen(p, true);

    private bool OpenScreen(CCSPlayerController p, bool main, PanoramaList? list = null)
    {
        if (!p.IsValid || p.IsBot || !menus.UsesPanorama(p)) return false;
        if (_views.TryGetValue(p.Slot, out var existing))
        {
            Close(p);
            if (!Available(p.Slot)) return false;
            if (existing.List == null && list == null && existing.Main == main) return true;
        }
        if (progression.GetTypedSession(p) is not { IsLoaded: true } s ||
            registry.GetRace(s.CurrentRaceKey) is not { } race || (list == null && !main && race.Skills.Count == 0)) return false;
        try
        {
            MenuManager.CloseActiveMenu(p);
            Start();
            var view = _views[p.Slot] = new(s, race) { Main = main, List = list, Deadline = list?.Admin == true ? float.PositiveInfinity : Server.CurrentTime + 30, NextClick = Server.CurrentTime + 0.18f };
            Render(p, view);
            _layout!.SetHasClassForPlayer(p, view.Window, "shown", true);
            _layout!.SetInputCaptureEnabled(p, true);
            if (!_layout!.IsInputCaptureEnabled(p)) throw new InvalidOperationException("Menu input capture failed");
            return true;
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Unable to open Panorama skill menu");
            Fail(p, "open failed");
            return false;
        }
    }

    private bool Current(CCSPlayerController p, View view)
        => (view.List?.Admin != true || menus.IsWcsAdmin(p)) && Server.CurrentTime < view.Deadline && view.Session.IsLoaded &&
           ReferenceEquals(progression.GetTypedSession(p), view.Session) &&
           ReferenceEquals(registry.GetRace(view.Session.CurrentRaceKey), view.Race) &&
           view.Ranks.Length == view.Race.Skills.Count && MenuManager.GetActiveMenu(p) == null;

    public void Tick()
    {
        if (_views.Count == 0) return;
        foreach (int slot in _views.Keys.ToArray())
        {
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p is not { IsValid: true }) { Forget(slot); continue; }
            try
            {
                var v = _views[slot];
                if (!Current(p, v)) { Close(p); continue; }
                if (!Ready || !_layout!.IsInputCaptureEnabled(p))
                {
                    Fallback(p, v, Ready ? "input capture lost" : "layout lost");
                    continue;
                }
                if (v.List != null) { RenderList(p, v.List); continue; }
                if (v.Level != v.Session.RaceLevel || v.Points != v.Session.UnusedPoints ||
                    v.Race.Skills.Where((skill, i) => v.Ranks[i] != v.Session.GetSkillLevel(skill.Key)).Any())
                    Render(p, v);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Menu refresh failed");
                if (_views.TryGetValue(slot, out var failed)) Fallback(p, failed, "refresh failed");
            }
        }
    }

    public void Click(CCSPlayerController p, CCSCustomHudLayout layout, string button)
    {
        if (!p.IsValid || !Ready || !layout.IsValid || layout.Index != _layout!.Index ||
            !_views.TryGetValue(p.Slot, out var v)) return;
        try
        {
            if (!Current(p, v) || button == (v.List != null ? "listClose" : v.Main ? "mainClose" : "spClose")) { Close(p); return; }
            if (Server.CurrentTime < v.NextClick) return;
            v.NextClick = Server.CurrentTime + 0.18f;
            if (v.List?.Admin != true) v.Deadline = Server.CurrentTime + 30;
            Clicks++;
            if (v.List != null) { ListClick(p, v.List, button); return; }
            if (v.Main) { MainClick(p, v, button); return; }
            if (button == "spHome") { OpenMain(p); return; }
            var s = v.Session;
            int count = v.Race.Skills.Count;
            switch (button)
            {
                case "spClassic": Close(p); menus.OpenSettingsMenu(p); return;
                case "spRefund":
                    if (v.Race.Skills.Any(sk => s.GetSkillLevel(sk.Key) > 0))
                    { Close(p); menus.OpenRefundSkillMenu(p); }
                    return;
                case "spNext": v.Page = Math.Min(v.Page + 1, (count - 1) / Size); break;
                case "spPrev": v.Page = Math.Max(0, v.Page - 1); break;
                case "spAll":
                    if (s.UnusedPoints >= 2)
                    {
                        int spent = progression.SpendAllSkillsEvenly(p, out var summary);
                        p.PrintToChat($"[WCS2] {spent} pts: {summary}");
                    }
                    break;
                default:
                    int index = SkillIndex(button, v.Page, count);
                    if (index < 0) return;
                    var skill = v.Race.Skills[index];
                    if (s.UnusedPoints > 0 && s.RaceLevel >= skill.RequiredLevel && s.GetSkillLevel(skill.Key) < skill.MaxLevel)
                    {
                        progression.TrySpendSkill(p, skill.Key, out var feedback);
                        p.PrintToChat(feedback);
                    }
                    break;
            }
            if (Current(p, v)) Render(p, v); else Close(p);
        }
        catch (Exception ex) { log.LogError(ex, "Skill menu click failed"); Fail(p, "click failed"); menus.OpenMainMenu(p); }
    }

    private void MainClick(CCSPlayerController p, View view, string button)
    {
        if (button == "mainAnchor")
        {
            hud.ToggleAnchor(p.SteamID);
            view.PreviewUntil = Server.CurrentTime + PreviewSeconds;
            refreshHud();
            Render(p, view);
            return;
        }
        if (!button.StartsWith("main", StringComparison.Ordinal)) return;
        Close(p);
        switch (button)
        {
            case "mainSpend": if (!Open(p)) menus.OpenSpendSkillsMenu(p); break;
            case "mainRaceChange": menus.OpenChangeRaceCategories(p); break;
            case "mainSkills": menus.PrintMySkills(p); break;
            case "mainReset": progression.ResetSkills(p); break;
            case "mainPrestige": menus.OpenPrestigeMenu(p); break;
            case "mainRaceInfo": menus.OpenRaceInfoCategories(p); break;
            case "mainShop": menus.OpenShopMenu(p); break;
            case "mainBank": menus.OpenLevelBankMenu(p); break;
            case "mainRank": menus.ShowMyRank(p); break;
            case "mainTop": menus.ShowTopPlayers(p); break;
            case "mainPlayers": menus.OpenPlayerInfoMenu(p); break;
            case "mainSettings": menus.OpenSettingsMenu(p); break;
            case "mainHelp": menus.PrintHelp(p); break;
            case "mainAdmin" when menus.IsWcsAdmin(p): menus.OpenAdminMenu(p); break;
        }
    }

    private void Render(CCSPlayerController p, View v)
    {
        void Text(string id, string value) => _layout!.SetDialogVariableStringForPlayer(p, id, "text", value);
        void Flag(string id, string name, bool on) => _layout!.SetHasClassForPlayer(p, id, name, on);
        if (v.List != null) { RenderList(p, v.List); return; }
        var s = v.Session;
        var skills = v.Race.Skills;
        v.Level = s.RaceLevel;
        v.Points = s.UnusedPoints;
        for (int i = 0; i < skills.Count; i++) v.Ranks[i] = s.GetSkillLevel(skills[i].Key);
        Text("spRace", $"{v.Race.Name}   /   Level {v.Level}");
        Text("spPoints", $"{v.Points} Skill Point{(v.Points == 1 ? "" : "s")}");
        if (v.Main)
        {
            var badge = s.CurrentRacePrestige > 0 ? $" \u2605{s.CurrentRacePrestige}" : "";
            Text("mainRace", $"{v.Race.Name}{badge}   /   Level {v.Level}");
            Text("mainPoints", $"{v.Points} Available");
            Text("titleBank", $"Level Bank ({s.BankLevel})");
            Text("titlePrestige", progression.CanPrestigeCurrentRace(p, out _, out _, out _, out _) ? "Prestige Ready" : "Prestige Race");
            Text("anchorLabel", hud.Centered(p.SteamID) ? "HUD: Bottom Center" : "HUD: Bottom Right");
            Flag("mainAdmin", "absent", !menus.IsWcsAdmin(p));
            return;
        }
        int pages = (skills.Count + Size - 1) / Size;
        Flag("spPages", "absent", pages == 1);
        Text("spPage", $"{v.Page + 1} / {pages}");
        Flag("spPrev", "blocked", v.Page == 0);
        Flag("spNext", "blocked", v.Page + 1 == pages);
        Flag("spAll", "blocked", v.Points < 2);
        Flag("spRefund", "blocked", !v.Ranks.Any(rank => rank > 0));
        for (int row = 0; row < Size; row++)
        {
            int index = v.Page * Size + row;
            Flag($"spRow{row}", "absent", index >= skills.Count);
            if (index >= skills.Count) continue;
            var sk = skills[index];
            string icon = Icon(sk);
            var key = (p.Slot, row);
            if (_icons.TryGetValue(key, out string? previous) && previous != icon)
                Flag($"spArt{row}", previous, false);
            Flag($"spArt{row}", icon, true);
            _icons[key] = icon;
            Flag($"spRow{row}", "ultimate", sk.Trigger == SkillTrigger.PlayerUltimate);
            Text($"spName{row}", sk.Name);
            Text($"spDesc{row}", sk.Description);
            Text($"spRank{row}", $"{v.Ranks[index]} / {sk.MaxLevel}");
            string label = ActionLabel(v.Points, v.Level, v.Ranks[index], sk);
            Text($"spCost{row}", label);
            Flag($"spAdd{row}", "blocked", label != "+ 1");
        }
    }

    public void Close(CCSPlayerController p)
    {
        if (!_views.Remove(p.Slot, out var view) || !Ready || !p.IsValid) return;
        try { _layout!.SetInputCaptureEnabled(p, false); }
        catch (Exception ex) { _health.Fail(p.Slot); log.LogError(ex, "Cannot release menu cursor"); }
        try { _layout!.SetHasClassForPlayer(p, view.Window, "shown", false); }
        catch (Exception ex) { _health.Fail(p.Slot); log.LogError(ex, "Cannot hide menu"); }
    }

    public void Forget(int slot)
    {
        if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p) { hud.Disconnect(p.SteamID); Close(p); }
        _views.Remove(slot);
        _health.Forget(slot);
    }

    // CS2 clears dialog-variable bindings on slot reuse. Recreate when no cursor is captured.
    public void ResetIfIdle()
    {
        if (_views.Count == 0) RemoveLayout();
    }
    public void Dispose()
    {
        foreach (int slot in _views.Keys.ToArray())
            if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p) Close(p);
        _views.Clear();
        _health.Reset();
        RemoveLayout();
    }

    private void RemoveLayout()
    {
        _icons.Clear();
        if (Ready) _layout!.Remove();
        _layout = null;
    }
}
