using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace WCS2.Services;

/// <summary>
/// Handles crosshair raycasts, line-of-sight checks, hull-validated anti-stuck teleportation,
/// safe player respawning, and a physics-dash fallback when native Source 2 tracing is unavailable.
///
/// Degraded mode is deliberately fail-open: when the native tracer is unavailable (disabled in
/// config, symbols unresolved, revalidation probe still pending on an unknown CS2 build, or
/// the self-test failed), TeleportToCrosshair uses the physics dash automatically (no race
/// JSON edit) and the query helpers below return
/// permissive answers instead of blocking, so ultimates that depend on them keep working in an
/// approximate form rather than dying outright after a CS2 update. The trade-off is that LOS-gated
/// skills can then see through walls and teleports skip hull validation until tracing is restored
/// (wcs_reload re-verifies). The self-test failure is logged as a warning, so the degraded state
/// is visible to the operator instead of silent.
/// </summary>
public sealed class TeleportService : ITeleportService
{
    internal PerformanceProfiler? Profiler { get; init; }

    private const float PlayerHalfWidth = 16.0f;
    private const float StandingHeight = 72.0f;
    private const float CrouchedHeight = 54.0f;
    private const float HullMargin = 2f;
    private const float MinTeleportDistance = 32.0f;
    private const float FloorSnapDistance = 96.0f;

    private readonly IWeaponService _weapons;
    private readonly Source2TraceEngine _tracer;
    private readonly Random _rng;
    private volatile bool _unloaded;
    internal Action<string>? LogRecovery { get; init; }
    internal Action<CCSPlayerController, string>? NotifyPlayer { get; init; }

    // Native pawn/player access; live adapter by default, faked in tests.
    internal SkillWorld World { get; init; } = SkillWorld.Live;

    public TeleportService(IWeaponService weapons, Source2TraceEngine tracer, Random rng)
    {
        _weapons = weapons;
        _tracer = tracer;
        _rng = rng;
    }

    public void MarkUnloaded()
    {
        _unloaded = true;
        ClearLandings();
    }

    internal static bool IsFiniteVec(Vector? v)
        => v != null && float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    internal static bool IsFiniteAngles(QAngle? a)
        => a != null && float.IsFinite(a.X) && float.IsFinite(a.Y) && float.IsFinite(a.Z);

    // --- Crosshair & Line-of-Sight Queries ---

    public Vector? GetCrosshairPoint(CCSPlayerController player, float maxDistance = 1500f)
    {
        if (!World.TryLivePawn(player, out var pawn)
            || !IsFiniteVec(World.Origin(pawn)) || !IsFiniteAngles(World.Angles(pawn)))
            return null;

        Vector3 eye = GetEyePosition(pawn);
        Vector3 dir = GetAimDirection(World.Angles(pawn));
        float dist = Math.Clamp(maxDistance, 32f, 3000f);
        Vector3 targetEnd = eye + dir * dist;

        if (_tracer.IsAvailable && _tracer.TryTraceLine(eye, targetEnd, pawn, out var hit))
        {
            if (hit.StartInSolid)
                return null;

            Vector3 pt = hit.DidHit ? hit.EndPos : targetEnd;
            return new Vector(pt.X, pt.Y, pt.Z);
        }

        // Fail-open fallback (see class summary): without the tracer we cannot know where the
        // ray would stop, so return the unobstructed end point. Callers that teleport to this
        // point still go through TeleportSafe / the dash fallback for actual movement.
        return new Vector(targetEnd.X, targetEnd.Y, targetEnd.Z);
    }

    public bool HasLineOfSight(CCSPlayerController viewer, Vector targetPoint)
    {
        if (!World.TryLivePawn(viewer, out var pawn)
            || !IsFiniteVec(World.Origin(pawn)) || !IsFiniteVec(targetPoint))
            return false;

        // Fail-open fallback (see class summary): no tracer means no LOS information.
        // Returning true keeps LOS-gated ultimates usable in degraded mode at the cost of
        // allowing them through walls until tracing is restored.
        if (!_tracer.IsAvailable)
            return true;

        Vector3 eye = GetEyePosition(pawn);
        Vector3 target = new(targetPoint.X, targetPoint.Y, targetPoint.Z);
        if (!_tracer.TryTraceLine(eye, target, pawn, out var hit))
            return true;

        if (hit.StartInSolid)
            return false;

        if (!hit.DidHit)
            return true;

        // Allow hit on the target player's own hull/hitbox within 48 units of their center
        return Vector3.Distance(hit.EndPos, target) <= 48f;
    }

