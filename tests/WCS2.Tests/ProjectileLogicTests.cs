using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Fireball throw/detonation correlation, poison-smoke tick rules, decoy
/// range and infinite-ammo refund decisions — the tracking logic that must
/// not desync when projectiles are extinguished, expire or detonate early.
/// </summary>
public sealed class ProjectileLogicTests
{
    private static FireballThrowSnapshot Throw(
        bool excluded = false, float thrownAt = 0f, uint handle = 7,
        bool hasEntity = true, bool valid = true, Vector3? origin = null)
        => new(excluded, thrownAt, handle, hasEntity, valid, origin);

    [Theory]
    [InlineData("molotov", GrenadeKind.Molotov)]
    [InlineData("weapon_molotov", GrenadeKind.Molotov)]
    [InlineData(" MOLOTOV ", GrenadeKind.Molotov)]
    [InlineData("incgrenade", GrenadeKind.Incendiary)]
    [InlineData("weapon_incgrenade", GrenadeKind.Incendiary)]
    [InlineData("smokegrenade", GrenadeKind.Other)]
    [InlineData("weapon_hegrenade", GrenadeKind.Other)]
    [InlineData("", GrenadeKind.Other)]
    [InlineData(null, GrenadeKind.Other)]
    public void ClassifyWeapon_MolotovIncendiaryOther(string? weapon, GrenadeKind expected)
        => Assert.Equal(expected, FireballLogic.ClassifyWeapon(weapon));

    [Theory]
    [InlineData(GrenadeKind.Molotov, false, false)]
    [InlineData(GrenadeKind.Incendiary, false, true)]
    [InlineData(GrenadeKind.Incendiary, true, false)]
    public void IsExcludedThrow_IncendiaryOnly(GrenadeKind kind, bool include, bool expected)
        => Assert.Equal(expected, FireballLogic.IsExcludedThrow(kind, include));

    [Fact]
    public void IndicesToPruneOnThrow_InvalidEntityOrExpired()
    {
        var throws = new List<FireballThrowSnapshot>
        {
            Throw(thrownAt: 0f),                    // age 13 at now=13 -> prune
            Throw(thrownAt: 5f, valid: false),      // extinguished -> prune
            Throw(thrownAt: 5f, hasEntity: false, valid: false), // unresolved, fresh -> keep
            Throw(thrownAt: 12f),                   // fresh -> keep
            Throw(thrownAt: 1f),                    // age exactly 12 -> keep (strict >)
        };
        Assert.Equal([0, 1], FireballLogic.IndicesToPruneOnThrow(throws, now: 13f));
    }

    [Fact]
    public void MatchDetonation_NearestValidProjectileWithinRadius()
    {
        var throws = new List<FireballThrowSnapshot>
        {
            Throw(origin: new Vector3(100, 0, 0)),
            Throw(origin: new Vector3(10, 0, 0), excluded: true),
            Throw(origin: new Vector3(500, 0, 0)), // outside 192 radius
        };
        var match = FireballLogic.MatchDetonation(throws, now: 1f, Vector3.Zero);
        Assert.Equal(1, match.Index);
        Assert.True(match.IsExcluded);
        Assert.Empty(match.ExpiredIndices);
    }

    [Fact]
    public void MatchDetonation_ExactlyAtRadiusStillMatches()
    {
        var throws = new List<FireballThrowSnapshot> { Throw(origin: new Vector3(192, 0, 0)) };
        Assert.Equal(0, FireballLogic.MatchDetonation(throws, 1f, Vector3.Zero).Index);

        var beyond = new List<FireballThrowSnapshot>
        {
            Throw(origin: new Vector3(193, 0, 0), handle: 9),
            Throw(origin: new Vector3(400, 0, 0), handle: 10),
        };
        // No positional match and both resolved+valid: oldest remaining wins.
        Assert.Equal(0, FireballLogic.MatchDetonation(beyond, 1f, Vector3.Zero).Index);
    }

    [Fact]
    public void MatchDetonation_FallbackPrefersMostRecentUnresolvedOrInvalid()
    {
        var throws = new List<FireballThrowSnapshot>
        {
            Throw(origin: new Vector3(500, 0, 0), handle: 9),              // resolved, far
            Throw(hasEntity: false, valid: false, handle: 0),               // unresolved
            Throw(valid: false, handle: 11),                                // just invalidated
        };
        var match = FireballLogic.MatchDetonation(throws, now: 1f, Vector3.Zero);
        Assert.Equal(2, match.Index);
    }

