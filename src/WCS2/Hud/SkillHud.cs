using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace WCS2.Hud;

internal sealed class SkillHud : IDisposable
{
    internal const string Layout = "panorama/layout/custom_game/wcs2_hud.xml";
    internal const int Capacity = 6;
    // Leave room for the rounded ends. Panorama uses a single horizontal flow.
    internal static int ItemStep(int count, bool centered)
        => (centered ? 304 : 272) / Math.Max(8, count);
    // Re-evaluate the live pawn every draw, including mid-round revivals.
    internal static bool ShowLiveBar(bool matchPanel, bool alive, bool preview)
        => !matchPanel && (alive || preview);
    internal static int PageStart(int count, float time) =>
        count <= Capacity ? 0 : (int)(time / 6) % ((count + Capacity - 1) / Capacity) * Capacity;
    // A combat callback only records time. Panorama changes stay on the HUD draw loop.
    private readonly Dictionary<(int Slot, int Index), (string Race, string Skill, float Last)> _visible = new();
    internal static bool CanPulse(float now, float last) => now < last || now - last >= .8f;
    internal void OnSkillTriggered(int slot, string race, string skill)
    {
        // Gate before reading the native clock: hidden bars stay untouched.
        if (!_cache.TryGetValue(slot, out var values) || values.GetValueOrDefault("wcsBar.shown") != bool.TrueString) return;
        RecordPulse(slot, race, skill, Server.CurrentTime);
    }

    // Records a trigger flash for the visible tile; hidden bars and unknown
    // skills record nothing, and flashes are rate-limited by CanPulse.
    internal bool RecordPulse(int slot, string race, string skill, float now)
    {
        if (!_cache.TryGetValue(slot, out var values) || values.GetValueOrDefault("wcsBar.shown") != bool.TrueString) return false;
        for (int i = 0; i < Capacity; i++)
        {
            var key = (slot, i);
            if (!_visible.TryGetValue(key, out var tile) || tile.Race != race || tile.Skill != skill) continue;
            if (!CanPulse(now, tile.Last)) return false;
            _visible[key] = (race, skill, now);
            return true;
        }
        return false;
    }

    private CCSCustomHudLayout? _entity;
    private readonly Dictionary<int, Dictionary<string, string>> _cache = new();
    private readonly Dictionary<(int Slot, string Id), float> _pulses = new();
    internal static bool ShouldFlash(int rank, int previousRank, bool ultimate, int seconds, int previousSeconds)
        => rank > previousRank || (ultimate && rank > 0 && seconds == 0 && previousSeconds > 0);
    public bool Ready => _entity is { IsValid: true };
    internal bool ExtendedIcons { get; private set; }
    internal string ActiveLayout => ExtendedIcons ? "panorama/layout/custom_game/wcs2_hud_v2.xml" : Layout;

    internal void SelectLayout(bool extended)
    {
        if (extended == ExtendedIcons) return;
        Dispose();
        ExtendedIcons = extended;
    }

    public void Start()
    {
        if (Ready) return;
        _cache.Clear();
        _entity = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")
            ?? throw new InvalidOperationException("custom_hud_layout unavailable");
        _entity.StrLayout = ActiveLayout;
        _entity.DispatchSpawn();
    }

    public void Dispose()
    {
        if (Ready) _entity!.Remove();
        Reset();
    }
    public void Reset() { _visible.Clear(); _pulses.Clear(); _cache.Clear(); _entity = null; }
    public void Forget(int slot)
    {
        _cache.Remove(slot);
        for (int i = 0; i < Capacity; i++)
        {
            _visible.Remove((slot, i));
            _pulses.Remove((slot, $"wcsSlot{i}"));
        }
        _toasts.Remove((slot, true));
        _toasts.Remove((slot, false));
    }

    private readonly Dictionary<(int Slot, bool Recap), ToastState> _toasts = new();
    public void ClearToasts() => _toasts.Clear();
    public void ShowToast(CCSPlayerController p, string title, string body, int seconds, bool recap)
        => ShowToastAt(p.Slot, title, body, seconds, recap, Server.CurrentTime);

    internal void ShowToastAt(int slot, string title, string body, int seconds, bool recap, float now)
    {
        _toasts[(slot, recap)] = new(title, body, now + seconds);
    }

    internal static int Percent(int xp, int required) =>
        required > 0 ? (int)Math.Clamp(100L * xp / required, 0, 100) : 0;

    // One dialog-variable/class write plus the cache entry it commits once
    // the native write succeeded; Text and Flag both null is a cache-only
    // commit (item count, xp class, tile identity).
    internal readonly record struct DrawOp(string Id, string? Text, string? Flag, bool On,
        string CacheKey, string CacheValue);

