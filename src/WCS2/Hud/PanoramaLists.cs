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

    internal static int ListIndex(string id, int page, int count)
    {
        if (count < 1 || page < 0 || page > (count - 1) / PanoramaList.Rows ||
            id.Length != 9 || !id.StartsWith("listPick", StringComparison.Ordinal)) return -1;
        int offset = id[8] - '0';
        if (offset < 0 || offset >= PanoramaList.Rows) return -1;
        int index = page * PanoramaList.Rows + offset;
        return index < count ? index : -1;
    }

    public void OpenList(CCSPlayerController player, PanoramaList list)
    {
        if (!player.IsValid || player.IsBot || (list.Admin && !menus.IsWcsAdmin(player))) return;
        if (!menus.UsesPanorama(player)) { menus.ShowClassicList(player, list); return; }
        if (_views.TryGetValue(player.Slot, out var current) && current.List is { } previous &&
            list.ShopTabs == null && previous.Title == list.Title && previous.Admin == list.Admin && list.Page == 0)
            list.Page = previous.Page;
        list.Sent.Clear();
        if (OpenScreen(player, false, list)) return;
        if (!menus.UsesPanorama(player)) menus.ShowClassicList(player, list);
        else player.PrintToChat("[WCS2] Menu unavailable. Retry after your profile loads.");
    }

    private void Home(CCSPlayerController p)
    {
        Close(p);
        if (!menus.UsesPanorama(p) || !OpenMain(p)) menus.OpenMainMenu(p);
    }

    private void ListClick(CCSPlayerController p, PanoramaList list, string id)
    {
        if (list.ShopTabs is { } tabs && id.StartsWith("shop", StringComparison.Ordinal))
        {
            if (id is "shopAuto" or "shopRebuy")
            {
                var control = id == "shopAuto" ? list.AutoBuy : list.Rebuy;
                if (control?.DisableOption == DisableOption.None) control.OnSelect?.Invoke(p, control);
                return;
            }
            if (id is "shopPrev" or "shopNext")
            {
                list.ShopPage = Math.Clamp(list.ShopPage + (id == "shopNext" ? 1 : -1), 0,
                    (tabs.Length - 1) / PanoramaList.TabsPerPage);
                RenderList(p, list);
            }
            else if (id.Length == 8 && id.StartsWith("shopTab", StringComparison.Ordinal))
            {
                int offset = id[7] - '0';
                int tabIndex = list.ShopPage * PanoramaList.TabsPerPage + offset;
                if (offset >= 0 && offset < PanoramaList.TabsPerPage && tabIndex < tabs.Length)
                    list.SelectShopTab?.Invoke(tabIndex);
            }
            return;
        }
        switch (id)
        {
            case "listClose": Close(p); return;
            case "listHome": Home(p); return;
            case "listBack":
                if (list.PrevMenu is PanoramaList parent) OpenList(p, parent);
                else Home(p);
                return;
            case "listPrev": list.Page--; RenderList(p, list); return;
            case "listNext": list.Page++; RenderList(p, list); return;
        }
        int index = ListIndex(id, list.Page, list.ItemOptions.Count);
        if (index < 0) return;
        var option = list.ItemOptions[index];
        if (option.DisableOption != DisableOption.None || (list.Admin && !menus.IsWcsAdmin(p))) return;
        option.OnSelect?.Invoke(p, option);
        // Handlers can replace the active view. Never close the replacement.
        if (!_views.TryGetValue(p.Slot, out var active) || !ReferenceEquals(active.List, list)) return;
        if (option.PostSelectAction == PostSelectAction.Close || MenuManager.GetActiveMenu(p) != null)
        {
            Close(p);
            return;
        }
        if (option.PostSelectAction == PostSelectAction.Reset) list.Page = 0;
        RenderList(p, list);
    }

    private void RenderList(CCSPlayerController player, PanoramaList list)
    {
        void Text(string id, string value)
        {
            if (list.Sent.GetValueOrDefault(id) == value) return;
            _layout!.SetDialogVariableStringForPlayer(player, id, "text", value);
            list.Sent[id] = value;
        }
        void Flag(string id, string name, bool enabled)
        {
            string key = id + "." + name;
            if (list.Sent.GetValueOrDefault(key) == enabled.ToString()) return;
            _layout!.SetHasClassForPlayer(player, id, name, enabled);
            list.Sent[key] = enabled.ToString();
        }
        list.BeforeRender?.Invoke();
        int count = list.ItemOptions.Count;
        int pages = Math.Max(1, (count + PanoramaList.Rows - 1) / PanoramaList.Rows);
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
        Text("listContext", list.ShopTabs != null ? $"WCS2   /   {list.ShopTabs[list.ShopTab]}" : count == 0 ? "No Entries Available" :
            list.Admin ? "WCS2   /   Administration" : $"WCS2   /   {count} Options");
        Flag("listPages", "absent", pages == 1);
        Flag("listPrev", "blocked", list.Page == 0);
        Flag("listNext", "blocked", list.Page == pages - 1);
        Text("listPage", $"{list.Page + 1} / {pages}");
        Flag("listBack", "absent", list.PrevMenu is not PanoramaList);
        for (int i = 0; i < PanoramaList.Rows; i++)
        {
            int index = list.Page * PanoramaList.Rows + i;
            string row = $"listPick{i}";
            Flag(row, "absent", index >= count);
            if (index >= count) continue;
            var option = list.ItemOptions[index];
            var key = (player.Slot, i);
            var icon = list.ShopIcons.GetValueOrDefault(option);
            if (_shopIcons.TryGetValue(key, out var previous) && previous != icon)
            {
                Flag(row, previous, false);
                _shopIcons.Remove(key);
            }
            Flag(row, "product", icon != null);
            if (icon != null)
            {
                Flag(row, icon, true);
                _shopIcons[key] = icon;
            }
            string detail = list.Details.GetValueOrDefault(option) ?? "";
            Flag(row, "single", detail.Length == 0);
            Flag(row, "blocked", option.DisableOption != DisableOption.None);
            Text($"listName{i}", option.Text);
            Text($"listDetail{i}", detail);
        }
    }
}
