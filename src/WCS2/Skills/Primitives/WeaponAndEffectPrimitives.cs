using System.Drawing;
using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

// Cosmetic only. Never accept arbitrary Workshop paths from a race.
public sealed class SkillEffectPrimitive : ISkillPrimitive
{
    public string Type => "skill_fx";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        if (!Services.SkillEffects.TrySelect(action.GetString("effect"), out var fx)) return;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (world.IsValidPlayer(target) && world.IsVisible(target!) &&
            world.CloneOrigin(target) is { } origin)
            ctx.Services.Effects.PlaySkillFx(fx, origin, target);
    }
}

// --- Weapon & Inventory Primitives ---

// Grants one or more weapons ("weapon"/"weapons"), optionally stripping primary/secondary slots first.
// On PlayerSpawn each source+weapon grant is once per life: race cycling or a
// skill reset must not duplicate grenades/weapons (Orc HE, Archmage proc).
public sealed class GiveWeaponPrimitive : ISkillPrimitive
{
    public string Type => "give_weapon";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        bool spawnGrant = ctx.Trigger == SkillTrigger.PlayerSpawn;
        // The dispatcher already consumed this skill's once-per-life attempt
        // (possibly on a failed chance roll); do not grant on a re-apply.
        if (spawnGrant && ctx.SpawnWeaponAttemptConsumed) return;

        bool stripPrimary = action.GetBool("strip_primary", false);
        bool stripSecondary = action.GetBool("strip_secondary", false);
        var weapons = action.GetStringList("weapons");
        string single = action.GetString("weapon");
        if (!string.IsNullOrEmpty(single))
            weapons.Add(single);

        // A second grant can fail at the carry limit. Reuse an existing decoy.
        if (single == "weapon_decoy" && DecoyTeleportPrimitive.IsBlink(ctx) &&
            world.HasWeapon(target!, ctx.Services.Weapons, single))
            return;

        // Per-life allowance: one grant per source+weapon, or one per owned
        // stack for spawn items. Item keys ignore the current race so a race
        // switch cannot re-grant an item weapon.
        string GrantKey(string weapon)
        {
            string normalized = ctx.Services.Weapons.NormalizeWeaponName(weapon);
            return ctx.SpawnItemKey != null
                ? $"weapon:item:{ctx.SpawnItemKey}:{normalized}"
                : $"weapon:{ctx.Race.Key}:{ctx.Skill?.Key ?? "spawn_actions"}:{normalized}";
        }
        int maxGrants = ctx.SpawnItemKey != null
            ? Math.Max(1, ctx.OwnerSession.ActiveItems.GetValueOrDefault(ctx.SpawnItemKey))
            : 1;
        bool TryConsume(CCSPlayerController player, string weapon)
        {
            if (!spawnGrant) return true;
            string key = GrantKey(weapon);
            if (ctx.Services.State.IsSpawnGrantConsumed(player, key, maxGrants)) return false;
            ctx.Services.State.RecordSpawnGrant(player, key);
            return true;
        }

        if (spawnGrant)
        {
            weapons = weapons
                .Where(w => !ctx.Services.State.IsSpawnGrantConsumed(target!, GrantKey(w), maxGrants))
                .ToList();
            // Fully consumed: skip strip and message too, so re-applying the
            // race neither duplicates weapons nor strips bought replacements.
            // (Weapon restrictions are still enforced separately on switch.)
            if (weapons.Count == 0) return;
        }

