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
        => FailCore(p.Slot, reason, () => Close(p));

    // A failed slot stays on classic menus until it is forgotten; the view
    // closes before the warning so the cursor is never left captured.
    internal void FailCore(int slot, string reason, Action close)
    {
        MarkFailed(slot);
        // A throwing close must not block the fallback routing (audit M14).
        try { close(); }
        catch (Exception ex) { log.LogError(ex, "Menu close failed for slot {Slot}", slot); }
        log.LogWarning("Classic menu fallback for slot {Slot}: {Reason}", slot, reason);
    }

    internal enum FallbackTarget { ClassicList, MainMenu, SpendMenu }

    internal static FallbackTarget RouteFallback(bool hasList, bool main)
        => hasList ? FallbackTarget.ClassicList
            : main ? FallbackTarget.MainMenu
            : FallbackTarget.SpendMenu;

    private void Fallback(CCSPlayerController p, View view, string reason)
        => FallbackCore(p.Slot, view, reason, () => Close(p),
            list => menus.ShowClassicList(p, list),
            () => menus.OpenMainMenu(p), () => menus.OpenSpendSkillsMenu(p));

    internal void FallbackCore(int slot, View view, string reason, Action close,
        Action<PanoramaList> classicList, Action mainMenu, Action spendMenu)
    {
        FailCore(slot, reason, close);
        // The classic-menu fallback itself is guarded: if it throws, the
        // remaining slots in the tick loop still get processed (audit M14).
        try
        {
            switch (RouteFallback(view.List != null, view.Main))
            {
                case FallbackTarget.ClassicList: classicList(view.List!); break;
                case FallbackTarget.MainMenu: mainMenu(); break;
                default: spendMenu(); break;
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Classic menu fallback failed for slot {Slot}", slot);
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
    internal const float PreviewSeconds = 2f;
    public void PreviewHud(CCSPlayerController player) => PreviewHud(player.Slot, Server.CurrentTime);

    internal bool PreviewHud(int slot, float now)
    {
        if (!_views.TryGetValue(slot, out var view)) return false;
        view.PreviewUntil = now + PreviewSeconds;
        refreshHud();
        return true;
    }
    internal static bool PreviewVisible(bool main, float deadline, float now) => main && now < deadline;
    public bool Previewing(int slot) => _views.TryGetValue(slot, out var view) &&
        IsPreviewing(view, Server.CurrentTime);

    internal bool Previewing(int slot, float now) => _views.TryGetValue(slot, out var view) &&
        IsPreviewing(view, now);

    internal static bool IsPreviewing(View view, float now)
        => PreviewVisible(view.Main || view.List != null, view.PreviewUntil, now);

    internal void RegisterView(int slot, View view) => _views[slot] = view;

    internal bool TryRemoveView(int slot, out View? view) => _views.Remove(slot, out view);

    internal int[] OpenSlots() => _views.Keys.ToArray();

    internal void ForgetState(int slot)
    {
        _views.Remove(slot);
        _menuClasses.Remove(slot);
        foreach (var key in _shopIcons.Keys.Where(k => k.Slot == slot).ToArray())
            _shopIcons.Remove(key);
        _health.Forget(slot);
    }

    internal void ClearState()
    {
        _views.Clear();
        _health.Reset();
    }

    public bool IsHudSettingsOpen(int slot) => _views.TryGetValue(slot, out var view) && view.List?.IsHudSettings == true;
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
        _layout.StrLayout = menus.Catalog.Settings.UiVersion == 2
            ? "panorama/layout/custom_game/wcs2_menus_v2.xml" : Layout;
        _layout.DispatchSpawn();
    }

    public bool Open(CCSPlayerController p) => menus.SkillBoard(p) || OpenScreen(p, false);
    public bool OpenMain(CCSPlayerController p) => menus.OpenHome(p) || OpenScreen(p, true);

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

    internal enum OpenScreenOutcome { BlockedByFailure, AlreadyOpen, CannotOpen, Open }

    // Full open decision: toggle/blocked handling for an existing view first,
    // then the session/race/skill gates for a fresh screen.
    internal static OpenScreenOutcome PlanOpenScreen(
        bool hasExisting, bool availableAfterClose, bool existingHasList, bool hasList,
        bool existingMain, bool main, bool sessionLoaded, bool raceFound, int skillCount)
    {
        switch (ExistingViewAction(hasExisting, availableAfterClose,
                    existingHasList, hasList, existingMain, main))
        {
            case ExistingViewOutcome.BlockedByFailure: return OpenScreenOutcome.BlockedByFailure;
            case ExistingViewOutcome.AlreadyOpen: return OpenScreenOutcome.AlreadyOpen;
        }
        return CanOpenScreen(sessionLoaded, raceFound, hasList, main, skillCount)
            ? OpenScreenOutcome.Open
            : OpenScreenOutcome.CannotOpen;
    }

    // Fresh view state: 30s deadline (admin lists never expire) and the
    // click debounce armed so the opening click cannot fall through.
    internal static View NewView(PlayerSession session, RaceDefinition race,
        bool main, PanoramaList? list, float now)
        => new(session, race, OpenDeadline(list?.Admin == true, now))
        { Main = main, List = list, NextClick = now + 0.18f };

    private bool OpenScreen(CCSPlayerController p, bool main, PanoramaList? list = null)
    {
        if (!p.IsValid || p.IsBot || !menus.UsesPanorama(p)) return false;
        PlayerSession? s = null;
        RaceDefinition? race = null;
        return OpenScreenCore(p.Slot, main, list, () =>
        {
            s = progression.GetTypedSession(p);
            race = s == null ? null : registry.GetRace(s.CurrentRaceKey);
            return (s, race);
        }, () => Close(p), () =>
        {
            MenuManager.CloseActiveMenu(p);
            Start();
            var view = NewView(s!, race!, main, list, Server.CurrentTime);
            RegisterView(p.Slot, view);
            Render(p, view);
            _layout!.SetHasClassForPlayer(p, view.Window, "shown", true);
            _layout!.SetInputCaptureEnabled(p, true);
            if (!_layout!.IsInputCaptureEnabled(p)) throw new InvalidOperationException("Menu input capture failed");
            return true;
        }, ex => Fail(p, "open failed"));
    }

    // Closes any existing view first (toggle/blocked rules read the health
    // state after that close), then runs the native open guarded: a failure
    // is logged and handed to the classic fallback instead of escaping.
    internal bool OpenScreenCore(int slot, bool main, PanoramaList? list,
        Func<(PlayerSession? Session, RaceDefinition? Race)> lookup,
        Action closeExisting, Func<bool> openBody, Action<Exception> onError)
    {
        bool hasExisting = _views.TryGetValue(slot, out var existing);
        if (hasExisting) closeExisting();
        var (session, race) = lookup();
        switch (PlanOpenScreen(hasExisting, Available(slot),
                    existing?.List != null, list != null, existing?.Main ?? false, main,
                    session is { IsLoaded: true }, race != null, race?.Skills.Count ?? 0))
        {
            case OpenScreenOutcome.BlockedByFailure: return false;
            case OpenScreenOutcome.AlreadyOpen: return true;
            case OpenScreenOutcome.CannotOpen: return false;
        }
        return Guarded(openBody, ex =>
        {
            log.LogError(ex, "Unable to open Panorama skill menu");
            onError(ex);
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
            view.List?.Admin == true && menus.CanViewAdminList(p, view.List), Server.CurrentTime,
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
        => viewLevel != session.RaceLevel || viewPoints != session.CurrentProgress.SpendablePoints(race)
           || race.Skills.Where((skill, i) => viewRanks[i] != session.GetSkillLevel(skill.Key)).Any();

    public void Tick()
    {
        if (_views.Count == 0) return;
        TickCore(Ready, new TickHandlers(
            slot => Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p ? p : null,
            Current, p => _layout!.IsInputCaptureEnabled(p),
            Close, Fallback, RenderList, Render, Forget));
    }

    internal sealed record TickHandlers(
        Func<int, CCSPlayerController?> Resolve, Func<CCSPlayerController, View, bool> Current,
        Func<CCSPlayerController, bool> Capture, Action<CCSPlayerController> Close,
        Action<CCSPlayerController, View, string> Fallback,
        Action<CCSPlayerController, PanoramaList> RenderList,
        Action<CCSPlayerController, View> Render, Action<int> Forget);

    // One refresh pass over the open views: vanished players are forgotten,
    // stale views close, a lost layout/cursor falls back to classic menus,
    // and a throwing refresh falls back for that slot only.
    internal void TickCore(bool ready, TickHandlers handlers)
    {
        foreach (int slot in OpenSlots())
        {
            CCSPlayerController? p;
            try
            {
                p = handlers.Resolve(slot);
                if (p == null) { handlers.Forget(slot); continue; }
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Menu tick resolve failed for slot {Slot}", slot);
                continue;
            }
            try
            {
                var v = _views[slot];
                bool current = handlers.Current(p, v);
                bool capture = current && ready && handlers.Capture(p);
                switch (TickAction(current, ready, capture, v.List != null,
                            current && v.List == null
                                && ViewStateChanged(v.Level, v.Points, v.Ranks, v.Session, v.Race)))
                {
                    case TickOutcome.Close: handlers.Close(p); break;
                    case TickOutcome.FallbackLayoutLost: handlers.Fallback(p, v, "layout lost"); break;
                    case TickOutcome.FallbackCaptureLost: handlers.Fallback(p, v, "input capture lost"); break;
                    case TickOutcome.RenderList: handlers.RenderList(p, v.List!); break;
                    case TickOutcome.Render: handlers.Render(p, v); break;
                }
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Menu refresh failed");
                try
                {
                    if (_views.TryGetValue(slot, out var failed))
                        handlers.Fallback(p, failed, "refresh failed");
                }
                catch (Exception fallbackEx)
                {
                    log.LogError(fallbackEx, "Menu fallback failed for slot {Slot}", slot);
                }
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
                return new(SpendAction.Render, page, -1, session.CurrentProgress.SpendablePoints(race) >= 2);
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
            ExecuteClick(v, button, Server.CurrentTime, () => Current(p, v), ClickHandlersFor(p, v,
                close: () => Close(p),
                listClick: () => ListClick(p, v.List!, button),
                mainClick: () => MainClick(p, v, button),
                openMain: () => OpenMain(p),
                print: p.PrintToChat,
                render: () => Render(p, v)));
        }
        catch (Exception ex) { log.LogError(ex, "Skill menu click failed"); Fail(p, "click failed"); menus.OpenMainMenu(p); }
    }

    internal sealed record ClickHandlers(
        Action Close, Action ListClick, Action MainClick, Action OpenMain,
        Action OpenSettings, Action OpenRefund, Func<string> SpendAll,
        Func<int, string> SpendSkill, Action<string> Print, Action Render);

    // Spend/settings/refund routing for one accepted click; the native
    // window actions stay with the caller.
    internal ClickHandlers ClickHandlersFor(CCSPlayerController p, View view,
        Action close, Action listClick, Action mainClick, Action openMain,
        Action<string> print, Action render) => new(
        Close: close,
        ListClick: listClick,
        MainClick: mainClick,
        OpenMain: openMain,
        OpenSettings: () => menus.OpenSettingsMenu(p),
        OpenRefund: () => menus.OpenRefundSkillMenu(p),
        SpendAll: () =>
        {
            int spent = progression.SpendAllSkillsEvenly(p, out var summary);
            return $"[WCS2] {spent} pts: {summary}";
        },
        SpendSkill: index =>
        {
            progression.TrySpendSkill(p, view.Race.Skills[index].Key, out var feedback);
            return feedback;
        },
        Print: print,
        Render: render);

    internal enum ClickOutcome
    {
        Closed, Debounced, List, Main, Ignored, Home, Classic, Refund,
        Rendered, ClosedAfterSpend
    }

    // One accepted Panorama click: stale views and the close button close,
    // rapid clicks debounce without counting, every counted click refreshes
    // the deadline (admin lists excepted), then list/main/spend routing.
    // Spend feedback prints before the re-render; a view that went stale
    // during the spend closes instead of rendering.
    internal ClickOutcome ExecuteClick(View view, string button, float now,
        Func<bool> current, ClickHandlers handlers)
    {
        if (ShouldCloseOnClick(current(), button, view.List != null, view.Main))
        {
            handlers.Close();
            return ClickOutcome.Closed;
        }
        if (now < view.NextClick) return ClickOutcome.Debounced;
        view.NextClick = now + 0.18f;
        view.Deadline = RefreshDeadline(view.List?.Admin == true, now, view.Deadline);
        Clicks++;
        if (view.List != null) { handlers.ListClick(); return ClickOutcome.List; }
        if (view.Main) { handlers.MainClick(); return ClickOutcome.Main; }
        var plan = PlanSpendClick(button, view.Page, view.Race, view.Session);
        switch (plan.Action)
        {
            case SpendAction.Ignore: return ClickOutcome.Ignored;
            case SpendAction.Home: handlers.OpenMain(); return ClickOutcome.Home;
            case SpendAction.Classic:
                handlers.Close(); handlers.OpenSettings(); return ClickOutcome.Classic;
            case SpendAction.Refund:
                handlers.Close(); handlers.OpenRefund(); return ClickOutcome.Refund;
        }
        view.Page = plan.Page;
        if (plan.SpendAll) handlers.Print(handlers.SpendAll());
        else if (plan.SkillIndex >= 0) handlers.Print(handlers.SpendSkill(plan.SkillIndex));
        if (current()) { handlers.Render(); return ClickOutcome.Rendered; }
        handlers.Close();
        return ClickOutcome.ClosedAfterSpend;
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

    internal sealed record MainHandlers(
        Action Anchor, Action Spend, Action RaceChange, Action Skills, Action Reset,
        Action Prestige, Action RaceInfo, Action Shop, Action Bank, Action Rank,
        Action Top, Action Players, Action Settings, Action Help, Action Admin);

    // Anchor toggles in place and unknown buttons are ignored; every other
    // action closes the Panorama window before its classic menu opens, so
    // the cursor is never captured by both at once. CloseOnly just closes.
    internal static void ExecuteMainClick(MainAction action, Action close, MainHandlers handlers)
    {
        if (action == MainAction.Anchor) { handlers.Anchor(); return; }
        if (action == MainAction.None) return;
        close();
        switch (action)
        {
            case MainAction.Spend: handlers.Spend(); break;
            case MainAction.RaceChange: handlers.RaceChange(); break;
            case MainAction.Skills: handlers.Skills(); break;
            case MainAction.Reset: handlers.Reset(); break;
            case MainAction.Prestige: handlers.Prestige(); break;
            case MainAction.RaceInfo: handlers.RaceInfo(); break;
            case MainAction.Shop: handlers.Shop(); break;
            case MainAction.Bank: handlers.Bank(); break;
            case MainAction.Rank: handlers.Rank(); break;
            case MainAction.Top: handlers.Top(); break;
            case MainAction.Players: handlers.Players(); break;
            case MainAction.Settings: handlers.Settings(); break;
            case MainAction.Help: handlers.Help(); break;
            case MainAction.Admin: handlers.Admin(); break;
        }
    }

    internal static string SkillbarLabel(int position, bool centered, bool extended) =>
        position == PlayerSession.SkillHudOff ? "Off" : centered ? "Bottom Center" :
        extended && position == 2 ? "Bottom Left" : "Bottom Right";

    private void MainClick(CCSPlayerController p, View view, string button)
        => MainClickCore(p, view, button, button == "mainAdmin" && menus.IsWcsAdmin(p),
            close: () => Close(p), preview: () => PreviewHud(p),
            render: () => Render(p, view), openSpend: () => Open(p));

    internal void MainClickCore(CCSPlayerController p, View view, string button, bool isAdmin,
        Action close, Action preview, Action render, Func<bool> openSpend)
    {
        var action = RouteMainClick(button, isAdmin);
        ExecuteMainClick(action, close, new MainHandlers(
            Anchor: () =>
            {
                view.Session.CycleSkillPosition(hud.ExtendedIcons);
                view.Session.IsDirty = true;
                progression.SaveSession(view.Session);
                preview();
                render();
            },
            Spend: () => { if (!openSpend()) menus.OpenSpendSkillsMenu(p); },
            RaceChange: () => menus.OpenChangeRaceCategories(p),
            Skills: () => menus.PrintMySkills(p),
            Reset: () => progression.ResetSkills(p),
            Prestige: () => menus.OpenPrestigeMenu(p),
            RaceInfo: () => menus.OpenRaceInfoCategories(p),
            Shop: () => menus.OpenShopMenu(p),
            Bank: () => menus.OpenLevelBankMenu(p),
            Rank: () => menus.ShowMyRank(p),
            Top: () => menus.ShowTopPlayers(p),
            Players: () => menus.OpenPlayerInfoMenu(p),
            Settings: () => menus.OpenSettingsMenu(p),
            Help: () => menus.PrintHelp(p),
            Admin: () => menus.OpenAdminMenu(p)));
    }

    // CacheKey/CacheValue carry the deduplication entry a list render commits
    // once its native write succeeded; spend/main plans leave them null.
    internal readonly record struct RenderOp(string Id, string? Text, string? Flag, bool On,
        string? CacheKey = null, string? CacheValue = null)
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
        bool prestigeReady, bool centered, bool isAdmin, bool extendedIcons = false)
    {
        var ops = new List<RenderOp>();
        void Text(string id, string value) => ops.Add(RenderOp.TextOp(id, value));
        void Flag(string id, string name, bool on) => ops.Add(RenderOp.FlagOp(id, name, on));

        var skills = race.Skills;
        int level = session.RaceLevel;
        int points = session.CurrentProgress.SpendablePoints(race);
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
            Text("anchorLabel", "Skillbar: " + SkillbarLabel(session.SkillHudPosition, centered, extendedIcons));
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
            string icon = SkillVisual.ForLayout(Icon(sk), extendedIcons);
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
        => RenderCore(p.Slot, v,
            prestigeReady: () => v.Main && progression.CanPrestigeCurrentRace(p, out _, out _, out _, out _),
            isAdmin: () => v.Main && menus.IsWcsAdmin(p),
            renderList: list => RenderList(p, list),
            text: (id, value) => _layout!.SetDialogVariableStringForPlayer(p, id, "text", value),
            flag: (id, name, on) => _layout!.SetHasClassForPlayer(p, id, name, on));

    internal void RenderCore(int slot, View view, Func<bool> prestigeReady,
        Func<bool> isAdmin, Action<PanoramaList> renderList,
        Action<string, string> text, Action<string, string, bool> flag)
    {
        if (view.List != null) { renderList(view.List); return; }
        var plan = BuildRenderPlan(view.Race, view.Session, view.Main, view.Page,
            IconsForSlot(_icons, slot), prestigeReady(),
            view.Main && view.Session.SkillHudPosition == 1, isAdmin(), hud.ExtendedIcons);
        CommitRenderPlan(view, plan, _icons, slot);
        ApplyRenderPlan(plan.Ops, text, flag);
    }

    internal static void ApplyRenderPlan(
        IReadOnlyList<RenderOp> ops, Action<string, string> text, Action<string, string, bool> flag)
        => ApplyRenderPlan(ops, null, text, flag);

    internal static void ApplyRenderPlan(
        IReadOnlyList<RenderOp> ops, Dictionary<string, string>? cache,
        Action<string, string> text, Action<string, string, bool> flag)
    {
        foreach (var op in ops)
        {
            if (op.Text != null) text(op.Id, op.Text);
            else flag(op.Id, op.Flag!, op.On);
            if (cache != null && op.CacheKey != null) cache[op.CacheKey] = op.CacheValue!;
        }
    }

    // Previous row icons for one slot, keyed by row; other slots' icons must
    // not leak into this player's render plan.
    internal static Dictionary<int, string> IconsForSlot(
        IReadOnlyDictionary<(int Slot, int Row), string> icons, int slot)
        => icons.Where(kv => kv.Key.Slot == slot)
            .ToDictionary(kv => kv.Key.Row, kv => kv.Value);

    // Commits a render plan to the view: level/points snapshot, ranks copied
    // up to the view's array size, row icons merged for this slot.
    internal static void CommitRenderPlan(View view,
        (List<RenderOp> Ops, int Level, int Points, int[] Ranks, Dictionary<int, string> Icons) plan,
        Dictionary<(int Slot, int Row), string> icons, int slot)
    {
        view.Level = plan.Level;
        view.Points = plan.Points;
        Array.Copy(plan.Ranks, view.Ranks, Math.Min(plan.Ranks.Length, view.Ranks.Length));
        foreach (var (row, icon) in plan.Icons) icons[(slot, row)] = icon;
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

    // Releases cursor capture and hides the window as isolated steps: a
    // failing cursor release must still hide the window (and vice versa),
    // with each failure reported so the slot falls back to classic menus.
    internal static bool ReleaseView(bool hasView, bool shouldRelease,
        Action releaseCursor, Action hideWindow, Action<Exception> onCursorError,
        Action<Exception> onHideError)
    {
        if (!hasView || !shouldRelease) return false;
        TryReleaseStep(releaseCursor, onCursorError);
        TryReleaseStep(hideWindow, onHideError);
        return true;
    }

    public void Close(CCSPlayerController p)
    {
        // The window name is read before the view is dropped; without a view
        // there is nothing to release and the layout is never touched.
        string window = _views.TryGetValue(p.Slot, out var view) ? view.Window : "";
        CloseCore(p.Slot, view != null && ShouldReleaseLayout(Ready, p.IsValid),
            () => _layout!.SetInputCaptureEnabled(p, false),
            () => _layout!.SetHasClassForPlayer(p, window, "shown", false));
    }

    internal bool CloseCore(int slot, bool shouldRelease,
        Action releaseCursor, Action hideWindow)
    {
        bool hasView = TryRemoveView(slot, out _);
        return ReleaseView(hasView, hasView && shouldRelease, releaseCursor, hideWindow,
            ex => { MarkFailed(slot); log.LogError(ex, "Cannot release menu cursor"); },
            ex => { MarkFailed(slot); log.LogError(ex, "Cannot hide menu"); });
    }

    public void Forget(int slot)
    {
        if (Utilities.GetPlayerFromSlot(slot) is { IsValid: true } p) Close(p);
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
        _menuClasses.Clear();
        if (Ready) _layout!.Remove();
        _layout = null;
    }
}
