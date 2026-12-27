using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Services;

namespace WCS2.Skills.Primitives;

// --- Crowd Control & Knockback Primitives ---

// Immobilizes a target (defaulting to victim) for "duration", respecting freeze immunity
// and guarding against stacking ("prevent_stack") via a slot/SteamID-validated expiry timer.
public sealed class FreezePrimitive : ISkillPrimitive
{
    public string Type => "freeze";

    internal static void Shatter(SkillWorld world, ISkillServices services, CCSPlayerController target)
    {
        if (world.IsAlive(target) && services.State.GetCustomData<bool>(target, SkillStateKeys.IsFrozen)
            && world.IsVisible(target) && world.CloneOrigin(target) is { } feet)
            services.Effects.PlaySkillFx(SkillFx.Fracture, feet);
    }


    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var victim = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(victim)) return;

        bool respectImmunity = SkillHelpers.ShouldRespectImmunity(ctx, action);
        if (SkillHelpers.ShouldBlockByUltimateImmunity(
                respectImmunity,
                world.IsUltimateImmune(ctx.Services, victim!),
                targetIsSelf: world.Slot(victim!) == world.Slot(ctx.Owner)))
        {
            ctx.Activated = false;
            string immunityLabel = action.GetString("immunity_label", ctx.Skill?.Name ?? "Freeze");
            world.ImmunityFeedback(ctx.Services, victim, $"Your Ultimate Immunity blocked {immunityLabel}!");
            return;
        }

        if (ctx.Services.State.IsFreezeImmune(victim!))
        {
            ctx.Activated = false;
            return;
        }

        bool preventStack = action.GetBool("prevent_stack", true);
        if (preventStack && ctx.Services.State.GetCustomData<bool>(victim!, SkillStateKeys.IsFrozen))
        {
            ctx.Activated = false;
            return;
        }

        float duration = Math.Max(0.1f, action.GetLevelFloat("duration", ctx.SkillLevel, 1.0f));
        var services = ctx.Services;
        int victimSlot = world.Slot(victim!);
        ulong victimSteamId = world.SteamId(victim);
        bool victimIsBot = world.IsBot(victim);

        services.State.CancelPlayerTimersBySlot(victimSlot, "guard_is_frozen");
        services.State.SetCustomData(victim, SkillStateKeys.IsFrozen, true);
        services.State.SetFreeze(victim, true, duration);
        bool ice = ctx.Skill?.Key != "bash";
        if (ice) SkillHelpers.FollowFx(world, services, victim, SkillFx.Frozen, duration);
        if (world.CloneOrigin(victim) is { } frozen)
            services.Effects.PlaySkillFx(ctx.Skill?.Key == "bash" ? SkillFx.Bash : SkillFx.IceArmor, frozen, ctx.Owner, timing: new(duration));

        services.State.SchedulePlayerTimer(victim, duration, () =>
        {
            var liveVic = world.Find(victimSlot);
            if (world.IsValidPlayer(liveVic) && world.IsBot(liveVic!) == victimIsBot && (victimIsBot || world.SteamId(liveVic) == victimSteamId))
            {
                if (ice) Shatter(world, services, liveVic);
                services.State.SetCustomData(liveVic, SkillStateKeys.IsFrozen, false);
            }
        }, repeat: false, tag: "guard_is_frozen");

        var start = world.CloneOrigin(ctx.Owner);
        var end = world.CloneOrigin(victim);
        if (end != null)
        {
            Color fxColor = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(240, 130, 230, 255));
            if (start != null)
            {
                ctx.Services.Effects.DrawJaggedLightning(
                    new Vector(start.X, start.Y, start.Z + 32f),
                    new Vector(end.X, end.Y, end.Z + 32f),
                    fxColor, width: 2.5f, duration: 0.5f, segments: 5, jitter: 18f);
            }
            ctx.Services.Effects.DrawCage(end, radius: 38f, height: 82f, color: fxColor, duration: Math.Clamp(duration, 0.5f, 3.0f), pillars: 6, width: 2.5f);
        }

        string centerMsg = action.GetString("center_message");
        if (!string.IsNullOrEmpty(centerMsg))
            ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(centerMsg, ctx, duration.ToString("0.#")));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintCenter(victim!, SkillHelpers.FormatMessage(victimMsg, ctx, duration.ToString("0.#")));
    }
}

// Roots (and optionally damages) up to "max_targets" enemies within "radius" of the caster;
// checks Ultimate Immunity and freeze immunity per target and refunds activation if none are affected.
public sealed class AoEFreezePrimitive : ISkillPrimitive
{
    public string Type => "aoe_freeze";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var origin = world.CloneOrigin(ctx.Owner);
        if (origin == null)
        {
            ctx.Activated = false;
            return;
        }

        float radius = action.GetLevelFloat("radius", ctx.SkillLevel, 250f);
        if (!float.IsFinite(radius) || radius <= 0f)
        {
            ctx.Activated = false;
            return;
        }
        float duration = Math.Max(0.25f, action.GetLevelFloat("duration", ctx.SkillLevel, 2.0f));
        float damage = Math.Max(0f, action.GetLevelFloat("damage", ctx.SkillLevel, 0f));
        bool ignoreArmor = action.IgnoresArmor();
        int maxTargets = action.GetLevelInt("max_targets", ctx.SkillLevel, 20);
        bool respectImmunity = action.GetBool("respect_immunity", true);
        bool drawCasterRing = action.GetBool("draw_caster_ring", true);
        string sound = action.GetString("sound");
        var style = SkillEffects.FreezeStyle(ctx.Skill?.Key);
        string immunityLabel = action.GetString("immunity_label", "Entangling Roots");
        string noTargetsMsg = action.GetString("no_targets_message", "No enemies within range to entangle.");
        string victimMsgTemplate = action.GetString("victim_message");
        string casterMsgTemplate = action.GetString("message");

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(ctx.Owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        var enemies = ctx.Services.Combat.GetPlayersInRadius(origin, radius, teamFilter: enemyTeam, exclude: ctx.Owner, aliveOnly: true);
        if (enemies.Count == 0)
        {
            ctx.Activated = false;
            if (!string.IsNullOrEmpty(noTargetsMsg))
                ctx.Services.Effects.PrintChat(ctx.Owner, noTargetsMsg);
            return;
        }

        Color beamColor = SkillHelpers.ReadColor(action, "beam_color", Color.FromArgb(255, 0, 160, 0));
        Color ringColor = SkillHelpers.ReadColor(action, "ring_color", Color.FromArgb(255, 0, 180, 0));

        int affected = 0;
        int cagesDrawn = 0;
        int immuneCount = 0;
        int freezeImmuneCount = 0;
        var casterPos = new Vector(origin.X, origin.Y, origin.Z + 38f);
        string durStr = duration.ToString("0.#");
        string dmgStr = ((int)Math.Round(damage)).ToString();

        // Process nearby enemies: apply optional damage before checking freeze immunity so freeze-immune
        // targets can still take damage, and track immunity counts for accurate refund feedback.
        foreach (var enemy in enemies)
        {
            if (affected >= maxTargets) break;
            if (!world.IsAlive(enemy)) continue;

            if (respectImmunity && world.IsUltimateImmune(ctx.Services, enemy))
            {
                immuneCount++;
                world.ImmunityFeedback(ctx.Services, enemy, $"Your Ultimate Immunity blocked {immunityLabel}!");
                continue;
            }

            bool didSomething = false;

            if (damage > 0f)
            {
                if (ctx.Services.Combat.DealDamage(enemy, ctx.Owner, damage, "world", ignoreArmor: ignoreArmor, damageType: action.ResolveDamageType()))
                    didSomething = true;
            }

            bool freezeImmune = ctx.Services.State.IsFreezeImmune(enemy);
            if (freezeImmune)
            {
                freezeImmuneCount++;
            }
            else if (world.IsAlive(enemy))
            {
                if (ctx.Services.State.GetCustomData<bool>(enemy, SkillStateKeys.IsFrozen))
                {
                    if (!didSomething)
                        ctx.Services.Effects.PrintChat(ctx.Owner, $"{world.Name(enemy)} is already frozen.");
                }
                else
                {
                    var services = ctx.Services;
                    int enemySlot = world.Slot(enemy);
                    ulong enemySteamId = world.SteamId(enemy);
                    bool enemyIsBot = world.IsBot(enemy);
                    services.State.CancelPlayerTimersBySlot(enemySlot, "guard_is_frozen");
                    services.State.SetCustomData(enemy, SkillStateKeys.IsFrozen, true);
                    services.State.SetFreeze(enemy, true, duration);
                    if (style == SkillFx.Frost) SkillHelpers.FollowFx(world, services, enemy, SkillFx.Frozen, duration);

                    services.State.SchedulePlayerTimer(enemy, duration, () =>
                    {
                        var liveEnemy = world.Find(enemySlot);
                        if (world.IsValidPlayer(liveEnemy) && world.IsBot(liveEnemy!) == enemyIsBot && (enemyIsBot || world.SteamId(liveEnemy) == enemySteamId))
                        {
                            if (style == SkillFx.Frost) FreezePrimitive.Shatter(world, services, liveEnemy);
                            services.State.SetCustomData(liveEnemy, SkillStateKeys.IsFrozen, false);
                        }
                    }, repeat: false, tag: "guard_is_frozen");

                    string vMsg = !string.IsNullOrEmpty(victimMsgTemplate)
                        ? SkillHelpers.FormatMessage(victimMsgTemplate, ctx, value: durStr, duration: durStr, damage: dmgStr)
                        : $"Entangled for {durStr}s!";
                    ctx.Services.Effects.PrintCenter(enemy, vMsg);
                    didSomething = true;
                }
            }

            if (!didSomething) continue;

            if (!string.IsNullOrEmpty(sound))
                ctx.Services.Effects.PlaySound(enemy, sound);

            var enemyPos = world.CloneOrigin(enemy);
            if (enemyPos != null)
            {
                ctx.Services.Effects.DrawBeamPoints(casterPos, new Vector(enemyPos.X, enemyPos.Y, enemyPos.Z + 38f), beamColor, 2.5f, 0.8f);
                if (cagesDrawn < 4)
                {
                    ctx.Services.Effects.DrawCage(enemyPos, radius: 38f, height: 82f, color: ringColor, duration: Math.Clamp(duration, 0.5f, 3.0f), pillars: 6, width: 2.5f);
                    if (style == SkillFx.Roots)
                        ctx.Services.Effects.PlaySkillFx(SkillFx.Roots, enemyPos,
                            cagesDrawn == 0 && !SkillHelpers.HasKey(action, "sound") ? ctx.Owner : null, timing: new(duration));
                    cagesDrawn++;
                }
            }

            affected++;
        }

        if (affected == 0)
        {
            if (immuneCount > 0)
                ctx.Services.Effects.PrintChat(ctx.Owner, "All nearby enemies are immune to ultimates!");
            else if (freezeImmuneCount > 0)
                ctx.Services.Effects.PrintChat(ctx.Owner, "All nearby enemies are immune to freeze!");
            ctx.Activated = false;
            return;
        }

        if (style == SkillFx.Rewind)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Clockwork, origin, ctx.Owner, timing: new(duration));
        if (style is SkillFx.Frost or SkillFx.Rewind)
            ctx.Services.Effects.PlaySkillFx(style.Value, origin, SkillHelpers.HasKey(action, "sound") ? null : ctx.Owner, timing: new(duration));

