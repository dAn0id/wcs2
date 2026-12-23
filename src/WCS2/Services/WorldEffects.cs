using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Skills;

namespace WCS2.Services;

public sealed partial class EffectsService
{
    private readonly HashSet<CBaseEntity> _visuals = new();
    internal const float HearingRange = 800f;
    internal static float Attenuation(float distance) =>
        float.IsFinite(distance) && distance >= 0 ? Math.Clamp(1f - distance / HearingRange, 0, 1) : 0;

    internal static float ListenerVolume(float mix, float listenerGain, bool self, bool concealed, float distance)
        => mix * listenerGain * (self ? 1f : concealed ? 0f : Attenuation(distance));

    private static float Distance(Vector a, Vector b)
    {
        float x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return MathF.Sqrt(x * x + y * y + z * z);
    }

    private static bool IsConcealed(CCSPlayerController player) =>
        player.PlayerPawn.Value is { IsValid: true } pawn && pawn.Render.A < 100;

    private void PlayWorld(CCSPlayerController actor, Vector origin, string sound, float gain, CBaseEntity? source)
    {
        if (!_config.SkillSounds || !actor.IsValid) return;
        bool hidden = IsConcealed(actor);
        CBaseEntity emitter = source is { IsValid: true } ? source :
            actor.PlayerPawn.Value is { IsValid: true } pawn ? pawn : actor;
        foreach (var listener in Utilities.GetPlayers())
        {
            if (!listener.IsValid || listener.IsBot || listener.Connected != PlayerConnectedState.Connected) continue;
            bool self = listener.Slot == actor.Slot;
            float distance = 0;
            if (!self)
            {
                if (hidden || listener.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } pos }) continue;
                distance = Distance(pos, origin);
                if (distance >= HearingRange) continue;
            }
            float volume = ListenerVolume(gain, ListenerGain(listener), self, hidden, distance);
            if (volume <= 0) continue;
            try
            {
                if (self) EmitRaw(listener, sound, volume);
                else emitter.EmitSound(sound, new RecipientFilter(listener), volume: volume);
            }
            catch (Exception ex) { _plugin.Logger.LogWarning(ex, "Unable to play {Sound} for listener", sound); }
        }
    }

    internal static int VisualRange(int quality) => quality switch { 0 => 0, 1 => 450, 2 => 1000, _ => int.MaxValue };

    internal void FilterVisuals(CCheckTransmitInfoList viewers)
    {
        if (_visuals.Count == 0) return;
        foreach (var (info, viewer) in viewers)
        {
            if (viewer is not { IsValid: true, IsBot: false }) continue;
            int range = VisualRange(ResolveSession?.Invoke(viewer)?.EffectQuality ?? 3);
            if (range == int.MaxValue) continue;
            var eye = viewer.PlayerPawn.Value?.AbsOrigin;
            foreach (var effect in _visuals)
            {
                if (!effect.IsValid) continue;
                if (range == 0 || (eye != null && effect.AbsOrigin is { } pos && Distance(pos, eye) > range))
                    info.TransmitEntities.Remove(effect);
            }
        }
    }

    // All motifs share the existing beam and entity budgets. Coordinates are relative to the impact.
    private void DrawSignature(SkillFx fx, Vector origin, SkillFxTiming timing)
    {
        Vector P(float x, float y, float z) => new(origin.X + x, origin.Y + y, origin.Z + z);
        Vector R(float angle, float radius, float height) => P(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius, height);
        float life = timing.Limit(fx is SkillFx.Ward or SkillFx.Archon or SkillFx.Voodoo ? 1.02f : 0.42f);
        // One cleanup timer for the entire motif. Defer allocation until the first segment.
        List<CBeam>? lines = null;
        void Line(Vector a, Vector b, Color c, float width = 2)
        {
            if (_activeBeamCount + (lines?.Count ?? 0) >= MaxConcurrentBeams) return;
            if (CreateBeamEntity(a, b.X, b.Y, b.Z, c, width) is { } beam)
                (lines ??= new List<CBeam>(16)).Add(beam);
        }
        void Flush()
        {
            if (lines == null) return;
            ScheduleBeamCleanup(lines, life);
            lines = null;
        }
        void Ring(float r, float z, Color c, int sides = 10)
        {
            Flush();
            DrawBeamRing(origin, r, c, 2, life, sides, z);
        }
        void Rays(int n, float inner, float outer, float z, float rise, Color c)
        {
            for (int i = 0; i < n; ++i)
            {
                float a = i * MathF.Tau / n;
                var tip = R(a, outer, z + rise);
                Line(R(a - .12f, inner, z), tip, c, 3);
                Line(R(a + .08f, inner + 6, z), tip, Color.White, 1);
            }
        }
        try { Render(); }
        finally { Flush(); }

        void Render()
        {
            void Sprite(SkillFx layer, float z, float seconds) =>
                TrySpawnBurst(P(0, 0, z), SkillEffects.Particle(layer), out _, timing.Limit(seconds));
            switch (fx)
            {
                case SkillFx.Slam:
                    Sprite(SkillFx.Fissure, 4, .58f);
                    for (int j = 0; j < 6; j++)
                    {
                        float a = j * MathF.Tau / 6;
                        var bend = R(a + .24f, 47, 2);
                        Line(R(a, 16, 2), bend, Color.Goldenrod, 3);
                        Line(bend, R(a, 92, 3), Color.DarkOrange, 2);
                        Line(bend, R(a + .45f, 75, 2), Color.Peru, 1);
                    }
                    break;
                case SkillFx.Bounce:
                    DrawShockwave(origin, 18, 83, Color.SandyBrown, 3, .075f, .16f, 2, 34);
                    break;
                case SkillFx.Snack:
                    Sprite(SkillFx.Crumbs, 43, .64f);
                    break;
                case SkillFx.Locust:
                    Sprite(SkillFx.Beetles, 32, .59f);
                    break;
                case SkillFx.Plague:
                    Sprite(SkillFx.Venomcloud, 16, 1);
                    break;
                case SkillFx.Fire:
                    Sprite(SkillFx.Cinders, 22, .64f);
                    break;
                case SkillFx.Poison:
                    Sprite(SkillFx.Bubbles, 22, .64f);
                    break;
                case SkillFx.Decoy:
                    Sprite(SkillFx.Mirage, 36, .34f);
                    Sprite(SkillFx.Fracture, 36, .66f);
                    break;
                case SkillFx.Phoenix:
                    Sprite(SkillFx.Cinders, 72, .64f);
                    Rays(6, 12, 30, 8, 63, Color.DarkOrange);
                    break;
                case SkillFx.Sunbeam:
                    DrawPillar(origin, 28, 184, Color.Gold, timing.Limit(.88f), 3, 3);
                    break;
                case SkillFx.Clockwork:
                    float duration = timing.Duration > 0 ? Math.Min(timing.Remaining, 3) : 1.4f;
                    int frames = Math.Clamp((int)(duration / .12f), 1, 25);
                    life = duration;
                    Ring(60, 4, Color.Cyan, 12);
                    for (int arc = 0; arc < 4; arc++)
                    {
                        float a = arc * MathF.PI / 2;
                        for (int n = 0; n < 4; n++)
                        {
                            Vector Dome(int k) => R(a, 60 * MathF.Cos(k * .3927f), 4 + 75 * MathF.Sin(k * .3927f));
                            Line(Dome(n), Dome(n + 1), Color.CadetBlue, 1);
                        }
                    }
                    Flush();
                    Animate(frames, duration / frames, frame =>
                    {
                        life = duration / frames;
                        float a = -MathF.Tau * frame / frames;
                        try
                        {
                            Line(P(0,0,6), R(a, 54, 6), Color.Cyan, 2);
                            Line(P(0,0,6), R(a / 12 + 1, 33, 6), Color.White, 3);
                        }
                        finally { Flush(); }
                    });
                    break;
                case SkillFx.Dodge:
                    Sprite(SkillFx.Echo, 34, .4f);
                    // A fading outline remains at the point where the attack missed.
                    var shade = Color.MediumSlateBlue;
                    Line(P(0, 0, 50), P(0, 0, 23), shade, 8);
                    Line(P(0, 0, 56), P(0, 0, 64), shade, 9);
                    foreach (int side in new[] { -1, 1 })
                    {
                        Line(P(0, 0, 48), P(13 * side, 5, 28), shade, 4);
                        Line(P(0, 0, 24), P(9 * side, -4, 4), shade, 5);
                    }
                    break;
                case SkillFx.Banish:
                    TrySpawnBurst(P(0, 0, 36), "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", out _, .6f);
                    Line(P(-8, 0, 4), P(0, 0, 46), Color.DarkViolet, 5);
                    Line(P(0, 0, 46), P(-4, 0, 89), Color.MediumPurple, 3);
                    break;
                case SkillFx.Dash:
                    Ring(16, 8, Color.Gold, 8);
                    Ring(28, 29, Color.Orange, 8);
                    break;
                case SkillFx.Frenzy:
                    Rays(4, 17, 26 + MathF.Min(22, timing.Elapsed * 5), 10, 30, Color.OrangeRed);
                    break;
                case SkillFx.Impale:
                case SkillFx.Thorns:
                    if (fx == SkillFx.Impale) Sprite(SkillFx.Chitin, 6, .82f);
                    Rays(6, 32, fx == SkillFx.Impale ? 12 : 46, 1, fx == SkillFx.Impale ? 69 : 31,
                        fx == SkillFx.Impale ? Color.Sienna : Color.YellowGreen);
                    break;
                case SkillFx.Quake:
                    TrySpawnBurst(P(0, 0, 4), "particles/wcs2/rubble.vpcf", out _, .94f);
                    for (int i = 0; i < 5; i++)
                    {
                        float a = i * 1.26f;
                        var kink = R(a + .32f, 35, 3);
                        Line(R(a, 9, 3), kink, Color.Sienna, 4);
                        Line(kink, R(a, 82, 2), Color.Peru);
                    }
                    break;
                case SkillFx.Lift:
                case SkillFx.Inferno:
                case SkillFx.Ward:
                    bool ward = fx == SkillFx.Ward;
                    var tint = ward ? Color.SpringGreen : fx == SkillFx.Lift ? Color.LightSkyBlue : Color.OrangeRed;
                    Vector Coil(int j) => R(j * .85f, ward ? 12 : 39 - j * 2, 4 + j * (ward ? 9 : 6));
                    for (int i = 1; i <= 11; i++) Line(Coil(i - 1), Coil(i), tint, ward ? 5 : 2);
                    if (ward)
                    {
                        Sprite(SkillFx.Serpent, 105, 1.05f);
                        Line(Coil(11), P(-7, -9, 108), tint, 9);
                        foreach (int side in new[] { -1, 1 })
                            Line(P(-8 + side * 4, -13, 110), P(-8 + side * 4, -14, 112), Color.Gold, 3);
                    }
                    break;
                case SkillFx.Shield:
                case SkillFx.Guard:
                case SkillFx.IceArmor:
                    var color = fx == SkillFx.Guard ? Color.Gold : Color.DeepSkyBlue;
                    Ring(24, 16, color, 6);
                    Ring(24, 59, color, 6);
                    for (int j = 0; j < 6; j++) Line(R(j * 1.0472f, 24, 16), R(j * 1.0472f, 24, 59), color);
                    if (fx == SkillFx.Guard)
                    {
                        Ring(15, 72, color, 6);
                        for (int j = 0; j < 6; j++) Line(R(j * 1.0472f, 24, 59), R(j * 1.0472f, 15, 72), color);
                    }
                    if (fx == SkillFx.IceArmor)
                        TrySpawnBurst(P(0, 0, 38), "particles/wcs2/shards.vpcf", out _, .48f);
                    break;
                case SkillFx.Knives:
                    Animate(4, .055f, j =>
                    {
                        life = .11f;
                        try
                        {
                            for (int i = 0; i < 8; ++i)
                            {
                                float a = i * MathF.Tau / 8;
                                float r = 12 + j * 24;
                                var tip = R(a, r + 18, 38);
                                Line(R(a - .055f, r, 35), tip, Color.LightSteelBlue, 2.7f);
                                Line(R(a + .04f, r, 35), tip, Color.White, 1.1f);
                            }
                        }
                        finally { Flush(); }
                    });
                    break;
                case SkillFx.Flash:
                case SkillFx.Grenade:
                    Rays(8, 18, 73, 36, 4,
                        fx == SkillFx.Flash ? Color.White : Color.OrangeRed);
                    break;
                case SkillFx.Wings:
                    foreach (int sign in new[] { -1, 1 })
                    {
                        var elbow = P(sign * 35, 0, 87);
                        Line(P(0, 0, 45), elbow, Color.Crimson, 4);
                        for (int i = 0; i < 5; i++) Line(elbow, P(sign * (72 - i * 10), 0, 68 - i * 11), Color.Firebrick, 3);
                    }
                    break;
                case SkillFx.Palm:
                    DrawShockwave(origin, 14, 108, Color.Orange, 2, .08f, .22f, 2, 4);
                    Ring(22, 6, Color.Gold);
                    for (int i = -2; i <= 2; i++) Line(P(i * 5, 0, 23), P(i * 7, 0, 54 - Math.Abs(i) * 6), Color.Orange, 4);
                    break;
                case SkillFx.Bash:
                case SkillFx.Prestige:
                    for (int j = 0; j < 3; j++)
                    {
                        var center = R(j * 2.094f + timing.Elapsed * 2, fx == SkillFx.Bash ? 16 : 43, 82 + 5 * j);
                        float size = fx == SkillFx.Bash ? 5 : 13;
                        Vector Star(int i) => new(center.X + size * MathF.Sin(i * 2.51327f), center.Y, center.Z + size * MathF.Cos(i * 2.51327f));
                        for (int i = 0; i < 5; ++i) Line(Star(i), Star(i + 1), Color.Gold, 1.5f);
                    }
                    Flush();
                    if (fx == SkillFx.Prestige)
                    {
                        Sprite(SkillFx.Ascension, 10, 1.2f);
                        DrawPillar(origin, 31, 198, Color.Gold, 1.2f, 4, 3);
                    }
                    if (fx == SkillFx.Prestige) DrawShockwave(origin, 16, 145, Color.Gold, 3, .09f, .32f, 3f, 6);
                    break;
                case SkillFx.Dressing:
                    Line(P(-10, 0, 64), P(10, 0, 64), Color.SpringGreen, 4);
                    Line(P(0, 0, 54), P(0, 0, 74), Color.SpringGreen, 4);
                    break;
                case SkillFx.Solar:
                    Animate(1, .29f, step =>
                    {
                        TrySpawnBurst(P(0, 0, 30), SkillEffects.Particle(SkillFx.Fire), out _, 1.3f);
                        DrawShockwave(origin, 15, 145, Color.Orange, 3, .08f, .32f, 3, 10);
                    });
                    break;
                case SkillFx.Archon:
                case SkillFx.Immune:
                case SkillFx.Voodoo:
                    if (fx == SkillFx.Immune) Sprite(SkillFx.Barrier, 38, .44f);
                    if (fx == SkillFx.Archon)
                    {
                        Sprite(SkillFx.Crystals, 40, .9f);
                        DrawJaggedLightning(R(timing.Elapsed, 36, 22), R(timing.Elapsed + 1.6f, 36, 79), Color.Violet, 1, .2f, 4, 8);
                    }
                    if (fx == SkillFx.Voodoo)
                    {
                        Animate(3, .16f, step =>
                        {
                            if (timing.Duration > 0 && step * .16f >= timing.Remaining) return;
                            for (int j = 0; j < 3; j++)
                                TrySpawnBurst(R(j * 2.094f + (timing.Elapsed + step * .16f) * 2, 39, 55),
                                    SkillEffects.Particle(SkillFx.Totem), out _, .30f);
                        });
                    }
                    for (int j = 0; j < 3; ++j)
                    {
                        float a = j * 2.094f + timing.Elapsed * 2;
                        var top = R(a, 36, 68);
                        var bottom = R(a, 36, 36);
                        foreach (int sign in new[] { -1, 1 })
                        {
                            var mid = R(a + sign * .26f, 36, 54);
                            var hue = fx == SkillFx.Voodoo ? Color.Aquamarine : Color.MediumPurple;
                            Line(top, mid, hue);
                            Line(mid, bottom, hue);
                            if (fx == SkillFx.Voodoo) Line(R(a + sign * .07f, 36, 54), R(a + sign * .16f, 36, 57), Color.Gold);
                        }
                    }
                    break;
                case SkillFx.Level:
                case SkillFx.Arrival:
                    if (fx == SkillFx.Level)
                        Animate(5, .085f, step => DrawBeamRing(origin, 32, Color.Gold, 2, .14f, 9, 6 + step * 16));
                    Line(P(0, 0, 2), P(0, 0, 136), fx == SkillFx.Level ? Color.Gold : Color.CornflowerBlue, 6);
                    Ring(33, 6, Color.PaleGoldenrod);
                    break;
            }
        }
    }
}