    // --- Crosshair & Destination Teleportation ---

    public bool TeleportToCrosshair(CCSPlayerController player, float maxDistance = 1200f)
    {
        using var timing = Profiler?.Game("Teleport.Crosshair");
        if (!World.TryLivePawn(player, out var pawn)
            || !IsFiniteVec(World.Origin(pawn)) || !IsFiniteAngles(World.Angles(pawn)))
            return false;

        // Safe managed path when native physics tracing is disabled or unavailable (ZERO native calls)
        if (!_tracer.IsAvailable)
            return TeleportManagedFallback(player, pawn, maxDistance);

        Vector3 origin = ToVec3(World.Origin(pawn)!);
        Vector3 eye = GetEyePosition(pawn);
        Vector3 dir = GetAimDirection(World.Angles(pawn));
        float range = Math.Clamp(maxDistance, 64f, 2500f);
        Vector3 rayEnd = eye + dir * range;

        // Step 1: Raycast along EyeAngles against MASK_PLAYERSOLID (walls, clips, props, doors, players)
        if (!_tracer.TryTraceLine(eye, rayEnd, pawn, out var aimTrace))
        {
            // The tracer became unavailable during this attempt (probe failure /
            // revalidation started between the entry check and the trace): that
            // is a broken tracer, not an invalid destination, so use the same
            // physics dash as the unavailable-at-entry path. A trace that fails
            // while the tracer is still available stays an ordinary rejection.
            return !_tracer.IsAvailable
                ? TeleportManagedFallback(player, pawn, maxDistance)
                : false;
        }
        if (aimTrace.StartInSolid)
            return false; // Legitimately blocked origin: no dash.

        Vector3 aimPoint = aimTrace.DidHit ? aimTrace.EndPos : rayEnd;
        float aimDist = Vector3.Distance(eye, aimPoint);
        if (aimDist < 36f)
            return false; // Staring point-blank at a wall/prop: legitimately blocked, never dash.

        Vector3 hitNormal = aimTrace.DidHit && aimTrace.Normal.LengthSquared() > 0.01f
            ? Vector3.Normalize(aimTrace.Normal)
            : -dir;

        bool isCrouched = (World.FlagsOf(pawn) & (uint)PlayerFlags.FL_DUCKING) != 0;
        float hullHeight = isCrouched ? CrouchedHeight : StandingHeight;
        var hullMins = new Vector3(-PlayerHalfWidth, -PlayerHalfWidth, 0f);
        var hullMaxs = new Vector3(PlayerHalfWidth, PlayerHalfWidth, hullHeight);
        var (checkMins, checkMaxs) = PlacementBounds(hullHeight);

        // Step 2: Build prioritized candidate destinations near aimPoint (normal pullback + ray pullback + swept hull)
        var candidates = new List<Vector3>(24);

        // Primary candidate adjusted for surface normal so player bbox clears walls/ceilings/floors/props
        Vector3 primary = ComputeSurfaceAdjustedOrigin(aimPoint, hitNormal, aimTrace.DidHit, hullHeight);
        candidates.Add(primary);
        foreach (var direction in LateralDirections)
            candidates.Add(primary + direction * 4f + Vector3.UnitZ * 2f);

        // Also test slightly raised & normal-nudged variants (helps on stairs, curbs, crates, sloped roofs)
        candidates.Add(primary + new Vector3(0f, 0f, 18f));
        if (aimTrace.DidHit)
        {
            candidates.Add(primary + hitNormal * 12f);
            candidates.Add(primary + hitNormal * 24f + new Vector3(0f, 0f, 12f));
        }

        // Step backwards along the aim ray from aimPoint toward eye (handles tight corners & props)
        float[] pullbacks = { 24f, 48f, 72f, 104f, 144f, 192f };
        foreach (float back in pullbacks)
        {
            if (aimDist - back < 36f) break;
            Vector3 p = aimPoint - dir * back;
            // Convert from ray/eye height to approximate feet origin
            Vector3 feetGuess = new(p.X, p.Y, p.Z - (hitNormal.Z >= 0.7f ? 0f : hullHeight * 0.45f));
            candidates.Add(feetGuess);
            candidates.Add(new Vector3(p.X, p.Y, p.Z));
        }

        // Try each candidate: validate hull fit -> snap to ground -> verify line-of-sight (no wall phasing!)
        foreach (var rawCandidate in candidates)
        {
            if (TryResolveSafeLanding(rawCandidate, origin, eye, hullHeight, hullMins, hullMaxs, checkMins, checkMaxs, pawn, out var safePos))
            {
                MoveAndTrack(player, pawn, safePos, null, Vector.Zero);
                return true;
            }
        }

        // Step 3: Fallback swept player-hull trace directly from current position toward primary target
        // Slides cleanly up to the exact furthest solid surface the player's bbox can physically reach.
        Vector3 sweepStart = origin + new Vector3(0f, 0f, 4f);
        bool sweepOk = _tracer.TryTraceHull(sweepStart, primary, hullMins, hullMaxs, pawn, out var sweep);
        if (!sweepOk && !_tracer.IsAvailable)
        {
            // Tracer died mid-attempt: dash instead of reporting an ordinary
            // invalid destination. A sweep that merely hits a wall (DidHit)
            // never reaches this branch and never dashes.
            return TeleportManagedFallback(player, pawn, maxDistance);
        }
        if (sweepOk && !sweep.StartInSolid)
        {
            Vector3 sweptPos = sweep.EndPos;
            if (sweep.DidHit && sweep.Normal.LengthSquared() > 0.01f)
                sweptPos += Vector3.Normalize(sweep.Normal) * 2f;

            if (TryResolveSafeLanding(sweptPos, origin, eye, hullHeight, hullMins, hullMaxs, checkMins, checkMaxs, pawn, out var safeSwept))
            {
                MoveAndTrack(player, pawn, safeSwept, null, Vector.Zero);
                return true;
            }
        }

        return false;
    }