        if (drawCasterRing)
        {
            float endRadius = MathF.Max(40f, MathF.Min(radius, 250f));
            ctx.Services.Effects.DrawShockwave(origin, 35f, endRadius, ringColor, waves: 3, waveInterval: 0.10f, ringLife: 0.35f, width: 3.0f, zOffset: 20f);
            ctx.Services.Effects.SpawnParticle(origin, "particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf", MathF.Min(duration, 1.8f));
        }

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(ctx.Owner, sound);

        string cMsg = !string.IsNullOrEmpty(casterMsgTemplate)
            ? SkillHelpers.FormatMessage(casterMsgTemplate, ctx, value: durStr, duration: durStr, damage: dmgStr, count: affected.ToString())
            : $"Entangled {affected} enemy(s) for {durStr}s!";
        ctx.Services.Effects.PrintCenter(ctx.Owner, cMsg);
    }
}

// Applies a velocity impulse ("vx", "vy", "vz", "additive") to launch or knock back a target.
public sealed class PushPrimitive : ISkillPrimitive
{
    public string Type => "push";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(target)) return;

        bool respectImmunity = SkillHelpers.ShouldRespectImmunity(ctx, action);
        if (SkillHelpers.ShouldBlockByUltimateImmunity(
                respectImmunity,
                world.IsUltimateImmune(ctx.Services, target!),
                targetIsSelf: world.Slot(target!) == world.Slot(ctx.Owner)))
        {
            ctx.Activated = false;
            string immunityLabel = action.GetString("immunity_label", ctx.Skill?.Name ?? "Knockback");
            world.ImmunityFeedback(ctx.Services, target, $"Your Ultimate Immunity blocked {immunityLabel}!");
            return;
        }

        float vx = action.GetLevelFloat("vx", ctx.SkillLevel, 0f);
        float vy = action.GetLevelFloat("vy", ctx.SkillLevel, 0f);
        float vz = action.GetLevelFloat("vz", ctx.SkillLevel, 520f);
        bool additive = action.GetBool("additive", true);

        float outward = action.GetLevelFloat("outward", ctx.SkillLevel, 0);
        if (outward > 0 && world.CloneOrigin(ctx.Owner) is { } source)
            ctx.Services.Combat.PushDirection(target!, source, outward, vz);
        else
            ctx.Services.Combat.PushPlayer(target!, new Vector(vx, vy, vz), additive: additive);
        if (ctx.Skill?.Key == "belly_bounce" && world.CloneOrigin(ctx.Owner) is { } belly)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Bounce, belly, ctx.Owner);
        if (ctx.Skill?.Key == "impale" && world.CloneOrigin(target) is { } point)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Impale, point, ctx.Owner);

        var pos = world.CloneOrigin(target);
        if (pos != null)
        {
            ctx.Services.Effects.DrawBeamRing(pos, 75f, Color.FromArgb(200, 255, 40, 40), 3.0f, 0.5f, 14, 10f);
        }
    }
}

// --- Teleport & Dash Primitives ---

// Moves the caster toward their crosshair up to "range" via hull-traced teleport ("mode": "safe")
// or velocity launch ("mode": "push", "push_factor"); refunds activation if no valid destination exists.
public sealed class TeleportPrimitive : ISkillPrimitive
{
    public string Type => "teleport";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsAlive(owner))
        {
            ctx.Activated = false;
            return;
        }

        float range = action.GetLevelFloat("range", ctx.SkillLevel, 1200f);
        string mode = action.GetString("mode", "safe").ToLowerInvariant();
        bool rift = HumanRift.Selected(action, ctx.Race.Key, ctx.Skill?.Key);
        string sound = action.GetString("sound", rift ? HumanRift.Sound : "");
        Color fxColor = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(230, 150, 215, 255));
        var fromOrigin = world.CloneOrigin(owner);

        bool success;
        if (mode == "push")
        {
            var dest = ctx.Services.Teleport.GetCrosshairPoint(owner, Math.Min(range, 3000f));
            var origin = world.CloneOrigin(owner);
            if (dest != null && origin != null)
            {
                float factor = action.GetLevelFloat("push_factor", ctx.SkillLevel, 1.8f);
                var delta = new Vector(dest.X - origin.X, dest.Y - origin.Y, dest.Z - origin.Z);
                float dist = (float)Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z);
                float clampedDist = Math.Min(dist, range);
                if (dist > 1f)
                {
                    float scale = Math.Min(clampedDist * factor, 1600f) / dist;
                    var vel = new Vector(delta.X * scale, delta.Y * scale, Math.Max(delta.Z * scale, 220f));
                    ctx.Services.Combat.PushPlayer(owner, vel, additive: false);
                    success = true;
                }
                else
                {
                    success = false;
                }
            }
            else
            {
                success = false;
            }
        }
        else
        {
            // Safe hull-traced teleport toward crosshair up to range
            success = ctx.Services.Teleport.TeleportToCrosshair(owner, Math.Min(range, 5000f));
        }

        if (!success)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "Teleport failed — no safe destination in sight.");
            return;
        }

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.EmitSound(owner, sound);

        var landed = world.CloneOrigin(owner);
        if (landed != null)
        {
            if (rift && fromOrigin != null && ctx.Services.Effects.TryHumanRift(fromOrigin, landed)) return;
            if (fromOrigin != null)
            {
                float distSq = SwapPositionPrimitive.DistSq(fromOrigin, landed);
                if (distSq >= 16f * 16f && distSq <= 1600f * 1600f)
                {
                    ctx.Services.Effects.DrawJaggedLightning(
                        new Vector(fromOrigin.X, fromOrigin.Y, fromOrigin.Z + 35f),
                        new Vector(landed.X, landed.Y, landed.Z + 35f),
                        fxColor, width: 2.6f, duration: 0.55f, segments: 5, jitter: 20f);
                }
            }
            ctx.Services.Effects.DrawHelix(landed, radius: 42f, height: 88f, color: fxColor, secondaryColor: Color.FromArgb(220, 220, 245, 255), duration: 0.9f, width: 2.4f, doubleHelix: true, turns: 1.5f);
        }
    }
}

// Launches the caster along their eye forward vector ("force", "z_boost") while preserving
// existing upward momentum and spawning launch-origin particle effects.
public sealed class TeleportDashPrimitive : ISkillPrimitive
{
    public const string DefaultSound = "UIPanorama.equip_musicKit";
    public const string DefaultGlowParticle = "particles/ui/ui_electric_exp_glow.vpcf";
    public const string DefaultDistortParticle = "particles/explosions_fx/explosion_smokegrenade_distort.vpcf";

    public string Type => "teleport_dash";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var pawn = world.GetAlivePawn(owner);
        if (pawn == null || world.Origin(pawn) is not { } pawnOrigin)
        {
            ctx.Activated = false;
            return;
        }

        // Capture launch origin before applying dash velocity
        var origin = new Vector(pawnOrigin.X, pawnOrigin.Y, pawnOrigin.Z);

        float force = Math.Clamp(action.GetLevelFloat("force", ctx.SkillLevel, 1000f), 200f, 2500f);
        float zBoost = action.GetLevelFloat("z_boost", ctx.SkillLevel, 150f);