    [Fact]
    public void MatchDetonation_ExpiredThrowsReportedAndExcludedFromMatch()
    {
        var throws = new List<FireballThrowSnapshot>
        {
            Throw(thrownAt: 0f, origin: Vector3.Zero),   // expired at now=16, would match positionally
            Throw(thrownAt: 10f, origin: new Vector3(50, 0, 0)),
        };
        var match = FireballLogic.MatchDetonation(throws, now: 16f, Vector3.Zero);
        Assert.Equal([0], match.ExpiredIndices);
        Assert.Equal(1, match.Index);
    }

    [Fact]
    public void MatchDetonation_NoThrowsOrAllExpired_NoMatch()
    {
        var empty = FireballLogic.MatchDetonation([], now: 0f, Vector3.Zero);
        Assert.Equal(-1, empty.Index);
        Assert.False(empty.IsExcluded);

        var expired = FireballLogic.MatchDetonation(
            [Throw(thrownAt: 0f, excluded: true)], now: 100f, Vector3.Zero);
        Assert.Equal(-1, expired.Index);
        Assert.False(expired.IsExcluded);
        Assert.Equal([0], expired.ExpiredIndices);
    }

    [Theory]
    // distance, radius, base, min, expected
    [InlineData(0f, 250f, 80f, 5f, 80f)]
    [InlineData(125f, 250f, 80f, 5f, 40f)]
    [InlineData(250f, 250f, 80f, 5f, 5f)]   // edge: minimum
    [InlineData(251f, 250f, 80f, 5f, 0f)]   // beyond: minimum must not leak
    [InlineData(240f, 250f, 80f, 5f, 5f)]   // floor(80*0.04)=3 -> min 5
    [InlineData(0f, 250f, 80f, 0f, 80f)]
    public void FalloffDamage_LinearToMinimum(float dist, float radius, float baseDmg, float min, float expected)
        => Assert.Equal(expected, FireballLogic.FalloffDamage(dist, radius, baseDmg, min));

    [Fact]
    public void ForwardVector_CardinalDirections()
    {
        var east = FireballLogic.ForwardVector(0f, 0f);
        Assert.Equal(1f, east.X, precision: 4);
        Assert.Equal(0f, east.Y, precision: 4);
        Assert.Equal(0f, east.Z, precision: 4);

        var north = FireballLogic.ForwardVector(0f, 90f);
        Assert.Equal(0f, north.X, precision: 4);
        Assert.Equal(1f, north.Y, precision: 4);

        var down = FireballLogic.ForwardVector(90f, 0f); // pitch down in CS2
        Assert.Equal(-1f, down.Z, precision: 4);
    }

    [Fact]
    public void SpawnAndLaunch_OffsetAndSpeedClamp()
    {
        var forward = new Vector3(1, 0, 0);
        Assert.Equal(new Vector3(16, 0, 64),
            FireballLogic.SpawnPosition(new Vector3(0, 0, 64), forward));
        Assert.Equal(new Vector3(50, 0, 0), FireballLogic.LaunchVelocity(forward, 10f));
        Assert.Equal(new Vector3(3500, 0, 0), FireballLogic.LaunchVelocity(forward, 9999f));
        Assert.Equal(new Vector3(1800, 0, 0), FireballLogic.LaunchVelocity(forward, 1800f));
    }

    [Fact]
    public void Poison_StalePendingIndices()
    {
        var thrownAt = new List<float> { 0f, 10f, 40f };
        Assert.Equal([0], PoisonSmokeLogic.StalePendingIndices(thrownAt, now: 31f));
        Assert.Empty(PoisonSmokeLogic.StalePendingIndices(thrownAt, now: 30f));
    }