    public bool TeleportSafe(CCSPlayerController player, Vector destination, QAngle? angles = null, Vector? velocity = null, CCSPlayerPawn? vacatingPawn = null)
    {
        using var timing = Profiler?.Game("Teleport.Safe");
        if (!World.TryLivePawn(player, out var pawn)) return false;
        if (!IsFiniteVec(destination)) return false;

        Vector3 baseDest = new(destination.X, destination.Y, destination.Z + 4f);
        Vector3 dest = baseDest;
        if (_tracer.IsAvailable)
        {
            bool isCrouched = (World.FlagsOf(pawn) & (uint)PlayerFlags.FL_DUCKING) != 0;
            float hullHeight = isCrouched ? CrouchedHeight : StandingHeight;
            float centerZ = hullHeight * 0.5f;
            var (checkMins, checkMaxs) = PlacementBounds(hullHeight);

            // Probe a small spiral of vertical and horizontal nudges around destination to clear minor obstructions.
            Vector3[] offsets =
            [
                Vector3.Zero,
                .. LateralDirections.Select(direction => direction * 4f),
                new(0f, 0f, 12f),
                new(0f, 0f, 28f),
                new(24f, 0f, 8f),
                new(-24f, 0f, 8f),
                new(0f, 24f, 8f),
                new(0f, -24f, 8f),
                new(24f, 24f, 12f),
                new(-24f, -24f, 12f)
            ];

            // Only the first leg of a swap has an occupant about to vacate the destination.
            var ignored = vacatingPawn ?? pawn;
            Vector3 baseCenter = baseDest + new Vector3(0f, 0f, centerZ);
            bool foundClear = false;
            foreach (var off in offsets)
            {
                Vector3 test = baseDest + off;
                if (!IsHullClear(test, checkMins, checkMaxs, ignored))
                    continue;

                // For shifted candidates, ensure there is no wall/door/clip between destination and shifted spot
                if (off != Vector3.Zero)
                {
                    Vector3 testCenter = test + new Vector3(0f, 0f, centerZ);
                    if (!_tracer.TryTraceLine(baseCenter, testCenter, ignored, out var los) || los.DidHit)
                        continue;
                }

                dest = test;
                foundClear = true;
                break;
            }

            if (!foundClear)
                return false;
        }
        // Without the tracer the hull validation above is skipped entirely (fail-open, see class
        // summary): the destination is trusted as given so swap/respawn-style ultimates keep
        // working in degraded mode. Destinations come from player positions, spawns or snapshots,
        // so they were standable spots when recorded.

        MoveAndTrack(player, pawn, dest, angles, velocity ?? Vector.Zero);
        return true;
    }