        if (stripPrimary || stripSecondary)
        {
            // Delay grants slightly after stripping so CS2 slot removal finishes before equipping replacements;
            // re-check slot/SteamID/bot identity to guard against disconnect or slot reuse during the delay.
            ctx.Services.Weapons.StripSlotWeapons(target!, stripPrimary, stripSecondary);
            if (weapons.Count > 0)
            {
                var services = ctx.Services;
                var listCopy = weapons.ToList();
                int targetSlot = world.Slot(target!);
                ulong targetSteamId = world.SteamId(target);
                bool targetIsBot = world.IsBot(target);
                services.State.SchedulePlayerTimer(target, 0.3f, () =>
                {
                    var live = world.Find(targetSlot);
                    if (!world.IsAlive(live) || world.IsBot(live!) != targetIsBot || (!targetIsBot && world.SteamId(live) != targetSteamId))
                        return;
                    foreach (var w in listCopy)
                    {
                        // Consume at grant time: a switch during the delay
                        // cancels this timer without burning the allowance.
                        if (TryConsume(live!, w))
                            services.Weapons.GiveWeapon(live, w);
                    }
                }, repeat: false, tag: "give_weapon_delayed");
            }
        }
        else
        {
            foreach (var w in weapons)
            {
                if (TryConsume(target!, w))
                    ctx.Services.Weapons.GiveWeapon(target!, w);
            }
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// Forces a target (defaulting to victim) to drop their weapon ("primary_only").
public sealed class DropWeaponPrimitive : ISkillPrimitive
{
    public string Type => "drop_weapon";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var victim = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(victim)) return;

        bool primaryOnly = action.GetBool("primary_only", true);
        ctx.Services.Weapons.DropWeapon(victim!, primaryOnly: primaryOnly);

        string attackerMsg = action.GetString("attacker_message");
        if (!string.IsNullOrEmpty(attackerMsg) && world.IsValidPlayer(ctx.Owner))
            ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(attackerMsg, ctx));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintCenter(victim!, SkillHelpers.FormatMessage(victimMsg, ctx));
    }
}

// Overrides clip and/or reserve ammo on a target's matching weapon slot ("weapon", "clip", "reserve"),
// or applies a relative magazine size multiplier ("clip_multiplier", optional "persist_on_reload").
public sealed class SetClipAmmoPrimitive : ISkillPrimitive
{
    public string Type => "set_clip_ammo";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        string weapon = action.GetString("weapon", "secondary");
        float clipMult = SkillHelpers.HasKey(action, "clip_multiplier")
            ? action.GetLevelFloat("clip_multiplier", ctx.SkillLevel, 1.0f)
            : 0f;
        bool persistOnReload = action.GetBool("persist_on_reload", false);

        if (clipMult > 1.001f)
        {
            ctx.Services.Weapons.ApplyClipMultiplier(target!, weapon, clipMult);
            if (persistOnReload)
                ctx.Services.State.SetClipMultiplier(target!, clipMult);
        }
        else
        {
            int? clip = SkillHelpers.HasKey(action, "clip") ? action.GetLevelInt("clip", ctx.SkillLevel) : null;
            int? reserve = SkillHelpers.HasKey(action, "reserve") ? action.GetLevelInt("reserve", ctx.SkillLevel) : null;
            ctx.Services.Weapons.SetClipAndAmmo(target!, weapon, clip, reserve);
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
        }
    }
}

// --- Visual, Audio & Messaging Primitives ---

// Draws a point-to-point beam between two resolved players ("from", "to", "color", "width", "duration", "z_offset"),
// optionally styled as jagged lightning ("style": "straight"|"lightning", "segments", "jitter").
public sealed class BeamPrimitive : ISkillPrimitive
{
    public string Type => "beam";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        string fromSel = action.GetString("from", "attacker");
        string toSel = action.GetString("to", "victim");
        var fromPlayer = ctx.ResolveSingleTarget(fromSel);
        var toPlayer = ctx.ResolveSingleTarget(toSel);

        var start = world.CloneOrigin(fromPlayer);
        var end = world.CloneOrigin(toPlayer);
        if (start == null || end == null) return;

