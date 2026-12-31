using System.Drawing;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Config;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Services;

/// <summary>
/// Spawns and manages temporary visual, audio, screen, and physics effects for WCS2 skills
/// (budget-capped beam lines/rings, particles, Fade/Shake user messages, sounds, and breakable props).
/// </summary>
public sealed partial class EffectsService : IEffectsService
{
    private readonly BasePlugin? _plugin;
    private readonly Func<float, Action, TimerFlags?, Timer?>? _timerFactory;
    private readonly ILogger? _logger;
    private WcsConfig _config;
    private int _activeBeamCount;
    private int _activeParticleCount;
    private const int MaxConcurrentBeams = 200;
    internal const int MaxConcurrentParticles = 64;
    private const int MaxSoundEventLength = 192;
    // Strict allowlist prevents client console command injection via ExecuteClientCommand("play ...").
    private static readonly Regex SafeSoundEventRegex = new(@"\A[A-Za-z0-9_./-]+\z", RegexOptions.Compiled);

    public EffectsService(BasePlugin plugin, WcsConfig config)
    {
        _plugin = plugin;
        _config = config;
        // Reset beam count on every map change since STOP_ON_MAPCHANGE timers do not invoke decrement callbacks
        _plugin.RegisterListener<Listeners.OnMapStart>(_ =>
            HandlerGuard.Run("listener OnMapStart (effects)", OnMapStart, Logger));
    }

    // Test seam: BasePlugin cannot be constructed outside the game server, so tests
    // inject timer/logger/clock and beam/particle sinks instead. Production always
    // uses the plugin constructor above and leaves every sink null.
    internal EffectsService(WcsConfig config,
        Func<float, Action, TimerFlags?, Timer?>? timerFactory = null, ILogger? logger = null)
    {
        _config = config;
        _timerFactory = timerFactory;
        _logger = logger;
    }

    private ILogger Logger => _logger ?? _plugin?.Logger ?? NullLogger.Instance;

    // All effect timers (beam/particle cleanup, trails, animation repeats)
    // run guarded with a finite delay (audit M14/low): a throwing repeat
    // callback is contained and log-throttled instead of firing unguarded
    // every interval.
    private Timer? AddTimer(float delay, Action callback, TimerFlags? flags = null)
    {
        float safeDelay = SafeDuration(delay, 0.001f, 3600f, 0.01f);
        void Guarded() => HandlerGuard.Run("effects timer", callback, Logger);
        return _timerFactory != null ? _timerFactory(safeDelay, Guarded, flags)
            : _plugin!.AddTimer(safeDelay, Guarded, flags);
    }

    internal Func<float>? Clock { get; set; }
    internal SkillWorld World { get; init; } = SkillWorld.Live;
    private float Now => Clock?.Invoke() ?? Server.CurrentTime;

    // When set (tests only), beam/particle spawns are reported to the sink instead of
    // creating native entities; returning false simulates a failed spawn.
    internal Func<Vector, Vector, Color, float, bool>? BeamSink { get; set; }
    internal Func<Vector, string, float, bool>? ParticleSink { get; set; }
    // Same test-sink pattern for the user-message/sound/prop natives: when set,
    // the fully validated/clamped payload is reported instead of sent/spawned.
    internal Action<CCSPlayerController, int, int, int, int>? FadeSink { get; set; }
    internal Func<CCSPlayerController, float, float, float, bool>? ShakeSink { get; set; }
    internal Action<CCSPlayerController, string, float>? SoundSink { get; set; }
    internal Func<Vector, QAngle, string, bool, float, float, CCSPlayerController?, float, CBreakableProp?>? PropSink { get; set; }
    internal int ActiveBeamCount => _activeBeamCount;
    internal int ActiveParticleCount => _activeParticleCount;
    private static readonly CBeam SinkBeam =
        (CBeam)RuntimeHelpers.GetUninitializedObject(typeof(CBeam));
    private static readonly CParticleSystem SinkParticle =
        (CParticleSystem)RuntimeHelpers.GetUninitializedObject(typeof(CParticleSystem));

    public void UpdateConfig(WcsConfig config) => _config = config;
    public void OnMapStart()
    {
        _visuals.Clear();
        _lastCue.Clear();
        _lastImpact.Clear();
        _activeBeamCount = 0;
        _activeParticleCount = 0;
    }

    // Map end frees every visual entity; drop the tracked references and
    // budgets here too instead of carrying stale entities into the next map
    // (audit low: _visuals was only cleared on map start).
    public void OnMapEnd() => OnMapStart();

    // Config-supplied particle/model paths reach the engine, so only plain
    // relative resource paths with the expected extension are accepted:
    // no absolute paths, traversal, quotes, whitespace or other extensions
    // (audit M5). Stock and workshop paths all match this shape.
    public static bool IsSafeResourcePath(string? path, string extension)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string value = path.Trim();
        if (value.Length > 260) return false;
        if (!value.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return false;
        if (value[0] is '/' or '\\' or '.') return false;
        foreach (string segment in value.Split('/'))
            if (segment is "" or "." or "..") return false;
        foreach (char c in value)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/'))
                return false;
        return true;
    }

    // Deferred-removal identity capture that never throws (test sink
    // entities have no native handle); (0, 0) disables the re-check.
    internal static (uint Index, uint Handle) EntityIdentity(CBaseEntity entity)
    {
        try { return (entity.Index, entity.EntityHandle.Raw); }
        catch { return (0, 0); }
    }

    internal static bool IdentityMatches(CBaseEntity entity, uint index, uint handle)
        => handle == 0 || EntityIdentity(entity) == (index, handle);

    // Math.Clamp propagates NaN; timer durations must always be finite.
    internal static float SafeDuration(float value, float min, float max, float fallback)
        => float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    // Every particle/model path referenced by race/item action params, for
    // precaching at map load (audit M5). Unsafe paths are skipped here and
    // rejected again at spawn time; the distinct count is capped so a huge
    // custom config cannot flood the precache manifest.
    internal const int MaxConfigPrecacheResources = 256;

