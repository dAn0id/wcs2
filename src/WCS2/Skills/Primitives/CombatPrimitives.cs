using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

// --- Direct, Reflected & Lifesteal Primitives ---

// Deals flat or rolled ("damage", "min_damage"/"max_damage") bonus damage to a victim,
// folding into DamageInfo when armor applies or dispatching separate skill damage otherwise.
public sealed class BonusDamagePrimitive : ISkillPrimitive
{
    public string Type => "bonus_damage";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        bool previousSuppression = ctx.SuppressPulse;
        ctx.SuppressPulse = true;
        var victim = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(victim) || !world.IsAlive(ctx.Owner))
            return;

        float damage = ResolveDamage(ctx, action);
        if (damage <= 0f) return;

        bool ignoreArmor = action.IgnoresArmor();
        string weaponHint = action.GetString("weapon_hint", string.IsNullOrEmpty(ctx.WeaponName) ? "world" : ctx.WeaponName);

        var critical = ctx.Skill?.Key is "critical_strike" or "critical_grenade" or "arcane_bolts" ? world.CloneOrigin(victim) : null;
        bool applied = true;
        // If inside OnPlayerTakeDamagePre with DamageInfo, fold directly into BonusDamage if not ignoring armor,
        // otherwise apply clean skill damage so kill attribution and damage numbers work reliably.
        if (ctx.DamageInfo != null && !ignoreArmor && world.Slot(victim!) == (ctx.Victim == null ? (int?)null : world.Slot(ctx.Victim)))
        {
            damage = ctx.Services.Combat.ReduceSkillDamage(victim, damage, action.ResolveDamageType());
            if (damage <= 0f) return;
            ctx.BonusDamage += damage;
        }
        else
        {
            applied = ctx.Services.Combat.DealDamage(victim!, ctx.Owner, damage, weaponHint, ignoreArmor: ignoreArmor, damageType: action.ResolveDamageType());
        }

        ctx.SuppressPulse = previousSuppression || !applied;
        if (applied && critical != null)
        {
            if (ctx.Skill?.Key == "arcane_bolts" && world.CloneOrigin(ctx.Owner) is { } caster)
                ctx.Services.Effects.PlaySkillFx(SkillFx.Bolt, caster, ctx.Owner, critical);
            else
            {
                ctx.Services.Effects.PlaySkillFx(ctx.Skill?.Key == "critical_grenade" ? SkillFx.Grenade : SkillFx.Critical, critical, ctx.Owner);
                ctx.Services.Effects.MarkCritical(ctx.Owner, victim!);
            }
        }

        string dmgText = ((int)Math.Round(damage)).ToString();
        string centerMsg = action.GetString("center_message");
        if (!string.IsNullOrEmpty(centerMsg))
            ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(centerMsg, ctx, dmgText));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg) && world.Slot(victim!) != world.Slot(ctx.Owner))
            ctx.Services.Effects.PrintChat(victim, SkillHelpers.FormatMessage(victimMsg, ctx, dmgText));
    }

    internal static float ResolveDamage(SkillContext ctx, SkillActionConfig action)
    {
        if (SkillHelpers.HasKey(action, "min_damage") || SkillHelpers.HasKey(action, "max_damage"))
        {
            int min = action.GetLevelInt("min_damage", ctx.SkillLevel, 1);
            int max = action.GetLevelInt("max_damage", ctx.SkillLevel, min);
            return SkillHelpers.RollInclusive(ctx.Services.Rng, min, max);
        }
        return action.GetLevelFloat("damage", ctx.SkillLevel, 0f);
    }
}

// Reflects flat or rolled skill damage back to the attacker ("damage", "min_damage"/"max_damage", "ignore_armor").
public sealed class ReflectDamagePrimitive : ISkillPrimitive
{
    private readonly RoundTracker? _roundTracker;

    internal ReflectDamagePrimitive(RoundTracker? roundTracker = null)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "reflect_damage";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var attacker = ctx.ResolveSingleTarget(action.Target == "self" ? "attacker" : action.Target);
        if (!world.IsAlive(attacker) || !world.IsAlive(ctx.Owner))
            return;
        if (world.Slot(attacker!) == world.Slot(ctx.Owner))
            return;

        float damage = BonusDamagePrimitive.ResolveDamage(ctx, action);
        if (!float.IsFinite(damage) || damage <= 0f) return;

        bool ignoreArmor = action.IgnoresArmor();
        string dmgText = ((int)Math.Round(damage)).ToString();
        string centerMsg = action.GetString("center_message");
        string formattedCenter = !string.IsNullOrEmpty(centerMsg) ? SkillHelpers.FormatMessage(centerMsg, ctx, dmgText) : string.Empty;
        string attackerMsg = action.GetString("attacker_message");
        string formattedAttacker = !string.IsNullOrEmpty(attackerMsg) ? SkillHelpers.FormatMessage(attackerMsg, ctx, dmgText) : string.Empty;

        // Defer DealDamage out of OnPlayerTakeDamagePre so lethal reflection never nests CommitSuicide + EventPlayerDeath.
        if (ctx.DamageInfo != null)
        {
            var services = ctx.Services;
            int capturedRound = _roundTracker?.CurrentRoundId ?? 0;
            int attackerSlot = world.Slot(attacker);
            ulong attackerSteamId = world.SteamId(attacker);
            bool attackerIsBot = world.IsBot(attacker);
            int ownerSlot = world.Slot(ctx.Owner);
            ulong ownerSteamId = world.SteamId(ctx.Owner);
            bool ownerIsBot = world.IsBot(ctx.Owner);

            services.RunNextFrame(() =>
            {
                try
                {
                    if (_roundTracker != null && (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive))
                        return;

                    var liveAttacker = world.Find(attackerSlot);
                    if (!world.IsAlive(liveAttacker)
                        || world.IsBot(liveAttacker!) != attackerIsBot
                        || (!attackerIsBot && world.SteamId(liveAttacker) != attackerSteamId))
                        return;

                    var liveOwner = world.Find(ownerSlot);
                    if (!world.IsValidPlayer(liveOwner)
                        || world.IsBot(liveOwner!) != ownerIsBot
                        || (!ownerIsBot && world.SteamId(liveOwner) != ownerSteamId))
                        return;

                    if (!world.IsEnemy(liveOwner, liveAttacker, services.Sessions.IsFriendlyFireAllowed()))
                        return;

                    if (!services.Combat.DealDamage(liveAttacker, liveOwner, damage, "world", ignoreArmor: ignoreArmor, damageType: action.ResolveDamageType()))
                        return;

                    if (world.CloneOrigin(liveOwner) is { } thorn)
                        services.Effects.PlaySkillFx(SkillFx.Thorns, thorn, liveOwner);
                    if (!string.IsNullOrEmpty(formattedCenter) && world.IsValidPlayer(liveOwner))
                        services.Effects.PrintCenter(liveOwner, formattedCenter);

                    if (!string.IsNullOrEmpty(formattedAttacker))
                        services.Effects.PrintCenter(liveAttacker, formattedAttacker);
                }
                catch (Exception ex)
                {
                    services.LogWarning($"[WCS2] Deferred reflect_damage failed: {ex.Message}");
                }
            });
            return;
        }

        if (ctx.Services.Combat.DealDamage(attacker, ctx.Owner, damage, "world", ignoreArmor: ignoreArmor, damageType: action.ResolveDamageType())
            && world.CloneOrigin(ctx.Owner) is { } thornOrigin)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Thorns, thornOrigin, ctx.Owner);

        if (!string.IsNullOrEmpty(formattedCenter))
            ctx.Services.Effects.PrintCenter(ctx.Owner, formattedCenter);

        if (!string.IsNullOrEmpty(formattedAttacker))
            ctx.Services.Effects.PrintCenter(attacker, formattedAttacker);
    }
}

// Heals the owner on hit via % of DamageDealt ("percent", "damage_cap"), rolled range
// ("min_heal"/"max_heal"), or flat "amount", capped by "max_cap" or pawn MaxHealth ("cap_to_max_health").
public sealed class VampiricPrimitive : ISkillPrimitive
{
    public string Type => "vampiric";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        bool previousSuppression = ctx.SuppressPulse;
        ctx.SuppressPulse = true;
        if (ctx.IsSkillDamage && action.GetBool("weapon_only", false)) return;