    public void Draw(CCSPlayerController player, SkillBarState? bar, bool pawnAlive, bool hideToasts = false, int shield = -1, WeeklyHud? weekly = null, int position = 0, EffectsHud? effects = null, MiniState? mini = null)
    {
        if (!Ready) return;
        var ops = BuildDrawPlan(player.Slot, bar, hideToasts, shield,
            Server.CurrentTime, pawnAlive, mini == null && position == 1, weekly, mini == null && position == 2, effects, mini: mini,
            hideBar: position == WCS2.Core.PlayerSession.SkillHudOff);
        ApplyDrawPlan(player.Slot, ops,
            (id, value) => _entity!.SetDialogVariableStringForPlayer(player, id, "text", value),
            (id, name, on) => _entity!.SetHasClassForPlayer(player, id, name, on));
    }

    internal void ApplyDrawPlan(int slot, IReadOnlyList<DrawOp> ops,
        Action<string, string> text, Action<string, string, bool> flag)
    {
        if (!_cache.TryGetValue(slot, out var values))
            _cache[slot] = values = new();
        foreach (var op in ops)
        {
            if (op.Text != null) text(op.Id, op.Text);
            else if (op.Flag != null) flag(op.Id, op.Flag, op.On);
            values[op.CacheKey] = op.CacheValue;
        }
    }