        // Source 2 AngleVectors forward calculation (negative pitch looks up)
        var eyeAngles = world.Angles(pawn);
        float pitchRad = eyeAngles.X * (MathF.PI / 180f);
        float yawRad = eyeAngles.Y * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitchRad);

        float velX = cosPitch * MathF.Cos(yawRad) * force;
        float velY = cosPitch * MathF.Sin(yawRad) * force;
        float velZ = -MathF.Sin(pitchRad) * force;

        float currentVelZ = world.VerticalSpeed(pawn);
        var newVel = new Vector(velX, velY, MathF.Max(currentVelZ, velZ + zBoost));

        world.Move(pawn, null, null, newVel);
        ctx.Services.Effects.DrawPlayerTrail(owner, Color.FromArgb(230, 160, 240, 255), duration: 0.55f, interval: 0.08f, segmentLife: 0.45f, width: 3.0f, zOffset: 36f);

        string sound = action.GetString("sound", DefaultSound);
        float soundVolume = Math.Clamp(action.GetLevelFloat("sound_volume", ctx.SkillLevel, 0.5f), 0.05f, 1.0f);
        if (!string.IsNullOrWhiteSpace(sound))
        {
            ctx.Services.Effects.EmitSound(owner, sound, soundVolume);
        }

        int particleCount = Math.Clamp(action.GetLevelInt("particle_count", ctx.SkillLevel, 2), 0, 4);
        string glowParticle = action.GetString("glow_particle", DefaultGlowParticle);
        float glowDuration = action.GetLevelFloat("glow_duration", ctx.SkillLevel, 3.0f);
        string distortParticle = action.GetString("distort_particle", DefaultDistortParticle);
        float distortDuration = action.GetLevelFloat("distort_duration", ctx.SkillLevel, 2.0f);

        for (int i = 0; i < particleCount; i++)
        {
            if (!string.IsNullOrWhiteSpace(glowParticle))
            {
                ctx.Services.Effects.SpawnParticle(
                    new Vector(origin.X, origin.Y, origin.Z + 20f),
                    glowParticle,
                    glowDuration);
            }
            if (!string.IsNullOrWhiteSpace(distortParticle))
            {
                ctx.Services.Effects.SpawnParticle(
                    new Vector(origin.X, origin.Y, origin.Z),
                    distortParticle,
                    distortDuration);
            }
        }

        ctx.Activated = true;
    }
}

// Equips a mid-air jump-triggered dash buff ("force", "cooldown", "min_z", "air_delay",
// "grace_period", "duration") on the target's transient player state.
public sealed class AirDashPrimitive : ISkillPrimitive
{
    public const string DefaultSound = "Default.WalkJump";

    public string Type => "air_dash";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float force = Math.Clamp(action.GetLevelFloat("force", ctx.SkillLevel, 800f), 200f, 2500f);
        float cooldown = Math.Clamp(action.GetLevelFloat("cooldown", ctx.SkillLevel, 4.0f), 0f, 60f);
        float minZ = Math.Clamp(action.GetLevelFloat("min_z", ctx.SkillLevel, 0.275f), 0f, 1.0f);
        float airDelay = Math.Clamp(action.GetLevelFloat("air_delay", ctx.SkillLevel, 0.12f), 0.02f, 1.0f);
        float gracePeriod = Math.Clamp(action.GetLevelFloat("grace_period", ctx.SkillLevel, 0.20f), 0f, 2.0f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        string sound = action.GetString("sound", DefaultSound);
        float soundVolume = Math.Clamp(action.GetLevelFloat("sound_volume", ctx.SkillLevel, 0.5f), 0.05f, 1.0f);
        string rawMessage = action.GetString("message");
        string message = string.IsNullOrEmpty(rawMessage)
            ? string.Empty
            : SkillHelpers.FormatMessage(rawMessage, ctx, value: ((int)Math.Round(force)).ToString(), duration: duration.ToString("0.#"));

        var cfg = new AirDashConfig(
            Force: force,
            Cooldown: cooldown,
            MinZ: minZ,
            AirPressDelay: airDelay,
            GracePeriod: gracePeriod,
            Sound: sound,
            SoundVolume: soundVolume,
            Message: message);

        ctx.Services.State.SetAirDash(target!, cfg, duration);
        if (ctx.Trigger != SkillTrigger.PlayerSpawn)
        {
            ctx.Services.Effects.DrawPlayerTrail(target!, Color.FromArgb(230, 160, 240, 255), duration: 0.55f, interval: 0.08f, segmentLife: 0.45f, width: 3.0f, zOffset: 36f);
        }
        ctx.Activated = true;
    }
}

// --- Respawn & Revival Primitives ---

// Schedules a delayed self-reincarnation ("delay", "at_death_origin", "restore_weapons", "countdown"),
// deduplicated via RoundTracker and guarded against round transitions, disconnects, and team swaps.
public sealed class RespawnPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal RespawnPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "respawn";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsValidPlayer(owner) || !SkillHelpers.IsPlayableTeam(world.Team(owner)) || !_roundTracker.IsRoundActive)
            return;

        // Prevent duplicate queued respawns (e.g. Phoenix + Reincarnation) using round-scoped tracker (survives ResetTransientState)
        if (_roundTracker.IsPendingRespawn(world.Slot(owner)))
            return;

        int maxPerRound = action.GetLevelInt("max_per_round", ctx.SkillLevel, 0);
        string procKey = $"respawn_{ctx.Skill?.Key ?? "item"}";
        if (maxPerRound > 0 && ctx.Services.State.GetRoundProcCount(world.Slot(owner), procKey) >= maxPerRound)
            return;

        float rawDelay = action.GetLevelFloat("delay", ctx.SkillLevel, 3.0f);
        float delay = float.IsFinite(rawDelay) ? Math.Clamp(rawDelay, 0.1f, 15.0f) : 3.0f;
        bool atDeathOrigin = action.GetBool("at_death_origin", true);
        bool restoreWeapons = action.GetBool("restore_weapons", false);
        bool countdown = action.GetBool("countdown", true);
        string customMessage = action.GetString("message");
        Color ringColor = SkillHelpers.ReadColor(action, "ring_color", Color.FromArgb(220, 255, 71, 36));

        // Snapshot player identity, team, death location, and weapon loadout before scheduling timers
        int ownerSlot = world.Slot(owner);
        ulong ownerSteamId = world.SteamId(owner);
        bool ownerIsBot = world.IsBot(owner);
        CsTeam originalTeam = world.Team(owner);
        var deathOrigin = atDeathOrigin ? world.CloneOrigin(owner) : null;
        var savedWeapons = restoreWeapons ? ctx.Services.Weapons.SnapshotWeapons(owner) : null;
        int capturedRound = _roundTracker.CurrentRoundId;
        var services = ctx.Services;

        _roundTracker.MarkPendingRespawn(ownerSlot);
        if (maxPerRound > 0)
            services.State.IncrementRoundProcCount(ownerSlot, procKey);

        string chatNotice = !string.IsNullOrEmpty(customMessage)
            ? SkillHelpers.FormatMessage(customMessage, ctx, value: ((int)Math.Ceiling(delay)).ToString(), duration: delay.ToString("0.#"))
            : $"Reincarnation! You will respawn in {(int)Math.Ceiling(delay)} seconds.";
        services.Effects.PrintChat(owner, chatNotice);

        if (deathOrigin != null)
        {
            services.Effects.DrawPillar(deathOrigin, radius: 44f, height: 120f, color: ringColor, duration: Math.Clamp(delay, 0.8f, 3.0f), rays: 4, width: 3.0f);
        }

        if (countdown && delay >= 1.5f)
        {
            int secs = (int)Math.Ceiling(delay);
            for (int remaining = secs; remaining >= 1; remaining--)
            {
                int rem = remaining;
                float t = delay - rem;
                if (t <= 0.05f)
                {
                    services.Effects.PrintCenter(owner, $"Respawning in {rem}...");
                }
                else
                {
                    services.AddTimer(t, () =>
                    {
                        if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive) return;
                        var live = world.Find(ownerSlot);
                        if (!world.IsValidPlayer(live) || world.IsAlive(live)) return;
                        if (world.IsBot(live!) != ownerIsBot || (!ownerIsBot && world.SteamId(live) != ownerSteamId) || world.Team(live) != originalTeam) return;
                        services.Effects.PrintCenter(live, $"Respawning in {rem}...");
                    }, TimerFlags.STOP_ON_MAPCHANGE);
                }
            }
        }

        // Final respawn timer: clear pending slot and re-verify round, death state, identity, and team
        services.AddTimer(delay, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                return;

            _roundTracker.ClearPendingRespawn(ownerSlot);

            var live = world.Find(ownerSlot);
            if (!world.IsValidPlayer(live) || world.IsAlive(live))
                return;
            if (world.IsBot(live!) != ownerIsBot || (!ownerIsBot && world.SteamId(live) != ownerSteamId) || world.Team(live) != originalTeam)
                return;

            if (services.Teleport.RespawnPlayer(live, deathOrigin, savedWeapons))
            {
                services.Effects.PrintCenter(live, "You have been reincarnated!");
                var spawnOrigin = world.CloneOrigin(live) ?? deathOrigin;
                if (spawnOrigin != null)
                {
                    services.Effects.PlaySkillFx(SkillFx.Revive, spawnOrigin, live);
                    services.Effects.DrawPillar(spawnOrigin, radius: 46f, height: 130f, color: ringColor, duration: 1.2f, rays: 4, width: 3.5f);
                    services.Effects.DrawHelix(spawnOrigin, radius: 50f, height: 100f, color: ringColor, secondaryColor: Color.FromArgb(230, 255, 220, 130), duration: 1.3f, width: 2.6f, doubleHelix: true, turns: 1.5f);
                    services.Effects.SpawnParticle(new Vector(spawnOrigin.X, spawnOrigin.Y, spawnOrigin.Z + 20f), "particles/ui/ui_electric_exp_glow.vpcf", 1.5f);
                }
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }
}

