using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using WCS2.Menus;

namespace WCS2.Hud;

internal sealed partial class PanoramaMenus
{
    private readonly Dictionary<(int Slot, int Row), string> _shopIcons = new();

    internal static int ListIndex(string id, int page, int count, int capacity = PanoramaList.Rows)
    {
        if (capacity < 1 || count < 1 || page < 0 || page > (count - 1) / capacity ||
            id.Length != 9 || !id.StartsWith("listPick", StringComparison.Ordinal)) return -1;
        int offset = id[8] - '0';
        if (offset < 0 || offset >= capacity) return -1;
        int index = page * capacity + offset;
        return index < count ? index : -1;
    }

    internal enum OpenListRoute { Ignore, Classic, Panorama }

    // Bots/invalid players and non-admins opening admin lists are ignored;
    // players without Panorama get the classic list instead.
    internal static OpenListRoute RouteOpenList(bool playerValid, bool isBot,
        bool adminList, bool isAdmin, bool usesPanorama)
    {
        if (!playerValid || isBot || (adminList && !isAdmin)) return OpenListRoute.Ignore;
        return usesPanorama ? OpenListRoute.Panorama : OpenListRoute.Classic;
    }

    // Reopening the same non-shop list keeps its page (refresh after a
    // select); a fresh list instance starts at page 0 unless it says so.
    internal static bool ShouldPreserveListPage(bool hasCurrentList, bool newHasShopTabs,
        bool sameTitle, bool sameAdmin, int newPage)
        => hasCurrentList && !newHasShopTabs && sameTitle && sameAdmin && newPage == 0;

    internal enum OpenListOutcome { Ignored, Classic, Opened, ClassicAfterFailure, Unavailable }

    internal sealed record OpenListHandlers(
        Action Classic, Func<bool> Open, Func<bool> UsesPanorama, Action Unavailable);

    // Applies the open route: page preservation and a fresh Sent cache for
    // Panorama opens, classic fallback when the Panorama open fails and the
    // player has no Panorama after all, otherwise an unavailable notice.
    internal static OpenListOutcome ExecuteOpenList(OpenListRoute route,
        PanoramaList list, int? preservedPage, OpenListHandlers handlers)
    {
        switch (route)
        {
            case OpenListRoute.Ignore: return OpenListOutcome.Ignored;
            case OpenListRoute.Classic: handlers.Classic(); return OpenListOutcome.Classic;
        }
        if (preservedPage is { } page) list.Page = page;
        list.Sent.Clear();
        if (handlers.Open()) return OpenListOutcome.Opened;
        if (!handlers.UsesPanorama())
        {
            handlers.Classic();
            return OpenListOutcome.ClassicAfterFailure;
        }
        handlers.Unavailable();
        return OpenListOutcome.Unavailable;
    }

    // Route plus the page a reopened list keeps. Admin/Panorama eligibility
    // arrives pre-gated by the caller so native reads keep their order.
    internal static (OpenListRoute Route, int? PreservedPage) PlanOpenList(
        bool valid, bool isBot, PanoramaList list, PanoramaList? previous,
        bool isAdmin, bool usesPanorama)
    {
        var route = RouteOpenList(valid, isBot, list.Admin, isAdmin, usesPanorama);
        int? preservedPage = null;
        if (route == OpenListRoute.Panorama && previous != null &&
            ShouldPreserveListPage(true, list.ShopTabs != null,
                previous.Title == list.Title && previous.Definition == list.Definition,
                previous.Admin == list.Admin, list.Page))
            preservedPage = previous.Page;
        return (route, preservedPage);
    }

    public void OpenList(CCSPlayerController player, PanoramaList list)
    {
        bool valid = player.IsValid;
        if (valid) menus.ResumeConfigured(player.Slot, list);
        bool isBot = valid && player.IsBot;
        bool eligible = valid && !isBot;
        PanoramaList? previous = valid && _views.TryGetValue(player.Slot, out var current)
            ? current.List : null;
        var (route, preservedPage) = PlanOpenList(valid, isBot, list, previous,
            eligible && list.Admin && menus.CanViewAdminList(player, list),
            eligible && menus.UsesPanorama(player));
        ExecuteOpenList(route, list, preservedPage, new OpenListHandlers(
            Classic: () => menus.ShowClassicList(player, list),
            Open: () => OpenScreen(player, false, list),
            UsesPanorama: () => menus.UsesPanorama(player),
            Unavailable: () => player.PrintToChat(
                "[WCS2] Menu unavailable. Retry after your profile loads.")));
    }

