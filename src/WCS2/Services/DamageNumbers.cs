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
    internal void MarkCritical(int attacker, int victim) => MarkCriticalAt(attacker, victim, Server.TickCount);

    internal void MarkCriticalAt(int attacker, int victim, int tick)
        => _critical[(attacker, victim)] = tick;

    // A weapon hit consumes the attacker's critical mark for this victim
    // even when it is stale; it only counts on the tick it was marked.
    // Non-weapon hits leave the mark for the weapon hit that follows.
    internal bool ConsumeCritical(int attacker, int victim, bool weaponHit, int currentTick)
    {
        if (!weaponHit) return false;
        return _critical.Remove((attacker, victim), out var tick) && tick == currentTick;
    }

    // Healing numbers only for real, opted-in players with a live pawn.
    internal static bool CanShowHealing(int amount, bool playerValid, bool isBot,
        bool visible, bool hasPawn)
        => amount > 0 && playerValid && !isBot && visible && hasPawn;

    internal void Healing(CCSPlayerController player, int amount, float size, ILogger logger)
    {
        // Gate inputs in original short-circuit order: a non-positive amount
        // never touches the player, a bot never reaches the pawn read.
        bool valid = amount > 0 && player.IsValid;
        bool isBot = valid && player.IsBot;
        bool visible = valid && !isBot && Visible(player.SteamID);
        bool hasPawn = visible && player.PlayerPawn.Value is { AbsOrigin: not null };
        if (!CanShowHealing(amount, valid, isBot, visible, hasPawn)) return;
        var pawn = player.PlayerPawn.Value!;
        var pos = pawn.AbsOrigin!;
        var angles = pawn.EyeAngles;
        var plan = PlanHealing(amount, pos.X, pos.Y, pos.Z, angles.X, angles.Y,
            pawn.ViewOffset.Z, size)!.Value;
        Draw(player, new Vector(plan.X, plan.Y, plan.Z),
            plan.Label, Color.LightGreen, plan.Size, logger, healing: true);
    }

    internal readonly record struct HealingPlan(float X, float Y, float Z, string Label, float Size);

    // Healing numbers float ahead of and above the eye line; a missing view
    // offset (<= 1) falls back to standing eye height.
    internal static HealingPlan? PlanHealing(int amount, float x, float y, float z,
        float pitch, float yawDegrees, float viewOffsetZ, float size)
    {
        if (amount <= 0) return null;
        var (forward, up) = HealingOffset(pitch);
        float yaw = yawDegrees * MathF.PI / 180;
        float eye = viewOffsetZ > 1 ? viewOffsetZ : 64;
        return new(x + forward * MathF.Cos(yaw), y + forward * MathF.Sin(yaw),
            z + eye + up, $"+{amount}", size * .72f);
    }

    // Aim 18 degrees above the view axis (~28% from the top at 74 degrees vertical FOV).
    internal static (float Forward, float Up) HealingOffset(float pitch)
    {
        float elevation = (18f - pitch) * MathF.PI / 180;
        return (115f * MathF.Cos(elevation), 115f * MathF.Sin(elevation));
    }

    // Damage numbers only for real attackers who opted in, never for
    // self-damage, and only with a victim pawn to anchor to.
    internal static bool CanShowHit(int damage, bool attackerOk, bool victimValid,
        bool selfHit, bool visible, bool hasOrigin)
        => damage > 0 && attackerOk && victimValid && !selfHit && visible && hasOrigin;

    internal void Show(EventPlayerHurt ev, float fontSize, ILogger logger)
        => ShowHit(ev.Attacker, ev.Userid, ev.DmgHealth, fontSize, logger, weaponHit: true);

    internal void ShowHit(CCSPlayerController? attacker, CCSPlayerController? victim, int damage,
        float fontSize, ILogger logger, bool weaponHit = false, bool shield = false)
    {
        if (!CanShowHit(damage,
                attacker is { IsValid: true, IsBot: false },
                victim is { IsValid: true },
                damage > 0 && attacker != null && victim != null && attacker.Slot == victim.Slot,
                damage > 0 && attacker is { IsValid: true, IsBot: false } && Visible(attacker.SteamID),
                damage > 0 && victim is { IsValid: true } &&
                    victim.PlayerPawn.Value?.AbsOrigin != null)) return;
        var origin = victim!.PlayerPawn.Value!.AbsOrigin!;
        bool critical = ConsumeCritical(attacker!.Slot, victim!.Slot, weaponHit, Server.TickCount);
        var plan = PlanHit(damage, shield, critical, fontSize)!.Value;
        Draw(attacker!, new Vector(origin.X, origin.Y, origin.Z + plan.HeightOffset),
            plan.Label, plan.Color, plan.Size, logger);
    }

    internal readonly record struct HitPlan(string Label, Color Color, float Size, float HeightOffset);

    // Shield hits render blue and lower on the body, criticals gold and
    // larger; shield wins over critical for color, size and height.
    internal static HitPlan? PlanHit(int damage, bool shield, bool critical, float fontSize)
    {
        if (damage <= 0) return null;
        if (shield)
            return new($"-{damage}", Color.DeepSkyBlue, fontSize, 24);
        return new($"-{damage}", critical ? Color.Gold : DamageColor(damage),
            critical ? fontSize * 1.25f : fontSize, 0);
    }

    // World-text position for a number: healing numbers sit exactly at the
    // planned spot, damage numbers jitter around the victim at head height.
    internal static (float X, float Y, float Z) DrawPosition(
        float x, float y, float z, bool healing, float jitterX, float jitterY)
        => healing
            ? (x, y, z)
            : (x + jitterX * 20 - 10, y + jitterY * 20 - 10, z + 76);

    internal const int MaxActive = 64;

    private void Draw(CCSPlayerController attacker, Vector origin, string label, Color color, float fontSize, ILogger logger, bool healing = false)
    {
        if (_active.Count >= MaxActive) return;
        CPointWorldText? text = null;
        try
        {
            var (px, py, pz) = DrawPosition(origin.X, origin.Y, origin.Z, healing,
                healing ? 0 : Random.Shared.NextSingle(),
                healing ? 0 : Random.Shared.NextSingle());
            var pos = new Vector(px, py, pz);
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
                if (HideFromViewer(viewer.Slot, n.Owner, n.Text.IsValid))
                    info.TransmitEntities.Remove(n.Text);
        }
    }

    internal void Tick(bool enabled)
    {
        if (_active.Count == 0) return;
        float now = Server.CurrentTime;
        PruneNumbers(_active,
            n => RiseHeight(enabled, now - n.Born, n.Text.IsValid),
            (n, rise) =>
            {
                var p = n.Position;
                n.Text.Teleport(new Vector(p.X, p.Y, p.Z + rise), new QAngle(0, 0, 90), new Vector(0, 0, 0));
            },
            n => Remove(n.Text));
    }

    // Rising numbers teleport and stay; the rest are removed back-to-front
    // so indices stay valid while the list shrinks.
    internal static void PruneNumbers<T>(List<T> active, Func<T, float?> riseHeight,
        Action<T, float> rise, Action<T> remove)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            if (riseHeight(active[i]) is { } height)
            {
                rise(active[i], height);
                continue;
            }
            remove(active[i]);
            active.RemoveAt(i);
        }
    }

    // Numbers rise 60 units over their one-second life; disabled, expired,
    // clock-skewed (negative age) or invalid numbers are removed instead.
    internal static float? RiseHeight(bool enabled, float age, bool textValid)
        => enabled && age >= 0 && age < 1 && textValid ? 60 * age : null;

    // A number is only transmitted to its owner; everyone else's copy is
    // removed from the transmit list.
    internal static bool HideFromViewer(int viewerSlot, int ownerSlot, bool textValid)
        => viewerSlot != ownerSlot && textValid;

    internal void Clear(int? slot = null)
    {
        if (!slot.HasValue) _critical.Clear();
        RemoveNumbers(_active,
            n => !slot.HasValue || n.Owner == slot.Value,
            n => Remove(n.Text));
    }

    // Removes every matching number back-to-front; other owners' numbers
    // stay untouched on per-slot cleanup.
    internal static void RemoveNumbers<T>(List<T> active, Func<T, bool> matches,
        Action<T> remove)
    {
        for (int i = active.Count - 1; i >= 0; i--)
        {
            if (!matches(active[i])) continue;
            remove(active[i]);
            active.RemoveAt(i);
        }
    }

    private static void Remove(CPointWorldText text)
    {
        try { if (text.IsValid) text.Remove(); }
        catch (Exception) { /* Map teardown may already have removed the entity. */ }
    }
}
