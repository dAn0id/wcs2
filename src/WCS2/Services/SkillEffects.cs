using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Skills;

namespace WCS2.Services;

internal static class SkillEffects
{
    internal static bool TrySelect(string key, out SkillFx fx) =>
        Enum.TryParse(key, true, out fx) && key.Equals(Enum.GetName(fx), StringComparison.OrdinalIgnoreCase);

    internal static string Particle(SkillFx fx) => $"particles/wcs2/{fx.ToString().ToLowerInvariant()}.vpcf";
    internal static readonly string[] Resources = ["particles/wcs2/rubble.vpcf", "particles/wcs2/shards.vpcf", "particles/wcs2/feathers.vpcf",
        .. Enum.GetValues<SkillFx>().Select(Particle)];

    internal static float Volume(SkillFx fx) => fx switch
    {
        SkillFx.Slam => 0.76f,
        SkillFx.Strike or SkillFx.Frost => 0.58f * 0.60f,
        SkillFx.Heal or SkillFx.Dressing => 0.28f * 0.60f,
        _ => 0.58f
    };

    // Finish an integer number of turns across the cast. Adjacent gameplay
    // pulses share a phase, even when the last pulse covers a partial interval.
    internal static float VortexTurns(float duration) => Math.Clamp(MathF.Round(duration / 0.6f), 1f, 10000f);

    internal static bool RefreshVortex(SkillFxTiming timing) =>
        timing.Remaining > 0.01f && (timing.Elapsed == 0 ||
            MathF.Floor(timing.Elapsed * 2) > MathF.Floor((timing.Elapsed - timing.Interval) * 2));

    internal static float VortexPhase(SkillFxTiming timing, float localTime) =>
        VortexTurns(timing.Duration) * Math.Clamp((timing.Elapsed + localTime) / timing.Duration, 0f, 1f);


    internal static string? Sound(SkillFx fx) => fx switch
    {
        SkillFx.Inferno or SkillFx.Solar or SkillFx.Grenade => "Inferno.Fire.Ignite",
        SkillFx.Quake or SkillFx.Impale or SkillFx.Thorns => "Wood_Plank.Break",
        SkillFx.Bolt or SkillFx.Archon or SkillFx.Reflect => "Weapon_Taser.ChargeReady_Zap",
        SkillFx.Fracture or SkillFx.IceArmor or SkillFx.Immune or SkillFx.Decoy => "Glass.Break",
        SkillFx.Slam or SkillFx.Palm or SkillFx.Plague or SkillFx.Bash or SkillFx.Frenzy => "weapon.bass.impact",
        SkillFx.Spirit or SkillFx.Banish or SkillFx.Wings or SkillFx.Locust => "Player.BecomeGhost",
        SkillFx.Dressing => "Healthshot.Success",
        SkillFx.Lift or SkillFx.Ward or SkillFx.Voodoo or SkillFx.Knives or SkillFx.Flash => "Gloves.Swish",
        SkillFx.Fire => "Inferno.Fire.Ignite",
        SkillFx.Frost => "Glass.Break",
        SkillFx.Strike => "Weapon_Taser.Hit",
        SkillFx.Roots => "Wood_Plank.Break",
        SkillFx.Shadow or SkillFx.Hex => "Weapon_Knife.Swish.Gear.Quiet",
        SkillFx.Swap => HumanRift.Sound,
        SkillFx.Heal => "Healthshot.Success",
        SkillFx.Revive or SkillFx.Phoenix or SkillFx.Sunbeam => "UI.XP.LevelUp",
        SkillFx.Fury => "weapon.bass.impact",
        SkillFx.Rewind => "Player.GhostKnifeSwish",
        SkillFx.Soul => "Player.BecomeGhost",
        SkillFx.Vortex => "Gloves.Swish",
        _ => null
    };

    internal static SkillFx? FreezeStyle(string? skill) => skill switch
    {
        "entangling_roots" => SkillFx.Roots,
        "frost_nova" => SkillFx.Frost,
        "time_distortion" => SkillFx.Rewind,
        _ => null
    };