        var owner = ctx.ResolveSingleTarget(action.Target);
        var pawn = world.GetAlivePawn(owner);
        if (owner == null || pawn == null) return;

        bool capToMaxHealth = action.GetBool("cap_to_max_health", false);
        int maxCap = capToMaxHealth
            ? (world.MaxHealthOf(pawn) > 0 ? world.MaxHealthOf(pawn) : 100)
            : action.GetLevelInt("max_cap", ctx.SkillLevel, 260);
        if (maxCap > 0 && world.HealthOf(pawn) >= maxCap)
        {
            string capMsg = action.GetString("cap_message");
            if (!string.IsNullOrEmpty(capMsg))
                ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(capMsg, ctx, maxCap.ToString()));
            return;
        }

        // Resolve heal amount by priority: % of dealt damage -> rolled range -> flat amount
        int heal;
        if (SkillHelpers.HasKey(action, "percent"))
        {
            float pct = Math.Clamp(action.GetLevelFloat("percent", ctx.SkillLevel, 0.15f), 0.01f, 2.0f);
            float dmgCap = action.GetLevelFloat("damage_cap", ctx.SkillLevel, 150f);
            float effectiveDmg = dmgCap > 0f ? MathF.Min(ctx.DamageDealt, dmgCap) : ctx.DamageDealt;
            heal = effectiveDmg > 0f ? (int)MathF.Ceiling(effectiveDmg * pct) : 0;
        }
        else if (SkillHelpers.HasKey(action, "min_heal") || SkillHelpers.HasKey(action, "max_heal"))
        {
            int min = action.GetLevelInt("min_heal", ctx.SkillLevel, 12);
            int max = action.GetLevelInt("max_heal", ctx.SkillLevel, Math.Max(min, 20));
            heal = SkillHelpers.RollInclusive(ctx.Services.Rng, min, max);
        }
        else
        {
            heal = action.GetLevelInt("amount", ctx.SkillLevel, 15);
        }

        if (heal <= 0) return;

        int targetHp = maxCap > 0 ? Math.Min(world.HealthOf(pawn) + heal, maxCap) : world.HealthOf(pawn) + heal;
        int actualHeal = targetHp - world.HealthOf(pawn);
        if (actualHeal <= 0) return;

        if (ctx.Victim != null && world.Slot(ctx.Victim) != world.Slot(owner) &&
            world.CloneOrigin(ctx.Victim) is { } source && world.CloneOrigin(owner) is { } sink)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Blood, new Vector(source.X, source.Y, source.Z + 38),
                destination: new Vector(sink.X, sink.Y, sink.Z + 38));

        ctx.SuppressPulse = previousSuppression;
        ctx.Services.State.SetHealth(owner, targetHp, add: false, updateMaxHealth: !capToMaxHealth && targetHp > world.MaxHealthOf(pawn));
        if (ctx.Services is WcsPlugin plugin && ctx.Victim is { } victim)
            plugin.WeeklyEvent(owner, "leech", actualHeal, victim);
        ctx.Services.Effects.ShowHealing(owner, actualHeal);

        string centerMsg = action.GetString("center_message");
        if (!string.IsNullOrEmpty(centerMsg))
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(centerMsg, ctx, actualHeal.ToString()));
    }
}

// --- Area-of-Effect & Damage-Over-Time Primitives ---

// Damages up to "max_targets" enemies within "radius" around owner or victim ("center"), sorted nearest-first;
// respects Ultimate Immunity and refunds active-skill cooldowns when no valid target is struck.
public sealed class AoEDamagePrimitive : ISkillPrimitive
{
    public string Type => "aoe_damage";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        bool previousSuppression = ctx.SuppressPulse;
        ctx.SuppressPulse = true;
        string centerMode = action.GetString("center").ToLowerInvariant();
        bool centerOnVictim = (centerMode == "victim" || string.Equals(action.Target, "victim", StringComparison.OrdinalIgnoreCase)) && ctx.Victim != null;
        var centerPlayer = centerOnVictim ? ctx.Victim! : ctx.Owner;
        var origin = world.CloneOrigin(centerPlayer);
        if (origin == null)
        {
            if (ShouldRefund(ctx, action)) ctx.Activated = false;
            return;
        }

        float rawRadius = action.GetLevelFloat("radius", ctx.SkillLevel, 250f);
        if (!float.IsFinite(rawRadius) || rawRadius <= 0f)
        {
            if (ShouldRefund(ctx, action)) ctx.Activated = false;
            return;
        }
        float radius = MathF.Max(0f, rawRadius);
        int maxTargets = action.GetLevelInt("max_targets", ctx.SkillLevel, 20);
        bool respectImmunity = action.GetBool("respect_immunity", true);
        bool refundIfNone = ShouldRefund(ctx, action);
        bool drawBeams = action.GetBool("draw_beams", false);
        bool drawRings = action.GetBool("draw_rings", true);
        string weaponHint = action.GetString("weapon_hint", "hegrenade");
        string sound = action.GetString("sound");

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(ctx.Owner));
        if (!ffa && enemyTeam == null)
        {
            if (refundIfNone) ctx.Activated = false;
            return;
        }

        var candidates = ctx.Services.Combat.GetPlayersInRadius(origin, radius, teamFilter: enemyTeam, exclude: ctx.Owner, aliveOnly: true);
        if (candidates.Count == 0)
        {
            if (refundIfNone)
            {
                ctx.Activated = false;
                ctx.Services.Effects.PrintChat(ctx.Owner, "No enemies within range.");
            }
            return;
        }

        Color beamColor = SkillHelpers.ReadColor(action, "beam_color", Color.FromArgb(255, 160, 160, 230));
        Color ringColor = SkillHelpers.ReadColor(action, "ring_color", Color.FromArgb(255, 255, 120, 40));

        // Precompute squared distances once (avoid O(N log N) CloneOrigin allocations inside Sort)
        var sortedCandidates = new List<(CCSPlayerController Enemy, float DistSq)>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var cand = candidates[i];
            var candOrig = world.AnyOrigin(cand);
            float dSq = candOrig != null ? DistSq(origin, candOrig) : float.MaxValue;
            sortedCandidates.Add((cand, dSq));
        }
        sortedCandidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));

        // Apply damage nearest-first up to maxTargets; skip primary victim when splash is centered on them
        int hitCount = 0;
        int immuneCount = 0;
        int totalDamageDealt = 0;
        var casterBeamPos = new Vector(origin.X, origin.Y, origin.Z + 38f);

        foreach (var (enemy, _) in sortedCandidates)
        {
            if (hitCount >= maxTargets) break;
            if (centerOnVictim && world.Slot(enemy) == world.Slot(centerPlayer)) continue;
            if (!world.IsAlive(enemy)) continue;

            if (respectImmunity && world.IsUltimateImmune(ctx.Services, enemy))
            {
                immuneCount++;
                world.ImmunityFeedback(ctx.Services, enemy, "Your Ultimate Immunity blocked an enemy ultimate!");
                continue;
            }

            float dmg = BonusDamagePrimitive.ResolveDamage(ctx, action);
            if (dmg <= 0f) continue;

            var enemyPos = world.CloneOrigin(enemy);
            if (!ctx.Services.Combat.DealDamage(enemy, ctx.Owner, dmg, weaponHint, ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType()))
                continue;
            hitCount++;
            totalDamageDealt += (int)Math.Round(dmg);

            if (enemyPos != null)
            {
                if (drawBeams)
                {
                    var targetBeamPos = new Vector(enemyPos.X, enemyPos.Y, enemyPos.Z + 38f);
                    ctx.Services.Effects.DrawBeamPoints(casterBeamPos, targetBeamPos, beamColor, 3.0f, 0.7f);
                }
                if (drawRings)
                {
                    ctx.Services.Effects.DrawBeamRing(enemyPos, 45f, ringColor, 2.5f, 0.6f, 12, 20f);
                }
            }

            string targetMsg = action.GetString("target_message");
            if (!string.IsNullOrEmpty(targetMsg))
                ctx.Services.Effects.PrintCenter(enemy, SkillHelpers.FormatMessage(targetMsg, ctx, ((int)Math.Round(dmg)).ToString()));

            if (!string.IsNullOrEmpty(sound))
                ctx.Services.Effects.PlaySound(enemy, sound);
        }

        if (hitCount == 0)
        {
            if (immuneCount > 0)
                ctx.Services.Effects.PrintChat(ctx.Owner, "All nearby enemies are immune to ultimates!");
            if (refundIfNone)
                ctx.Activated = false;
            return;
        }

        ctx.SuppressPulse = previousSuppression;
        SkillFx? burst = ctx.Skill?.Key switch
        {
            "burning_inferno" => SkillFx.Inferno, "fan_of_knives" => SkillFx.Knives,
            "exploding_palm" => SkillFx.Palm, "suicide_bomber" => SkillFx.Plague, _ => null
        };
        if (burst.HasValue)
            ctx.Services.Effects.PlaySkillFx(burst.Value, origin, SkillHelpers.HasKey(action, "sound") ? null : ctx.Owner);

        if (drawRings)
        {
            float endRadius = MathF.Max(35f, MathF.Min(radius, 240f));
            ctx.Services.Effects.DrawShockwave(origin, 30f, endRadius, ringColor, waves: 3, waveInterval: 0.10f, ringLife: 0.35f, width: 3.5f, zOffset: 22f);
            if (radius >= 150f)
                ctx.Services.Effects.SpawnParticle(origin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);
        }

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(ctx.Owner, sound);

        string centerMsg = action.GetString("center_message");
        if (!string.IsNullOrEmpty(centerMsg))
        {
            ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(
                centerMsg,
                ctx,
                value: hitCount.ToString(),
                count: hitCount.ToString(),
                extra: totalDamageDealt.ToString(),
                amount: totalDamageDealt.ToString(),
                damage: totalDamageDealt.ToString()));
        }
        else if (ctx.Trigger == SkillTrigger.PlayerUltimate)
            ctx.Services.Effects.PrintCenter(ctx.Owner, $"{ctx.Skill?.Name ?? "Ability"} struck {hitCount} enemy(s)!");
    }

    private static bool ShouldRefund(SkillContext ctx, SkillActionConfig action)
    {
        if (action.Params.ContainsKey("refund_if_none"))
            return action.GetBool("refund_if_none", false);
        return ctx.Trigger == SkillTrigger.PlayerUltimate || ctx.Trigger == SkillTrigger.PlayerAbility;
    }

    private static float DistSq(Vector a, Vector b)
    {
        float dx = a.X - b.X;
        float dy = a.Y - b.Y;
        float dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }
}

