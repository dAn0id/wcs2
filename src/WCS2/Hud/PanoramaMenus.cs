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

    internal void MarkFailed(int slot) => _health.Fail(slot);

    private void Fail(CCSPlayerController p, string reason)
    {
        MarkFailed(p.Slot);
        Close(p);
        log.LogWarning("Classic menu fallback for slot {Slot}: {Reason}", p.Slot, reason);
    }

    internal enum FallbackTarget { ClassicList, MainMenu, SpendMenu }

    internal static FallbackTarget RouteFallback(bool hasList, bool main)
        => hasList ? FallbackTarget.ClassicList
            : main ? FallbackTarget.MainMenu
            : FallbackTarget.SpendMenu;

    private void Fallback(CCSPlayerController p, View view, string reason)
    {
        Fail(p, reason);
        switch (RouteFallback(view.List != null, view.Main))
        {
            case FallbackTarget.ClassicList: menus.ShowClassicList(p, view.List!); break;
            case FallbackTarget.MainMenu: menus.OpenMainMenu(p); break;
            default: menus.OpenSpendSkillsMenu(p); break;
        }
    }

    private const int Size = 4;
    private readonly Dictionary<(int Slot, int Row), string> _icons = new();
    internal sealed class View(PlayerSession session, RaceDefinition race, float deadline)
    {
        public readonly PlayerSession Session = session;
        public readonly RaceDefinition Race = race;
        public bool Main;
        public float PreviewUntil;
        public PanoramaList? List;
        public string Window => List != null ? "listWindow" : Main ? "mainWindow" : "spWindow";
        public int Page;
        public float Deadline = deadline;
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
        IsPreviewing(view, Server.CurrentTime);

    internal bool Previewing(int slot, float now) => _views.TryGetValue(slot, out var view) &&
        IsPreviewing(view, now);

    internal static bool IsPreviewing(View view, float now)
        => PreviewVisible(view.Main, view.PreviewUntil, now);

    internal void RegisterView(int slot, View view) => _views[slot] = view;

    internal bool TryRemoveView(int slot, out View? view) => _views.Remove(slot, out view);

    internal int[] OpenSlots() => _views.Keys.ToArray();

    internal void ForgetState(int slot)
    {
        _views.Remove(slot);
        _health.Forget(slot);
    }

    internal void ClearState()
    {
        _views.Clear();
        _health.Reset();
    }

    public bool IsOpen(int slot) => _views.ContainsKey(slot);
    public int OpenCount => _views.Count;
    public int Clicks { get; private set; }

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

    internal enum ExistingViewOutcome { Proceed, BlockedByFailure, AlreadyOpen }

    // Reopening the same screen toggles it closed (AlreadyOpen); a close that
    // failed to release the cursor blocks any reopen until the slot is forgotten.
    internal static ExistingViewOutcome ExistingViewAction(
        bool hasExisting, bool availableAfterClose, bool existingHasList, bool hasList,
        bool existingMain, bool main)
    {
        if (!hasExisting) return ExistingViewOutcome.Proceed;
        if (!availableAfterClose) return ExistingViewOutcome.BlockedByFailure;
        return existingHasList == false && !hasList && existingMain == main
            ? ExistingViewOutcome.AlreadyOpen
            : ExistingViewOutcome.Proceed;
    }

    internal static bool CanOpenScreen(
        bool sessionLoaded, bool raceFound, bool hasList, bool main, int skillCount)
        => sessionLoaded && raceFound && (hasList || main || skillCount > 0);

    internal static float OpenDeadline(bool adminList, float now)
        => adminList ? float.PositiveInfinity : now + 30;

    private bool OpenScreen(CCSPlayerController p, bool main, PanoramaList? list = null)
    {
        if (!p.IsValid || p.IsBot || !menus.UsesPanorama(p)) return false;
        bool hasExisting = _views.TryGetValue(p.Slot, out var existing);
        if (hasExisting) Close(p);
        switch (ExistingViewAction(hasExisting, Available(p.Slot),
                    existing?.List != null, list != null, existing?.Main ?? false, main))
        {
            case ExistingViewOutcome.BlockedByFailure: return false;
            case ExistingViewOutcome.AlreadyOpen: return true;
        }
        var s = progression.GetTypedSession(p);
        var race = s == null ? null : registry.GetRace(s.CurrentRaceKey);
        if (!CanOpenScreen(s is { IsLoaded: true }, race != null, list != null, main,
                race?.Skills.Count ?? 0)) return false;
        return Guarded(() =>
        {
            MenuManager.CloseActiveMenu(p);
            Start();
            var view = new View(s!, race!, OpenDeadline(list?.Admin == true, Server.CurrentTime))
                { Main = main, List = list, NextClick = Server.CurrentTime + 0.18f };
            RegisterView(p.Slot, view);
            Render(p, view);
            _layout!.SetHasClassForPlayer(p, view.Window, "shown", true);
            _layout!.SetInputCaptureEnabled(p, true);
            if (!_layout!.IsInputCaptureEnabled(p)) throw new InvalidOperationException("Menu input capture failed");
            return true;
        }, ex =>
        {
            log.LogError(ex, "Unable to open Panorama skill menu");
            Fail(p, "open failed");
        });
    }

    internal static bool Guarded(Func<bool> body, Action<Exception> onError)
    {
        try { return body(); }
        catch (Exception ex) { onError(ex); return false; }
    }

    internal static bool IsViewCurrent(
        bool adminList, bool isAdmin, float now, float deadline, bool sessionLoaded,
        bool sameSession, bool sameRace, int ranksLength, int skillCount, bool hasActiveMenu)
        => (!adminList || isAdmin) && now < deadline && sessionLoaded && sameSession
           && sameRace && ranksLength == skillCount && !hasActiveMenu;

    private bool Current(CCSPlayerController p, View view)
        => IsViewCurrent(view.List?.Admin == true,
            view.List?.Admin == true && menus.IsWcsAdmin(p), Server.CurrentTime,
            view.Deadline, view.Session.IsLoaded,
            ReferenceEquals(progression.GetTypedSession(p), view.Session),
            ReferenceEquals(registry.GetRace(view.Session.CurrentRaceKey), view.Race),
            view.Ranks.Length, view.Race.Skills.Count, MenuManager.GetActiveMenu(p) != null);

    internal enum TickOutcome { Close, FallbackLayoutLost, FallbackCaptureLost, RenderList, Render, Idle }

    internal static TickOutcome TickAction(
        bool current, bool ready, bool inputCapture, bool hasList, bool stateChanged)
    {
        if (!current) return TickOutcome.Close;
        if (!ready) return TickOutcome.FallbackLayoutLost;
        if (!inputCapture) return TickOutcome.FallbackCaptureLost;
        if (hasList) return TickOutcome.RenderList;
        return stateChanged ? TickOutcome.Render : TickOutcome.Idle;
    }

    internal static bool ViewStateChanged(
        int viewLevel, int viewPoints, IReadOnlyList<int> viewRanks,
        PlayerSession session, RaceDefinition race)
        => viewLevel != session.RaceLevel || viewPoints != session.UnusedPoints
           || race.Skills.Where((skill, i) => viewRanks[i] != session.GetSkillLevel(skill.Key)).Any();

    public void Tick()
    {
        if (_views.Count == 0) return;
        foreach (int slot in OpenSlots())
        {
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p is not { IsValid: true }) { Forget(slot); continue; }
            try
            {
                var v = _views[slot];
                bool current = Current(p, v);
                bool capture = current && Ready && _layout!.IsInputCaptureEnabled(p);
                switch (TickAction(current, Ready, capture, v.List != null,
                            current && v.List == null
                                && ViewStateChanged(v.Level, v.Points, v.Ranks, v.Session, v.Race)))
                {
                    case TickOutcome.Close: Close(p); break;
                    case TickOutcome.FallbackLayoutLost: Fallback(p, v, "layout lost"); break;
                    case TickOutcome.FallbackCaptureLost: Fallback(p, v, "input capture lost"); break;
                    case TickOutcome.RenderList: RenderList(p, v.List!); break;
                    case TickOutcome.Render: Render(p, v); break;
                }
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Menu refresh failed");
                if (_views.TryGetValue(slot, out var failed)) Fallback(p, failed, "refresh failed");
            }
        }
    }

    internal static string CloseButton(bool hasList, bool main)
        => hasList ? "listClose" : main ? "mainClose" : "spClose";

    internal static bool ShouldCloseOnClick(bool current, string button, bool hasList, bool main)
        => !current || button == CloseButton(hasList, main);

    // Admin lists never time out; every other accepted click extends the window.
    internal static float RefreshDeadline(bool adminList, float now, float currentDeadline)
        => adminList ? currentDeadline : now + 30;

    internal enum SpendAction { Ignore, Home, Classic, Refund, Render }

    internal readonly record struct SpendClickPlan(
        SpendAction Action, int Page, int SkillIndex, bool SpendAll);

    internal static SpendClickPlan PlanSpendClick(
        string button, int page, RaceDefinition race, PlayerSession session)
    {
        int count = race.Skills.Count;
        switch (button)
        {
            case "spHome": return new(SpendAction.Home, page, -1, false);
            case "spClassic": return new(SpendAction.Classic, page, -1, false);
            case "spRefund":
                return race.Skills.Any(sk => session.GetSkillLevel(sk.Key) > 0)
                    ? new(SpendAction.Refund, page, -1, false)
                    : new(SpendAction.Ignore, page, -1, false);
            case "spNext":
                return new(SpendAction.Render, Math.Min(page + 1, (count - 1) / Size), -1, false);
            case "spPrev":
                return new(SpendAction.Render, Math.Max(0, page - 1), -1, false);
            case "spAll":
                return new(SpendAction.Render, page, -1, session.UnusedPoints >= 2);
            default:
                int index = SkillIndex(button, page, count);
                if (index < 0) return new(SpendAction.Ignore, page, -1, false);
                var skill = race.Skills[index];
                bool eligible = session.UnusedPoints > 0
                    && session.RaceLevel >= skill.RequiredLevel
                    && session.GetSkillLevel(skill.Key) < skill.MaxLevel;
                return new(SpendAction.Render, page, eligible ? index : -1, false);
        }
    }

    internal static bool ClickAccepted(
        bool playerValid, bool ready, bool layoutValid, bool layoutMatches, bool hasView)
        => playerValid && ready && layoutValid && layoutMatches && hasView;

    public void Click(CCSPlayerController p, CCSCustomHudLayout layout, string button)
    {
        // Gate inputs are computed in the original short-circuit order so native
        // reads (layout index, player slot) only happen when earlier gates pass.
        bool playerValid = p.IsValid;
        bool ready = playerValid && Ready;
        bool layoutValid = ready && layout.IsValid;
        bool layoutMatches = layoutValid && layout.Index == _layout!.Index;
        View? v = null;
        bool hasView = layoutMatches && _views.TryGetValue(p.Slot, out v);
        if (!ClickAccepted(playerValid, ready, layoutValid, layoutMatches, hasView)
            || v == null) return;
        try
        {
            if (ShouldCloseOnClick(Current(p, v), button, v.List != null, v.Main)) { Close(p); return; }
            if (Server.CurrentTime < v.NextClick) return;
            v.NextClick = Server.CurrentTime + 0.18f;
            v.Deadline = RefreshDeadline(v.List?.Admin == true, Server.CurrentTime, v.Deadline);
            Clicks++;
            if (v.List != null) { ListClick(p, v.List, button); return; }
            if (v.Main) { MainClick(p, v, button); return; }
            var plan = PlanSpendClick(button, v.Page, v.Race, v.Session);
            switch (plan.Action)
            {
                case SpendAction.Ignore: return;
                case SpendAction.Home: OpenMain(p); return;
                case SpendAction.Classic: Close(p); menus.OpenSettingsMenu(p); return;
                case SpendAction.Refund: Close(p); menus.OpenRefundSkillMenu(p); return;
            }
            v.Page = plan.Page;
            if (plan.SpendAll)
            {
                int spent = progression.SpendAllSkillsEvenly(p, out var summary);
                p.PrintToChat($"[WCS2] {spent} pts: {summary}");
            }
            else if (plan.SkillIndex >= 0)
            {
                progression.TrySpendSkill(p, v.Race.Skills[plan.SkillIndex].Key, out var feedback);
                p.PrintToChat(feedback);
            }
            if (Current(p, v)) Render(p, v); else Close(p);
        }
        catch (Exception ex) { log.LogError(ex, "Skill menu click failed"); Fail(p, "click failed"); menus.OpenMainMenu(p); }
    }

    internal enum MainAction
    {
        None, Anchor, CloseOnly, Spend, RaceChange, Skills, Reset, Prestige,
        RaceInfo, Shop, Bank, Rank, Top, Players, Settings, Help, Admin
    }

    internal static MainAction RouteMainClick(string button, bool isAdmin)
    {
        if (button == "mainAnchor") return MainAction.Anchor;
        if (!button.StartsWith("main", StringComparison.Ordinal)) return MainAction.None;
        return button switch
        {
            "mainSpend" => MainAction.Spend,
            "mainRaceChange" => MainAction.RaceChange,
            "mainSkills" => MainAction.Skills,
            "mainReset" => MainAction.Reset,
            "mainPrestige" => MainAction.Prestige,
            "mainRaceInfo" => MainAction.RaceInfo,
            "mainShop" => MainAction.Shop,
            "mainBank" => MainAction.Bank,
            "mainRank" => MainAction.Rank,
            "mainTop" => MainAction.Top,
            "mainPlayers" => MainAction.Players,
            "mainSettings" => MainAction.Settings,
            "mainHelp" => MainAction.Help,
            "mainAdmin" => isAdmin ? MainAction.Admin : MainAction.CloseOnly,
            _ => MainAction.CloseOnly
        };
    }

    private void MainClick(CCSPlayerController p, View view, string button)
    {
        var action = RouteMainClick(button, button == "mainAdmin" && menus.IsWcsAdmin(p));
        if (action == MainAction.Anchor)
        {
            hud.ToggleAnchor(p.SteamID);
            view.PreviewUntil = Server.CurrentTime + PreviewSeconds;
            refreshHud();
            Render(p, view);
            return;
        }
        if (action == MainAction.None) return;
        Close(p);
        switch (action)
        {
            case MainAction.Spend: if (!Open(p)) menus.OpenSpendSkillsMenu(p); break;
            case MainAction.RaceChange: menus.OpenChangeRaceCategories(p); break;
            case MainAction.Skills: menus.PrintMySkills(p); break;
            case MainAction.Reset: progression.ResetSkills(p); break;
            case MainAction.Prestige: menus.OpenPrestigeMenu(p); break;
            case MainAction.RaceInfo: menus.OpenRaceInfoCategories(p); break;
            case MainAction.Shop: menus.OpenShopMenu(p); break;
            case MainAction.Bank: menus.OpenLevelBankMenu(p); break;
            case MainAction.Rank: menus.ShowMyRank(p); break;
            case MainAction.Top: menus.ShowTopPlayers(p); break;
            case MainAction.Players: menus.OpenPlayerInfoMenu(p); break;
            case MainAction.Settings: menus.OpenSettingsMenu(p); break;
            case MainAction.Help: menus.PrintHelp(p); break;
            case MainAction.Admin: menus.OpenAdminMenu(p); break;
        }
    }

    internal readonly record struct RenderOp(string Id, string? Text, string? Flag, bool On)
    {
        internal static RenderOp TextOp(string id, string value) => new(id, value, null, false);
        internal static RenderOp FlagOp(string id, string flag, bool on) => new(id, null, flag, on);
    }

    // Builds every dialog-variable/class write for the main and spend screens in
    // display order; Render only applies the plan to the native layout entity.
    internal static (List<RenderOp> Ops, int Level, int Points, int[] Ranks,
        Dictionary<int, string> Icons) BuildRenderPlan(
        RaceDefinition race, PlayerSession session, bool main, int page,
        IReadOnlyDictionary<int, string> previousIcons,
        bool prestigeReady, bool centered, bool isAdmin)
    {
        var ops = new List<RenderOp>();
        void Text(string id, string value) => ops.Add(RenderOp.TextOp(id, value));
        void Flag(string id, string name, bool on) => ops.Add(RenderOp.FlagOp(id, name, on));

        var skills = race.Skills;
        int level = session.RaceLevel;
        int points = session.UnusedPoints;
        var ranks = new int[skills.Count];
        for (int i = 0; i < skills.Count; i++) ranks[i] = session.GetSkillLevel(skills[i].Key);
        var icons = new Dictionary<int, string>();

        Text("spRace", $"{race.Name}   /   Level {level}");
        Text("spPoints", $"{points} Skill Point{(points == 1 ? "" : "s")}");
        if (main)
        {
            var badge = session.CurrentRacePrestige > 0 ? $" \u2605{session.CurrentRacePrestige}" : "";
            Text("mainRace", $"{race.Name}{badge}   /   Level {level}");
            Text("mainPoints", $"{points} Available");
            Text("titleBank", $"Level Bank ({session.BankLevel})");
            Text("titlePrestige", prestigeReady ? "Prestige Ready" : "Prestige Race");
            Text("anchorLabel", centered ? "HUD: Bottom Center" : "HUD: Bottom Right");
            Flag("mainAdmin", "absent", !isAdmin);
            return (ops, level, points, ranks, icons);
        }

        int pages = (skills.Count + Size - 1) / Size;
        Flag("spPages", "absent", pages == 1);
        Text("spPage", $"{page + 1} / {pages}");
        Flag("spPrev", "blocked", page == 0);
        Flag("spNext", "blocked", page + 1 == pages);
        Flag("spAll", "blocked", points < 2);
        Flag("spRefund", "blocked", !ranks.Any(rank => rank > 0));
        for (int row = 0; row < Size; row++)
        {
            int index = page * Size + row;
            Flag($"spRow{row}", "absent", index >= skills.Count);
            if (index >= skills.Count) continue;
            var sk = skills[index];
            string icon = Icon(sk);
            if (previousIcons.TryGetValue(row, out string? previous) && previous != icon)
                Flag($"spArt{row}", previous, false);
            Flag($"spArt{row}", icon, true);
            icons[row] = icon;
            string color = SkillVisual.IconColor(sk);
            Flag($"spRow{row}", "IconRed", color == "red");
            Flag($"spRow{row}", "IconBlue", color == "blue");
            Flag($"spRow{row}", "IconGold", color == "gold");
            Text($"spName{row}", sk.Name);
            Text($"spDesc{row}", sk.Description);
            Text($"spRank{row}", $"{ranks[index]} / {sk.MaxLevel}");
            string label = ActionLabel(points, level, ranks[index], sk);
            Text($"spCost{row}", label);
            Flag($"spAdd{row}", "blocked", label != "+ 1");
        }
        return (ops, level, points, ranks, icons);
    }

    private void Render(CCSPlayerController p, View v)
    {
        if (v.List != null) { RenderList(p, v.List); return; }
        var previousIcons = _icons.Where(kv => kv.Key.Slot == p.Slot)
            .ToDictionary(kv => kv.Key.Row, kv => kv.Value);
        var plan = BuildRenderPlan(v.Race, v.Session, v.Main, v.Page, previousIcons,
            v.Main && progression.CanPrestigeCurrentRace(p, out _, out _, out _, out _),
            v.Main && hud.Centered(p.SteamID),
            v.Main && menus.IsWcsAdmin(p));
        v.Level = plan.Level;
        v.Points = plan.Points;
        Array.Copy(plan.Ranks, v.Ranks, Math.Min(plan.Ranks.Length, v.Ranks.Length));
        foreach (var (row, icon) in plan.Icons) _icons[(p.Slot, row)] = icon;
        ApplyRenderPlan(plan.Ops,
            (id, value) => _layout!.SetDialogVariableStringForPlayer(p, id, "text", value),
            (id, flag, on) => _layout!.SetHasClassForPlayer(p, id, flag, on));
    }

    internal static void ApplyRenderPlan(
        IReadOnlyList<RenderOp> ops, Action<string, string> text, Action<string, string, bool> flag)
    {
        foreach (var op in ops)
        {
            if (op.Text != null) text(op.Id, op.Text);
            else flag(op.Id, op.Flag!, op.On);
        }
    }

    internal static bool ShouldReleaseLayout(bool ready, bool playerValid)
        => ready && playerValid;

    // Each release step is isolated: a failing cursor release must not skip
    // hiding the window (and vice versa); failures mark the slot for fallback.
    internal static bool TryReleaseStep(Action step, Action<Exception> onError)
    {
        try { step(); return true; }
        catch (Exception ex) { onError(ex); return false; }
    }

    public void Close(CCSPlayerController p)
    {
        if (!TryRemoveView(p.Slot, out var view) || !ShouldReleaseLayout(Ready, p.IsValid)) return;
        TryReleaseStep(() => _layout!.SetInputCaptureEnabled(p, false),
            ex => { MarkFailed(p.Slot); log.LogError(ex, "Cannot release menu cursor"); });
        TryReleaseStep(() => _layout!.SetHasClassForPlayer(p, view!.Window, "shown", false),
            ex => { MarkFailed(p.Slot); log.LogError(ex, "Cannot hide menu"); });
    }

    public void Forget(int slot)
    {
        if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p) { hud.Disconnect(p.SteamID); Close(p); }
        ForgetState(slot);
    }

    // CS2 clears dialog-variable bindings on slot reuse. Recreate when no cursor is captured.
    public void ResetIfIdle()
    {
        if (_views.Count == 0) RemoveLayout();
    }
    public void Dispose()
    {
        foreach (int slot in OpenSlots())
            if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p) Close(p);
        ClearState();
        RemoveLayout();
    }

    private void RemoveLayout()
    {
        _icons.Clear();
        _shopIcons.Clear();
        if (Ready) _layout!.Remove();
        _layout = null;
    }
}