    internal static (float X, float Y, float Z) Spiral(float t, int arm)
    {
        float angle = t * MathF.Tau + arm * MathF.Tau / 3;
        float radius = 92 - 86 * t;
        return (radius * MathF.Cos(angle), radius * MathF.Sin(angle), 6 + 82 * t);
    }
}

public sealed partial class EffectsService
{
    private readonly Dictionary<(int, SkillFx), float> _lastCue = new();
    private readonly Dictionary<(int, SkillFx), float> _lastImpact = new();
    internal bool SkillFxPrecached { get; set; }

    private void Cue(CCSPlayerController player, SkillFx fx, Vector origin, CBaseEntity? emitter = null)
    {
        if (!player.IsValid || SkillEffects.Sound(fx) is not { } sound) return;
        var key = (player.Slot, fx);
        float now = Server.CurrentTime;
        if (_lastCue.TryGetValue(key, out float last) && now >= last && now - last < (fx is SkillFx.Heal or SkillFx.Dressing ? 6f : 0.6f)) return;
        _lastCue[key] = now;
        if (fx is not (SkillFx.Rewind or SkillFx.Slam))
        {
            PlayWorld(player, origin, sound, SkillEffects.Volume(fx), emitter);
            return;
        }

        // Keep the delayed layers at the original impact and respect each listener’s mix.
        int slot = player.Slot;
        ulong steamId = player.SteamID;
        if (fx == SkillFx.Slam)
        {
            PlayWorld(player, origin, sound, SkillEffects.Volume(fx), emitter);
            Echo(.07f, "Breakable.Concrete", .46f);
            Echo(.18f, sound, .34f);
            Echo(.39f, sound, .15f);
            return;
        }

        PlayWorld(player, origin, "Gloves.Swish", 0.18f, emitter);
        void Echo(float delay, string cue, float gain) => _plugin.AddTimer(delay, () =>
        {
            var current = Utilities.GetPlayerFromSlot(slot);
            if (current is { IsValid: true } && current.SteamID == steamId && current.Handle == player.Handle)
                PlayWorld(current, origin, cue, gain, emitter);
        }, TimerFlags.STOP_ON_MAPCHANGE);
        Echo(0.10f, sound, 0.4f);
        Echo(0.24f, "Weapon_Taser.ChargeReady_Zap", 0.55f);
    }