    private void Home(CCSPlayerController p)
        => ExecuteHome(() => Close(p), () => menus.UsesPanorama(p),
            () => OpenMain(p), () => menus.OpenMainMenu(p));

    // Home always releases the list first; the classic main menu is the
    // fallback when Panorama is unavailable or refuses to open.
    internal static void ExecuteHome(Action close, Func<bool> usesPanorama,
        Func<bool> openMain, Action openClassic)
    {
        close();
        if (!usesPanorama() || !openMain()) openClassic();
    }

    internal enum ListClickAction
    {
        Ignore, ShopControl, ShopPage, ShopTab, Close, Home, BackToParent,
        Page, Select
    }

    // Index carries the shop control (0=auto-buy, 1=rebuy), the new shop/list
    // page, the shop tab, or the selected option, per action.
    internal readonly record struct ListClickPlan(ListClickAction Action, int Index);

    internal static ListClickPlan PlanListClick(PanoramaList list, string id, bool isAdmin)
    {
        if (list.ShopTabs is { } tabs && id.StartsWith("shop", StringComparison.Ordinal))
        {
            if (id is "shopAuto" or "shopRebuy")
            {
                var control = id == "shopAuto" ? list.AutoBuy : list.Rebuy;
                return control?.DisableOption == DisableOption.None
                    ? new(ListClickAction.ShopControl, id == "shopAuto" ? 0 : 1)
                    : new(ListClickAction.Ignore, -1);
            }
            if (id is "shopPrev" or "shopNext")
                return new(ListClickAction.ShopPage, Math.Clamp(
                    list.ShopPage + (id == "shopNext" ? 1 : -1), 0,
                    (tabs.Length - 1) / PanoramaList.TabsPerPage));
            if (id.Length == 8 && id.StartsWith("shopTab", StringComparison.Ordinal))
            {
                int offset = id[7] - '0';
                int tabIndex = list.ShopPage * PanoramaList.TabsPerPage + offset;
                if (offset >= 0 && offset < PanoramaList.TabsPerPage && tabIndex < tabs.Length)
                    return new(ListClickAction.ShopTab, tabIndex);
            }
            return new(ListClickAction.Ignore, -1);
        }
        switch (id)
        {
            case "listClose": return new(ListClickAction.Close, -1);
            case "listHome": return new(ListClickAction.Home, -1);
            case "listBack":
                return list.PrevMenu is PanoramaList
                    ? new(ListClickAction.BackToParent, -1)
                    : new(ListClickAction.Home, -1);
            case "listPrev": return new(ListClickAction.Page, list.Page - 1);
            case "listNext": return new(ListClickAction.Page, list.Page + 1);
        }
        int index = ListIndex(id, list.Page, list.ItemOptions.Count, list.Capacity);
        if (index < 0) return new(ListClickAction.Ignore, -1);
        var option = list.ItemOptions[index];
        if (option.DisableOption != DisableOption.None || (list.Admin && !isAdmin))
            return new(ListClickAction.Ignore, -1);
        return new(ListClickAction.Select, index);
    }

    internal enum AfterSelectAction { KeepReplacement, Close, ResetAndRender, Render }

    // Handlers can replace the active view; never close the replacement.
    // A classic menu opened by the handler also closes the Panorama list.
    internal static AfterSelectAction PlanAfterSelect(bool sameListStillActive,
        PostSelectAction postSelect, bool hasActiveMenu)
    {
        if (!sameListStillActive) return AfterSelectAction.KeepReplacement;
        if (postSelect == PostSelectAction.Close || hasActiveMenu)
            return AfterSelectAction.Close;
        return postSelect == PostSelectAction.Reset
            ? AfterSelectAction.ResetAndRender
            : AfterSelectAction.Render;
    }