// Applies a timed damage-over-time burn/poison effect ("damage_per_tick", "interval", "duration",
// "weapon_hint") with optional burn-immunity bypass ("ignore_burn_immunity") and stack guard ("prevent_stack_key").
public sealed class BurnDotPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal BurnDotPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "burn_dot";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var victim = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(victim) || !world.IsAlive(ctx.Owner))
            return;

        bool ignoreBurnImmunity = action.GetBool("ignore_burn_immunity", false);
        if (!ignoreBurnImmunity && ctx.Services.State.IsBurnImmune(victim!))
        {
            ctx.Activated = false;
            return;
        }

        string preventKey = action.GetString("prevent_stack_key");
        if (!string.IsNullOrEmpty(preventKey) && ctx.Services.State.GetCustomData<bool>(victim!, preventKey))
        {
            ctx.Activated = false;
            return;
        }

        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 3.0f);
        if (duration <= 0f)
        {
            ctx.Activated = false;
            return;
        }
        float damagePerTick = action.GetLevelFloat("damage_per_tick", ctx.SkillLevel, 4.0f);
        float interval = Math.Max(0.25f, action.GetLevelFloat("interval", ctx.SkillLevel, 0.5f));
        string weaponHint = action.GetString("weapon_hint", "inferno");
        if (string.IsNullOrWhiteSpace(weaponHint))
            weaponHint = "inferno";
        Color fxColor = SkillHelpers.ReadColor(action, "color", Color.FromArgb(255, 232, 111, 0));

        var services = ctx.Services;
        int victimSlot = world.Slot(victim!);
        ulong victimSteamId = world.SteamId(victim);
        bool victimIsBot = world.IsBot(victim);
        int attackerSlot = world.Slot(ctx.Owner);
        ulong attackerSteamId = world.SteamId(ctx.Owner);
        bool attackerIsBot = world.IsBot(ctx.Owner);

        // Optional non-stacking guard: mark victim for duration and clear safely on expiry
        if (!string.IsNullOrEmpty(preventKey))
        {
            string guardTag = $"guard_{preventKey}";
            services.State.CancelPlayerTimersBySlot(victimSlot, guardTag);
            services.State.SetCustomData(victim, preventKey, true);
            SkillHelpers.TrackDebuff(services.State, victim, preventKey);
            services.State.SchedulePlayerTimer(victim, duration, () =>
            {
                var liveVic = world.Find(victimSlot);
                if (world.IsValidPlayer(liveVic) && world.IsBot(liveVic!) == victimIsBot && (victimIsBot || world.SteamId(liveVic) == victimSteamId))
                    services.State.SetCustomData(liveVic, preventKey, false);
            }, repeat: false, tag: guardTag);
        }

        // Visual beam from attacker to victim
        var start = world.CloneOrigin(ctx.Owner);
        var end = world.CloneOrigin(victim);
        bool showFire = action.ResolveDamageType() is "fire" or "poison" || ctx.Skill?.Key == "warden_shadow_strike";
        SkillFx dotFx = action.ResolveDamageType() == "poison" || ctx.Skill?.Key == "warden_shadow_strike" ? SkillFx.Poison : SkillFx.Fire;
        if (end != null && showFire && world.IsVisible(victim))
            services.Effects.PlaySkillFx(dotFx, end, ctx.Owner, timing: new(duration));
        if (start != null && end != null)
        {
            services.Effects.DrawBeamPoints(
                new Vector(start.X, start.Y, start.Z + 25f),
                new Vector(end.X, end.Y, end.Z + 25f),
                fxColor, 3.0f, 0.7f);
        }

        // Schedule repeating DoT ticks; cancel cleanly on round end, victim death, or slot reuse,
        // and re-validate attacker identity each tick for accurate kill attribution.
        int ticksRemaining = Math.Max(1, (int)Math.Round(duration / interval));
        int totalTicks = ticksRemaining;
        int fireStride = Math.Max(1, (int)MathF.Ceiling(0.5f / interval));
        int capturedRound = _roundTracker.CurrentRoundId;
        string dotTag = $"dot_{ctx.Skill?.Key ?? "burn"}";

        services.State.CancelPlayerTimersBySlot(victimSlot, dotTag);
        services.State.SchedulePlayerTimer(victim, interval, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive || ticksRemaining <= 0)
            {
                services.State.CancelPlayerTimersBySlot(victimSlot, dotTag);
                return;
            }

            var liveVic = world.Find(victimSlot);
            if (!world.IsAlive(liveVic) || world.IsBot(liveVic!) != victimIsBot || (!victimIsBot && world.SteamId(liveVic) != victimSteamId))
            {
                services.State.CancelPlayerTimersBySlot(victimSlot, dotTag);
                return;
            }

            ticksRemaining--;

            CCSPlayerController? validAttacker = null;
            var candAtt = world.Find(attackerSlot);
            if (world.IsValidPlayer(candAtt) && world.IsBot(candAtt!) == attackerIsBot && (attackerIsBot || world.SteamId(candAtt) == attackerSteamId))
                validAttacker = candAtt;

            services.Combat.DealDamage(liveVic, validAttacker, damagePerTick, weaponHint, ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType());

            var pos = world.CloneOrigin(liveVic);
            if (pos != null && world.IsAlive(liveVic))
            {
                int tick = totalTicks - ticksRemaining;
                if (showFire && ticksRemaining > 0 && tick % fireStride == 0 && world.IsVisible(liveVic))
                    services.Effects.PlaySkillFx(dotFx, pos, timing: new(duration, tick * interval));
                services.Effects.DrawBeamRing(pos, 32f, fxColor, 2.0f, 0.4f, 10, 15f);
            }

            if (ticksRemaining <= 0 || !world.IsAlive(liveVic))
                services.State.CancelPlayerTimersBySlot(victimSlot, dotTag);
        }, repeat: true, tag: dotTag);
        if (services.State is Core.PlayerStateManager manager)
            manager.DescribePeriodicEffect(victimSlot, dotTag, totalTicks * interval, damagePerTick / interval, dotFx == SkillFx.Poison);

        string attackerMsg = action.GetString("attacker_message");
        if (!string.IsNullOrEmpty(attackerMsg))
            ctx.Services.Effects.PrintChat(ctx.Owner, SkillHelpers.FormatMessage(attackerMsg, ctx, duration.ToString("0.#")));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintChat(victim!, SkillHelpers.FormatMessage(victimMsg, ctx, duration.ToString("0.#")));
    }
}

