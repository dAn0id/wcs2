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

    private readonly Dictionary<(int, int), int> _critical = new();
    internal void MarkCritical(int attacker, int victim) => _critical[(attacker, victim)] = Server.TickCount;

    internal void Healing(CCSPlayerController player, int amount, float size, ILogger logger)
    {
        if (amount <= 0 || !player.IsValid || player.IsBot || !Visible(player.SteamID) ||
            player.PlayerPawn.Value is not { AbsOrigin: { } pos } pawn) return;
        var angles = pawn.EyeAngles;
        var (forward, up) = HealingOffset(angles.X);
        float yaw = angles.Y * MathF.PI / 180;
        float eye = pawn.ViewOffset.Z > 1 ? pawn.ViewOffset.Z : 64;
        Draw(player, new Vector(pos.X + forward * MathF.Cos(yaw), pos.Y + forward * MathF.Sin(yaw), pos.Z + eye + up),
            $"+{amount}", Color.LightGreen, size * .72f, logger, healing: true);
    }

    // Aim 18 degrees above the view axis (~28% from the top at 74 degrees vertical FOV).
    internal static (float Forward, float Up) HealingOffset(float pitch)
    {
        float elevation = (18f - pitch) * MathF.PI / 180;
        return (115f * MathF.Cos(elevation), 115f * MathF.Sin(elevation));
    }

    internal void Show(EventPlayerHurt ev, float fontSize, ILogger logger)
        => ShowHit(ev.Attacker, ev.Userid, ev.DmgHealth, fontSize, logger, weaponHit: true);

    internal void ShowHit(CCSPlayerController? attacker, CCSPlayerController? victim, int damage,
        float fontSize, ILogger logger, bool weaponHit = false, bool shield = false)
    {
        if (damage <= 0 || attacker is not { IsValid: true, IsBot: false } ||
            victim is not { IsValid: true } || attacker.Slot == victim.Slot ||
            !Visible(attacker.SteamID) || victim.PlayerPawn.Value?.AbsOrigin is not { } origin) return;
        bool critical = weaponHit && _critical.Remove((attacker.Slot, victim.Slot), out var tick) && tick == Server.TickCount;
        if (shield)
        {
            Draw(attacker, new Vector(origin.X, origin.Y, origin.Z + 24), $"-{damage}", Color.DeepSkyBlue, fontSize, logger);
            return;
        }
        Draw(attacker, origin, $"-{damage}", critical ? Color.Gold : DamageColor(damage),
            critical ? fontSize * 1.25f : fontSize, logger);
    }

    private void Draw(CCSPlayerController attacker, Vector origin, string label, Color color, float fontSize, ILogger logger, bool healing = false)
    {
        if (_active.Count >= 64) return;
        CPointWorldText? text = null;
        try
        {
            var pos = healing ? origin : new Vector(origin.X + Random.Shared.NextSingle() * 20 - 10,
                origin.Y + Random.Shared.NextSingle() * 20 - 10, origin.Z + 76);
            text = Utilities.CreateEntityByName<CPointWorldText>("point_worldtext");
            if (text is not { IsValid: true }) return;
            text.MessageText = label;
            text.Enabled = true;
            text.Fullbright = true;
            text.FontSize = fontSize;
            text.WorldUnitsPerPx = 0.25f;
            text.Color = color;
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
        if (!slot.HasValue) _critical.Clear();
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
