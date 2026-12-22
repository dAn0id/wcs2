using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace WCS2.Hud;

internal sealed class OrcHud : IDisposable
{
    internal const string Layout = "panorama/layout/custom_game/wcs2_orc.xml";
    internal static readonly string[] Keys = ["critical_strike", "critical_grenade", "reincarnation", "chain_lightning"];
    private CCSCustomHudLayout? _entity;
    private readonly Dictionary<int, Dictionary<string, string>> _cache = new();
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
    public void Reset() { _cache.Clear(); _entity = null; }
    public void Forget(int slot) => _cache.Remove(slot);

    internal static int Percent(int xp, int required) =>
        required > 0 ? (int)Math.Clamp(100L * xp / required, 0, 100) : 0;

    public void Draw(CCSPlayerController player, SkillBarState? bar)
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
        if (bar == null) { Flag("wcsBar", "shown", false); return; }
        Flag("wcsBar", "centered", Centered(player.SteamID));
        Text("wcsLevel", (bar.Prestige > 0 ? $"★{bar.Prestige}  " : "") + $"Level {bar.Level}");
        Flag("wcsBar", "disabled", bar.Disabled);
        string xp = "x" + Percent(bar.Xp, bar.RequiredXp);
        if (values.GetValueOrDefault("xp") != xp)
        {
            if (values.TryGetValue("xp", out var old)) Flag("wcsXp", old, false);
            Flag("wcsXp", xp, true);
            values["xp"] = xp;
        }
        for (int i = 0; i < Keys.Length; ++i)
        {
            var skill = bar.Slots.FirstOrDefault(x => string.Equals(x.Key, Keys[i], StringComparison.OrdinalIgnoreCase));
            int rank = skill?.Level ?? 0;
            int seconds = skill?.SecondsLeft ?? 0;
            Flag($"wcsSlot{i}", "locked", rank <= 0);
            Flag($"wcsSlot{i}", "cooling", seconds > 0 && rank > 0);
            Text($"wcsRank{i}", rank.ToString());
            Text($"wcsTime{i}", seconds.ToString());
        }
        Flag("wcsBar", "shown", true);
    }
}
