using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills.Primitives;

namespace WCS2.Skills.CustomHandlers;

/// <summary>
/// Custom handler for Defiladed Destructor: disguises the player as a barrel on spawn with a
/// restricted P250 mega-clip loadout and HP penalty, and provides an ultimate that spawns explosive
/// physics barrels in front of the player with wall/LOS safety checks and per-round entity caps.
/// </summary>
public sealed class DefiladedDestructorHandler : ISkillHandler
{
    internal SkillWorld World { get; init; } = SkillWorld.Live;

    private const int DefaultMaxBarrelsPerRound = 10;
    // Hard caps (audit low): a custom race config cannot raise the per-owner
    // or global physics-prop count, or the prop lifetime, without bound.
    internal const int MaxBarrelsPerOwnerCap = 32;
    internal const int MaxBarrelsGlobalCap = 128;
    internal const float MaxBarrelLifetimeSeconds = 300f;

    internal static int ClampMaxBarrels(int configured)
        => Math.Clamp(configured, 1, MaxBarrelsPerOwnerCap);

    internal static float ClampBarrelLifetime(float configured)
        => float.IsFinite(configured) && configured > 0f
            ? Math.Min(configured, MaxBarrelLifetimeSeconds)
            : 60f;
    private static readonly string[] AllowedWeapons = { "weapon_p250", "weapon_knife", "weapon_c4" };

    private readonly RoundTracker _roundTracker;
    private readonly ISessionProvider _sessions;
    private readonly Dictionary<ulong, List<CBreakableProp>> _barrelsByOwner = new();

    internal DefiladedDestructorHandler(RoundTracker roundTracker, ISessionProvider sessions)
    {
        _roundTracker = roundTracker;
        _sessions = sessions;
    }

    public string Key => "defiladed_destructor";

    public void Execute(SkillContext ctx)
    {
        if (ctx.Skill == null && ctx.Trigger == SkillTrigger.PlayerSpawn)
        {
            HandleSpawn(ctx);
            return;
        }

        if (ctx.Trigger == SkillTrigger.PlayerUltimate)
        {
            HandleBuildBarrel(ctx);
        }
    }

    // --- Spawn Loadout & Barrel Disguise ---

    public void HandleSpawn(SkillContext ctx)
    {
        var owner = ctx.Owner;
        var pawn = World.GetAlivePawn(owner);
        if (pawn == null) return;

        var services = ctx.Services;
        int capturedRound = _roundTracker.CurrentRoundId;

        // 1. Barrel prop disguise (uses safe stock CS2 barrel model from WcsConfig)
        string barrelModel = services.Config.DefaultBarrelModel;
        if (!string.IsNullOrWhiteSpace(barrelModel))
        {
            services.State.SetPropDisguise(owner, barrelModel);
        }

        // 2. Restrict all weapons except P250 / knife / C4 and strip existing guns
        services.Weapons.RestrictAllExcept(owner, AllowedWeapons);
        services.Weapons.StripWeapons(owner, keepKnife: true, keepC4: true);

        // 3. Apply -60 HP penalty (100 -> 40 HP, min 1 HP)
        int penalizedHp = Math.Max(1, World.HealthOf(pawn) - 60);
        services.State.SetHealth(owner, penalizedHp, add: false, updateMaxHealth: true);

        // 4. Give P250 at +0.1s and set 250-round mega-clip with 0 reserve at +0.5s
        int ownerSlot = World.Slot(owner);
        ulong ownerSteamId = World.SteamId(owner);
        bool ownerIsBot = World.IsBot(owner);
        string ownerRaceKey = ctx.OwnerSession.CurrentRaceKey;

        CCSPlayerController? ResolveLiveOwner()
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                return null;
            var live = World.Find(ownerSlot);
            if (!World.IsAlive(live)
                || World.IsBot(live!) != ownerIsBot
                || (!ownerIsBot && World.SteamId(live) != ownerSteamId))
                return null;
            var liveSession = services.Sessions.GetSession(live);
            if (liveSession == null || !liveSession.CurrentRaceKey.Equals(ownerRaceKey, StringComparison.OrdinalIgnoreCase))
                return null;
            return live;
        }

