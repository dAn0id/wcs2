using WCS2.Hud;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CS2MenuManager.API.Class;
using CS2MenuManager.API.Enum;
using CS2MenuManager.API.Interface;
using CS2MenuManager.API.Menu;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using WCS2.Services;
using WCS2.Skills;

namespace WCS2.Menus;

// Builds and renders all WCS player/admin menus (WASD, CenterHTML, Chat, Console) and chat info displays,
// delegating state mutations to progression, shop, registry, and updater services.
public sealed partial class WcsMenuService
{
    internal DamageNumbers Numbers { get; set; } = new();
    private readonly BasePlugin _plugin;
    private WcsConfig _config;
    private readonly RaceRegistry _registry;
    private readonly ProgressionService _progression;
    private readonly ShopService _shop;
    private readonly IWcsRepository _repo;
    private readonly IEffectsService _effects;
    private readonly UpdateService _updater;
    private readonly Action<CCSPlayerController?> _reloadWcs, _reloadAfterPatch;
    private readonly Action<CCSPlayerController?> _validateConfigs;
    // CS2MenuManager treats MenuTime <= 0 as no auto-close timer, keeping admin menus open until explicitly exited
    private const int AdminMenuTime = 0;
    // Tracks the last upgraded skill per (player, race) so reopening !spendskills restores the WASD cursor
    private readonly Dictionary<(ulong SteamId, string RaceKey), string> _lastSpendSkillByPlayer = new();
    // 1 while a menu-triggered database backup is running (double-click guard)
    internal Func<bool>? PrepareBackup { get; set; }
    private int _dbBackupInFlight;
    // Per-player rate limit + in-flight dedup for leaderboard/rank queries (M16)
    internal readonly QueryRateLimiter QueryLimiter = new();

    internal bool TryAcquireQuery(ulong steamId, string kind)
        => QueryLimiter.TryAcquire(steamId, kind, Environment.TickCount64 / 1000.0);

    internal void CompleteQuery(ulong steamId, string kind)
        => QueryLimiter.Complete(steamId, kind);

    public WcsMenuService(
        BasePlugin plugin,
        WcsConfig config,
        RaceRegistry registry,
        ProgressionService progression,
        ShopService shop,
        IWcsRepository repo,
        IEffectsService effects,
        UpdateService updater,
        Action<CCSPlayerController?> reloadWcs,
        Action<CCSPlayerController?> validateConfigs,
        Action<CCSPlayerController?>? reloadAfterPatch = null)
    {
        _plugin = plugin;
        _config = config;
        _registry = registry;
        _progression = progression;
        _shop = shop;
        _repo = repo;
        _effects = effects;
        _updater = updater;
        _reloadWcs = reloadWcs;
        _reloadAfterPatch = reloadAfterPatch ?? reloadWcs;
        _validateConfigs = validateConfigs;
    }

    // --- Session State, Target Verification & Menu Factory ---

    public void UpdateConfig(WcsConfig config) => _config = config;

    public void ClearPlayerState(ulong steamId)
    {
        if (_lastSpendSkillByPlayer.Count == 0) return;
        List<(ulong SteamId, string RaceKey)>? toRemove = null;
        foreach (var key in _lastSpendSkillByPlayer.Keys)
        {
            if (key.SteamId == steamId)
            {
                toRemove ??= new List<(ulong, string)>();
                toRemove.Add(key);
            }
        }
        if (toRemove != null)
        {
            foreach (var key in toRemove)
                _lastSpendSkillByPlayer.Remove(key);
        }
    }

    public void ClearAllTransientState() => _lastSpendSkillByPlayer.Clear();

    // Steps through ScrollDown/ScrollUp rather than mutating internal cursor fields directly so CS2MenuManager's scroll window stays aligned
    private void MoveWasdCursor(WasdMenuInstance wasd, int fallbackCurrentIndex, int targetIndex)
    {
        int count = wasd.Menu.ItemOptions.Count;
        if (count == 0) return;
        targetIndex = Math.Clamp(targetIndex, 0, count - 1);

        int currentIndex;
        if (WcsDescriptionWasdMenuInstance.TryGetChoiceIndex(wasd, out int actualIdx))
        {
            if (actualIdx < 0 || actualIdx >= count)
            {
                wasd.Reset();
                currentIndex = 0;
            }
            else
            {
                currentIndex = actualIdx;
            }
        }
        else
        {
            currentIndex = Math.Clamp(fallbackCurrentIndex, 0, count - 1);
        }

        if (targetIndex > currentIndex)
        {
            int steps = targetIndex - currentIndex;
            for (int i = 0; i < steps; i++)
                Runtime.ScrollWasdDown(wasd);
        }
        else if (targetIndex < currentIndex)
        {
            int steps = currentIndex - targetIndex;
            for (int i = 0; i < steps; i++)
                Runtime.ScrollWasdUp(wasd);
        }
    }

    // Re-verifies a captured (slot, steamId, isBot) tuple on menu click/async return to guard against disconnects or slot reuse
    private CCSPlayerController? ResolveVerifiedTarget(int slot, ulong steamId, bool isBot)
    {
        var p = World.Find(slot);
        if (p == null || !World.EntityValid(p) || !World.Connected(p))
            return null;
        if (World.IsBot(p) != isBot)
            return null;
        if (!isBot && World.SteamId(p) != steamId)
            return null;
        return p;
    }

