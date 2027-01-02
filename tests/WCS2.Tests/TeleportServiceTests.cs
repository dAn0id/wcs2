using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using Xunit;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace WCS2.Tests;

// TeleportService driven by a scripted tracer and FakeSkillWorld. The
// fail-open degraded mode (H13) is asserted as-is: without a tracer, LOS
// answers true, crosshair returns the unobstructed end point and
// TeleportSafe trusts the destination.
public sealed class TeleportServiceTests
{
    private sealed class FakeTracer : Source2TraceEngine
    {
        public bool Available;
        public CCSPlayerPawn? HullIgnore, LineIgnore;
        public Func<Vector3, Vector3, (bool Ok, TraceHitResult Hit)> LineHandler =
            (_, _) => (true, new TraceHitResult { Fraction = 1f });
        public Func<Vector3, Vector3, Vector3, Vector3, (bool Ok, TraceHitResult Hit)> HullHandler =
            (_, _, _, _) => (true, new TraceHitResult { Fraction = 1f });
        public readonly List<(Vector3 Start, Vector3 End)> LineCalls = [];
        public readonly List<(Vector3 Start, Vector3 End, Vector3 Mins, Vector3 Maxs)> HullCalls = [];

        public FakeTracer() : base(NullLogger.Instance) { }
        public override bool IsAvailable => Available;
        public override bool TryTraceLine(Vector3 start, Vector3 end, CCSPlayerPawn? ignorePawn,
            out TraceHitResult result, Cs2InteractionLayers mask = Cs2InteractionLayers.MaskPlayerSolid)
        {
            LineIgnore = ignorePawn;
            LineCalls.Add((start, end));
            (bool ok, result) = LineHandler(start, end);
            return ok;
        }
        public override bool TryTraceHull(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
            CCSPlayerPawn? ignorePawn, out TraceHitResult result,
            Cs2InteractionLayers mask = Cs2InteractionLayers.MaskPlayerSolid)
        {
            HullIgnore = ignorePawn;
            HullCalls.Add((start, end, mins, maxs));
            (bool ok, result) = HullHandler(start, end, mins, maxs);
            return ok;
        }
    }

    private sealed class FakeWeapons : IWeaponService
    {
        public List<string> Owned = [];
        public readonly List<string> Given = [];
        public readonly HashSet<string> Disallowed = new(StringComparer.OrdinalIgnoreCase);
        public string NormalizeWeaponName(string weaponName) =>
            string.IsNullOrWhiteSpace(weaponName) ? "" :
            weaponName.StartsWith("weapon_") ? weaponName : "weapon_" + weaponName.Trim().ToLowerInvariant();
        public void GiveWeapon(CCSPlayerController player, string weaponName, bool keepActiveWeapon = false) => Given.Add(weaponName);
        public bool IsWeaponAllowed(CCSPlayerController player, string weaponName) => !Disallowed.Contains(weaponName);
        public List<string> SnapshotWeapons(CCSPlayerController player) => [.. Owned];
        public void StripWeapons(CCSPlayerController player, bool keepKnife = true, bool keepC4 = true) { }
        public void StripSlotWeapons(CCSPlayerController player, bool stripPrimary, bool stripSecondary) { }
        public void DropWeapon(CCSPlayerController player, bool primaryOnly = false) { }
        public void RestrictAllExcept(CCSPlayerController player, IEnumerable<string> allowedWeapons) { }
        public void RestrictWeapons(CCSPlayerController player, IEnumerable<string> restrictedWeapons) { }
        public void UnrestrictWeapon(CCSPlayerController player, string weaponName) { }
        public void ClearRestrictions(CCSPlayerController player) { }
        public void SetClipAndAmmo(CCSPlayerController player, string slotOrWeapon, int? clip = null, int? reserve = null) { }
        public void ApplyClipMultiplier(CCSPlayerController player, string slotOrWeapon, float multiplier) { }
        public void RestoreWeapons(CCSPlayerController player, IEnumerable<string> weapons) { }
    }

    private readonly FakeSkillWorld world = new();
    private readonly FakeTracer tracer = new();
    private readonly FakeWeapons weapons = new();
    private readonly TeleportService teleport;
    private readonly List<string> recoveries = [];

    public TeleportServiceTests()
    {
        world.OriginValue = new Vector(0, 0, 0);
        world.AnglesValue = new QAngle(0, 0, 0); // looking +X
        teleport = new TeleportService(weapons, tracer, new Random(1)) { World = world, NotifyPlayer = world.PrintToChat, LogRecovery = recoveries.Add };
    }