// --- Economy, Drain & Survival Primitives ---

// Transfers up to "amount" in-game cash from victim to owner (clamped to victim's balance).
public sealed class StealCashPrimitive : ISkillPrimitive
{
    public string Type => "steal_cash";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        bool previousSuppression = ctx.SuppressPulse;
        ctx.SuppressPulse = true;
        var victim = ctx.ResolveSingleTarget(action.Target == "self" ? "victim" : action.Target);
        if (!world.IsAlive(victim) || !world.IsAlive(ctx.Owner))
            return;

        int requested = action.GetLevelInt("amount", ctx.SkillLevel, 50);
        if (requested <= 0) return;

        int victimCash = world.GetCash(victim);
        int stolen = Math.Min(requested, Math.Max(0, victimCash));
        if (stolen <= 0) return;

        ctx.SuppressPulse = previousSuppression;
        ctx.Services.State.SetCash(victim!, -stolen, add: true);
        ctx.Services.State.SetCash(ctx.Owner, stolen, add: true);
        if (world.CloneOrigin(victim) is { } purse && world.CloneOrigin(ctx.Owner) is { } receiver)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Mana, purse, ctx.Owner, receiver);

        var start = world.CloneOrigin(ctx.Owner);
        var end = world.CloneOrigin(victim);
        if (start != null && end != null)
        {
            ctx.Services.Effects.DrawBeamPoints(
                new Vector(start.X, start.Y, start.Z + 25f),
                new Vector(end.X, end.Y, end.Z + 25f),
                Color.FromArgb(255, 100, 255, 248), 3.0f, 0.7f);
        }

        string attackerMsg = action.GetString("attacker_message");
        if (!string.IsNullOrEmpty(attackerMsg))
            ctx.Services.Effects.PrintChat(ctx.Owner, SkillHelpers.FormatMessage(attackerMsg, ctx, stolen.ToString()));

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg))
            ctx.Services.Effects.PrintChat(victim!, SkillHelpers.FormatMessage(victimMsg, ctx, stolen.ToString()));
    }
}

// Converts "cost" cash into "amount" HP when the caster is at or below "max_hp_threshold";
// refunds activation if the caster is over the threshold or lacks funds.
public sealed class CashToHealthPrimitive : ISkillPrimitive
{
    public string Type => "cash_to_health";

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

        int healAmount = Math.Max(0, action.GetLevelInt("amount", ctx.SkillLevel, 15));
        int cost = Math.Max(0, action.GetLevelInt("cost", ctx.SkillLevel, 100));
        int maxHpThreshold = action.GetLevelInt("max_hp_threshold", ctx.SkillLevel, 175);

        if (healAmount <= 0)
        {
            ctx.Activated = false;
            return;
        }

        if (world.HealthOf(pawn) > maxHpThreshold)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, $"You already have over {maxHpThreshold} HP!");
            return;
        }

        int cash = world.GetCash(owner);
        if (cash < cost)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, action.GetString("broke_message", $"Not enough cash! Need ${cost}."));
            return;
        }

        if (action.GetBool("cap_at_max_health", false))
        {
            healAmount = Math.Min(healAmount, world.MaxHealthOf(pawn) - world.HealthOf(pawn));
            if (healAmount <= 0)
            {
                ctx.Activated = false;
                ctx.Services.Effects.PrintChat(owner, "Already at full health.");
                return;
            }
        }
        if (cost > 0)
            ctx.Services.State.SetCash(owner, -cost, add: true);
        int newHp = world.HealthOf(pawn) + healAmount;
        ctx.Services.State.SetHealth(owner, newHp, add: false, updateMaxHealth: newHp > world.MaxHealthOf(pawn));
        ctx.Services.Effects.ShowHealing(owner, healAmount);

        string message = action.GetString("heal_message");
        if (message.Length > 0) ctx.Services.Effects.PrintChat(owner, message.Replace("{amount}", healAmount.ToString()));
        else ctx.Services.Effects.PrintCenter(owner, $"Curing Ritual healed you for +{healAmount} HP!");
        var origin = world.CloneOrigin(owner);
        if (origin != null)
        {
            ctx.Services.Effects.PlaySkillFx(SkillFx.Heal, origin, owner);
            if (ctx.Skill?.Key == "midnight_snack") ctx.Services.Effects.PlaySkillFx(SkillFx.Snack, origin, owner);
            ctx.Services.Effects.DrawBeamRing(origin, 50f, Color.FromArgb(220, 255, 255, 220), 2.5f, 1.0f, 16, 25f);
            ctx.Services.Effects.DrawBeamRing(origin, 55f, Color.FromArgb(220, 255, 235, 140), 2.5f, 1.0f, 16, 35f);
        }
    }
}

// Strikes one random living enemy map-wide for "damage", healing the caster ("heal", "health_cap")
// and granting bonus armor ("armor", "armor_cap") if the hit lands.
public sealed class RandomEnemyDrainPrimitive : ISkillPrimitive
{
    public string Type => "random_enemy_drain";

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

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        var enemies = ctx.Services.Sessions.GetAlivePlayers(enemyTeam)
            .Where(p => world.IsAlive(p) && world.Slot(p) != world.Slot(owner))
            .ToList();

        if (enemies.Count == 0)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "No living enemies to target.");
            return;
        }

        var target = enemies[ctx.Services.Rng.Next(enemies.Count)];
        if (world.IsUltimateImmune(ctx.Services, target))
        {
            // Keep ctx.Activated = true so cooldown applies and caster cannot spam until rolling a non-immune target
            world.ImmunityFeedback(ctx.Services, target, "Your Ultimate Immunity blocked Locust Swarm!");
            ctx.Services.Effects.PrintChat(owner, $"{world.Name(target)} is immune to ultimates!");
            return;
        }

        float damage = action.GetLevelFloat("damage", ctx.SkillLevel, 35f);
        int heal = action.GetLevelInt("heal", ctx.SkillLevel, 35);
        int healthCap = action.GetLevelInt("health_cap", ctx.SkillLevel, 225);
        int armorBonus = action.GetLevelInt("armor", ctx.SkillLevel, 10);
        int armorCap = action.GetLevelInt("armor_cap", ctx.SkillLevel, 250);

        if (!ctx.Services.Combat.DealDamage(target, owner, damage, "world", ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType()))
        {
            ctx.Services.Effects.PrintCenter(owner, $"Locust Swarm was blocked by {world.Name(target)}!");
            return;
        }

        int oldHp = world.HealthOf(pawn);
        int newHp = Math.Min(oldHp + heal, healthCap);
        if (newHp > oldHp)
        {
            ctx.Services.State.SetHealth(owner, newHp, add: false, updateMaxHealth: newHp > world.MaxHealthOf(pawn));
            ctx.Services.Effects.ShowHealing(owner, newHp - oldHp);
            ctx.Services.Effects.PrintChat(owner, newHp >= healthCap
                ? $"Locust Swarm reached health cap ({healthCap} HP)."
                : $"Locust Swarm drained +{newHp - oldHp} HP!");
        }

        int currentArmor = world.ArmorOf(pawn);
        int newArmor = Math.Min(currentArmor + armorBonus, armorCap);
        if (newArmor > currentArmor)
        {
            ctx.Services.State.SetArmor(owner, newArmor, add: false, giveHelmet: true);
            ctx.Services.Effects.PrintChat(owner, newArmor >= armorCap
                ? $"Locust Swarm reached armor cap ({armorCap})."
                : $"Locust Swarm granted +{newArmor - currentArmor} armor!");
        }

        if (world.CloneOrigin(target) is { } swarm && world.CloneOrigin(owner) is { } locustOwner)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Locust, swarm, owner, locustOwner);
        ctx.Services.Effects.PrintCenter(owner, $"Locust Swarm hit {world.Name(target)} for {(int)damage} damage!");
        ctx.Services.Effects.PrintCenter(target, $"You were struck by {world.Name(owner)}'s Locust Swarm!");

        var origin = world.CloneOrigin(owner);
        if (origin != null)
        {
            ctx.Services.Effects.DrawHelix(
                origin,
                radius: 52f,
                height: 95f,
                color: Color.FromArgb(230, 0, 120, 255),
                secondaryColor: Color.FromArgb(230, 80, 220, 255),
                duration: 1.15f,
                width: 2.8f,
                doubleHelix: true,
                turns: 1.5f);
            ctx.Services.Effects.SpawnParticle(
                new Vector(origin.X, origin.Y, origin.Z + 20f),
                "particles/ui/ui_electric_exp_glow.vpcf",
                1.4f);
        }
    }
}