    [Theory]
    // targetTeam, ownerTeam, isSelf, affectSelf, friendlyFire, expected
    [InlineData(CsTeam.CounterTerrorist, CsTeam.Terrorist, false, false, false, true)]  // enemy
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, false, false, false, false)]       // ally protected
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, false, false, true, true)]         // friendly fire on
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, true, false, true, false)]         // self protected
    [InlineData(CsTeam.Terrorist, CsTeam.Terrorist, true, true, false, true)]          // AffectSelf
    [InlineData(CsTeam.Spectator, CsTeam.Terrorist, false, true, true, false)]         // not playing
    [InlineData(CsTeam.None, CsTeam.Terrorist, false, true, true, false)]
    public void Poison_ShouldHitTarget(CsTeam target, CsTeam owner, bool isSelf,
        bool affectSelf, bool friendlyFire, bool expected)
        => Assert.Equal(expected,
            PoisonSmokeLogic.ShouldHitTarget(target, owner, isSelf, affectSelf, friendlyFire));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Poison_AllowFriendlyFire(bool hitAllies, bool ffa, bool expected)
        => Assert.Equal(expected, PoisonSmokeLogic.AllowFriendlyFire(hitAllies, ffa));

    [Theory]
    [InlineData(5f, true, 3, 5f)]    // can kill: full tick
    [InlineData(5f, false, 100, 5f)]
    [InlineData(5f, false, 3, 2f)]   // leaves 1 HP
    [InlineData(5f, false, 1, 0f)]   // already at 1 HP
    [InlineData(5f, false, 0, 0f)]
    public void Poison_TickDamage(float perTick, bool canKill, int health, float expected)
        => Assert.Equal(expected, PoisonSmokeLogic.TickDamage(perTick, canKill, health));

    [Fact]
    public void Poison_SlowThresholdAndFloor()
    {
        Assert.False(PoisonSmokeLogic.ShouldSlow(0.01f));
        Assert.True(PoisonSmokeLogic.ShouldSlow(0.5f));
        Assert.Equal(0.5f, PoisonSmokeLogic.SlowMultiplier(0.5f));
        Assert.Equal(0.25f, PoisonSmokeLogic.SlowMultiplier(0.99f));
        Assert.Equal(1f, PoisonSmokeLogic.SlowMultiplier(0f));
    }

    [Fact]
    public void ClampColor_ByteRange()
        => Assert.Equal((0, 128, 255), PoisonSmokeLogic.ClampColor(-5, 128, 999));

    [Fact]
    public void Decoy_DestinationLiftAndRange()
    {
        Assert.Equal(new Vector3(10, 20, 38), DecoyLogic.Destination(10, 20, 30));
        var start = Vector3.Zero;
        Assert.True(DecoyLogic.IsWithinMaxDistance(start, 300, 400, 0, 500f)); // exactly 500
        Assert.False(DecoyLogic.IsWithinMaxDistance(start, 301, 400, 0, 500f));
        Assert.True(DecoyLogic.IsWithinMaxDistance(start, 99999, 0, 0, 0f));   // unlimited
        Assert.True(DecoyLogic.IsWithinMaxDistance(start, 99999, 0, 0, -1f));
    }

    [Theory]
    [InlineData("weapon_knife", true)]
    [InlineData("weapon_bayonet", true)]
    [InlineData("weapon_hegrenade", true)]
    [InlineData("weapon_molotov", true)]
    [InlineData("weapon_flashbang", true)]
    [InlineData("weapon_decoy", true)]
    [InlineData("weapon_c4", true)]
    [InlineData("weapon_taser", true)]
    [InlineData("weapon_healthshot", true)]
    [InlineData("weapon_ak47", false)]
    [InlineData("weapon_deagle", false)]
    [InlineData(null, false)]
    public void InfiniteAmmo_ExcludedWeapons(string? weapon, bool expected)
        => Assert.Equal(expected, InfiniteAmmoLogic.IsExcludedWeapon(weapon));

    [Theory]
    [InlineData(50f, 0.49, true)]
    [InlineData(50f, 0.50, false)]
    [InlineData(100f, 0.999, true)]
    [InlineData(0f, 0.0, false)]
    public void InfiniteAmmo_RollRefund(float chance, double roll, bool expected)
        => Assert.Equal(expected, InfiniteAmmoLogic.RollRefund(chance, roll));

    [Theory]
    [InlineData(30, 29, true)]
    [InlineData(30, 30, false)] // full clip
    [InlineData(0, 0, false)]   // unknown clip size
    [InlineData(30, -1, false)]
    public void InfiniteAmmo_ShouldRefundClip(int maxClip, int clip, bool expected)
        => Assert.Equal(expected, InfiniteAmmoLogic.ShouldRefundClip(maxClip, clip));

    [Fact]
    public void SelectProjectileIndex_NewestOwnUnprocessedProjectile()
    {
        var candidates = new List<FireballProjectileCandidate>
        {
            new(EntityIndex: 100, HandleRaw: 1, ThrowerIndex: 5, IsValid: true),
            new(EntityIndex: 120, HandleRaw: 2, ThrowerIndex: 6, IsValid: true),  // other thrower
            new(EntityIndex: 110, HandleRaw: 3, ThrowerIndex: 5, IsValid: true),  // newest own
            new(EntityIndex: 130, HandleRaw: 4, ThrowerIndex: 5, IsValid: false), // invalid
            new(EntityIndex: 140, HandleRaw: 5, ThrowerIndex: null, IsValid: true),
        };
        Assert.Equal(2, FireballLogic.SelectProjectileIndex(candidates, new HashSet<uint>(), pawnIndex: 5));
        // Already-processed newest own projectile falls back to the older one.
        Assert.Equal(0, FireballLogic.SelectProjectileIndex(candidates, new HashSet<uint> { 3 }, pawnIndex: 5));
        Assert.Equal(-1, FireballLogic.SelectProjectileIndex(candidates, new HashSet<uint> { 1, 3 }, pawnIndex: 5));
        Assert.Equal(-1, FireballLogic.SelectProjectileIndex([], new HashSet<uint>(), pawnIndex: 5));
    }
}