    internal sealed record ListClickHandlers(
        Action<int> ShopControl, Action Render, Action<int> SelectShopTab,
        Action Close, Action Home, Action BackToParent,
        Func<int, (bool SameActive, bool HasActiveMenu)> Select);

    // Applies a list-click plan: page/tab state updates before rendering,
    // and after a select the replacement-view rules decide close vs render.
    internal static AfterSelectAction? ExecuteListClick(
        ListClickPlan plan, PanoramaList list, ListClickHandlers handlers)
    {
        switch (plan.Action)
        {
            case ListClickAction.Ignore: return null;
            case ListClickAction.ShopControl: handlers.ShopControl(plan.Index); return null;
            case ListClickAction.ShopPage:
                list.ShopPage = plan.Index;
                handlers.Render();
                return null;
            case ListClickAction.ShopTab: handlers.SelectShopTab(plan.Index); return null;
            case ListClickAction.Close: handlers.Close(); return null;
            case ListClickAction.Home: handlers.Home(); return null;
            case ListClickAction.BackToParent: handlers.BackToParent(); return null;
            case ListClickAction.Page:
                list.Page = plan.Index;
                handlers.Render();
                return null;
        }
        var option = list.ItemOptions[plan.Index];
        var (sameActive, hasActiveMenu) = handlers.Select(plan.Index);
        var after = PlanAfterSelect(sameActive, option.PostSelectAction, hasActiveMenu);
        switch (after)
        {
            case AfterSelectAction.Close: handlers.Close(); break;
            case AfterSelectAction.ResetAndRender: list.Page = 0; handlers.Render(); break;
            case AfterSelectAction.Render: handlers.Render(); break;
        }
        return after;
    }

    private void ListClick(CCSPlayerController p, PanoramaList list, string id)
        => ListClickCore(p, p.Slot, list, id, list.Admin && menus.CanViewAdminList(p, list),
            render: () => RenderList(p, list), close: () => Close(p),
            home: () => Home(p), openList: parent => OpenList(p, parent),
            hasActiveMenu: () => MenuManager.GetActiveMenu(p) != null);

    // Applies one list click: shop controls invoke their option, back
    // reopens the parent (or reopens it as a fresh list), and a select
    // reports whether this list is still the active view afterwards.
    internal void ListClickCore(CCSPlayerController p, int slot, PanoramaList list,
        string id, bool isAdmin, Action render, Action close, Action home,
        Action<PanoramaList> openList, Func<bool> hasActiveMenu)
    {
        var plan = PlanListClick(list, id, isAdmin);
        ExecuteListClick(plan, list, new ListClickHandlers(
            ShopControl: index =>
            {
                var control = index == 0 ? list.AutoBuy : list.Rebuy;
                control?.OnSelect?.Invoke(p, control);
            },
            Render: render,
            SelectShopTab: index => list.SelectShopTab?.Invoke(index),
            Close: close,
            Home: home,
            BackToParent: () =>
            {
                var parent = (PanoramaList)list.PrevMenu!;
                if (parent.Reopen != null) parent.Reopen();
                else openList(parent);
            },
            Select: index =>
            {
                var option = list.ItemOptions[index];
                option.OnSelect?.Invoke(p, option);
                bool sameActive = _views.TryGetValue(slot, out var active)
                    && ReferenceEquals(active.List, list);
                return (sameActive, sameActive && hasActiveMenu());
            }));
    }

    private readonly Dictionary<int, HashSet<(string Id, string Name)>> _menuClasses = new();