    // --- Respawn & Team Spawn Selection ---

    public bool RespawnPlayer(CCSPlayerController player, Vector? atOrigin = null, IEnumerable<string>? restoreWeapons = null)
    {
        if (_unloaded) return false;
        if (player == null || !World.EntityValid(player) || !World.Connected(player)) return false;
        if (World.Team(player) != CsTeam.Terrorist && World.Team(player) != CsTeam.CounterTerrorist) return false;

        int slot = World.Slot(player);
        ulong steamId = World.SteamId(player);
        bool isBot = World.IsBot(player);
        CsTeam expectedTeam = World.Team(player);
        var weaponCopy = restoreWeapons?.ToList();
        var originCopy = atOrigin != null && IsFiniteVec(atOrigin)
            ? new Vector(atOrigin.X, atOrigin.Y, atOrigin.Z)
            : null;

        World.Respawn(player);

        // Defer relocation and weapon restoration by one frame so the newly respawned pawn is fully initialized.
        World.NextFrame(() =>
        {
            if (_unloaded) return;
            var p = World.Find(slot);
            if (!World.TryLivePawn(p, out _)) return;
            if (!World.Connected(p!) || World.IsBot(p!) != isBot) return;
            if (!isBot && World.SteamId(p!) != steamId) return;
            if (World.Team(p!) != expectedTeam) return;

            // Leave player safely at team spawn if death origin is obstructed (never force-embed into solid geometry)
            if (originCopy != null)
            {
                TeleportSafe(p, originCopy, null, Vector.Zero);
            }

            if (weaponCopy != null && weaponCopy.Count > 0)
            {
                // Grant missing saved weapons without stripping race-granted spawn weapons
                var currentOwned = new HashSet<string>(_weapons.SnapshotWeapons(p), StringComparer.OrdinalIgnoreCase);
                foreach (var w in weaponCopy)
                {
                    var norm = _weapons.NormalizeWeaponName(w);
                    if (string.IsNullOrEmpty(norm) || WeaponService.IsKnifeName(norm) || norm == "weapon_c4")
                        continue;
                    if (!currentOwned.Contains(norm) && _weapons.IsWeaponAllowed(p, norm))
                    {
                        _weapons.GiveWeapon(p, norm);
                        currentOwned.Add(norm);
                    }
                }
            }
        });

        return true;
    }

    public Vector? GetRandomTeamSpawn(CsTeam team)
    {
        var spawns = World.SpawnOrigins(team);
        if (spawns.Count == 0) return null;
        var pick = spawns[_rng.Next(spawns.Count)];
        return new Vector(pick.X, pick.Y, pick.Z + 10f);
    }

    // --- Hull Validation, Geometry Math & Managed Fallback ---

    private bool TryResolveSafeLanding(
        Vector3 candidate,
        Vector3 startOrigin,
        Vector3 startEye,
        float hullHeight,
        Vector3 hullMins,
        Vector3 hullMaxs,
        Vector3 checkMins,
        Vector3 checkMaxs,
        CCSPlayerPawn pawn,
        out Vector3 resolved)
    {
        resolved = candidate;

        // 1. Check the candidate hull is completely free of walls, props, doors, and players
        if (!IsHullClear(candidate, checkMins, checkMaxs, pawn))
            return false;

        // 2. Snap down gently onto a floor if one exists within FloorSnapDistance below
        Vector3 downEnd = candidate - new Vector3(0f, 0f, FloorSnapDistance);
        if (!_tracer.TryTraceHull(candidate, downEnd, hullMins, hullMaxs, pawn, out var floorTrace)
            || floorTrace.StartInSolid) return false;
        if (floorTrace.DidHit
            && floorTrace.Normal.Z >= 0.65f)
        {
            Vector3 snapped = new(floorTrace.EndPos.X, floorTrace.EndPos.Y, floorTrace.EndPos.Z + 1.0f);
            if (IsHullClear(snapped, checkMins, checkMaxs, pawn))
                resolved = snapped;
        }

        // 3. Enforce minimum travel distance so we don't burn cooldown for a 0-distance teleport
        if (Vector3.Distance(resolved, startOrigin) < MinTeleportDistance)
            return false;

        // 4. Verify clear line-of-sight from player's eyes to landing center (prevents phasing through thin walls/doors)
        Vector3 landingCenter = resolved + new Vector3(0f, 0f, hullHeight * 0.55f);
        if (_tracer.TryTraceLine(startEye, landingCenter, pawn, out var losTrace))
        {
            if (losTrace.StartInSolid || losTrace.DidHit)
                return false;
        }
        else
        {
            return false;
        }

        // 5. Also verify clear line-of-sight to landing head so player can't clip above a low ceiling/vent
        Vector3 landingHead = resolved + new Vector3(0f, 0f, hullHeight - 4f);
        if (!_tracer.TryTraceLine(landingCenter, landingHead, pawn, out var headTrace)
            || headTrace.DidHit)
        {
            return false;
        }

        return true;
    }