// Revives up to "count" randomly chosen dead teammates (disabled in FFA), optionally spawning them
// at the caster ("at_caster") with a custom post-spawn HP override ("health").
public sealed class ReviveTeammatePrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal ReviveTeammatePrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "revive_teammate";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsValidPlayer(owner) || !SkillHelpers.IsPlayableTeam(world.Team(owner)) || !_roundTracker.IsRoundActive)
        {
            ctx.Activated = false;
            return;
        }

        if (ctx.Services.Sessions.IsFriendlyFireAllowed())
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "Cannot revive teammates in FFA mode!");
            return;
        }

        var deadMates = world.DeadPlayers()
            .Where(p => world.Team(p) == world.Team(owner)
                && world.Slot(p) != world.Slot(owner)
                && !_roundTracker.IsPendingRespawn(world.Slot(p)))
            .ToList();

        if (deadMates.Count == 0)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "No dead teammates to revive!");
            return;
        }

        int count = Math.Max(1, action.GetLevelInt("count", ctx.SkillLevel, 1));
        bool atCaster = action.GetBool("at_caster", false);
        int spawnHp = action.GetLevelInt("health", ctx.SkillLevel, 0);
        Vector? casterOrigin = atCaster ? world.CloneOrigin(owner) : null;

        // Fisher-Yates shuffle for fair random selection
        var rng = ctx.Services.Rng;
        for (int i = deadMates.Count - 1; i > 0; i--)
        {
            int j = rng.Next(i + 1);
            (deadMates[i], deadMates[j]) = (deadMates[j], deadMates[i]);
        }

        int revived = 0;
        var services = ctx.Services;
        foreach (var mate in deadMates)
        {
            if (revived >= count)
                break;

            if (!services.Teleport.RespawnPlayer(mate, atOrigin: casterOrigin))
                continue;

            revived++;
            if (spawnHp > 0)
            {
                // Defer HP override by one frame so engine respawn initialization does not clobber it
                int mateSlot = world.Slot(mate);
                ulong mateSteamId = world.SteamId(mate);
                bool mateIsBot = world.IsBot(mate);
                int capturedRound = _roundTracker.CurrentRoundId;
                services.RunNextFrame(() =>
                {
                    if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                        return;
                    var liveMate = world.Find(mateSlot);
                    if (world.IsAlive(liveMate)
                        && world.IsBot(liveMate!) == mateIsBot
                        && (mateIsBot || world.SteamId(liveMate) == mateSteamId))
                    {
                        services.State.SetHealth(liveMate, spawnHp, add: false, updateMaxHealth: true);
                    }
                });
            }

            services.Effects.PrintChat(owner, $"Revived teammate {world.Name(mate)}!");
            services.Effects.PrintChat(mate, $"You were revived by {world.Name(owner)}!");
            services.Effects.PrintCenter(mate, $"Revived by {world.Name(owner)}!");
            services.NotifyTeammateRevived(owner, mate);

            var fxOrigin = world.CloneOrigin(mate) ?? casterOrigin;
            if (fxOrigin != null)
            {
                services.Effects.PlaySkillFx(ctx.Skill?.Key == "mass_resurrection" ? SkillFx.Sunbeam : SkillFx.Revive, fxOrigin, mate);
                Color revivePrimary = Color.FromArgb(230, 80, 255, 160);
                Color reviveSecondary = Color.FromArgb(230, 180, 255, 210);
                services.Effects.DrawPillar(fxOrigin, radius: 46f, height: 130f, color: revivePrimary, duration: 1.2f, rays: 4, width: 3.5f);
                services.Effects.DrawHelix(fxOrigin, radius: 52f, height: 100f, color: revivePrimary, secondaryColor: reviveSecondary, duration: 1.3f, width: 2.6f, doubleHelix: true, turns: 1.5f);
                services.Effects.SpawnParticle(new Vector(fxOrigin.X, fxOrigin.Y, fxOrigin.Z + 20f), "particles/ui/ui_electric_exp_glow.vpcf", 1.5f);
            }
        }

        if (revived == 0)
        {
            ctx.Activated = false;
            services.Effects.PrintChat(owner, "Could not revive any teammate.");
            return;
        }

        ctx.Activated = true;
    }
}

// --- Disorientation & Advanced Spatial Primitives ---

// Applies a camera screen-shake effect ("amplitude", "frequency", "duration") to a target.
public sealed class ShakePrimitive : ISkillPrimitive
{
    public string Type => "shake";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(target)) return;

        float amplitude = action.GetLevelFloat("amplitude", ctx.SkillLevel, 15f);
        float frequency = action.GetLevelFloat("frequency", ctx.SkillLevel, 13f);
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 3.0f);

        ctx.Services.Effects.SendShake(target!, amplitude, frequency, duration);
        if (ctx.Skill?.Key == "earthquake" && world.CloneOrigin(target) is { } point)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Quake, point, ctx.Owner, timing: new(duration));

        string attackerMsg = action.GetString("attacker_message");
        if (!string.IsNullOrEmpty(attackerMsg) && world.IsValidPlayer(ctx.Owner))
            ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(attackerMsg, ctx, duration.ToString("0.#")));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintCenter(target!, SkillHelpers.FormatMessage(victimMsg, ctx, duration.ToString("0.#")));
    }
}

// Sends a colored screen fade ("color", "duration", "hold_ratio") with optional paired screen shake.
public sealed class FadePrimitive : ISkillPrimitive
{
    public string Type => "fade";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(target)) return;

        Color color = SkillHelpers.ReadColor(action, "color", Color.FromArgb(175, 60, 200, 210));
        float duration = Math.Max(0.2f, action.GetLevelFloat("duration", ctx.SkillLevel, 1.5f));
        float holdRatio = Math.Clamp(action.GetLevelFloat("hold_ratio", ctx.SkillLevel, 0.7f), 0.1f, 0.95f);

        int holdMs = (int)Math.Round(duration * holdRatio * 1000f);
        int fadeMs = (int)Math.Round(duration * (1f - holdRatio) * 1000f);
        ctx.Services.Effects.SendFade(target!, color, fadeMs, holdMs);
        if (ctx.Skill?.Key is "banish" or "blinding_flash" && world.CloneOrigin(target) is { } point)
            ctx.Services.Effects.PlaySkillFx(ctx.Skill.Key == "banish" ? SkillFx.Banish : SkillFx.Flash, point, ctx.Owner);

        float shakeAmp = action.GetLevelFloat("shake_amplitude", ctx.SkillLevel, 0f);
        if (shakeAmp > 0f)
        {
            float shakeFreq = action.GetLevelFloat("shake_frequency", ctx.SkillLevel, 8f);
            ctx.Services.Effects.SendShake(target!, shakeAmp, shakeFreq, duration);
        }

        string attackerMsg = action.GetString("attacker_message");
        if (!string.IsNullOrEmpty(attackerMsg) && world.IsValidPlayer(ctx.Owner))
            ctx.Services.Effects.PrintChat(ctx.Owner, SkillHelpers.FormatMessage(attackerMsg, ctx, duration.ToString("0.#")));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(victimMsg, ctx, duration.ToString("0.#")));
    }
}

// Teleports the caster back to their recorded position/angles "seconds" ago, optionally restoring
// health ("restore_health", "only_higher_health", "max_health_restore") and clearing rewind history.
public sealed class RewindPrimitive : ISkillPrimitive
{
    public string Type => "rewind";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var pawn = world.GetAlivePawn(owner);
        if (pawn == null)
        {
            ctx.Activated = false;
            return;
        }

        float seconds = Math.Clamp(action.GetLevelFloat("seconds", ctx.SkillLevel, 3.0f), 0.5f, 12.0f);
        bool restoreHealth = action.GetBool("restore_health", true);
        bool onlyHigherHealth = action.GetBool("only_higher_health", true);
        int maxHealthRestore = action.GetLevelInt("max_health_restore", ctx.SkillLevel, 0);
        string sound = action.GetString("sound");
        Color beamColor = SkillHelpers.ReadColor(action, "beam_color", Color.FromArgb(255, 100, 220, 255));
        Color fadeColor = SkillHelpers.ReadColor(action, "fade_color", Color.FromArgb(80, 120, 220, 255));

