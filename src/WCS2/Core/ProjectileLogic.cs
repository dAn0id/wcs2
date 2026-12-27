using System.Numerics;
using CounterStrikeSharp.API.Modules.Utils;

namespace WCS2.Core;

/// <summary>Thrown-grenade classification for the explosive-molotov/fireball modifier.</summary>
public enum GrenadeKind
{
    Other,
    Molotov,
    Incendiary,
}

/// <summary>
/// Engine-free snapshot of one tracked fireball throw, as seen by
/// <see cref="FireballLogic.MatchDetonation"/>: when it was thrown, whether
/// its projectile entity was resolved/valid, and where that entity is.
/// </summary>
public readonly record struct FireballThrowSnapshot(
    bool IsExcluded,
    float ThrownAt,
    uint HandleRaw,
    bool HasEntity,
    bool EntityValid,
    Vector3? Origin);

/// <summary>
/// Result of matching a molotov detonation back to a tracked throw:
/// the matched snapshot index (-1 = no tracked throw), whether that throw
/// was excluded (incendiary without IncludeIncendiary), and the expired
/// snapshot indices the caller should drop together with the match.
/// </summary>
public readonly record struct FireballMatch(
    int Index,
    bool IsExcluded,
    IReadOnlyList<int> ExpiredIndices);

/// <summary>
/// Pure tracking/matching/math for explosive molotovs (fireballs), poison
/// smokes, decoy teleports and the infinite-ammo clip refund. WcsPlugin
/// gathers entity state into snapshots and applies the outcomes; the
/// correlation rules that keep throws and detonations from desyncing live
/// here where they can be tested without a CS2 server.
/// </summary>
public static class FireballLogic
{
    /// <summary>Throws older than this are pruned when a new throw is tracked.</summary>
    public const float ThrowPruneAgeSeconds = 12f;
    /// <summary>Throws older than this no longer match a detonation.</summary>
    public const float DetonationMatchAgeSeconds = 15f;
    /// <summary>A detonation only matches a tracked projectile within this radius.</summary>
    public const float DetonationMatchRadius = 192f;

    public static GrenadeKind ClassifyWeapon(string? weapon)
    {
        string name = (weapon ?? string.Empty).Trim();
        if (name.Equals("molotov", StringComparison.OrdinalIgnoreCase)
            || name.Equals("weapon_molotov", StringComparison.OrdinalIgnoreCase))
            return GrenadeKind.Molotov;
        if (name.Equals("incgrenade", StringComparison.OrdinalIgnoreCase)
            || name.Equals("weapon_incgrenade", StringComparison.OrdinalIgnoreCase))
            return GrenadeKind.Incendiary;
        return GrenadeKind.Other;
    }

    /// <summary>Incendiary throws are tracked but excluded unless the config includes them.</summary>
    public static bool IsExcludedThrow(GrenadeKind kind, bool includeIncendiary)
        => kind == GrenadeKind.Incendiary && !includeIncendiary;

    /// <summary>
    /// Indices to drop before tracking a new throw: smoke-extinguished
    /// (invalidated) projectiles and expired throws, so they never desync
    /// subsequent throw/detonation correlation.
    /// </summary>
    public static List<int> IndicesToPruneOnThrow(IReadOnlyList<FireballThrowSnapshot> throws, float now)
    {
        var prune = new List<int>();
        for (int i = 0; i < throws.Count; i++)
        {
            var t = throws[i];
            if ((t.HasEntity && !t.EntityValid) || now - t.ThrownAt > ThrowPruneAgeSeconds)
                prune.Add(i);
        }
        return prune;
    }

    /// <summary>
    /// Matches a detonation to its tracked throw. Expired throws are reported
    /// for removal first; among the rest, the nearest still-valid projectile
    /// within <see cref="DetonationMatchRadius"/> wins (ties go to the later
    /// throw). Without a positional match, the most recent unresolved or
    /// just-invalidated throw is preferred (detonation before NextFrame
    /// resolved the entity), then simply the oldest remaining throw.
    /// </summary>
    public static FireballMatch MatchDetonation(
        IReadOnlyList<FireballThrowSnapshot> throws, float now, Vector3 detonation)
    {
        var expired = new List<int>();
        var remaining = new List<int>();
        for (int i = 0; i < throws.Count; i++)
        {
            if (now - throws[i].ThrownAt > DetonationMatchAgeSeconds)
                expired.Add(i);
            else
                remaining.Add(i);
        }

        int matchIdx = -1;
        float bestDistSq = DetonationMatchRadius * DetonationMatchRadius;
        foreach (int i in remaining)
        {
            var t = throws[i];
            if (t.HasEntity && t.EntityValid && t.Origin is { } pos)
            {
                float dx = pos.X - detonation.X;
                float dy = pos.Y - detonation.Y;
                float dz = pos.Z - detonation.Z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    matchIdx = i;
                }
            }
        }