    private static (Vector3 Mins, Vector3 Maxs) PlacementBounds(float height)
    {
        const float width = PlayerHalfWidth + HullMargin;
        return (new(-width, -width, 0), new(width, width, height + HullMargin));
    }

    private static readonly Vector3[] LateralDirections =
    [
        Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY,
        Vector3.Normalize(new(1, 1, 0)), Vector3.Normalize(new(-1, 1, 0)),
        Vector3.Normalize(new(1, -1, 0)), Vector3.Normalize(new(-1, -1, 0))
    ];

    // CS2 runs at 64 ticks/s. Only sample input during the first second after a move.
    private const int WatchTicks = 64;
    private const int StalledTicks = 12;
    private static readonly float[] RecoveryDistances = [4, 8, 12, 16, 24];

    private sealed record Landing(uint Pawn, int Tick, Vector3 Start, Vector3 Target)
    {
        public int InputTicks;
        public Vector3 InputOrigin;
        public bool TriedStallCorrection;
    }
    private readonly Dictionary<int, Landing> _landings = new();

    internal void ClearLandings() => _landings.Clear();
    internal void ForgetLanding(int slot) => _landings.Remove(slot);

    private void MoveAndTrack(CCSPlayerController player, CCSPlayerPawn pawn, Vector3 target,
        QAngle? angles, Vector velocity)
    {
        int slot = World.Slot(player);
        ForgetLanding(slot);
        if (!_unloaded && _tracer.IsAvailable && World.HasPawnHandle(player, out uint raw)
            && World.Origin(pawn) is { } start && IsFiniteVec(start))
            _landings[slot] = new(raw, World.TickCount, ToVec3(start), target);

        World.Move(pawn, new Vector(target.X, target.Y, target.Z), angles, velocity);
    }