    private static TraceHitResult Hit(Vector3 end, float fraction = 0.5f, Vector3 normal = default, bool solid = false) =>
        new() { EndPos = end, Fraction = fraction, Normal = normal, StartInSolid = solid };

    [Fact]
    public void CrosshairPoint_TracerHitMissSolidAndFailOpen()
    {
        tracer.Available = true;
        tracer.LineHandler = (_, _) => (true, Hit(new Vector3(500, 0, 64)));
        var point = teleport.GetCrosshairPoint(world.Owner);
        Assert.Equal(500f, point!.X, 3);

        tracer.LineHandler = (_, end) => (true, Hit(end, fraction: 1f));
        point = teleport.GetCrosshairPoint(world.Owner, maxDistance: 100f);
        Assert.Equal(100f, point!.X, 3); // unobstructed end at clamped range
        Assert.Equal(64f, point.Z, 3); // eye height

        tracer.LineHandler = (_, _) => (true, Hit(Vector3.Zero, solid: true));
        Assert.Null(teleport.GetCrosshairPoint(world.Owner));

        // H13 fail-open: no tracer -> unobstructed end point, distance clamped.
        tracer.Available = false;
        point = teleport.GetCrosshairPoint(world.Owner, maxDistance: 99999f);
        Assert.Equal(3000f, point!.X, 3);
        point = teleport.GetCrosshairPoint(world.Owner, maxDistance: 1f);
        Assert.Equal(32f, point!.X, 3);

        // Eye-height fallback when ViewOffset is unset: stand 64 / crouch 46.
        world.ViewOffsetZValue = 0f;
        Assert.Equal(64f, teleport.GetCrosshairPoint(world.Owner)!.Z, 3);
        world.FlagsValue = (uint)PlayerFlags.FL_DUCKING;
        Assert.Equal(46f, teleport.GetCrosshairPoint(world.Owner)!.Z, 3);
        world.FlagsValue = 0;

        world.OriginValue = new Vector(float.NaN, 0, 0);
        Assert.Null(teleport.GetCrosshairPoint(world.Owner));
        world.OriginValue = new Vector(0, 0, 0);
        world.AnglesValue = new QAngle(float.NaN, 0, 0);
        Assert.Null(teleport.GetCrosshairPoint(world.Owner));
        Assert.Null(teleport.GetCrosshairPoint(world.Stranger));
    }

    [Fact]
    public void LineOfSight_FailOpenAndHitDistanceRules()
    {
        var target = new Vector(500, 0, 64);
        // H13 fail-open without tracer.
        Assert.True(teleport.HasLineOfSight(world.Owner, target));
        tracer.Available = true;
        // Trace call failure is also fail-open.
        tracer.LineHandler = (_, _) => (false, default);
        Assert.True(teleport.HasLineOfSight(world.Owner, target));
        // Starting in solid blocks.
        tracer.LineHandler = (_, _) => (true, Hit(Vector3.Zero, solid: true));
        Assert.False(teleport.HasLineOfSight(world.Owner, target));
        // Clear ray.
        tracer.LineHandler = (_, end) => (true, Hit(end, fraction: 1f));
        Assert.True(teleport.HasLineOfSight(world.Owner, target));
        // Hit on the target's own hull (within 48u of center) still counts.
        tracer.LineHandler = (_, _) => (true, Hit(new Vector3(470, 0, 64), fraction: 0.94f));
        Assert.True(teleport.HasLineOfSight(world.Owner, target));
        // Wall well before the target blocks.
        tracer.LineHandler = (_, _) => (true, Hit(new Vector3(200, 0, 64), fraction: 0.4f));
        Assert.False(teleport.HasLineOfSight(world.Owner, target));

        Assert.False(teleport.HasLineOfSight(world.Owner, new Vector(float.NaN, 0, 0)));
        Assert.False(teleport.HasLineOfSight(world.Stranger, target));
    }