    internal static HashSet<(string Id, string Name)> MenuClasses(PanoramaList list, MenuSettings ui)
    {
        var flags = new HashSet<(string, string)>();
        if (ui.UiVersion != 2) return flags;
        if (list.Layout is { } layout)
        {
            flags.Add(("listWindow", "ui_" + layout));
            list.Stats?.Bars(flags);
            if (list.HideFooter) flags.Add(("listWindow", "ui_no_footer"));
            for (int i = 0; i < list.Capacity; ++i)
            {
                int at = list.Page * list.Capacity + i;
                if (at >= list.ItemOptions.Count) break;
                string row = $"listPick{i}";
                if (i == 6) flags.Add((row, "ui_extra"));
                var option = list.ItemOptions[at];
                if (option.DisableOption == DisableOption.None) flags.Add((row, "ui_hover"));
                if (!list.Cards.TryGetValue(option, out var card)) continue;
                if (card.Tone != null) flags.Add((row, "ui_panel_" + card.Tone));
                if (!string.IsNullOrEmpty(card.Badge)) flags.Add((row, "ui_badge"));
                if (!string.IsNullOrEmpty(card.Summary)) flags.Add((row, "ui_summary"));
                if (card.Meter != null) flags.Add((row, card.Meter));
            }
            return flags;
        }
        if (list.Definition == null || list.Buttons == null) return flags;
        flags.Add(("listWindow", "ui_" + list.Definition.Layout));
        if (ui.Theme != "classic") flags.Add(("listWindow", "ui_" + ui.Theme));
        if (ui.Size != "normal") flags.Add(("listWindow", "ui_" + ui.Size));
        for (int i = 0; i < PanoramaList.Rows; i++)
        {
            int index = list.Page * PanoramaList.Rows + i;
            if (index >= list.Buttons.Count) break;
            var button = list.Buttons[index];
            string id = $"listPick{i}";
            if (button.Icon?.StartsWith("skill_", StringComparison.Ordinal) == true && MenuIcons.Keys.Contains(button.Icon))
                flags.Add((id, "ui_skill"));
            if (button.Selected) flags.Add((id, "ui_selected"));
            if (button.Active) flags.Add((id, "ui_active"));
            flags.Add((id, button.Disabled ? "ui_locked" : "ui_hover"));
            if (button.Color != "default") flags.Add((id, "ui_" + button.Color));
            if (button.Progress is int n) flags.Add((id, $"ui_step_{n / 10}"));
        }
        return flags;
    }

    internal static void SyncClasses(HashSet<(string Id, string Name)> previous,
        HashSet<(string Id, string Name)> current, Action<string, string, bool> write)
    {
        foreach (var flag in previous.Except(current).ToArray())
        {
            write(flag.Id, flag.Name, false);
            previous.Remove(flag);
        }
        foreach (var flag in current.Except(previous))
        {
            write(flag.Id, flag.Name, true);
            previous.Add(flag);
        }
    }

    private void RenderList(CCSPlayerController player, PanoramaList list)
        => RenderListCore(player.Slot, list, menus.Catalog.Settings,
            (id, value) => _layout!.SetDialogVariableStringForPlayer(player, id, "text", value),
            (id, name, enabled) => _layout!.SetHasClassForPlayer(player, id, name, enabled));

    // Class sync only exists on UI 2; the render plan itself always applies
    // and commits its Sent cache entries after each successful write.
    internal void RenderListCore(int slot, PanoramaList list, MenuSettings settings,
        Action<string, string> text, Action<string, string, bool> flag)
    {
        var ops = BuildListRenderPlan(slot, list, _shopIcons);
        if (settings.UiVersion == 2)
        {
            if (!_menuClasses.TryGetValue(slot, out var previous))
                _menuClasses[slot] = previous = new();
            SyncClasses(previous, MenuClasses(list, settings), flag);
        }
        ApplyRenderPlan(ops, list.Sent, text, flag);
    }