        services.State.CancelPlayerTimersBySlot(ownerSlot, "dd_give_p250");
        services.State.CancelPlayerTimersBySlot(ownerSlot, "dd_p250_clip");

        services.State.SchedulePlayerTimer(owner, 0.1f, () =>
        {
            var liveOwner = ResolveLiveOwner();
            if (liveOwner == null) return;
            services.Weapons.GiveWeapon(liveOwner, "weapon_p250");
        }, repeat: false, tag: "dd_give_p250");

        services.State.SchedulePlayerTimer(owner, 0.5f, () =>
        {
            var liveOwner = ResolveLiveOwner();
            if (liveOwner == null) return;
            services.Weapons.SetClipAndAmmo(liveOwner, "weapon_p250", clip: 250, reserve: 0);
        }, repeat: false, tag: "dd_p250_clip");

        services.Effects.PrintChat(owner, "You are now a Barrel!");
    }

    // --- Ultimate: Explosive Barrel Placement ---

    private void HandleBuildBarrel(SkillContext ctx)
    {
        var owner = ctx.Owner;
        var pawn = World.GetAlivePawn(owner);
        if (pawn == null)
        {
            ctx.Activated = false;
            return;
        }

        var action = ctx.Skill?.Actions.FirstOrDefault();
        int maxBarrels = DefaultMaxBarrelsPerRound;
        if (action != null)
        {
            if (SkillHelpers.HasKey(action, "max_props"))
                maxBarrels = action.GetLevelInt("max_props", ctx.SkillLevel, DefaultMaxBarrelsPerRound);
            else if (SkillHelpers.HasKey(action, "max_barrels"))
                maxBarrels = action.GetLevelInt("max_barrels", ctx.SkillLevel, DefaultMaxBarrelsPerRound);
        }

        maxBarrels = ClampMaxBarrels(maxBarrels);
        ulong ownerKey = GetOwnerKey(owner);
        if (!_barrelsByOwner.TryGetValue(ownerKey, out var list))
        {
            list = new List<CBreakableProp>();
            _barrelsByOwner[ownerKey] = list;
        }

        // Prune destroyed or invalid barrels
        list.RemoveAll(b => b is not { IsValid: true });
        int globalBarrels = 0;
        foreach (var owned in _barrelsByOwner.Values)
        {
            owned.RemoveAll(b => b is not { IsValid: true });
            globalBarrels += owned.Count;
        }
        if (globalBarrels >= MaxBarrelsGlobalCap)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "Barrel limit reached (server-wide prop cap)!");
            return;
        }
        if (list.Count >= maxBarrels)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, $"Barrel limit reached ({maxBarrels} active barrels max)!");
            return;
        }

        var origin = World.CloneOrigin(owner);
        if (origin == null)
        {
            ctx.Activated = false;
            return;
        }

        // Project spawn point ~85 units in front of where the player is looking
        var eyeAngles = World.Angles(pawn);
        double yawRad = eyeAngles.Y * (Math.PI / 180.0);
        float forwardX = (float)Math.Cos(yawRad);
        float forwardY = (float)Math.Sin(yawRad);

        var spawnPos = new Vector(
            origin.X + forwardX * 85f,
            origin.Y + forwardY * 85f,
            origin.Z + 12f);

        // If crosshair ray hits an obstacle closer than 85u, pull back safely or refuse if point-blank against a wall
        var aimHit = ctx.Services.Teleport.GetCrosshairPoint(owner, 120f);
        if (aimHit != null)
        {
            float dx = aimHit.X - origin.X;
            float dy = aimHit.Y - origin.Y;
            float horizDist = (float)Math.Sqrt(dx * dx + dy * dy);
            bool lookingSteeplyDown = eyeAngles.X >= 45f;

            if (horizDist < 42f && !lookingSteeplyDown)
            {
                ctx.Activated = false;
                ctx.Services.Effects.PrintChat(owner, "Too close to a wall or obstacle to spawn a barrel here!");
                return;
            }

            if (horizDist >= 42f && horizDist < 85f)
            {
                float safeDist = Math.Max(36f, horizDist - 24f);
                float inv = 1f / horizDist;
                spawnPos = new Vector(
                    origin.X + dx * inv * safeDist,
                    origin.Y + dy * inv * safeDist,
                    origin.Z + 12f);
            }
            else if (lookingSteeplyDown)
            {
                // Even when looking steeply down, ensure no wall sits horizontally between the player and spawnPos
                var chestTarget = new Vector(spawnPos.X, spawnPos.Y, origin.Z + 36f);
                if (!ctx.Services.Teleport.HasLineOfSight(owner, chestTarget))
                {
                    ctx.Activated = false;
                    ctx.Services.Effects.PrintChat(owner, "Too close to a wall or obstacle to spawn a barrel here!");
                    return;
                }
            }
        }

        var spawnAngles = new QAngle(0f, eyeAngles.Y, 0f);
        string modelPath = action?.GetString("model") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(modelPath))
            modelPath = ctx.Services.Config.DefaultBarrelModel;

        bool explosive = action?.GetBool("explosive", true) ?? true;
        float explosionDamage = action != null && SkillHelpers.HasKey(action, "explosion_damage")
            ? action.GetLevelFloat("explosion_damage", ctx.SkillLevel, 90f)
            : 90f;
        float explosionRadius = action != null && SkillHelpers.HasKey(action, "explosion_radius")
            ? action.GetLevelFloat("explosion_radius", ctx.SkillLevel, 220f)
            : 220f;
        float lifetime = ClampBarrelLifetime(
            action != null && SkillHelpers.HasKey(action, "lifetime")
                ? action.GetLevelFloat("lifetime", ctx.SkillLevel, 60f)
                : 60f);

        var prop = ctx.Services.Effects.SpawnPhysicsProp(
            spawnPos,
            spawnAngles,
            modelPath,
            explosive: explosive,
            explosionDamage: explosionDamage,
            explosionRadius: explosionRadius,
            owner: owner,
            lifetime: lifetime);

        if (prop == null || !prop.IsValid)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "Could not spawn barrel here.");
            return;
        }

        ctx.Services.State.TrackSpawnedEntity(owner, prop);
        list.Add(prop);

        ctx.Services.Effects.DrawBeamRing(spawnPos, 40f, Color.FromArgb(200, 255, 160, 40), 2.5f, 0.5f, 12, 8f);
        ctx.Services.Effects.PrintChat(owner, $"Oil barrel spawned! ({list.Count}/{maxBarrels})");
        ctx.Activated = true;
    }

    // --- Cleanup & Round Lifecycle ---

    public void OnCleanup(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false)
    {
        bool disconnected = isDisconnect || !World.IsValidPlayer(player);
        var race = _sessions.GetRace(session.CurrentRaceKey);
        bool stillUsesHandler = race != null &&
            (string.Equals(race.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)
             || race.Skills.Any(s => string.Equals(s.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)));
        bool changedRace = !stillUsesHandler;

        if (disconnected || changedRace)
        {
            ulong key = session.SteamId != 0 ? session.SteamId : (ulong)(session.Slot + 1);
            RemoveOwnerBarrels(key);
        }
    }

    public void OnRoundStart() => RemoveAllBarrels();
    public void OnRoundEnd() => RemoveAllBarrels();

    private void RemoveOwnerBarrels(ulong ownerKey)
    {
        if (!_barrelsByOwner.TryGetValue(ownerKey, out var list))
            return;

        foreach (var prop in list)
        {
            KillPropSafe(prop);
        }
        _barrelsByOwner.Remove(ownerKey);
    }

    private void RemoveAllBarrels()
    {
        foreach (var list in _barrelsByOwner.Values)
        {
            foreach (var prop in list)
            {
                KillPropSafe(prop);
            }
        }
        _barrelsByOwner.Clear();
    }

    private static void KillPropSafe(CBreakableProp prop)
    {
        try
        {
            if (prop.IsValid)
                prop.AcceptInput("Kill");
        }
        catch
        {
            // Ignore entity already destroyed by engine
        }
    }

    private ulong GetOwnerKey(CCSPlayerController player)
        => World.SteamId(player) != 0 ? World.SteamId(player) : (ulong)(World.Slot(player) + 1);
}