    // Human Alliance teleport in every tracer state (engine tests pin which
    // states map to IsAvailable): verified/revalidated -> normal teleport;
    // revalidation-pending, probe-failed, unresolved, disabled -> dash.
    [Theory]
    [InlineData(true)]   // verified build / unknown build after probe passed
    [InlineData(false)]  // pending probe / failed probe / unresolved / disabled
    public void HumanAllianceTeleport_NormalWhenAvailable_DashWhenDegraded(bool available)
    {
        tracer.Available = available;
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));
        tracer.HullHandler = (start, end, _, _) => end.Z < start.Z - 50f
            ? (true, Hit(new Vector3(start.X, start.Y, 0), fraction: 0.1f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));

        Assert.True(teleport.TeleportToCrosshair(world.Owner, maxDistance: 1200f));
        var move = Assert.Single(world.Moves);
        if (available)
        {
            Assert.Equal(400f, move.Dest!.X, 3); // normal point-to-point teleport
            Assert.Equal(0f, move.Vel.X, 3);
        }
        else
        {
            Assert.Null(move.Dest); // automatic physics dash, no race JSON edit
            Assert.Equal(1020f, move.Vel.X, 3);
        }
    }

    [Fact]
    public void TeleportToCrosshair_FloorHitSnapsToGround()
    {
        tracer.Available = true;
        // Aim ray hits the floor 400u ahead; LOS/head rays are clear.
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));
        // Hull: clearance checks pass; the downward snap finds the floor.
        tracer.HullHandler = (start, end, _, _) => end.Z < start.Z - 50f
            ? (true, Hit(new Vector3(start.X, start.Y, 0), fraction: 0.1f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));

        Assert.True(teleport.TeleportToCrosshair(world.Owner));
        var move = Assert.Single(world.Moves);
        Assert.Equal(400f, move.Dest!.X, 3);
        Assert.Equal(1f, move.Dest.Z, 3); // snapped onto floor + 1
        Assert.Equal(0f, move.Vel.Z, 3);
    }

    [Fact]
    public void TeleportToCrosshair_WallHitPullsBackAndCrouchHull()
    {
        tracer.Available = true;
        world.FlagsValue = (uint)PlayerFlags.FL_DUCKING;
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 46), fraction: 0.4f, normal: -Vector3.UnitX))
            : (true, Hit(end, fraction: 1f));
        tracer.HullHandler = (start, end, _, _) => (true, Hit(end, fraction: 1f));

        Assert.True(teleport.TeleportToCrosshair(world.Owner));
        var move = Assert.Single(world.Moves);
        Assert.Equal(400f - 22f, move.Dest!.X, 3); // half width + 6 clearance
        // Crouched hull height used for clearance checks (maxs z = 54 + margin).
        Assert.Contains(tracer.HullCalls, c => Math.Abs(c.Maxs.Z - 56f) < 0.01f);
    }

    [Fact]
    public void TeleportToCrosshair_Rejections()
    {
        tracer.Available = true;
        // Aim trace fails / starts in solid / point-blank wall.
        tracer.LineHandler = (_, _) => (false, default);
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        tracer.LineHandler = (_, _) => (true, Hit(Vector3.Zero, solid: true));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        tracer.LineHandler = (_, _) => (true, Hit(new Vector3(20, 0, 64), fraction: 0.02f, normal: -Vector3.UnitX));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);

        // Every candidate hull-blocked and the swept hull also starts in solid.
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));
        tracer.HullHandler = (start, end, _, _) => (true, Hit(start, fraction: 0f, solid: true));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void TeleportToCrosshair_LosAndHeadChecksRejectCandidates()
    {
        tracer.Available = true;
        // Aim hits floor; every later line (LOS to landing) is blocked mid-way.
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(Vector3.Lerp(start, end, 0.5f), fraction: 0.5f));
        tracer.HullHandler = (start, end, _, _) => (true, Hit(end, fraction: 1f));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);

        // LOS clear but the head-clearance ray hits: also rejected.
        tracer.LineCalls.Clear();
        tracer.LineHandler = (start, end) =>
        {
            if (tracer.LineCalls.Count == 1)
                return (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ));
            // Head ray is the short vertical one.
            bool headRay = Math.Abs(end.X - start.X) < 0.01f && end.Z > start.Z;
            return headRay
                ? (true, Hit(end, fraction: 0.5f))
                : (true, Hit(end, fraction: 1f));
        };
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void TeleportToCrosshair_SweptHullFallbackAndMinDistance()
    {
        tracer.Available = true;
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));
        // Candidates are hull-blocked except the swept landing spot at x=200;
        // the long horizontal sweep trace lands there.
        tracer.HullHandler = (start, end, _, _) =>
        {
            bool sweep = end.X - start.X > 100f;
            if (sweep)
                return (true, Hit(new Vector3(200, 0, 4), fraction: 0.5f, normal: -Vector3.UnitX));
            bool clear = Math.Abs(start.X - 198f) < 1f; // swept pos + normal*2
            return clear
                ? (true, Hit(end, fraction: 1f))
                : (true, Hit(start, fraction: 0f, solid: true));
        };
        Assert.True(teleport.TeleportToCrosshair(world.Owner));
        Assert.Equal(198f, Assert.Single(world.Moves).Dest!.X, 3);

        // Swept landing too close to the origin: min-distance rejects it.
        world.Moves.Clear();
        tracer.LineCalls.Clear();
        tracer.HullHandler = (start, end, _, _) =>
        {
            bool sweep = end.X - start.X > 100f;
            if (sweep)
                return (true, Hit(new Vector3(10, 0, 4), fraction: 0.05f, normal: -Vector3.UnitX));
            bool clear = Math.Abs(start.X - 8f) < 1f;
            return clear
                ? (true, Hit(end, fraction: 1f))
                : (true, Hit(start, fraction: 0f, solid: true));
        };
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void TeleportToCrosshair_ManagedDashFallbackWithoutTracer()
    {
        // H13 degraded mode: physics dash along the aim vector, force clamped.
        world.VelocityValue = new Vector(0, 0, 0);
        Assert.True(teleport.TeleportToCrosshair(world.Owner, maxDistance: 1200f));
        var move = Assert.Single(world.Moves);
        Assert.Null(move.Dest);
        Assert.Equal(1020f, move.Vel.X, 3); // 1200 * 0.85
        Assert.Equal(150f, move.Vel.Z, 3); // z boost

        // Existing upward velocity is preserved; force clamps at 1400.
        world.VelocityValue = new Vector(0, 0, 900);
        Assert.True(teleport.TeleportToCrosshair(world.Owner, maxDistance: 99999f));
        Assert.Equal(1400f, world.Moves[^1].Vel.X, 3);
        Assert.Equal(900f, world.Moves[^1].Vel.Z, 3);

        Assert.False(teleport.TeleportToCrosshair(world.Stranger));
    }

    [Fact]
    public void Swap_IgnoresOnlyDepartingPawnAndStillRejectsSolidGeometry()
    {
        var other = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CCSPlayerPawn)) as CCSPlayerPawn;
        var dest = new Vector(100, 200, 300);
        tracer.Available = true;
        tracer.HullHandler = (start, end, _, _) =>
            ReferenceEquals(tracer.HullIgnore, other) && start.X != dest.X
                ? (true, Hit(end, fraction: 1f))
                : (true, Hit(start, fraction: 0f, solid: true));
        Assert.False(teleport.TeleportSafe(world.Owner, dest));
        Assert.True(teleport.TeleportSafe(world.Owner, dest, vacatingPawn: other));
        Assert.Same(other, tracer.LineIgnore);
        tracer.HullHandler = (start, _, _, _) => (true, Hit(start, fraction: 0f, solid: true));
        Assert.False(teleport.TeleportSafe(world.Owner, dest, vacatingPawn: other));
        Assert.Single(world.Moves);
    }

    [Fact]
    public void TeleportSafe_FailOpenAndHullValidatedPaths()
    {
        var dest = new Vector(100, 200, 300);
        // No tracer: destination trusted (+4z), angles/velocity passed through.
        Assert.True(teleport.TeleportSafe(world.Owner, dest, new QAngle(1, 2, 3), new Vector(5, 6, 7)));
        var move = Assert.Single(world.Moves);
        Assert.Equal(304f, move.Dest!.Z, 3);
        Assert.Equal(7f, move.Vel.Z, 3);

        tracer.Available = true;
        tracer.HullHandler = (start, end, _, _) => (true, Hit(end, fraction: 1f));
        Assert.True(teleport.TeleportSafe(world.Owner, dest));
        Assert.Equal(304f, world.Moves[^1].Dest!.Z, 3);

        // Base spot blocked, first raised spot clear but LOS to it blocked,
        // second raised spot clear with clear LOS.
        tracer.HullHandler = (start, end, _, _) => start.Z >= 332f
            ? (true, Hit(end, fraction: 1f))
            : (true, Hit(start, fraction: 0f, solid: true));
        tracer.LineHandler = (start, end) => end.Z > 360f
            ? (true, Hit(end, fraction: 1f))
            : (true, Hit(end, fraction: 0.5f));
        Assert.True(teleport.TeleportSafe(world.Owner, dest));
        Assert.Equal(332f, world.Moves[^1].Dest!.Z, 3); // +28 offset

        // Everything blocked: no teleport.
        tracer.HullHandler = (start, end, _, _) => (true, Hit(start, fraction: 0f, solid: true));
        int moves = world.Moves.Count;
        Assert.False(teleport.TeleportSafe(world.Owner, dest));
        Assert.Equal(moves, world.Moves.Count);

        Assert.False(teleport.TeleportSafe(world.Owner, new Vector(float.NaN, 0, 0)));
        Assert.False(teleport.TeleportSafe(world.Stranger, dest));
    }

    [Fact]
    public void Respawn_GuardsDeferredRelocationAndWeaponRestore()
    {
        Assert.False(teleport.RespawnPlayer(world.Stranger)); // spectator + not connected
        world.ConnectedSet.Remove(world.Owner);
        Assert.False(teleport.RespawnPlayer(world.Owner));
        world.ConnectedSet.Add(world.Owner);

        weapons.Owned = ["weapon_ak47"];
        weapons.Disallowed.Add("weapon_awp");
        Assert.True(teleport.RespawnPlayer(world.Owner, new Vector(50, 60, 70),
            ["ak47", "deagle", "knife", "c4", "awp", "  "]));
        Assert.Equal([world.Owner], world.Respawned);
        Assert.Empty(world.Moves); // deferred to next frame
        world.RunNextFrameCallbacks();
        Assert.Equal(74f, Assert.Single(world.Moves).Dest!.Z, 3);
        Assert.Equal(["weapon_deagle"], weapons.Given); // owned/knife/c4/disallowed/blank skipped

        // Slot reused by another SteamID before the frame runs: no relocation.
        world.Moves.Clear();
        weapons.Given.Clear();
        Assert.True(teleport.RespawnPlayer(world.Owner, new Vector(1, 2, 3), ["deagle"]));
        world.Steam[1] = 999;
        world.RunNextFrameCallbacks();
        Assert.Empty(world.Moves);
        Assert.Empty(weapons.Given);
        world.Steam[1] = 101;

        // Team changed / died again before the frame: also skipped.
        Assert.True(teleport.RespawnPlayer(world.Owner, new Vector(1, 2, 3)));
        world.Teams[1] = CsTeam.CounterTerrorist;
        world.RunNextFrameCallbacks();
        Assert.Empty(world.Moves);
        world.Teams[1] = CsTeam.Terrorist;
        Assert.True(teleport.RespawnPlayer(world.Owner, new Vector(1, 2, 3)));
        world.Alive.Remove(world.Owner);
        world.RunNextFrameCallbacks();
        Assert.Empty(world.Moves);
        world.Alive.Add(world.Owner);

        // Non-finite origin is dropped, weapons still restored; no origin at
        // all just respawns at team spawn.
        Assert.True(teleport.RespawnPlayer(world.Owner, new Vector(float.NaN, 0, 0), ["deagle"]));
        world.RunNextFrameCallbacks();
        Assert.Empty(world.Moves);
        Assert.Equal(["weapon_deagle"], weapons.Given);

        teleport.MarkUnloaded();
        Assert.False(teleport.RespawnPlayer(world.Owner));
    }

    [Fact]
    public void Respawn_BotIdentityAndObstructedOriginKeepsSpawn()
    {
        world.Bot[2] = true;
        weapons.Owned = [];
        Assert.True(teleport.RespawnPlayer(world.Victim, new Vector(10, 10, 10), ["deagle"]));
        world.Steam[2] = 555; // bots have no stable SteamID: still relocated
        world.RunNextFrameCallbacks();
        Assert.Single(world.Moves);
        Assert.Equal(["weapon_deagle"], weapons.Given);

        // Obstructed death origin: stays at spawn, weapons still restored.
        tracer.Available = true;
        tracer.HullHandler = (start, end, _, _) => (true, Hit(start, fraction: 0f, solid: true));
        world.Moves.Clear();
        weapons.Given.Clear();
        Assert.True(teleport.RespawnPlayer(world.Victim, new Vector(10, 10, 10), ["deagle"]));
        world.RunNextFrameCallbacks();
        Assert.Empty(world.Moves);
        Assert.Equal(["weapon_deagle"], weapons.Given);
    }

    [Fact]
    public void RandomTeamSpawn_EmptyAndPickWithHeightOffset()
    {
        Assert.Null(teleport.GetRandomTeamSpawn(CsTeam.Terrorist));
        world.Spawns[CsTeam.Terrorist] = [new Vector(1, 2, 3)];
        var spawn = teleport.GetRandomTeamSpawn(CsTeam.Terrorist);
        Assert.Equal(13f, spawn!.Z, 3);
        world.Spawns[CsTeam.CounterTerrorist] =
            [new Vector(10, 0, 0), new Vector(20, 0, 0), new Vector(30, 0, 0)];
        for (int i = 0; i < 10; i++)
        {
            var pick = teleport.GetRandomTeamSpawn(CsTeam.CounterTerrorist);
            Assert.Contains(pick!.X, new[] { 10f, 20f, 30f });
            Assert.Equal(10f, pick.Z, 3);
        }
    }

    [Fact]
    public void TeleportToCrosshair_TracerDiesMidAttempt_DashesInsteadOfRejecting()
    {
        // Available at entry, unavailable by the time the initial trace returns
        // failure: broken tracer, not an invalid destination -> physics dash.
        tracer.Available = true;
        tracer.LineHandler = (_, _) =>
        {
            tracer.Available = false;
            return (false, default);
        };
        Assert.True(teleport.TeleportToCrosshair(world.Owner, maxDistance: 1200f));
        var move = Assert.Single(world.Moves);
        Assert.Null(move.Dest);
        Assert.Equal(1020f, move.Vel.X, 3); // dash force, as in degraded mode
    }

    [Fact]
    public void TeleportToCrosshair_LegitWallHit_NeverDashes()
    {
        // Point-blank wall hit is a legitimately blocked target: reject, no dash,
        // even though the dash fallback exists for unavailable tracers.
        tracer.Available = true;
        tracer.LineHandler = (_, _) => (true, Hit(new Vector3(20, 0, 64), fraction: 0.02f,
            normal: new Vector3(-1, 0, 0)));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);

        // Start-in-solid likewise rejects without dashing.
        tracer.LineHandler = (_, _) => (true, Hit(Vector3.Zero, fraction: 0f, solid: true));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);

        // Trace failure while the tracer stays available is an ordinary
        // invalid-destination rejection, not a dash.
        tracer.LineHandler = (_, _) => (false, default);
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void TeleportToCrosshair_TraceCallFailuresRejectLanding()
    {
        tracer.Available = true;
        // Hull clearance trace call itself fails: candidate is not clear.
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (true, Hit(end, fraction: 1f));
        tracer.HullHandler = (_, _, _, _) => (false, default);
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);

        // Hull clear but the landing LOS trace call fails: rejected, unlike
        // the fail-open query helpers (a teleport must not phase blind).
        tracer.LineCalls.Clear();
        tracer.LineHandler = (start, end) => tracer.LineCalls.Count == 1
            ? (true, Hit(new Vector3(400, 0, 0), fraction: 0.4f, normal: Vector3.UnitZ))
            : (false, default);
        tracer.HullHandler = (start, end, _, _) => (true, Hit(end, fraction: 1f));
        Assert.False(teleport.TeleportToCrosshair(world.Owner));
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void DiagonalWallClearsTheCornerOfTheSquareHull()
    {
        var normal = Vector3.Normalize(new Vector3(-1, 1, 0));
        var spot = TeleportService.ComputeSurfaceAdjustedOrigin(Vector3.Zero, normal, true, 72f);
        Assert.Equal(16f * MathF.Sqrt(2) + 6f, Vector3.Dot(spot, normal), 3);
    }

    [Fact]
    public void LowLipAtTheFeetForcesANearbyAlternative()
    {
        tracer.Available = true;
        tracer.HullHandler = (start, end, mins, _) =>
            start.X == 100 && start.Y == 0 && start.Z + mins.Z < 4.25f
                ? (true, Hit(start, solid: true))
                : (true, Hit(end, 1f));
        Assert.True(teleport.TeleportSafe(world.Owner, new Vector(100, 0, 0)));
        Assert.Equal(new Vector3(-18, -18, 0), tracer.HullCalls[0].Mins);
        Assert.Equal(new Vector3(18, 18, 74), tracer.HullCalls[0].Maxs);
        Assert.Equal(104f, Assert.Single(world.Moves).Dest!.X);
    }

    [Theory]
    [InlineData(2000, 2000)]
    [InlineData(2200, 2200)]
    [InlineData(2500, 2500)]
    [InlineData(5000, 2500)]
    public void CrosshairTraceRespectsRangeAndCap(float range, float expected)
    {
        tracer.Available = true;
        Assert.True(teleport.TeleportToCrosshair(world.Owner, range));
        var ray = tracer.LineCalls[0];
        Assert.Equal(expected, Vector3.Distance(ray.Start, ray.End), 3);
    }

    [Fact]
    public void ProfilerMeasuresActualRecoveryWithoutChangingCorrection()
    {
        var clock = new PerformanceProfilerTests.Clock();
        var log = new CapturingHttpLogger();
        var profiler = new PerformanceProfiler(() => world.TickCountValue, clock);
        profiler.Configure(new WcsConfig { PerformanceProfilerEnabled = true }, log);
        var service = new TeleportService(weapons, tracer, new Random(1)) { World = world, Profiler = profiler };
        tracer.Available = true;
        Assert.True(service.TeleportSafe(world.Owner, new Vector(100, 0, 0)));
        world.OriginValue = world.Moves[^1].Dest!;
        tracer.HullHandler = (start, end, _, _) =>
        {
            clock.Advance(3);
            return start.X == 100 ? (true, Hit(start, solid: true)) : (true, Hit(end, 1f));
        };
        world.TickCountValue += 6;
        service.CheckLandings();
        world.TickCountValue++;
        profiler.Game("OnTick").Dispose();
        Assert.Equal(2, world.Moves.Count);
        var report = Assert.Single(log.Entries).Message;
        Assert.Contains("Teleport.CheckLandings=", report);
        Assert.Contains("Teleport.Recovery=", report);
    }

    private void Land()
    {
        tracer.Available = true;
        Assert.True(teleport.TeleportSafe(world.Owner, new Vector(100, 0, 0)));
        world.OriginValue = world.Moves[^1].Dest!;
        tracer.HullCalls.Clear();
    }

    [Fact]
    public void CrosshairChecksOnlyOnTicksOneThreeAndSixAndIgnoresSurfaceContact()
    {
        tracer.Available = true;
        Assert.True(teleport.TeleportToCrosshair(world.Owner));
        world.OriginValue = Assert.Single(world.Moves).Dest!;
        tracer.HullCalls.Clear();
        tracer.HullHandler = (start, _, _, _) => (true, Hit(start, 0f, solid: false));
        for (int tick = 0; tick <= 8; tick++)
        {
            int before = tracer.HullCalls.Count;
            teleport.CheckLandings();
            Assert.Equal(tick is 1 or 3 or 6 ? 1 : 0, tracer.HullCalls.Count - before);
            world.TickCountValue++;
        }
        Assert.Single(world.Moves);
        Assert.All(tracer.HullCalls, c => Assert.Equal(new Vector3(-16, -16, 0), c.Mins));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void EncroachingPropCausesShortCorrectionOnClearSideOnly(int age)
    {
        Land();
        tracer.HullHandler = (start, end, _, _) => start.X == 100
            ? (true, Hit(start, solid: true))
            : (true, Hit(end, 1f));
        // A thin barrier blocks the positive X correction even though the endpoint fits.
        tracer.LineHandler = (_, end) => (true, Hit(end, end.X > 100 ? 0.5f : 1f));
        world.TickCountValue += age;
        teleport.CheckLandings();
        Assert.Equal(2, world.Moves.Count);
        Assert.Empty(world.ChatMessages);
        Assert.Equal(96f, world.Moves[^1].Dest!.X);
        Assert.Equal(0f, world.Moves[^1].Vel.X);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrappedPlayerReturnsOnlyToRevalidatedStart(bool startFree)
    {
        Land();
        tracer.HullHandler = (start, end, _, _) => startFree && start == Vector3.Zero
            ? (true, Hit(end, 1f))
            : (true, Hit(start, solid: true));
        world.TickCountValue++;
        teleport.CheckLandings();
        Assert.Equal(Vector3.Zero, tracer.HullCalls[^1].Start);
        Assert.Equal(startFree ? 2 : 1, world.Moves.Count);
        if (startFree) Assert.Equal(0f, world.Moves[^1].Dest!.X);
        else Assert.Empty(world.ChatMessages);
        world.TickCountValue += 2;
        teleport.CheckLandings();
        if (!startFree) Assert.Empty(world.ChatMessages);
        world.TickCountValue += 3;
        teleport.CheckLandings();
        Assert.Contains(startFree ? "Returned to your starting position" : "No safe return position",
            Assert.Single(world.ChatMessages));
    }

    [Theory]
    [InlineData("replaced")]
    [InlineData("dead")]
    [InlineData("moved")]
    [InlineData("unloaded")]
    [InlineData("map")]
    [InlineData("disconnect")]
    [InlineData("tracer")]
    [InlineData("superseded")]
    public void LandingChecksNeverMoveStaleOrUnverifiablePlayers(string reason)
    {
        Land();
        switch (reason)
        {
            case "replaced": world.PawnRawValue++; break;
            case "dead": world.Alive.Remove(world.Owner); break;
            case "moved": world.OriginValue = new Vector(180, 0, 0); break;
            case "unloaded": teleport.MarkUnloaded(); break;
            case "map": teleport.ClearLandings(); break;
            case "disconnect": teleport.ForgetLanding(world.Slot(world.Owner)); break;
            case "tracer": tracer.Available = false; break;
            case "superseded":
                Assert.True(teleport.TeleportSafe(world.Owner, new Vector(300, 0, 0)));
                tracer.HullCalls.Clear();
                break;
        }
        world.TickCountValue++;
        teleport.CheckLandings();
        Assert.Empty(tracer.HullCalls);
    }

    [Fact]
    public void FailedPostTraceDoesNotTriggerBlindRecovery()
    {
        Land();
        tracer.HullHandler = (_, _, _, _) => (false, default);
        world.TickCountValue++;
        teleport.CheckLandings();
        Assert.Single(world.Moves);
        Assert.Single(tracer.HullCalls);
    }

    private void Advance(int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            world.TickCountValue++;
            teleport.CheckLandings();
        }
    }

    // A clear stationary hull, but no horizontal movement from the landing.
    private void Trap(float clearAt)
    {
        Land();
        world.MovementButtonsValue = (ulong)PlayerButtons.Forward;
        tracer.HullHandler = (start, end, mins, _) =>
        {
            if (start.X == 0) return (true, Hit(end, 1));
            if (mins.X == -16)
                return (true, Hit(end, start.Z == end.Z ? 0f : 1f));
            return (true, Hit(end, start.X >= 100 + clearAt ? 1f : 0f));
        };
    }

    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(24)]
    public void StalledInputWithNoExitsUsesNearestClearNudge(float distance)
    {
        Trap(distance);
        Advance(11);
        Assert.Single(world.Moves);
        Advance(1);
        Assert.Equal(2, world.Moves.Count);
        Assert.Equal(100 + distance, world.Moves[^1].Dest!.X, 3);
        Assert.Equal(8, tracer.HullCalls.Count(c => c.Start.Z == c.End.Z));
        Assert.Empty(world.ChatMessages);
        var log = Assert.Single(recoveries);
        Assert.Contains("action=nudge", log);
        Assert.Contains("startSolid=False", log);
        Assert.Contains("stalled=True", log);
    }

    [Fact]
    public void RepeatedStallReturnsToStartInsteadOfChainingNudges()
    {
        Trap(4);
        Advance(12);
        world.OriginValue = world.Moves[^1].Dest!;
        Advance(52);
        Assert.Equal(3, world.Moves.Count);
        Assert.Equal(0f, world.Moves[^1].Dest!.X);
        Assert.Contains("action=rollback", recoveries[^1]);
        Assert.Single(world.ChatMessages);
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("opposing")]
    [InlineData("walking")]
    [InlineData("vertical")]
    [InlineData("frozen")]
    [InlineData("immobile")]
    [InlineData("slow")]
    [InlineData("ladder")]
    [InlineData("missing")]
    public void MovementWatchDoesNotInterfereWithOrdinaryMovementOrLocks(string scenario)
    {
        Trap(4);
        switch (scenario)
        {
            case "idle": world.MovementButtonsValue = 0; break;
            case "opposing": world.MovementButtonsValue = (ulong)(PlayerButtons.Forward | PlayerButtons.Back); break;
            case "frozen": world.FlagsValue = (uint)PlayerFlags.FL_FROZEN; break;
            case "immobile": world.MoveTypeValue = MoveType_t.MOVETYPE_NONE; break;
            case "slow": world.VelocityModifierValue = 0; break;
            case "ladder": world.MoveTypeValue = MoveType_t.MOVETYPE_LADDER; break;
            case "missing": world.MovementButtonsValue = null; break;
        }
        for (int i = 1; i <= 65; i++)
        {
            if (scenario == "walking") world.OriginValue = new Vector(100 + i * 0.1f, 0, 4);
            if (scenario == "vertical") world.OriginValue = new Vector(100, 0, 4 + i);
            Advance(1);
        }
        Assert.Single(world.Moves);
        Assert.Empty(recoveries);
        Assert.DoesNotContain(tracer.HullCalls, c => c.Start.Z == c.End.Z);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneOpenDirectionOrInconclusiveTracePreventsRecovery(bool valid)
    {
        Trap(4);
        tracer.HullHandler = (start, end, _, _) =>
            end.Y < start.Y ? (valid, Hit(end, 1f)) : (true, Hit(end, end.Z == start.Z ? 0f : 1f));
        Advance(64);
        Assert.Single(world.Moves);
        Assert.Contains(tracer.HullCalls, c => c.End.Y < c.Start.Y);
        Assert.Empty(recoveries);
    }

    [Fact]
    public void InputMustBeSustainedWithinFirstSecond()
    {
        Trap(4);
        Advance(10);
        world.MovementButtonsValue = 0;
        Advance(45);
        world.MovementButtonsValue = (ulong)PlayerButtons.Moveleft;
        Advance(20);
        Assert.Single(world.Moves);
        Assert.Empty(recoveries);
    }

    [Fact]
    public void LateStrafeStallWithNoNudgeSpaceChecksRollback()
    {
        Trap(25);
        world.MovementButtonsValue = 0;
        Advance(52);
        world.MovementButtonsValue = (ulong)PlayerButtons.Moveright;
        Advance(12);
        Assert.Equal(2, world.Moves.Count);
        Assert.Equal(0f, world.Moves[^1].Dest!.X);
        Assert.Contains("action=rollback", Assert.Single(recoveries));
        Assert.Single(world.ChatMessages);
    }
}