    internal void CheckLandings()
    {
        if (_landings.Count == 0) return;
        using var timing = Profiler?.Game("Teleport.CheckLandings");
        if (_unloaded || !_tracer.IsAvailable)
        {
            ClearLandings();
            return;
        }

        int now = World.TickCount;
        // A move may synchronously trigger another teleport. Never act on a superseded landing.
        foreach (var (slot, landing) in _landings.ToArray())
        {
            if (!_landings.TryGetValue(slot, out var active) || !ReferenceEquals(active, landing)) continue;
            int age = unchecked(now - landing.Tick);
            if (age >= WatchTicks || age < 0) ForgetLanding(slot);
            if (age <= 0 || age > WatchTicks) continue;

            var player = World.Find(slot);
            if (!World.TryLivePawn(player, out var pawn) || !World.HasPawnHandle(player!, out uint raw)
                || raw != landing.Pawn || World.Origin(pawn) is not { } pos || !IsFiniteVec(pos))
            {
                ForgetLanding(slot);
                continue;
            }

            var here = ToVec3(pos);
            var delta = here - landing.Target;
            if (delta.X * delta.X + delta.Y * delta.Y > 16f * 16f || Math.Abs(delta.Z) > 24f)
            {
                ForgetLanding(slot);
                continue;
            }

            uint flags = World.FlagsOf(pawn);
            if (World.MoveTypeOf(pawn) != MoveType_t.MOVETYPE_WALK
                || (flags & (uint)PlayerFlags.FL_FROZEN) != 0 || World.VelocityModifierOf(pawn) <= 0f)
            {
                ForgetLanding(slot);
                continue;
            }

            // Ignore settling onto the floor. Once walking has taken the player away
            // from the landing, a later collision belongs to normal movement.
            if (age > 6 && delta.X * delta.X + delta.Y * delta.Y > 4f * 4f)
            {
                ForgetLanding(slot);
                continue;
            }

            bool stalled = HasStalledInput(landing, here, pawn);
            if (!stalled && age is not (1 or 3 or 6)) continue;

            float height = (flags & (uint)PlayerFlags.FL_DUCKING) != 0 ? CrouchedHeight : StandingHeight;
            var mins = new Vector3(-PlayerHalfWidth, -PlayerHalfWidth, 0);
            var maxs = new Vector3(PlayerHalfWidth, PlayerHalfWidth, height);
            if (!_tracer.TryTraceHull(here, here + Vector3.UnitZ * 0.25f, mins, maxs, pawn, out var hit))
                continue;

            if (!hit.StartInSolid && (!stalled || !AllExitsBlocked(pawn, here, mins, maxs))) continue;

            using var recoveryTiming = Profiler?.Game("Teleport.Recovery");
            void Report(string outcome, Vector3 destination) => LogRecovery?.Invoke(
                $"slot={slot} tick=+{age} startSolid={hit.StartInSolid} stalled={stalled} " +
                $"from={here} action={outcome} to={destination}");

            // One movement-based rescue per teleport. Repeated blockage must not
            // let a player chain small teleports by holding a movement key.
            if (!landing.TriedStallCorrection && TryNudge(pawn, here, height, out var corrected))
            {
                if (age < WatchTicks) _landings[slot] = landing with
                {
                    Target = corrected, InputTicks = 0, TriedStallCorrection = stalled
                };
                World.Move(pawn, new Vector(corrected.X, corrected.Y, corrected.Z), null, Vector.Zero);
                Report("nudge", corrected);
            }
            else if (_tracer.IsAvailable && IsHullClear(landing.Start, mins, maxs, pawn))
            {
                ForgetLanding(slot);
                var start = landing.Start;
                World.Move(pawn, new Vector(start.X, start.Y, start.Z), null, Vector.Zero);
                Report("rollback", start);
                NotifyPlayer?.Invoke(player!, "Teleport failed — landing blocked. Returned to your starting position.");
            }
            else if (age >= 6)
            {
                ForgetLanding(slot);
                Report("blocked", here);
                NotifyPlayer?.Invoke(player!, "Teleport failed — landing blocked. No safe return position found.");
            }
        }
    }

    private bool HasStalledInput(Landing landing, Vector3 here, CCSPlayerPawn pawn)
    {
        var buttons = (PlayerButtons)(World.MovementButtonState(pawn) ?? 0UL);
        bool forward = (buttons & PlayerButtons.Forward) != 0;
        bool back = (buttons & PlayerButtons.Back) != 0;
        bool left = (buttons & PlayerButtons.Moveleft) != 0;
        bool right = (buttons & PlayerButtons.Moveright) != 0;
        if (forward == back && left == right)
        {
            landing.InputTicks = 0;
            return false;
        }

        if (landing.InputTicks == 0 || Vector3.DistanceSquared(here, landing.InputOrigin) > 0.25f)
        {
            landing.InputOrigin = here;
            landing.InputTicks = 0;
        }
        if (++landing.InputTicks < StalledTicks) return false;
        landing.InputTicks = 0;
        return true;
    }

    private bool AllExitsBlocked(CCSPlayerPawn pawn, Vector3 here, Vector3 mins, Vector3 maxs)
    {
        // Use the physical hull, not the padded placement bounds. A failed trace
        // is inconclusive, and even one direction with room rules out a trap.
        foreach (var direction in LateralDirections)
        {
            if (!_tracer.TryTraceHull(here, here + direction * 4f, mins, maxs, pawn, out var path)
                || (!path.StartInSolid && path.Fraction >= 0.25f))
                return false;
        }
        return true;
    }

    private bool TryNudge(CCSPlayerPawn pawn, Vector3 here, float height, out Vector3 corrected)
    {
        var (mins, maxs) = PlacementBounds(height);
        var center = Vector3.UnitZ * (height * 0.5f);
        foreach (float distance in RecoveryDistances)
        {
            for (int i = 0; i <= LateralDirections.Length; i++)
            {
                var offset = i == LateralDirections.Length ? Vector3.UnitZ * distance : LateralDirections[i] * distance + Vector3.UnitZ;
                var candidate = here + offset;
                if (!IsHullClear(candidate, mins, maxs, pawn)) continue;
                if (!_tracer.TryTraceLine(here + center, candidate + center, pawn, out var line)
                    || line.DidHit) continue;
                corrected = candidate;
                return true;
            }
        }

        corrected = default;
        return false;
    }