        float zOffset = action.GetLevelFloat("z_offset", ctx.SkillLevel, 25f);
        float width = action.GetLevelFloat("width", ctx.SkillLevel, 2.5f);
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 0.7f);
        Color color = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(255, 255, 255, 255));
        string style = action.GetString("style", "straight").Trim().ToLowerInvariant();

        var startPoint = new Vector(start.X, start.Y, start.Z + zOffset);
        var endPoint = new Vector(end.X, end.Y, end.Z + zOffset);

        if (style == "lightning")
        {
            int segments = Math.Clamp(action.GetLevelInt("segments", ctx.SkillLevel, 5), 2, 10);
            float jitter = Math.Clamp(action.GetLevelFloat("jitter", ctx.SkillLevel, 22f), 0f, 80f);
            ctx.Services.Effects.DrawJaggedLightning(startPoint, endPoint, color, width, duration, segments, jitter);
            return;
        }

        ctx.Services.Effects.DrawBeamPoints(startPoint, endPoint, color, width, duration);
    }
}

// Draws beam rings or 3D geometric formations around a target ("style": "ring"|"shockwave"|"helix"|"cage"|"pillar",
// "radius", "end_radius", "waves", "height", "pillars", "count", "z_offset", "z_step", "color", "secondary_color").
public sealed class BeamRingPrimitive : ISkillPrimitive
{
    public string Type => "beam_ring";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        var origin = world.CloneOrigin(target);
        if (origin == null) return;

        float radius = action.GetLevelFloat("radius", ctx.SkillLevel, 65f);
        float width = action.GetLevelFloat("width", ctx.SkillLevel, 2.5f);
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 1.0f);
        float zOffset = action.GetLevelFloat("z_offset", ctx.SkillLevel, 15f);
        Color color = SwapPositionPrimitive.ParseColorParam(action, "color", Color.FromArgb(255, 255, 255, 255));
        string style = action.GetString("style", "ring").Trim().ToLowerInvariant();

        switch (style)
        {
            case "shockwave":
            {
                float endRadius = SkillHelpers.HasKey(action, "end_radius")
                    ? action.GetLevelFloat("end_radius", ctx.SkillLevel, radius * 2f)
                    : radius * 2f;
                int waves = Math.Clamp(action.GetLevelInt("waves", ctx.SkillLevel, 3), 1, 6);
                float ringLife = Math.Clamp(duration * 0.45f, 0.25f, 1.5f);
                ctx.Services.Effects.DrawShockwave(origin, radius, endRadius, color, waves: waves, waveInterval: 0.12f, ringLife: ringLife, width: width, zOffset: zOffset);
                return;
            }
            case "helix":
            {
                float height = Math.Clamp(action.GetLevelFloat("height", ctx.SkillLevel, 85f), 20f, 260f);
                Color? secondaryColor = TryParseOptionalColor(action, "secondary_color");
                ctx.Services.Effects.DrawHelix(origin, radius, height, color, secondaryColor: secondaryColor, duration: duration, width: width, doubleHelix: true, turns: 1.5f);
                return;
            }
            case "cage":
            {
                float height = Math.Clamp(action.GetLevelFloat("height", ctx.SkillLevel, 85f), 20f, 260f);
                int pillars = Math.Clamp(action.GetLevelInt("pillars", ctx.SkillLevel, 6), 3, 12);
                ctx.Services.Effects.DrawCage(origin, radius, height, color, duration: duration, pillars: pillars, width: width);
                return;
            }
            case "pillar":
            {
                float height = Math.Clamp(action.GetLevelFloat("height", ctx.SkillLevel, 85f), 20f, 260f);
                int rays = Math.Clamp(action.GetLevelInt("pillars", ctx.SkillLevel, 6), 3, 12);
                ctx.Services.Effects.DrawPillar(origin, radius, height, color, duration: duration, rays: rays, width: width);
                return;
            }
            default:
            {
                int count = Math.Clamp(action.GetLevelInt("count", ctx.SkillLevel, 1), 1, 6);
                float zStep = action.GetLevelFloat("z_step", ctx.SkillLevel, 10f);
                for (int i = 0; i < count; i++)
                {
                    ctx.Services.Effects.DrawBeamRing(origin, radius, color, width, duration, 14, zOffset + i * zStep);
                }
                return;
            }
        }
    }

    private static Color? TryParseOptionalColor(SkillActionConfig action, string key)
    {
        if (!action.Params.TryGetValue(key, out var el))
            return null;

        if (el.ValueKind == System.Text.Json.JsonValueKind.String)
        {
            var raw = el.GetString();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int g)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
            {
                int a = parts.Length >= 4 && int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedA)
                    ? parsedA
                    : 255;
                return Color.FromArgb(Math.Clamp(a, 0, 255), Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
            }
            return null;
        }

        if (el.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var vals = new List<int>(4);
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == System.Text.Json.JsonValueKind.Number)
                    vals.Add(Math.Clamp(item.GetInt32(), 0, 255));
            }
            if (vals.Count >= 3)
            {
                int a = vals.Count >= 4 ? vals[3] : 255;
                return Color.FromArgb(a, vals[0], vals[1], vals[2]);
            }
        }

        return null;
    }
}

