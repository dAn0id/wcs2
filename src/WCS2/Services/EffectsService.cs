using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Services;

/// <summary>
/// Spawns and manages temporary visual, audio, screen, and physics effects for WCS2 skills
/// (budget-capped beam lines/rings, particles, Fade/Shake user messages, sounds, and breakable props).
/// </summary>
public sealed class EffectsService : IEffectsService
{
    private readonly BasePlugin _plugin;
    private WcsConfig _config;
    private int _activeBeamCount;
    private const int MaxConcurrentBeams = 120;

    public EffectsService(BasePlugin plugin, WcsConfig config)
    {
        _plugin = plugin;
        _config = config;
        // Reset beam count on every map change since STOP_ON_MAPCHANGE timers do not invoke decrement callbacks
        _plugin.RegisterListener<Listeners.OnMapStart>(_ => _activeBeamCount = 0);
    }

    public void UpdateConfig(WcsConfig config) => _config = config;
    public void OnMapStart() => _activeBeamCount = 0;

    // --- Beam Rendering (Budget-Capped) ---

    private static CBeam? CreateBeamEntity(Vector start, float endX, float endY, float endZ, Color color, float width)
    {
        var beam = Utilities.CreateEntityByName<CBeam>("beam");
        if (beam == null || !beam.IsValid) return null;

        beam.Render = color;
        beam.Width = Math.Clamp(width, 0.5f, 15f);
        beam.Teleport(start, QAngle.Zero, Vector.Zero);
        beam.EndPos.X = endX;
        beam.EndPos.Y = endY;
        beam.EndPos.Z = endZ;
        beam.DispatchSpawn();
        return beam;
    }