    public void PlaySkillFx(SkillFx effect, Vector origin, CCSPlayerController? listener = null,
        Vector? destination = null, IReadOnlyList<Vector>? history = null, SkillFxTiming timing = default)
    {
        try
        {
            if (!float.IsFinite(timing.Duration) || !float.IsFinite(timing.Elapsed) ||
                (timing.Duration > 0 && timing.Remaining <= 0.001f)) return;
            if (listener != null && (!listener.IsValid || (IsConcealed(listener) && effect != SkillFx.Spirit)))
            {
                if (listener.IsValid && !listener.IsBot && SkillEffects.Sound(effect) is { } own)
                    EmitLocal(listener, own, SkillEffects.Volume(effect));
                return;
            }
            // Limit cosmetic bursts on automatic weapons without changing hit resolution.
            if (listener != null && effect is (SkillFx.Devotion or SkillFx.Bubbles or SkillFx.Shield or SkillFx.IceArmor or SkillFx.Thorns or SkillFx.Reflect or SkillFx.Dodge))
            {
                var key = (listener.Slot, effect);
                float now = Server.CurrentTime;
                if (_lastImpact.TryGetValue(key, out float last) && now >= last && now - last < .28f) return;
                _lastImpact[key] = now;
            }
            if (listener != null && (!SkillFxPrecached || IsParticleBudgetExhausted(_activeParticleCount)))
                Cue(listener, effect, origin);
            if (!SkillFxPrecached || IsParticleBudgetExhausted(_activeParticleCount)) return;
            var path = effect == SkillFx.Hex && timing.Elapsed > 0
                ? "particles/wcs2/feathers.vpcf" : SkillEffects.Particle(effect);
            Vector At(float x, float y, float z) => new(origin.X + x, origin.Y + y, origin.Z + z);
            float height = effect switch
            {
                SkillFx.Bash => 80,
                SkillFx.Phoenix => 65,
                SkillFx.Sunbeam => 149,
                SkillFx.Bounce or SkillFx.Devotion or SkillFx.Barrier => 34,
                SkillFx.Fracture => listener == null ? 10 : 34,
                SkillFx.Frozen => 11,
                SkillFx.Snack => 76,
                SkillFx.Bubbles or SkillFx.Cinders => 16,
                SkillFx.Mirage or SkillFx.Echo => 33,
                SkillFx.Serpent => 78,
                SkillFx.Slam or SkillFx.Cloud or SkillFx.Permafrost or SkillFx.Slow => 6,
                SkillFx.Archon or SkillFx.Shield or SkillFx.IceArmor or SkillFx.Mana or SkillFx.Dodge or
                SkillFx.Wings or SkillFx.Flash or SkillFx.Solar or SkillFx.Immune or SkillFx.Poison or
                SkillFx.Locust or SkillFx.Dressing or SkillFx.Banish or SkillFx.Reflect or SkillFx.Bolt => 36,
                SkillFx.Shadow or SkillFx.Hex or SkillFx.Critical => 34,
                SkillFx.Swap or SkillFx.Heal => 18,
                SkillFx.Strike or SkillFx.Blood or SkillFx.Soul => 0,
                SkillFx.Rewind => 36,
                _ => 5
            };
            // Short trails release their slots quickly under sustained weapon fire.
            float lifetime = effect switch
            {
                SkillFx.Blood or SkillFx.Soul or SkillFx.Strike or SkillFx.Critical or SkillFx.Rewind or
                SkillFx.Haste or SkillFx.Dodge or SkillFx.Reflect or SkillFx.Shield or SkillFx.IceArmor or
                SkillFx.Bolt or SkillFx.Mana or SkillFx.Locust or SkillFx.Dash or SkillFx.Poison => .6f,
                _ => 1.5f
            };
            lifetime = timing.Limit(lifetime);
            if (effect == SkillFx.Vortex)
            {
                if (timing.Duration <= 0) timing = new SkillFxTiming(0.6f);
                // The authored emitter runs for 0.48s. Refresh at the first
                // gameplay pulse crossing each half-second, without replaying audio.
                if (SkillEffects.RefreshVortex(timing) &&
                    !TrySpawnBurst(At(0, 0, height), path, out _, timing.Limit(1.35f),
                        source => { if (listener != null) Cue(listener, effect, origin, source); }) && listener != null)
                    Cue(listener, effect, origin);
                DrawVortexSlice(origin, timing);
                return;
            }
            bool spawned = TrySpawnBurst(At(0, 0, height), path, out _, lifetime,
                source => { if (listener != null) Cue(listener, effect, origin, source); });
            if (!spawned)
            {
                if (listener != null) Cue(listener, effect, origin);
                return;
            }
            DrawSignature(effect, origin, timing);
            if (effect == SkillFx.Roots)
            {
                Vector Root(int i, int j)
                {
                    float angle = i * MathF.Tau / 4 + j * 0.42f;
                    return At((36 - 3 * j) * MathF.Cos(angle), (36 - 3 * j) * MathF.Sin(angle), 2 + j * 16);
                }
                float rootLife = timing.Duration > 0 ? timing.Remaining : 1.31f;
                float growthStep = MathF.Min(0.09f, rootLife / 8f);
                float start = Server.CurrentTime;
                Animate(4, growthStep, j =>
                {
                    float remaining = rootLife - (Server.CurrentTime - start);
                    if (remaining < 0.1f) return;
                    for (int i = 0; i < 4; i++)
                        DrawBeamPoints(Root(i, j - 1), Root(i, j), Color.FromArgb(215, 94, 122 + j * 24, 49), 6 - j, remaining);
                });
            }
            else if (effect == SkillFx.Rewind && history is { Count: > 0 })
            {
                Animate(Math.Min(8, history.Count), 0.065f, j =>
                {
                    var p = history[j - 1];
                    TrySpawnBurst(new Vector(p.X, p.Y, p.Z + 33), SkillEffects.Particle(SkillFx.Echo), out _, .42f);
                });
            }
            else if (effect is SkillFx.Blood or SkillFx.Soul or SkillFx.Locust or SkillFx.Mana or SkillFx.Bolt or SkillFx.Reflect && destination != null)
            {
                float dx = destination.X - origin.X, dy = destination.Y - origin.Y, dz = destination.Z - origin.Z;
                int steps = effect == SkillFx.Blood ? 4 : effect == SkillFx.Locust ? 10 : 6;
                Animate(steps, 0.055f, j =>
                {
                    if (effect == SkillFx.Locust && j <= 4)
                    {
                        float angle = MathF.Tau * j / 4;
                        TrySpawnBurst(At(25*MathF.Cos(angle), 25*MathF.Sin(angle), 28+5*j), path, out _, .42f);
                        return;
                    }
                    float t = effect == SkillFx.Locust ? (j-4) / 6f : (float)j / steps;
                    var trail = effect switch
                    {
                        SkillFx.Mana => SkillEffects.Particle(SkillFx.Siphon),
                        SkillFx.Locust => SkillEffects.Particle(SkillFx.Beetles),
                        _ => path
                    };
                    TrySpawnBurst(At(dx * t, dy * t, height + dz * t + 60 * t * (1 - t)), trail, out _, lifetime);
                });
            }
        }
        catch (Exception ex) { _plugin.Logger.LogWarning(ex, "Unable to display {Effect}", effect); }
    }

