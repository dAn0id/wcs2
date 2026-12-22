using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace WCS2.Services;

// Adapted from Tactical-Waiting's DmgNumbers 0.1.2. World text works independently of Panorama.
internal sealed class DamageNumbers
{
    private sealed record Number(CPointWorldText Text, int Owner, float Born, Vector Position);
    private readonly List<Number> _active = new();
    private readonly HashSet<ulong> _hidden = new();

    internal bool Visible(ulong steamId) => !_hidden.Contains(steamId);

    internal bool Toggle(ulong steamId, int slot)
    {
        if (_hidden.Remove(steamId)) return true;
        _hidden.Add(steamId);
        Clear(slot);
        return false;
    }

    internal static Color DamageColor(int damage) => damage switch
    {
        > 75 => Color.Red,
        > 35 => Color.FromArgb(255, 220, 0),
        _ => Color.White
    };

    internal void Show(EventPlayerHurt ev, float fontSize, ILogger logger)
    {
        if (_active.Count >= 64) return;
        CPointWorldText? text = null;
        try
        {
            var attacker = ev.Attacker;
            var victim = ev.Userid;
            int damage = ev.DmgHealth;
            if (damage <= 0 || attacker is not { IsValid: true, IsBot: false } ||
                victim is not { IsValid: true } || attacker.Slot == victim.Slot ||
                !Visible(attacker.SteamID) || victim.PlayerPawn.Value?.AbsOrigin is not { } origin) return;

            var pos = new Vector(origin.X + Random.Shared.NextSingle() * 20 - 10,
                origin.Y + Random.Shared.NextSingle() * 20 - 10, origin.Z + 76);
            text = Utilities.CreateEntityByName<CPointWorldText>("point_worldtext");
            if (text is not { IsValid: true }) return;
            text.MessageText = $"-{damage}";
            text.Enabled = true;
            text.Fullbright = true;
            text.FontSize = fontSize;
            text.WorldUnitsPerPx = 0.25f;
            text.Color = DamageColor(damage);
            text.JustifyHorizontal = PointWorldTextJustifyHorizontal_t.POINT_WORLD_TEXT_JUSTIFY_HORIZONTAL_CENTER;
            text.JustifyVertical = PointWorldTextJustifyVertical_t.POINT_WORLD_TEXT_JUSTIFY_VERTICAL_CENTER;
            text.ReorientMode = PointWorldTextReorientMode_t.POINT_WORLD_TEXT_REORIENT_AROUND_UP;
            text.DispatchSpawn();
            text.Teleport(pos, new QAngle(0, 0, 90), new Vector(0, 0, 0));
            _active.Add(new Number(text, attacker.Slot, Server.CurrentTime, pos));
        }
        catch (Exception ex)
        {
            if (text is not null) Remove(text);
            logger.LogWarning(ex, "[WCS2] Could not display damage number");
        }
    }

    internal void Filter(CCheckTransmitInfoList viewers)
    {
        if (_active.Count == 0) return;
        foreach (var (info, viewer) in viewers)
        {
            if (viewer is null) continue;
            foreach (var n in _active)
                if (viewer.Slot != n.Owner && n.Text.IsValid)
                    info.TransmitEntities.Remove(n.Text);
        }
    }

    internal void Tick(bool enabled)
    {
        if (_active.Count == 0) return;
        float now = Server.CurrentTime;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var n = _active[i];
            float age = now - n.Born;
            if (enabled && age >= 0 && age < 1 && n.Text.IsValid)
            {
                var p = n.Position;
                n.Text.Teleport(new Vector(p.X, p.Y, p.Z + 60 * age), new QAngle(0, 0, 90), new Vector(0, 0, 0));
                continue;
            }
            Remove(n.Text);
            _active.RemoveAt(i);
        }
    }

    internal void Clear(int? slot = null)
    {
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            if (slot.HasValue && _active[i].Owner != slot.Value) continue;
            Remove(_active[i].Text);
            _active.RemoveAt(i);
        }
    }

    private static void Remove(CPointWorldText text)
    {
        try { if (text.IsValid) text.Remove(); }
        catch (Exception) { /* Map teardown may already have removed the entity. */ }
    }
}