    public void DrawBeamPoints(Vector start, Vector end, Color color, float width = 2f, float duration = 1f)
    {
        if (_activeBeamCount >= MaxConcurrentBeams) return;
        var beam = CreateBeamEntity(start, end.X, end.Y, end.Z, color, width);
        if (beam == null) return;

        _activeBeamCount++;
        float life = Math.Clamp(duration, 0.1f, 3.0f);
        _plugin.AddTimer(life, () =>
        {
            _activeBeamCount = Math.Max(0, _activeBeamCount - 1);
            try
            {
                if (beam.IsValid) beam.Remove();
            }
            catch { /* already removed */ }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    public void DrawBeamRing(
        Vector center,
        float radius,
        Color color,
        float width = 2f,
        float duration = 1f,
        int segments = 16,
        float zOffset = 10f)
    {
        // Clamp ring segment count to the remaining beam budget (minimum 6 segments to form a recognizable ring).
        int segs = Math.Clamp(segments, 6, 16);
        if (_activeBeamCount + segs > MaxConcurrentBeams)
            segs = Math.Max(0, MaxConcurrentBeams - _activeBeamCount);
        if (segs < 6) return;

        float z = center.Z + zOffset;
        float step = (2f * MathF.PI) / segs;

        var ringBeams = new List<CBeam>(segs);
        var startVec = new Vector(center.X + radius, center.Y, z);
        for (int i = 1; i <= segs; i++)
        {
            float angle = i * step;
            float nextX = center.X + MathF.Cos(angle) * radius;
            float nextY = center.Y + MathF.Sin(angle) * radius;
            var beam = CreateBeamEntity(startVec, nextX, nextY, z, color, width);
            if (beam != null)
                ringBeams.Add(beam);
            startVec.X = nextX;
            startVec.Y = nextY;
        }

        if (ringBeams.Count == 0) return;

        int spawnedCount = ringBeams.Count;
        _activeBeamCount += spawnedCount;
        float life = Math.Clamp(duration, 0.1f, 3.0f);
        _plugin.AddTimer(life, () =>
        {
            _activeBeamCount = Math.Max(0, _activeBeamCount - spawnedCount);
            for (int i = 0; i < ringBeams.Count; i++)
            {
                try
                {
                    var beam = ringBeams[i];
                    if (beam.IsValid) beam.Remove();
                }
                catch { /* already removed */ }
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    // --- Particle Systems ---

    public void SpawnParticle(string effectName, Vector origin, float duration = 2f)
        => SpawnParticle(origin, effectName, duration);

    public void SpawnParticle(Vector origin, string particlePath, float durationSeconds = 3f, CBaseEntity? parent = null)
    {
        if (string.IsNullOrWhiteSpace(particlePath)) return;
        var particle = Utilities.CreateEntityByName<CParticleSystem>("info_particle_system");
        if (particle == null || !particle.IsValid) return;

        particle.EffectName = particlePath;
        particle.StartActive = true;
        particle.Teleport(origin, QAngle.Zero, Vector.Zero);
        particle.DispatchSpawn();
        if (parent != null && parent.IsValid)
        {
            particle.AcceptInput("SetParent", parent, particle, "!activator");
        }
        particle.AcceptInput("Start");

        _plugin.AddTimer(Math.Clamp(durationSeconds, 0.2f, 10.0f), () =>
        {
            try
            {
                if (particle.IsValid)
                {
                    particle.AcceptInput("Stop");
                    particle.Remove();
                }
            }
            catch { /* already removed */ }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    // --- Screen Effects (Fade & Shake) ---

    public void SendFade(CCSPlayerController player, Color color, int durationMs, int holdTimeMs, int flags = 0x0001)
    {
        if (player == null || !player.IsValid || player.IsBot) return;
        try
        {
            var msg = UserMessage.FromPartialName("Fade");
            if (msg == null) return;
            msg.SetInt("duration", Math.Max(0, durationMs));
            msg.SetInt("hold_time", Math.Max(0, holdTimeMs));
            msg.SetInt("flags", flags);
            // Pack RGBA into a little-endian 32-bit int as expected by the Source 2 Fade user message.
            msg.SetInt("clr", (color.R) | (color.G << 8) | (color.B << 16) | (color.A << 24));
            msg.Send(player);
        }
        catch { /* ignore if message unavailable */ }
    }

    public void SendShake(CCSPlayerController player, float amplitude, float frequency, float duration)
    {
        if (player == null || !player.IsValid || player.IsBot) return;
        try
        {
            var msg = UserMessage.FromPartialName("Shake");
            if (msg == null) return;
            msg.SetInt("command", 0);
            msg.SetFloat("local_amplitude", Math.Clamp(amplitude, 1f, 30f));
            msg.SetFloat("frequency", Math.Clamp(frequency, 1f, 250f));
            msg.SetFloat("duration", Math.Clamp(duration, 0.1f, 5f));
            msg.Send(player);
        }
        catch { /* ignore if message unavailable */ }
    }

    // --- Audio Playback ---

    // Plays a sound event locally on a single client via console command.
    public void PlaySound(CCSPlayerController player, string soundEvent)
    {
        if (player == null || !player.IsValid || player.IsBot || string.IsNullOrWhiteSpace(soundEvent)) return;
        player.ExecuteClientCommand($"play {soundEvent}");
    }

    // Emits a spatialized world sound from the player's pawn (falling back to the controller).
    public void EmitSound(CCSPlayerController player, string soundEvent, float volume = 1.0f)
    {
        if (player == null || !player.IsValid || string.IsNullOrWhiteSpace(soundEvent)) return;
        try
        {
            float clampedVol = Math.Clamp(volume, 0.05f, 1.0f);
            CBaseEntity emitter = player.PlayerPawn?.Value is { IsValid: true } pawn ? pawn : player;
            emitter.EmitSound(soundEvent, volume: clampedVol);
        }
        catch { /* ignore invalid sound event or entity */ }
    }

    public void PlaySoundAll(string soundEvent)
    {
        if (string.IsNullOrWhiteSpace(soundEvent)) return;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p != null && p.IsValid && !p.IsBot && p.Connected == PlayerConnectedState.Connected)
                p.ExecuteClientCommand($"play {soundEvent}");
        }
    }

    // --- Physics Props & Player HUD Messages ---

    public CBreakableProp? SpawnPhysicsProp(
        Vector origin,
        QAngle angles,
        string modelPath,
        bool explosive = false,
        float explosionDamage = 90f,
        float explosionRadius = 220f,
        CCSPlayerController? owner = null,
        float lifetime = 30f)
    {
        var prop = Utilities.CreateEntityByName<CBreakableProp>("prop_physics_override");
        if (prop == null || !prop.IsValid) return null;

        string mdl = string.IsNullOrWhiteSpace(modelPath) ? _config.DefaultBarrelModel : modelPath;
        prop.SetModel(mdl);
        prop.Teleport(origin, angles, Vector.Zero);
        if (explosive)
        {
            prop.ExplodeDamage = explosionDamage;
            prop.ExplodeRadius = explosionRadius;
        }
        prop.DispatchSpawn();

        if (explosive)
        {
            // Set health AFTER DispatchSpawn so prop_data defaults do not overwrite it
            prop.Health = 40;
            prop.MaxHealth = 40;
            Utilities.SetStateChanged(prop, "CBaseEntity", "m_iHealth");
            Utilities.SetStateChanged(prop, "CBaseEntity", "m_iMaxHealth");
        }

        // Bind prop ownership to the spawning pawn so subsequent explosion damage/kills attribute correctly.
        if (owner != null && owner.IsValid && owner.PlayerPawn?.Value is { IsValid: true } ownerPawn)
        {
            prop.OwnerEntity.Raw = ownerPawn.EntityHandle.Raw;
            Utilities.SetStateChanged(prop, "CBaseEntity", "m_hOwnerEntity");
        }

        if (lifetime > 0f)
        {
            _plugin.AddTimer(lifetime, () =>
            {
                try
                {
                    if (prop.IsValid) prop.Remove();
                }
                catch { /* already removed */ }
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }

        return prop;
    }

    public void PrintChat(CCSPlayerController player, string message)
    {
        if (player == null || !player.IsValid || player.IsBot) return;
        player.PrintToChat($" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}{message}");
    }

    public void PrintCenter(CCSPlayerController player, string message)
    {
        if (player == null || !player.IsValid || player.IsBot) return;
        player.PrintToCenter(message);
    }
}
