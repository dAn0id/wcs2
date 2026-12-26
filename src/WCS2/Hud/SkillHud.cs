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
        if (!_cache.TryGetValue(slot, out var values) || values.GetValueOrDefault("wcsBar.shown") != bool.TrueString) return;
        float now = Server.CurrentTime;
        for (int i = 0; i < Capacity; i++)
        {
            var key = (slot, i);
            if (!_visible.TryGetValue(key, out var tile) || tile.Race != race || tile.Skill != skill) continue;
            if (CanPulse(now, tile.Last))
                _visible[key] = (race, skill, now);
            return;
        }
    }

    private CCSCustomHudLayout? _entity;
    private readonly Dictionary<int, Dictionary<string, string>> _cache = new();
    private readonly Dictionary<(int Slot, string Id), float> _pulses = new();
    internal static bool ShouldFlash(int rank, int previousRank, bool ultimate, int seconds, int previousSeconds)
        => rank > previousRank || (ultimate && rank > 0 && seconds == 0 && previousSeconds > 0);
    private readonly HashSet<ulong> _centered = new();
    public bool Centered(ulong id) => _centered.Contains(id);
    public void ToggleAnchor(ulong id)
    {
        if (!_centered.Remove(id)) _centered.Add(id);
    }
    public void Disconnect(ulong id) => _centered.Remove(id);
    public bool Ready => _entity is { IsValid: true };
    public void Start()
    {
        if (Ready) return;
        _cache.Clear();
        _entity = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout")
            ?? throw new InvalidOperationException("custom_hud_layout unavailable");
        _entity.StrLayout = Layout;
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
    {
        _toasts[(p.Slot, recap)] = new(title, body, Server.CurrentTime + seconds);
    }

    internal static int Percent(int xp, int required) =>
        required > 0 ? (int)Math.Clamp(100L * xp / required, 0, 100) : 0;

    public void Draw(CCSPlayerController player, SkillBarState? bar, bool hideToasts = false, int shield = -1)
    {
        if (!Ready) return;
        if (!_cache.TryGetValue(player.Slot, out var values))
            _cache[player.Slot] = values = new();
        void Text(string id, string value)
        {
            if (values.GetValueOrDefault(id) == value) return;
            _entity!.SetDialogVariableStringForPlayer(player, id, "text", value);
            values[id] = value;
        }
        void Flag(string id, string name, bool on)
        {
            var key = id + "." + name;
            if (values.GetValueOrDefault(key) == on.ToString()) return;
            _entity!.SetHasClassForPlayer(player, id, name, on);
            values[key] = on.ToString();
        }
        void Toast(bool recap, string id)
        {
            var key = (player.Slot, recap);
            if (_toasts.TryGetValue(key, out var item))
            {
                if (item.Visible(Server.CurrentTime, recap, player.PawnIsAlive))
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
        Toast(true, "wcsRecap");
        Toast(false, "wcsNotice");
        if (bar == null || bar.Slots.Count == 0) { Flag("wcsBar", "shown", false); return; }
        void Variant(string id, string next)
        {
            if (values.TryGetValue(id, out var previous))
            {
                if (previous == next) return;
                _entity!.SetHasClassForPlayer(player, id, previous, false);
            }
            _entity!.SetHasClassForPlayer(player, id, next, true);
            values[id] = next;
        }
        int start = PageStart(bar.Slots.Count, Server.CurrentTime);
        int count = Math.Min(Capacity, bar.Slots.Count - start);
        Text("wcsRace", bar.RaceName);
        Flag("wcsBar", "hasPoints", bar.Unspent > 0);
        if (bar.Unspent > 0) Text("wcsPoints", $"+{bar.Unspent} SP");
        Variant("wcsBar", $"size{count}");
        bool centered = Centered(player.SteamID);
        Flag("wcsBar", "centered", centered);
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
        values["itemCount"] = itemCount.ToString();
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
            values["xp"] = xp;
        }
        for (int i = 0; i < Capacity; ++i)
        {
            Flag($"wcsCell{i}", "unused", i >= count);
            if (i >= count)
            {
                _visible.Remove((player.Slot, i));
                continue;
            }
            var skill = bar.Slots[start + i];
            Variant($"wcsIcon{i}", skill.Icon);
            Text($"wcsCaption{i}", skill.Name);
            Flag($"wcsSlot{i}", "Ultimate", skill.Ultimate);
            Flag($"wcsSlot{i}", "IconRed", skill.IconColor == "red");
            Flag($"wcsSlot{i}", "IconBlue", skill.IconColor == "blue");
            Flag($"wcsSlot{i}", "IconGold", skill.IconColor == "gold");
            Flag($"wcsSlot{i}", "Ability", skill.Ability);
            int rank = skill.Level;
            int seconds = skill.SecondsLeft;
            string tile = $"wcsSlot{i}";
            var key = (player.Slot, tile);
            string identity = bar.RaceKey + "/" + skill.Key;
            var index = (player.Slot, i);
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
                _pulses[key] = Server.CurrentTime + .48f;
                Flag(tile, "justMastered", oldRank < skill.MaxLevel && rank >= skill.MaxLevel);
            }
            values[tile] = identity;
            Flag(tile, "mastered", rank > 0 && rank >= skill.MaxLevel && skill.MaxLevel > 0);
            bool upgrade = _pulses.GetValueOrDefault(key) > Server.CurrentTime;
            if (!upgrade) Flag(tile, "justMastered", false);
            float age = Server.CurrentTime - _visible[index].Last;
            Flag(tile, "pulse", upgrade || (!bar.Disabled && rank > 0 && age >= 0 && age < .42f));
            Flag($"wcsSlot{i}", "locked", rank <= 0);
            Flag($"wcsSlot{i}", "cooling", seconds > 0 && rank > 0);
            Text($"wcsRank{i}", rank.ToString());
            Text($"wcsTime{i}", seconds.ToString());
        }
        Flag("wcsBar", "shown", true);
    }
}