// Intercepts lethal incoming damage, cancels the blow, sets health to "survive_hp", and grants
// brief godmode ("invuln_duration") up to "max_per_round" times per round.
public sealed class CheatDeathPrimitive : ISkillPrimitive
{
    public string Type => "cheat_death";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var pawn = world.GetAlivePawn(owner);
        if (pawn == null || (ctx.DamageInfo == null && !ctx.IsLethalSavePhase) || world.HealthOf(pawn) <= 0)
        {
            ctx.Activated = false;
            return;
        }

        if (ctx.CancelDamage)
        {
            ctx.Activated = false;
            return;
        }

        // Prefer ctx.DamageDealt (WcsPlugin populates post-armor estimated HP damage on IsLethalSavePhase)
        float incoming = ctx.DamageDealt > 0f
            ? ctx.DamageDealt
            : (ctx.DamageInfo != null ? ctx.DamageInfo.Damage : 0f);
        float scaledIncoming = incoming * MathF.Max(0f, ctx.DamageMultiplier);
        if (scaledIncoming < world.HealthOf(pawn))
        {
            ctx.Activated = false;
            return;
        }

        int maxPerRound = action.GetLevelInt("max_per_round", ctx.SkillLevel, 1);
        if (maxPerRound > 0 && ctx.Services.State.GetRoundProcCount(world.Slot(owner), "cheat_death") >= maxPerRound)
        {
            ctx.Activated = false;
            return;
        }

        if (SkillHelpers.HasKey(action, "chance"))
        {
            float extraChance = Math.Clamp(action.GetLevelFloat("chance", ctx.SkillLevel, 100f), 0f, 100f);
            if (!SkillHelpers.RollChance(ctx.Services.Rng, extraChance))
            {
                ctx.Activated = false;
                return;
            }
        }

        // Cancel the lethal blow, clamp HP to survive_hp, and apply brief invulnerability against same-tick follow-up hits
        int surviveHp = Math.Clamp(action.GetLevelInt("survive_hp", ctx.SkillLevel, 1), 1, Math.Max(1, world.MaxHealthOf(pawn)));
        float invulnDuration = MathF.Max(0f, action.GetLevelFloat("invuln_duration", ctx.SkillLevel, 0.35f));

        ctx.CancelDamage = true;
        int targetHp = ctx.IsLethalSavePhase || surviveHp >= world.HealthOf(pawn)
            ? surviveHp
            : world.HealthOf(pawn);
        ctx.Services.State.SetHealth(owner, targetHp, add: false, updateMaxHealth: false);
        if (invulnDuration > 0f)
        {
            ctx.Services.State.SetGodMode(owner, true, invulnDuration);
            SkillHelpers.FollowFx(world, ctx.Services, owner, SkillFx.Guard, invulnDuration);
        }

        ctx.Services.State.IncrementRoundProcCount(world.Slot(owner), "cheat_death");

        string msg = action.GetString("message", "Cheat Death saved you with {value} HP!");
        if (!string.IsNullOrEmpty(msg))
        {
            string hpStr = targetHp.ToString();
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(msg, ctx, value: hpStr, amount: hpStr));
        }

        var origin = world.CloneOrigin(owner);
        if (origin != null)
        {
            Color beaconColor = SkillHelpers.ReadColor(action, "color", Color.FromArgb(240, 255, 200, 70));
            ctx.Services.Effects.DrawPillar(origin, radius: 42f, height: 130f, color: beaconColor, duration: 1.1f, rays: 4, width: 3.5f);
            ctx.Services.Effects.SpawnParticle(
                new Vector(origin.X, origin.Y, origin.Z + 20f),
                "particles/ui/ui_electric_exp_glow.vpcf",
                1.5f);
        }

        ctx.Activated = true;
    }
}

// --- Cleave & Aimed Explosion Primitives ---

// Deals a percentage ("percent", clamped by "min_damage"/"max_damage") of weapon DamageDealt
// to nearby enemies around the primary victim ("radius", optional linear "falloff"); ignores skill damage to prevent recursion.
public sealed class SplashDamagePrimitive : ISkillPrimitive
{
    public string Type => "splash_damage";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        bool previousSuppression = ctx.SuppressPulse;
        ctx.SuppressPulse = true;
        if (ctx.IsSkillDamage || ctx.DamageDealt <= 0f || !world.IsAlive(ctx.Owner) || ctx.Victim == null)
            return;

        var victimOrigin = world.CloneOrigin(ctx.Victim);
        if (victimOrigin == null)
            return;

        float percent = MathF.Max(0f, action.GetLevelFloat("percent", ctx.SkillLevel, 35f));
        if (percent <= 0f)
            return;

        float baseSplash = ctx.DamageDealt * (percent / 100f);
        float minDamage = MathF.Max(0f, action.GetLevelFloat("min_damage", ctx.SkillLevel, 1f));
        float maxDamage = MathF.Max(0f, action.GetLevelFloat("max_damage", ctx.SkillLevel, 0f));
        if (maxDamage > 0f)
            baseSplash = MathF.Min(baseSplash, maxDamage);
        if (baseSplash < minDamage)
            baseSplash = minDamage;

        float radius = MathF.Max(1f, action.GetLevelFloat("radius", ctx.SkillLevel, 200f));
        bool falloff = action.GetBool("falloff", false);
        string weaponHint = action.GetString("weapon_hint", string.IsNullOrEmpty(ctx.WeaponName) ? "hegrenade" : ctx.WeaponName);

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(ctx.Owner));
        if (!ffa && enemyTeam == null)
            return;

        var candidates = ctx.Services.Combat.GetPlayersInRadius(victimOrigin, radius, teamFilter: enemyTeam, exclude: ctx.Owner, aliveOnly: true);
        int primaryVictimSlot = world.Slot(ctx.Victim);
        int hitCount = 0;

        foreach (var enemy in candidates)
        {
            if (!world.IsAlive(enemy) || world.Slot(enemy) == primaryVictimSlot || world.Slot(enemy) == world.Slot(ctx.Owner))
                continue;

            float dmg = baseSplash;
            if (falloff)
            {
                var enemyPos = world.CloneOrigin(enemy);
                if (enemyPos != null)
                {
                    float dx = enemyPos.X - victimOrigin.X;
                    float dy = enemyPos.Y - victimOrigin.Y;
                    float dz = enemyPos.Z - victimOrigin.Z;
                    float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                    float factor = Math.Clamp(1f - (dist / radius), 0.1f, 1f);
                    dmg = MathF.Max(minDamage, baseSplash * factor);
                }
            }

            if (dmg <= 0f)
                continue;

            ctx.Services.Combat.DealDamage(enemy, ctx.Owner, dmg, weaponHint, ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType());
            hitCount++;
        }

        ctx.SuppressPulse = previousSuppression || hitCount == 0;
        if (hitCount > 0 && (action.Params.ContainsKey("ring_color") || action.Params.ContainsKey("r")))
        {
            Color ringColor = SkillHelpers.ReadColor(action, "ring_color", Color.FromArgb(220, 255, 140, 40));
            float endRadius = MathF.Max(35f, MathF.Min(radius, 240f));
            ctx.Services.Effects.DrawShockwave(victimOrigin, 30f, endRadius, ringColor, waves: 2, waveInterval: 0.10f, ringLife: 0.32f, width: 2.8f, zOffset: 18f);
            if (radius >= 150f)
                ctx.Services.Effects.SpawnParticle(victimOrigin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.2f);
        }
    }
}