    internal static IReadOnlyList<string> CollectConfigResources(
        IEnumerable<RaceDefinition> races, IEnumerable<ItemDefinition> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();

        void Scan(IEnumerable<SkillActionConfig>? actions)
        {
            if (actions == null) return;
            foreach (var action in actions)
            {
                if (action?.Params == null) continue;
                foreach (var (key, el) in action.Params)
                {
                    if (result.Count >= MaxConfigPrecacheResources) return;
                    if (el.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                    string? path = el.GetString();
                    bool particle = key.Contains("particle", StringComparison.OrdinalIgnoreCase);
                    bool model = key.Equals("model", StringComparison.OrdinalIgnoreCase)
                        || key.EndsWith("_model", StringComparison.OrdinalIgnoreCase);
                    if (!particle && !model) continue;
                    string extension = particle ? ".vpcf" : ".vmdl";
                    if (IsSafeResourcePath(path, extension) && seen.Add(path!.Trim()))
                        result.Add(path.Trim());
                }
            }
        }

        foreach (var race in races)
        {
            if (race == null) continue;
            Scan(race.SpawnActions);
            Scan(race.DeathActions);
            Scan(race.RoundStartActions);
            Scan(race.RoundEndActions);
            if (race.Skills != null)
                foreach (var skill in race.Skills)
                    if (skill != null) Scan(skill.Actions);
        }
        foreach (var item in items)
            if (item != null) Scan(item.Actions);
        return result;
    }

    internal static bool IsParticleBudgetExhausted(int activeParticles) => activeParticles >= MaxConcurrentParticles;

    // --- Beam Rendering (Budget-Capped) ---

    private CBeam? CreateBeamEntity(Vector start, float endX, float endY, float endZ, Color color, float width)
    {
        if (BeamSink != null)
        {
            if (!BeamSink(start, new Vector(endX, endY, endZ), color, Math.Clamp(width, 0.5f, 15f)))
                return null;
            return SinkBeam; // not tracked in _visuals: entity hashing is native
        }
        return ExecuteCreateBeam(width,
            create: () => Utilities.CreateEntityByName<CBeam>("beam"),
            isValid: beam => beam.IsValid,
            configure: (beam, clampedWidth) =>
            {
                beam.Render = color;
                beam.Width = clampedWidth;
                beam.Teleport(start, QAngle.Zero, Vector.Zero);
                beam.EndPos.X = endX;
                beam.EndPos.Y = endY;
                beam.EndPos.Z = endZ;
                beam.DispatchSpawn();
            },
            track: beam => _visuals.Add(beam));
    }

    // Beam spawn lifecycle: a missing/invalid entity is neither configured
    // nor tracked (so it never consumes budget), the width is clamped
    // before configuring, and only a spawned beam is tracked for cleanup.
    internal static T? ExecuteCreateBeam<T>(float width, Func<T?> create, Func<T, bool> isValid,
        Action<T, float> configure, Action<T> track)
        where T : class
    {
        var beam = create();
        if (beam == null || !isValid(beam)) return null;
        configure(beam, SafeDuration(width, 0.5f, 15f, 2f));
        track(beam);
        return beam;
    }

    private void ScheduleBeamCleanup(List<CBeam> beams, float duration)
    {
        if (beams.Count == 0) return;

        int spawnedCount = beams.Count;
        _activeBeamCount += spawnedCount;
        float life = SafeDuration(duration, 0.1f, 3.5f, 1f);
        // Capture entity identity: if the index was recycled before the
        // cleanup timer fires, never remove the foreign entity (audit low).
        var removals = beams.Select<CBeam, Action>(beam =>
        {
            var (index, handle) = EntityIdentity(beam);
            return () =>
            {
                _visuals.Remove(beam);
                if (beam.IsValid && IdentityMatches(beam, index, handle))
                    beam.Remove();
            };
        }).ToList();
        AddTimer(life, () => RunEntityCleanup(spawnedCount, removals),
            TimerFlags.STOP_ON_MAPCHANGE);
    }

    // Releases beam budget (never below zero, e.g. after a map-start
    // reset already zeroed it; zero for non-beam entities) and removes each
    // entity in isolation: one already-removed entity must not strand the rest.
    internal void RunEntityCleanup(int spawnedCount, IReadOnlyList<Action> removals)
    {
        _activeBeamCount = Math.Max(0, _activeBeamCount - spawnedCount);
        foreach (var remove in removals)
        {
            try { remove(); }
            catch { /* already removed */ }
        }
    }

    public void DrawBeamPoints(Vector start, Vector end, Color color, float width = 2f, float duration = 1f)
    {
        if (start == null || end == null) return;
        if (_activeBeamCount >= MaxConcurrentBeams) return;
        var beam = CreateBeamEntity(start, end.X, end.Y, end.Z, color, width);
        if (beam == null) return;

        _activeBeamCount++;
        float life = SafeDuration(duration, 0.1f, 3.0f, 1f);
        var (index, handle) = EntityIdentity(beam);
        AddTimer(life, () => RunEntityCleanup(1, new Action[]
        {
            () =>
            {
                _visuals.Remove(beam);
                if (beam.IsValid && IdentityMatches(beam, index, handle))
                    beam.Remove();
            }
        }), TimerFlags.STOP_ON_MAPCHANGE);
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
        if (center == null) return;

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

        ScheduleBeamCleanup(ringBeams, SafeDuration(duration, 0.1f, 3.0f, 1f));
    }

    public void DrawHelix(
        Vector origin,
        float radius,
        float height,
        Color color,
        Color? secondaryColor = null,
        float duration = 1.2f,
        float width = 2.5f,
        bool doubleHelix = true,
        float turns = 1.5f)
    {
        if (origin == null) return;

        // Snapshot origin coordinates so staged timers never read a live pawn AbsOrigin
        float ox = origin.X;
        float oy = origin.Y;
        float oz = origin.Z;
        float r = Math.Clamp(radius, 12f, 250f);
        float h = Math.Clamp(height, 24f, 300f);
        float totalTurns = Math.Clamp(turns, 0.5f, 4.0f);
        float beamWidth = Math.Clamp(width, 0.5f, 15f);
        float totalLife = Math.Clamp(duration, 0.3f, 3.5f);
        Color secondColor = secondaryColor ?? color;

        const int stages = 5;
        const float stepInterval = 0.07f;
        int segsPerStage = doubleHelix ? 2 : 3;
        int totalSegs = stages * segsPerStage;
        float zStart = oz + 8f;
        float zSpan = MathF.Max(16f, h - 8f);
        float totalAngle = totalTurns * 2f * MathF.PI;
        int strandCount = doubleHelix ? 2 : 1;

        void SpawnStage(int stage)
        {
            int available = MaxConcurrentBeams - _activeBeamCount;
            if (available <= 0) return;

            var stageBeams = new List<CBeam>(segsPerStage * strandCount);
            var startVec = new Vector(0f, 0f, 0f);
            int segBegin = stage * segsPerStage;

            for (int strand = 0; strand < strandCount; strand++)
            {
                float phase = strand == 0 ? 0f : MathF.PI;
                Color strandColor = strand == 0 ? color : secondColor;

                for (int s = 0; s < segsPerStage; s++)
                {
                    if (stageBeams.Count >= available) break;

                    float t0 = (float)(segBegin + s) / totalSegs;
                    float t1 = (float)(segBegin + s + 1) / totalSegs;

                    float a0 = t0 * totalAngle + phase;
                    float a1 = t1 * totalAngle + phase;

                    startVec.X = ox + MathF.Cos(a0) * r;
                    startVec.Y = oy + MathF.Sin(a0) * r;
                    startVec.Z = zStart + zSpan * t0;

                    float endX = ox + MathF.Cos(a1) * r;
                    float endY = oy + MathF.Sin(a1) * r;
                    float endZ = zStart + zSpan * t1;

                    var beam = CreateBeamEntity(startVec, endX, endY, endZ, strandColor, beamWidth);
                    if (beam != null)
                        stageBeams.Add(beam);
                }
            }

            float stageLife = Math.Clamp(totalLife - (stage * stepInterval * 0.5f), 0.25f, 3.5f);
            ScheduleBeamCleanup(stageBeams, stageLife);
        }

        SpawnStage(0);
        for (int stage = 1; stage < stages; stage++)
        {
            int capturedStage = stage;
            AddTimer(stage * stepInterval, () => SpawnStage(capturedStage), TimerFlags.STOP_ON_MAPCHANGE);
        }
    }

    public void DrawShockwave(
        Vector center,
        float startRadius,
        float endRadius,
        Color color,
        int waves = 3,
        float waveInterval = 0.12f,
        float ringLife = 0.35f,
        float width = 3.0f,
        float zOffset = 18f)
    {
        if (center == null) return;

        // Snapshot center so deferred wave rings never read a mutated entity origin
        var snapCenter = new Vector(center.X, center.Y, center.Z);
        int waveCount = Math.Clamp(waves, 2, 5);
        float rStart = Math.Clamp(startRadius, 8f, 500f);
        float rEnd = Math.Clamp(endRadius, 8f, 500f);
        float interval = Math.Clamp(waveInterval, 0.04f, 0.5f);
        float life = Math.Clamp(ringLife, 0.12f, 2.0f);
        float baseWidth = Math.Clamp(width, 0.5f, 15f);

        for (int i = 0; i < waveCount; i++)
        {
            float t = (float)i / (waveCount - 1);
            float waveRadius = rStart + (rEnd - rStart) * t;
            float waveWidth = Math.Clamp(baseWidth * (1f - 0.45f * t), 0.8f, 15f);
            int segs = waveRadius < 80f ? 10 : waveRadius < 160f ? 12 : 14;

            if (i == 0)
            {
                DrawBeamRing(snapCenter, waveRadius, color, waveWidth, life, segs, zOffset);
            }
            else
            {
                float delay = i * interval;
                AddTimer(delay, () =>
                {
                    DrawBeamRing(snapCenter, waveRadius, color, waveWidth, life, segs, zOffset);
                }, TimerFlags.STOP_ON_MAPCHANGE);
            }
        }
    }

    public void DrawJaggedLightning(
        Vector start,
        Vector end,
        Color color,
        float width = 3.0f,
        float duration = 0.55f,
        int segments = 5,
        float jitter = 22f)
    {
        if (start == null || end == null) return;

        int available = MaxConcurrentBeams - _activeBeamCount;
        if (available <= 0) return;

        int segs = Math.Min(Math.Clamp(segments, 2, 8), available);
        float sx = start.X, sy = start.Y, sz = start.Z;
        float ex = end.X, ey = end.Y, ez = end.Z;

        float dx = ex - sx;
        float dy = ey - sy;
        float dz = ez - sz;
        float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (dist < 1f) return;

        float invDist = 1f / dist;
        float dirX = dx * invDist;
        float dirY = dy * invDist;
        float dirZ = dz * invDist;

        // Build an orthonormal perpendicular basis (right, up) for randomized lateral bolt offsets
        float rx, ry, rz;
        if (MathF.Abs(dirZ) < 0.9f)
        {
            rx = dirY;
            ry = -dirX;
            rz = 0f;
        }
        else
        {
            rx = 0f;
            ry = dirZ;
            rz = -dirY;
        }
        float rLen = MathF.Sqrt(rx * rx + ry * ry + rz * rz);
        if (rLen > 0.0001f)
        {
            float invRLen = 1f / rLen;
            rx *= invRLen;
            ry *= invRLen;
            rz *= invRLen;
        }

        float ux = ry * dirZ - rz * dirY;
        float uy = rz * dirX - rx * dirZ;
        float uz = rx * dirY - ry * dirX;

        float maxJitter = MathF.Min(Math.Clamp(jitter, 0f, 100f), dist * 0.25f);
        float beamWidth = Math.Clamp(width, 0.5f, 15f);

        var beams = new List<CBeam>(segs);
        var curVec = new Vector(sx, sy, sz);

        for (int i = 1; i <= segs; i++)
        {
            float nextX, nextY, nextZ;
            if (i == segs)
            {
                nextX = ex;
                nextY = ey;
                nextZ = ez;
            }
            else
            {
                float t = (float)i / segs;
                float amp = maxJitter * (0.45f + 0.55f * MathF.Sin(t * MathF.PI));
                float offR = ((float)Random.Shared.NextDouble() * 2f - 1f) * amp;
                float offU = ((float)Random.Shared.NextDouble() * 2f - 1f) * amp;

                nextX = sx + dx * t + rx * offR + ux * offU;
                nextY = sy + dy * t + ry * offR + uy * offU;
                nextZ = sz + dz * t + rz * offR + uz * offU;
            }

            var beam = CreateBeamEntity(curVec, nextX, nextY, nextZ, color, beamWidth);
            if (beam != null)
                beams.Add(beam);

            curVec.X = nextX;
            curVec.Y = nextY;
            curVec.Z = nextZ;
        }

        ScheduleBeamCleanup(beams, duration);
    }

    public void DrawCage(
        Vector origin,
        float radius,
        float height,
        Color color,
        float duration = 1.2f,
        int pillars = 6,
        float width = 2.5f)
    {
        if (origin == null) return;

        float ox = origin.X;
        float oy = origin.Y;
        float oz = origin.Z;
        float r = Math.Clamp(radius, 12f, 250f);
        float h = Math.Clamp(height, 24f, 250f);
        int pillarCount = Math.Clamp(pillars, 4, 8);
        float beamWidth = Math.Clamp(width, 0.5f, 15f);

        int available = MaxConcurrentBeams - _activeBeamCount;
        while (pillarCount > 4 && pillarCount * 3 > available)
            pillarCount--;
        if (available < pillarCount * 3) return;

        Span<float> vx = stackalloc float[pillarCount];
        Span<float> vy = stackalloc float[pillarCount];
        float step = (2f * MathF.PI) / pillarCount;
        for (int i = 0; i < pillarCount; i++)
        {
            float angle = i * step;
            vx[i] = ox + MathF.Cos(angle) * r;
            vy[i] = oy + MathF.Sin(angle) * r;
        }

        float zBottom = oz + 8f;
        float zTop = oz + h;
        var beams = new List<CBeam>(pillarCount * 3);
        var startVec = new Vector(0f, 0f, 0f);

        for (int i = 0; i < pillarCount; i++)
        {
            int next = (i + 1) % pillarCount;

            startVec.X = vx[i];
            startVec.Y = vy[i];
            startVec.Z = zBottom;
            var bottomBeam = CreateBeamEntity(startVec, vx[next], vy[next], zBottom, color, beamWidth);
            if (bottomBeam != null) beams.Add(bottomBeam);

            var pillarBeam = CreateBeamEntity(startVec, vx[i], vy[i], zTop, color, beamWidth);
            if (pillarBeam != null) beams.Add(pillarBeam);

            startVec.Z = zTop;
            var topBeam = CreateBeamEntity(startVec, vx[next], vy[next], zTop, color, beamWidth);
            if (topBeam != null) beams.Add(topBeam);
        }

        ScheduleBeamCleanup(beams, duration);
    }

    public void DrawPillar(
        Vector origin,
        float radius,
        float height,
        Color color,
        float duration = 1.0f,
        int rays = 4,
        float width = 3.5f)
    {
        if (origin == null) return;

        float ox = origin.X;
        float oy = origin.Y;
        float oz = origin.Z;
        float r = Math.Clamp(radius, 12f, 250f);
        float h = Math.Clamp(height, 40f, 600f);
        int rayCount = Math.Clamp(rays, 3, 6);
        float baseWidth = Math.Clamp(width, 0.5f, 15f);
        float coreWidth = Math.Clamp(baseWidth * 1.4f, 1.5f, 15f);
        float rayWidth = Math.Clamp(baseWidth * 0.55f, 0.8f, 12f);
        float ringWidth = Math.Clamp(baseWidth * 0.65f, 0.8f, 12f);

        int available = MaxConcurrentBeams - _activeBeamCount;
        if (available < 1 + rayCount) return;

        int ringSegs = Math.Min(10, available - (1 + rayCount));
        if (ringSegs < 6) ringSegs = 0;

        var beams = new List<CBeam>(1 + rayCount + ringSegs);
        var startVec = new Vector(ox, oy, oz + 5f);

        // Thick central skyward beacon beam
        var coreBeam = CreateBeamEntity(startVec, ox, oy, oz + h, color, coreWidth);
        if (coreBeam != null) beams.Add(coreBeam);

        // Surrounding vertical rays at half radius
        float rayRadius = r * 0.5f;
        float rayStep = (2f * MathF.PI) / rayCount;
        float rayZStart = oz + 8f;
        float rayZEnd = oz + MathF.Max(32f, h * 0.9f);
        for (int i = 0; i < rayCount; i++)
        {
            float angle = i * rayStep;
            float rx = ox + MathF.Cos(angle) * rayRadius;
            float ry = oy + MathF.Sin(angle) * rayRadius;
            startVec.X = rx;
            startVec.Y = ry;
            startVec.Z = rayZStart;
            var rayBeam = CreateBeamEntity(startVec, rx, ry, rayZEnd, color, rayWidth);
            if (rayBeam != null) beams.Add(rayBeam);
        }

        // Base ring at Z+10
        if (ringSegs >= 6)
        {
            float ringZ = oz + 10f;
            float ringStep = (2f * MathF.PI) / ringSegs;
            startVec.X = ox + r;
            startVec.Y = oy;
            startVec.Z = ringZ;
            for (int i = 1; i <= ringSegs; i++)
            {
                float angle = i * ringStep;
                float nextX = ox + MathF.Cos(angle) * r;
                float nextY = oy + MathF.Sin(angle) * r;
                var ringBeam = CreateBeamEntity(startVec, nextX, nextY, ringZ, color, ringWidth);
                if (ringBeam != null) beams.Add(ringBeam);
                startVec.X = nextX;
                startVec.Y = nextY;
            }
        }

        ScheduleBeamCleanup(beams, duration);
    }

    public void DrawPlayerTrail(
        CCSPlayerController player,
        Color color,
        float duration,
        float interval = 0.10f,
        float segmentLife = 0.45f,
        float width = 3.0f,
        float zOffset = 36f)
    {
        if (player == null || !World.EntityValid(player) || !World.PawnAlive(player)) return;
        if (World.PawnOrigin(player) is not { } initOrigin) return;

        // Capture player identity rather than live controller/pawn references across repeating ticks
        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);

        float clampedDur = SafeDuration(duration, 0.2f, 10.0f, 1f);
        float clampedInterval = SafeDuration(interval, 0.05f, 0.5f, 0.1f);
        float clampedSegLife = SafeDuration(segmentLife, 0.1f, 3.0f, 0.45f);
        float clampedWidth = SafeDuration(width, 0.5f, 15f, 3f);
        float expiresAt = Now + clampedDur;

        float prevX = initOrigin.X;
        float prevY = initOrigin.Y;
        float prevZ = initOrigin.Z + zOffset;

        CounterStrikeSharp.API.Modules.Timers.Timer? trailTimer = null;
        trailTimer = AddTimer(clampedInterval, () =>
        {
            if (Now >= expiresAt)
            {
                try { trailTimer?.Kill(); } catch { }
                return;
            }

            var p = World.Find(slot);
            if (p == null || !World.IsAlive(p)
                || World.IsBot(p) != isBot
                || (!isBot && World.SteamId(p) != steamId)
                || World.CloneOrigin(p) is not { } curOrigin)
            {
                try { trailTimer?.Kill(); } catch { }
                return;
            }

            float curX = curOrigin.X;
            float curY = curOrigin.Y;
            float curZ = curOrigin.Z + zOffset;

            float dx = curX - prevX;
            float dy = curY - prevY;
            float dz = curZ - prevZ;
            float distSq = dx * dx + dy * dy + dz * dz;

            // Reset anchor without drawing across teleport/respawn jumps (> 450u)
            if (distSq > 450f * 450f)
            {
                prevX = curX;
                prevY = curY;
                prevZ = curZ;
                return;
            }

            // Skip sub-threshold micro-movement (< 14u)
            if (distSq < 14f * 14f)
                return;

            DrawBeamPoints(
                new Vector(prevX, prevY, prevZ),
                new Vector(curX, curY, curZ),
                color,
                clampedWidth,
                clampedSegLife);

            prevX = curX;
            prevY = curY;
            prevZ = curZ;
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
    }

    // --- Particle Systems ---

    internal bool RiftPrecached { get; set; }

    public bool TryHumanRift(Vector from, Vector to)
    {
        if (!RiftPrecached || _activeParticleCount > MaxConcurrentParticles - 2) return false;
        // A ground-level burst disappears below the caster's view almost immediately.
        if (!TrySpawnBurst(new Vector(to.X, to.Y, to.Z + 48), HumanRift.Arrive, out _)) return false;
        TrySpawnBurst(new Vector(from.X, from.Y, from.Z + 8), HumanRift.Depart, out _);
        // Keep both rings when only two slots remain. TrySpawnBurst checks the cap per spawn.
        TrySpawnBurst(new Vector(from.X, from.Y, from.Z + 48), HumanRift.DepartureGlow, out _);
        TrySpawnBurst(new Vector(to.X, to.Y, to.Z + 30), "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", out _);
        return true;
    }

    internal bool TrySpawnBurst(Vector position, string resource, out string status, float lifetime = 1.5f, Action<CBaseEntity>? onSpawn = null)
    {
        status = "budget exhausted";
        if (IsParticleBudgetExhausted(_activeParticleCount)) return false;
        if (ParticleSink != null)
        {
            if (!ParticleSink(position, resource, lifetime))
            {
                status = "entity unavailable";
                return false;
            }
            status = "active=True index=1";
            ScheduleParticleBudgetCleanup(lifetime);
            onSpawn?.Invoke(SinkParticle);
            return true;
        }
        return ExecuteBurst(
            create: () => Utilities.CreateEntityByName<CParticleSystem>("info_particle_system"),
            isValid: p => p.IsValid,
            spawn: particle =>
            {
                // Supply the resource to Source 2 during spawn so it can resolve the
                // networked effect index. Start once, after positioning the entity.
                using var keys = new CEntityKeyValues();
                keys.SetString("effect_name", resource);
                keys.SetVector("origin", position);
                keys.SetBool("start_active", false);
                particle.DispatchSpawn(keys);
            },
            start: particle =>
            {
                particle.Teleport(position, QAngle.Zero, Vector.Zero);
                particle.AcceptInput("Start");
            },
            readState: particle => (particle.Active, particle.EffectIndex.Value),
            scheduleCleanup: particle => ScheduleParticleCleanup(particle, lifetime),
            remove: particle => particle.Remove(),
            onSpawn: onSpawn == null ? null : p => onSpawn(p),
            resource: resource,
            out status);
    }

    internal static string BurstStatus(bool active, ulong index) => $"active={active} index={index:X}";

    // Burst spawn lifecycle: an entity that fails to resolve (inactive or
    // effect index 0), dies during spawn, or throws anywhere is removed
    // again and never consumes particle budget; only a verified active
    // burst schedules cleanup and reports to onSpawn.
    internal bool ExecuteBurst<T>(
        Func<T?> create, Func<T, bool> isValid, Action<T> spawn, Action<T> start,
        Func<T, (bool Active, ulong Index)> readState, Action<T> scheduleCleanup,
        Action<T> remove, Action<T>? onSpawn, string resource, out string status)
        where T : class
    {
        T? particle = null;
        bool scheduled = false;
        try
        {
            status = "entity unavailable";
            particle = create();
            if (particle == null || !isValid(particle)) return false;

            spawn(particle);
            if (!isValid(particle)) return false;
            start(particle);
            var (active, index) = readState(particle);
            status = BurstStatus(active, index);
            if (!active || index == 0) return false;

            scheduleCleanup(particle);
            scheduled = true;
            onSpawn?.Invoke(particle);
            return true;
        }
        catch (Exception ex)
        {
            status = "spawn error (see server log)";
            Logger.LogWarning(ex, "Particle spawn failed for {Resource}", resource);
            return false;
        }
        finally
        {
            if (!scheduled && particle != null && isValid(particle)) remove(particle);
        }
    }

    public void SpawnParticle(string effectName, Vector origin, float duration = 2f)
        => SpawnParticle(origin, effectName, duration);

    public void SpawnParticle(Vector origin, string particlePath, float durationSeconds = 3f, CBaseEntity? parent = null)
    {
        // Config particles are validated and verified like TrySpawnBurst:
        // an unsafe/unresolvable path never reaches the engine unverified,
        // and a failed spawn is removed instead of leaking (audit M5).
        if (!IsSafeResourcePath(particlePath, ".vpcf"))
        {
            if (!string.IsNullOrWhiteSpace(particlePath))
                Logger.LogWarning("[WCS2] Refusing unsafe particle path '{Path}'.", particlePath);
            return;
        }
        string path = particlePath.Trim();
        if (IsParticleBudgetExhausted(_activeParticleCount)) return;
        if (ParticleSink != null)
        {
            if (ParticleSink(origin, path, durationSeconds))
                ScheduleParticleBudgetCleanup(durationSeconds);
            return;
        }
        ExecuteSpawnParticle(
            create: () => Utilities.CreateEntityByName<CParticleSystem>("info_particle_system"),
            isValid: p => p.IsValid,
            spawn: particle =>
            {
                // KeyValues spawn (like TrySpawnBurst) so Source 2 resolves
                // the networked effect index during spawn.
                using var keys = new CEntityKeyValues();
                keys.SetString("effect_name", path);
                keys.SetVector("origin", origin);
                keys.SetBool("start_active", false);
                particle.DispatchSpawn(keys);
                particle.Teleport(origin, QAngle.Zero, Vector.Zero);
                if (parent != null && parent.IsValid)
                    particle.AcceptInput("SetParent", parent, particle, "!activator");
                particle.AcceptInput("Start");
            },
            scheduleCleanup: particle => ScheduleParticleCleanup(particle, durationSeconds),
            readState: particle => (particle.Active, particle.EffectIndex.Value),
            remove: particle => particle.Remove(),
            log: ex => Logger.LogWarning(ex, "Particle spawn failed for {Resource}", path));
    }

    // A missing/invalid particle entity must not schedule cleanup (and thus
    // must not consume budget); a spawned one always does. When readState is
    // supplied, an inactive/unresolved particle (bad config path) is removed
    // again, and any spawn exception is contained the same way.
    internal static bool ExecuteSpawnParticle<T>(
        Func<T?> create, Func<T, bool> isValid, Action<T> spawn, Action<T> scheduleCleanup,
        Func<T, (bool Active, ulong Index)>? readState = null,
        Action<T>? remove = null, Action<Exception>? log = null)
        where T : class
    {
        T? particle = null;
        bool scheduled = false;
        try
        {
            particle = create();
            if (particle == null || !isValid(particle)) return false;
            spawn(particle);
            if (!isValid(particle)) return false;
            if (readState != null)
            {
                var (active, index) = readState(particle);
                if (!active || index == 0) return false;
            }
            scheduleCleanup(particle);
            scheduled = true;
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke(ex);
            return false;
        }
        finally
        {
            if (!scheduled && particle != null && remove != null && isValid(particle))
            {
                try { remove(particle); } catch { /* already removed */ }
            }
        }
    }

    // Budget accounting shared by the particle test sink (no native entity to remove).
    private void ScheduleParticleBudgetCleanup(float durationSeconds)
    {
        AddTimer(SafeDuration(durationSeconds, 0.2f, 10.0f, 1f), () =>
            _activeParticleCount = Math.Max(0, _activeParticleCount - 1),
            TimerFlags.STOP_ON_MAPCHANGE);
        _activeParticleCount++;
    }

    private void ScheduleParticleCleanup(CParticleSystem particle, float durationSeconds)
    {
        // Identity re-check at fire time (audit low): a recycled index/handle
        // must not stop/remove a foreign entity.
        var (index, handle) = EntityIdentity(particle);
        ScheduleParticleCleanup(particle, durationSeconds,
            track: p => _visuals.Add(p),
            untrack: p => _visuals.Remove(p),
            stopAndRemove: p =>
            {
                if (p.IsValid && IdentityMatches(p, index, handle))
                {
                    p.AcceptInput("Stop");
                    p.Remove();
                }
            });
    }

    // A spawned particle is tracked immediately and untracked/stopped by
    // the cleanup timer; budget accounting lives in the core below.
    internal void ScheduleParticleCleanup<T>(T particle, float durationSeconds,
        Action<T> track, Action<T> untrack, Action<T> stopAndRemove)
    {
        track(particle);
        ScheduleParticleCleanupCore(durationSeconds,
            untrack: () => untrack(particle),
            stopAndRemove: () => stopAndRemove(particle));
    }

    // Budget is charged immediately and released by the clamped timer even
    // when stopping/removing the entity fails (already removed on map end).
    internal void ScheduleParticleCleanupCore(float durationSeconds, Action untrack, Action stopAndRemove)
    {
        AddTimer(SafeDuration(durationSeconds, 0.2f, 10.0f, 1f), () =>
        {
            _activeParticleCount = Math.Max(0, _activeParticleCount - 1);
            untrack();
            try { stopAndRemove(); }
            catch { /* already removed */ }
        }, TimerFlags.STOP_ON_MAPCHANGE);
        _activeParticleCount++;
    }

    // --- Screen Effects (Fade & Shake) ---

    // Packs RGBA into a little-endian 32-bit int as expected by the Source 2
    // Fade user message; negative durations clamp to zero instead of wrapping.
    internal static (int Clr, int Duration, int Hold) PlanFade(Color color, int durationMs, int holdTimeMs)
        => (color.R | (color.G << 8) | (color.B << 16) | (color.A << 24),
            Math.Max(0, durationMs), Math.Max(0, holdTimeMs));

    // UM_Shake payload bounds: amplitude/frequency/duration outside the
    // engine's sane range clamp instead of producing a violent or stuck shake.
    internal static (float Amp, float Freq, float Dur) PlanShake(float amplitude, float frequency, float duration)
        => (SafeDuration(amplitude, 1f, 30f, 1f), SafeDuration(frequency, 1f, 250f, 1f),
            SafeDuration(duration, 0.1f, 5f, 0.1f));

    public void SendFade(CCSPlayerController player, Color color, int durationMs, int holdTimeMs, int flags = 0x0001)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return;
        var (clr, duration, hold) = PlanFade(color, durationMs, holdTimeMs);
        if (FadeSink != null) { FadeSink(player, clr, duration, hold, flags); return; }
        ExecuteSendFade(clr, duration, hold, flags,
            create: () => UserMessage.FromPartialName("Fade"),
            setInt: (msg, key, value) => msg.SetInt(key, value),
            send: msg => msg.Send(player));
    }

    // Fade message lifecycle: an unavailable message is a silent no-op and
    // any native failure is contained (screen effects must never break the
    // skill that triggered them).
    internal static bool ExecuteSendFade<T>(int clr, int duration, int hold, int flags,
        Func<T?> create, Action<T, string, int> setInt, Action<T> send)
        where T : class
    {
        try
        {
            var msg = create();
            if (msg == null) return false;
            setInt(msg, "duration", duration);
            setInt(msg, "hold_time", hold);
            setInt(msg, "flags", flags);
            setInt(msg, "clr", clr);
            send(msg);
            return true;
        }
        catch { /* ignore if message unavailable */ return false; }
    }

    public void SendShake(CCSPlayerController player, float amplitude, float frequency, float duration)
        => TrySendShake(player, amplitude, frequency, duration);

    internal bool TrySendShake(CCSPlayerController player, float amplitude, float frequency, float duration)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return false;
        var (amp, freq, dur) = PlanShake(amplitude, frequency, duration);
        if (ShakeSink != null) return ShakeSink(player, amp, freq, dur);
        return ExecuteSendShake(amp, freq, dur,
            // UM_Shake, distinct from ShakeDir and WaterShake.
            create: () => UserMessage.FromId(120),
            setUInt: (msg, key, value) => msg.SetUInt(key, value),
            setFloat: (msg, key, value) => msg.SetFloat(key, value),
            send: msg => msg.Send(player),
            log: ex => Logger.LogWarning(ex, "Unable to send screen shake"));
    }