        if (!ctx.Services.State.TryGetRewindSnapshot(owner, seconds, out var snap))
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "Not enough time history to rewind yet.");
            return;
        }

        var fromOrigin = world.CloneOrigin(owner);
        if (!ctx.Services.Teleport.TeleportSafe(owner, snap.Origin, snap.Angles, Vector.Zero))
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "Rewind destination is blocked!");
            return;
        }

        // Restore recorded HP (only_higher_health prevents rewinding to a lower HP than current)
        int healedHp = 0;
        if (restoreHealth && snap.Health > 0)
        {
            int curHp = world.HealthOf(pawn);
            int targetHp = onlyHigherHealth ? Math.Max(curHp, snap.Health) : snap.Health;
            if (maxHealthRestore > 0)
                targetHp = Math.Min(targetHp, maxHealthRestore);
            targetHp = Math.Max(1, targetHp);
            if (targetHp != curHp)
            {
                healedHp = Math.Max(0, targetHp - curHp);
                ctx.Services.State.SetHealth(owner, targetHp, add: false, updateMaxHealth: targetHp > world.MaxHealthOf(pawn));
            }
        }

        // Capture the route in reverse before clearing the history. Never replay gameplay.
        if (fromOrigin != null)
        {
            var route = new List<Vector>(8);
            for (int i = 1; i < 8; i++)
                if (ctx.Services.State.TryGetRewindSnapshot(owner, seconds * i / 8f, out var sample))
                    route.Add(sample.Origin);
            route.Add(snap.Origin);
            ctx.Services.Effects.PlaySkillFx(SkillFx.Rewind, fromOrigin,
                SkillHelpers.HasKey(action, "sound") ? null : owner, history: route);
        }

        // Wipe history after a successful rewind so consecutive casts cannot jump back to stale positions
        ctx.Services.State.ClearRewindHistory(owner);

        if (fromOrigin != null && SwapPositionPrimitive.DistSq(fromOrigin, snap.Origin) <= 1600f * 1600f)
        {
            ctx.Services.Effects.DrawJaggedLightning(
                new Vector(fromOrigin.X, fromOrigin.Y, fromOrigin.Z + 35f),
                new Vector(snap.Origin.X, snap.Origin.Y, snap.Origin.Z + 35f),
                beamColor, width: 3.0f, duration: 0.65f, segments: 5, jitter: 22f);
        }
        ctx.Services.Effects.DrawHelix(snap.Origin, radius: 46f, height: 90f, color: beamColor, secondaryColor: null, duration: 1.0f, width: 2.5f, doubleHelix: true, turns: 1.5f);
        ctx.Services.Effects.SpawnParticle(snap.Origin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);
        ctx.Services.Effects.SendFade(owner, fadeColor, 300, 100);
        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(owner, sound);

        string msg = action.GetString("message");
        string secStr = seconds.ToString("0.#");
        if (!string.IsNullOrEmpty(msg))
        {
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(msg, ctx, value: secStr, duration: secStr, heal: healedHp.ToString()));
        }
        else
        {
            ctx.Services.Effects.PrintCenter(owner, healedHp > 0
                ? $"Rewound {secStr}s (+{healedHp} HP)!"
                : $"Rewound {secStr}s!");
        }
    }
}

// Creates an instant or sustained ("duration", "interval") gravity well at crosshair or caster ("mode")
// that pulls enemies inward ("radius", "force", "z_lift") and optionally deals pulse "damage".
public sealed class VortexPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal VortexPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "vortex";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsAlive(owner))
        {
            ctx.Activated = false;
            return;
        }

        string mode = action.GetString("mode", "crosshair").Trim().ToLowerInvariant();
        float maxDistance = Math.Clamp(action.GetLevelFloat("max_distance", ctx.SkillLevel, 1400f), 100f, 4000f);
        float radius = Math.Clamp(action.GetLevelFloat("radius", ctx.SkillLevel, 300f), 50f, 1200f);
        float force = Math.Clamp(action.GetLevelFloat("force", ctx.SkillLevel, 550f), 100f, 1500f);
        float zLift = Math.Clamp(action.GetLevelFloat("z_lift", ctx.SkillLevel, 180f), 0f, 500f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        float interval = Math.Clamp(action.GetLevelFloat("interval", ctx.SkillLevel, 0.25f), 0.1f, 2.0f);
        float damagePerPulse = MathF.Max(0f, action.GetLevelFloat("damage", ctx.SkillLevel, 0f));
        bool respectImmunity = SkillHelpers.ShouldRespectImmunity(ctx, action);
        string sound = action.GetString("sound");
        string particle = action.GetString("particle", "particles/explosions_fx/explosion_smokegrenade_distort.vpcf");
        Color ringColor = SkillHelpers.ReadColor(action, "ring_color", Color.FromArgb(255, 160, 80, 255));

        Vector? center = mode == "self"
            ? world.CloneOrigin(owner)
            : ctx.Services.Teleport.GetCrosshairPoint(owner, maxDistance);

        if (center == null)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "No valid target location for Vortex.");
            return;
        }

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        var services = ctx.Services;
        int ownerSlot = world.Slot(owner);
        ulong ownerSteamId = world.SteamId(owner);
        bool ownerIsBot = world.IsBot(owner);
        string ownerRaceKey = ctx.OwnerSession.CurrentRaceKey;
        bool isRaceSkill = ctx.Skill != null;
        var notifiedImmuneSlots = new HashSet<int>();

        // Executes one pull + damage pulse; uses a 24-unit center deadzone to prevent target jitter
        // and deduplicates immunity chat warnings across ticks via notifiedImmuneSlots.
        int PullPulse(CCSPlayerController liveOwner, Vector pullCenter, float elapsed)
        {
            var enemies = services.Combat.GetPlayersInRadius(pullCenter, radius, teamFilter: enemyTeam, exclude: liveOwner, aliveOnly: true);
            int pulled = 0;
            foreach (var enemy in enemies)
            {
                if (!world.IsAlive(enemy)) continue;
                if (respectImmunity && world.IsUltimateImmune(services, enemy))
                {
                    if (notifiedImmuneSlots.Add(world.Slot(enemy)))
                        services.Effects.PrintChat(enemy, "Your Ultimate Immunity blocked Vortex!");
                    continue;
                }

                var ePawn = world.GetAlivePawn(enemy);
                var eOrigin = world.Origin(ePawn);
                if (ePawn == null || eOrigin == null) continue;

                float dx = pullCenter.X - eOrigin.X;
                float dy = pullCenter.Y - eOrigin.Y;
                float dz = (pullCenter.Z + 20f) - eOrigin.Z;
                float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (dist > 24f)
                {
                    float inv = 1f / dist;
                    float scale = MathF.Min(1f, dist / 120f);
                    var pullVel = new Vector(
                        dx * inv * force * scale,
                        dy * inv * force * scale,
                        MathF.Max(dz * inv * force * 0.5f, zLift));
                    world.Move(ePawn, null, null, pullVel);
                }

                if (damagePerPulse > 0f && world.IsAlive(liveOwner))
                {
                    services.Combat.DealDamage(enemy, liveOwner, damagePerPulse, "world", ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType());
                }
                pulled++;
            }

            if (pulled > 0 || duration > 0.01f)
            {
                // Only a validated pull can start another visual slice. The final
                // damage tick at the deadline must not create another full burst.
                var timing = duration > 0.01f ? new SkillFxTiming(duration, elapsed, interval) : new SkillFxTiming(0.6f);
                if (timing.Remaining > 0.01f)
                {
                    services.Effects.PlaySkillFx(SkillFx.Vortex, pullCenter,
                        elapsed == 0 && !SkillHelpers.HasKey(action, "sound") ? liveOwner : null, timing: timing);
                    float startRadius = MathF.Max(40f, MathF.Min(radius, 240f));
                    if (timing.Remaining >= 0.22f)
                        services.Effects.DrawShockwave(pullCenter, startRadius, 30f, ringColor, waves: 2, waveInterval: 0.10f,
                            ringLife: MathF.Min(timing.Remaining - 0.10f, MathF.Max(0.30f, interval + 0.10f)), width: 2.8f, zOffset: 22f);
                }
            }
            return pulled;
        }

        int initialPulled = PullPulse(owner, center, 0f);
        if (duration <= 0.01f && initialPulled == 0)
        {
            ctx.Activated = false;
            services.Effects.PrintCenter(owner, "No enemies within Vortex radius.");
            return;
        }

        float visualDuration = duration > 0.01f ? duration : 0.6f;
        services.Effects.DrawPillar(center, radius: 34f, height: 125f, color: ringColor, duration: visualDuration, rays: 4, width: 3.2f);

        if (!string.IsNullOrWhiteSpace(particle))
            services.Effects.SpawnParticle(center, particle, visualDuration);
        if (!string.IsNullOrEmpty(sound))
            services.Effects.PlaySound(owner, sound);

        // Sustained vortex: repeat pulses until duration expires or round/owner/race state becomes invalid
        if (duration > 0.01f)
        {
            int capturedRound = _roundTracker.CurrentRoundId;
            float elapsed = 0f;
            bool stopped = false;
            string tag = $"vortex_{ctx.Skill?.Key ?? "item"}";
            var fixedCenter = new Vector(center.X, center.Y, center.Z);

            services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
            services.State.SchedulePlayerTimer(owner, interval, () =>
            {
                if (stopped)
                    return;

                elapsed += interval;
                var liveOwner = world.Find(ownerSlot);
                bool ownerValid = world.IsAlive(liveOwner)
                    && world.IsBot(liveOwner!) == ownerIsBot
                    && (ownerIsBot || world.SteamId(liveOwner) == ownerSteamId);
                if (ownerValid && isRaceSkill)
                {
                    var liveSession = services.Sessions.GetSession(liveOwner!);
                    if (liveSession == null || !liveSession.CurrentRaceKey.Equals(ownerRaceKey, StringComparison.OrdinalIgnoreCase))
                        ownerValid = false;
                }

                if (capturedRound != _roundTracker.CurrentRoundId
                    || !_roundTracker.IsRoundActive
                    || !ownerValid
                    || elapsed > duration + 0.01f)
                {
                    stopped = true;
                    services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
                    return;
                }

                Vector liveCenter = mode == "self" ? (world.CloneOrigin(liveOwner) ?? fixedCenter) : fixedCenter;
                PullPulse(liveOwner!, liveCenter, elapsed);

                if (elapsed >= duration)
                {
                    stopped = true;
                    services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
                }
            }, repeat: true, tag: tag);
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg))
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(msg, ctx, count: initialPulled.ToString(), duration: duration.ToString("0.#")));
        else
            ctx.Services.Effects.PrintCenter(owner, duration > 0.01f ? $"Vortex active ({duration:0.#}s)!" : $"Vortex pulled {initialPulled} enemy(s)!");
    }
}