// Plays a sound event ("sound_event") globally when target is "all", or for a single resolved player.
public sealed class SoundPrimitive : ISkillPrimitive
{
    public string Type => "sound";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        string soundEvent = action.GetString("sound_event");
        if (string.IsNullOrEmpty(soundEvent)) return;

        if (string.Equals(action.Target, "all", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Services.Effects.PlaySoundAll(soundEvent);
            return;
        }

        var target = ctx.ResolveSingleTarget(action.Target);
        if (world.IsValidPlayer(target))
            ctx.Services.Effects.PlaySound(target!, soundEvent);
    }
}

// Sends a formatted chat or center-screen message ("text", "center"), respecting spawn-chat suppression.
public sealed class MessagePrimitive : ISkillPrimitive
{
    public string Type => "message";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        string text = action.GetString("text");
        if (string.IsNullOrEmpty(text)) return;

        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsValidPlayer(target)) return;

        string formatted = SkillHelpers.FormatMessage(text, ctx);
        if (action.GetBool("center", false))
            ctx.Services.Effects.PrintCenter(target!, formatted);
        else if (!ctx.SuppressGenericSpawnChat || action.GetBool("spawn_chat", false))
            ctx.Services.Effects.PrintChat(target!, formatted);
    }
}

// --- Restock & Special Projectile Primitives ---

