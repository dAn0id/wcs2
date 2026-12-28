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

internal sealed record CardStyle(string? Tone = null, string? Badge = null, string? Meter = null, string? Summary = null);

public sealed partial class WcsMenuService
{
    private bool Rich(CCSPlayerController p) =>
        Catalog.Settings is { UiVersion: 2, Main: not null, Dashboard: true }
        && World.EntityValid(p) && !World.IsBot(p) && UsesPanorama(p) && _progression.GetTypedSession(p) is { IsLoaded: true };

    private PanoramaList Board(CCSPlayerController p, string title, string layout, IMenu? parent,
        string? context = null, bool admin = false)
    {
        var list = (PanoramaList)CreateMenu(p, title, parent);
        list.Layout = layout;
        list.Context = context;
        list.Admin = admin;
        return list;
    }

    private static string Number(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
    private static (int Used, int Max) Ranks(PlayerSession s, RaceDefinition race) =>
        (race.Skills.Sum(sk => s.GetSkillLevel(sk.Key)), race.Skills.Sum(sk => sk.MaxLevel));

    internal static string CardSummary(string? description, int limit)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        string text = string.Join(" ", description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var starts = StringInfo.ParseCombiningCharacters(text);
        if (starts.Length <= limit) return text;
        int end = starts[limit - 1];
        int space = text.LastIndexOf(' ', end);
        return text[..(space > end / 2 ? space : end)].TrimEnd() + "\u2026";
    }

    private static ItemOption Card(PanoramaList list, string name, string icon, Action<CCSPlayerController>? click,
        string detail = "", string? tone = null, string? badge = null, string? meter = null, string? summary = null)
    {
        var o = list.AddItem(name, (p, _) => click?.Invoke(p),
            click == null ? DisableOption.DisableShowNumber : DisableOption.None);
        list.ShopIcons[o] = icon.StartsWith("ui_icon_", StringComparison.Ordinal) ? icon :
            "ui_icon_" + (MenuIcons.Keys.Contains(icon) ? icon : "info");
        list.Details[o] = detail;
        list.Cards[o] = new(tone, badge, meter, summary);
        return o;
    }

    private bool Dashboard(CCSPlayerController p)
    {
        if (!Rich(p) || !Catalog.StockHome) return false;
        var s = _progression.GetTypedSession(p)!;
        if (_registry.GetRace(s.CurrentRaceKey) is not { } race) return false;
        var list = Board(p, $"WCS2   /   {World.Name(p)}", "hero_3", null);
        list.HideFooter = true;
        list.Reopen = () => OpenHome(p);
        Card(list, "Change Race", RaceIconClass(race, 2)!, a => OpenChangeRaceCategories(a, list), race.Name, "blue");
        var skills = Card(list, "Skills", "talent_tree", a => OpenSkills(a, list), tone: "gold");
        var shop = Card(list, "Shop", "shop", a => OpenShopMenu(a, list), tone: "green");
        var prestige = Card(list, "Prestige", "trophy", a => OpenPrestigeMenu(a, list));
        Card(list, "Player Profile", "stats", a => Profile(a, list));
        Card(list, "Level Bank", "bank", a => OpenLevelBankMenu(a, list));
        Card(list, "Settings & Commands", "settings", a => Commands(a, list));
        float next = float.NegativeInfinity;
        list.BeforeRender = () =>
        {
            if (World.Time < next) return;
            next = World.Time + .3f;
            list.Context = $"{race.Name}   /   Level {s.RaceLevel}";
            var (used, max) = Ranks(s, race);
            int points = s.CurrentProgress.SpendablePoints(race);
            list.Details[skills] = $"{used} / {max}  ·  " + (used == max ? "MAX" : $"{points} available");
            list.Details[shop] = "$" + Number(World.Account(p) ?? 0);
            prestige.Text = _progression.CanPrestigeCurrentRace(p, out _, out _, out _, out _) ? "Prestige   ·   Ready" : "Prestige";
        };
        list.Display(p, 30);
        return true;
    }

    private void Profile(CCSPlayerController p, IMenu? prev)
    {
        var s = _progression.GetTypedSession(p)!;
        var race = _registry.GetRace(s.CurrentRaceKey)!;
        var list = Board(p, "Player Profile", "banner", prev, $"WCS2   /   {World.Name(p)}");
        list.Reopen = () => Profile(p, prev);
        Card(list, race.Name, RaceIconClass(race, 2)!, a => RaceDetails(a, race, list), $"Level {s.RaceLevel}  ·  Prestige {s.CurrentRacePrestige}", "blue");
        Card(list, "My Rank", "rank", a => ShowMyRank(a, list), $"Total level {s.TotalLevel}");
        Card(list, "Session Stats", "stats", a => SessionView(a, list), "Current map");
        Card(list, "Top 10", "trophy", a => ShowTopPlayers(a, list), "View the leaderboard");
        if (Weekly?.Current is { } plan)
            Card(list, "Weekly Challenge", "calendar", a => OpenWeekly(a, list), plan.Title, "gold");
        else
            Card(list, "Level Bank", "bank", a => OpenLevelBankMenu(a, list), "Saved levels", badge: s.BankLevel.ToString());
        Card(list, "Other Players", "search", a => OpenPlayerInfoMenu(a, list, false), "Inspect races and skills");
        list.Display(p, 30);
    }

    private void Commands(CCSPlayerController p, IMenu? prev)
    {
        var list = Board(p, "All Commands", "hero_3", prev, "WCS2   /   Quick access");
        void Group(CCSPlayerController a, string title, Action<PanoramaList> fill)
        {
            var group = Board(a, title, "list", list);
            fill(group);
            group.Display(a, 30);
        }
        Card(list, "Race", "next", a => Group(a, "Race", g =>
        {
            Card(g, "Change Race", "next", q => OpenChangeRaceCategories(q, g));
            Card(g, "Race Info", "info", q => OpenRaceInfoCategories(q, g));
            Card(g, "Categories & Favorites", "filter", q => OpenChangeRaceCategories(q, g, categories: true));
        }), "Change & inspect", "blue");
        Card(list, "Skills", "talent_tree", a => Group(a, "Skills", g =>
        {
            Card(g, "Spend Skills", "progress", q => OpenSkills(q, g));
            if (_progression.GetTypedSession(a) is { } player && _registry.GetRace(player.CurrentRaceKey) is { } race)
            {
                Card(g, "Show My Skills", "info", q => RaceDetails(q, race, g));
                Card(g, "Reset Skills", "refresh", q => Confirm(q, g, "Reset Skills?", race.Name,
                    "Return invested points to your current race", target =>
                    {
                        if (_progression.GetTypedSession(target) != player || player.CurrentRaceKey != race.Key) return;
                        _progression.ResetSkills(target);
                        ReturnTo(target, g);
                    }));
            }
        }), "Spend & refund", "gold");
        Card(list, "Shop", "shop", a => OpenShopMenu(a, list), "Items & purchases", "green");
        Card(list, "Player Stats", "stats", a => Profile(a, list), "Rank, top 10 and session");
        Card(list, "Progression", "bank", a => Group(a, "Progression", g =>
        {
            if (Weekly?.Current != null) Card(g, "Weekly Challenge", "trophy", q => OpenWeekly(q, g), "Tasks and rewards", "gold");
            Card(g, "Level Bank", "bank", q => OpenLevelBankMenu(q, g));
            Card(g, "Prestige", "trophy", q => OpenPrestigeMenu(q, g));
        }), "Level bank and prestige");
        Card(list, "Settings", "settings", a => OpenSettingsMenu(a, list), "HUD and controls");
        Card(list, "Help", "info", a => Group(a, "Help", g =>
        {
            Card(g, "Command List", "info", q =>
            {
                var help = Board(q, "Command List", "list", g, "WCS2   /   Chat and console");
                foreach (string line in HelpLines)
                {
                    var parts = line.Split(": ", 2);
                    foreach (var cmd in parts[^1].Split(", !"))
                        Card(help, cmd == parts[^1] || cmd.StartsWith('!') ? cmd : "!" + cmd, "info", null, parts[0]);
                }
                help.Display(q, 30);
            });
            if (Catalog.Pages.ContainsKey("player_info"))
                Card(g, "Player Information", "stats", q => OpenConfigured(q, "player_info", g));
            if (IsWcsAdmin(a)) Card(g, "Administration", "admin", q => AdminHome(q, g, true));
        }), "Show command list");
        list.Display(p, 30);
    }

    private void RaceDetails(CCSPlayerController p, RaceDefinition r, IMenu? prev)
    {
        var s = _progression.GetTypedSession(p)!;
        var rp = s.GetOrPeekRaceProgress(r.Key);
        bool active = s.CurrentRaceKey.Equals(r.Key, StringComparison.OrdinalIgnoreCase);
        var list = Board(p, "Race Info", "dashboard", prev, $"{r.Name}   /   Skills");
        list.Reopen = () => RaceDetails(p, r, prev);
        Card(list, r.Name, RaceIconClass(r, 2)!, a => ShowTopPlayersByRace(a, r.Key, list),
            $"Level {rp.Level}  ·  Prestige {rp.DisplayPrestige}", "blue", active ? "CURRENT" : null);
        foreach (var sk in r.Skills)
        {
            int rank = rp.Skills.GetValueOrDefault(sk.Key);
            Card(list, sk.Name, "skill_" + PanoramaMenus.Icon(sk), a =>
            {
                var details = Board(a, sk.Name, "list", list, r.Name);
                Card(details, sk.Name, "skill_" + PanoramaMenus.Icon(sk), null, sk.Description);
                for (int level = 0; level < Math.Min(100, sk.MaxLevel); ++level)
                    Card(details, $"Level {level + 1}", "progress", null, FormatNextLevelEffect(sk, level) ?? sk.Description);
                details.Display(a, 30);
            }, sk.Description, badge: $"{rank} / {sk.MaxLevel}");
        }
        bool ready = active && _progression.CanPrestigeCurrentRace(p, out _, out _, out _, out _);
        if (active) Card(list, "Prestige", "trophy", a => OpenPrestigeMenu(a, list), "Review rewards and requirements", ready ? "green" : null, ready ? "READY" : null);
        else Card(list, "Top 10", "rank", a => ShowTopPlayersByRace(a, r.Key, list), r.Name);
        list.Display(p, 30);
    }

    internal bool SkillBoard(CCSPlayerController p, IMenu? parent = null)
    {
        if (!Rich(p)) return false;
        var s = _progression.GetTypedSession(p)!;
        if (_registry.GetRace(s.CurrentRaceKey) is not { } r) return false;
        int points = s.CurrentProgress.SpendablePoints(r);
        var list = Board(p, "Skills", r.Skills.Count == 4 ? "hero_4" : "tiles", parent,
            $"{r.Name}   /   {points} skill points available");
        list.Reopen = () => SkillBoard(p, parent);
        bool Valid(CCSPlayerController a) => ReferenceEquals(_progression.GetTypedSession(a), s)
            && _registry.GetRace(s.CurrentRaceKey) == r;
        foreach (var skill in r.Skills)
        {
            int rank = s.GetSkillLevel(skill.Key);
            string label = PanoramaMenus.ActionLabel(points, s.RaceLevel, rank, skill);
            string tone = SkillVisual.IconColor(skill) switch { "blue" => "blue", "red" => "red", _ => "gold" };
            Card(list, skill.Name, "skill_" + PanoramaMenus.Icon(skill), label != "+ 1" ? null : a =>
            {
                if (!Valid(a)) return;
                _progression.TrySpendSkill(a, skill.Key, out string msg);
                _effects.PrintChat(a, msg);
                SkillBoard(a, parent);
            }, $"{rank} / {skill.MaxLevel}", tone, rank >= skill.MaxLevel ? "MAX" : label,
                skill.MaxLevel == 8 && rank > 0 ? $"ui_eighth_{rank}" : $"ui_step_{StatsView.Percent(rank, skill.MaxLevel) / 10}",
                CardSummary(skill.Description, 72));
        }
        Card(list, "Spend All Evenly", "progress", points < 2 ? null : a =>
        {
            if (!Valid(a) || s.CurrentProgress.SpendablePoints(r) < 2) return;
            _progression.SpendAllSkillsEvenly(a, out string msg);
            _effects.PrintChat(a, msg);
            SkillBoard(a, parent);
        }, $"Distribute {points} available points");
        Card(list, "Refund a Skill Point", "refresh", !r.Skills.Any(x => s.GetSkillLevel(x.Key) > 0) ? null :
            a => { if (Valid(a)) OpenRefundSkillMenu(a, list); }, "Choose an invested skill");
        list.Display(p, 30);
        return true;
    }
}