// Locks onto the enemy closest to the caster's crosshair ("aim_cone_degrees", "max_distance", "require_los")
// and safely teleports behind (or flanking) them facing their back ("back_distance", "respect_immunity").
public sealed class ShadowStepPrimitive : ISkillPrimitive
{
    public string Type => "shadow_step";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var ownerPawn = world.GetAlivePawn(owner);
        var ownerOrigin = world.Origin(ownerPawn);
        if (ownerPawn == null || ownerOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        float maxDistance = Math.Clamp(action.GetLevelFloat("max_distance", ctx.SkillLevel, 1500f), 150f, 4000f);
        float aimConeDeg = Math.Clamp(action.GetLevelFloat("aim_cone_degrees", ctx.SkillLevel, 12.0f), 2.0f, 45.0f);
        float backDistance = Math.Clamp(action.GetLevelFloat("back_distance", ctx.SkillLevel, 64f), 36f, 140f);
        bool requireLos = action.GetBool("require_los", true);
        bool respectImmunity = action.GetBool("respect_immunity", true);
        string sound = action.GetString("sound");
        Color beamColor = SkillHelpers.ReadColor(action, "beam_color", Color.FromArgb(255, 160, 60, 255));

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        // Compute caster aim forward unit vector
        var view = world.Angles(ownerPawn);
        float pitchRad = view.X * (MathF.PI / 180f);
        float yawRad = view.Y * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitchRad);
        float fx = cosPitch * MathF.Cos(yawRad);
        float fy = cosPitch * MathF.Sin(yawRad);
        float fz = -MathF.Sin(pitchRad);
        float minCos = MathF.Cos(aimConeDeg * (MathF.PI / 180f));
        var eyeOrigin = new Vector(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z + 64f);

        CCSPlayerController? bestTarget = null;
        float bestCos = minCos;
        float maxDistSq = maxDistance * maxDistance;

        foreach (var candidate in ctx.Services.Sessions.GetAlivePlayers(enemyTeam))
        {
            if (world.Slot(candidate) == world.Slot(owner) || !world.IsAlive(candidate)) continue;
            var cPawn = world.GetAlivePawn(candidate);
            var cOrigin = world.Origin(cPawn);
            if (cPawn == null || cOrigin == null) continue;

            var cCenter = new Vector(cOrigin.X, cOrigin.Y, cOrigin.Z + 40f);
            float dx = cCenter.X - eyeOrigin.X;
            float dy = cCenter.Y - eyeOrigin.Y;
            float dz = cCenter.Z - eyeOrigin.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (distSq < 1f || distSq > maxDistSq) continue;

            float inv = 1f / MathF.Sqrt(distSq);
            float dot = (dx * fx + dy * fy + dz * fz) * inv;
            if (dot < bestCos) continue;

            if (requireLos && !ctx.Services.Teleport.HasLineOfSight(owner, cCenter))
                continue;

            bestCos = dot;
            bestTarget = candidate;
        }

        if (bestTarget == null)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "Aim at an enemy in range to Shadow Step.");
            return;
        }

        if (respectImmunity && world.IsUltimateImmune(ctx.Services, bestTarget))
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, $"{world.Name(bestTarget)} is immune to ultimates!");
            world.ImmunityFeedback(ctx.Services, bestTarget, "Your Ultimate Immunity blocked Shadow Step!");
            return;
        }

        var targetPawn = world.GetAlivePawn(bestTarget);
        var targetOrigin = world.Origin(targetPawn);
        if (targetPawn == null || targetOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        // Compute candidate positions behind enemy (and flank fallbacks if their back is against a wall)
        float tYawRad = world.Angles(targetPawn).Y * (MathF.PI / 180f);
        float tFwdX = MathF.Cos(tYawRad);
        float tFwdY = MathF.Sin(tYawRad);
        float tRightX = tFwdY;
        float tRightY = -tFwdX;

        Vector[] candidates =
        [
            new Vector(targetOrigin.X - tFwdX * backDistance, targetOrigin.Y - tFwdY * backDistance, targetOrigin.Z + 4f),
            new Vector(targetOrigin.X - tFwdX * (backDistance * 0.75f) + tRightX * 42f, targetOrigin.Y - tFwdY * (backDistance * 0.75f) + tRightY * 42f, targetOrigin.Z + 4f),
            new Vector(targetOrigin.X - tFwdX * (backDistance * 0.75f) - tRightX * 42f, targetOrigin.Y - tFwdY * (backDistance * 0.75f) - tRightY * 42f, targetOrigin.Z + 4f)
        ];

        // Try direct rear spot first, then left/right flanks, rotating caster yaw to face the target
        var fromOrigin = new Vector(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z);
        Vector? landed = null;
        foreach (var pos in candidates)
        {
            float lookYaw = MathF.Atan2(targetOrigin.Y - pos.Y, targetOrigin.X - pos.X) * (180f / MathF.PI);
            var faceEnemy = new QAngle(0f, lookYaw, 0f);
            if (ctx.Services.Teleport.TeleportSafe(owner, pos, faceEnemy, Vector.Zero))
            {
                landed = pos;
                break;
            }
        }

        if (landed == null)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "No safe space behind target for Shadow Step!");
            return;
        }

        ctx.Services.Effects.PlaySkillFx(SkillFx.Shadow, fromOrigin, SkillHelpers.HasKey(action, "sound") ? null : owner);
        ctx.Services.Effects.PlaySkillFx(SkillFx.Shadow, landed);
        if (SwapPositionPrimitive.DistSq(fromOrigin, landed) <= 1600f * 1600f)
        {
            ctx.Services.Effects.DrawJaggedLightning(
                new Vector(fromOrigin.X, fromOrigin.Y, fromOrigin.Z + 35f),
                new Vector(landed.X, landed.Y, landed.Z + 35f),
                beamColor, width: 2.6f, duration: 0.55f, segments: 5, jitter: 20f);
        }
        ctx.Services.Effects.DrawHelix(landed, radius: 40f, height: 86f, color: beamColor, secondaryColor: null, duration: 0.85f, width: 2.4f, doubleHelix: true, turns: 1.5f);
        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(owner, sound);

        string targetName = world.Name(bestTarget);
        string msg = action.GetString("message");
        ctx.Services.Effects.PrintCenter(owner, !string.IsNullOrEmpty(msg)
            ? SkillHelpers.FormatMessage(msg, ctx, victimName: targetName)
            : $"Shadow Stepped behind {targetName}!");

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintCenter(bestTarget, SkillHelpers.FormatMessage(victimMsg, ctx, victimName: targetName));
    }
}