// Grants a weapon or grenade once (interval <= 0) or on a repeating timer ("weapon", "interval",
// "duration", "max_grants", "only_if_missing", "immediate", "radius") across resolved targets.
public sealed class InstantRestockPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal InstantRestockPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "instant_restock";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        if (!world.IsAlive(owner))
        {
            ctx.Activated = false;
            return;
        }

        // Capture owner identity and race so repeating ticks self-cancel on disconnect, slot reuse, or race change
        var services = ctx.Services;
        int ownerSlot = world.Slot(owner);
        ulong ownerSteamId = world.SteamId(owner);
        bool ownerIsBot = world.IsBot(owner);
        string ownerRaceKey = ctx.OwnerSession.CurrentRaceKey;
        bool isRaceSkill = ctx.Skill != null;
        string skillKey = ctx.Skill?.Key ?? "item";
        bool suppressInitialChat = ctx.SuppressGenericSpawnChat;

        string rawWeapon = action.GetString("weapon", "weapon_hegrenade");
        if (string.IsNullOrWhiteSpace(rawWeapon))
            rawWeapon = "weapon_hegrenade";
        string weapon = services.Weapons.NormalizeWeaponName(rawWeapon);

        float interval = action.GetLevelFloat("interval", ctx.SkillLevel, 10f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        bool onlyIfMissing = action.GetBool("only_if_missing", true);
        bool immediate = action.GetBool("immediate", true);
        int maxGrants = Math.Max(0, action.GetLevelInt("max_grants", ctx.SkillLevel, 0));
        float radius = MathF.Max(1f, action.GetLevelFloat("radius", ctx.SkillLevel, 300f));
        string msg = action.GetString("message");
        string targetSelector = string.IsNullOrWhiteSpace(action.Target) ? "self" : action.Target;

        // Spawn restocks (Pyromancer molotov, Witch Doctor smoke): the
        // immediate grant is once per life, so throwing the grenade and
        // cycling races cannot refill it ahead of the interval. Timer ticks
        // stay schedule-bound; total grants are counted across re-applies so
        // max_grants cannot be reset by switching either.
        bool spawnGrant = ctx.Trigger == SkillTrigger.PlayerSpawn;
        string grantSource = ctx.SpawnItemKey != null
            ? $"restock:item:{ctx.SpawnItemKey}"
            : $"restock:{ctx.Race.Key}:{skillKey}";
        string immediateKey = $"{grantSource}:immediate:{weapon}";
        string totalKey = $"{grantSource}:total:{weapon}";
        bool TryConsumeImmediate()
        {
            if (!spawnGrant) return true;
            if (services.State.IsSpawnGrantConsumed(owner, immediateKey)) return false;
            services.State.RecordSpawnGrant(owner, immediateKey);
            return true;
        }

        // Resolves live targets and grants the weapon to eligible players, returning how many received one
        int GrantOnce(CCSPlayerController liveOwner, bool suppressChat)
        {
            var targets = SkillHelpers.ResolveTargets(services, liveOwner, targetSelector, radius, world: world);
            int granted = 0;
            string liveOwnerName = world.IsValidPlayer(liveOwner) ? world.Name(liveOwner) : string.Empty;
            foreach (var target in targets)
            {
                if (!world.IsAlive(target))
                    continue;
                if (onlyIfMissing && world.HasWeapon(target, services.Weapons, weapon))
                    continue;

                services.Weapons.GiveWeapon(target, weapon, keepActiveWeapon: true);
                granted++;

                if (!string.IsNullOrEmpty(msg) && !suppressChat)
                {
                    services.Effects.PrintChat(target, SkillHelpers.FormatMessageNames(msg, liveOwnerName, value: weapon));
                }
            }
            if (spawnGrant && granted > 0)
                services.State.RecordSpawnGrant(liveOwner, totalKey);
            return granted;
        }

        // One-shot mode (interval <= 0): grant immediately once with no repeating timer
        if (interval <= 0f)
        {
            if (!TryConsumeImmediate())
            {
                ctx.Activated = false;
                return;
            }
            int granted = GrantOnce(owner, suppressInitialChat);
            if (granted == 0 && (ctx.Trigger == SkillTrigger.PlayerUltimate || ctx.Trigger == SkillTrigger.PlayerAbility))
            {
                ctx.Activated = false;
                services.Effects.PrintChat(owner, "No eligible targets to restock!");
            }
            return;
        }

        // Repeating restock timer mode
        float safeInterval = MathF.Max(0.5f, interval);
        string tag = $"restock_{skillKey}_{weapon}";
        int capturedRound = _roundTracker.CurrentRoundId;
        int grantsSoFar = spawnGrant ? services.State.SpawnGrantCount(owner, totalKey) : 0;
        float elapsed = 0f;
        bool stopped = false;

        // Replace any previous restock timer with the same tag on this player
        services.State.CancelPlayerTimersBySlot(ownerSlot, tag);

        if (maxGrants > 0 && grantsSoFar >= maxGrants)
            return;

        if (immediate && TryConsumeImmediate())
        {
            if (GrantOnce(owner, suppressInitialChat) > 0)
                grantsSoFar++;

            if (maxGrants > 0 && grantsSoFar >= maxGrants)
                return;
        }

        // SchedulePlayerTimer creates TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE
        // and automatically cleans up on death, round end, race change, and disconnect.
        services.State.SchedulePlayerTimer(owner, safeInterval, () =>
        {
            if (stopped)
                return;

            elapsed += safeInterval;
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
                || !ownerValid)
            {
                stopped = true;
                services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
                return;
            }

            if ((duration > 0f && elapsed > duration + 0.01f)
                || (maxGrants > 0 && grantsSoFar >= maxGrants))
            {
                stopped = true;
                services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
                return;
            }

            // Mid-round restocks are never suppressed by initial spawn chat suppression
            if (GrantOnce(liveOwner!, suppressChat: false) > 0)
                grantsSoFar++;

            if ((maxGrants > 0 && grantsSoFar >= maxGrants)
                || (duration > 0f && elapsed >= duration))
            {
                stopped = true;
                services.State.CancelPlayerTimersBySlot(ownerSlot, tag);
            }
        }, repeat: true, tag: tag);
    }
}