    // Builds every dialog-variable/class write for a list render in display
    // order, deduplicated against the list's Sent cache (a working copy, so
    // pending writes are visible to later reads); RenderList only applies
    // the plan, committing each cache entry after its native write. The
    // page clamp and shop-icon tracking mutate during planning.
    internal static List<RenderOp> BuildListRenderPlan(int slot, PanoramaList list,
        Dictionary<(int Slot, int Row), string> shopIcons)
    {
        list.BeforeRender?.Invoke();
        var sent = new Dictionary<string, string>(list.Sent);
        var ops = new List<RenderOp>();
        void Text(string id, string value)
        {
            if (sent.GetValueOrDefault(id) == value) return;
            ops.Add(new(id, value, null, false, id, value));
            sent[id] = value;
        }
        void Flag(string id, string name, bool enabled)
        {
            string key = id + "." + name;
            if (sent.GetValueOrDefault(key) == enabled.ToString()) return;
            ops.Add(new(id, null, name, enabled, key, enabled.ToString()));
            sent[key] = enabled.ToString();
        }
        int count = list.ItemOptions.Count;
        int pages = Math.Max(1, (count + list.Capacity - 1) / list.Capacity);
        list.Page = Math.Clamp(list.Page, 0, pages - 1);
        Text("listTitle", list.Title);
        Flag("listWindow", "shopping", list.ShopTabs != null);
        if (list.ShopTabs is { } tabs)
        {
            Flag("shopAuto", "absent", list.AutoBuy == null);
            Flag("shopRebuy", "absent", list.Rebuy == null);
            Flag("shopRebuy", "blocked", list.Rebuy?.DisableOption != DisableOption.None);
            if (list.AutoBuy != null) Text("shopAutoText", list.AutoBuy.Text.Replace(" on Spawn", ""));
            int start = list.ShopPage * PanoramaList.TabsPerPage;
            for (int i = 0; i < PanoramaList.TabsPerPage; i++)
            {
                Flag($"shopTab{i}", "absent", start + i >= tabs.Length);
                if (start + i >= tabs.Length) continue;
                Flag($"shopTab{i}", "selected", start + i == list.ShopTab);
                Text($"shopLabel{i}", tabs[start + i]);
            }
            Flag("shopPrev", "absent", start == 0);
            Flag("shopNext", "absent", start + PanoramaList.TabsPerPage >= tabs.Length);
        }
        Text("listContext", list.Context ?? (list.ShopTabs != null ? $"WCS2   /   {list.ShopTabs[list.ShopTab]}" : count == 0 ? "No Entries Available" :
            list.Admin ? "WCS2   /   Administration" : $"WCS2   /   {count} Options"));
        Flag("listPages", "absent", pages == 1);
        Flag("listPrev", "blocked", list.Page == 0);
        Flag("listNext", "blocked", list.Page == pages - 1);
        Text("listPage", $"{list.Page + 1} / {pages}");
        Flag("listBack", "absent", list.PrevMenu is not PanoramaList && list.Layout == null);
        list.Stats?.Render(Text, Flag);
        for (int i = 0; i < list.Capacity; i++)
        {
            int index = list.Page * list.Capacity + i;
            string row = $"listPick{i}";
            Flag(row, "absent", index >= count);
            if (index >= count)
            {
                if (list.Buttons != null || shopIcons.ContainsKey((slot, i)))
                {
                    if (shopIcons.Remove((slot, i), out var old)) Flag(row, old, false);
                    Flag(row, "product", false);
                    Flag(row, "blocked", false);
                    Flag(row, "single", false);
                    Text($"listName{i}", "");
                    Text($"listDetail{i}", "");
                }
                continue;
            }
            var option = list.ItemOptions[index];
            if (list.Layout != null)
            {
                var card = list.Cards.GetValueOrDefault(option);
                Text($"listBadge{i}", card?.Badge ?? "");
                if (!string.IsNullOrEmpty(card?.Summary)) Text($"listSummary{i}", card.Summary);
            }
            var key = (slot, i);
            var icon = list.ShopIcons.GetValueOrDefault(option);
            if (shopIcons.TryGetValue(key, out var previous) && previous != icon)
            {
                Flag(row, previous, false);
                shopIcons.Remove(key);
            }
            Flag(row, "product", icon != null);
            if (icon != null)
            {
                Flag(row, icon, true);
                shopIcons[key] = icon;
            }
            string detail = list.Details.GetValueOrDefault(option) ?? "";
            Flag(row, "single", detail.Length == 0);
            Flag(row, "blocked", option.DisableOption != DisableOption.None);
            // CS2 resolves dialog strings as tokens. "Back" is the direction ("Hinten").
            Text($"listName{i}", option.Text switch
            {
                "Back" => "settings_return",
                "Shop" => "Shop\u200B",
                _ => option.Text
            });
            Text($"listDetail{i}", detail);
        }
        return ops;
    }
}