        if (matchIdx < 0)
        {
            // Prefer the most recent projectile that just invalidated or detonated before NextFrame resolved it
            for (int k = remaining.Count - 1; k >= 0; k--)
            {
                int i = remaining[k];
                if (throws[i].HandleRaw == 0 || (throws[i].HasEntity && !throws[i].EntityValid))
                {
                    matchIdx = i;
                    break;
                }
            }
        }

        if (matchIdx < 0 && remaining.Count > 0)
            matchIdx = remaining[0];

        return new FireballMatch(
            matchIdx,
            matchIdx >= 0 && throws[matchIdx].IsExcluded,
            expired);
    }

    /// <summary>
    /// Radial falloff damage at a distance: full base damage at the center,
    /// linearly down to the minimum at the edge, nothing beyond the radius
    /// (the minimum does not leak outside).
    /// </summary>
    public static float FalloffDamage(float distance, float radius, float baseDamage, float minDamage)
    {
        if (distance > radius)
            return 0f;
        float falloff = MathF.Max(0f, 1f - (distance / radius));
        return MathF.Max(minDamage, MathF.Floor(baseDamage * falloff));
    }

    /// <summary>Aim forward vector from eye angles (degrees), CS2 convention.</summary>
    public static Vector3 ForwardVector(float pitchDegrees, float yawDegrees)
    {
        float pitchRad = pitchDegrees * (MathF.PI / 180f);
        float yawRad = yawDegrees * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitchRad);
        return new Vector3(
            cosPitch * MathF.Cos(yawRad),
            cosPitch * MathF.Sin(yawRad),
            -MathF.Sin(pitchRad));
    }

    /// <summary>Fireball spawn point: slightly in front of the eye so it does not clip the thrower.</summary>
    public static Vector3 SpawnPosition(Vector3 eyePosition, Vector3 forward)
        => eyePosition + forward * 16f;

    /// <summary>
    /// Picks the projectile entity belonging to a just-tracked throw: the
    /// newest (highest entity index) valid, not-yet-processed projectile
    /// whose thrower is the throwing pawn. Returns the candidate index, or
    /// -1 when the projectile has not spawned / was already claimed by an
    /// earlier throw. Candidates are gathered across both molotov and
    /// incendiary designer names; ties keep the first candidate.
    /// </summary>
    public static int SelectProjectileIndex(
        IReadOnlyList<FireballProjectileCandidate> candidates,
        IReadOnlySet<uint> processedHandles,
        int pawnIndex)
    {
        int best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!candidate.IsValid) continue;
            if (processedHandles.Contains(candidate.HandleRaw)) continue;
            if (candidate.ThrowerIndex != pawnIndex) continue;
            if (best < 0 || candidate.EntityIndex > candidates[best].EntityIndex)
                best = i;
        }
        return best;
    }

    /// <summary>Launch velocity along the aim direction, speed clamped to a sane range.</summary>
    public static Vector3 LaunchVelocity(Vector3 forward, float launchSpeed)
        => forward * Math.Clamp(launchSpeed, 50f, 3500f);
}

/// <summary>
/// Engine-free snapshot of a candidate molotov/incendiary projectile entity
/// found on the frame after a throw.
/// </summary>
public readonly record struct FireballProjectileCandidate(
    int EntityIndex, uint HandleRaw, int? ThrowerIndex, bool IsValid);

/// <summary>Pure poison-smoke cloud decisions (target filtering, tick damage, slow, staleness).</summary>
public static class PoisonSmokeLogic
{
    /// <summary>Pending (thrown, not yet detonated) smokes older than this are forgotten.</summary>
    public const float PendingStaleAgeSeconds = 30f;