// Configures a player's thrown molotovs (and optionally incendiaries) as explosive fireballs
// ("damage", "min_damage", "radius", "speed", "duration", "include_incendiary", "fireball_visuals").
public sealed class ExplosiveMolotovPrimitive : ISkillPrimitive
{
    public string Type => "explosive_molotov";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float baseDamage = MathF.Max(0f, action.GetLevelFloat("damage", ctx.SkillLevel, 80f));
        float minDamage = MathF.Max(0f, action.GetLevelFloat("min_damage", ctx.SkillLevel, 5f));
        float radius = MathF.Max(1f, action.GetLevelFloat("radius", ctx.SkillLevel, 250f));
        float launchSpeed = Math.Clamp(action.GetLevelFloat("speed", ctx.SkillLevel, 1800f), 0f, 4000f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        bool includeIncendiary = action.GetBool("include_incendiary", true);
        bool fireballVisuals = action.GetBool("fireball_visuals", true);

        var defaults = new ExplosiveMolotovConfig();
        string trailParticle = action.GetString("trail_particle");
        string impact1 = action.GetString("impact_particle_1");
        string impact2 = action.GetString("impact_particle_2");
        string fireballModel = action.GetString("fireball_model");

        var cfg = new ExplosiveMolotovConfig(
            BaseDamage: baseDamage,
            MinDamage: minDamage,
            Radius: radius,
            LaunchSpeed: launchSpeed,
            IncludeIncendiary: includeIncendiary,
            FireballVisuals: fireballVisuals,
            TrailParticle: string.IsNullOrWhiteSpace(trailParticle) ? defaults.TrailParticle : trailParticle,
            ImpactParticle1: string.IsNullOrWhiteSpace(impact1) ? defaults.ImpactParticle1 : impact1,
            ImpactParticle2: string.IsNullOrWhiteSpace(impact2) ? defaults.ImpactParticle2 : impact2,
            FireballModel: string.IsNullOrWhiteSpace(fireballModel) ? defaults.FireballModel : fireballModel,
            IgnoreArmor: action.IgnoresArmor(),
            DamageType: action.ResolveDamageType());

        ctx.Services.State.SetExplosiveMolotov(target!, cfg, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string dmgStr = ((int)Math.Round(baseDamage)).ToString();
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: dmgStr, damage: dmgStr, duration: durStr));
        }
    }
}

// Configures a player's thrown smoke grenades as tinted toxic clouds dealing periodic AoE damage
// ("damage"/"damage_per_tick", "interval", "radius", "color", "ignore_armor", "can_kill", "fade",
// "slow_amount", "affect_self", "hit_allies", "duration", "max_cloud_duration", "message").
public sealed class PoisonSmokePrimitive : ISkillPrimitive
{
    public string Type => "poison_smoke";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float rawDamage = SkillHelpers.HasKey(action, "damage")
            ? action.GetLevelFloat("damage", ctx.SkillLevel, 5f)
            : SkillHelpers.HasKey(action, "damage_per_tick")
                ? action.GetLevelFloat("damage_per_tick", ctx.SkillLevel, 5f)
                : 5f;
        float damagePerTick = Math.Clamp(rawDamage, 0.5f, 100f);
        float interval = Math.Clamp(action.GetLevelFloat("interval", ctx.SkillLevel, 0.5f), 0.25f, 3.0f);
        float radius = Math.Clamp(action.GetLevelFloat("radius", ctx.SkillLevel, 150f), 50f, 400f);
        (int colorR, int colorG, int colorB) = ParseSmokeColor(action);
        bool ignoreArmor = action.IgnoresArmor();
        bool canKill = action.GetBool("can_kill", true);
        bool fade = action.GetBool("fade", true);
        float slowAmount = Math.Clamp(action.GetLevelFloat("slow_amount", ctx.SkillLevel, 0f), 0f, 0.75f);
        bool affectSelf = action.GetBool("affect_self", false);
        bool hitAllies = action.GetBool("hit_allies", false);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        float maxCloudDuration = Math.Clamp(action.GetLevelFloat("max_cloud_duration", ctx.SkillLevel, 22f), 3f, 30f);