// Exchanges world positions (and optionally view angles) between the caster and an enemy target
// (victim on hit, or crosshair-aimed enemy within "range"), rolling back safely if either teleport fails.
public sealed class SwapPositionPrimitive : ISkillPrimitive
{
    public string Type => "swap_position";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var ownerPawn = world.GetAlivePawn(owner);
        var rawOwnerOrigin = world.Origin(ownerPawn);
        if (ownerPawn == null || rawOwnerOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        float range = Math.Clamp(action.GetLevelFloat("range", ctx.SkillLevel, 1200f), 100f, 5000f);
        float aimConeDeg = Math.Clamp(action.GetLevelFloat("aim_cone_degrees", ctx.SkillLevel, 15.0f), 2.0f, 45.0f);
        bool requireLos = action.GetBool("require_los", true);
        bool swapAngles = action.GetBool("swap_angles", false);
        bool faceTarget = action.GetBool("face_target", false);
        bool respectImmunity = action.GetBool("respect_immunity", true);
        string sound = action.GetString("sound");
        Color beamColor = ParseColorParam(action, "color", Color.FromArgb(255, 180, 100, 255));

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        bool isActiveTrigger = ctx.Trigger is SkillTrigger.PlayerUltimate or SkillTrigger.PlayerAbility;
        float maxDistSq = range * range;
        CCSPlayerController? target = null;

        // Acquire target: direct victim on attack triggers, or enemy closest to crosshair within range on active casts
        if (ctx.Victim != null)
        {
            if (world.IsAlive(ctx.Victim) && world.IsEnemy(owner, ctx.Victim, ffa))
            {
                var vOrigin = world.Origin(world.GetAlivePawn(ctx.Victim));
                if (vOrigin != null && DistSq(rawOwnerOrigin, vOrigin) <= maxDistSq)
                    target = ctx.Victim;
            }
        }
        else
        {
            float eyeZ = world.EyeHeight(ownerPawn);
            var eyeOrigin = new Vector(rawOwnerOrigin.X, rawOwnerOrigin.Y, rawOwnerOrigin.Z + eyeZ);

            var view = world.Angles(ownerPawn);

            float pitchRad = view.X * (MathF.PI / 180f);

            float yawRad = view.Y * (MathF.PI / 180f);
            float cosPitch = MathF.Cos(pitchRad);
            float fx = cosPitch * MathF.Cos(yawRad);
            float fy = cosPitch * MathF.Sin(yawRad);
            float fz = -MathF.Sin(pitchRad);
            float minCos = MathF.Cos(aimConeDeg * (MathF.PI / 180f));

            float bestCos = minCos;
            float bestDistSq = float.MaxValue;

            foreach (var candidate in ctx.Services.Sessions.GetAlivePlayers(enemyTeam))
            {
                if (world.Slot(candidate) == world.Slot(owner) || !world.IsAlive(candidate))
                    continue;
                if (!ffa && world.Team(candidate) == world.Team(owner))
                    continue;

                var cOrigin = world.Origin(world.GetAlivePawn(candidate));
                if (cOrigin == null)
                    continue;

                var cCenter = new Vector(cOrigin.X, cOrigin.Y, cOrigin.Z + 40f);
                float dx = cCenter.X - eyeOrigin.X;
                float dy = cCenter.Y - eyeOrigin.Y;
                float dz = cCenter.Z - eyeOrigin.Z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq < 1f || distSq > maxDistSq)
                    continue;

                float dot = (dx * fx + dy * fy + dz * fz) / MathF.Sqrt(distSq);
                if (dot < bestCos)
                    continue;

                if (requireLos && !ctx.Services.Teleport.HasLineOfSight(owner, cCenter))
                    continue;

                if (dot > bestCos + 1e-4f || distSq < bestDistSq)
                {
                    bestCos = dot;
                    bestDistSq = distSq;
                    target = candidate;
                }
            }
        }

        if (target == null)
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, "Aim at an enemy in range to swap positions.");
            return;
        }

        if (respectImmunity && world.IsUltimateImmune(ctx.Services, target))
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, $"{world.Name(target)} is immune to ultimates!");
            world.ImmunityFeedback(ctx.Services, target, "Your Ultimate Immunity blocked Position Swap!");
            return;
        }

        var targetPawn = world.GetAlivePawn(target);
        var rawTargetOrigin = world.Origin(targetPawn);
        if (targetPawn == null || rawTargetOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        // Snapshot detached origins and angles before moving either player
        var ownerOrigin = new Vector(rawOwnerOrigin.X, rawOwnerOrigin.Y, rawOwnerOrigin.Z);
        var ownerView = world.Angles(ownerPawn);
        var ownerAngles = new QAngle(ownerView.X, ownerView.Y, ownerView.Z);
        var targetOrigin = new Vector(rawTargetOrigin.X, rawTargetOrigin.Y, rawTargetOrigin.Z);
        var targetView = world.Angles(targetPawn);
        var targetAngles = new QAngle(targetView.X, targetView.Y, targetView.Z);

        QAngle? newOwnerAngles;
        QAngle? newTargetAngles;
        if (faceTarget)
        {
            // Caster lands at targetOrigin and faces ownerOrigin (where the victim now stands);
            // victim keeps their existing look direction (newTargetAngles = null).
            var (pitch, yaw) = ComputeLookAngles(
                new System.Numerics.Vector3(targetOrigin.X, targetOrigin.Y, targetOrigin.Z),
                new System.Numerics.Vector3(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z));
            newOwnerAngles = new QAngle(pitch, yaw, 0f);
            newTargetAngles = null;
        }
        else
        {
            newOwnerAngles = swapAngles ? targetAngles : null;
            newTargetAngles = swapAngles ? ownerAngles : null;
        }

        // Swap via TeleportSafe with rollback if the second teleport fails; if the first move fails
        // because the target's own hull fills a tight doorway, try moving target first to vacate the spot.
        bool swapped = false;
        if (ctx.Services.Teleport.TeleportSafe(owner, targetOrigin, newOwnerAngles, Vector.Zero))
        {
            if (ctx.Services.Teleport.TeleportSafe(target, ownerOrigin, newTargetAngles, Vector.Zero))
            {
                swapped = true;
            }
            else
            {
                if (!ctx.Services.Teleport.TeleportSafe(owner, ownerOrigin, ownerAngles, Vector.Zero))
                    world.Move(ownerPawn, ownerOrigin, ownerAngles, Vector.Zero);
            }
        }
        else if (ctx.Services.Teleport.TeleportSafe(target, ownerOrigin, newTargetAngles, Vector.Zero))
        {
            if (ctx.Services.Teleport.TeleportSafe(owner, targetOrigin, newOwnerAngles, Vector.Zero))
            {
                swapped = true;
            }
            else
            {
                if (!ctx.Services.Teleport.TeleportSafe(target, targetOrigin, targetAngles, Vector.Zero))
                    world.Move(targetPawn, targetOrigin, targetAngles, Vector.Zero);
            }
        }

        if (!swapped)
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, "Position swap failed — destination blocked!");
            return;
        }

        ctx.Services.Effects.PlaySkillFx(SkillFx.Swap, ownerOrigin, SkillHelpers.HasKey(action, "sound") ? null : owner);
        ctx.Services.Effects.PlaySkillFx(SkillFx.Swap, targetOrigin, SkillHelpers.HasKey(action, "sound") ? null : target);
        if (DistSq(ownerOrigin, targetOrigin) <= 1600f * 1600f)
        {
            ctx.Services.Effects.DrawJaggedLightning(
                new Vector(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z + 40f),
                new Vector(targetOrigin.X, targetOrigin.Y, targetOrigin.Z + 40f),
                beamColor, width: 3.0f, duration: 0.65f, segments: 5, jitter: 22f);
        }
        ctx.Services.Effects.DrawHelix(ownerOrigin, radius: 42f, height: 88f, color: beamColor, secondaryColor: null, duration: 0.95f, width: 2.5f, doubleHelix: true, turns: 1.5f);
        ctx.Services.Effects.DrawHelix(targetOrigin, radius: 42f, height: 88f, color: beamColor, secondaryColor: null, duration: 0.95f, width: 2.5f, doubleHelix: true, turns: 1.5f);
        ctx.Services.Effects.SpawnParticle(ownerOrigin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);
        ctx.Services.Effects.SpawnParticle(targetOrigin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);

        if (!string.IsNullOrEmpty(sound))
        {
            ctx.Services.Effects.PlaySound(owner, sound);
            ctx.Services.Effects.PlaySound(target, sound);
        }

        string targetName = world.Name(target);
        string msg = action.GetString("message");
        ctx.Services.Effects.PrintCenter(owner, !string.IsNullOrEmpty(msg)
            ? SkillHelpers.FormatMessage(msg, ctx, victimName: targetName)
            : $"Swapped positions with {targetName}!");

        string victimMsg = action.GetString("victim_message");
        ctx.Services.Effects.PrintCenter(target, !string.IsNullOrEmpty(victimMsg)
            ? SkillHelpers.FormatMessage(victimMsg, ctx, victimName: targetName)
            : $"{world.Name(owner)} swapped positions with you!");

        ctx.Activated = true;
    }

    /// <summary>
    /// Computes Source 2 eye angles (pitch, yaw in degrees) looking from <paramref name="from"/>
    /// toward <paramref name="to"/>. Positive pitch looks down; yaw 0 faces +X and 90 faces +Y.
    /// </summary>
    public static (float Pitch, float Yaw) ComputeLookAngles(
        System.Numerics.Vector3 from,
        System.Numerics.Vector3 to)
    {
        float dx = to.X - from.X;
        float dy = to.Y - from.Y;
        float dz = to.Z - from.Z;
        float horiz = MathF.Sqrt(dx * dx + dy * dy);
        if (horiz < 0.001f && MathF.Abs(dz) < 0.001f)
            return (0f, 0f);

        float yaw = MathF.Atan2(dy, dx) * (180f / MathF.PI);
        float pitch = Math.Clamp(-MathF.Atan2(dz, MathF.Max(horiz, 0.001f)) * (180f / MathF.PI), -89f, 89f);
        return (pitch, yaw);
    }

    internal static float DistSq(Vector a, Vector b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    internal static Color ParseColorParam(SkillActionConfig action, string key, Color fallback)
    {
        if (action.Params.TryGetValue(key, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            var raw = el.GetString();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3
                    && int.TryParse(parts[0], out int r)
                    && int.TryParse(parts[1], out int g)
                    && int.TryParse(parts[2], out int b))
                {
                    int a = parts.Length >= 4 && int.TryParse(parts[3], out int parsedA) ? parsedA : 255;
                    return Color.FromArgb(Math.Clamp(a, 0, 255), Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
                }
            }
        }
        return SkillHelpers.ReadColor(action, key, fallback);
    }
}

// Polymorphs a victim or crosshair-aimed enemy into a chicken ("duration", "damage_amp", "knife_only", "model"),
// respecting Ultimate Immunity and skipping targets that are already hexed.
public sealed class HexChickenPrimitive : ISkillPrimitive
{
    public const string DefaultChickenModel = "models/chicken/chicken.vmdl";