    private bool IsHullClear(Vector3 feetOrigin, Vector3 mins, Vector3 maxs, CCSPlayerPawn pawn)
    {
        // Trace a tiny vertical epsilon so Source 2 evaluates both static & dynamic overlaps at feetOrigin
        Vector3 tinyEnd = feetOrigin + new Vector3(0f, 0f, 0.25f);
        if (!_tracer.TryTraceHull(feetOrigin, tinyEnd, mins, maxs, pawn, out var check))
            return false;

        return !check.StartInSolid && !check.DidHit;
    }

    internal static Vector3 ComputeSurfaceAdjustedOrigin(Vector3 hitPoint, Vector3 normal, bool didHit, float hullHeight)
    {
        if (!didHit)
            return hitPoint - new Vector3(0f, 0f, hullHeight * 0.5f);

        // Floor or walkable ramp
        if (normal.Z >= 0.7f)
            return hitPoint + new Vector3(0f, 0f, 2.0f);

        // Ceiling / underside of overhang
        if (normal.Z <= -0.7f)
            return hitPoint - new Vector3(0f, 0f, hullHeight + 4.0f);

        // Vertical wall or prop side: push out horizontally by player radius + clearance margin
        float xyLen = MathF.Sqrt(normal.X * normal.X + normal.Y * normal.Y);
        Vector3 horizNormal = xyLen > 0.01f
            ? new Vector3(normal.X / xyLen, normal.Y / xyLen, 0f)
            : new Vector3(normal.X, normal.Y, 0f);

        // Project the axis-aligned square onto the wall normal (a diagonal needs more space).
        float extent = PlayerHalfWidth * (MathF.Abs(horizNormal.X) + MathF.Abs(horizNormal.Y));
        return hitPoint + horizNormal * (extent + 6.0f) - new Vector3(0f, 0f, hullHeight * 0.45f);
    }

    // Returns eye position in world space, falling back to standard Source 2 crouch/stand eye heights if ViewOffset is unset.
    private Vector3 GetEyePosition(CCSPlayerPawn pawn)
    {
        var origin = World.Origin(pawn)!;
        float viewZ = World.ViewOffsetZ(pawn);
        if (!float.IsFinite(viewZ) || viewZ < 10f)
            viewZ = (World.FlagsOf(pawn) & (uint)PlayerFlags.FL_DUCKING) != 0 ? 46f : 64f;

        return new Vector3(origin.X, origin.Y, origin.Z + viewZ);
    }

    // Converts Source engine Euler angles (pitch down = +X, yaw CCW = +Y) into a unit forward vector.
    internal static Vector3 GetAimDirection(QAngle angles)
    {
        float pitchRad = angles.X * (MathF.PI / 180f);
        float yawRad = angles.Y * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitchRad);

        return Vector3.Normalize(new Vector3(
            cosPitch * MathF.Cos(yawRad),
            cosPitch * MathF.Sin(yawRad),
            -MathF.Sin(pitchRad)));
    }

    private bool TeleportManagedFallback(CCSPlayerController player, CCSPlayerPawn pawn, float maxDistance)
    {
        // Physics-based Dash-Teleport fallback (zero native pointers, 100% wall/floor/ceiling-safe):
        // Launches the player along their aim vector using CS2's native movement physics so they can never clip into geometry.
        var eyeAngles = World.Angles(pawn);
        if (!IsFiniteAngles(eyeAngles))
            return false;

        Vector3 dir = GetAimDirection(eyeAngles);
        float force = Math.Clamp(maxDistance * 0.85f, 700f, 1400f);
        const float zBoost = 150f;

        float currentVelZ = World.Velocity(pawn)?.Z ?? 0f;
        var launchVel = new Vector(
            dir.X * force,
            dir.Y * force,
            MathF.Max(currentVelZ, dir.Z * force + zBoost));

        ForgetLanding(World.Slot(player));
        World.Move(pawn, null, null, launchVel);
        return true;
    }

    private static Vector3 ToVec3(Vector v) => new(v.X, v.Y, v.Z);
}