        var cfg = new PoisonSmokeConfig(
            DamagePerTick: damagePerTick,
            Interval: interval,
            Radius: radius,
            ColorR: colorR,
            ColorG: colorG,
            ColorB: colorB,
            IgnoreArmor: ignoreArmor,
            CanKill: canKill,
            Fade: fade,
            SlowAmount: slowAmount,
            AffectSelf: affectSelf,
            HitAllies: hitAllies,
            MaxCloudDuration: maxCloudDuration,
            DamageType: action.ResolveDamageType());

        ctx.Services.State.SetPoisonSmoke(target!, cfg, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string dmgStr = damagePerTick.ToString("0.#");
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: dmgStr, damage: dmgStr, duration: durStr));
        }
    }

    internal static (int R, int G, int B) ParseRgbColor(SkillActionConfig action, int defaultR, int defaultG, int defaultB)
    {
        string colorStr = action.GetString("color");
        if (!string.IsNullOrWhiteSpace(colorStr))
        {
            var parts = colorStr.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3
                && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int g)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
            {
                return (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
            }
        }

        Color fallback = SkillHelpers.ReadColor(action, "color", Color.FromArgb(255, defaultR, defaultG, defaultB));
        return (fallback.R, fallback.G, fallback.B);
    }

    private static (int R, int G, int B) ParseSmokeColor(SkillActionConfig action)
        => ParseRgbColor(action, 40, 220, 60);
}

// Configures a player's thrown decoy grenades to teleport the thrower safely upon landing or detonation
// ("trigger_on", "remove_decoy", "max_distance", "color", "sound", "duration", "message").
public sealed class DecoyTeleportPrimitive : ISkillPrimitive
{
    public string Type => "decoy_teleport";

    internal static bool IsBlink(SkillContext ctx) =>
        ctx.Trigger == SkillTrigger.PlayerAbility && ctx.Race.Key == "trickster" && ctx.Skill?.Key == "decoy_blink";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        // GiveNamedItem may fail silently. Only arm (and charge cooldown) after
        // the inventory confirms the grenade, including on existing race files.
        bool blink = IsBlink(ctx);
        if (blink)
        {
            ctx.Activated = false;
            if (!world.TryEquipDecoy(target!))
            {
                ctx.Services.Effects.PrintChat(target!, "Decoy Blink: no decoy received. Check your grenade inventory and try again.");
                return;
            }
            if (!world.IsBot(target!)) world.ExecuteClientCommand(target!, "slot9");
        }

        string triggerOn = action.GetString("trigger_on", "land").Trim().ToLowerInvariant();
        bool onDetonate = triggerOn == "detonate";
        bool removeDecoy = action.GetBool("remove_decoy", true);
        float maxDistance = Math.Clamp(action.GetLevelFloat("max_distance", ctx.SkillLevel, 2500f), 0f, 10000f);
        (int colorR, int colorG, int colorB) = PoisonSmokePrimitive.ParseRgbColor(action, 160, 100, 255);
        string sound = action.GetString("sound");
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));

        var cfg = new DecoyTeleportConfig(
            OnDetonate: onDetonate,
            RemoveDecoy: removeDecoy,
            MaxDistance: maxDistance,
            ColorR: colorR,
            ColorG: colorG,
            ColorB: colorB,
            Sound: sound);

        ctx.Services.State.SetDecoyTeleport(target!, cfg with { Blink = blink }, duration);
        ctx.Activated = true;

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string distStr = ((int)MathF.Round(maxDistance)).ToString();
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: distStr, duration: durStr));
        }
    }
}