    internal void PreviewVortex(Vector center, CCSPlayerController player, float duration)
    {
        const float interval = 0.25f;
        PlaySkillFx(SkillFx.Vortex, center, player, timing: new(duration, 0, interval));
        int extra = (int)MathF.Ceiling(duration / interval) - 1;
        if (extra > 0)
            Animate(extra, interval, i => PlaySkillFx(SkillFx.Vortex, center, timing: new(duration, i * interval, interval)));
    }

    private void DrawVortexSlice(Vector center, SkillFxTiming timing)
    {
        float slice = timing.Slice;
        if (slice <= 0.001f) return;
        int frames = Math.Clamp((int)MathF.Round(slice / 0.05f), 1, 40);
        float step = slice / frames;
        float start = Server.CurrentTime;
        Vector Point(float t, int arm)
        {
            var point = SkillEffects.Spiral(t, arm);
            return new Vector(center.X + point.X, center.Y + point.Y, center.Z + point.Z);
        }
        void Frame(int j)
        {
            float age = Server.CurrentTime - start;
            if (age >= slice || timing.Remaining - age < 0.05f) return;
            float a = SkillEffects.VortexPhase(timing, j * step);
            float b = SkillEffects.VortexPhase(timing, (j + 1) * step);
            // Split a segment crossing a turn boundary instead of drawing a spoke.
            for (int turn = (int)a; turn < b; turn++)
            {
                float t0 = MathF.Max(0, a - turn), t1 = MathF.Min(1, b - turn);
                for (int arm = 0; arm < 3; arm++)
                    DrawBeamPoints(Point(t0, arm), Point(t1, arm), Color.FromArgb(180, 95, 235, 230),
                        2.4f, MathF.Min(0.24f, timing.Remaining - age));
            }
        }
        Frame(0);
        if (frames > 1) Animate(frames - 1, step, Frame);
    }

    private void Animate(int steps, float interval, Action<int> frame)
    {
        int step = 0;
        CounterStrikeSharp.API.Modules.Timers.Timer? timer = null;
        timer = _plugin.AddTimer(interval, () =>
        {
            try { frame(++step); }
            catch (Exception ex)
            {
                _plugin.Logger.LogWarning(ex, "Stopping skill effect");
                step = steps;
            }
            if (step >= steps) timer?.Kill();
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }
}