    // Builds every write for one HUD draw in display order, deduplicated
    // against the slot cache (a working copy, so pending writes are visible
    // to later reads exactly as the inline cache updates were). Toast,
    // visible-tile and pulse state mutate during planning; the cache itself
    // only commits in ApplyDrawPlan after each native write.
    internal List<DrawOp> BuildDrawPlan(int slot, SkillBarState? bar, bool hideToasts,
        int shield, float now, bool pawnAlive, bool centered, WeeklyHud? weekly = null, bool left = false, EffectsHud? effects = null, bool hideBar = false, MiniState? mini = null)
    {
        if (!_cache.TryGetValue(slot, out var cached))
            _cache[slot] = cached = new();
        var values = new Dictionary<string, string>(cached);
        var ops = new List<DrawOp>();
        void Text(string id, string value)
        {
            if (values.GetValueOrDefault(id) == value) return;
            ops.Add(new(id, value, null, false, id, value));
            values[id] = value;
        }
        void Flag(string id, string name, bool on)
        {
            var key = id + "." + name;
            if (values.GetValueOrDefault(key) == on.ToString()) return;
            ops.Add(new(id, null, name, on, key, on.ToString()));
            values[key] = on.ToString();
        }
        void Cache(string key, string value)
        {
            ops.Add(new(key, null, null, false, key, value));
            values[key] = value;
        }
        void Toast(bool recap, string id)
        {
            var key = (slot, recap);
            if (_toasts.TryGetValue(key, out var item))
            {
                if (item.Visible(now, recap, pawnAlive))
                {
                    Text(id + "Title", item.Title);
                    Text(id + "Body", item.Body);
                    Flag(id, "shown", !hideToasts);
                    return;
                }
                _toasts.Remove(key);
            }
            Flag(id, "shown", false);
        }
        void Effects(int side, List<EffectTile>? tiles)
        {
            string group = $"fxSide{side}";
            int count = tiles?.Count ?? 0;
            if (count == 0)
            {
                if (values.ContainsKey(group + ".shown")) Flag(group, "shown", false);
                return;
            }
            Flag(group, "single", count <= 4);
            for (int i = 0; i < EffectsHud.Capacity; i++)
            {
                int id = side * EffectsHud.Capacity + i;
                string tile = $"fxTile{id}";
                Flag(tile, "shown", i < count);
                if (i >= count) continue;
                var item = count > EffectsHud.Capacity && i == EffectsHud.Capacity-1
                    ? new EffectTile("star","More",$"+{count-i}") : tiles![i];
                Variant($"fxIcon{id}",item.Icon);
                Text($"fxName{id}",item.Name);
                Text($"fxValue{id}",item.Value);
                Variant($"fxSweep{id}",$"arc{item.Sweep}");
                Flag($"fxSweep{id}","active",item.Sweep > 0);
            }
            Flag(group, "shown", true);
        }
        if (ExtendedIcons)
        {
            Effects(0, bar == null ? null : effects?.Buffs);
            Effects(1, bar == null ? null : effects?.Debuffs);
        }
        if (mini != null && ExtendedIcons && bar != null && pawnAlive)
        {
            Flag("miRoot","Mini",true);
            bool compact = mini.Style != HudDesign.Classic;
            // Shift both halves by half a tile pitch per unmatched visible effect.
            if (compact && effects != null)
            {
                int buffs = Math.Min(EffectsHud.Capacity, effects.Buffs.Count);
                int debuffs = Math.Min(EffectsHud.Capacity, effects.Debuffs.Count);
                string balance = "balance" + (EffectsHud.Capacity + buffs - debuffs);
                if (buffs > 0) Variant("fxSide0", balance);
                if (debuffs > 0) Variant("fxSide1", balance);
            }
            bool totem = mini.Style == HudDesign.Totem;
            if (totem) Variant("miAmmoFill", "ticks" + mini.MagazineTicks);
            Flag("miRoot","compactHud",compact);
            // Keep the original Workshop class for clients with the Veil test package.
            Variant("miRoot",mini.Style == HudDesign.Arcane ? "skinVeil" : "skin"+mini.Style);
            Flag("miRoot","hasItems",!hideBar && bar.Slots.Count > 0 && bar.Items.Count > 0);
            Text("miMoney",FormattableString.Invariant($"${mini.Cash:N0}"));
            if (compact) Text("miVeilMax",$"/ {mini.MaxHp}");
            Text("miHp",totem ? $"{mini.Hp} / {mini.MaxHp}" : compact ? mini.Hp.ToString() : $"HP   {mini.Hp} / {mini.MaxHp}");
            Text("miArmor",compact ? mini.Armor.ToString() : $"ARMOR   {mini.Armor}");
            Text("miGun",mini.Gun);
            Text("miClip",mini.Clip);
            Text("miReserve",mini.Reserve);
            Flag("miMag","shown",mini.Reserve.Length>0);
            Text("miLevel",bar.Level.ToString());
            Text("miRace",bar.RaceName);
            Text("miPoints",bar.Unspent>0 ? $"+{bar.Unspent} SP" : "");
            Variant("miPortrait",mini.Portrait);
            Variant("miHpFill",(compact && !totem ? "liquid" : "x")+Percent(mini.Hp,mini.MaxHp));
            Variant("miArmorFill",(compact && !totem ? "liquid" : "x")+Percent(mini.Armor,100));
            int progressPercent = Percent(bar.Xp,bar.RequiredXp);
            if (mini.Style == HudDesign.Eclipse)
            {
                // Both segments stop at the portrait. Fill the left half first.
                Variant("miXp","x"+Math.Min(100, 2 * progressPercent));
                Variant("miXpRight","x"+Math.Max(0, 2 * progressPercent - 100));
            }
            else Variant("miXp","x"+progressPercent);
        }
        else if (values.ContainsKey("miRoot.Mini")) { Flag("miRoot","Mini",false); Flag("miRoot","compactHud",false); Flag("miRoot","hasItems",false); Variant("miRoot","skinClassic"); }
        Toast(true, "wcsRecap");
        Toast(false, "wcsNotice");
        if (ExtendedIcons && weekly is { } view && bar != null && (pawnAlive || view.Preview))
        {
            Variant("wkHud", mini != null ? (RadarSettings.Supports(mini.Style) ? (view.Position switch { 4 => "miArmorSide", 1 => "miBeside", _ => "miBelow" }) : "miWeek") : view.Position switch { 1 => "besideRadar", 2 => "belowScore", 3 => "betweenBuyArmor", _ => "belowRadar" });
            Text("wkRace", view.FeaturedRace ?? bar.RaceName);
            Text("wkScore", view.Paused ? "Paused" : $"{view.Book.Completed} / {view.Plan.Tasks.Length}");
            for (int i = 0; i < 6; i++)
            {
                string row = $"wkRow{i}";
                Flag(row, "shown", i < view.Plan.Tasks.Length);
                if (i >= view.Plan.Tasks.Length) continue;
                var task = view.Book.TaskAt(view.Plan, i);
                int progress = view.Book.Counts[i];
                Text($"wkName{i}", task.ShortName);
                Text($"wkReward{i}", task.Reward.HudLabel);
                Text($"wkValue{i}", FormattableString.Invariant($"{progress:N0} / {task.Goal:N0}"));
                Variant($"wkFill{i}", $"wk{Menus.WcsMenuService.WeeklyPercent(progress, task.Goal)}");
                Variant(row, progress < task.Goal ? "pending" : view.Book.Paid(i) ? "done" : "ready");
            }
            Flag("wkHud", "shown", true);
        }
        else if (values.ContainsKey("wkHud.shown")) Flag("wkHud", "shown", false);
        if (hideBar || bar == null || bar.Slots.Count == 0) { Flag("wcsBar", "shown", false); return ops; }
        void Variant(string id, string next)
        {
            if (values.TryGetValue(id, out var previous))
            {
                if (previous == next) return;
                ops.Add(new(id, null, previous, false, id, previous));
            }
            ops.Add(new(id, null, next, true, id, next));
            values[id] = next;
        }
        int start = PageStart(bar.Slots.Count, now);
        int count = Math.Min(Capacity, bar.Slots.Count - start);
        Text("wcsRace", bar.RaceName);
        Flag("wcsBar", "hasPoints", bar.Unspent > 0);
        if (bar.Unspent > 0) Text("wcsPoints", $"+{bar.Unspent} SP");
        Variant("wcsBar", $"size{count}");
        Flag("wcsBar", "centered", centered);
        if (ExtendedIcons) Flag("wcsBar", "bottomLeft", left);
        int itemCount = bar.Items.Count;
        int.TryParse(values.GetValueOrDefault("itemCount"), out int previousCount);
        if (itemCount > 0)
        {
            Variant("wcsItemRow", $"step{ItemStep(itemCount, centered)}");
            for (int i = 0; i < itemCount; i++)
            {
                string id = $"wcsItem{i}";
                Variant(id, bar.Items[i]);
                if (i >= previousCount) Flag(id, "active", true);
            }
        }
        for (int i = itemCount; i < previousCount; i++) Flag($"wcsItem{i}", "active", false);
        Cache("itemCount", itemCount.ToString());
        Flag("wcsItems", "shown", itemCount > 0);
        Text("wcsLevel", (bar.Prestige > 0 ? $"★{bar.Prestige}  " : "") + $"Lvl. {bar.Level}");
        Flag("wcsBar", "disabled", bar.Disabled);
        Flag("wcsShieldTrack", "charged", shield >= 0);
        if (shield >= 0) Variant("wcsShield", $"x{shield}");
        string xp = "x" + Percent(bar.Xp, bar.RequiredXp);
        if (values.GetValueOrDefault("xp") != xp)
        {
            if (values.TryGetValue("xp", out var old)) Flag("wcsXp", old, false);
            Flag("wcsXp", xp, true);
            Cache("xp", xp);
        }
        for (int i = 0; i < Capacity; ++i)
        {
            Flag($"wcsCell{i}", "unused", i >= count);
            if (i >= count)
            {
                _visible.Remove((slot, i));
                continue;
            }
            var skill = bar.Slots[start + i];
            Variant($"wcsIcon{i}", SkillVisual.ForLayout(skill.Icon, ExtendedIcons));
            Text($"wcsCaption{i}", skill.Name);
            Flag($"wcsSlot{i}", "Ultimate", skill.Ultimate);
            Flag($"wcsSlot{i}", "IconRed", skill.IconColor == "red");
            Flag($"wcsSlot{i}", "IconBlue", skill.IconColor == "blue");
            Flag($"wcsSlot{i}", "IconGold", skill.IconColor == "gold");
            Flag($"wcsSlot{i}", "Ability", skill.Ability);
            int rank = skill.Level;
            int seconds = skill.SecondsLeft;
            if (mini != null && seconds>0) Variant($"miShade{i}","cd"+(skill.Arc>0?skill.Arc:100));
            string tile = $"wcsSlot{i}";
            var key = (slot, tile);
            string identity = bar.RaceKey + "/" + skill.Key;
            var index = (slot, i);
            if (!_visible.TryGetValue(index, out var visible) || visible.Race != bar.RaceKey || visible.Skill != skill.Key)
                _visible[index] = (bar.RaceKey, skill.Key, float.NegativeInfinity);
            if (values.GetValueOrDefault(tile) != identity)
            {
                _pulses.Remove(key);
                Flag(tile, "justMastered", false);
            }
            else if (!bar.Disabled && int.TryParse(values.GetValueOrDefault($"wcsRank{i}"), out int oldRank)
                && int.TryParse(values.GetValueOrDefault($"wcsTime{i}"), out int oldTime)
                && ShouldFlash(rank, oldRank, skill.Ultimate, seconds, oldTime))
            {
                _pulses[key] = now + .48f;
                Flag(tile, "justMastered", oldRank < skill.MaxLevel && rank >= skill.MaxLevel);
            }
            Cache(tile, identity);
            Flag(tile, "mastered", rank > 0 && rank >= skill.MaxLevel && skill.MaxLevel > 0);
            bool upgrade = _pulses.GetValueOrDefault(key) > now;
            if (!upgrade) Flag(tile, "justMastered", false);
            float age = now - _visible[index].Last;
            Flag(tile, "pulse", upgrade || (!bar.Disabled && rank > 0 && age >= 0 && age < .42f));
            Flag($"wcsSlot{i}", "locked", rank <= 0);
            Flag($"wcsSlot{i}", "cooling", seconds > 0 && rank > 0);
            Text($"wcsRank{i}", rank.ToString());
            Text($"wcsTime{i}", seconds.ToString());
        }
        Flag("wcsBar", "shown", true);
        return ops;
    }
}
