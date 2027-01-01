using System.Numerics;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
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
            LineCalls.Add((start, end));
            (bool ok, result) = LineHandler(start, end);
            return ok;
        }
        public override bool TryTraceHull(Vector3 start, Vector3 end, Vector3 mins, Vector3 maxs,
            CCSPlayerPawn? ignorePawn, out TraceHitResult result,
            Cs2InteractionLayers mask = Cs2InteractionLayers.MaskPlayerSolid)
        {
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

    public TeleportServiceTests()
    {
        world.OriginValue = new Vector(0, 0, 0);
        world.AnglesValue = new QAngle(0, 0, 0); // looking +X
        teleport = new TeleportService(weapons, tracer, new Random(1)) { World = world };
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
        Assert.Contains(tracer.HullCalls, c => Math.Abs(c.Maxs.Z - 54.5f) < 0.01f);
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
}