    public string Type => "hex_chicken";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var ownerPawn = world.GetAlivePawn(owner);
        var rawOwnerOrigin = world.Origin(ownerPawn);
        if (ownerPawn == null || rawOwnerOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        float duration = Math.Clamp(action.GetLevelFloat("duration", ctx.SkillLevel, 2.5f), 0.5f, 8.0f);
        float range = Math.Clamp(action.GetLevelFloat("range", ctx.SkillLevel, 1000f), 100f, 5000f);
        float damageAmp = Math.Clamp(action.GetLevelFloat("damage_amp", ctx.SkillLevel, 1.2f), 1.0f, 3.0f);
        float aimConeDeg = Math.Clamp(action.GetLevelFloat("aim_cone_degrees", ctx.SkillLevel, 15.0f), 2.0f, 45.0f);
        bool knifeOnly = action.GetBool("knife_only", true);
        bool requireLos = action.GetBool("require_los", true);
        bool respectImmunity = action.GetBool("respect_immunity", true);
        string model = action.GetString("model", DefaultChickenModel);
        if (string.IsNullOrWhiteSpace(model))
            model = DefaultChickenModel;
        Color beamColor = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(255, 180, 90, 255));
        string sound = action.GetString("sound");

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        bool isActiveTrigger = ctx.Trigger is SkillTrigger.PlayerUltimate or SkillTrigger.PlayerAbility;
        CCSPlayerController? target = null;

        // Acquire target: direct victim on attack triggers, or nearest enemy to crosshair ray within range on active casts
        if (ctx.Victim != null)
        {
            if (world.IsAlive(ctx.Victim) && world.IsEnemy(owner, ctx.Victim, ffa))
                target = ctx.Victim;
        }
        else
        {
            float eyeZ = world.EyeHeight(ownerPawn);
            var eyeOrigin = new Vector(rawOwnerOrigin.X, rawOwnerOrigin.Y, rawOwnerOrigin.Z + eyeZ);

            var view = world.Angles(ownerPawn);

            float pitchRad = view.X * (MathF.PI / 180f);

            float yawRad = view.Y * (MathF.PI / 180f);
            float cosPitch = MathF.Cos(pitchRad);
            float fx = cosPitch * MathF.Cos(yawRad);
            float fy = cosPitch * MathF.Sin(yawRad);
            float fz = -MathF.Sin(pitchRad);
            float minCos = MathF.Cos(aimConeDeg * (MathF.PI / 180f));
            float maxDistSq = range * range;

            float bestCos = minCos;
            float bestDistSq = float.MaxValue;

            foreach (var candidate in ctx.Services.Sessions.GetAlivePlayers(enemyTeam))
            {
                if (world.Slot(candidate) == world.Slot(owner) || !world.IsAlive(candidate))
                    continue;
                if (!ffa && world.Team(candidate) == world.Team(owner))
                    continue;

                var cOrigin = world.Origin(world.GetAlivePawn(candidate));
                if (cOrigin == null)
                    continue;

                var cCenter = new Vector(cOrigin.X, cOrigin.Y, cOrigin.Z + 40f);
                float dx = cCenter.X - eyeOrigin.X;
                float dy = cCenter.Y - eyeOrigin.Y;
                float dz = cCenter.Z - eyeOrigin.Z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq < 1f || distSq > maxDistSq)
                    continue;

                float dot = (dx * fx + dy * fy + dz * fz) / MathF.Sqrt(distSq);
                if (dot < bestCos)
                    continue;

                if (requireLos && !ctx.Services.Teleport.HasLineOfSight(owner, cCenter))
                    continue;

                if (dot > bestCos + 1e-4f || distSq < bestDistSq)
                {
                    bestCos = dot;
                    bestDistSq = distSq;
                    target = candidate;
                }
            }
        }

        if (target == null)
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, "Aim at an enemy in range to Hex.");
            return;
        }

        if (respectImmunity && world.IsUltimateImmune(ctx.Services, target))
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, $"{world.Name(target)} is immune to ultimates!");
            world.ImmunityFeedback(ctx.Services, target, "Your Ultimate Immunity blocked Hex!");
            return;
        }

        if (ctx.Services.State.IsHexed(world.Slot(target)))
        {
            ctx.Activated = false;
            if (isActiveTrigger)
                ctx.Services.Effects.PrintCenter(owner, $"{world.Name(target)} is already hexed!");
            return;
        }

        ctx.Services.State.SetHexChicken(target, duration, damageAmp, knifeOnly, model);

        var ownerStart = new Vector(rawOwnerOrigin.X, rawOwnerOrigin.Y, rawOwnerOrigin.Z + 40f);
        var targetOrigin = world.CloneOrigin(target);
        if (targetOrigin != null)
        {
            ctx.Services.Effects.PlaySkillFx(SkillFx.Hex, targetOrigin, SkillHelpers.HasKey(action, "sound") ? null : owner, timing: new(duration));
            ctx.Services.Effects.DrawJaggedLightning(
                ownerStart,
                new Vector(targetOrigin.X, targetOrigin.Y, targetOrigin.Z + 32f),
                beamColor, width: 3.0f, duration: 0.65f, segments: 5, jitter: 22f);
            ctx.Services.Effects.DrawCage(targetOrigin, radius: 36f, height: 70f, color: beamColor, duration: MathF.Min(duration, 0.9f), pillars: 6, width: 2.4f);
            // Keep feathers at the moving chicken, without repeating the initial smoke or sound.
            var services = ctx.Services;
            int slot = world.Slot(target);
            services.State.CancelPlayerTimersBySlot(slot, "hex_feathers");
            float started = world.Time;
            const float interval = 0.85f;
            if (duration > interval)
                services.State.SchedulePlayerTimer(target, interval, () =>
                {
                    var current = world.Find(slot);
                    var timing = new SkillFxTiming(duration, world.Time - started);
                    if (timing.Remaining < 0.2f || !services.State.IsHexed(slot) || !world.IsAlive(current))
                    {
                        services.State.CancelPlayerTimersBySlot(slot, "hex_feathers");
                        return;
                    }
                    if (world.CloneOrigin(current) is { } pos)
                        services.Effects.PlaySkillFx(SkillFx.Hex, pos, timing: timing);
                    if (timing.Remaining <= interval)
                        services.State.CancelPlayerTimersBySlot(slot, "hex_feathers");
                }, repeat: true, tag: "hex_feathers");
        }

        if (!string.IsNullOrEmpty(sound))
        {
            ctx.Services.Effects.PlaySound(owner, sound);
            ctx.Services.Effects.PlaySound(target, sound);
        }

        string durStr = duration.ToString("0.#");
        string targetName = world.Name(target);
        string msg = action.GetString("message");
        ctx.Services.Effects.PrintCenter(owner, !string.IsNullOrEmpty(msg)
            ? SkillHelpers.FormatMessage(msg, ctx, value: durStr, duration: durStr, victimName: targetName)
            : $"Hexed {targetName} into a chicken for {durStr}s!");

        string victimMsg = action.GetString("victim_message");
        ctx.Services.Effects.PrintCenter(target, !string.IsNullOrEmpty(victimMsg)
            ? SkillHelpers.FormatMessage(victimMsg, ctx, value: durStr, duration: durStr, victimName: targetName)
            : $"{world.Name(owner)} hexed you into a chicken for {durStr}s!");

        ctx.Activated = true;
    }
}

// Phases the caster into a spectral state ("duration", "speed_multiplier", "alpha", "break_on_attack", "color")
// with brief tinted screen fade and optional early cancellation on attack.
public sealed class SpiritWalkPrimitive : ISkillPrimitive
{
    public string Type => "spirit_walk";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsAlive(owner))
        {
            ctx.Activated = false;
            return;
        }

        float duration = Math.Clamp(action.GetLevelFloat("duration", ctx.SkillLevel, 2.5f), 0.5f, 8.0f);
        float speedMult = Math.Clamp(action.GetLevelFloat("speed_multiplier", ctx.SkillLevel, 1.45f), 1.0f, 2.5f);
        int alpha = Math.Clamp(action.GetLevelInt("alpha", ctx.SkillLevel, 25), 0, 255);
        bool breakOnAttack = action.GetBool("break_on_attack", true);
        Color tintColor = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(255, 80, 220, 255));
        string sound = action.GetString("sound");

        ctx.Services.State.SetSpiritWalk(owner, duration, speedMult, alpha, breakOnAttack, tintColor);
        ctx.Services.Effects.SendFade(owner, Color.FromArgb(40, tintColor.R, tintColor.G, tintColor.B), 300, (int)MathF.Round(duration * 1000f));
        // Only mark the transition, never trace a phased player's route.
        if (world.CloneOrigin(owner) is { } spiritOrigin)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Spirit, spiritOrigin, owner);

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(owner, sound);

        string durStr = duration.ToString("0.#");
        string spdPct = ((int)MathF.Round((speedMult - 1f) * 100f)).ToString();
        string msg = action.GetString("message");
        ctx.Services.Effects.PrintCenter(owner, !string.IsNullOrEmpty(msg)
            ? SkillHelpers.FormatMessage(msg, ctx, value: durStr, duration: durStr, pct: spdPct)
            : $"Spirit Walk active ({durStr}s, +{spdPct}% speed)!");

        ctx.Activated = true;
    }
}