    // Shake message lifecycle: an unavailable message or a native failure
    // reports false (callers may fall back), the failure is logged once.
    internal static bool ExecuteSendShake<T>(float amp, float freq, float dur,
        Func<T?> create, Action<T, string, uint> setUInt,
        Action<T, string, float> setFloat, Action<T> send, Action<Exception> log)
        where T : class
    {
        try
        {
            var msg = create();
            if (msg == null) return false;
            setUInt(msg, "command", 0);
            setFloat(msg, "amplitude", amp);
            setFloat(msg, "frequency", freq);
            setFloat(msg, "duration", dur);
            send(msg);
            return true;
        }
        catch (Exception ex)
        {
            log(ex);
            return false;
        }
    }

    // --- Audio Playback ---

    public static bool IsValidSoundEvent(string? soundEvent)
        => !string.IsNullOrEmpty(soundEvent)
           && soundEvent.Length <= MaxSoundEventLength
           && SafeSoundEventRegex.IsMatch(soundEvent);

    internal static bool IsSoundFile(string value) =>
        value.Contains('/') || value.EndsWith(".vsnd", StringComparison.OrdinalIgnoreCase) ||
        value.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
        value.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

    internal static bool IsUiSound(string value) =>
        value.StartsWith("UIPanorama.", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("UI.", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("HudChat.", StringComparison.OrdinalIgnoreCase);

    internal Func<CCSPlayerController, PlayerSession?>? ResolveSession { get; set; }

    internal static float SkillGain(WcsConfig config, PlayerSession? listener)
        => !config.SkillSounds || listener?.SkillSounds == false
            ? 0f : Math.Clamp(listener?.SkillSoundVolume ?? config.SkillSoundVolume, 0, 100) / 100f;

    private float ListenerGain(CCSPlayerController listener) => SkillGain(_config, ResolveSession?.Invoke(listener));

    internal Action<CCSPlayerController, int>? OnHealed { get; set; }
    public void ShowHealing(CCSPlayerController player, int amount) => OnHealed?.Invoke(player, amount);

    internal Action<int, int>? OnCritical { get; set; }
    public void MarkCritical(CCSPlayerController attacker, CCSPlayerController victim) =>
        OnCritical?.Invoke(World.Slot(attacker), World.Slot(victim));

    public void PlaySound(CCSPlayerController player, string soundEvent)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player) || !IsValidSoundEvent(soundEvent)) return;
        EmitLocal(player, soundEvent, 1f);
    }

    private void EmitLocal(CCSPlayerController player, string soundEvent, float volume)
        => EmitRaw(player, soundEvent, volume * ListenerGain(player));

    public void PlayNotificationSound(CCSPlayerController player, string soundEvent)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player) || !IsValidSoundEvent(soundEvent)) return;
        EmitRaw(player, soundEvent, 1f);
    }

    internal enum SoundRoute { None, File, LocalUi, World }

    // File cues always win over the UI prefix (a "UI.*.vsnd" path is still a
    // file), UI cues are local-only and never sent to bots, everything else
    // is a spatialized world sound.
    internal static SoundRoute RouteEmitSound(string soundEvent, bool isBot)
    {
        if (IsSoundFile(soundEvent)) return SoundRoute.File;
        if (IsUiSound(soundEvent)) return isBot ? SoundRoute.None : SoundRoute.LocalUi;
        return SoundRoute.World;
    }

    // Local named events emit from the pawn when there is one (so they follow
    // the player), except UI cues which must come from the controller.
    internal static bool LocalSoundUsesPawn(string soundEvent, bool pawnValid)
        => !IsUiSound(soundEvent) && pawnValid;

    internal static float ClampSoundVolume(float volume) => Math.Clamp(volume, 0.05f, 1.0f);

    private void EmitRaw(CCSPlayerController player, string soundEvent, float volume) =>
        ExecuteEmitRaw(soundEvent, volume,
            sink: SoundSink == null ? null : (sound, vol) => SoundSink(player, sound, vol),
            playFile: command => World.ExecuteClientCommand(player, command),
            emitFromPawn: () =>
            {
                var pawn = World.Pawn(player);
                bool pawnValid = pawn != null && World.EntityValid(pawn);
                if (!LocalSoundUsesPawn(soundEvent, pawnValid)) return false;
                pawn!.EmitSound(soundEvent, new RecipientFilter(player), volume: volume);
                return true;
            },
            emitFromController: () =>
                player.EmitSound(soundEvent, new RecipientFilter(player), volume: volume),
            log: ex => Logger.LogWarning(ex, "Unable to play local sound {SoundEvent}", soundEvent));

    // Local emit routing: muted volume and the test sink short-circuit,
    // legacy files play through the client console (mute-only), named
    // events emit from the pawn when possible and from the controller
    // otherwise; a native emit failure is logged, never propagated, and
    // does not retry from the controller.
    internal static void ExecuteEmitRaw(string soundEvent, float volume,
        Action<string, float>? sink, Action<string> playFile,
        Func<bool> emitFromPawn, Action emitFromController, Action<Exception> log)
    {
        if (volume <= 0) return;
        if (sink != null) { sink(soundEvent, volume); return; }
        if (IsSoundFile(soundEvent))
        {
            playFile($"play {soundEvent}");
            return;
        }
        try
        {
            if (!emitFromPawn()) emitFromController();
        }
        catch (Exception ex)
        {
            log(ex);
        }
    }

    // Emits a spatialized world sound from the player's pawn (falling back to the controller).
    public void EmitSound(CCSPlayerController player, string soundEvent, float volume = 1.0f)
    {
        if (player == null || !World.EntityValid(player) || !IsValidSoundEvent(soundEvent)) return;
        switch (RouteEmitSound(soundEvent, World.IsBot(player)))
        {
            case SoundRoute.File:
                PlaySound(player, soundEvent);
                return;
            case SoundRoute.LocalUi:
                EmitLocal(player, soundEvent, ClampSoundVolume(volume));
                return;
            case SoundRoute.None:
                return;
        }
        try
        {
            float clampedVol = ClampSoundVolume(volume);
            CBaseEntity emitter = World.Pawn(player) is { } pawn && World.EntityValid(pawn) ? pawn : player;
            if (World.EntityOrigin(emitter) is { } pos) PlayWorld(player, pos, soundEvent, clampedVol, emitter);
        }
        catch (Exception ex) { Logger.LogWarning(ex, "Unable to emit sound {SoundEvent}", soundEvent); }
    }

    public void PlaySoundAll(string soundEvent)
    {
        if (!IsValidSoundEvent(soundEvent)) return;
        foreach (var p in World.Players())
        {
            if (p != null && World.EntityValid(p) && !World.IsBot(p) && World.Connected(p))
                PlaySound(p, soundEvent);
        }
    }

    // --- Physics Props & Player HUD Messages ---

    internal const int ExplosivePropHealth = 40;

    // Blank model paths fall back to the configured barrel; explosive props
    // get a fixed low health (set after spawn) and only a positive lifetime
    // schedules removal — zero/negative means the prop stays until map end.
    internal static (string Model, int? Health, bool ScheduleRemoval) PlanProp(
        string? modelPath, string defaultModel, bool explosive, float lifetime)
        => (string.IsNullOrWhiteSpace(modelPath) ? defaultModel : modelPath,
            explosive ? ExplosivePropHealth : null,
            lifetime > 0f);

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
        var (planned, _, _) = PlanProp(modelPath, _config.DefaultBarrelModel, explosive, lifetime);
        // Unsafe config model paths fall back to the configured barrel; if
        // even that is unsafe, spawn nothing (audit M5).
        string mdl = IsSafeResourcePath(planned, ".vmdl") ? planned.Trim()
            : IsSafeResourcePath(_config.DefaultBarrelModel, ".vmdl")
                ? _config.DefaultBarrelModel.Trim() : string.Empty;
        if (mdl.Length == 0)
        {
            Logger.LogWarning("[WCS2] Refusing unsafe prop model '{Model}'.", planned);
            return null;
        }
        float safeDamage = SafeDuration(explosionDamage, 0f, 1_000f, 90f);
        float safeRadius = SafeDuration(explosionRadius, 0f, 2_000f, 220f);
        // Positive lifetimes are capped; <= 0 keeps the documented
        // "until map end" meaning for direct callers (barrel handler clamps
        // its own config lifetime before calling).
        float safeLifetime = float.IsNaN(lifetime) ? 30f
            : lifetime > 300f ? 300f : lifetime;
        if (PropSink != null)
            return PropSink(origin, angles, mdl, explosive, safeDamage, safeRadius, owner, safeLifetime);
        uint spawnedIndex = 0;
        uint spawnedHandle = 0;
        return ExecuteSpawnProp(mdl, explosive, safeDamage, safeRadius,
            hasOwner: owner != null, safeLifetime,
            create: () => Utilities.CreateEntityByName<CBreakableProp>("prop_physics_override"),
            isValid: prop => prop.IsValid,
            teleport: prop => prop.Teleport(origin, angles, Vector.Zero),
            setExplosion: (prop, damage, radius) =>
            {
                prop.ExplodeDamage = damage;
                prop.ExplodeRadius = radius;
            },
            // Model via KeyValues at spawn: SetModel before DispatchSpawn
            // triggers CS2's EF_IN_STAGING_LIST assertion (audit M4, same
            // path as the PlayerModels probe).
            dispatchSpawn: prop =>
            {
                using var keys = new CEntityKeyValues();
                keys.SetString("model", mdl);
                keys.SetVector("origin", origin);
                keys.SetVector("angles", new Vector(angles.X, angles.Y, angles.Z));
                prop.DispatchSpawn(keys);
                (spawnedIndex, spawnedHandle) = EntityIdentity(prop);
            },
            setHealth: (prop, health) =>
            {
                prop.Health = health;
                prop.MaxHealth = health;
                Utilities.SetStateChanged(prop, "CBaseEntity", "m_iHealth");
                Utilities.SetStateChanged(prop, "CBaseEntity", "m_iMaxHealth");
            },
            // Bind prop ownership to the spawning pawn so subsequent explosion
            // damage/kills attribute correctly.
            bindOwner: prop =>
            {
                if (owner != null && World.EntityValid(owner) &&
                    World.Pawn(owner) is { } ownerPawn && World.EntityValid(ownerPawn))
                {
                    prop.OwnerEntity.Raw = ownerPawn.EntityHandle.Raw;
                    Utilities.SetStateChanged(prop, "CBaseEntity", "m_hOwnerEntity");
                }
            },
            scheduleRemoval: (life, remove) => AddTimer(life,
                () => RunEntityCleanup(0, new Action[] { remove }),
                TimerFlags.STOP_ON_MAPCHANGE),
            // Deferred removal re-checks identity so a recycled index/handle
            // never removes a foreign entity (audit low).
            remove: prop =>
            {
                if (prop.IsValid && IdentityMatches(prop, spawnedIndex, spawnedHandle))
                    prop.Remove();
            },
            log: ex => Logger.LogWarning(ex, "Prop spawn failed for {Model}", mdl));
    }

    // Prop spawn lifecycle: a missing/invalid entity spawns nothing,
    // explosion fields are set before spawn, the model arrives via the
    // spawn KeyValues (never SetModel before DispatchSpawn, audit M4),
    // teleport/health/ownership happen after spawn, and only a positive
    // lifetime schedules removal — which itself re-checks validity and
    // entity identity at fire time. Any failure removes the half-spawned
    // prop instead of leaking it.
    internal static T? ExecuteSpawnProp<T>(string model, bool explosive,
        float explosionDamage, float explosionRadius, bool hasOwner, float lifetime,
        Func<T?> create, Func<T, bool> isValid,
        Action<T> teleport, Action<T, float, float> setExplosion, Action<T> dispatchSpawn,
        Action<T, int> setHealth, Action<T> bindOwner,
        Action<float, Action> scheduleRemoval, Action<T> remove,
        Action<Exception>? log = null)
        where T : class
    {
        var (_, propHealth, schedule) = PlanProp(model, model, explosive, lifetime);
        T? prop = null;
        bool completed = false;
        try
        {
            prop = create();
            if (prop == null || !isValid(prop)) return null;

            if (explosive) setExplosion(prop, explosionDamage, explosionRadius);
            dispatchSpawn(prop);
            if (!isValid(prop)) return null;
            teleport(prop);
            if (propHealth is { } health) setHealth(prop, health);
            if (hasOwner) bindOwner(prop);
            if (schedule)
            {
                var spawned = prop;
                scheduleRemoval(lifetime, () => { if (isValid(spawned)) remove(spawned); });
            }
            completed = true;
            return prop;
        }
        catch (Exception ex)
        {
            log?.Invoke(ex);
            return null;
        }
        finally
        {
            if (!completed && prop != null && isValid(prop))
            {
                try { remove(prop); } catch { /* already removed */ }
            }
        }
    }

    public void PrintChat(CCSPlayerController player, string message)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return;
        World.PrintToChat(player, $" {ChatColors.Green}{_config.ChatPrefix} {ChatColors.Default}{message}");
    }

    internal Func<CCSPlayerController, string, bool>? ShowNotice { get; set; }

    public void PrintCenter(CCSPlayerController player, string message)
    {
        if (player == null || !World.EntityValid(player) || World.IsBot(player)) return;
        if (ShowNotice?.Invoke(player, message) != true) World.PrintToCenter(player, message);
    }
}