    /// <summary>Indices of pending smokes whose throw is too old to still detonate into a cloud.</summary>
    public static List<int> StalePendingIndices(IReadOnlyList<float> thrownAt, float now)
    {
        var stale = new List<int>();
        for (int i = 0; i < thrownAt.Count; i++)
        {
            if (now - thrownAt[i] > PendingStaleAgeSeconds)
                stale.Add(i);
        }
        return stale;
    }

    /// <summary>Friendly fire is allowed when the skill hits allies or the server runs FFA.</summary>
    public static bool AllowFriendlyFire(bool hitAllies, bool ffaEnabled)
        => hitAllies || ffaEnabled;

    /// <summary>
    /// Whether a cloud tick may hit this target: only playing teams, self
    /// only with AffectSelf, allies only with friendly fire. Godmode and
    /// pawn validity stay with the caller (live state).
    /// </summary>
    public static bool ShouldHitTarget(
        CsTeam targetTeam, CsTeam ownerTeam, bool isSelf, bool affectSelf, bool allowFriendlyFire)
    {
        if (targetTeam != CsTeam.Terrorist && targetTeam != CsTeam.CounterTerrorist)
            return false;
        if (isSelf)
            return affectSelf;
        return allowFriendlyFire || targetTeam != ownerTeam;
    }

    /// <summary>Tick damage, capped to leave 1 HP when the cloud cannot kill.</summary>
    public static float TickDamage(float damagePerTick, bool canKill, int targetHealth)
        => canKill ? damagePerTick : MathF.Min(damagePerTick, Math.Max(0, targetHealth - 1));

    /// <summary>Whether the slow component is strong enough to apply at all.</summary>
    public static bool ShouldSlow(float slowAmount) => slowAmount > 0.01f;

    /// <summary>Speed multiplier for the slow, floored so victims never fully stop.</summary>
    public static float SlowMultiplier(float slowAmount)
        => Math.Clamp(1f - slowAmount, 0.25f, 1f);

    /// <summary>Clamps a configured RGB triple into byte range for cloud/decoy VFX colors.</summary>
    public static (int R, int G, int B) ClampColor(int r, int g, int b)
        => (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
}

/// <summary>Pure decoy-teleport decisions (destination, range cap).</summary>
public static class DecoyLogic
{
    /// <summary>Teleport destination: decoy position lifted slightly so the player does not clip the floor.</summary>
    public static Vector3 Destination(float x, float y, float z) => new(x, y, z + 8f);

    /// <summary>
    /// Whether the decoy is within the configured teleport range
    /// (maxDistance &lt;= 0 means unlimited). Distance is measured to the raw
    /// decoy position, not the lifted destination.
    /// </summary>
    public static bool IsWithinMaxDistance(Vector3 start, float x, float y, float z, float maxDistance)
    {
        if (maxDistance <= 0f)
            return true;
        float dx = x - start.X;
        float dy = y - start.Y;
        float dz = z - start.Z;
        return dx * dx + dy * dy + dz * dz <= maxDistance * maxDistance;
    }
}

/// <summary>Pure infinite-ammo clip-refund decisions for EventWeaponFire.</summary>
public static class InfiniteAmmoLogic
{
    /// <summary>Melee, throwables, utility and the taser never get clip refunds.</summary>
    public static bool IsExcludedWeapon(string? weaponName)
    {
        string wName = weaponName ?? string.Empty;
        return wName.Contains("knife", StringComparison.OrdinalIgnoreCase)
               || wName.Contains("bayonet", StringComparison.OrdinalIgnoreCase)
               || wName.Contains("grenade", StringComparison.OrdinalIgnoreCase)
               || wName.Contains("molotov", StringComparison.OrdinalIgnoreCase)
               || wName.Contains("flashbang", StringComparison.OrdinalIgnoreCase)
               || wName.Contains("decoy", StringComparison.OrdinalIgnoreCase)
               || wName.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase)
               || wName.Equals("weapon_taser", StringComparison.OrdinalIgnoreCase)
               || wName.Equals("weapon_healthshot", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Refund roll: chance is a percentage, roll is uniform in [0, 1).</summary>
    public static bool RollRefund(float chancePercent, double roll)
        => roll * 100.0 < chancePercent;

    /// <summary>A refund only lands when the clip is known and below its maximum.</summary>
    public static bool ShouldRefundClip(int maxClip, int clip)
        => maxClip > 0 && clip >= 0 && clip < maxClip;
}