// Acquires the enemy closest to the caster's crosshair within "aim_cone_degrees" and "max_distance"
// (with optional LOS and Ultimate Immunity checks) and detonates a distance-falloff AoE blast on them.
public sealed class AimExplosionPrimitive : ISkillPrimitive
{
    public const string DefaultImpactParticle1 = "particles/survival_fx/gas_cannister_impact.vpcf";
    public const string DefaultImpactParticle2 = "particles/ui/ui_electric_exp_glow.vpcf";
    public const string DefaultSound = "UIPanorama.equip_musicKit";

    public string Type => "aim_explosion";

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

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        float baseDamage = MathF.Max(0f, action.GetLevelFloat("damage", ctx.SkillLevel, 60f));
        float minDamage = MathF.Max(0f, action.GetLevelFloat("min_damage", ctx.SkillLevel, 10f));
        float radius = MathF.Max(1f, action.GetLevelFloat("radius", ctx.SkillLevel, 220f));
        float maxDistance = MathF.Max(50f, action.GetLevelFloat("max_distance", ctx.SkillLevel, 1500f));
        float aimConeDeg = Math.Clamp(action.GetLevelFloat("aim_cone_degrees", ctx.SkillLevel, 8.0f), 0.5f, 45f);
        bool requireLos = action.GetBool("require_los", true);
        bool respectImmunity = action.GetBool("respect_immunity", true);

        // Compute caster eye origin and unit forward vector for crosshair cone selection
        float eyeZ = world.EyeHeight(pawn);
        var eye = new Vector(pawnOrigin.X, pawnOrigin.Y, pawnOrigin.Z + eyeZ);

        var eyeAngles = world.Angles(pawn);
        float pitchRad = eyeAngles.X * (MathF.PI / 180f);
        float yawRad = eyeAngles.Y * (MathF.PI / 180f);
        float cosPitch = MathF.Cos(pitchRad);
        float fwdX = cosPitch * MathF.Cos(yawRad);
        float fwdY = cosPitch * MathF.Sin(yawRad);
        float fwdZ = -MathF.Sin(pitchRad);

        float minDot = MathF.Cos(aimConeDeg * (MathF.PI / 180f));

        CCSPlayerController? bestTarget = null;
        float bestDot = -2f;
        float bestDist = float.MaxValue;
        bool sawImmuneInCrosshair = false;

        foreach (var cand in ctx.Services.Sessions.GetAlivePlayers(enemyTeam))
        {
            if (!world.IsAlive(cand) || world.Slot(cand) == world.Slot(owner))
                continue;
            if (!ffa && world.Team(cand) == world.Team(owner))
                continue;

            var candOrigin = world.CloneOrigin(cand);
            if (candOrigin == null)
                continue;

            float dx = candOrigin.X - eye.X;
            float dy = candOrigin.Y - eye.Y;
            float dz = (candOrigin.Z + 36f) - eye.Z;
            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist < 1f || dist > maxDistance)
                continue;

            float dot = (dx * fwdX + dy * fwdY + dz * fwdZ) / dist;
            if (dot < minDot)
                continue;

            if (requireLos)
            {
                var targetCenter = new Vector(candOrigin.X, candOrigin.Y, candOrigin.Z + 36f);
                if (!ctx.Services.Teleport.HasLineOfSight(owner, targetCenter))
                    continue;
            }

            if (respectImmunity && world.IsUltimateImmune(ctx.Services, cand))
            {
                sawImmuneInCrosshair = true;
                continue;
            }

            if (dot > bestDot + 1e-4f || (MathF.Abs(dot - bestDot) <= 1e-4f && dist < bestDist))
            {
                bestDot = dot;
                bestDist = dist;
                bestTarget = cand;
            }
        }

        if (bestTarget == null)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, sawImmuneInCrosshair
                ? "Target is immune to ultimates!"
                : "No enemy in your crosshair!");
            return;
        }

        var targetOrigin = world.CloneOrigin(bestTarget);
        if (targetOrigin == null)
        {
            ctx.Activated = false;
            return;
        }

        // Detonate around the locked target with linear radial falloff down to minDamage
        var enemies = ctx.Services.Combat.GetPlayersInRadius(targetOrigin, radius, teamFilter: enemyTeam, exclude: owner, aliveOnly: true);
        int hitCount = 0;
        foreach (var enemy in enemies)
        {
            if (!world.IsAlive(enemy) || world.Slot(enemy) == world.Slot(owner))
                continue;
            if (!ffa && world.Team(enemy) == world.Team(owner))
                continue;
            if (respectImmunity && world.IsUltimateImmune(ctx.Services, enemy))
            {
                world.ImmunityFeedback(ctx.Services, enemy, "Your Ultimate Immunity blocked an enemy ultimate!");
                continue;
            }

            var enemyOrigin = world.CloneOrigin(enemy);
            if (enemyOrigin == null)
                continue;

            float dx = enemyOrigin.X - targetOrigin.X;
            float dy = enemyOrigin.Y - targetOrigin.Y;
            float dz = enemyOrigin.Z - targetOrigin.Z;
            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            float falloff = MathF.Max(0f, 1f - (dist / radius));
            float dmg = MathF.Max(minDamage, MathF.Floor(baseDamage * falloff));

            if (ctx.Services.Combat.DealDamage(enemy, owner, dmg, "molotov", ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType()))
                hitCount++;
        }

        string impact1 = action.GetString("impact_particle_1");
        if (string.IsNullOrWhiteSpace(impact1)) impact1 = DefaultImpactParticle1;
        string impact2 = action.GetString("impact_particle_2");
        if (string.IsNullOrWhiteSpace(impact2)) impact2 = DefaultImpactParticle2;

        ctx.Services.Effects.SpawnParticle(new Vector(targetOrigin.X, targetOrigin.Y, targetOrigin.Z + 10f), impact1, 3f);
        ctx.Services.Effects.SpawnParticle(new Vector(targetOrigin.X, targetOrigin.Y, targetOrigin.Z), impact2, 3f);

        string sound = action.GetString("sound", DefaultSound);
        if (ctx.Skill?.Key == "pyro_detonation")
        {
            bool useFamily = sound == DefaultSound;
            ctx.Services.Effects.PlaySkillFx(SkillFx.Solar, targetOrigin, useFamily ? owner : null);
            if (useFamily) sound = "";
        }
        if (!string.IsNullOrWhiteSpace(sound))
        {
            ctx.Services.Effects.EmitSound(owner, sound, 0.5f);
        }

        string message = action.GetString("message");
        if (!string.IsNullOrEmpty(message))
        {
            string dmgStr = ((int)Math.Round(baseDamage)).ToString();
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(
                message,
                ctx,
                value: dmgStr,
                damage: dmgStr,
                count: hitCount.ToString(),
                victimName: world.Name(bestTarget)));
        }

        ctx.Activated = true;
    }
}

// Arcs lightning from the caster to an initial target (victim or crosshair/nearest enemy within "range")
// and jumps hop-to-hop to the nearest unvisited enemy within "jump_radius" up to "max_jumps" targets,
// decaying damage by "damage_decay" per jump and drawing chest-height beams between each hop.
public sealed class ChainLightningPrimitive : ISkillPrimitive
{
    public string Type => "chain_lightning";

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

