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
    internal static readonly string[] Resources = ["particles/wcs2/shards.vpcf", "particles/wcs2/feathers.vpcf",
        .. Enum.GetValues<SkillFx>().Select(Particle)];

    internal static string? Sound(SkillFx fx) => fx switch
    {
        SkillFx.Fire => "Inferno.Fire.Ignite",
        SkillFx.Frost => "Glass.Break",
        SkillFx.Strike => "Weapon_Taser.Hit",
        SkillFx.Roots => "Wood_Plank.Break",
        SkillFx.Shadow or SkillFx.Hex => "Weapon_Knife.Swish.Gear.Quiet",
        SkillFx.Swap => HumanRift.Sound,
        SkillFx.Heal => "Healthshot.Success",
        SkillFx.Revive => "UI.XP.LevelUp",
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
    internal bool SkillFxPrecached { get; set; }

    private void Cue(CCSPlayerController player, SkillFx fx)
    {
        if (!player.IsValid || player.IsBot || SkillEffects.Sound(fx) is not { } sound) return;
        var key = (player.Slot, fx);
        float now = Server.CurrentTime;
        if (_lastCue.TryGetValue(key, out float last) && now >= last && now - last < (fx == SkillFx.Heal ? 6f : 0.6f)) return;
        _lastCue[key] = now;
        if (fx != SkillFx.Rewind)
        {
            EmitLocal(player, sound, fx == SkillFx.Heal ? 0.28f : 0.58f);
            return;
        }

        // A short swell ending on a click, using stock events only.
        int slot = player.Slot;
        ulong steamId = player.SteamID;
        EmitLocal(player, "Gloves.Swish", 0.18f);
        void Echo(float delay, string cue, float gain) => _plugin.AddTimer(delay, () =>
        {
            var current = Utilities.GetPlayerFromSlot(slot);
            if (current is { IsValid: true, IsBot: false } && current.SteamID == steamId)
                EmitLocal(current, cue, gain);
        }, TimerFlags.STOP_ON_MAPCHANGE);
        Echo(0.10f, sound, 0.4f);
        Echo(0.24f, "Weapon_Taser.ChargeReady_Zap", 0.55f);
    }

    public void PlaySkillFx(SkillFx effect, Vector origin, CCSPlayerController? listener = null,
        Vector? destination = null, IReadOnlyList<Vector>? history = null)
    {
        try
        {
            if (listener != null) Cue(listener, effect);
            if (!SkillFxPrecached || IsParticleBudgetExhausted(_activeParticleCount)) return;
            var path = SkillEffects.Particle(effect);
            Vector At(float x, float y, float z) => new(origin.X + x, origin.Y + y, origin.Z + z);
            float height = effect switch
            {
                SkillFx.Shadow or SkillFx.Hex or SkillFx.Critical => 34,
                SkillFx.Swap or SkillFx.Heal => 18,
                SkillFx.Strike or SkillFx.Blood or SkillFx.Soul => 0,
                SkillFx.Rewind => 36,
                _ => 5
            };
            // Short trails release their slots quickly under sustained weapon fire.
            float lifetime = effect is SkillFx.Blood or SkillFx.Soul or SkillFx.Strike or SkillFx.Critical or SkillFx.Rewind ? 0.6f : 1.5f;
            if (!TrySpawnBurst(At(0, 0, height), path, out _, lifetime)) return;
            if (effect == SkillFx.Roots)
            {
                Vector Root(int i, int j)
                {
                    float angle = i * MathF.Tau / 4 + j * 0.42f;
                    return At((36 - 3 * j) * MathF.Cos(angle), (36 - 3 * j) * MathF.Sin(angle), 2 + j * 16);
                }
                Animate(4, 0.09f, j =>
                {
                    for (int i = 0; i < 4; i++)
                        DrawBeamPoints(Root(i, j - 1), Root(i, j), Color.FromArgb(215, 94, 122 + j * 24, 49), 6 - j, 0.95f);
                });
            }
            else if (effect == SkillFx.Vortex)
            {
                Vector Point(float t, int arm)
                {
                    var p = SkillEffects.Spiral(t, arm);
                    return At(p.X, p.Y, p.Z);
                }
                Animate(12, 0.05f, j =>
                {
                    for (int arm = 0; arm < 3; arm++)
                        DrawBeamPoints(Point((j - 1) / 12f, arm), Point(j / 12f, arm), Color.FromArgb(180, 95, 235, 230), 2.4f, 0.24f);
                });
            }
            else if (effect == SkillFx.Rewind && history is { Count: > 0 })
            {
                Animate(Math.Min(8, history.Count), 0.065f, j =>
                {
                    var p = history[j - 1];
                    TrySpawnBurst(new Vector(p.X, p.Y, p.Z + height), path, out _, lifetime);
                });
            }
            else if (effect is SkillFx.Blood or SkillFx.Soul && destination != null)
            {
                float dx = destination.X - origin.X, dy = destination.Y - origin.Y, dz = destination.Z - origin.Z;
                int steps = effect == SkillFx.Blood ? 4 : 6;
                Animate(steps, 0.055f, j =>
                {
                    float t = (float)j / steps;
                    TrySpawnBurst(At(dx * t, dy * t, dz * t + 60 * t * (1 - t)), path, out _, lifetime);
                });
            }
        }
        catch (Exception ex) { _plugin.Logger.LogWarning(ex, "Unable to display {Effect}", effect); }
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