    public bool IsWcsAdmin(CCSPlayerController player)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return false;
        ulong steamId = World.SteamId(player);
        if (steamId != 0 && _config.AdminSteamIds.Contains(steamId)) return true;
        return Runtime.HasPermission(player, "@css/root")
            || Runtime.HasPermission(player, "@wcs/admin");
    }

    internal Action<CCSPlayerController, PanoramaList> ShowList { get; set; } = null!;
    internal Func<int, bool> PanoramaAvailable { get; set; } = _ => false;
    internal bool UsesPanorama(CCSPlayerController player) => PanoramaAvailable(World.Slot(player));

    internal bool CanViewAdminList(CCSPlayerController player, PanoramaList list)
        => list.RootOnly ? Runtime.IsRoot(_updater, player) : IsWcsAdmin(player);

    internal void ShowClassicList(CCSPlayerController p, PanoramaList list)
    {
        if (list.Admin && !CanViewAdminList(p, list)) return;
        if (list.Definition != null) { OpenConfigured(p, list.Definition.Id, list.PrevMenu, classic: true); return; }
        if (list.Settings) { OpenSettingsMenu(p); return; }
        var menu = CreateMenu(p, list.Title, list.PrevMenu, classic: true);
        foreach (var option in list.ItemOptions)
        {
            menu.ItemOptions.Add(option);
            SetOptionDescription(menu, option, list.Details.GetValueOrDefault(option));
        }
        if (list.Admin) DisplayAdminMenu(menu, p, list.Page * list.Capacity);
        else menu.Display(p, 30);
    }

    internal MenuRuntime Runtime { get; init; } = new();
    private Skills.Primitives.SkillWorld World => _progression.World;

    private BaseMenu CreateMenu(CCSPlayerController player, string title, IMenu? prevMenu = null, bool classic = false, bool settings = false)
    {
        var session = _progression.GetTypedSession(player);
        var menu = Runtime.Create(title, _plugin, session?.MenuType ?? _config.DefaultMenuType,
            session?.MenuSelectKey, !classic && UsesPanorama(player) ? ShowList : null);
        if (menu is PanoramaList panel) panel.Settings = settings;
        menu.PrevMenu = prevMenu;
        return menu;
    }

    private static void SetOptionDescription(BaseMenu menu, ItemOption option, string? description, string? detail = null)
    {
        if (menu is PanoramaList list)
            list.Details[option] = string.Join("  /  ", new[] { description, detail }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (menu is WcsDescriptionWasdMenu descMenu)
            descMenu.SetDescription(option, description, detail);
    }

    // --- Skill Upgrade Preview Formatting ---

    private static string FmtNum(float v)
        => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    // A standalone jump starts at 1x. The primitive clamps its contribution
    // before PlayerStateManager applies the combined multiplier cap.
    private static float PreviewJump(float value, bool additive)
        => Math.Clamp(Math.Clamp(value, 0.1f, 3f) + (additive ? 1f : 0f), 1f, 3.5f);

    // Builds a concise "Lvl N: ..." delta line (capped at 3 stat changes) for the WASD spend-skills footer
    internal static string? FormatNextLevelEffect(SkillDefinition skill, int currentLevel)
    {
        if (currentLevel >= skill.MaxLevel)
            return null;

        int nextLevel = currentLevel + 1;
        bool isFirst = currentLevel <= 0;
        var parts = new List<string>(3);

        void AddPart(string text)
        {
            if (parts.Count < 3 && !string.IsNullOrWhiteSpace(text))
                parts.Add(text);
        }

        // 1. Skill-level chance scaling
        if (skill.Chances.Count > 0)
        {
            float nextCh = skill.GetChance(nextLevel);
            if (isFirst)
            {
                if (nextCh < 100f)
                    AddPart($"Chance 0% → {FmtNum(nextCh)}%");
            }
            else
            {
                float curCh = skill.GetChance(currentLevel);
                if (MathF.Abs(nextCh - curCh) > 0.01f)
                    AddPart($"Chance {FmtNum(curCh)}% → {FmtNum(nextCh)}%");
            }
        }

        // 2. Action level_values scaling
        foreach (var action in skill.Actions)
        {
            string type = action.Type.Trim().ToLowerInvariant();
            bool handledPoisonSmokeSummary = false;
            if (type == "poison_smoke" && isFirst)
            {
                bool hasDmgKey = action.LevelValues.ContainsKey("damage") || action.Params.ContainsKey("damage");
                bool hasDptKey = action.LevelValues.ContainsKey("damage_per_tick") || action.Params.ContainsKey("damage_per_tick");
                float nDmg = hasDmgKey
                    ? action.GetLevelFloat("damage", nextLevel, 5f)
                    : hasDptKey
                        ? action.GetLevelFloat("damage_per_tick", nextLevel, 5f)
                        : 5f;
                float nIv = action.GetLevelFloat("interval", nextLevel, 0.5f);
                float nRad = action.GetLevelFloat("radius", nextLevel, 150f);
                AddPart($"{FmtNum(nDmg)} dmg/{FmtNum(nIv)}s ({FmtNum(nRad)}u)");
                handledPoisonSmokeSummary = true;
            }
            else if (isFirst && action.LevelValues.Count == 0)
            {
                switch (type)
                {
                    case "armor":
                    {
                        int nAmt = action.GetLevelInt("amount", nextLevel, 0);
                        string armorMode = action.GetString("mode", "add").Trim().ToLowerInvariant();
                        string helmetSuffix = action.GetBool("helmet", false) ? " (+Helmet)" : "";
                        if (nAmt != 0 || (armorMode == "set" && action.Params.ContainsKey("amount")))
                            AddPart(armorMode == "set" ? $"{nAmt} Armor{helmetSuffix}" : $"{(nAmt > 0 ? "+" : "")}{nAmt} Armor{helmetSuffix}");
                        break;
                    }
                    case "hex_chicken":
                    {
                        float nDur = action.GetLevelFloat("duration", nextLevel, 2.5f);
                        float nAmp = action.GetLevelFloat("damage_amp", nextLevel, 1.2f);
                        float ampPct = (nAmp - 1f) * 100f;
                        AddPart(ampPct > 0.5f ? $"Hex {FmtNum(nDur)}s (+{FmtNum(ampPct)}% Dmg)" : $"Hex {FmtNum(nDur)}s");
                        break;
                    }
                    case "spirit_walk":
                    {
                        float nDur = action.GetLevelFloat("duration", nextLevel, 2.5f);
                        float nSpd = (action.GetLevelFloat("speed_multiplier", nextLevel, 1.45f) - 1f) * 100f;
                        AddPart(nSpd > 0.5f ? $"Spirit {FmtNum(nDur)}s (+{FmtNum(nSpd)}% Spd)" : $"Spirit {FmtNum(nDur)}s");
                        break;
                    }
                    case "soul_harvest":
                    {
                        float nRad = action.GetLevelFloat("radius", nextLevel, 400f);
                        int nMax = action.GetLevelInt("max_stacks", nextLevel, 5);
                        AddPart($"Harvest up to {nMax} Souls ({FmtNum(nRad)}u)");
                        break;
                    }
                    case "decoy_teleport":
                    {
                        string trigOn = action.GetString("trigger_on", "land").Trim().ToLowerInvariant();
                        float nDist = action.GetLevelFloat("max_distance", nextLevel, 2500f);
                        string modeTag = trigOn == "detonate" ? "Detonate" : "Land";
                        AddPart(nDist > 0f ? $"Decoy TP ({modeTag}, {FmtNum(nDist)}u)" : $"Decoy TP ({modeTag})");
                        break;
                    }
                }
            }

            if (action.LevelValues.Count == 0)
                continue;

            string mode = action.GetString("mode", type == "longjump" ? "add" : "set").Trim().ToLowerInvariant();

            // Paired min/max damage (e.g. bonus_damage, reflect_damage)
            bool hasDmgPair = action.LevelValues.ContainsKey("min_damage") && action.LevelValues.ContainsKey("max_damage");
            if (hasDmgPair)
            {
                float nMin = action.GetLevelFloat("min_damage", nextLevel, 0f);
                float nMax = action.GetLevelFloat("max_damage", nextLevel, 0f);
                if (isFirst)
                {
                    AddPart($"Dmg 0 → {FmtNum(nMin)}-{FmtNum(nMax)}");
                }
                else
                {
                    float cMin = action.GetLevelFloat("min_damage", currentLevel, 0f);
                    float cMax = action.GetLevelFloat("max_damage", currentLevel, 0f);
                    if (MathF.Abs(nMin - cMin) > 0.01f || MathF.Abs(nMax - cMax) > 0.01f)
                        AddPart($"Dmg {FmtNum(cMin)}-{FmtNum(cMax)} → {FmtNum(nMin)}-{FmtNum(nMax)}");
                }
            }

            // Paired mirror_min/mirror_max (damage_absorb)
            bool hasMirrorPair = action.LevelValues.ContainsKey("mirror_min") && action.LevelValues.ContainsKey("mirror_max");
            if (hasMirrorPair)
            {
                float nMin = action.GetLevelFloat("mirror_min", nextLevel, 0f);
                float nMax = action.GetLevelFloat("mirror_max", nextLevel, 0f);
                if (isFirst)
                {
                    AddPart($"Reflect 0 → {FmtNum(nMin)}-{FmtNum(nMax)}");
                }
                else
                {
                    float cMin = action.GetLevelFloat("mirror_min", currentLevel, 0f);
                    float cMax = action.GetLevelFloat("mirror_max", currentLevel, 0f);
                    if (MathF.Abs(nMin - cMin) > 0.01f || MathF.Abs(nMax - cMax) > 0.01f)
                        AddPart($"Reflect {FmtNum(cMin)}-{FmtNum(cMax)} → {FmtNum(nMin)}-{FmtNum(nMax)}");
                }
            }

            // Format remaining individual level_values keys into human-readable units per action type
            foreach (var key in action.LevelValues.Keys)
            {
                string k = key.ToLowerInvariant();
                if (hasDmgPair && (k == "min_damage" || k == "max_damage")) continue;
                if (hasMirrorPair && (k == "mirror_min" || k == "mirror_max")) continue;
                if (handledPoisonSmokeSummary && k is "damage" or "damage_per_tick" or "interval" or "radius") continue;

                float nextVal = action.GetLevelFloat(key, nextLevel, 0f);
                float curVal = isFirst ? 0f : action.GetLevelFloat(key, currentLevel, 0f);
                if (type == "longjump" && k == "multiplier")
                {
                    nextVal = PreviewJump(nextVal, mode == "add");
                    curVal = isFirst ? 1f : PreviewJump(curVal, mode == "add");
                }
                if (!isFirst && MathF.Abs(nextVal - curVal) <= 0.001f)
                    continue;

                switch (type)
                {
                    case "armor" when k == "amount":
                    {
                        string armorMode = action.GetString("mode", "add").Trim().ToLowerInvariant();
                        string helmetSuffix = action.GetBool("helmet", false) ? " (+Helmet)" : "";
                        string curStr = armorMode == "set" ? $"{FmtNum(curVal)} Armor" : $"{(curVal > 0f ? "+" : "")}{FmtNum(curVal)} Armor";
                        string nextStr = armorMode == "set" ? $"{FmtNum(nextVal)} Armor" : $"{(nextVal > 0f ? "+" : "")}{FmtNum(nextVal)} Armor";
                        AddPart(isFirst ? $"{nextStr}{helmetSuffix}" : $"{curStr} → {nextStr}{helmetSuffix}");
                        break;
                    }
                    case "speed" when k == "value":
                    {
                        if (mode == "add")
                        {
                            float cPct = curVal * 100f;
                            float nPct = nextVal * 100f;
                            AddPart($"Speed +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        }
                        else if (mode == "multiply" || nextVal < 1.0f || (!isFirst && curVal < 1.0f))
                        {
                            float cPct = isFirst ? 100f : curVal * 100f;
                            float nPct = nextVal * 100f;
                            AddPart($"Speed {FmtNum(cPct)}% → {FmtNum(nPct)}%");
                        }
                        else
                        {
                            float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                            float nPct = (nextVal - 1f) * 100f;
                            AddPart($"Speed +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        }
                        break;
                    }
                    case "gravity" when k == "value":
                    {
                        if (mode == "subtract")
                        {
                            float cPct = curVal * 100f;
                            float nPct = nextVal * 100f;
                            AddPart($"Gravity -{FmtNum(cPct)}% → -{FmtNum(nPct)}%");
                        }
                        else
                        {
                            float cPct = isFirst ? 100f : curVal * 100f;
                            float nPct = nextVal * 100f;
                            AddPart($"Gravity {FmtNum(cPct)}% → {FmtNum(nPct)}%");
                        }
                        break;
                    }
                    case "invisibility" when k == "alpha":
                    {
                        float cInvis = isFirst ? 0f : MathF.Round((255f - curVal) / 255f * 100f);
                        float nInvis = MathF.Round((255f - nextVal) / 255f * 100f);
                        AddPart($"Invis {FmtNum(cInvis)}% → {FmtNum(nInvis)}%");
                        break;
                    }
                    case "damage_resistance" when k == "resistance":
                        AddPart($"{action.ResolveDamageType()} resistance {FmtNum(curVal * 100f)}% \u2192 {FmtNum(nextVal * 100f)}%");
                        break;
                    case "damage_absorb" when k == "absorb":
                    {
                        AddPart($"Absorb {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "evasion" when k == "chance":
                    {
                        AddPart($"Evasion {FmtNum(curVal)}% → {FmtNum(nextVal)}%");
                        break;
                    }
                    case "aura" when k == "value":
                    {
                        string eff = action.GetString("effect", "burn").ToLowerInvariant();
                        if (eff == "slow")
                            AddPart($"Speed {FmtNum(isFirst ? 100f : curVal * 100f)}% → {FmtNum(nextVal * 100f)}%");
                        else if (eff == "heal")
                            AddPart($"Heal {FmtNum(curVal)} → {FmtNum(nextVal)} HP");
                        else if (eff == "freeze")
                            AddPart($"Freeze {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        else
                            AddPart($"Dmg {FmtNum(curVal)} → {FmtNum(nextVal)}");
                        break;
                    }
                    case "archon" when k == "damage_multiplier":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart($"Dmg +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "archon" when k == "speed_multiplier":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart($"Speed +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "archon" when k == "attack_speed":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart($"RoF +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "archon" when k == "damage_absorb":
                    {
                        AddPart($"Absorb {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "archon" when k == "blast_damage":
                    {
                        AddPart($"Blast {FmtNum(curVal)} → {FmtNum(nextVal)} dmg");
                        break;
                    }
                    case "cheat_death" when k == "survive_hp":
                    {
                        AddPart($"Survive {FmtNum(curVal)} → {FmtNum(nextVal)} HP");
                        break;
                    }
                    case "cheat_death" when k == "invuln_duration":
                    {
                        AddPart($"Invuln {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "chain_lightning" when k == "max_jumps":
                    {
                        AddPart($"Jumps {FmtNum(curVal)} → {FmtNum(nextVal)}");
                        break;
                    }
                    case "chain_lightning" when k == "jump_radius":
                    {
                        AddPart($"Jump {FmtNum(curVal)} → {FmtNum(nextVal)}u");
                        break;
                    }
                    case "chain_lightning" when k == "damage_decay":
                    {
                        AddPart($"Damage retained {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "swap_position" when k == "range":
                    {
                        AddPart($"Swap Range {FmtNum(curVal)} → {FmtNum(nextVal)}u");
                        break;
                    }
                    case "attack_speed" when k == "multiplier":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart($"RoF +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "no_recoil" when k == "duration":
                    {
                        AddPart($"No Recoil {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "give_xp" when k == "amount":
                    {
                        AddPart($"XP +{FmtNum(curVal)} → +{FmtNum(nextVal)}");
                        break;
                    }
                    case "headshot_block" when k == "charges":
                    {
                        AddPart($"HS Block {FmtNum(curVal)} → {FmtNum(nextVal)}");
                        break;
                    }
                    case "poison_smoke" when k is "damage" or "damage_per_tick":
                    {
                        float nIv = action.GetLevelFloat("interval", nextLevel, 0.5f);
                        AddPart($"Poison {FmtNum(curVal)} → {FmtNum(nextVal)} dmg/{FmtNum(nIv)}s");
                        break;
                    }
                    case "poison_smoke" when k == "slow_amount":
                    {
                        AddPart(isFirst
                            ? $"Slow {FmtNum(nextVal * 100f)}%"
                            : $"Slow {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "poison_smoke" when k == "max_cloud_duration":
                    {
                        AddPart(isFirst
                            ? $"Cloud {FmtNum(nextVal)}s"
                            : $"Cloud {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "hex_chicken" when k == "duration":
                    {
                        AddPart(isFirst
                            ? $"Hex {FmtNum(nextVal)}s"
                            : $"Hex {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "hex_chicken" when k == "damage_amp":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart(isFirst
                            ? $"Dmg Amp +{FmtNum(nPct)}%"
                            : $"Dmg Amp +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "hex_chicken" when k == "range":
                    {
                        AddPart(isFirst
                            ? $"Hex Range {FmtNum(nextVal)}u"
                            : $"Hex Range {FmtNum(curVal)} → {FmtNum(nextVal)}u");
                        break;
                    }
                    case "spirit_walk" when k == "duration":
                    {
                        AddPart(isFirst
                            ? $"Spirit {FmtNum(nextVal)}s"
                            : $"Spirit {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "spirit_walk" when k == "speed_multiplier":
                    {
                        float cPct = isFirst ? 0f : (curVal - 1f) * 100f;
                        float nPct = (nextVal - 1f) * 100f;
                        AddPart(isFirst
                            ? $"Speed +{FmtNum(nPct)}%"
                            : $"Speed +{FmtNum(cPct)}% → +{FmtNum(nPct)}%");
                        break;
                    }
                    case "spirit_walk" when k == "alpha":
                    {
                        float cInvis = isFirst ? 0f : MathF.Round((255f - curVal) / 255f * 100f);
                        float nInvis = MathF.Round((255f - nextVal) / 255f * 100f);
                        AddPart(isFirst
                            ? $"Invis {FmtNum(nInvis)}%"
                            : $"Invis {FmtNum(cInvis)}% → {FmtNum(nInvis)}%");
                        break;
                    }
                    case "soul_harvest" when k == "radius":
                    {
                        AddPart(isFirst
                            ? $"Radius {FmtNum(nextVal)}u"
                            : $"Radius {FmtNum(curVal)} → {FmtNum(nextVal)}u");
                        break;
                    }
                    case "soul_harvest" when k == "max_stacks":
                    {
                        AddPart(isFirst
                            ? $"Max {FmtNum(nextVal)} Souls"
                            : $"Souls {FmtNum(curVal)} → {FmtNum(nextVal)}");
                        break;
                    }
                    case "soul_harvest" when k == "damage":
                    {
                        AddPart(isFirst
                            ? $"Dmg {FmtNum(nextVal)}/soul"
                            : $"Dmg {FmtNum(curVal)} → {FmtNum(nextVal)}");
                        break;
                    }
                    case "soul_harvest" when k == "duration":
                    {
                        AddPart(isFirst
                            ? $"Buff {FmtNum(nextVal)}s"
                            : $"Buff {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    case "soul_harvest" when k == "hp_per_stack":
                    {
                        AddPart(isFirst
                            ? $"+{FmtNum(nextVal)} HP/soul"
                            : $"HP/soul +{FmtNum(curVal)} → +{FmtNum(nextVal)}");
                        break;
                    }
                    case "soul_harvest" when k == "damage_bonus_per_stack":
                    {
                        AddPart(isFirst
                            ? $"+{FmtNum(nextVal * 100f)}% Dmg/soul"
                            : $"Dmg/soul +{FmtNum(curVal * 100f)}% → +{FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "soul_harvest" when k == "speed_bonus_per_stack":
                    {
                        AddPart(isFirst
                            ? $"+{FmtNum(nextVal * 100f)}% Spd/soul"
                            : $"Spd/soul +{FmtNum(curVal * 100f)}% → +{FmtNum(nextVal * 100f)}%");
                        break;
                    }
                    case "decoy_teleport" when k == "max_distance":
                    {
                        AddPart(isFirst
                            ? $"Decoy TP {FmtNum(nextVal)}u"
                            : $"Decoy TP {FmtNum(curVal)} → {FmtNum(nextVal)}u");
                        break;
                    }
                    case "decoy_teleport" when k == "duration":
                    {
                        AddPart(isFirst
                            ? $"Decoy TP {FmtNum(nextVal)}s"
                            : $"Decoy TP {FmtNum(curVal)}s → {FmtNum(nextVal)}s");
                        break;
                    }
                    default:
                    {
                        string formatted = k switch
                        {
                            "percent" when type == "vampiric" => $"Lifesteal {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%",
                            "multiplier" when type == "bounty_contract" => $"Reward {FmtNum(isFirst ? 1f : curVal)}x → {FmtNum(nextVal)}x",
                            "clip_multiplier" => $"Magazine {FmtNum(isFirst ? 1f : curVal)}x → {FmtNum(nextVal)}x",
                            "clip" => $"Magazine {FmtNum(curVal)} → {FmtNum(nextVal)} rounds",
                            "reserve" => $"Reserve {FmtNum(curVal)} → {FmtNum(nextVal)} rounds",
                            "cost" => $"Cost ${FmtNum(curVal)} → ${FmtNum(nextVal)}",
                            "victim_limit" => $"Limit ${FmtNum(curVal)} → ${FmtNum(nextVal)}",
                            "capacity" when type == "energy_shield" => $"Shield {FmtNum(curVal)} → {FmtNum(nextVal)} HP",
                            "regen_per_second" => $"Regen {FmtNum(curVal)} → {FmtNum(nextVal)} HP/s",
                            "delay" or "regen_delay" => $"Delay {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "levels" => $"Levels {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "bonus_levels" => $"Bonus levels {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "bonus_chance" => $"Bonus chance {FmtNum(curVal)}% → {FmtNum(nextVal)}%",
                            "shake_duration" => $"Shake {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "heal" => $"Heal {FmtNum(curVal)} → {FmtNum(nextVal)} HP",
                            "health" when type == "revive_teammate" => $"Revive {FmtNum(curVal)} → {FmtNum(nextVal)} HP",
                            "count" when type == "revive_teammate" => $"Revives {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "seconds" when type == "rewind" => $"Rewind {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "amount" when type is "steal_cash" or "pickpocket" => $"Steal ${FmtNum(curVal)} → ${FmtNum(nextVal)}",
                            "amount" when type == "give_xp" => $"XP +{FmtNum(curVal)} → +{FmtNum(nextVal)}",
                            "amount" when type is "health" or "cash_to_health" or "regen" or "vampiric" => $"HP {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "bonus_hp" or "min_heal" or "max_heal" => $"HP {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "armor" => $"Armor {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "damage" => $"Dmg {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "damage_per_tick" => $"Burn {FmtNum(curVal)} → {FmtNum(nextVal)}/t",
                            "duration" => $"{FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "interval" => isFirst ? $"Interval {FmtNum(nextVal)}s" : $"Interval {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "cooldown" or "seconds" => isFirst ? $"CD {FmtNum(nextVal)}s" : $"CD {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            "chance" => $"Chance {FmtNum(curVal)}% → {FmtNum(nextVal)}%",
                            "percent" => type == "splash_damage" ? $"Splash {FmtNum(curVal)}% → {FmtNum(nextVal)}%" : $"{FmtNum(curVal)}% → {FmtNum(nextVal)}%",
                            "radius" => $"Radius {FmtNum(curVal)} → {FmtNum(nextVal)}u",
                            "range" => $"Range {FmtNum(curVal)} → {FmtNum(nextVal)}u",
                            "max_distance" => $"Max Dist {FmtNum(curVal)} → {FmtNum(nextVal)}u",
                            "max_targets" => $"Targets {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "max_stacks" => $"Stacks {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "max_jumps" => $"Jumps {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "jump_radius" => $"Jump {FmtNum(curVal)} → {FmtNum(nextVal)}u",
                            "damage_decay" => $"Decay {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%",
                            "damage_amp" => $"Dmg Amp +{FmtNum(isFirst ? 0f : (curVal - 1f) * 100f)}% → +{FmtNum((nextVal - 1f) * 100f)}%",
                            "hp_per_stack" => $"HP/stack +{FmtNum(curVal)} → +{FmtNum(nextVal)}",
                            "damage_bonus_per_stack" => $"Dmg/stack +{FmtNum(curVal * 100f)}% → +{FmtNum(nextVal * 100f)}%",
                            "speed_bonus_per_stack" => $"Spd/stack +{FmtNum(curVal * 100f)}% → +{FmtNum(nextVal * 100f)}%",
                            "charges" => $"Charges {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "multiplier" when type == "longjump" => $"Jump {FmtNum(curVal)}x → {FmtNum(nextVal)}x",
                            "force" or "outward" => $"Force {FmtNum(curVal)} → {FmtNum(nextVal)}",
                            "scale" => $"Scale {FmtNum(isFirst ? 1f : curVal)}x → {FmtNum(nextVal)}x",
                            "damage_multiplier" => $"Dmg +{FmtNum(isFirst ? 0f : (curVal - 1f) * 100f)}% → +{FmtNum((nextVal - 1f) * 100f)}%",
                            "speed_multiplier" => $"Speed +{FmtNum(isFirst ? 0f : (curVal - 1f) * 100f)}% → +{FmtNum((nextVal - 1f) * 100f)}%",
                            "attack_speed" => $"RoF +{FmtNum(isFirst ? 0f : (curVal - 1f) * 100f)}% → +{FmtNum((nextVal - 1f) * 100f)}%",
                            "damage_absorb" => $"Absorb {FmtNum(curVal * 100f)}% → {FmtNum(nextVal * 100f)}%",
                            "blast_damage" => $"Blast {FmtNum(curVal)} → {FmtNum(nextVal)} dmg",
                            "survive_hp" => $"Survive {FmtNum(curVal)} → {FmtNum(nextVal)} HP",
                            "invuln_duration" => $"Invuln {FmtNum(curVal)}s → {FmtNum(nextVal)}s",
                            _ => $"{key.Replace('_', ' ')} {FmtNum(curVal)} → {FmtNum(nextVal)}"
                        };
                        AddPart(formatted);
                        break;
                    }
                }
            }
        }

        // 3. Skill-level cooldown scaling
        if (skill.Cooldowns.Count > 0)
        {
            float nextCd = skill.GetCooldown(nextLevel);
            if (isFirst)
            {
                if (nextCd > 0f)
                    AddPart($"CD {FmtNum(nextCd)}s");
            }
            else
            {
                float curCd = skill.GetCooldown(currentLevel);
                if (MathF.Abs(nextCd - curCd) > 0.01f)
                    AddPart($"CD {FmtNum(curCd)}s → {FmtNum(nextCd)}s");
            }
        }

        return parts.Count > 0
            ? $"Lvl {nextLevel}: {string.Join(" | ", parts)}"
            : $"Lvl {nextLevel}: Upgrades {skill.Name}";
    }

    // --- Player Menus (Main, Races, Skills, Shop) ---

    public void OpenMainMenu(CCSPlayerController player) => OpenCommands(player, null);

    private void OpenCommands(CCSPlayerController player, IMenu? parent)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        string prestigeBadge = session != null && session.CurrentRacePrestige > 0 ? $" ★{session.CurrentRacePrestige}" : string.Empty;
        string subtitle = race != null && session != null
            ? $"WCS Menu | {race.Name}{prestigeBadge} (Lvl {session.RaceLevel})"
            : "WCS Main Menu";

        int points = session == null || race == null ? 0 : session.CurrentProgress.SpendablePoints(race);
        var menu = CreateMenu(player, subtitle, parent, classic: parent == null);
        menu.AddItem("Change Race", (p, _) => OpenChangeRaceCategories(p, menu));
        menu.AddItem($"Spend Skills ({points} pts)", (p, _) =>
        {
            OpenSkills(p, menu);
        });
        menu.AddItem("Show My Skills", (p, _) => PrintMySkills(p));
        menu.AddItem("Reset Skills", (p, _) => _progression.ResetSkills(p));

        bool canPrestige = _progression.CanPrestigeCurrentRace(player, out _, out int curPrestige, out _, out _);
        string prestigeLabel = canPrestige
            ? "Prestige Race [Ready]"
            : curPrestige > 0
                ? $"Prestige Race (★{curPrestige})"
                : "Prestige Race";
        menu.AddItem(prestigeLabel, (p, _) => OpenPrestigeMenu(p, menu));

        menu.AddItem("Shop Menu", (p, _) => OpenShopMenu(p, menu));
        menu.AddItem("Race Info", (p, _) => OpenRaceInfoCategories(p, menu));
        menu.AddItem("Player Info", (p, _) => OpenPlayerInfoMenu(p, menu));
        menu.AddItem($"Level Bank ({session?.BankLevel ?? 0} lvls)", (p, _) => OpenLevelBankMenu(p, menu));
        menu.AddItem("WCS Top 10", (p, _) => ShowTopPlayers(p));
        menu.AddItem("My Rank & XP", (p, _) => ShowMyRank(p));
        menu.AddItem("Settings (Menu / Ultimate Bind)", (p, _) => OpenSettingsMenu(p, menu));
        menu.AddItem("WCS Help", (p, _) => PrintHelp(p));

        if (IsWcsAdmin(player))
        {
            menu.AddItem("[Admin] WCS Admin", (p, _) => OpenAdminMenu(p, menu));
        }

        menu.Display(player, 30);
    }

    public void OpenPrestigeMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null) return;

        bool canPrestige = _progression.CanPrestigeCurrentRace(
            player,
            out string reason,
            out int curPrestige,
            out int maxedSkills,
            out int totalSkills);

        string openedRaceKey = race.Key;
        string openedRaceName = race.Name;
        string title = curPrestige > 0
            ? $"Prestige: {race.Name} (★{curPrestige})"
            : $"Prestige: {race.Name}";
        var menu = CreateMenu(player, title, prev);

        void ApplyPrestige(CCSPlayerController p)
        {
            ClosePanel?.Invoke(p);
            var curSession = _progression.GetTypedSession(p);
            if (curSession == null || !curSession.CurrentRaceKey.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase))
            {
                _effects.PrintChat(p, "Your active race changed. Reopen !prestige to confirm.");
                Runtime.Close(p);
                return;
            }

            if (!_progression.TryPrestigeCurrentRace(p, out string msg, out int newPrestige, out int bankAwarded))
            {
                _effects.PrintChat(p, msg);
                Runtime.Close(p);
                return;
            }

            _effects.PlayNotificationSound(p, "UI.XP.LevelUp");
            if (_config.LevelUpEffect && World.PawnAlive(p) && World.CloneOrigin(p) is { } origin)
            {
                _effects.DrawHelix(origin, 56f, 110f, System.Drawing.Color.BlueViolet, System.Drawing.Color.Gold, 1.6f, 3.0f, doubleHelix: true, turns: 1.75f);
                _effects.DrawPillar(origin, 52f, 220f, System.Drawing.Color.Gold, 1.5f, rays: 5, width: 3.5f);
                _effects.PlaySkillFx(SkillFx.Prestige, origin, p);
                _effects.SpawnParticle(origin, "particles/ui/ui_electric_exp_glow.vpcf", 2.2f);
                _effects.SpawnParticle(origin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.8f);
            }

            _effects.PrintChat(p, msg);
            Runtime.PrintAll(
                $" {ChatColors.Gold}{_config.ChatPrefix} {ChatColors.LightBlue}{World.Name(p)}{ChatColors.Default} prestiged {ChatColors.Green}{openedRaceName}{ChatColors.Default} to {ChatColors.Gold}★{newPrestige}{ChatColors.Default} (+{bankAwarded} Level Bank)!");
            Runtime.Close(p);
        }

        if (menu is PanoramaList preview && Rich(player))
        {
            preview.Title = "Prestige";
            preview.Context = race.Name + "   /   Review before confirming";
            preview.Layout = "hero_2";
            var (used,max) = Ranks(session,race);
            Card(preview,"Next Prestige","trophy",null,$"Tier {(long)curPrestige+1}","gold");
            Card(preview,"Level Bank","bank",null,$"+{_config.PrestigeBankBonus} levels","green");
            Card(preview,"Skill ranks","talent_tree",a => OpenSkills(a,preview),$"{used} / {max} invested",
                badge: used == max ? "MAX" : null, meter:$"ui_step_{StatsView.Percent(used,max)/10}");
            Card(preview,"Race reset","refresh",null,"Your race level and allocated skills will reset.");
            Card(preview,"Continue","next",canPrestige ? a => Confirm(a,preview,"Confirm Prestige?",race.Name,
                "Reset race level and skills",q =>
                {
                    if (_progression.GetTypedSession(q) != session || session.CurrentRaceKey != openedRaceKey
                        || session.CurrentRacePrestige != curPrestige) return;
                    ApplyPrestige(q);
                }) : null,canPrestige ? "Review the final confirmation" : reason,"red");
            Card(preview,"Cancel","back",a => ReturnTo(a,prev),"Keep your current progression");
            preview.Display(player,30);
            return;
        }

        if (canPrestige)
        {
            long nextPrestige = (long)curPrestige + 1;
            var infoOpt = menu.AddItem(
                $"Reset to Lv.0 -> ★{nextPrestige} + {_config.PrestigeBankBonus} Bank Lvls",
                (_, _) => { },
                DisableOption.DisableShowNumber);
            SetOptionDescription(menu, infoOpt, "All unlocked races stay safe (Total Level preserved).");

            var confirmOpt = menu.AddItem($">> Confirm Prestige (★{nextPrestige})", (p, _) => ApplyPrestige(p));
            SetOptionDescription(
                menu,
                confirmOpt,
                $"Resets {race.Name} to Lv.0 for ★{nextPrestige} badge + {_config.PrestigeBankBonus} Bank Lvls.",
                "Unlocked races are never lost.");

            menu.AddItem("Cancel", (p, _) =>
            {
                if (prev != null && !UsesPanorama(p))
                    OpenMainMenu(p);
                else
                    Runtime.Close(p);
            });
        }
        else
        {
            var statusOpt = menu.AddItem(
                $"Progress: {maxedSkills}/{totalSkills} skills maxed (★{curPrestige})",
                (_, _) => { },
                DisableOption.DisableShowNumber);
            SetOptionDescription(menu, statusOpt, reason);

            var rewardOpt = menu.AddItem(
                $"Reward: ★{(long)curPrestige + 1} Badge + {_config.PrestigeBankBonus} Bank Lvls",
                (_, _) => { },
                DisableOption.DisableShowNumber);
            SetOptionDescription(menu, rewardOpt, "Resets current race to Lv.0 while keeping all unlocked races.");

            var reqOpt = menu.AddItem(
                $"Requirement: {reason}",
                (_, _) => { },
                DisableOption.DisableShowNumber);
            SetOptionDescription(menu, reqOpt, "Max every skill on your current race to unlock Prestige.");
        }

        menu.Display(player, 30);
    }

    internal static string? RaceIconClass(RaceDefinition race, int uiVersion)
    {
        if (uiVersion != 2) return null;
        string key = (string.IsNullOrWhiteSpace(race.Icon) ? "race_" + race.Key : race.Icon.Trim()).ToLowerInvariant();
        return key.StartsWith("race_", StringComparison.Ordinal) && MenuIcons.Keys.Contains(key)
            ? "ui_icon_" + key : "ui_icon_race_custom";
    }

    private void SetRaceIcon(BaseMenu menu, ItemOption option, RaceDefinition race)
    {
        if (menu is PanoramaList panel && RaceIconClass(race, Catalog.Settings.UiVersion) is { } icon)
            panel.ShopIcons[option] = icon;
    }

    public void OpenChangeRaceCategories(CCSPlayerController player, IMenu? prev = null, string? searchFilter = null, bool categories = false)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;

        // Direct query path (!cr <name>): switch immediately on a unique match, otherwise show a filtered list
        if (!string.IsNullOrWhiteSpace(searchFilter))
        {
            var filtered = _registry.Races
                .Where(r => r.Name.Contains(searchFilter, StringComparison.OrdinalIgnoreCase)
                         || r.Key.Contains(searchFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filtered.Count == 0)
            {
                _effects.PrintChat(player, $"No races matching '{searchFilter}'.");
                return;
            }
            if (filtered.Count == 1)
            {
                _progression.TryChangeRace(player, filtered[0].Key, false, out var msg);
                _effects.PrintChat(player, msg);
                return;
            }
            OpenRaceListMenu(player, $"Search: {searchFilter}", filtered, prev);
            return;
        }

        if (!categories && Rich(player))
        {
            var profile = _progression.GetTypedSession(player);
            var tabs = RaceSidebar.Build(_registry.Races, _registry.Categories,
                key => profile != null && (profile.AllRaces.ContainsKey(key) ||
                    key.Equals(profile.CurrentRaceKey, StringComparison.OrdinalIgnoreCase)));
            if (tabs.Count == 0) return;
            void Show(int index)
            {
                if ((uint)index >= (uint)tabs.Count) return;
                var tab = tabs[index];
                OpenRaceListMenu(player, tab.Label, tab.Races, prev, panel =>
                {
                    panel.Layout = "sidebar";
                    panel.ShopTabs = tabs.Select(t => t.Label).ToArray();
                    panel.ShopTab = index;
                    panel.ShopPage = index / PanoramaList.TabsPerPage;
                    panel.SelectShopTab = Show;
                });
            }
            Show(0);
            return;
        }
        var menu = CreateMenu(player, "Select Race Category", prev);
        var session = _progression.GetTypedSession(player);

        // Favorites first, only when the player has at least one favorite race
        if (session != null && session.FavoriteRaceKeys.Count > 0)
        {
            var favorites = session.FavoriteRaceKeys
                .Select(k => _registry.GetRace(k))
                .Where(r => r != null)
                .Select(r => r!)
                .ToList();
            if (favorites.Count > 0)
                menu.AddItem($"Favorites ({favorites.Count})", (p, _) => OpenRaceListMenu(p, "Favorites", favorites, menu));
        }

        // Recently played races of this session (max 3)
        if (session != null && session.RecentRaceKeys.Count > 0)
        {
            var recent = session.RecentRaceKeys
                .Select(k => _registry.GetRace(k))
                .Where(r => r != null)
                .Select(r => r!)
                .ToList();
            if (recent.Count > 0)
                menu.AddItem($"Recently Played ({recent.Count})", (p, _) => OpenRaceListMenu(p, "Recently Played", recent, menu));
        }

        foreach (var (catName, races) in _registry.Categories.OrderBy(kv => kv.Key == "Standard races" ? 0 : kv.Key == "All races" ? 2 : 1).ThenBy(kv => kv.Key))
        {
            string cName = catName;
            var cRaces = races;
            menu.AddItem($"{cName} ({cRaces.Count})", (p, _) => OpenRaceListMenu(p, cName, cRaces, menu));
        }

        menu.AddItem("Manage Favorites", (p, _) => OpenManageFavoritesMenu(p, menu));
        menu.Display(player, 30);
    }

    /// <summary>
    /// Favorite toggle list for !changerace: clicking a race toggles its favorite
    /// status in place ([*] favorite, [ ] not) without changing race and without
    /// any extra hotkey, so several races can be marked in one visit.
    /// </summary>
    private void OpenManageFavoritesMenu(CCSPlayerController player, IMenu? prev)
    {
        var session = _progression.GetTypedSession(player);
        if (session == null || !session.IsLoaded) return;

        var menu = CreateMenu(player, "Manage Favorites", prev);
        foreach (var race in _registry.Races)
        {
            var r = race;
            string mark = session.IsFavoriteRace(r.Key) ? "[*]" : "[ ]";
            var option = menu.AddItem($"{mark} {r.Name}", (p, _) =>
            {
                bool nowFavorite = _progression.ToggleFavoriteRace(p, r.Key);
                _effects.PrintChat(p, nowFavorite
                    ? $"{r.Name} added to favorites."
                    : $"{r.Name} removed from favorites.");
                OpenManageFavoritesMenu(p, prev);
            });
            SetRaceIcon(menu, option, r);
        }
        menu.Display(player, 30);
    }

    /// <summary>
    /// Locked-race suffix for the changerace menu, showing the player's own progress
    /// toward the unlock threshold (e.g. <c>[Req 50, you: 37]</c>).
    /// </summary>
    public static string FormatLockedRaceStatus(int requiredLevel, int totalLevel)
        => $"[Req {requiredLevel}, you: {Math.Max(0, totalLevel)}]";

    private void OpenRaceListMenu(CCSPlayerController player, string title, IReadOnlyList<RaceDefinition> races,
        IMenu? prev, Action<PanoramaList>? configureSidebar = null)
    {
        var session = _progression.GetTypedSession(player);
        int totalLvl = session?.TotalLevel ?? 0;

        string? featuredKey = _progression.GetFeaturedRaceKey();
        string featuredPct = FeaturedRaceHelper.FormatBonusPercent(_config.FeaturedRaceXpFactor);

        var menu = CreateMenu(player, $"{title} (Total Lvl: {totalLvl})", prev);
        var grid = menu as PanoramaList;
        if (grid != null && Rich(player))
        {
            grid.Title = "Change Race";
            grid.Context = "WCS2   /   " + title;
            grid.Layout = "grid_3";
            configureSidebar?.Invoke(grid);
        }
        else grid = null;
        foreach (var race in races)
        {
            var r = race;
            bool isCurrent = session != null && session.CurrentRaceKey.Equals(r.Key, StringComparison.OrdinalIgnoreCase);
            bool unlocked = totalLvl >= r.RequiredLevel;
            bool isFeatured = featuredKey != null && featuredKey.Equals(r.Key, StringComparison.OrdinalIgnoreCase);
            int myLvl = session?.AllRaces.TryGetValue(r.Key, out var rp) == true ? rp.Level : 0;
            int myPrestige = session?.GetRacePrestige(r.Key) ?? 0;

            string prestigeTag = myPrestige > 0 ? $" ★{myPrestige}" : string.Empty;
            string featuredTag = isFeatured ? $" [FEATURED {featuredPct}]" : string.Empty;
            string lvlText = r.MaxLevel > 0 ? $"Lvl {myLvl}/{r.MaxLevel}" : $"Lvl {myLvl}";
            bool restricted = _progression.RestrictedHere(r.Key);
            string status = isCurrent ? "[ACTIVE]"
                : restricted ? "[MAP LOCKED]"
                : !unlocked ? FormatLockedRaceStatus(r.RequiredLevel, totalLvl)
                : $"[{lvlText}]";

            var disable = (unlocked && !isCurrent && !restricted) ? DisableOption.None : DisableOption.DisableShowNumber;
            var option = menu.AddItem($"{r.Name}{prestigeTag}{featuredTag} {status}", (p, _) =>
            {
                _progression.TryChangeRace(p, r.Key, false, out var feedback);
                _effects.PrintChat(p, feedback);
            }, disable);
            SetRaceIcon(menu, option, r);
            if (grid != null)
            {
                option.Text = r.Name;
                grid.Details[option] = restricted || !unlocked ? status : $"Level {myLvl}{prestigeTag}{featuredTag}";
                grid.Cards[option] = new(isCurrent ? "blue" : null, isCurrent ? "CURRENT" : restricted || !unlocked ? "LOCKED" : null,
                    Summary: configureSidebar == null ? CardSummary(r.Description, 88) : null);
            }
        }
        menu.Display(player, 30);
    }

    internal Action<CCSPlayerController>? PreviewHud;
    internal Func<bool>? ExtendedHud;
    internal Func<CCSPlayerController, bool>? ShowSpendPanel { get; set; }

    private void OpenSkills(CCSPlayerController player, IMenu? parent)
    {
        if (!SkillBoard(player,parent) && (!UsesPanorama(player) || ShowSpendPanel?.Invoke(player) != true))
            OpenSpendSkillsMenu(player, parent);
    }

    public void OpenSpendSkillsMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null) return;

        static bool HasAnyRefundableSkill(RaceDefinition r, PlayerSession s)
            => r.Skills.Any(sk => s.GetSkillLevel(sk.Key) > 0);

        int points = session.CurrentProgress.SpendablePoints(race);
        bool canSpend = points > 0;
        bool canRefund = HasAnyRefundableSkill(race, session);

        if (!canSpend && !canRefund)
        {
            if (session.UnusedPoints <= 0)
            {
                _effects.PrintChat(player, "You have no unspent skill points.");
            }
            else
            {
                bool allMaxed = race.Skills.All(sk => session.GetSkillLevel(sk.Key) >= sk.MaxLevel);
                _effects.PrintChat(player, allMaxed
                    ? $"All skills for {ChatColors.Green}{race.Name}{ChatColors.Default} are already at max level."
                    : $"No skills for {race.Name} can be upgraded at your current race level.");
            }
            return;
        }

        string openedRaceKey = race.Key;
        var menu = CreateMenu(player, $"Spend Skills ({points} pts) - {race.Name}", prev, classic: true);
        var skillOptions = new List<(SkillDefinition Skill, ItemOption Option)>(race.Skills.Count);

        ItemOption? spendAllOpt = null;
        if (points >= 2)
        {
            spendAllOpt = menu.AddItem($">> Spend All Evenly ({points} pts)", (p, _) =>
            {
                var curSession = _progression.GetTypedSession(p);
                var curRace = curSession != null ? _registry.GetRace(curSession.CurrentRaceKey) : null;
                if (curSession == null || curRace == null || !curRace.Key.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    Runtime.Close(p);
                    return;
                }

                int spent = _progression.SpendAllSkillsEvenly(p, out string summary);
                if (spent > 0)
                    _effects.PrintChat(p, $"Spent {ChatColors.Green}{spent} pts{ChatColors.Default}: {summary}");
                else
                    _effects.PrintChat(p, string.IsNullOrWhiteSpace(summary) ? "No skill points could be spent." : summary);
                Runtime.Close(p);
            });
            SetOptionDescription(menu, spendAllOpt, "Distributes all unspent skill points evenly across upgradable skills.");
        }
        int skillOffset = spendAllOpt != null ? 1 : 0;

        static (string Label, DisableOption Disable) FormatSkillOption(SkillDefinition sk, PlayerSession s)
        {
            int cur = s.GetSkillLevel(sk.Key);
            bool maxed = cur >= sk.MaxLevel;
            bool lvlLocked = s.RaceLevel < sk.RequiredLevel;
            string suffix = maxed ? "[Max]" : lvlLocked ? $"[Req Lvl {sk.RequiredLevel}]" : $"[{cur}/{sk.MaxLevel}]";
            var disable = (s.UnusedPoints > 0 && !maxed && !lvlLocked) ? DisableOption.None : DisableOption.DisableShowNumber;
            return ($"{sk.Name} {suffix}", disable);
        }

        for (int idx = 0; idx < race.Skills.Count; idx++)
        {
            var sk = race.Skills[idx];
            int itemIndex = idx;
            var (label, disable) = FormatSkillOption(sk, session);

            var itemOpt = menu.AddItem(label, (p, _) =>
            {
                // Re-resolve current race on click so a race change while menu was open cannot spend/refresh against stale race
                var curSession = _progression.GetTypedSession(p);
                var curRace = curSession != null ? _registry.GetRace(curSession.CurrentRaceKey) : null;
                if (curSession == null || curRace == null)
                {
                    Runtime.Close(p);
                    return;
                }

                if (!curRace.Key.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    if (curSession.CurrentProgress.SpendablePoints(curRace) > 0)
                        OpenSpendSkillsMenu(p, prev);
                    else
                        Runtime.Close(p);
                    return;
                }

                _progression.TrySpendSkill(p, sk.Key, out var feedback);
                _effects.PrintChat(p, feedback);
                _lastSpendSkillByPlayer[(World.SteamId(p), curRace.Key)] = sk.Key;

                var s2 = _progression.GetTypedSession(p);
                var r2 = s2 != null ? _registry.GetRace(s2.CurrentRaceKey) : null;
                int remaining = s2 == null || r2 == null ? 0 : s2.CurrentProgress.SpendablePoints(r2);
                if (s2 == null || r2 == null || remaining == 0)
                {
                    if (s2 != null && r2 != null && r2.Skills.All(sDef => s2.GetSkillLevel(sDef.Key) >= sDef.MaxLevel))
                    {
                        _effects.PrintChat(p, $"All skills for {ChatColors.Green}{r2.Name}{ChatColors.Default} are now maxed out!");
                    }
                    Runtime.Close(p);
                    return;
                }

                if (!r2.Key.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase) || !ReferenceEquals(r2, race))
                {
                    OpenSpendSkillsMenu(p, prev);
                    return;
                }

                // Keep WasdMenu open in-place so the cursor stays on the same skill (press F repeatedly without pressing S)
                if (Runtime.ActiveWasd(p) is WasdMenuInstance activeWasd && ReferenceEquals(activeWasd.Menu, menu))
                {
                    menu.Title = $"Spend Skills ({remaining} pts) - {r2.Name}";
                    if (spendAllOpt != null)
                    {
                        spendAllOpt.Text = $">> Spend All Evenly ({remaining} {(remaining == 1 ? "pt" : "pts")})";
                        spendAllOpt.DisableOption = remaining >= 2 ? DisableOption.None : DisableOption.DisableShowNumber;
                    }
                    foreach (var (sDef, opt) in skillOptions)
                    {
                        var (newLbl, newDis) = FormatSkillOption(sDef, s2);
                        opt.Text = newLbl;
                        opt.DisableOption = newDis;
                        SetOptionDescription(menu, opt, sDef.Description, FormatNextLevelEffect(sDef, s2.GetSkillLevel(sDef.Key)));
                    }

                    // If this skill just became disabled (e.g. hit MAX), advance cursor cleanly to the next upgradable skill (handles wrap-around)
                    if (skillOptions[itemIndex].Option.DisableOption != DisableOption.None && skillOptions.Count > 1)
                    {
                        for (int step = 1; step < skillOptions.Count; step++)
                        {
                            int nextIdx = (itemIndex + step) % skillOptions.Count;
                            if (skillOptions[nextIdx].Option.DisableOption == DisableOption.None)
                            {
                                _lastSpendSkillByPlayer[(World.SteamId(p), r2.Key)] = skillOptions[nextIdx].Skill.Key;
                                MoveWasdCursor(activeWasd, itemIndex + skillOffset, nextIdx + skillOffset);
                                break;
                            }
                        }
                    }

                    activeWasd.Display();
                }
                else if (menu is not WasdMenu)
                {
                    OpenSpendSkillsMenu(p, prev);
                }
            }, disable);

            itemOpt.PostSelectAction = PostSelectAction.Nothing;
            SetOptionDescription(menu, itemOpt, sk.Description, FormatNextLevelEffect(sk, session.GetSkillLevel(sk.Key)));
            skillOptions.Add((sk, itemOpt));
        }

        // WCS-42: place single-point refund at the very end of !spendskills so skills stay immediately reachable at the top
        int refundOptIndex = -1;
        if (canRefund)
        {
            refundOptIndex = skillOffset + skillOptions.Count;
            var refundOpt = menu.AddItem(">> Refund a Skill Point", (p, _) => OpenRefundSkillMenu(p, prev));
            SetOptionDescription(menu, refundOpt, "Refund 1 point from an invested skill on your current race.");
        }

        menu.Display(player, 30);

        // Position WasdMenu cursor on the last spent skill (if still upgradable) or leave at "Spend All Evenly" / first upgradable skill
        if (Runtime.ActiveWasd(player) is WasdMenuInstance openedWasd
            && ReferenceEquals(openedWasd.Menu, menu)
            && skillOptions.Count > 0)
        {
            int startIndex = -1;
            if (_lastSpendSkillByPlayer.TryGetValue((World.SteamId(player), race.Key), out var lastKey))
            {
                for (int i = 0; i < skillOptions.Count; i++)
                {
                    if (skillOptions[i].Skill.Key.Equals(lastKey, StringComparison.OrdinalIgnoreCase)
                        && skillOptions[i].Option.DisableOption == DisableOption.None)
                    {
                        startIndex = i + skillOffset;
                        break;
                    }
                }
            }

            if (startIndex < 0 && skillOffset == 0)
            {
                for (int i = 0; i < skillOptions.Count; i++)
                {
                    if (skillOptions[i].Option.DisableOption == DisableOption.None)
                    {
                        startIndex = i;
                        break;
                    }
                }
            }

            if (startIndex < 0 && refundOptIndex >= 0)
            {
                startIndex = refundOptIndex;
            }

            if (startIndex > 0)
            {
                MoveWasdCursor(openedWasd, fallbackCurrentIndex: 0, targetIndex: startIndex);
            }
        }
    }

    public void OpenRefundSkillMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null) return;

        var invested = race.Skills.Where(sk => session.GetSkillLevel(sk.Key) > 0).ToList();
        if (invested.Count == 0)
        {
            _effects.PrintChat(player, $"No invested skill points to refund on {race.Name}.");
            return;
        }

        string openedRaceKey = race.Key;
        var menu = CreateMenu(player, $"Refund Skill Point - {race.Name}", prev);

        foreach (var sk in invested)
        {
            int cur = session.GetSkillLevel(sk.Key);
            var opt = menu.AddItem($"{sk.Name} [{cur}/{sk.MaxLevel}] (-1)", (p, _) =>
            {
                var curSession = _progression.GetTypedSession(p);
                var curRace = curSession != null ? _registry.GetRace(curSession.CurrentRaceKey) : null;
                if (curSession == null || curRace == null || !curRace.Key.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    Runtime.Close(p);
                    return;
                }

                bool refunded = _progression.TryRefundSkill(p, sk.Key, out string feedback);
                _effects.PrintChat(p, feedback);

                var s2 = _progression.GetTypedSession(p);
                var r2 = s2 != null ? _registry.GetRace(s2.CurrentRaceKey) : null;
                if (!refunded || s2 == null || r2 == null || !r2.Key.Equals(openedRaceKey, StringComparison.OrdinalIgnoreCase))
                {
                    Runtime.Close(p);
                    return;
                }

                if (r2.Skills.Any(sDef => s2.GetSkillLevel(sDef.Key) > 0))
                    OpenRefundSkillMenu(p, prev);
                else
                    OpenSkills(p, prev is PanoramaList { Reopen: not null } board ? board.PrevMenu : prev);
            });
            if (menu is PanoramaList refund && Rich(player))
            {
                refund.Title = "Refund a Skill Point";
                refund.Context = race.Name;
                refund.Layout = "tiles";
                refund.ShopIcons[opt] = "ui_icon_skill_" + Hud.PanoramaMenus.Icon(sk);
            }
            SetOptionDescription(menu, opt, $"Refund 1 point from {sk.Name} (currently {cur}/{sk.MaxLevel}).");
        }

        menu.Display(player, 30);
    }

    // WCS-69: !shop <query> quick-buy; unique match buys via ShopService (money, buy mode,
    // max_count and max_per_round all enforced there), ambiguous/unknown only reports.
    public void QuickBuyItem(CCSPlayerController player, string query)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;

        if (!ShopQuickBuyHelper.ResolveItem(_registry.Items, query, out var item, out var ambiguous))
        {
            if (ambiguous.Count > 1)
            {
                string list = string.Join(", ", ambiguous.Take(5).Select(i => i.Name));
                _effects.PrintChat(player, $"Ambiguous item '{query}' matches {ambiguous.Count} items: {list}. Be more specific or use !shop.");
            }
            else
            {
                _effects.PrintChat(player, $"Unknown item '{query}'. Use !shop to browse or !shopinfo for item details.");
            }
            return;
        }

        _shop.TryBuyItem(player, item!.Key, out string feedback);
        _effects.PrintChat(player, feedback);
    }

    public void OpenShopMenu(CCSPlayerController player, IMenu? prev = null)
        => OpenShopPage(player, prev, 0, 0);

    private void OpenShopPage(CCSPlayerController player, IMenu? prev, int tab, int page, bool inCategory = false)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        int money = World.Account(player) ?? 0;
        var session = _progression.GetTypedSession(player);

        bool warmup = World.Warmup;
        var menu = CreateMenu(player, warmup ? "WCS Shop (Warmup - View Only)" : $"WCS Shop (${money})", prev);
        var tabs = ShopMenuSorter.Categories(_registry.Items);
        if (tab < 0 || tab >= tabs.Length) tab = 0;
        var panel = menu as PanoramaList;
        if (panel != null)
        {
            if (Rich(player)) panel.Layout = "sidebar";
            panel.ShopTabs = tabs;
            panel.ShopTab = tab;
            panel.ShopPage = tab / PanoramaList.TabsPerPage;
            panel.Page = page;
            panel.SelectShopTab = index => OpenShopPage(player, prev, index, 0);
        }
        else if (inCategory) menu.Title += $" - {tabs[tab]}";

        void Reopen(CCSPlayerController p) => OpenShopPage(p, prev, tab, panel?.Page ?? 0, inCategory);
        var shopOptions = new List<(ItemDefinition Item, ItemOption Option)>(_registry.Items.Count);

        (string Tag, DisableOption Disable) FormatShopOption(ItemDefinition it, PlayerSession? s, int currentMoney, bool isAlive)
        {
            if (s != null && _shop.InventoryFull(s, it))
                return ("[FULL]", DisableOption.DisableShowNumber);
            int owned = s?.GetItemCount(it.Key) ?? 0;
            int roundCount = s?.GetRoundPurchaseCount(it.Key) ?? 0;
            int totalLvl = s?.TotalLevel ?? 0;
            bool roundCapped = it.MaxPerRound > 0 && roundCount >= it.MaxPerRound;
            bool levelLocked = it.RequiredLevel > 0 && totalLvl < it.RequiredLevel;
            bool needAlive = it.BuyMode == ItemBuyMode.AliveOnly && !isAlive;
            bool needDead = it.BuyMode == ItemBuyMode.DeadOnly && isAlive;
            bool buyable = ShopMenuSorter.IsBuyableNow(it, owned, roundCount, currentMoney, totalLvl, isAlive);
            string tag = roundCapped ? "[LIMIT]"
                : levelLocked ? $"[LVL {it.RequiredLevel}]"
                : needAlive ? "[ALIVE]"
                : needDead ? "[DEAD]"
                : $"${it.Cost}";
            var disable = buyable && !warmup ? DisableOption.None : DisableOption.DisableShowNumber;
            return (tag, disable);
        }

        int headerOffset = 0;

        bool autoBuyEnabled = session?.ShopAutoBuyEnabled ?? false;
        ItemOption? autoBuyOpt = null;
        autoBuyOpt = menu.AddItem($"Auto-Buy on Spawn: {(autoBuyEnabled ? "On" : "Off")}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            bool next = !s.ShopAutoBuyEnabled;
            _progression.SetShopAutoBuyEnabled(p, next);
            _effects.PrintChat(p, $"Shop auto-buy on spawn: {ChatColors.Green}{(next ? "On" : "Off")}{ChatColors.Default}.");

            if (Runtime.ActiveWasd(p) is WasdMenuInstance activeWasd && ReferenceEquals(activeWasd.Menu, menu) && autoBuyOpt != null)
            {
                autoBuyOpt.Text = $"Auto-Buy on Spawn: {(next ? "On" : "Off")}";
                activeWasd.Display();
            }
            else if (menu is not WasdMenu)
            {
                Reopen(p);
            }
        });
        autoBuyOpt.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, autoBuyOpt, "Automatically rebuy your last non-instant shop items on spawn.");
        headerOffset++;

        if (session != null && (session.LastPurchasedItems.Count > 0 || (panel != null && (tab != 0 || panel.Layout == "sidebar"))))
        {
            var rebuyOpt = menu.AddItem(">> Rebuy Last Items", (p, _) =>
            {
                _shop.TryRebuy(p, isAutoBuy: false);
                Reopen(p);
            });
            rebuyOpt.PostSelectAction = PostSelectAction.Nothing;
            SetOptionDescription(menu, rebuyOpt, "Rebuy your previous non-instant shop items (!rebuy).");
            headerOffset++;
        }

        // Old Workshop layouts can still buy and rebuy from the plain All Items view.
        if (panel != null && (tab != 0 || panel.Layout == "sidebar"))
        {
            panel.AutoBuy = autoBuyOpt;
            if (headerOffset == 2) panel.Rebuy = menu.ItemOptions[1];
            menu.ItemOptions.Clear();
            headerOffset = 0;
        }

        if (panel == null && !inCategory)
        {
            for (int i = 0; i < tabs.Length; i++)
            {
                int index = i;
                menu.AddItem(tabs[i], (p, _) => OpenShopPage(p, menu, index, 0, true));
            }
            menu.Display(player, 30);
            return;
        }

        // Keep the original order when balances change. Project the live inventory
        // onto the same option objects so the icon, price and callback stay together.
        float refreshAfter = 0;
        ItemOption? empty = null;
        if (panel != null)
        {
            empty = menu.AddItem("All Items Owned", (_, _) => { }, DisableOption.DisableShowNumber);
            panel.ItemOptions.Remove(empty);
            panel.BeforeRender = () =>
            {
                if (World.Time < refreshAfter) return;
                refreshAfter = World.Time + 0.5f;
                var current = _progression.GetTypedSession(player);
                if (panel.Rebuy != null)
                    panel.Rebuy.DisableOption = current?.LastPurchasedItems.Count > 0
                        ? DisableOption.None : DisableOption.DisableShowNumber;
                int balance = World.Account(player) ?? 0;
                warmup = World.Warmup;
                menu.Title = warmup ? "WCS Shop (Warmup - View Only)" : $"WCS Shop (${balance})";
                if (panel.Layout == "sidebar")
                {
                    panel.Context = $"{tabs[tab]}   /   Balance ${Number(balance)}";
                    menu.Title = warmup ? "Shop (Warmup - View Only)" : "WCS Shop";
                }
                while (panel.ItemOptions.Count > headerOffset)
                    panel.ItemOptions.RemoveAt(panel.ItemOptions.Count - 1);
                foreach (var (item, option) in shopOptions)
                {
                    if (ShopMenuSorter.IsOwned(item, current?.GetItemCount(item.Key) ?? 0)) continue;
                    var (tag, disabled) = FormatShopOption(item, current, balance, World.PawnAlive(player));
                    option.DisableOption = disabled;
                    option.Text = $"{item.Name} ({tag})";
                    if (panel.Layout == "sidebar")
                    {
                        option.Text = item.Name;
                        panel.Cards[option] = new(item.Cost > balance ? "red" : null,
                            tag.StartsWith('$') ? "$" + Number(item.Cost) : tag);
                    }
                    panel.ItemOptions.Add(option);
                }
                if (panel.ItemOptions.Count == headerOffset) panel.ItemOptions.Add(empty);
            };
        }
        bool playerAlive = World.PawnAlive(player);
        int playerTotalLevel = session?.TotalLevel ?? 0;
        var orderedItems = ShopMenuSorter.SortForPlayer(
            tab == 0 ? _registry.Items : _registry.Items.Where(it =>
                ShopMenuSorter.Category(it).Equals(tabs[tab], StringComparison.OrdinalIgnoreCase)).ToList(),
            key => session?.GetItemCount(key) ?? 0,
            key => session?.GetRoundPurchaseCount(key) ?? 0,
            money,
            playerTotalLevel,
            playerAlive);

        foreach (var it in orderedItems)
        {
            if (panel == null && ShopMenuSorter.IsOwned(it, session?.GetItemCount(it.Key) ?? 0)) continue;
            var (tag, disable) = FormatShopOption(it, session, money, playerAlive);
            string label = $"{it.Name} ({tag})";
            var itemOpt = menu.AddItem(label, (p, _) =>
            {
                _shop.TryBuyItem(p, it.Key, out var feedback);
                _effects.PrintChat(p, feedback);
                if (panel != null) refreshAfter = 0;
                else Reopen(p);
            }, disable);
            itemOpt.PostSelectAction = PostSelectAction.Nothing;
            SetOptionDescription(menu, itemOpt, it.Description);
            if (panel != null)
                panel.ShopIcons[itemOpt] = ShopMenuSorter.Icon(it.Key, it.Icon, Catalog.Settings.UiVersion == 2);
            shopOptions.Add((it, itemOpt));
        }
        if (panel == null && shopOptions.Count == 0)
            menu.AddItem("All Items Owned", (_, _) => { }, DisableOption.DisableShowNumber);
        menu.Display(player, 30);
    }

    // WCS-100: 2-stage !gift menu (select alive human teammate -> select eligible & affordable shop item).
    // Re-validates recipient alive/team/level/limits and payer cash immediately at confirmation time.
    public void OpenGiftMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return;

        if (!_config.ShopGiftEnabled)
        {
            _effects.PrintChat(player, "Shop gifting is currently disabled on this server.");
            return;
        }

        if (_shop.HasGiftedThisRound(World.SteamId(player)))
        {
            _effects.PrintChat(player, "You can only gift one shop item per round.");
            return;
        }

        if (World.Team(player) is not (CsTeam.Terrorist or CsTeam.CounterTerrorist))
        {
            _effects.PrintChat(player, "You must join a team before gifting shop items.");
            return;
        }

        var teammates = World.Players()
            .Where(t => t != null && World.EntityValid(t) && !World.IsBot(t) && !World.IsHltv(t)
                && World.Connected(t)
                && World.Slot(t) != World.Slot(player)
                && World.Team(t) == World.Team(player)
                && World.PawnAlive(t))
            .OrderBy(t => World.Name(t), StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (teammates.Count == 0)
        {
            _effects.PrintChat(player, "No alive human teammates available to gift right now.");
            return;
        }

        int cash = World.Account(player) ?? 0;
        var menu = CreateMenu(player, $"Gift Shop Item (${cash})", prev);
        foreach (var mate in teammates)
        {
            int mateSlot = World.Slot(mate);
            ulong mateSteamId = World.SteamId(mate);
            string mateName = World.Name(mate);
            var recSession = _progression.GetTypedSession(mate);
            int recLvl = recSession?.TotalLevel ?? 0;

            menu.AddItem($"{mateName} (Total Lvl {recLvl})", (p, _) =>
            {
                var liveMate = World.Find(mateSlot);
                if (liveMate == null || !World.EntityValid(liveMate) || World.IsBot(liveMate) || World.SteamId(liveMate) != mateSteamId || World.Team(liveMate) != World.Team(p) || !World.PawnAlive(liveMate))
                {
                    _effects.PrintChat(p, $"{mateName} is no longer an alive teammate.");
                    return;
                }
                OpenGiftItemMenu(p, liveMate, menu);
            });
        }
        menu.Display(player, 30);
    }

    private void OpenGiftItemMenu(CCSPlayerController payer, CCSPlayerController recipient, IMenu prev)
    {
        if (!World.EntityValid(payer) || !World.EntityValid(recipient)) return;

        int cash = World.Account(payer) ?? 0;
        int recSlot = World.Slot(recipient);
        ulong recSteamId = World.SteamId(recipient);
        string recName = World.Name(recipient);

        var menu = CreateMenu(payer, $"Gift to {recName} (${cash})", prev);
        var sortedItems = _registry.Items
            .OrderBy(i => i.Cost)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in sortedItems)
        {
            var it = item;
            bool canGift = _shop.CanGiftItemTo(payer, recipient, it, _config.ShopGiftEnabled, out string reason);
            string tag = canGift ? $"${it.Cost}" : $"${it.Cost} [UNAVAILABLE]";
            var disable = canGift ? DisableOption.None : DisableOption.DisableShowNumber;

            var opt = menu.AddItem($"{it.Name} ({tag})", (p, _) =>
            {
                var liveRec = World.Find(recSlot);
                if (liveRec == null || !World.EntityValid(liveRec) || World.IsBot(liveRec) || World.SteamId(liveRec) != recSteamId)
                {
                    _effects.PrintChat(p, $"{recName} is no longer connected.");
                    return;
                }

                if (_shop.TryGiftItem(p, liveRec, it.Key, _config.ShopGiftEnabled, out string payerMsg, out string? recMsg))
                {
                    _effects.PrintChat(p, payerMsg);
                    if (!string.IsNullOrEmpty(recMsg))
                        _effects.PrintChat(liveRec, recMsg);
                }
                else
                {
                    _effects.PrintChat(p, payerMsg);
                }
            }, disable);

            SetOptionDescription(menu, opt, canGift ? it.Description : $"{it.Description} — {reason}");
        }
        menu.Display(payer, 30);
    }

    // WCS-79: !shopinfo without a query prints the full list (unchanged);
    // !shopinfo <query> shows one item's details via ShopQuickBuyHelper
    // resolution + ShopInfoFormatter. Ambiguous/unknown queries only report,
    // they never buy anything.
    public void PrintShopInfo(CCSPlayerController player, string? query = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;

        if (!string.IsNullOrWhiteSpace(query))
        {
            if (!ShopQuickBuyHelper.ResolveItem(_registry.Items, query, out var item, out var ambiguous))
            {
                _effects.PrintChat(player, ambiguous.Count > 1
                    ? ShopInfoFormatter.FormatAmbiguous(query.Trim(), ambiguous)
                    : ShopInfoFormatter.FormatUnknown(query.Trim()));
                return;
            }

            var lines = ShopInfoFormatter.FormatItemDetail(item!);
            _effects.PrintChat(player, $"{ChatColors.Gold}=== {lines[0]} ==={ChatColors.Default}");
            for (int i = 1; i < lines.Count; i++)
                _effects.PrintChat(player, lines[i]);
            return;
        }

        _effects.PrintChat(player, $"{ChatColors.Gold}=== WCS Shop Items ===");
        foreach (var item in _registry.Items)
        {
            _effects.PrintChat(player, $"{ChatColors.Green}{item.Name}{ChatColors.Default} (${item.Cost}): {item.Description}");
        }
    }

    // --- Info Displays, Level Bank, Settings & Leaderboards ---

    public void OpenRaceInfoCategories(CCSPlayerController player, IMenu? prev = null, string? raceQuery = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        if (!string.IsNullOrWhiteSpace(raceQuery))
        {
            var found = _registry.Races.FirstOrDefault(r =>
                r.Key.Equals(raceQuery, StringComparison.OrdinalIgnoreCase)
                || r.Name.Contains(raceQuery, StringComparison.OrdinalIgnoreCase));
            if (found != null)
            {
                if (Rich(player)) RaceDetails(player,found,prev);
                else PrintRaceInfo(player, found);
                return;
            }
        }

        var session = _progression.GetTypedSession(player);
        var menu = CreateMenu(player, "Race Info", prev);
        foreach (var race in _registry.Races)
        {
            var r = race;
            int myPrestige = session?.GetRacePrestige(r.Key) ?? 0;
            string prestigeTag = myPrestige > 0 ? $" ★{myPrestige}" : string.Empty;
            if (menu is PanoramaList grid && Rich(player))
            {
                grid.Layout = "grid_3";
                grid.Context = "WCS2   /   All races";
                Card(grid,r.Name,RaceIconClass(r,2)!,a => RaceDetails(a,r,grid),
                    $"Level {session!.GetOrPeekRaceProgress(r.Key).Level}{prestigeTag}", summary: CardSummary(r.Description, 88));
                continue;
            }
            var option = menu.AddItem($"{r.Name}{prestigeTag} (Req {r.RequiredLevel})", (p, _) => PrintRaceInfo(p, r));
            SetRaceIcon(menu, option, r);
        }
        menu.Display(player, 30);
    }

    public void PrintRaceInfo(CCSPlayerController player, RaceDefinition race)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        int myPrestige = session?.GetRacePrestige(race.Key) ?? 0;
        string prestigeTag = myPrestige > 0 ? $" ★{myPrestige}" : string.Empty;
        string maxLvlText = race.MaxLevel > 0 ? race.MaxLevel.ToString() : "Unlimited";
        _effects.PrintChat(player, $"{ChatColors.Gold}=== {race.Name}{prestigeTag} ==={ChatColors.Default} (Req Lvl: {race.RequiredLevel}, Max Lvl: {maxLvlText})");
        if (!string.IsNullOrWhiteSpace(race.Description))
            _effects.PrintChat(player, $"{ChatColors.LightBlue}{race.Description}");
        // Race mastery (WCS-57): own progress on this race, no chat tag in phase 1.
        if (_config.MasteryKillThresholds.Count > 0 && session != null)
        {
            var prog = session.GetOrPeekRaceProgress(race.Key);
            _effects.PrintChat(player, MasteryTiers.FormatProgress(prog.MasteryKills, _config.MasteryKillThresholds));
        }
        foreach (var sk in race.Skills)
        {
            string trig = sk.Trigger switch
            {
                SkillTrigger.PlayerUltimate => "[ULTIMATE]",
                SkillTrigger.PlayerAbility => "[ABILITY]",
                SkillTrigger.PlayerDeath => "[DEATH]",
                SkillTrigger.PlayerVictim => "[VICTIM]",
                SkillTrigger.PlayerAttacker => "[ATTACKER]",
                _ => "[PASSIVE]"
            };
            _effects.PrintChat(player, $"{ChatColors.Green}{sk.Name} {ChatColors.Yellow}{trig}{ChatColors.Default} (Max {sk.MaxLevel}): {sk.Description}");
        }
    }

    public void PrintMySkills(CCSPlayerController player)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null) return;

        int reqXp = _progression.GetRequiredXp(session.RaceLevel);
        foreach (string line in MyInfoFormatter.FormatLines(race, session.CurrentProgress, reqXp, session.TotalLevel))
            _effects.PrintChat(player, line);
    }

    /// <summary>
    /// <c>!myinfo [race]</c> (WCS-76): without a query this is exactly the existing
    /// active-race output; with a query it shows the player's own stored progress on
    /// the matched race without switching. Inspecting an unplayed race is read-only
    /// (peek, no DB entry, nothing marked dirty).
    /// </summary>
    public void PrintMyInfo(CCSPlayerController player, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            PrintMySkills(player);
            return;
        }

        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        if (session == null) return;

        if (!RaceLeaderboardHelper.ResolveRace(_registry.Races, query, out var race, out var ambiguous))
        {
            if (ambiguous.Count > 1)
            {
                string list = string.Join(", ", ambiguous.Take(5).Select(r => r.Name));
                _effects.PrintChat(player, $"Ambiguous race '{query.Trim()}' matches {ambiguous.Count} races: {list}.");
            }
            else
            {
                _effects.PrintChat(player, $"Unknown race '{query.Trim()}'. Use !changerace or !raceinfo to see available races.");
            }
            return;
        }

        var progress = session.GetOrPeekRaceProgress(race!.Key);
        int reqXp = _progression.GetRequiredXp(progress.Level);
        foreach (string line in MyInfoFormatter.FormatLines(race, progress, reqXp, session.TotalLevel))
            _effects.PrintChat(player, line);
    }

    public void OpenPlayerInfoMenu(CCSPlayerController player, IMenu? prev = null, bool includePages = true)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var menu = CreateMenu(player, "Player Info", prev);
        if (includePages && Catalog.Pages.TryGetValue("player_info", out var info))
            menu.AddItem(info.Title, (p, _) => OpenConfigured(p, info.Id, menu));
        foreach (var p in World.Players().Where(x => x != null && World.EntityValid(x) && World.Connected(x)))
        {
            int targetSlot = World.Slot(p);
            ulong targetSteamId = World.SteamId(p);
            bool targetIsBot = World.IsBot(p);
            var ts = _progression.GetTypedSession(p);
            var tr = ts != null ? _registry.GetRace(ts.CurrentRaceKey) : null;
            string pTag = (ts?.CurrentRacePrestige ?? 0) > 0 ? $" ★{ts!.CurrentRacePrestige}" : string.Empty;
            string label = $"{World.Name(p)} [{tr?.Name ?? "?"}{pTag} Lvl {ts?.RaceLevel ?? 0}]";
            menu.AddItem(label, (viewer, _) =>
            {
                var target = ResolveVerifiedTarget(targetSlot, targetSteamId, targetIsBot);
                if (target == null)
                {
                    _effects.PrintChat(viewer, "That player is no longer connected.");
                    return;
                }
                var s = _progression.GetTypedSession(target);
                var r = s != null ? _registry.GetRace(s.CurrentRaceKey) : null;
                if (s == null || r == null) return;
                if (menu is PanoramaList parent && Rich(viewer))
                {
                    var profile = Board(viewer, World.Name(target), "dashboard", parent, $"Total level {s.TotalLevel}");
                    Card(profile,r.Name,RaceIconClass(r,2)!,null,$"Level {s.RaceLevel}  ·  Prestige {s.CurrentRacePrestige}","blue");
                    foreach (var skill in r.Skills)
                        Card(profile,skill.Name,"skill_" + Hud.PanoramaMenus.Icon(skill),null,
                            skill.Description,badge:$"{s.GetSkillLevel(skill.Key)} / {skill.MaxLevel}");
                    Card(profile,"Top 10","rank",a => ShowTopPlayersByRace(a,r.Key,profile),r.Name);
                    profile.Display(viewer,30);
                    return;
                }
                string racePrestige = s.CurrentRacePrestige > 0 ? $" {ChatColors.Gold}★{s.CurrentRacePrestige}{ChatColors.Default}" : string.Empty;
                string totalPrestige = s.TotalPrestige > 0 ? $", Total ★{s.TotalPrestige}" : string.Empty;
                _effects.PrintChat(viewer, $"{ChatColors.Gold}{World.Name(target)}{ChatColors.Default} — Race: {ChatColors.Green}{r.Name}{racePrestige}{ChatColors.Default} (Lvl {s.RaceLevel}, Total Lvl {s.TotalLevel}{totalPrestige})");
                foreach (var sk in r.Skills)
                {
                    _effects.PrintChat(viewer, $"  - {sk.Name}: {s.GetSkillLevel(sk.Key)}/{sk.MaxLevel}");
                }
            });
        }
        menu.Display(player, 30);
    }

    public void OpenLevelBankMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        var race = session != null ? _registry.GetRace(session.CurrentRaceKey) : null;
        if (session == null || race == null) return;

        var menu = CreateMenu(player, $"Level Bank: {session.BankLevel} lvls -> {race.Name}", prev);
        // Preset withdrawal increments strictly below current balance, followed by a full withdrawal option
        if (session.BankLevel <= 0)
        {
            menu.AddItem("No Levels Available in Bank", (_, _) => { }, DisableOption.DisableShowNumber);
        }
        else
        {
            void PlayLevelBankWithdrawEffect(CCSPlayerController target)
            {
                if (_config.LevelUpEffect && World.PawnAlive(target) && World.CloneOrigin(target) is { } origin)
                {
                    _effects.DrawHelix(origin, 52f, 92f, System.Drawing.Color.Gold, System.Drawing.Color.Cyan, 1.4f, 2.8f, doubleHelix: true);
                    _effects.PlaySkillFx(SkillFx.Level, origin, target);
                    _effects.SpawnParticle(origin, "particles/ui/ui_electric_exp_glow.vpcf", 1.8f);
                }
            }

            foreach (int amt in new[] { 1, 5, 10, 32 })
            {
                if (amt >= session.BankLevel) continue;
                int a = amt;
                menu.AddItem($"Withdraw {a} Level(s)", (p, _) =>
                {
                    if (_progression.TryWithdrawBankLevels(p, a, out var feedback))
                        PlayLevelBankWithdrawEffect(p);
                    _effects.PrintChat(p, feedback);
                });
            }
            int totalSkillMax = 0;
            int invested = 0;
            foreach (var sk in race.Skills)
            {
                totalSkillMax += sk.MaxLevel;
                invested += session.GetSkillLevel(sk.Key);
            }
            int allNeeded = BankWithdrawCommand.ComputeAllWithdrawAmount(
                session.BankLevel,
                totalSkillMax,
                invested,
                session.UnusedPoints,
                session.RaceLevel,
                race.MaxLevel,
                out _);
            if (allNeeded > 0)
            {
                menu.AddItem($"Withdraw All Needed ({allNeeded})", (p, _) =>
                {
                    if (_progression.TryWithdrawAllNeededBankLevels(p, out var feedback))
                        PlayLevelBankWithdrawEffect(p);
                    _effects.PrintChat(p, feedback);
                });
            }
            else
            {
                menu.AddItem("All Race Skills Already Maxable", (_, _) => { }, DisableOption.DisableShowNumber);
            }
        }
        if (menu is PanoramaList bank && Rich(player))
        {
            bank.Title = "Level Bank";
            bank.Context = $"{race.Name}   /   {session.BankLevel} saved levels";
            Decorate(bank, "banner", "bank", "progress");
        }
        menu.Display(player, 30);
    }

    private void OpenHudSettings(CCSPlayerController player, PanoramaList parent)
    {
        if (!Rich(player) || _progression.GetTypedSession(player) is not { IsLoaded: true } session) return;
        var settings = Board(player, "HUD", "list", parent, "Settings   /   Select to change position or turn off");
        settings.IsHudSettings = true;
        void CycleHud(CCSPlayerController p, Action change)
        {
            if (_progression.GetTypedSession(p) != session || !session.IsLoaded) return;
            change();
            session.IsDirty = true;
            _progression.SaveSession(session);
            OpenHudSettings(p, parent);
            PreviewHud?.Invoke(p);
        }
        if (ExtendedHud?.Invoke() == true)
        {
            var preference = session.HudPreference;
            var design = preference.Style ?? _config.DefaultStyle;
            settings.Layout = "hud";
            settings.Context = "Settings   /   Select to cycle";
            Card(settings, "HUD Design", "settings", p => CycleHud(p, () =>
                session.HudPreference = preference with { Style = HudDesignCycle.Next(design) }), design.ToString());
            if (design != HudDesign.Classic)
            {
                Card(settings, "Skillbar", "settings", p => CycleHud(p, () =>
                    session.HudPreference = preference with { HideSkills = !preference.HideSkills }),
                    preference.HideSkills ? "Off" : "On");
                if (Weekly?.Current != null && preference.Radar.Resolve(design, session.WeeklyHudEnabled) is { } mode)
                {
                    Card(settings, "Weekly", "calendar", p => CycleHud(p, () =>
                        session.HudPreference = preference with { Radar = preference.Radar.Cycle(design, session.WeeklyHudEnabled) }),
                        mode switch { RadarMode.Beside => "Beside radar", RadarMode.Below => "Below radar", RadarMode.Armor => "Beside armor", _ => "Off" });
                }
                else if (Weekly?.Current != null)
                    Card(settings,"Weekly","calendar",p=>CycleHud(p,()=>session.WeeklyHudEnabled = !session.WeeklyHudEnabled),
                        session.WeeklyHudEnabled ? "On" : "Off");
                Card(settings,"Buffs & Debuffs","settings",p=>CycleHud(p,()=>session.EffectsHudEnabled = !session.EffectsHudEnabled),
                    session.EffectsHudEnabled ? "On" : "Off");
                settings.Display(player,30);
                return;
            }
        }
        if (ExtendedHud != null)
            Card(settings, "Skillbar", "settings", p => CycleHud(p, () => session.CycleSkillPosition(ExtendedHud())),
                WCS2.Hud.PanoramaMenus.SkillbarLabel(session.SkillHudPosition, session.SkillHudPosition == 1, ExtendedHud()));
        if (Weekly?.Current != null)
            Card(settings, "Weekly", "calendar", p => CycleHud(p, session.CycleWeeklyPosition),
                !session.WeeklyHudEnabled ? "Off" : session.WeeklyHudPosition switch
                {
                    1 => "Beside radar", 2 => "Below score", 3 => "Between buy and armor", _ => "Below radar"
                });
        if (ExtendedHud?.Invoke() == true)
            Card(settings, "Buffs & Debuffs", "settings", p => CycleHud(p, () => session.EffectsHudEnabled = !session.EffectsHudEnabled),
                session.EffectsHudEnabled ? "Beside team logo" : "Off");
        settings.Display(player, 30);
    }

    // Persists per-player menu/bind/notification preferences immediately and reopens the menu to reflect updated labels
    public void OpenSettingsMenu(CCSPlayerController player, IMenu? prev = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        if (session == null) return;

        var menu = CreateMenu(player, "WCS Settings", prev, settings: true);
        if (menu is PanoramaList settings && Rich(player))
        {
            settings.Title = "Settings";
            settings.Layout = "split";
            if (ExtendedHud != null || Weekly?.Current != null)
                Card(settings, "HUD", "settings", p => {
                    OpenHudSettings(p, settings);
                    if (ExtendedHud?.Invoke() == true) PreviewHud?.Invoke(p);
                },
                    "Skillbar, Weekly, Buffs & Debuffs");
            settings.Context = "WCS2   /   Controls & display";
        }
        if (menu is not PanoramaList)
        {
            var legacy = menu.AddItem($"Classic Style: {MenuPreference.Label(MenuPreference.Legacy(session.MenuType))}", (p, _) =>
            {
                var current = _progression.GetTypedSession(p);
                if (current is not { IsLoaded: true }) return;
                current.MenuType = MenuPreference.Cycle(current.MenuType);
                current.IsDirty = true;
                _progression.SaveSession(current);
                OpenSettingsMenu(p);
            });
            SetOptionDescription(menu, legacy, "Cycle WASD, HTML, chat and console for classic menus.");
        }
        if (menu is WcsDescriptionWasdMenu)
        {
            string selectKey = string.Equals(session.MenuSelectKey, "E", StringComparison.OrdinalIgnoreCase) ? "E" : "F";
            var keyOpt = menu.AddItem($"Menu Confirm Key: {selectKey} (Toggle F/E)", (p, _) =>
            {
                var s = _progression.GetTypedSession(p);
                if (s == null || (!s.IsBot && !s.IsLoaded)) return;
                s.MenuSelectKey = string.Equals(s.MenuSelectKey, "E", StringComparison.OrdinalIgnoreCase) ? "F" : "E";
                s.IsDirty = true;
                _progression.SaveSession(s);
                if (prev is WcsDescriptionWasdMenu prevWasd)
                    prevWasd.SetPlayerSelectKey(s.MenuSelectKey);
                string keyDesc = s.MenuSelectKey == "F" ? "F (Inspect)" : "E (Use)";
                _effects.PrintChat(p, $"Menu confirm key changed to {ChatColors.Green}{keyDesc}{ChatColors.Default}.");
                OpenSettingsMenu(p, prev);
            });
            SetOptionDescription(menu, keyOpt, "Choose F (Inspect) or E (Use) to confirm WASD menus.");
        }

        if (_config.AllowInspectUltimateBind)
        {
            var inspectOpt = menu.AddItem($"Inspect Key Triggers Ultimate: {(session.InspectUltimate ? "On" : "Off")}", (p, _) =>
            {
                var s = _progression.GetTypedSession(p);
                if (s == null || (!s.IsBot && !s.IsLoaded)) return;
                s.InspectUltimate = !s.InspectUltimate;
                s.IsDirty = true;
                _progression.SaveSession(s);
                _effects.PrintChat(p, $"Inspect key ultimate trigger: {(s.InspectUltimate ? "On" : "Off")}.");
                OpenSettingsMenu(p, prev);
            });
            SetOptionDescription(menu, inspectOpt, "Press your Inspect key (default F) to activate your ultimate.");
        }

        string serverDefault = MenuPreference.Label(SkillExecutionEngine.ResolveUltimateNotificationMode(
            string.Empty, _config.UltimateNotifications));
        string ultNotifLabel = (session.UltimateNotifications ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "infobox" => "Infobox",
            "chat" => "Chat",
            "off" => "Off",
            _ => $"Default ({serverDefault})"
        };
        var notifOpt = menu.AddItem($"Ultimate Notifications: {ultNotifLabel}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            s.UltimateNotifications = (s.UltimateNotifications ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "" => "infobox",
                "infobox" => "chat",
                "chat" => "off",
                _ => ""
            };
            s.IsDirty = true;
            _progression.SaveSession(s);
            string display = string.IsNullOrEmpty(s.UltimateNotifications)
                ? $"Default ({serverDefault})"
                : MenuPreference.Label(s.UltimateNotifications);
            _effects.PrintChat(p, $"Ultimate notifications set to {ChatColors.Green}{display}{ChatColors.Default}.");
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, notifOpt, "Choose where ready messages appear. Sound is controlled separately.");

        void SavePreference(CCSPlayerController p, Action<PlayerSession> change)
        {
            if (_progression.GetTypedSession(p) is not { IsLoaded: true } current) return;
            change(current);
            current.IsDirty = true;
            _progression.SaveSession(current);
            OpenSettingsMenu(p, prev);
        }

        static string Status(bool server, bool personal) => !server ? "Disabled by Server" : personal ? "On" : "Off";
        var ready = menu.AddItem($"Ultimate Ready Sound: {Status(_config.UltimateReadySound, session.UltimateSounds)}",
            (p, _) => SavePreference(p, s => s.UltimateSounds = !s.UltimateSounds), _config.UltimateReadySound ? DisableOption.None : DisableOption.DisableShowNumber);
        SetOptionDescription(menu, ready, "Play a chime when your ultimate is ready, even with text alerts off.");
        var skills = menu.AddItem($"Skill Sounds: {Status(_config.SkillSounds, session.SkillSounds)}",
            (p, _) => SavePreference(p, s => s.SkillSounds = !s.SkillSounds), _config.SkillSounds ? DisableOption.None : DisableOption.DisableShowNumber);
        SetOptionDescription(menu, skills, "Hear skill effects and ability feedback. The ultimate ready chime is separate.");
        string volumeLabel = session.SkillSoundVolume is int percent ? $"{percent}%" : $"Server Default ({_config.SkillSoundVolume}%)";
        var volume = menu.AddItem($"Skill Sound Volume: {volumeLabel}", (p, _) =>
            OpenSkillVolumeMenu(p, menu, false, (listener, level) => SavePreference(listener, s => s.SkillSoundVolume = level)));
        SetOptionDescription(menu, volume, "Choose a personal volume or follow the server default.");

        string quality = session.EffectQuality switch { 0 => "Off", 1 => "Low", 2 => "Medium", _ => "High" };
        var effectsOption = menu.AddItem($"Skill Effect Quality: {quality}", (p, _) =>
            SavePreference(p, s => s.EffectQuality = (s.EffectQuality + 1) % 4));
        SetOptionDescription(menu, effectsOption, "Cycle WCS particles and beams through Off, Low (450 units), Medium (1000) and High (full range).");

        if (_config.DamageNumbersEnabled)
        {
            var numbers = menu.AddItem($"Damage Numbers: {(Numbers.Visible(World.SteamId(player)) ? "On" : "Off")}", (p, _) =>
            {
                if (_config.DamageNumbersEnabled) Numbers.Toggle(World.SteamId(p), World.Slot(p));
                OpenSettingsMenu(p, prev);
            });
            SetOptionDescription(menu, numbers, "Show your damage above targets until you turn it off. Resets on plugin restart.");
        }

        var recapOpt = menu.AddItem($"Kill Recap Toast: {(session.KillRecapEnabled ? "On" : "Off")}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            bool next = !s.KillRecapEnabled;
            _progression.SetKillRecapEnabled(p, next);
            _effects.PrintChat(p, $"Kill Recap toast: {ChatColors.Green}{(next ? "On" : "Off")}{ChatColors.Default}.");
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, recapOpt, "Show killer race, HP & WCS bonus damage on death.");

        var duration = menu.AddItem($"Kill Recap Duration: {Hud.ToastState.Duration(session.KillRecapSeconds)} s", (p, _) =>
        {
            if (_progression.GetTypedSession(p) is not { IsLoaded: true } current) return;
            current.KillRecapSeconds = Hud.ToastState.NextDuration(current.KillRecapSeconds);
            current.IsDirty = true;
            _progression.SaveSession(current);
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, duration, "Choose 3, 5, 7, 10, or 15 seconds.");

        var autoBuyOpt = menu.AddItem($"Shop Auto-Buy: {(session.ShopAutoBuyEnabled ? "On" : "Off")}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            bool next = !s.ShopAutoBuyEnabled;
            _progression.SetShopAutoBuyEnabled(p, next);
            _effects.PrintChat(p, $"Shop auto-buy on spawn: {ChatColors.Green}{(next ? "On" : "Off")}{ChatColors.Default}.");
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, autoBuyOpt, "Automatically rebuy your last non-instant shop items on spawn.");

        if (_config.ItemHudEnabled)
        {
            var itemHudOpt = menu.AddItem($"Item HUD: {(session.ItemHudEnabled ? "On" : "Off")}", (p, _) =>
            {
                var s = _progression.GetTypedSession(p);
                if (s == null || (!s.IsBot && !s.IsLoaded)) return;
                _progression.SetItemHudEnabled(p, !s.ItemHudEnabled);
                OpenSettingsMenu(p, prev);
            });
            SetOptionDescription(menu, itemHudOpt, "Show equipped shop icons above your skill bar. Turn off for the spawn chat list.");
        }

        var spawnTextOpt = menu.AddItem($"Spawn Text: {(session.SpawnTextEnabled ? "On" : "Off")}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            bool next = !s.SpawnTextEnabled;
            _progression.SetSpawnTextEnabled(p, next);
            _effects.PrintChat(p, $"Spawn text hint: {ChatColors.Green}{(next ? "On" : "Off")}{ChatColors.Default}.");
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, spawnTextOpt, "Show race & level hint in chat on spawn (enabled by default).");

        var spectatorOpt = menu.AddItem($"Spectator Info: {(session.SpectatorInfoEnabled ? "On" : "Off")}", (p, _) =>
        {
            var s = _progression.GetTypedSession(p);
            if (s == null || (!s.IsBot && !s.IsLoaded)) return;
            bool next = !s.SpectatorInfoEnabled;
            _progression.SetSpectatorInfoEnabled(p, next);
            _effects.PrintChat(p, $"Spectator race/level info: {ChatColors.Green}{(next ? "On" : "Off")}{ChatColors.Default}.");
            OpenSettingsMenu(p, prev);
        });
        SetOptionDescription(menu, spectatorOpt, "Show race, level & prestige of the player you spectate (enabled by default).");

        if (menu is PanoramaList controls && controls.Layout == "split")
        {
            foreach (var item in controls.ItemOptions)
                controls.ShopIcons[item] = "ui_icon_" + (item.Text.StartsWith("Shop") ? "shop" :
                    item.Text.StartsWith("Inspect") ? "keybinds" : "settings");
        }
        menu.Display(player, 30);
    }

    public void ShowTopPlayers(CCSPlayerController player, IMenu? parent = null)
    {
        if (Rich(player)) { TopView(player,null,parent); return; }
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        if (!TryAcquireQuery(steamId, "top"))
        {
            _effects.PrintChat(player, "Please wait a moment before requesting the leaderboard again.");
            return;
        }

        // Run SQLite leaderboard query off the game thread, then marshal chat output back via Server.NextFrame
        _ = Task.Run(async () =>
        {
            try
            {
                var top = await _repo.GetTopPlayersAsync(10);
                // WCS-63: own-rank footer for callers outside the displayed list,
                // fetched in the same background task so it prints with the list.
                (int Rank, int TotalPlayers, int TotalLevel)? ownRank = null;
                if (TopPlayersFooter.ShouldShowOwnRank(top, steamId))
                    ownRank = await _repo.GetPlayerRankAsync(steamId);
                Runtime.NextFrame(() =>
                {
                    var p = ResolveVerifiedTarget(slot, steamId, isBot: false);
                    if (p == null) return;

                    _effects.PrintChat(p, $"{ChatColors.Gold}=== WCS Top 10 Players ===");
                    if (top.Count == 0)
                    {
                        _effects.PrintChat(p, "No ranked players recorded yet.");
                        return;
                    }
                    for (int i = 0; i < top.Count; i++)
                    {
                        var e = top[i];
                        var rName = _registry.GetRace(e.CurrentRace)?.Name ?? e.CurrentRace;
                        string prestigePart = e.TotalPrestige > 0 ? $" {ChatColors.Gold}★{e.TotalPrestige}{ChatColors.Default}" : string.Empty;
                        _effects.PrintChat(p, $"{ChatColors.Yellow}#{i + 1} {ChatColors.LightBlue}{e.Name}{prestigePart}{ChatColors.Default} — Total Lvl {ChatColors.Green}{e.TotalLevel}{ChatColors.Default} ({rName})");
                    }
                    if (ownRank is { } rank)
                    {
                        _effects.PrintChat(p, $"{ChatColors.Gold}{TopPlayersFooter.FormatOwnRank(rank.Rank, rank.TotalPlayers, rank.TotalLevel)}{ChatColors.Default}");
                    }
                });
            }
            catch (Exception ex)
            {
                _plugin.Logger.LogWarning(ex, "[WCS2] Failed fetching WCS Top 10 players.");
            }
            finally { CompleteQuery(steamId, "top"); }
        });
    }

    // WCS-64: per-race Top 10 leaderboard (!wcstop <race>) ordered by Prestige DESC, Level DESC, XP DESC
    public void ShowTopPlayersByRace(CCSPlayerController player, string query, IMenu? parent = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;

        if (!RaceLeaderboardHelper.ResolveRace(_registry.Races, query, out var race, out var ambiguous))
        {
            if (ambiguous.Count > 1)
            {
                string list = string.Join(", ", ambiguous.Take(5).Select(r => r.Name));
                _effects.PrintChat(player, $"Ambiguous race '{query}' matches {ambiguous.Count} races: {list}.");
            }
            else
            {
                _effects.PrintChat(player, $"Unknown race '{query}'. Use !changerace or !raceinfo to see available races.");
            }
            return;
        }

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        if (Rich(player)) { TopView(player,race,parent); return; }
        string raceKey = race!.Key;
        string raceName = race.Name;
        if (!TryAcquireQuery(steamId, "top-race"))
        {
            _effects.PrintChat(player, "Please wait a moment before requesting the leaderboard again.");
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var top = await _repo.GetTopPlayersByRaceAsync(raceKey, 10);
                Runtime.NextFrame(() =>
                {
                    var p = ResolveVerifiedTarget(slot, steamId, isBot: false);
                    if (p == null) return;

                    _effects.PrintChat(p, $"{ChatColors.Gold}=== WCS Top 10 — {raceName} ===");
                    if (top.Count == 0)
                    {
                        _effects.PrintChat(p, $"No ranked players recorded for {raceName} yet.");
                        return;
                    }
                    for (int i = 0; i < top.Count; i++)
                    {
                        var e = top[i];
                        string prestigePart = e.Prestige > 0 ? $" {ChatColors.Gold}★{e.Prestige}{ChatColors.Default}" : string.Empty;
                        _effects.PrintChat(p, $"{ChatColors.Yellow}#{i + 1} {ChatColors.LightBlue}{e.Name}{prestigePart}{ChatColors.Default} — Lvl {ChatColors.Green}{e.Level}{ChatColors.Default} ({e.Xp} XP)");
                    }
                });
            }
            catch (Exception ex)
            {
                _plugin.Logger.LogWarning(ex, "[WCS2] Failed fetching WCS Top 10 players for race {RaceKey}.", raceKey);
            }
            finally { CompleteQuery(steamId, "top-race"); }
        });
    }

    public void ShowMyRank(CCSPlayerController player, IMenu? parent = null)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        var session = _progression.GetTypedSession(player);
        if (session == null) return;

        int slot = World.Slot(player);
        ulong steamId = session.SteamId;
        var race = _registry.GetRace(session.CurrentRaceKey);
        if (race != null && Rich(player)) { RankView(player,session,race,parent); return; }
        int reqXp = _progression.GetRequiredXp(session.RaceLevel);
        string prestigePart = session.CurrentRacePrestige > 0 ? $" {ChatColors.Gold}★{session.CurrentRacePrestige}{ChatColors.Default}" : string.Empty;

        _effects.PrintChat(player, $"Race: {ChatColors.Green}{race?.Name ?? session.CurrentRaceKey}{prestigePart}{ChatColors.Default} | Lvl {session.RaceLevel} | XP: {session.RaceXp}/{reqXp} | Rested XP: {session.RestedXp} | Bank: {session.BankLevel}");

        // Fetch global rank asynchronously after printing the immediate in-memory session stats
        if (!TryAcquireQuery(steamId, "rank")) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var (rank, totalPlayers, totalLevel) = await _repo.GetPlayerRankAsync(steamId);
                Runtime.NextFrame(() =>
                {
                    var p = ResolveVerifiedTarget(slot, steamId, isBot: false);
                    if (p == null) return;
                    if (_progression.GetTypedSession(p) == session) _ranks[slot] = (session, rank);
                    _effects.PrintChat(p, $"Your Rank: {ChatColors.Gold}#{rank}/{totalPlayers}{ChatColors.Default} (Total Level: {ChatColors.Green}{totalLevel}{ChatColors.Default})");
                });
            }
            catch (Exception ex)
            {
                _plugin.Logger.LogWarning(ex, "[WCS2] Failed fetching player rank for {SteamId}.", steamId);
            }
            finally { CompleteQuery(steamId, "rank"); }
        });
    }

    /// <summary>
    /// Canonical player help lines printed by <see cref="PrintHelp"/> and verified against
    /// registered <c>css_*</c> commands by <c>HelpCommandsConsistencyTests</c> (WCS-72).
    /// </summary>
    public static readonly IReadOnlyList<string> HelpLines =
    [
        "Chat (Core): !wcs, !wcsclose, !settings, !changerace (!cr), !spendskills (!spend / !spend all), !prestige, !resetskills (!reset), !wcsbank (!bank / !bank <n|all>)",
        "Chat (Shop/Info): !shopmenu (!shop / !shop <item>), !shopinfo [item], !rebuy, !gift, !raceinfo (!ri), !myraceinfo, !showskills (!myinfo [race]), !showxp, !playerinfo, !wcsinfo, !wcstop [race], !wcsrank, !wcssession (!session if enabled), !predict (!twin / !ctwin), !quest",
        "Weekly Challenge: !weekly (!challenge)",
        "HUD: !skillpreview [race_key], !orcpreview (15 second demo)",
        "Console Binds: bind v ultimate | bind c ability (or enable Inspect-key F in !settings)"
    ];

    public void PrintHelp(CCSPlayerController player)
    {
        if (!World.EntityValid(player) || World.IsBot(player)) return;
        _effects.PrintChat(player, $"{ChatColors.Gold}=== WCS Commands ===");
        foreach (string line in HelpLines)
            _effects.PrintChat(player, line);
    }

    // --- Admin & Root-Admin Menus ---

    // Displays an admin menu with no auto-close timeout and safely restores or clamps the WASD cursor on the next frame
    private void DisplayAdminMenu(BaseMenu menu, CCSPlayerController admin, int? targetIndex = null)
    {
        if (menu is PanoramaList list)
        {
            list.Admin = true;
            list.Page = Math.Max(0, targetIndex ?? 0) / list.Capacity;
        }
        menu.Display(admin, AdminMenuTime);
        if (menu is not WasdMenu) return;

        Runtime.NextFrame(() =>
        {
            if (!World.EntityValid(admin) || !World.Connected(admin)) return;
            if (Runtime.ActiveWasd(admin) is not { } activeWasd || !ReferenceEquals(activeWasd.Menu, menu))
                return;

            int count = menu.ItemOptions.Count;
            if (count == 0) return;

            if (targetIndex.HasValue)
            {
                MoveWasdCursor(activeWasd, fallbackCurrentIndex: 0, targetIndex: targetIndex.Value);
            }
            else if (WcsDescriptionWasdMenuInstance.TryGetChoiceIndex(activeWasd, out int actualIdx)
                     && (actualIdx < 0 || actualIdx >= count))
            {
                activeWasd.Reset();
            }
        });
    }

    public void OpenAdminMenu(CCSPlayerController admin, IMenu? prev = null, bool focusReload = false)
    {
        if (!IsWcsAdmin(admin))
        {
            _effects.PrintChat(admin, "You do not have WCS admin permissions.");
            return;
        }

        if (Rich(admin))
        {
            AdminHome(admin, prev, focusReload);
            return;
        }

        var menu = CreateMenu(admin, "WCS Admin — Select Option / Player", prev);
        // Root-only maintenance tools (GitHub updater and defaults/configs sync)
        if (Runtime.IsRoot(_updater, admin))
        {
            string UpdateLabel() => UpdateMenuText.Label(_updater.IsChecking, _updater.CachedResult);
            var updates = menu.AddItem(UpdateLabel(), (a, _) => OpenUpdatesMenu(a, menu));
            if (menu is PanoramaList list)
                list.BeforeRender = () => updates.Text = UpdateLabel();

            var changes = _registry.ReadChanges(_plugin.ModuleDirectory);
            int diffCount = changes.Count(f => f.Review == null);
            string syncLabel = diffCount > 0
                ? $"Compare Default Configs ({diffCount} Pending)"
                : changes.Count > 0 ? "Compare Default Configs (Reviewed)" : "Compare Default Configs (Up to Date)";
            menu.AddItem(syncLabel, (a, _) => OpenSyncDefaultConfigsMenu(a, menu));

            var (mult, rem) = _progression.XpMultiplier.GetStatus(DateTimeOffset.UtcNow);
            string xpEventLabel = MathF.Abs(mult - 1.0f) >= 0.0001f
                ? (rem.HasValue
                    ? $"XP Multiplier Event ({XpMultiplierState.FormatMultiplier(mult)}, {XpMultiplierState.FormatRemaining(rem.Value)} left)"
                    : $"XP Multiplier Event ({XpMultiplierState.FormatMultiplier(mult)})")
                : "XP Multiplier Event (1x)";
            menu.AddItem(xpEventLabel, (a, _) => OpenXpMultiplierMenu(a, menu));

            menu.AddItem("Performance Profiler", (a, _) => OpenProfiler(a, menu));
            menu.AddItem("Database Management", (a, _) => OpenDatabaseMenu(a, menu));
            var backupOpt = menu.AddItem("Backup SQLite Database", (a, opt) => StartAdminDbBackup(a, opt));
            backupOpt.PostSelectAction = PostSelectAction.Nothing;
            SetOptionDescription(menu, backupOpt, "Online snapshot next to the database (same as wcs_db_backup).");
        }

        menu.AddItem("Workshop Downloads", (a, _) => OpenWorkshopDownloads(a, menu));
        menu.AddItem("Admin Settings", (a, _) => OpenAdminSettingsMenu(a, menu));
        var validateOpt = menu.AddItem("Validate Configs (Dry-Run)", (a, opt) =>
        {
            if (!IsWcsAdmin(a))
            {
                opt.PostSelectAction = PostSelectAction.Close;
                _effects.PrintChat(a, "You do not have WCS admin permissions.");
                return;
            }
            _validateConfigs(a);
        });
        validateOpt.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, validateOpt, "Dry-run configs without changing live state (same as wcs_reload validate).");

        int reloadIndex = menu.ItemOptions.Count;
        menu.AddItem("Reload WCS Mod", (a, _) =>
        {
            if (!IsWcsAdmin(a))
            {
                _effects.PrintChat(a, "You do not have WCS admin permissions.");
                return;
            }
            _reloadWcs(a);
            OpenAdminMenu(a, prev, focusReload: true);
        });

        var onlineHumans = World.Players()
            .Where(x => x != null && World.EntityValid(x) && !World.IsBot(x) && World.Connected(x))
            .ToList();

        menu.AddItem($"All Online Players ({onlineHumans.Count})", (a, _) => OpenAdminAllPlayersActions(a, menu));

        foreach (var p in onlineHumans)
        {
            int targetSlot = World.Slot(p);
            ulong targetSteamId = World.SteamId(p);
            var ts = _progression.GetTypedSession(p);
            menu.AddItem($"{World.Name(p)} (Lvl {ts?.RaceLevel ?? 0})", (a, _) => OpenAdminPlayerActions(a, targetSlot, targetSteamId, menu));
        }
        DisplayAdminMenu(menu, admin, focusReload ? reloadIndex : null);
    }

    // Best-effort local audit log for !wcsadmin mutations (never blocks or throws)
    private void AuditAdminAction(CCSPlayerController admin, string action, ulong targetSteamId, string details)
    {
        try
        {
            _repo.EnqueueAdminLog(new AdminLogRecord
            {
                TimestampUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                AdminSteamId = World.SteamId(admin),
                AdminName = World.Name(admin) ?? string.Empty,
                Action = action,
                TargetSteamId = targetSteamId,
                Details = details
            });
        }
        catch
        {
            // Audit logging is strictly best-effort
        }
    }

    // Root-only online database backup from the admin menu; same async path as
    // the wcs_db_backup console command. Root rights are re-checked on click
    // (not just menu visibility), a second click while one backup runs is
    // rejected, and the snapshot path comes only from the backup result.
    private void StartAdminDbBackup(CCSPlayerController admin, ItemOption opt)
    {
        if (!Runtime.IsRoot(_updater, admin))
        {
            opt.PostSelectAction = PostSelectAction.Close;
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can back up the database.");
            return;
        }

        if (PrepareBackup?.Invoke() == false)
        {
            _effects.PrintChat(admin, "Backup aborted. Player or stats writes were rejected.");
            return;
        }

        if (Interlocked.CompareExchange(ref _dbBackupInFlight, 1, 0) != 0)
        {
            _effects.PrintChat(admin, "A database backup is already in progress.");
            return;
        }

        int slot = World.Slot(admin);
        ulong steamId = World.SteamId(admin);
        int keep = _config.DatabaseBackupKeep;
        AuditAdminAction(admin, "db_backup", 0UL, $"menu keep={keep}");
        _effects.PrintChat(admin, "Database backup started...");

        void Reply(string message)
        {
            Runtime.NextWorldUpdate(() =>
            {
                var player = World.Find(slot);
                if (player == null || !World.EntityValid(player) || World.IsBot(player) || World.SteamId(player) != steamId)
                    return;
                _effects.PrintChat(player, message);
                Runtime.PrintConsole(player, $"[WCS2] {message}");
            });
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await _repo.CreateBackupAsync(keep);
                Reply($"Database backup written: {result.Path} ({result.SizeBytes} bytes, {result.PrunedCount} old backup(s) pruned, keeping {keep}).");
            }
            catch (Exception ex)
            {
                _plugin.Logger.LogWarning(ex, "[WCS2] Menu database backup failed.");
                Reply($"Database backup failed: {ex.Message} (see server log).");
            }
            finally
            {
                Interlocked.Exchange(ref _dbBackupInFlight, 0);
            }
        });
    }

    // Server-wide settings menu; toggles mutate live config, persist to configs/wcs.json, and stay open in-place
    private void OpenSkillVolumeMenu(CCSPlayerController player, IMenu parent, bool admin, Action<CCSPlayerController, int?> select)
    {
        if (admin && !IsWcsAdmin(player)) return;
        var menu = CreateMenu(player, "Skill Sound Volume", parent, settings: !admin);
        if (!admin)
            menu.AddItem($"Server Default ({_config.SkillSoundVolume}%)", (p, _) => select(p, null));
        for (int i = 0; i <= 100; i += 10)
        {
            int value = i;
            var option = menu.AddItem($"{value}%", (p, _) => select(p, value));
            if (admin) option.PostSelectAction = PostSelectAction.Nothing;
        }
        if (admin) DisplayAdminMenu(menu, player);
        else menu.Display(player, 30);
    }

    private void OpenWorkshopDownloads(CCSPlayerController admin, IMenu prev)
    {
        if (!IsWcsAdmin(admin)) return;
        var menu = CreateMenu(admin, "Workshop Downloads", prev);
        string state = Runtime.WorkshopCheck(_plugin.ModuleDirectory, false);
        var status = menu.AddItem(state.Split(". ")[0], (a, _) => OpenWorkshopDownloads(a, prev));
        SetOptionDescription(menu, status, state);
        var fix = menu.AddItem("Enable downloads on mount", (a, _) =>
        {
            if (!IsWcsAdmin(a)) return;
            _effects.PrintChat(a, Runtime.WorkshopCheck(_plugin.ModuleDirectory, true));
            OpenWorkshopDownloads(a, prev);
        });
        SetOptionDescription(menu, fix, "Set mm_addon_mount_download to 1 for all add-ons. Does not reload the map.");
        string map = Runtime.MapName;
        menu.AddItem($"Reload current map ({map})...", (a, _) =>
        {
            if (!IsWcsAdmin(a)) return;
            var confirm = CreateMenu(a, "Reload map and end the current round?", menu);
            confirm.AddItem("Cancel", (caller, _) => OpenWorkshopDownloads(caller, prev));
            confirm.AddItem($"Confirm reload of {map}", (caller, _) =>
            {
                if (!IsWcsAdmin(caller)) return;
                _effects.PrintChat(caller, Runtime.WorkshopReload(map));
            });
            AdminLayout(a, confirm, "admin_confirm", "map", "back", "refresh");
            DisplayAdminMenu(confirm, a);
        });
        AdminLayout(admin, menu, "admin_workshop", "map", "next", "refresh");
        DisplayAdminMenu(menu, admin);
    }

    private void OpenAdminSettingsMenu(CCSPlayerController admin, IMenu? prev = null)
    {
        if (!IsWcsAdmin(admin))
        {
            _effects.PrintChat(admin, "You do not have WCS admin permissions.");
            return;
        }

        string currentMode = SkillExecutionEngine.ResolveUltimateNotificationMode(string.Empty, _config.UltimateNotifications);
        string currentLabel = MenuPreference.Label(currentMode);

        var menu = CreateMenu(admin, "WCS Admin Settings", prev);
        bool showWeekly = Weekly?.Current != null && Rich(admin);
        if (showWeekly)
            Card((PanoramaList)menu, "Weekly Challenge", "calendar", a => WeeklyAdmin(a, menu),
                "Bot scoring and server-wide redraw").PostSelectAction = PostSelectAction.Nothing;
        void SaveAudio<T>(CCSPlayerController a, string key, T old, T next, Action<T> assign)
        {
            if (!IsWcsAdmin(a)) return;
            assign(next);
            if (!_registry.SaveConfig(Path.Combine(_plugin.ModuleDirectory, "configs"), _config, key))
            {
                assign(old);
                _effects.PrintChat(a, "Could not save wcs.json. Audio setting unchanged.");
                return;
            }
            AuditAdminAction(a, "admin_setting", 0UL, $"{key}={next}");
            OpenAdminSettingsMenu(a, prev);
        }

        var ready = menu.AddItem($"Ultimate Ready Sound: {(_config.UltimateReadySound ? "On" : "Off")}", (a, _) =>
            SaveAudio(a, "ultimate_ready_sound", _config.UltimateReadySound, !_config.UltimateReadySound, v => _config.UltimateReadySound = v));
        ready.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, ready, "Allow players to hear the ultimate ready chime.");
        var skills = menu.AddItem($"Skill Sounds: {(_config.SkillSounds ? "On" : "Off")}", (a, _) =>
            SaveAudio(a, "skill_sounds", _config.SkillSounds, !_config.SkillSounds, v => _config.SkillSounds = v));
        skills.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, skills, "Disable skill sounds for all listeners without changing personal preferences.");
        var volume = menu.AddItem($"Skill Sound Volume: {_config.SkillSoundVolume}%", (a, _) =>
            OpenSkillVolumeMenu(a, menu, true, (p, level) =>
                SaveAudio(p, "skill_sound_volume", _config.SkillSoundVolume, level!.Value, v => _config.SkillSoundVolume = v)));
        volume.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, volume, "Set the default for players without a personal volume.");

        var modelOpt = menu.AddItem($"Custom Player Models: {(_config.CustomPlayerModelsEnabled ? "On" : "Off")}", (a, opt) =>
        {
            if (!IsWcsAdmin(a))
            {
                opt.PostSelectAction = PostSelectAction.Close;
                return;
            }
            bool next = !_config.CustomPlayerModelsEnabled;
            _config.CustomPlayerModelsEnabled = next;
            if (!_registry.SaveConfig(Path.Combine(_plugin.ModuleDirectory, "configs"), _config, "custom_player_models_enabled"))
            {
                _config.CustomPlayerModelsEnabled = !next;
                _effects.PrintChat(a, "Could not save wcs.json. Custom Player Models setting unchanged.");
                return;
            }
            AuditAdminAction(a, "admin_setting", 0UL, $"custom_player_models_enabled={next}");
            _effects.PrintChat(a, $"Custom Player Models: {(next ? "On" : "Off")} (server-wide).");
            OpenAdminSettingsMenu(a, prev);
        });
        modelOpt.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, modelOpt, "Use verified Workshop models. Turn off to restore the original agents for everyone.");

        var damageOpt = menu.AddItem($"Damage Numbers: {(_config.DamageNumbersEnabled ? "On" : "Off")}", (a, opt) =>
        {
            if (!IsWcsAdmin(a))
            {
                opt.PostSelectAction = PostSelectAction.Close;
                return;
            }
            bool next = !_config.DamageNumbersEnabled;
            _config.DamageNumbersEnabled = next;
            if (!_registry.SaveConfig(Path.Combine(_plugin.ModuleDirectory, "configs"), _config, "damage_numbers_enabled"))
            {
                _config.DamageNumbersEnabled = !next;
                _effects.PrintChat(a, "Could not save wcs.json. Damage Numbers setting unchanged.");
                return;
            }
            if (!next) Numbers.Clear();
            AuditAdminAction(a, "admin_setting", 0UL, $"damage_numbers_enabled={next}");
            _effects.PrintChat(a, $"Damage Numbers: {(next ? "On" : "Off")} (server-wide).");
            OpenAdminSettingsMenu(a, prev);
        });
        damageOpt.PostSelectAction = PostSelectAction.Nothing;
        SetOptionDescription(menu, damageOpt, "Enable floating damage numbers for the server. Only attackers see their hits.");

        var sizeOpt = menu.AddItem($"Damage Number Size: {_config.DamageNumbersSize}",
            (a, _) => OpenDamageSizeMenu(a, menu, prev));
        SetOptionDescription(menu, sizeOpt, "Choose the server-wide font size for future hits.");

        var notifOpt = menu.AddItem($"Ultimate Notifications: {currentLabel} (Cycle)", (a, opt) =>
        {
            if (!IsWcsAdmin(a))
            {
                opt.PostSelectAction = PostSelectAction.Close;
                return;
            }
            string resolved = SkillExecutionEngine.ResolveUltimateNotificationMode(string.Empty, _config.UltimateNotifications);
            _config.UltimateNotifications = resolved switch
            {
                "infobox" => "chat",
                "chat" => "off",
                _ => "infobox"
            };
            string newLabel = MenuPreference.Label(_config.UltimateNotifications);

            string configDir = Path.Combine(_plugin.ModuleDirectory, "configs");
            bool saved = _registry.SaveConfig(configDir, _config, "ultimate_notifications");
            AuditAdminAction(a, "admin_setting", 0UL, $"ultimate_notifications={_config.UltimateNotifications}");
            _effects.PrintChat(a, saved
                ? $"Ultimate Notifications set to {ChatColors.Green}{newLabel}{ChatColors.Default} (saved to wcs.json)."
                : $"Ultimate Notifications set to {ChatColors.Green}{newLabel}{ChatColors.Default} (warning: failed to save wcs.json).");

            opt.Text = $"Ultimate Notifications: {newLabel} (Cycle)";
        });
        notifOpt.PostSelectAction = PostSelectAction.Nothing;

        string[] icons = ["settings", "settings", "settings", "guild", "report", "settings", "info"];
        AdminLayout(admin, menu, "admin_settings", showWeekly ? ["calendar", .. icons] : icons);
        DisplayAdminMenu(menu, admin);
    }

    private void OpenDamageSizeMenu(CCSPlayerController admin, IMenu parent, IMenu? previous)
    {
        if (!IsWcsAdmin(admin)) return;
        var menu = CreateMenu(admin, $"Damage Number Size (Current: {_config.DamageNumbersSize})", parent);
        foreach (int size in new[] { 28, 50, 75, 100, 125, 150, 200, 250 })
        {
            string label = size switch { 28 => "28 (Legacy)", 100 => "100 (Default)", _ => size.ToString() };
            var option = menu.AddItem(label, (a, opt) =>
            {
                if (!IsWcsAdmin(a))
                {
                    opt.PostSelectAction = PostSelectAction.Close;
                    return;
                }
                float old = _config.DamageNumbersSize;
                if (old != size)
                {
                    _config.DamageNumbersSize = size;
                    if (!_registry.SaveConfig(Path.Combine(_plugin.ModuleDirectory, "configs"), _config, "damage_numbers_size"))
                    {
                        _config.DamageNumbersSize = old;
                        _effects.PrintChat(a, "Could not save wcs.json. Damage number size unchanged.");
                        return;
                    }
                    AuditAdminAction(a, "admin_setting", 0UL, $"damage_numbers_size={size}");
                    _effects.PrintChat(a, $"Damage number size set to {size} for all players.");
                }
                OpenAdminSettingsMenu(a, previous);
            });
            option.PostSelectAction = PostSelectAction.Nothing;
        }
        DisplayAdminMenu(menu, admin);
    }

    // Root-only XP multiplier event presets; stays open in-place and announces changes globally in chat
    private void OpenXpMultiplierMenu(CCSPlayerController admin, IMenu? prev = null)
    {
        if (!Runtime.IsRoot(_updater, admin))
        {
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can manage XP multiplier events.");
            return;
        }

        var menu = CreateMenu(admin, "XP Multiplier Event", prev);

        string FormatStatusRow() => $"Current: {_progression.XpMultiplier.FormatStatus(DateTimeOffset.UtcNow)}";
        var statusOpt = menu.AddItem(FormatStatusRow(), (_, _) => { }, DisableOption.DisableShowNumber);

        void AddPreset(string label, float factor, int minutes)
        {
            var opt = menu.AddItem(label, (a, item) =>
            {
                if (!Runtime.IsRoot(_updater, a))
                {
                    item.PostSelectAction = PostSelectAction.Close;
                    return;
                }

                if (MathF.Abs(factor - 1.0f) < 0.0001f)
                {
                    bool wasActive = _progression.XpMultiplier.Reset();
                    statusOpt.Text = FormatStatusRow();
                    if (wasActive)
                    {
                        AuditAdminAction(a, "xp_multiplier", 0UL, "reset to 1x (menu)");
                        Runtime.PrintAll($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}XP event ended — XP multiplier reset to {ChatColors.Yellow}1x{ChatColors.Default}.");
                    }
                    else
                        _effects.PrintChat(a, "XP multiplier is already 1x.");
                    return;
                }

                _progression.XpMultiplier.Set(factor, minutes, DateTimeOffset.UtcNow);
                AuditAdminAction(a, "xp_multiplier", 0UL, $"set {XpMultiplierState.FormatMultiplier(factor)} duration={minutes}m (menu)");
                statusOpt.Text = FormatStatusRow();
                string durPart = minutes > 0
                    ? $" for {XpMultiplierState.FormatRemaining(TimeSpan.FromMinutes(minutes))}"
                    : " (until reset or server restart)";
                Runtime.PrintAll($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}XP event active: {ChatColors.Yellow}{XpMultiplierState.FormatMultiplier(factor)} XP{ChatColors.Default}{durPart}!");
            });
            opt.PostSelectAction = PostSelectAction.Nothing;
        }

        AddPreset("1.5x XP (30 min)", 1.5f, 30);
        AddPreset("1.5x XP (60 min)", 1.5f, 60);
        AddPreset("2x XP (30 min)", 2.0f, 30);
        AddPreset("2x XP (60 min)", 2.0f, 60);
        AddPreset("2x XP (Unlimited)", 2.0f, 0);
        AddPreset("Reset to 1x (Default)", 1.0f, 0);

        if (menu is PanoramaList panel && Rich(admin))
        {
            panel.ItemOptions.Remove(statusOpt);
            panel.BeforeRender = () => panel.Context = FormatStatusRow();
        }
        AdminLayout(admin, menu, "admin_event", "calendar", "calendar", "calendar", "calendar", "calendar", "refresh");
        DisplayAdminMenu(menu, admin);
    }

    // Lists new or diverged files in defaults/configs/ and allows root admins to install individually or in bulk
    private void OpenSyncDefaultConfigsMenu(CCSPlayerController admin, IMenu? prev = null, int? restoreIndex = null, bool reviewed = false)
    {
        if (!Runtime.IsRoot(_updater, admin))
        {
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can sync default configs.");
            return;
        }

        var changes = _registry.ReadChanges(_plugin.ModuleDirectory);
        var diffs = changes.Where(f => (f.Review != null) == reviewed).ToList();
        var menu = CreateMenu(admin, reviewed ? $"Reviewed Changes ({diffs.Count})" : $"Compare Default Configs ({diffs.Count} Pending)", prev);
        if (reviewed || changes.Count > diffs.Count)
        {
            menu.AddItem(reviewed ? "Back to Pending" : $"Reviewed Changes ({changes.Count - diffs.Count})",
                (p, _) => OpenSyncDefaultConfigsMenu(p, prev, reviewed: !reviewed));
        }
        void AddPatch()
        {
            var patch = menu.AddItem("Patch Only Missing Config Keys", (a, _) => OpenPatchMenu(a, menu));
            SetOptionDescription(menu, patch, "Choose settings, races or shop. Keep existing values.");
        }
        bool cards = menu is PanoramaList && Rich(admin);
        if (!reviewed && (!cards || diffs.Count == 0)) AddPatch();

        if (diffs.Count == 0)
        {
            menu.AddItem(reviewed ? "No reviewed differences" : changes.Count > 0 ? "No pending changes" : "All Default Races & Items Are Up to Date", (_, _) => { }, DisableOption.DisableShowNumber);
            AdminLayout(admin, menu, "admin_sync", "report");
            DisplayAdminMenu(menu, admin);
            return;
        }

        void AddReview()
        {
            var allOpt = menu.AddItem($"Replace All Pending ({diffs.Count})", (a, _) => OpenSyncAllConfirmMenu(a, diffs, menu));
            SetOptionDescription(menu, allOpt, "Replace whole race/shop files. Local edits will be lost.");
        }

        if (!cards && !reviewed) AddReview();
        int perPage = changes.Count > diffs.Count ? 2 : 3;
        int change = 0;
        foreach (var diff in diffs)
        {
            if (cards && !reviewed && change % perPage == 0)
            {
                if (change > 0 && perPage == 2)
                    menu.AddItem($"Reviewed Changes ({changes.Count - diffs.Count})", (p, _) => OpenSyncDefaultConfigsMenu(p, prev, reviewed: true));
                AddPatch();
                var validate = menu.AddItem("Validate Configs", (a, _) =>
                {
                    if (Runtime.IsRoot(_updater, a)) _validateConfigs(a);
                });
                validate.PostSelectAction = PostSelectAction.Nothing;
                SetOptionDescription(menu, validate, "Dry run without changing live configs");
            }
            var d = diff;
            int itemIndex = menu.ItemOptions.Count;
            string tag = reviewed ? $"[{d.Review}]" : d.IsNew ? "[NEW]" : "[UPDATED]";
            var opt = menu.AddItem($"{tag} {d.DisplayName}", (a, _) =>
                OpenConfigDecision(a, d, menu, itemIndex));
            SetOptionDescription(menu, opt, d.IsNew
                ? "Not yet installed in configs/ — copy from defaults/."
                : "Preview differences, patch, replace or reject.");
            ++change;
            if (cards && !reviewed && (change % perPage == 0 || change == diffs.Count)) AddReview();
        }

        AdminLayout(admin, menu, "admin_sync", "report");
        DisplayAdminMenu(menu, admin, Math.Min(restoreIndex ?? 0, menu.ItemOptions.Count - 1));
    }

    private void OpenPatchMenu(CCSPlayerController admin, IMenu comparison)
    {
        if (!Runtime.IsRoot(_updater, admin)) return;
        var menu = CreateMenu(admin, "Patch Only Missing Config Keys", comparison);
        void Add(string label, string scope, string description)
        {
            var option = menu.AddItem(label, (a, _) =>
            {
                if (!Runtime.IsRoot(_updater, a)) return;
                var confirm = CreateMenu(a, $"Patch {label}? Keep existing values.", menu);
                confirm.AddItem("Cancel", (p, _) => OpenPatchMenu(p, comparison));
                var apply = confirm.AddItem("Yes — Patch & Reload", (p, _) =>
                {
                    if (!Runtime.IsRoot(_updater, p)) return;
                    var result = _registry.PatchDefaults(_plugin.ModuleDirectory, _plugin.ModuleVersion, scope);
                    if (result.Changed > 0) _reloadAfterPatch(p);
                    _effects.PrintChat(p, result.Message);
                    if (result.Errors.Count > 0) _effects.PrintChat(p, result.Errors[0]);
                    OpenSyncDefaultConfigsMenu(p, comparison.PrevMenu);
                });
                SetOptionDescription(confirm, apply, description);
                AdminLayout(a, confirm, "admin_confirm", "report", "back", "refresh");
                DisplayAdminMenu(confirm, a);
            });
            SetOptionDescription(menu, option, description);
        }
        Add("All Configs", "all", "Settings, stock races and shop. Only add missing keys.");
        Add("wcs.json", "wcs", "Add missing top-level settings and help comments.");
        Add("All Races", "races", "Patch existing default races and matching skills.");
        Add("Shop Items", "items.json", "Keep prices and patch existing items by key.");
        foreach (var file in _registry.GetDefaultConfigDiffs(_plugin.ModuleDirectory))
            if (!file.IsNew && file.RelativePath != "items.json")
                Add(file.DisplayName, file.RelativePath, "Patch this race and its existing skills.");
        AdminLayout(admin, menu, "admin_sync", "report");
        DisplayAdminMenu(menu, admin);
    }

    private void OpenConfigDecision(CCSPlayerController admin, RaceRegistry.DefaultConfigDiff diff,
        IMenu comparison, int itemIndex)
    {
        if (!Runtime.IsRoot(_updater, admin)) return;
        var menu = CreateMenu(admin, diff.DisplayName, comparison);
        var changes = GameplayConfigPatcher.Preview(diff);
        void Return(CCSPlayerController p) =>
            OpenSyncDefaultConfigsMenu(p, comparison.PrevMenu, restoreIndex: itemIndex, reviewed: diff.Review != null);

        var preview = menu.AddItem($"View Changes ({changes.Count})", (a, _) =>
        {
            if (!Runtime.IsRoot(_updater, a)) return;
            var details = CreateMenu(a, $"Working → Default · {diff.DisplayName}", menu);
            details.AddItem("Back to decision", (p, _) => OpenConfigDecision(p, diff, comparison, itemIndex));
            foreach (var change in changes.Take(12))
            {
                string label = $"[{change.Mode}] {change.Path}";
                if (details is not PanoramaList) label += ": " + change.Values;
                var row = details.AddItem(label, (_, _) => { }, DisableOption.DisableShowNumber);
                SetOptionDescription(details, row, change.Values);
            }
            if (changes.Count > 12)
                details.AddItem($"+ {changes.Count - 12} more. Compare files for details.", (_, _) => { }, DisableOption.DisableShowNumber);
            AdminLayout(a, details, "admin_sync", "report");
            DisplayAdminMenu(details, a);
        });
        SetOptionDescription(menu, preview, "Working → default. Preview up to 12 changes.");
        var sample = menu.AddItem(changes[0].ToString(), (_, _) => { }, DisableOption.DisableShowNumber);
        SetOptionDescription(menu, sample, changes.Count > 1 ? changes[1].ToString() : "Select View Changes for details.");

        void Add(string action, string help)
        {
            var option = menu.AddItem(action, (a, _) =>
            {
                if (!Runtime.IsRoot(_updater, a)) return;
                var confirm = CreateMenu(a, $"{action} {diff.RelativePath}?", menu);
                confirm.AddItem("Cancel", (p, _) => OpenConfigDecision(p, diff, comparison, itemIndex));
                string label = action == "Reject" ? "Yes - Reject" : $"Yes - {action} & Reload";
                var yes = confirm.AddItem(label, (p, _) =>
                {
                    if (!Runtime.IsRoot(_updater, p)) return;
                    if (!_registry.ReadChanges(_plugin.ModuleDirectory).Contains(diff))
                    {
                        _effects.PrintChat(p, "Config status changed. Review the list again.");
                        Return(p);
                        return;
                    }
                    if (action == "Reject")
                    {
                        bool saved = _registry.RejectDefault(_plugin.ModuleDirectory, diff);
                        _effects.PrintChat(p, saved ? "Rejected. The working file was left unchanged." : "Could not save this decision.");
                    }
                    else if (action == "Patch")
                    {
                        var result = _registry.PatchDefaults(_plugin.ModuleDirectory, _plugin.ModuleVersion, diff.RelativePath);
                        if (result.Changed > 0) _reloadAfterPatch(p);
                        _effects.PrintChat(p, result.Message);
                        if (result.Errors.Count > 0) _effects.PrintChat(p, result.Errors[0]);
                    }
                    else
                    {
                        bool ok = _registry.InstallDefaultConfig(_plugin.ModuleDirectory, diff);
                        if (ok) _reloadAfterPatch(p);
                        _effects.PrintChat(p, ok ? $"Installed default {diff.RelativePath}." : "Replacement failed. Check logs.");
                    }
                    Return(p);
                });
                SetOptionDescription(confirm, yes, help);
                AdminLayout(a, confirm, "admin_confirm", "report", "back", "refresh");
                DisplayAdminMenu(confirm, a);
            });
            SetOptionDescription(menu, option, help);
        }
        if (!diff.IsNew) Add("Patch", "Add missing keys. Keep local values and mark reviewed.");
        Add(diff.IsNew ? "Install" : "Replace", diff.IsNew ? "Install the missing file." : "Overwrite this whole file. Local edits will be lost.");
        if (diff.Review != "Reject") Add("Reject", "Keep this file unchanged. Hide this difference.");
        menu.AddItem("Cancel", (p, _) => Return(p));
        AdminLayout(admin, menu, "admin_sync", "report");
        DisplayAdminMenu(menu, admin);
    }

    private void OpenSyncAllConfirmMenu(CCSPlayerController admin, List<RaceRegistry.DefaultConfigDiff> expected, IMenu? prev = null)
    {
        int count = expected.Count;
        if (!Runtime.IsRoot(_updater, admin))
        {
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can sync default configs.");
            return;
        }

        var menu = CreateMenu(admin, $"Replace All {count} Default Config(s)?", prev);
        var yesOpt = menu.AddItem($"Yes — Replace All ({count}) & Reload", (a, _) =>
        {
            if (!Runtime.IsRoot(_updater, a)) return;
            if (!_registry.GetDefaultConfigDiffs(_plugin.ModuleDirectory).SequenceEqual(expected))
            {
                _effects.PrintChat(a, "Config status changed. Review the list again.");
                OpenSyncDefaultConfigsMenu(a, prev?.PrevMenu);
                return;
            }
            int installed = _registry.InstallAllDefaultConfigs(_plugin.ModuleDirectory);
            if (installed > 0) _reloadAfterPatch(a);
            _effects.PrintChat(a, $"Installed {ChatColors.Green}{installed}{ChatColors.Default} default config(s) and reloaded ({_registry.Races.Count} races, {_registry.Items.Count} items).");

            int remainingCount = _registry.GetDefaultConfigDiffs(_plugin.ModuleDirectory).Count;
            if (remainingCount > 0)
                OpenSyncDefaultConfigsMenu(a, prev?.PrevMenu);
            else
                OpenAdminMenu(a, prev?.PrevMenu?.PrevMenu);
        });
        SetOptionDescription(menu, yesOpt, "Overwrites modified default races/items in configs/.");
        menu.AddItem("Cancel", (a, _) => OpenSyncDefaultConfigsMenu(a, prev?.PrevMenu));

        AdminLayout(admin, menu, "admin_confirm", "report", "back", "refresh");
        DisplayAdminMenu(menu, admin);
    }

    // Displays cached GitHub release status and gates update installation behind a confirmation prompt
    private void OpenUpdatesMenu(CCSPlayerController admin, IMenu? prev = null)
    {
        if (!Runtime.IsRoot(_updater, admin))
        {
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can manage WCS2 updates.");
            return;
        }

        string FormatStatusLine() => UpdateMenuText.Status(
            _updater.IsUpdating, _updater.IsChecking, _updater.CachedResult);

        var menu = CreateMenu(admin, $"WCS2 Updates (Current v{_updater.CurrentVersion})", prev);
        var versionOpt = menu.AddItem($"Current Version: v{_updater.CurrentVersion}", (a, _) =>
        {
            _effects.PrintChat(a, $"Current WCS2 version: v{_updater.CurrentVersion}.");
        });
        versionOpt.PostSelectAction = PostSelectAction.Nothing;

        ItemOption? statusOpt = null;
        statusOpt = menu.AddItem(FormatStatusLine(), (a, _) =>
        {
            if (statusOpt != null)
                statusOpt.Text = FormatStatusLine();
            var c = _updater.CachedResult;
            _effects.PrintChat(a, c != null ? c.StatusMessage : "No cached update check yet. Select 'Check for Updates Now'.");
        });
        statusOpt.PostSelectAction = PostSelectAction.Nothing;

        var checkOpt = menu.AddItem("Check for Updates Now", (a, opt) =>
        {
            if (!Runtime.IsRoot(_updater, a))
            {
                opt.PostSelectAction = PostSelectAction.Close;
                return;
            }
            if (_updater.IsChecking) return;
            _effects.PrintChat(a, "Checking GitHub for WCS2 updates...");
            Runtime.TriggerUpdateCheck(_updater, a);
        });
        checkOpt.PostSelectAction = PostSelectAction.Nothing;
        if (menu is PanoramaList list)
        {
            // Refresh only the visible list. A late GitHub response must never reopen a closed menu.
            list.BeforeRender = () =>
            {
                statusOpt.Text = FormatStatusLine();
                checkOpt.Text = _updater.IsChecking ? "Checking for Updates..." : "Check for Updates Now";
            };
        }

        menu.AddItem("Update Stable + Reload", (a, opt) =>
        {
            if (!Runtime.IsRoot(_updater, a))
            {
                _effects.PrintChat(a, "Only Root Admins (@css/root or admin_steam_ids) can install updates.");
                opt.PostSelectAction = PostSelectAction.Close;
                return;
            }
            if (_updater.IsUpdating)
            {
                if (statusOpt != null)
                    statusOpt.Text = FormatStatusLine();
                _effects.PrintChat(a, "An update is already in progress.");
                opt.PostSelectAction = PostSelectAction.Nothing;
                return;
            }
            opt.PostSelectAction = PostSelectAction.Close;
            OpenUpdateConfirmMenu(a, menu);
        });

        if (menu is PanoramaList updates && Rich(admin))
        {
            var summary = Card(updates, "Stable Release", "report", null, "Check GitHub before installing", "blue");
            updates.ItemOptions.Remove(summary);
            updates.ItemOptions.Insert(0, summary);
        }
        AdminLayout(admin, menu, "admin_updates", "report", "info", "report", "refresh", "next");
        DisplayAdminMenu(menu, admin);
    }

    private void OpenUpdateConfirmMenu(CCSPlayerController admin, IMenu? prev = null)
    {
        if (!Runtime.IsRoot(_updater, admin))
        {
            _effects.PrintChat(admin, "Only Root Admins (@css/root or admin_steam_ids) can install updates.");
            return;
        }

        if (_updater.IsUpdating)
        {
            _effects.PrintChat(admin, "An update is already in progress.");
            return;
        }

        var cached = _updater.CachedResult;
        string targetDesc = cached is { Success: true, UpdateAvailable: true, LatestVersion: not null }
            ? $"v{cached.LatestVersion}"
            : "Latest GitHub Release";

        var menu = CreateMenu(admin, $"Confirm Update ({targetDesc}) + Reload?", prev);
        menu.AddItem($"Yes — Download, Verify & Reload ({targetDesc})", (a, _) =>
        {
            if (!Runtime.IsRoot(_updater, a)) return;
            Runtime.TriggerInstallUpdate(_updater, a);
        });
        menu.AddItem("Cancel", (a, _) => OpenUpdatesMenu(a, prev?.PrevMenu));

        AdminLayout(admin, menu, "admin_confirm", "report", "back", "refresh");
        DisplayAdminMenu(menu, admin);
    }

    private List<(CCSPlayerController Player, PlayerSession Session)> GetLoadedOnlineHumans()
    {
        var list = new List<(CCSPlayerController, PlayerSession)>();
        foreach (var p in World.Players())
        {
            if (p == null || !World.EntityValid(p) || World.IsBot(p) || !World.Connected(p))
                continue;
            var s = _progression.GetTypedSession(p);
            if (s != null && s.IsLoaded)
                list.Add((p, s));
        }
        return list;
    }

    private bool GrantBankLevelsToPlayer(CCSPlayerController admin, int targetSlot, ulong targetSteamId, int amount)
    {
        if (!IsWcsAdmin(admin)) return false;
        var target = ResolveVerifiedTarget(targetSlot, targetSteamId, isBot: false);
        if (target == null)
        {
            _effects.PrintChat(admin, "Target player disconnected.");
            return false;
        }
        var s = _progression.GetTypedSession(target);
        if (s != null && s.IsLoaded)
        {
            s.BankLevel += amount;
            s.IsDirty = true;
            _progression.SaveSession(s);
            AuditAdminAction(admin, "give_bank", World.SteamId(target), $"+{amount} bank levels to {World.Name(target)} (now {s.BankLevel})");
            _effects.PrintChat(admin, $"Gave +{amount} bank levels to {World.Name(target)} (now {s.BankLevel}).");
            if (World.Slot(target) != World.Slot(admin))
                _effects.PrintChat(target, $"An admin gave you {ChatColors.Green}+{amount} bank levels{ChatColors.Default} (Bank: {s.BankLevel} — use !wcsbank).");
        }
        return true;
    }

    private void GrantBankLevelsToAll(CCSPlayerController admin, int amount)
    {
        if (!IsWcsAdmin(admin)) return;
        var targets = GetLoadedOnlineHumans();
        if (targets.Count == 0) { _effects.PrintChat(admin, "No loaded online players found."); return; }
        foreach (var (p, s) in targets)
        {
            s.BankLevel += amount;
            s.IsDirty = true;
            _progression.SaveSession(s);
            _effects.PrintChat(p, $"An admin gave you {ChatColors.Green}+{amount} bank levels{ChatColors.Default} (Bank: {s.BankLevel} — use !wcsbank).");
        }
        _effects.PrintChat(admin, $"Gave +{amount} bank levels to {targets.Count} online player(s).");
        AuditAdminAction(admin, "give_bank_all", 0UL, $"+{amount} bank levels to {targets.Count} player(s)");
    }

    private void OpenAdminAllPlayersActions(CCSPlayerController admin, IMenu? prev)
    {
        if (!IsWcsAdmin(admin)) return;
        var menu = CreateMenu(admin, "Admin: All Online Players", prev);

        void AddPersistentAllAction(string label, Action<CCSPlayerController> action)
        {
            var opt = menu.AddItem(label, (a, item) =>
            {
                if (!IsWcsAdmin(a))
                {
                    item.PostSelectAction = PostSelectAction.Close;
                    return;
                }
                if (menu is PanoramaList group && group.Layout == "admin_grants")
                {
                    Confirm(a, group, "Grant to all players?", label, "Applies to all loaded players online at confirmation", q =>
                    {
                        action(q);
                        ReturnTo(q, group);
                    });
                    return;
                }
                action(a);
            });
            opt.PostSelectAction = PostSelectAction.Nothing;
        }

        AddPersistentAllAction("Give +100 XP (All)", a =>
        {
            var targets = GetLoadedOnlineHumans();
            if (targets.Count == 0) { _effects.PrintChat(a, "No loaded online players found."); return; }
            // WCS-140: count only XP actually credited; no success audit when every
            // target was skipped (max level / race unavailable).
            int succeeded = 0, totalAwarded = 0;
            foreach (var (p, _) in targets)
            {
                int awarded = _progression.GiveXp(p, 100, "admin grant", applyEventMultiplier: false, enforceMinPlayers: false);
                if (AdminXpGrantOutcome.IsSuccess(awarded)) { succeeded++; totalAwarded += awarded; }
            }
            if (succeeded > 0)
                AuditAdminAction(a, "give_xp_all", 0UL, $"+{totalAwarded} XP to {succeeded} of {targets.Count} player(s) (requested +100 XP each)");
            _effects.PrintChat(a, AdminXpGrantOutcome.FormatBulk(100, targets.Count, succeeded, totalAwarded));
        });
        AddPersistentAllAction("Give +1 Level (All)", a =>
        {
            var targets = GetLoadedOnlineHumans();
            if (targets.Count == 0) { _effects.PrintChat(a, "No loaded online players found."); return; }
            foreach (var (p, _) in targets)
                _progression.GiveLevels(p, 1);
            AuditAdminAction(a, "give_level_all", 0UL, $"+1 level to {targets.Count} player(s)");
            _effects.PrintChat(a, $"Gave +1 level to {targets.Count} online player(s).");
        });
        AddPersistentAllAction("Give +5 Levels (All)", a =>
        {
            var targets = GetLoadedOnlineHumans();
            if (targets.Count == 0) { _effects.PrintChat(a, "No loaded online players found."); return; }
            foreach (var (p, _) in targets)
                _progression.GiveLevels(p, 5);
            AuditAdminAction(a, "give_level_all", 0UL, $"+5 levels to {targets.Count} player(s)");
            _effects.PrintChat(a, $"Gave +5 levels to {targets.Count} online player(s).");
        });
        AddPersistentAllAction("Give +10 Bank Levels (All)", a => GrantBankLevelsToAll(a, 10));
        AddPersistentAllAction("Give +32 Bank Levels (All)", a => GrantBankLevelsToAll(a, 32));

        if (menu is PanoramaList grants && Rich(admin))
            Card(grants, "Cancel", "back", a => ReturnTo(a, prev));
        AdminLayout(admin, menu, "admin_grants", "progress", "rank", "rank", "bank", "bank", "back");
        DisplayAdminMenu(menu, admin);
    }

    // Re-validates admin rights and target identity on every click since admin menus remain open until explicitly closed
    private void OpenAdminPlayerActions(CCSPlayerController admin, int targetSlot, ulong targetSteamId, IMenu? prev)
    {
        if (!IsWcsAdmin(admin)) return;
        var initialTarget = ResolveVerifiedTarget(targetSlot, targetSteamId, isBot: false);
        if (initialTarget == null)
        {
            _effects.PrintChat(admin, "Target player is no longer connected.");
            OpenAdminMenu(admin, prev?.PrevMenu);
            return;
        }
        var menu = CreateMenu(admin, $"Admin: {World.Name(initialTarget)}", prev);

        void AddPersistentTargetAction(string label, Action<CCSPlayerController, CCSPlayerController> action)
        {
            var opt = menu.AddItem(label, (a, item) =>
            {
                if (!IsWcsAdmin(a))
                {
                    item.PostSelectAction = PostSelectAction.Close;
                    return;
                }
                var target = ResolveVerifiedTarget(targetSlot, targetSteamId, isBot: false);
                if (target == null)
                {
                    _effects.PrintChat(a, "Target player disconnected.");
                    item.PostSelectAction = PostSelectAction.Close;
                    OpenAdminMenu(a, prev?.PrevMenu);
                    return;
                }
                action(a, target);
            });
            opt.PostSelectAction = PostSelectAction.Nothing;
        }

        AddPersistentTargetAction("Give +100 XP", (a, target) =>
        {
            // WCS-140: no success audit/report when 0 XP were credited.
            int awarded = _progression.GiveXp(target, 100, "admin grant", applyEventMultiplier: false, enforceMinPlayers: false);
            if (AdminXpGrantOutcome.IsSuccess(awarded))
                AuditAdminAction(a, "give_xp", World.SteamId(target), $"+{awarded} XP to {World.Name(target)} (requested +100 XP)");
            _effects.PrintChat(a, AdminXpGrantOutcome.FormatSingle(World.Name(target), 100, awarded));
        });
        AddPersistentTargetAction("Give +1 Level", (a, target) =>
        {
            _progression.GiveLevels(target, 1);
            AuditAdminAction(a, "give_level", World.SteamId(target), $"+1 level to {World.Name(target)}");
            _effects.PrintChat(a, $"Gave +1 level to {World.Name(target)}.");
        });
        AddPersistentTargetAction("Give +5 Levels", (a, target) =>
        {
            _progression.GiveLevels(target, 5);
            AuditAdminAction(a, "give_level", World.SteamId(target), $"+5 levels to {World.Name(target)}");
            _effects.PrintChat(a, $"Gave +5 levels to {World.Name(target)}.");
        });
        AddPersistentTargetAction("Take -1 Level", (a, target) =>
        {
            _progression.GiveLevels(target, -1);
            AuditAdminAction(a, "take_level", World.SteamId(target), $"-1 level from {World.Name(target)}");
            _effects.PrintChat(a, $"Removed 1 level from {World.Name(target)}.");
        });
        AddPersistentTargetAction("Give +10 Bank Levels", (a, _) => GrantBankLevelsToPlayer(a, targetSlot, targetSteamId, 10));
        AddPersistentTargetAction("Give +32 Bank Levels", (a, _) => GrantBankLevelsToPlayer(a, targetSlot, targetSteamId, 32));
        menu.AddItem("Force Change Race", (a, _) => OpenAdminForceRaceMenu(a, targetSlot, targetSteamId, menu));
        AddPersistentTargetAction("Reset Target Skills", (a, target) =>
        {
            var s = _progression.GetTypedSession(target);
            if (s != null && s.IsLoaded)
            {
                _progression.ApplySkillResetNow(target, s);
                AuditAdminAction(a, "reset_skills", World.SteamId(target), $"reset skills for {World.Name(target)}");
                _effects.PrintChat(a, $"Reset skills for {World.Name(target)}.");
            }
        });

        foreach (int amount in AdminGrantCommand.MoneyPresets)
            AddPersistentTargetAction($"Give ${amount}", (a, target) =>
            {
                int credit = AdminGrantCommand.GiveMoney(World, target, amount);
                string result = AdminGrantCommand.MoneyResult(World.Name(target), credit);
                if (credit > 0)
                {
                    AuditAdminAction(a, "give_money", World.SteamId(target), $"{result} (requested ${amount})");
                    if (World.Slot(a) != World.Slot(target)) _effects.PrintChat(target, $"An admin gave you ${credit}.");
                }
                _effects.PrintChat(a, result);
            });

        if (menu is PanoramaList playerBoard && Rich(admin))
        {
            PlayerBoard(admin, initialTarget, playerBoard, targetSlot, targetSteamId);
            return;
        }
        DisplayAdminMenu(menu, admin);
    }

    private void OpenAdminForceRaceMenu(CCSPlayerController admin, int targetSlot, ulong targetSteamId, IMenu? prev)
    {
        if (!IsWcsAdmin(admin)) return;
        var initialTarget = ResolveVerifiedTarget(targetSlot, targetSteamId, isBot: false);
        if (initialTarget == null)
        {
            _effects.PrintChat(admin, "Target player is no longer connected.");
            OpenAdminMenu(admin, prev?.PrevMenu?.PrevMenu);
            return;
        }

        var menu = CreateMenu(admin, $"Set Race for {World.Name(initialTarget)}", prev);
        foreach (var race in _registry.Races)
        {
            var r = race;
            var opt = menu.AddItem(r.Name, (a, item) =>
            {
                if (!IsWcsAdmin(a))
                {
                    item.PostSelectAction = PostSelectAction.Close;
                    return;
                }
                var target = ResolveVerifiedTarget(targetSlot, targetSteamId, isBot: false);
                if (target == null)
                {
                    _effects.PrintChat(a, "Target player disconnected.");
                    item.PostSelectAction = PostSelectAction.Close;
                    OpenAdminMenu(a, prev?.PrevMenu?.PrevMenu);
                    return;
                }
                _progression.TryChangeRace(target, r.Key, forceAdmin: true, out var msg);
                AuditAdminAction(a, "set_race", World.SteamId(target), $"{World.Name(target)} -> {r.Key}");
                _effects.PrintChat(a, $"Set {World.Name(target)}'s race to {r.Name}.");
                _effects.PrintChat(target, $"Admin changed your race: {msg}");
            });
            opt.PostSelectAction = PostSelectAction.Nothing;
        }
        AdminLayout(admin, menu, "tiles", "guild");
        DisplayAdminMenu(menu, admin);
    }
}