        float baseDamage = action.GetLevelFloat("damage", ctx.SkillLevel, 25f);
        if (baseDamage <= 0f)
        {
            ctx.Activated = false;
            return;
        }

        int maxJumps = Math.Clamp(action.GetLevelInt("max_jumps", ctx.SkillLevel, 3), 1, 8);
        float jumpRadius = MathF.Max(50f, action.GetLevelFloat("jump_radius", ctx.SkillLevel, 350f));
        float damageDecay = Math.Clamp(action.GetLevelFloat("damage_decay", ctx.SkillLevel, 0.80f), 0.1f, 1.0f);
        float range = MathF.Max(100f, action.GetLevelFloat("range", ctx.SkillLevel, 1200f));
        bool ignoreArmor = action.IgnoresArmor();
        bool respectImmunity = action.GetBool("respect_immunity", true);
        string sound = action.GetString("sound");
        Color beamColor = ParseColorParam(action, "color", Color.FromArgb(255, 80, 180, 255));

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        var ownerOrigin = new Vector(rawOwnerOrigin.X, rawOwnerOrigin.Y, rawOwnerOrigin.Z);
        bool isActiveTrigger = ctx.Trigger is SkillTrigger.PlayerUltimate or SkillTrigger.PlayerAbility;

        // Acquire initial target: direct victim on attack triggers, or crosshair/nearest enemy within range on active casts
        CCSPlayerController? initialTarget = null;
        bool sawImmune = false;

        if (ctx.Victim != null)
        {
            if (!world.IsAlive(ctx.Victim) || !world.IsEnemy(owner, ctx.Victim, ffa))
            {
                ctx.Activated = false;
                return;
            }

            if (respectImmunity && world.IsUltimateImmune(ctx.Services, ctx.Victim))
            {
                world.ImmunityFeedback(ctx.Services, ctx.Victim, "Your Ultimate Immunity blocked Chain Lightning!");
                if (isActiveTrigger)
                    ctx.Services.Effects.PrintChat(owner, $"{world.Name(ctx.Victim)} is immune to ultimates!");
                ctx.Activated = false;
                return;
            }

            initialTarget = ctx.Victim;
        }
        else
        {
            float eyeZ = world.EyeHeight(ownerPawn);
            var eye = new Vector(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z + eyeZ);

            var view = world.Angles(ownerPawn);

            float pitchRad = view.X * (MathF.PI / 180f);

            float yawRad = view.Y * (MathF.PI / 180f);
            float cosPitch = MathF.Cos(pitchRad);
            float fwdX = cosPitch * MathF.Cos(yawRad);
            float fwdY = cosPitch * MathF.Sin(yawRad);
            float fwdZ = -MathF.Sin(pitchRad);
            float minAimDot = MathF.Cos(25f * (MathF.PI / 180f));
            float maxRangeSq = range * range;

            CCSPlayerController? bestAimTarget = null;
            float bestAimDot = minAimDot;
            float bestAimDist = float.MaxValue;

            CCSPlayerController? nearestTarget = null;
            float nearestDistSq = float.MaxValue;

            foreach (var cand in ctx.Services.Sessions.GetAlivePlayers(enemyTeam))
            {
                if (!world.IsAlive(cand) || world.Slot(cand) == world.Slot(owner))
                    continue;
                if (!ffa && world.Team(cand) == world.Team(owner))
                    continue;

                var candOrigin = world.CloneOrigin(cand);
                if (candOrigin == null)
                    continue;

                float originDistSq = DistSq(ownerOrigin, candOrigin);
                if (originDistSq > maxRangeSq)
                    continue;

                if (respectImmunity && world.IsUltimateImmune(ctx.Services, cand))
                {
                    sawImmune = true;
                    continue;
                }

                if (originDistSq < nearestDistSq)
                {
                    nearestDistSq = originDistSq;
                    nearestTarget = cand;
                }

                var candChest = new Vector(candOrigin.X, candOrigin.Y, candOrigin.Z + 45f);
                float dx = candChest.X - eye.X;
                float dy = candChest.Y - eye.Y;
                float dz = candChest.Z - eye.Z;
                float eyeDist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (eyeDist < 1f || eyeDist > range)
                    continue;

                float dot = (dx * fwdX + dy * fwdY + dz * fwdZ) / eyeDist;
                if (dot >= bestAimDot && ctx.Services.Teleport.HasLineOfSight(owner, candChest))
                {
                    if (dot > bestAimDot + 1e-4f || eyeDist < bestAimDist)
                    {
                        bestAimDot = dot;
                        bestAimDist = eyeDist;
                        bestAimTarget = cand;
                    }
                }
            }

            initialTarget = bestAimTarget ?? nearestTarget;
        }

        if (initialTarget == null)
        {
            ctx.Activated = false;
            if (isActiveTrigger)
            {
                ctx.Services.Effects.PrintChat(owner, sawImmune
                    ? "Nearby enemies are immune to ultimates!"
                    : "No enemies within range.");
            }
            return;
        }

        // Propagate lightning hop-to-hop, tracking visited slots so no enemy is struck twice
        var visitedSlots = new HashSet<int> { world.Slot(owner) };
        var prevBeamPos = new Vector(ownerOrigin.X, ownerOrigin.Y, ownerOrigin.Z + 45f);
        CCSPlayerController? currentTarget = initialTarget;
        float currentDamage = baseDamage;
        int hitCount = 0;
        int totalDamage = 0;
        string firstTargetName = world.Name(initialTarget);

        while (currentTarget != null && hitCount < maxJumps)
        {
            visitedSlots.Add(world.Slot(currentTarget));
            var targetOrigin = world.CloneOrigin(currentTarget);

            if (ctx.Services.Combat.DealDamage(
                    currentTarget,
                    owner,
                    currentDamage,
                    weaponHint: "chain_lightning",
                    ignoreArmor: ignoreArmor,
                    damageType: action.ResolveDamageType(),
                    allowFriendlyFire: ffa))
            {
                hitCount++;
                totalDamage += (int)Math.Round(currentDamage);

                if (targetOrigin != null)
                {
                    var targetChest = new Vector(targetOrigin.X, targetOrigin.Y, targetOrigin.Z + 45f);
                    ctx.Services.Effects.DrawJaggedLightning(prevBeamPos, targetChest, beamColor, width: 3.0f, duration: 0.65f, segments: 5, jitter: 22f);
                    ctx.Services.Effects.SpawnParticle(targetOrigin, "particles/ui/ui_electric_exp_glow.vpcf", 1.2f);
                    ctx.Services.Effects.PlaySkillFx(SkillFx.Strike, targetChest,
                        hitCount == 1 && !SkillHelpers.HasKey(action, "sound") ? owner : null);
                    prevBeamPos = targetChest;
                }

                if (!string.IsNullOrEmpty(sound))
                    ctx.Services.Effects.PlaySound(currentTarget, sound);
            }

            if (hitCount >= maxJumps || targetOrigin == null)
                break;

            currentDamage *= damageDecay;
            if (currentDamage < 0.5f)
                break;

            // Locate nearest unvisited valid enemy within jump_radius of the previous target
            var nearby = ctx.Services.Combat.GetPlayersInRadius(targetOrigin, jumpRadius, teamFilter: enemyTeam, exclude: owner, aliveOnly: true);
            CCSPlayerController? nextTarget = null;
            float nextDistSq = float.MaxValue;

            foreach (var cand in nearby)
            {
                if (!world.IsAlive(cand) || visitedSlots.Contains(world.Slot(cand)))
                    continue;
                if (!ffa && world.Team(cand) == world.Team(owner))
                    continue;

                if (respectImmunity && world.IsUltimateImmune(ctx.Services, cand))
                {
                    visitedSlots.Add(world.Slot(cand));
                    world.ImmunityFeedback(ctx.Services, cand, "Your Ultimate Immunity blocked Chain Lightning!");
                    continue;
                }

                var candPos = world.AnyOrigin(cand);
                if (candPos == null)
                    continue;

                float dSq = DistSq(targetOrigin, candPos);
                if (dSq < nextDistSq)
                {
                    nextDistSq = dSq;
                    nextTarget = cand;
                }
            }

            currentTarget = nextTarget;
        }

        if (hitCount == 0)
        {
            ctx.Activated = false;
            return;
        }

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(owner, sound);

        string message = action.GetString("message");
        if (!string.IsNullOrEmpty(message))
        {
            string dmgStr = totalDamage.ToString();
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(
                message,
                ctx,
                value: dmgStr,
                amount: dmgStr,
                damage: dmgStr,
                count: hitCount.ToString(),
                victimName: firstTargetName));
        }
        else if (isActiveTrigger)
        {
            ctx.Services.Effects.PrintCenter(owner, $"Chain Lightning struck {hitCount} enemy(s) for {totalDamage} damage!");
        }

        ctx.Activated = true;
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

// Siphons up to "max_stacks" nearest valid enemies within "radius", dealing optional "damage" per target
// and empowering the caster with per-stack temporary HP, timed damage multiplier, and speed boost.
public sealed class SoulHarvestPrimitive : ISkillPrimitive
{
    public string Type => "soul_harvest";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var owner = ctx.Owner;
        var origin = world.CloneOrigin(owner);
        if (!world.IsAlive(owner) || origin == null)
        {
            ctx.Activated = false;
            return;
        }

        float radius = Math.Clamp(action.GetLevelFloat("radius", ctx.SkillLevel, 400f), 100f, 1200f);
        int maxStacks = Math.Clamp(action.GetLevelInt("max_stacks", ctx.SkillLevel, 5), 1, 10);
        float damage = Math.Clamp(action.GetLevelFloat("damage", ctx.SkillLevel, 15f), 0f, 150f);
        float duration = Math.Clamp(action.GetLevelFloat("duration", ctx.SkillLevel, 6.0f), 1.0f, 20.0f);
        int hpPerStack = Math.Clamp(action.GetLevelInt("hp_per_stack", ctx.SkillLevel, 15), 0, 50);
        float dmgBonusPerStack = Math.Clamp(action.GetLevelFloat("damage_bonus_per_stack", ctx.SkillLevel, 0.06f), 0f, 0.5f);
        float spdBonusPerStack = Math.Clamp(action.GetLevelFloat("speed_bonus_per_stack", ctx.SkillLevel, 0.05f), 0f, 0.3f);
        bool ignoreArmor = action.IgnoresArmor();
        bool respectImmunity = action.GetBool("respect_immunity", true);
        Color fxColor = ChainLightningPrimitive.ParseColorParam(action, "color", Color.FromArgb(255, 140, 255, 100));
        string sound = action.GetString("sound");

        bool ffa = ctx.Services.Config.FfaEnabled || ctx.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
        if (!ffa && enemyTeam == null)
        {
            ctx.Activated = false;
            return;
        }

        var candidates = ctx.Services.Combat.GetPlayersInRadius(origin, radius, teamFilter: enemyTeam, exclude: owner, aliveOnly: true);
        var validEnemies = new List<(CCSPlayerController Enemy, float DistSq)>(candidates.Count);
        int immuneCount = 0;

        foreach (var cand in candidates)
        {
            if (!world.IsAlive(cand) || world.Slot(cand) == world.Slot(owner))
                continue;
            if (!ffa && world.Team(cand) == world.Team(owner))
                continue;
            if (ctx.Services.State.IsGodMode(cand))
                continue;

            if (respectImmunity && world.IsUltimateImmune(ctx.Services, cand))
            {
                immuneCount++;
                world.ImmunityFeedback(ctx.Services, cand, "Your Ultimate Immunity blocked Soul Harvest!");
                continue;
            }

            var candOrigin = world.Origin(world.GetAlivePawn(cand));
            if (candOrigin == null)
                continue;

            validEnemies.Add((cand, ChainLightningPrimitive.DistSq(origin, candOrigin)));
        }

        if (validEnemies.Count == 0)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, immuneCount > 0
                ? "All nearby enemies are immune to Soul Harvest!"
                : "No enemies in range for Soul Harvest!");
            return;
        }

        validEnemies.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
        int takeCount = Math.Min(maxStacks, validEnemies.Count);
        int stacks = 0;
        var casterChest = new Vector(origin.X, origin.Y, origin.Z + 40f);

        for (int i = 0; i < takeCount; i++)
        {
            var enemy = validEnemies[i].Enemy;
            var enemyOrigin = world.CloneOrigin(enemy);

            if (damage > 0f)
            {
                if (!ctx.Services.Combat.DealDamage(
                        enemy,
                        owner,
                        damage,
                        weaponHint: "soul_harvest",
                        ignoreArmor: ignoreArmor,
                        damageType: action.ResolveDamageType(),
                        allowFriendlyFire: ffa))
                    continue;
            }

            stacks++;

            if (enemyOrigin != null)
            {
                var enemyChest = new Vector(enemyOrigin.X, enemyOrigin.Y, enemyOrigin.Z + 40f);
                if (stacks <= 5)
                    ctx.Services.Effects.PlaySkillFx(SkillFx.Soul, enemyChest,
                        stacks == 1 && !SkillHelpers.HasKey(action, "sound") ? owner : null, casterChest);
                ctx.Services.Effects.DrawJaggedLightning(enemyChest, casterChest, fxColor, width: 2.8f, duration: 0.75f, segments: 5, jitter: 18f);
            }

            if (!string.IsNullOrEmpty(sound))
                ctx.Services.Effects.PlaySound(enemy, sound);
        }

        if (stacks == 0)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "No enemies in range for Soul Harvest!");
            return;
        }

        int totalBonusHp = stacks * hpPerStack;
        if (world.IsAlive(owner))
        {
            if (totalBonusHp > 0)
                ctx.Services.State.AddTemporaryHealth(owner, totalBonusHp, duration, "soul_harvest");
            if (dmgBonusPerStack > 0f)
                ctx.Services.State.SetTimedDamageMultiplier(owner, 1f + stacks * dmgBonusPerStack, duration);
            if (spdBonusPerStack > 0f)
                ctx.Services.State.SetSpeedMultiplier(owner, "soul_harvest", 1f + stacks * spdBonusPerStack, duration);

            ctx.Services.Effects.SendFade(owner, Color.FromArgb(65, fxColor.R, fxColor.G, fxColor.B), 350, 150);
            ctx.Services.Effects.DrawShockwave(origin, MathF.Min(radius, 255f), 30f, fxColor, waves: 3, waveInterval: 0.11f, ringLife: 0.35f, width: 3.0f, zOffset: 20f);
            ctx.Services.Effects.SpawnParticle(origin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", 1.5f);
        }

        if (!string.IsNullOrEmpty(sound))
            ctx.Services.Effects.PlaySound(owner, sound);

        string durStr = duration.ToString("0.#");
        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg))
        {
            ctx.Services.Effects.PrintCenter(owner, SkillHelpers.FormatMessage(
                msg,
                ctx,
                value: stacks.ToString(),
                count: stacks.ToString(),
                heal: totalBonusHp.ToString(),
                amount: totalBonusHp.ToString(),
                damage: ((int)MathF.Round(stacks * damage)).ToString(),
                duration: durStr));
        }
        else
        {
            var buffParts = new List<string>(3);
            if (totalBonusHp > 0) buffParts.Add($"+{totalBonusHp} HP");
            if (dmgBonusPerStack > 0f) buffParts.Add($"+{(int)MathF.Round(stacks * dmgBonusPerStack * 100f)}% Dmg");
            if (spdBonusPerStack > 0f) buffParts.Add($"+{(int)MathF.Round(stacks * spdBonusPerStack * 100f)}% Spd");
            string buffText = buffParts.Count > 0 ? $" ({string.Join(", ", buffParts)} for {durStr}s)" : string.Empty;
            ctx.Services.Effects.PrintCenter(owner, $"Soul Harvest: {stacks} soul(s){buffText}!");
        }

        ctx.Activated = true;
    }
}
