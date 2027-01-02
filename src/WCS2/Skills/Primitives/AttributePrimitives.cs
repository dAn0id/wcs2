using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

// --- Core Stat & Visibility Primitives ---

// Adds to or sets a target's HP ("amount", "mode": "add"|"set", "min_hp", "max_cap", "update_max_health").
public sealed class HealthPrimitive : ISkillPrimitive
{
    public string Type => "health";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        var pawn = world.GetAlivePawn(target);
        if (target == null || pawn == null) return;

        int amount = action.GetLevelInt("amount", ctx.SkillLevel, 0);
        if (amount == 0 && !SkillHelpers.HasKey(action, "amount")) return;

        string mode = action.GetString("mode", "add").ToLowerInvariant();
        int maxCap = action.GetLevelInt("max_cap", ctx.SkillLevel, 0);
        int minHp = action.GetLevelInt("min_hp", ctx.SkillLevel, 1);
        bool updateMax = action.GetBool("update_max_health", true);

        // Only shop effects use this ceiling. Do not truncate existing skill HP or max HP.
        int limit = 0;
        if (ctx.IsShopAction)
        {
            if (ReferenceEquals(target, ctx.Owner)) limit = ctx.Race.TotalMaxHealth;
            else if (ctx.Services.Sessions.GetSession(target) is { } recipient)
                limit = ctx.Services.Sessions.GetRace(recipient.CurrentRaceKey)?.TotalMaxHealth ?? 0;
        }
        if (limit > 0 && (amount > 0 || mode == "set"))
        {
            int before = world.HealthOf(pawn);
            long requested = Math.Max(minHp, mode == "set" ? (long)amount : (long)before + amount);
            if (mode == "set" && amount > 0 && requested <= before) return;
            if (requested > before)
            {
                int ceiling = maxCap > 0 ? Math.Min(maxCap, limit) : limit;
                if (before >= ceiling) return;
                int after = (int)Math.Min(requested, ceiling);
                ctx.Services.State.SetHealth(target, after, add: false, updateMaxHealth: updateMax);
                int gained = after - before;
                if (gained < requested - before || !ctx.SuppressGenericSpawnChat)
                {
                    string template = action.GetString("message");
                    string actual = gained.ToString();
                    string text = template.Contains("{amount}") || template.Contains("{value}")
                        ? SkillHelpers.FormatMessage(template, ctx, value: actual, amount: actual)
                        : $"Shop: +{actual} HP";
                    ctx.Services.Effects.PrintChat(target, text);
                }
                return;
            }
        }

        if (mode == "set")
        {
            int newHp = Math.Max(minHp, amount);
            if (maxCap > 0) newHp = Math.Min(newHp, maxCap);
            ctx.Services.State.SetHealth(target, newHp, add: false, updateMaxHealth: updateMax, allowLowerMaxHealth: true);
        }
        else
        {
            if (amount > 0 && maxCap > 0 && world.HealthOf(pawn) >= maxCap)
                return;

            int desired = world.HealthOf(pawn) + amount;
            if (maxCap > 0 && amount > 0) desired = Math.Min(desired, maxCap);
            desired = Math.Max(minHp, desired);
            int delta = desired - world.HealthOf(pawn);
            if (delta != 0)
            {
                ctx.Services.State.SetHealth(target, desired, add: false, updateMaxHealth: updateMax);
            }
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string amtStr = Math.Abs(amount).ToString();
            ctx.Services.Effects.PrintChat(target, SkillHelpers.FormatMessage(msg, ctx, value: amtStr, amount: amtStr));
        }
    }
}

// Adds to or sets a target's armor ("amount", "mode": "add"|"set", "max_cap", "helmet").
// Armor above the vanilla 100 is kept, so races and items can grant bonus armor pools;
// "max_cap" bounds the result (0 = the engine-side clamp of 250 in SetArmor).
public sealed class ArmorPrimitive : ISkillPrimitive
{
    public string Type => "armor";

    // Pure resolution so the add/set/cap rules stay unit-testable without a live pawn.
    public static int ResolveArmor(int currentArmor, int amount, string mode, int maxCap)
    {
        bool isSet = string.Equals(mode, "set", StringComparison.OrdinalIgnoreCase);
        int desired = isSet
            ? amount
            : currentArmor + amount;
        if (maxCap > 0)
        {
            desired = !isSet && amount > 0
                ? Math.Max(currentArmor, Math.Min(desired, maxCap))
                : Math.Min(desired, maxCap);
        }
        return Math.Clamp(desired, 0, 250);
    }

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        var pawn = world.GetAlivePawn(target);
        if (target == null || pawn == null) return;

        int amount = action.GetLevelInt("amount", ctx.SkillLevel, 0);
        if (amount == 0 && !SkillHelpers.HasKey(action, "amount")) return;

        string mode = action.GetString("mode", "add").ToLowerInvariant();
        int maxCap = action.GetLevelInt("max_cap", ctx.SkillLevel, 0);
        bool helmet = action.GetBool("helmet", false);

        int newArmor = ResolveArmor(world.ArmorOf(pawn), amount, mode, maxCap);
        ctx.Services.State.SetArmor(target, newArmor, add: false, giveHelmet: helmet);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string amtStr = Math.Abs(amount).ToString();
            string armorStr = newArmor.ToString();
            ctx.Services.Effects.PrintChat(target, SkillHelpers.FormatMessage(msg, ctx, value: armorStr, amount: amtStr, count: armorStr));
        }
    }
}

// Modifies movement speed permanently or for "duration" ("value", "mode": "set"|"add"|"multiply", "source"),
// with an optional non-stacking guard ("prevent_stack_key") cleared by a slot/SteamID-checked timer.
public sealed class SpeedPrimitive : ISkillPrimitive
{
    public string Type => "speed";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        string preventKey = action.GetString("prevent_stack_key");
        if (!string.IsNullOrEmpty(preventKey) && ctx.Services.State.GetCustomData<bool>(target!, preventKey))
        {
            ctx.Activated = false;
            return;
        }

        float value = action.GetLevelFloat("value", ctx.SkillLevel, 1.0f);
        string mode = action.GetString("mode", "set").ToLowerInvariant();
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 0f);
        string? source = action.GetString("source");
        if (string.IsNullOrEmpty(source))
            source = ctx.Skill?.Key;

        bool additive = mode == "add";
        bool multiply = mode == "multiply";
        if (multiply)
        {
            ctx.Services.State.SetSpeedMultiplier(target!, source ?? "speed_mult", value, duration);
        }
        else
        {
            ctx.Services.State.SetSpeed(target!, value, additive: additive, duration: duration, source: source);
        }

        if (ctx.Skill?.Key is "temporal_haste" or "frenzy" or "chilling_bullets" or "chrono_bullets")
        {
            var style = ctx.Skill.Key switch { "temporal_haste" => SkillFx.Haste, "frenzy" => SkillFx.Frenzy, _ => SkillFx.Slow };
            SkillHelpers.FollowFx(world, ctx.Services, target!, style, duration);
        }

        // Optional stack guard: prevent re-applying the same timed speed buff/debuff while active
        if (!string.IsNullOrEmpty(preventKey) && duration > 0f)
        {
            if (value < (additive ? 0 : 1)) SkillHelpers.TrackDebuff(ctx.Services.State, target!, preventKey);
            int targetSlot = world.Slot(target!);
            ulong targetSteamId = world.SteamId(target);
            bool targetIsBot = world.IsBot(target);
            var services = ctx.Services;
            string guardTag = $"guard_{preventKey}";

            services.State.CancelPlayerTimersBySlot(targetSlot, guardTag);
            services.State.SetCustomData(target, preventKey, true);
            services.State.SchedulePlayerTimer(target, duration, () =>
            {
                var liveTarget = world.Find(targetSlot);
                if (world.IsValidPlayer(liveTarget)
                    && world.IsBot(liveTarget!) == targetIsBot
                    && (targetIsBot || world.SteamId(liveTarget) == targetSteamId))
                {
                    services.State.SetCustomData(liveTarget, preventKey, false);
                }
            }, repeat: false, tag: guardTag);
        }

        string pctVal = additive
            ? ((int)Math.Round(value * 100)).ToString()
            : ((int)Math.Round((value - 1.0f) * 100)).ToString();
        string rawVal = value.ToString("0.##");
        string durStr = duration.ToString("0.#");

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && world.IsValidPlayer(ctx.Owner))
        {
            if (world.Slot(target!) == world.Slot(ctx.Owner))
            {
                if (!ctx.SuppressGenericSpawnChat)
                    ctx.Services.Effects.PrintChat(ctx.Owner, SkillHelpers.FormatMessage(msg, ctx, value: rawVal, pct: pctVal, duration: durStr));
            }
            else
            {
                ctx.Services.Effects.PrintCenter(ctx.Owner, SkillHelpers.FormatMessage(msg, ctx, value: rawVal, pct: pctVal, duration: durStr));
            }
        }

        string victimMsg = action.GetString("victim_message");
        if (!string.IsNullOrEmpty(victimMsg) && world.Slot(target!) != world.Slot(ctx.Owner))
        {
            ctx.Services.Effects.PrintCenter(target, SkillHelpers.FormatMessage(victimMsg, ctx, value: rawVal, pct: pctVal, duration: durStr));
        }
    }
}

// Sets, subtracts, or multiplies target gravity ("value", "mode", "duration", "source"), clamped to [0.1, 2.0].
public sealed class GravityPrimitive : ISkillPrimitive
{
    public string Type => "gravity";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        float raw = action.GetLevelFloat("value", ctx.SkillLevel, 1.0f);
        string mode = action.GetString("mode", "set").ToLowerInvariant();
        float scale = mode == "subtract" ? 1.0f - raw : raw;
        scale = Math.Clamp(scale, 0.1f, 2.0f);

        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 0f);
        string? source = action.GetString("source");
        if (string.IsNullOrEmpty(source))
            source = ctx.Skill?.Key;

        if (mode == "multiply")
        {
            ctx.Services.State.SetGravityMultiplier(target!, source ?? "gravity_mult", scale, duration: duration);
        }
        else
        {
            ctx.Services.State.SetGravity(target!, scale, duration: duration, source: source);
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string pctStr = ((int)Math.Round(scale * 100)).ToString();
            string valStr = scale.ToString("0.##");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: valStr, pct: pctStr));
        }
    }
}

// Grants an additive or absolute horizontal longjump boost ("multiplier", "mode").
public sealed class LongjumpPrimitive : ISkillPrimitive
{
    public string Type => "longjump";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        float mult = action.GetLevelFloat("multiplier", ctx.SkillLevel, 1.0f);
        string mode = action.GetString("mode", "add").ToLowerInvariant();

        // Clamp sensibly for CS2 physics so every configured skill level scales cleanly
        float clamped = Math.Clamp(mult, 0.1f, 3.0f);
        ctx.Services.State.SetLongjump(target!, clamped, additive: mode == "add");

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            int pct = (int)Math.Round(mult * 100);
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, pct.ToString()));
        }
    }
}

// Sets a target's render opacity and RGB tint ("alpha" or "percent", "r", "g", "b", "duration").
public sealed class InvisibilityPrimitive : ISkillPrimitive
{
    public string Type => "invisibility";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        int alpha;
        if (SkillHelpers.HasKey(action, "alpha"))
        {
            alpha = Math.Clamp(action.GetLevelInt("alpha", ctx.SkillLevel, 255), 0, 255);
        }
        else if (SkillHelpers.HasKey(action, "percent"))
        {
            float pct = Math.Clamp(action.GetLevelFloat("percent", ctx.SkillLevel, 0f), 0f, 100f);
            alpha = Math.Clamp((int)Math.Round(255.0 * (1.0 - pct / 100.0)), 0, 255);
        }
        else
        {
            alpha = 255;
        }

        int r = Math.Clamp(action.GetLevelInt("r", ctx.SkillLevel, 255), 0, 255);
        int g = Math.Clamp(action.GetLevelInt("g", ctx.SkillLevel, 255), 0, 255);
        int b = Math.Clamp(action.GetLevelInt("b", ctx.SkillLevel, 255), 0, 255);
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 0f);

        ctx.Services.State.SetInvisibility(target!, alpha, r, g, b, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            int invisPct = (int)Math.Round((255 - alpha) / 2.55);
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, invisPct.ToString()));
        }
    }
}

// --- Defensive, Evasion & Immunity Primitives ---

// Applies either passive evasion (duration <= 0, supporting additive stacking up to 85% and last-round
// dodge reporting via EvasionHistory) or timed active evasion ("chance", "duration", "warn_before_end").
public sealed class EvasionPrimitive : ISkillPrimitive
{
    private readonly EvasionHistory _evasionHistory;
    private readonly RoundTracker _roundTracker;

    internal EvasionPrimitive(EvasionHistory evasionHistory, RoundTracker roundTracker)
    {
        _evasionHistory = evasionHistory;
        _roundTracker = roundTracker;
    }

    public string Type => "evasion";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        float chance = Math.Clamp(action.GetLevelFloat("chance", ctx.SkillLevel, 0f), 0f, 100f);
        float duration = action.GetLevelFloat("duration", ctx.SkillLevel, 0f);
        float warnBeforeEnd = action.GetLevelFloat("warn_before_end", ctx.SkillLevel, 0f);

        if (duration <= 0f)
        {
            // Passive spawn evasion (e.g. Night Elves Evasion or Talisman of Evasion)
            string evasionMode = action.GetString("mode", "set").ToLowerInvariant();
            float existingBase = ctx.Services.State.GetBaseEvasionChance(world.Slot(target!));
            float newBase = evasionMode == "add"
                ? Math.Clamp(existingBase + chance, 0f, 85f)
                : chance;

            int lastCount = evasionMode == "add" ? 0 : _evasionHistory.ConsumeOrRead(target, ctx.OwnerSession);
            if (evasionMode != "add" || ctx.Skill != null)
                ctx.Services.State.SetCustomData(target, SkillStateKeys.DodgeSource, ctx.Skill?.Key ?? "");
            ctx.Services.State.SetBaseEvasionChance(target, newBase);
            float effectiveChance = ctx.Services.State.IsVoodooActive(world.Slot(target))
                ? Math.Max(newBase, ctx.Services.State.GetVictimEvasionChance(world.Slot(target)))
                : newBase;
            ctx.Services.State.SetVictimEvasionChance(target, effectiveChance);
            if (evasionMode != "add")
                ctx.Services.State.ResetVictimEvasionCount(target);

            if (lastCount > 0)
            {
                ctx.Services.Effects.PrintChat(target, $"Evasion - Last round you evaded {lastCount} attack(s).");
            }

            string msg = action.GetString("message");
            if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            {
                string chanceStr = ((int)Math.Round(newBase)).ToString();
                ctx.Services.Effects.PrintChat(target, SkillHelpers.FormatMessage(msg, ctx, value: chanceStr, chance: chanceStr, extra: lastCount.ToString(), count: lastCount.ToString()));
            }
            return;
        }

        // Timed active evasion (e.g. Shadow Hunter Big Bad Voodoo: 75% for duration)
        ctx.Services.State.CancelPlayerTimers(target!, "evasion_warn");
        ctx.Services.State.CancelPlayerTimers(target!, "evasion_end");

        float baseChance = ctx.Services.State.GetBaseEvasionChance(world.Slot(target!));
        ctx.Services.State.SetVictimEvasionChance(target, Math.Max(baseChance, chance));
        ctx.Services.State.SetCustomData(target, SkillStateKeys.TimedDodgeSource, ctx.Skill?.Key ?? "");
        ctx.Services.State.SetVoodooActive(target, true);
        if (ctx.Skill?.Key == "big_bad_voodoo") SkillHelpers.FollowFx(world, ctx.Services, target, SkillFx.Voodoo, duration);

        string durStr = duration.ToString("0.#");
        string actMsg = action.GetString("message");
        if (!string.IsNullOrEmpty(actMsg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target, SkillHelpers.FormatMessage(actMsg, ctx, value: durStr, duration: durStr));

        string centerMsg = action.GetString("center_message");
        if (!string.IsNullOrEmpty(centerMsg))
            ctx.Services.Effects.PrintCenter(target, SkillHelpers.FormatMessage(centerMsg, ctx, value: durStr, duration: durStr));

        bool hasExplicitRing = ctx.Skill?.Actions.Any(a => string.Equals(a.Type, "beam_ring", StringComparison.OrdinalIgnoreCase)) == true;
        if (!hasExplicitRing)
        {
            var origin = world.CloneOrigin(target);
            if (origin != null)
            {
                ctx.Services.Effects.DrawBeamRing(origin, 150f, Color.FromArgb(255, 255, 255, 255), 3f, 0.75f, 16, 15f);
            }
        }

        // Schedule optional fade warning and expiry restore (reverting to passive base evasion on end)
        var services = ctx.Services;
        int capturedRound = _roundTracker.CurrentRoundId;
        int targetSlot = world.Slot(target);
        ulong targetSteamId = world.SteamId(target);
        bool targetIsBot = world.IsBot(target);
        string ownerName = world.IsValidPlayer(ctx.Owner) ? world.Name(ctx.Owner) : string.Empty;

        string fadingMsg = action.GetString("fading_message");
        if (warnBeforeEnd > 0f && duration > warnBeforeEnd && !string.IsNullOrEmpty(fadingMsg))
        {
            services.State.SchedulePlayerTimer(target, duration - warnBeforeEnd, () =>
            {
                if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive) return;
                var liveTarget = world.Find(targetSlot);
                if (!world.IsAlive(liveTarget) || world.IsBot(liveTarget!) != targetIsBot || (!targetIsBot && world.SteamId(liveTarget) != targetSteamId))
                    return;
                if (services.State.IsVoodooActive(world.Slot(liveTarget)))
                    services.Effects.PrintChat(liveTarget, fadingMsg);
            }, repeat: false, tag: "evasion_warn");
        }

        string endedMsg = action.GetString("ended_message");
        services.State.SchedulePlayerTimer(target, duration, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive) return;
            var liveTarget = world.Find(targetSlot);
            if (!world.IsValidPlayer(liveTarget) || world.IsBot(liveTarget!) != targetIsBot || (!targetIsBot && world.SteamId(liveTarget) != targetSteamId))
                return;

            int evaded = services.State.GetVoodooEvadedCount(world.Slot(liveTarget));
            float restoreChance = services.State.GetBaseEvasionChance(world.Slot(liveTarget));
            services.State.SetVoodooActive(liveTarget, false);
            services.State.SetVictimEvasionChance(liveTarget, restoreChance);

            if (!string.IsNullOrEmpty(endedMsg) && world.IsAlive(liveTarget))
            {
                services.Effects.PrintChat(
                    liveTarget,
                    SkillHelpers.FormatMessageNames(endedMsg, ownerName, value: evaded.ToString(), count: evaded.ToString()));
            }
        }, repeat: false, tag: "evasion_end");
    }
}

// Only applies to WCS skill damage. Duration zero lasts until transient state resets.
public sealed class DamageResistancePrimitive : ISkillPrimitive
{
    public string Type => "damage_resistance";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;
        var state = ctx.Services.State;
        var grants = state.GetCustomData<DamageResistances>(target!, DamageResistances.StateKey);
        if (grants == null)
        {
            grants = new DamageResistances();
            state.SetCustomData(target!, DamageResistances.StateKey, grants);
        }
        grants.Add(action.ResolveDamageType(), action.GetLevelFloat("resistance", ctx.SkillLevel, 0f),
            action.GetLevelFloat("duration", ctx.SkillLevel, 0f), world.Time);
    }
}

// Grants passive incoming damage absorption ("absorb", up to 0.95) and optional damage mirror
// ("mirror_min", "mirror_max", "reflect_label"), merging by max so weaker sources never downgrade stronger ones.
public sealed class DamageAbsorbPrimitive : ISkillPrimitive
{
    public string Type => "damage_absorb";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        float absorb = Math.Clamp(action.GetLevelFloat("absorb", ctx.SkillLevel, 0f), 0f, 0.95f);
        int mirrorMin = Math.Max(0, action.GetLevelInt("mirror_min", ctx.SkillLevel, 0));
        int mirrorMax = Math.Max(0, action.GetLevelInt("mirror_max", ctx.SkillLevel, 0));
        string reflectLabel = action.GetString("reflect_label", "Spiked Carapace");

        float existingAbsorb = ctx.Services.State.GetVictimDamageAbsorb(world.Slot(target!));
        if (absorb > existingAbsorb)
        {
            ctx.Services.State.SetCustomData(target, SkillStateKeys.AbsorbSource, ctx.Skill?.Key ?? "");
            ctx.Services.State.SetVictimDamageAbsorb(target, absorb);
        }

        ctx.Services.State.GetVictimMirror(world.Slot(target), out int existingMirrorMin, out int existingMirrorMax, out string existingLabel, out bool existingBypass, out string existingType);
        int mergedMin = Math.Max(existingMirrorMin, mirrorMin);
        int mergedMax = Math.Max(existingMirrorMax, mirrorMax);
        if (mergedMax > 0)
        {
            string mergedLabel = mirrorMax >= existingMirrorMax && !string.IsNullOrWhiteSpace(reflectLabel)
                ? reflectLabel
                : existingLabel;
            ctx.Services.State.SetVictimMirror(target, mergedMin, mergedMax, mergedLabel,
                mirrorMax >= existingMirrorMax ? action.IgnoresArmor() : existingBypass,
                mirrorMax >= existingMirrorMax ? action.ResolveDamageType() : existingType);
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            int pct = (int)Math.Round(absorb * 100);
            ctx.Services.Effects.PrintChat(target, SkillHelpers.FormatMessage(msg, ctx, pct.ToString()));
        }
    }
}

// Grants immunity to enemy ultimate primitives for the current life.
public sealed class UltimateImmunityPrimitive : ISkillPrimitive
{
    public string Type => "ultimate_immunity";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        ctx.Services.State.SetUltimateImmune(target!, true);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// Grants immunity to burn damage-over-time and burn auras.
public sealed class BurnImmunityPrimitive : ISkillPrimitive
{
    public string Type => "burn_immunity";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        ctx.Services.State.SetBurnImmune(target!, true);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// Grants immunity to freeze and entangle crowd-control effects.
public sealed class FreezeImmunityPrimitive : ISkillPrimitive
{
    public string Type => "freeze_immunity";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        ctx.Services.State.SetFreezeImmune(target!, true);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// Silences the target's footstep audio.
public sealed class SilentFootstepsPrimitive : ISkillPrimitive
{
    public string Type => "silent_footsteps";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        ctx.Services.State.SetSilentFootsteps(target!, true);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// Grants immunity to fall damage.
public sealed class FallDmgImmunityPrimitive : ISkillPrimitive
{
    public string Type => "fall_dmg_immunity";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target)) return;

        ctx.Services.State.SetFallDamageImmune(target!, true);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx));
    }
}

// --- Regeneration, Cooldown, Progression & Utility Buffs ---

// Starts a round-tracked periodic heal timer ("amount" or "min_heal"/"max_heal", "interval" or
// "min_interval"/"max_interval", "max_cap", "radius"), healing self or nearby allies (self-only in FFA).
public sealed class RegenPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal RegenPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "regen";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        var pawn = world.GetAlivePawn(target);
        if (target == null || pawn == null) return;

        int fixedAmount = action.GetLevelInt("amount", ctx.SkillLevel, 0);
        int minHeal = action.GetLevelInt("min_heal", ctx.SkillLevel, fixedAmount > 0 ? fixedAmount : 2);
        int maxHeal = action.GetLevelInt("max_heal", ctx.SkillLevel, fixedAmount > 0 ? fixedAmount : minHeal);
        if (maxHeal < minHeal) maxHeal = minHeal;

        float fixedInterval = action.GetLevelFloat("interval", ctx.SkillLevel, 0f);
        float minInterval = action.GetLevelFloat("min_interval", ctx.SkillLevel, fixedInterval > 0f ? fixedInterval : 1.0f);
        float maxInterval = action.GetLevelFloat("max_interval", ctx.SkillLevel, fixedInterval > 0f ? fixedInterval : minInterval);
        float interval = maxInterval > minInterval
            ? minInterval + (float)ctx.Services.Rng.NextDouble() * (maxInterval - minInterval)
            : minInterval;
        interval = Math.Max(0.5f, interval);

        int configuredCap = action.GetLevelInt("max_cap", ctx.SkillLevel, 0);
        // If max_cap == 0, capture current HP at activation time for self (matches Belt of Vitality +1.9s spawn capture!)
        int selfMaxCap = configuredCap > 0 ? configuredCap : Math.Max(world.HealthOf(pawn), world.MaxHealthOf(pawn));
        float radius = action.GetLevelFloat("radius", ctx.SkillLevel, 0f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        float endTime = duration > 0f ? world.Time + duration + 0.05f : 0f;
        string tag = action.GetString("tag");
        if (string.IsNullOrEmpty(tag))
            tag = $"regen_{ctx.Skill?.Key ?? "item"}";

        bool healingFx = ctx.Skill?.Key is "field_dressing" or "healing_wave";
        var healStyle = ctx.Skill?.Key == "field_dressing" ? SkillFx.Dressing : SkillFx.Heal;
        int capturedRound = _roundTracker.CurrentRoundId;
        int targetSlot = world.Slot(target);
        ulong targetSteamId = world.SteamId(target);
        bool targetIsBot = world.IsBot(target);
        var services = ctx.Services;

        // Cancel any previous regen timer with the same tag on this player
        services.State.CancelPlayerTimers(target, tag);

        // Always use round-tracked timer so self-regen (including Belt of Vitality) stops cleanly on round end
        services.State.SchedulePlayerTimer(target, interval, () =>
        {
            var liveTarget = world.Find(targetSlot);
            if (capturedRound != _roundTracker.CurrentRoundId
                || !_roundTracker.IsRoundActive
                || (endTime > 0f && world.Time >= endTime)
                || !world.IsAlive(liveTarget)
                || world.IsBot(liveTarget!) != targetIsBot
                || (!targetIsBot && world.SteamId(liveTarget) != targetSteamId))
            {
                services.State.CancelPlayerTimersBySlot(targetSlot, tag);
                return;
            }

            int healAmt = SkillHelpers.RollInclusive(services.Rng, minHeal, maxHeal);
            if (radius <= 0f || services.Sessions.IsFriendlyFireAllowed())
            {
                if (healingFx && healAmt > 0 && world.GetAlivePawn(liveTarget) is { } recipient &&
                    world.HealthOf(recipient) < selfMaxCap && world.CloneOrigin(liveTarget) is { } pos)
                    services.Effects.PlaySkillFx(healStyle, pos, liveTarget);
                services.Combat.HealPlayer(liveTarget, healAmt, selfMaxCap);
                return;
            }

            var origin = world.CloneOrigin(liveTarget);
            if (origin == null) return;

            var allies = services.Combat.GetPlayersInRadius(origin, radius, teamFilter: world.Team(liveTarget), exclude: null, aliveOnly: true);
            bool healedAny = false;
            foreach (var ally in allies)
            {
                var allyPawn = world.GetAlivePawn(ally);
                if (allyPawn == null) continue;
                int allyCap = configuredCap > 0
                    ? configuredCap
                    : (world.Slot(ally) == world.Slot(liveTarget) ? selfMaxCap : WCS2.Services.CombatService.ResolveHealCap(world.MaxHealthOf(allyPawn)));
                if (world.HealthOf(allyPawn) < allyCap)
                {
                    services.Combat.HealPlayer(ally, healAmt, allyCap);
                    healedAny = true;
                }
            }

            if (healedAny)
            {
                if (healingFx) services.Effects.PlaySkillFx(healStyle, origin, liveTarget);
                float endRadius = MathF.Max(35f, MathF.Min(radius, 180f));
                services.Effects.DrawShockwave(origin, 28f, endRadius, Color.FromArgb(200, 80, 255, 140), waves: 2, waveInterval: 0.14f, ringLife: 0.35f, width: 2.0f, zOffset: 16f);
            }
        }, repeat: true, tag: tag);
        if (services.State is Core.PlayerStateManager manager && interval > 0)
            manager.DescribePeriodicEffect(targetSlot, tag, duration, -(minHeal + maxHeal) * .5f / interval, false);
    }
}

// Places an explicit cooldown ("seconds") on the owner's race ultimate (e.g., round-start lockout).
public sealed class SetUltimateCooldownPrimitive : ISkillPrimitive
{
    public string Type => "set_ultimate_cooldown";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        float seconds = action.GetLevelFloat("seconds", ctx.SkillLevel, 0f);
        if (seconds <= 0f) return;

        var ult = ctx.Race.Skills.FirstOrDefault(s => s.Trigger == SkillTrigger.PlayerUltimate);
        if (ult != null)
        {
            ctx.OwnerSession.SetCooldown(ult.Key, seconds);
        }
    }
}

// Grants race levels ("levels", with optional "bonus_chance" to award "bonus_levels" instead).
public sealed class GiveLevelsPrimitive : ISkillPrimitive
{
    public string Type => "give_levels";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsValidPlayer(target)) return;

        int levels = action.GetLevelInt("levels", ctx.SkillLevel, 1);
        float bonusChance = action.GetLevelFloat("bonus_chance", ctx.SkillLevel, 0f);
        int bonusLevels = action.GetLevelInt("bonus_levels", ctx.SkillLevel, levels);

        int granted = bonusChance > 0f && SkillHelpers.RollChance(ctx.Services.Rng, bonusChance)
            ? bonusLevels
            : levels;

        if (granted > 0)
        {
            ctx.Services.Sessions.GiveLevels(target!, granted);
            string msg = action.GetString("message");
            if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
                ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, granted.ToString()));
        }
    }
}

// Scales the target's player model ("scale" clamped to [0.4, 2.0], optional "duration").
public sealed class PlayerScalePrimitive : ISkillPrimitive
{
    public string Type => "player_scale";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float scale = Math.Clamp(action.GetLevelFloat("scale", ctx.SkillLevel, 0.8f), 0.4f, 2.0f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));

        ctx.Services.State.SetScale(target!, scale, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string valStr = scale.ToString("0.##");
            string pctStr = ((int)Math.Round(scale * 100f)).ToString();
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: valStr, pct: pctStr, duration: durStr));
        }
    }
}

// Grants a per-shot chance ("chance", optional "duration") to refund clip ammo on weapon fire.
public sealed class InfiniteAmmoPrimitive : ISkillPrimitive
{
    public string Type => "infinite_ammo";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float chance = Math.Clamp(action.GetLevelFloat("chance", ctx.SkillLevel, 50f), 0f, 100f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));

        ctx.Services.State.SetInfiniteAmmo(target!, chance, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string chanceStr = ((int)Math.Round(chance)).ToString();
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: chanceStr, chance: chanceStr, duration: durStr));
        }
    }
}

// --- Persistent Aura & Transformation Primitives ---

// Runs a round-safe pulsing aura around the caster ("effect": burn|poison|freeze|heal|slow,
// "radius", "interval", "duration", "chance", "overheal", "include_self") with an independent particle timer.
public sealed class AuraPrimitive : ISkillPrimitive
{
    public const string DefaultParticle = "particles/explosions_fx/explosion_hegrenade_water_ripple.vpcf";

    private readonly RoundTracker _roundTracker;

    internal AuraPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "aura";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var caster = ctx.Owner;
        if (!world.IsAlive(caster))
        {
            ctx.Activated = false;
            return;
        }

        string effect = action.GetString("effect", "burn").Trim().ToLowerInvariant();
        if (effect is not ("burn" or "poison" or "freeze" or "heal" or "slow"))
            effect = "burn";

        string targetMode = string.IsNullOrWhiteSpace(action.Target)
            ? "enemy"
            : action.Target.Trim().ToLowerInvariant();

        float radius = Math.Clamp(action.GetLevelFloat("radius", ctx.SkillLevel, 220f), 32f, 1500f);
        float value = ResolveEffectValue(action, ctx.SkillLevel, effect);
        float chance = Math.Clamp(action.GetLevelFloat("chance", ctx.SkillLevel, 100f), 0f, 100f);
        float interval = MathF.Max(0.25f, action.GetLevelFloat("interval", ctx.SkillLevel, 1.0f));
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));
        bool overheal = action.GetBool("overheal", false);
        bool includeSelf = action.GetBool("include_self", true);
        bool respectImmunity = SkillHelpers.ShouldRespectImmunity(ctx, action);
        string immunityLabel = action.GetString("immunity_label", ctx.Skill?.Name ?? "Aura");
        var notifiedImmuneSlots = new HashSet<int>();

        string particle = action.GetString("particle", DefaultParticle);
        float particleInterval = action.GetLevelFloat("particle_interval", ctx.SkillLevel, 3.0f);
        float particleDuration = Math.Clamp(action.GetLevelFloat("particle_duration", ctx.SkillLevel, 2.5f), 0.2f, 15f);

        var services = ctx.Services;
        int casterSlot = world.Slot(caster);
        ulong casterSteamId = world.SteamId(caster);
        bool casterIsBot = world.IsBot(caster);
        string casterRaceKey = ctx.OwnerSession.CurrentRaceKey;
        bool isRaceSkill = ctx.Skill != null;
        string skillKey = ctx.Skill?.Key ?? "item";
        string effectTag = $"aura_{skillKey}_{effect}";
        string fxTag = $"aura_fx_{skillKey}_{effect}";
        string slowSourceKey = $"aura_slow_{casterSlot}_{skillKey}";
        string slowSlotsDataKey = $"aura_slow_slots_{skillKey}";
        int capturedRound = _roundTracker.CurrentRoundId;

        services.State.CancelPlayerTimersBySlot(casterSlot, effectTag);
        services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);

        // If re-activating a slow aura before the previous instance ended, immediately restore any previously slowed players
        if (effect == "slow")
        {
            var priorSlots = services.State.GetCustomData<HashSet<int>>(caster, slowSlotsDataKey);
            if (priorSlots != null && priorSlots.Count > 0)
            {
                foreach (int oldSlot in priorSlots)
                {
                    var oldPlayer = world.Find(oldSlot);
                    if (oldPlayer != null && world.EntityValid(oldPlayer))
                        services.State.ClearSpeedMultiplier(oldPlayer, slowSourceKey);
                }
                priorSlots.Clear();
            }
        }

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string valStr = value.ToString("0.##");
            string chanceStr = ((int)Math.Round(chance)).ToString();
            string durStr = duration.ToString("0.#");
            services.Effects.PrintChat(
                caster,
                SkillHelpers.FormatMessage(msg, ctx, value: valStr, amount: valStr, damage: valStr, chance: chanceStr, duration: durStr));
        }

        // Re-validates caster life, slot identity, and active race (for race skills) on every timer tick
        CCSPlayerController? ResolveLiveCaster()
        {
            var live = world.Find(casterSlot);
            if (!world.IsAlive(live)
                || world.IsBot(live!) != casterIsBot
                || (!casterIsBot && world.SteamId(live) != casterSteamId))
                return null;

            if (isRaceSkill)
            {
                var liveSession = services.Sessions.GetSession(live);
                if (liveSession == null || !liveSession.CurrentRaceKey.Equals(casterRaceKey, StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            return live;
        }

        // Visual ground ripple timer (independent of gameplay pulse interval)
        if (!string.IsNullOrWhiteSpace(particle) && particleInterval > 0f)
        {
            var initialOrigin = world.CloneOrigin(caster);
            if (initialOrigin != null)
            {
                services.Effects.SpawnParticle(initialOrigin, particle, particleDuration);
            }

            float safeFxInterval = MathF.Max(0.25f, particleInterval);
            float fxElapsed = 0f;
            bool fxStopped = false;

            services.State.SchedulePlayerTimer(caster, safeFxInterval, () =>
            {
                if (fxStopped)
                    return;

                fxElapsed += safeFxInterval;
                var liveCaster = ResolveLiveCaster();
                if (capturedRound != _roundTracker.CurrentRoundId
                    || !_roundTracker.IsRoundActive
                    || liveCaster == null)
                {
                    fxStopped = true;
                    services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
                    return;
                }

                if (duration > 0f && fxElapsed > duration + 0.01f)
                {
                    fxStopped = true;
                    services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
                    return;
                }

                var liveOrigin = world.CloneOrigin(liveCaster);
                if (liveOrigin != null)
                {
                    services.Effects.SpawnParticle(liveOrigin, particle, particleDuration);
                }

                if (duration > 0f && fxElapsed >= duration)
                {
                    fxStopped = true;
                    services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
                }
            }, repeat: true, tag: fxTag);
        }

        // Gameplay effect pulse timer
        float elapsed = 0f;
        bool stopped = false;
        var currentlySlowedSlots = new HashSet<int>();
        if (effect == "slow")
            services.State.SetCustomData(caster, slowSlotsDataKey, currentlySlowedSlots);

        // Clears this aura's speed multiplier from every currently tracked victim when the aura stops
        void ClearAllSlowed()
        {
            if (currentlySlowedSlots.Count == 0)
                return;

            foreach (int slowedSlot in currentlySlowedSlots)
            {
                var p = world.Find(slowedSlot);
                if (p != null && world.EntityValid(p))
                    services.State.ClearSpeedMultiplier(p, slowSourceKey);
            }
            currentlySlowedSlots.Clear();
        }

        services.State.SchedulePlayerTimer(caster, interval, () =>
        {
            if (stopped)
                return;

            elapsed += interval;
            var liveCaster = ResolveLiveCaster();
            if (capturedRound != _roundTracker.CurrentRoundId
                || !_roundTracker.IsRoundActive
                || liveCaster == null)
            {
                stopped = true;
                ClearAllSlowed();
                services.State.CancelPlayerTimersBySlot(casterSlot, effectTag);
                services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
                return;
            }

            if (duration > 0f && elapsed > duration + 0.01f)
            {
                stopped = true;
                ClearAllSlowed();
                services.State.CancelPlayerTimersBySlot(casterSlot, effectTag);
                services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
                return;
            }

            var origin = world.CloneOrigin(liveCaster);
            if (origin == null)
                return;

            if (effect == "slow" && ctx.Skill?.Key == "permafrost_aura")
                services.Effects.PlaySkillFx(SkillFx.Permafrost, origin, liveCaster, timing: new(interval));
            var targets = ResolveAuraTargets(world, services, liveCaster, origin, radius, targetMode, includeSelf);

            if (effect == "slow")
            {
                float slowFactor = Math.Clamp(value, 0.2f, 0.98f);
                float slowDuration = interval + 0.35f;
                var activeThisPulse = new HashSet<int>();

                foreach (var t in targets)
                {
                    if (!world.IsAlive(t))
                        continue;
                    if (SkillHelpers.ShouldBlockByUltimateImmunity(
                            respectImmunity,
                            world.IsUltimateImmune(services, t),
                            targetIsSelf: world.Slot(t) == world.Slot(liveCaster)))
                    {
                        if (notifiedImmuneSlots.Add(world.Slot(t)))
                            services.Effects.PrintChat(t, $"Your Ultimate Immunity blocked {immunityLabel}!");
                        continue;
                    }
                    if (!SkillHelpers.RollChance(services.Rng, chance))
                        continue;

                    services.State.SetSpeedMultiplier(t, slowSourceKey, slowFactor, slowDuration);
                    services.Effects.SendFade(t, Color.FromArgb(40, 100, 170, 255), 300, 0);
                    activeThisPulse.Add(world.Slot(t));
                    currentlySlowedSlots.Add(world.Slot(t));
                }

                // Immediately restore exact personal speed for players who left the aura (or failed proc)
                if (currentlySlowedSlots.Count > 0)
                {
                    List<int>? exited = null;
                    foreach (int prevSlot in currentlySlowedSlots)
                    {
                        if (!activeThisPulse.Contains(prevSlot))
                        {
                            exited ??= new List<int>();
                            exited.Add(prevSlot);
                        }
                    }

                    if (exited != null)
                    {
                        foreach (int slot in exited)
                        {
                            var prevPlayer = world.Find(slot);
                            if (prevPlayer != null && world.EntityValid(prevPlayer))
                                services.State.ClearSpeedMultiplier(prevPlayer, slowSourceKey);
                            currentlySlowedSlots.Remove(slot);
                        }
                    }
                }
            }
            else
            {
                foreach (var t in targets)
                {
                    if (!world.IsAlive(t))
                        continue;
                    if (SkillHelpers.ShouldBlockByUltimateImmunity(
                            respectImmunity,
                            world.IsUltimateImmune(services, t),
                            targetIsSelf: world.Slot(t) == world.Slot(liveCaster),
                            isBeneficialEffect: effect == "heal"))
                    {
                        if (notifiedImmuneSlots.Add(world.Slot(t)))
                            services.Effects.PrintChat(t, $"Your Ultimate Immunity blocked {immunityLabel}!");
                        continue;
                    }
                    if (!SkillHelpers.RollChance(services.Rng, chance))
                        continue;

                    ApplyAuraEffect(world, services, liveCaster, t, effect, value, overheal, action.IgnoresArmor(), action.ResolveDamageType());
                }
            }

            if (duration > 0f && elapsed >= duration)
            {
                stopped = true;
                ClearAllSlowed();
                services.State.CancelPlayerTimersBySlot(casterSlot, effectTag);
                services.State.CancelPlayerTimersBySlot(casterSlot, fxTag);
            }
        }, repeat: true, tag: effectTag);

        ctx.Activated = true;
    }

    // Resolves the aura's magnitude from generic "value" first, then effect-specific aliases ("damage", "amount", etc.)
    private static float ResolveEffectValue(SkillActionConfig action, int skillLevel, string effect)
    {
        if (HasNumericKey(action, "value"))
            return MathF.Max(0f, action.GetLevelFloat("value", skillLevel, effect == "slow" ? 0.65f : 5f));

        if (effect is "burn" or "poison" && HasNumericKey(action, "damage"))
            return MathF.Max(0f, action.GetLevelFloat("damage", skillLevel, effect == "burn" ? 5f : 4f));

        if (effect == "heal" && HasNumericKey(action, "amount"))
            return MathF.Max(0f, action.GetLevelFloat("amount", skillLevel, 5f));

        if (effect == "freeze" && HasNumericKey(action, "freeze_duration"))
            return MathF.Max(0f, action.GetLevelFloat("freeze_duration", skillLevel, 1.0f));

        if (effect == "slow" && HasNumericKey(action, "slow_factor"))
            return MathF.Max(0f, action.GetLevelFloat("slow_factor", skillLevel, 0.65f));

        return effect switch
        {
            "burn" => 5f,
            "poison" => 4f,
            "freeze" => 1.0f,
            "heal" => 5f,
            "slow" => 0.65f,
            _ => 5f
        };
    }

    private static bool HasNumericKey(SkillActionConfig action, string key)
        => action.LevelValues.ContainsKey(key) || action.Params.ContainsKey(key);

    private static List<CCSPlayerController> ResolveAuraTargets(
        SkillWorld world,
        ISkillServices services,
        CCSPlayerController caster,
        Vector origin,
        float radius,
        string targetMode,
        bool includeSelf)
    {
        var results = new List<CCSPlayerController>();

        if (targetMode is "self" or "owner")
        {
            if (world.IsAlive(caster))
                results.Add(caster);
            return results;
        }

        if (targetMode is "team" or "nearby_teammates" or "nearby_allies")
        {
            if (!SkillHelpers.IsPlayableTeam(world.Team(caster)))
                return results;

            var allies = services.Combat.GetPlayersInRadius(origin, radius, teamFilter: world.Team(caster), exclude: caster, aliveOnly: true);
            if (includeSelf && world.IsAlive(caster))
                results.Add(caster);

            foreach (var ally in allies)
            {
                if (world.IsAlive(ally) && world.Slot(ally) != world.Slot(caster) && world.Team(ally) == world.Team(caster))
                    results.Add(ally);
            }
            return results;
        }

        // Default: "enemy" (or "nearby_enemies") — respects FFA, NEVER hits teammates otherwise
        bool ffa = services.Config.FfaEnabled || services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(caster));
        if (!ffa && enemyTeam == null)
            return results;

        var enemies = services.Combat.GetPlayersInRadius(origin, radius, teamFilter: enemyTeam, exclude: caster, aliveOnly: true);
        foreach (var enemy in enemies)
        {
            if (!world.IsAlive(enemy) || world.Slot(enemy) == world.Slot(caster))
                continue;
            if (!ffa && world.Team(enemy) == world.Team(caster))
                continue;
            results.Add(enemy);
        }
        return results;
    }

    // Dispatches non-slow aura effects (burn respects burn immunity; poison ignores armor; freeze guards IsFrozen)
    private static void ApplyAuraEffect(
        SkillWorld world,
        ISkillServices services,
        CCSPlayerController caster,
        CCSPlayerController target,
        string effect,
        float value,
        bool overheal,
        bool ignoreArmor,
        string damageType)
    {
        switch (effect)
        {
            case "burn":
                if (value > 0f && !services.State.IsBurnImmune(target))
                {
                    if (services.Combat.DealDamage(target, caster, value, "inferno", ignoreArmor: ignoreArmor, damageType: damageType))
                        services.Effects.SendFade(target, Color.FromArgb(45, 255, 90, 0), 300, 0);
                }
                break;

            case "poison":
                if (value > 0f)
                {
                    services.Combat.DealDamage(target, caster, value, "poison", ignoreArmor: ignoreArmor, damageType: damageType);
                    services.Effects.SendFade(target, Color.FromArgb(45, 40, 200, 60), 300, 0);
                }
                break;

            case "freeze":
            {
                if (!services.State.IsFreezeImmune(target)
                    && !services.State.GetCustomData<bool>(target, SkillStateKeys.IsFrozen))
                {
                    float freezeDur = Math.Clamp(value, 0.2f, 5.0f);
                    int targetSlot = world.Slot(target);
                    ulong targetSteamId = world.SteamId(target);
                    bool targetIsBot = world.IsBot(target);

                    services.State.CancelPlayerTimersBySlot(targetSlot, "guard_is_frozen");
                    services.State.SetCustomData(target, SkillStateKeys.IsFrozen, true);
                    services.State.SetFreeze(target, true, freezeDur);
                    services.State.SchedulePlayerTimer(target, freezeDur, () =>
                    {
                        var liveTarget = world.Find(targetSlot);
                        if (world.IsValidPlayer(liveTarget)
                            && world.IsBot(liveTarget!) == targetIsBot
                            && (targetIsBot || world.SteamId(liveTarget) == targetSteamId))
                        {
                            services.State.SetCustomData(liveTarget, SkillStateKeys.IsFrozen, false);
                        }
                    }, repeat: false, tag: "guard_is_frozen");
                    services.Effects.SendFade(target, Color.FromArgb(55, 120, 200, 255), 400, 0);
                }
                break;
            }

            case "heal":
            {
                var tPawn = world.GetAlivePawn(target);
                int healAmt = (int)Math.Round(value);
                if (tPawn != null && healAmt > 0)
                {
                    int curHp = world.HealthOf(tPawn);
                    int maxHp = world.MaxHealthOf(tPawn) > 0 ? world.MaxHealthOf(tPawn) : 100;
                    int newHp = overheal ? curHp + healAmt : Math.Min(curHp + healAmt, maxHp);
                    if (newHp > curHp)
                    {
                        services.State.SetHealth(target, newHp, add: false, updateMaxHealth: overheal && newHp > maxHp);
                    }
                }
                break;
            }
        }
    }
}

// Timed Archon transformation ("duration"): applies silhouette/glow/scale, combat/mobility buffs,
// optional activation AoE blast, and temporary or permanent "bonus_hp", reverting cleanly on expiry.
public sealed class ArchonPrimitive : ISkillPrimitive
{
    private readonly RoundTracker _roundTracker;

    internal ArchonPrimitive(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Type => "archon";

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

        if (ctx.Services.State.GetCustomData<bool>(owner, SkillStateKeys.ArchonActive))
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintCenter(owner, "Archon form is already active!");
            return;
        }

        float duration = Math.Clamp(action.GetLevelFloat("duration", ctx.SkillLevel, 6.0f), 1.0f, 30.0f);
        float damageMult = Math.Clamp(action.GetLevelFloat("damage_multiplier", ctx.SkillLevel, 1.35f), 0.5f, 3.0f);
        float speedMult = Math.Clamp(action.GetLevelFloat("speed_multiplier", ctx.SkillLevel, 1.25f), 0.5f, 2.5f);
        float damageAbsorb = Math.Clamp(action.GetLevelFloat("damage_absorb", ctx.SkillLevel, 0.30f), 0f, 0.85f);
        float attackSpeed = Math.Clamp(action.GetLevelFloat("attack_speed", ctx.SkillLevel, 1.20f), 1.0f, 2.5f);
        float infiniteAmmo = Math.Clamp(action.GetLevelFloat("infinite_ammo_chance", ctx.SkillLevel, 100f), 0f, 100f);
        int bonusHp = Math.Max(0, action.GetLevelInt("bonus_hp", ctx.SkillLevel, 40));
        bool temporaryBonusHp = action.GetBool("temporary_bonus_hp", true);
        float scale = Math.Clamp(action.GetLevelFloat("scale", ctx.SkillLevel, 1.12f), 0.4f, 2.0f);
        float blastDamage = MathF.Max(0f, action.GetLevelFloat("blast_damage", ctx.SkillLevel, 25f));
        float blastRadius = Math.Clamp(action.GetLevelFloat("blast_radius", ctx.SkillLevel, 220f), 50f, 800f);
        bool respectImmunity = action.GetBool("respect_immunity", true);

        Color modelColor = SkillHelpers.ReadColor(action, "model_color", Color.FromArgb(255, 15, 10, 25));
        Color glowColor = SkillHelpers.ReadColor(action, "glow_color", Color.FromArgb(255, 170, 0, 255));
        Color fadeColor = SkillHelpers.ReadColor(action, "fade_color", Color.FromArgb(70, 160, 40, 255));
        string sound = action.GetString("sound", "UIPanorama.equip_musicKit");
        string endedMsg = action.GetString("ended_message", "Archon form faded.");

        var state = ctx.Services.State;
        var effects = ctx.Services.Effects;

        state.CancelPlayerTimers(owner, "archon_fx");
        state.CancelPlayerTimers(owner, "archon_end");
        state.SetCustomData(owner, SkillStateKeys.ArchonActive, true);

        // Visual transformation: dark black/violet silhouette + glowing purple outline
        state.SetColor(owner, modelColor.R, modelColor.G, modelColor.B, modelColor.A, duration);
        state.SetGlow(owner, glowColor, duration);
        if (MathF.Abs(scale - 1.0f) > 0.01f)
            state.SetScale(owner, scale, duration);

        // Combat & mobility buffs (all auto-revert to exact prior player values on expiry)
        if (MathF.Abs(speedMult - 1.0f) > 0.01f)
            state.SetSpeedMultiplier(owner, "archon_form", speedMult, duration);
        if (MathF.Abs(damageMult - 1.0f) > 0.01f)
            state.SetTimedDamageMultiplier(owner, damageMult, duration);
        if (damageAbsorb > 0.001f)
            state.SetTimedDamageAbsorb(owner, damageAbsorb, duration);
        if (attackSpeed > 1.01f)
            state.SetAttackSpeed(owner, attackSpeed, duration);
        if (infiniteAmmo > 0f)
            state.SetInfiniteAmmo(owner, infiniteAmmo, duration);
        if (bonusHp > 0)
        {
            if (temporaryBonusHp)
                state.SetHealth(owner, world.HealthOf(pawn) + bonusHp, add: false, updateMaxHealth: false);
            else
                state.SetHealth(owner, bonusHp, add: true, updateMaxHealth: true);
        }

        bool fury = ctx.Skill?.Key == "ignore_pain";
        // Activation energy burst + optional AoE Archon blast
        var origin = world.CloneOrigin(owner);
        if (origin != null)
        {
            if (fury || ctx.Skill?.Key == "archon_form")
            {
                bool useFamily = sound == "UIPanorama.equip_musicKit";
                effects.PlaySkillFx(fury ? SkillFx.Fury : SkillFx.Archon, origin, useFamily ? owner : null, timing: new(duration));
                if (useFamily) sound = "";
                if (fury) effects.SendShake(owner, 2f, 9f, 0.3f);
            }
            effects.DrawPillar(origin, radius: 50f, height: 160f, color: glowColor, duration: 1.3f, rays: 6, width: 3.8f);
            effects.DrawShockwave(origin, 35f, MathF.Max(45f, MathF.Min(blastRadius, 240f)), glowColor, waves: 3, waveInterval: 0.11f, ringLife: 0.38f, width: 3.4f, zOffset: 24f);
            effects.DrawPlayerTrail(owner, glowColor, MathF.Min(duration, 8f), interval: 0.12f, segmentLife: 0.50f, width: 3.2f, zOffset: 38f);
            effects.SpawnParticle(origin, "particles/ui/ui_electric_exp_glow.vpcf", MathF.Min(duration, 2f));
            effects.SpawnParticle(origin, "particles/explosions_fx/explosion_smokegrenade_distort.vpcf", MathF.Min(duration, 2f));

            if (blastDamage > 0f)
            {
                bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
                CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(world.Team(owner));
                if (ffa || enemyTeam != null)
                {
                    var enemies = ctx.Services.Combat.GetPlayersInRadius(origin, blastRadius, teamFilter: enemyTeam, exclude: owner, aliveOnly: true);
                    foreach (var enemy in enemies)
                    {
                        if (!world.IsAlive(enemy)) continue;
                        if (respectImmunity && world.IsUltimateImmune(ctx.Services, enemy)) continue;
                        ctx.Services.Combat.DealDamage(enemy, owner, blastDamage, "world", ignoreArmor: action.IgnoresArmor(), damageType: action.ResolveDamageType());
                    }
                }
            }
        }

        effects.SendFade(owner, fadeColor, 350, 150);
        if (!string.IsNullOrEmpty(sound))
            effects.EmitSound(owner, sound, 0.7f);

        string durStr = duration.ToString("0.#");
        string msg = action.GetString("message");
        effects.PrintCenter(owner, !string.IsNullOrEmpty(msg)
            ? SkillHelpers.FormatMessage(msg, ctx, value: durStr, duration: durStr)
            : $"ARCHON FORM ACTIVE ({durStr}s)!");

        // Periodic purple energy rings while transformed
        int capturedRound = _roundTracker.CurrentRoundId;
        int ownerSlot = world.Slot(owner);
        ulong ownerSteamId = world.SteamId(owner);
        bool ownerIsBot = world.IsBot(owner);
        float fxElapsed = 0f;

        state.SchedulePlayerTimer(owner, 1.0f, () =>
        {
            fxElapsed += 1.0f;
            var live = world.Find(ownerSlot);
            if (capturedRound != _roundTracker.CurrentRoundId
                || !_roundTracker.IsRoundActive
                || !world.IsAlive(live)
                || world.IsBot(live!) != ownerIsBot
                || (!ownerIsBot && world.SteamId(live) != ownerSteamId)
                || fxElapsed >= duration - 0.1f)
            {
                state.CancelPlayerTimersBySlot(ownerSlot, "archon_fx");
                return;
            }

            var liveOrigin = world.CloneOrigin(live);
            if (liveOrigin != null)
            {
                var timing = new SkillFxTiming(duration, fxElapsed);
                if (fury || ctx.Skill?.Key == "archon_form") effects.PlaySkillFx(fury ? SkillFx.Fury : SkillFx.Archon, liveOrigin, timing: timing);
                effects.DrawBeamRing(liveOrigin, 65f, glowColor, 2.5f, timing.Limit(0.7f), 12, 30f);
            }
        }, repeat: true, tag: "archon_fx");

        // End of transformation cleanup & notification
        state.SchedulePlayerTimer(owner, duration, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId) return;
            var live = world.Find(ownerSlot);
            if (!world.IsValidPlayer(live) || world.IsBot(live!) != ownerIsBot || (!ownerIsBot && world.SteamId(live) != ownerSteamId))
                return;

            state.SetCustomData(live, SkillStateKeys.ArchonActive, false);
            state.CancelPlayerTimers(live, "archon_fx");
            if (world.IsAlive(live))
            {
                if (temporaryBonusHp && bonusHp > 0)
                {
                    // Subtract temporary bonus HP on expiry, clamped to >= 1 HP so fading out can never kill the caster
                    var livePawn = world.GetAlivePawn(live);
                    if (livePawn != null)
                    {
                        int reducedHp = Math.Max(1, world.HealthOf(livePawn) - bonusHp);
                        state.SetHealth(live, reducedHp, add: false, updateMaxHealth: false);
                    }
                }

                if (!string.IsNullOrEmpty(endedMsg))
                    effects.PrintCenter(live, endedMsg);
            }
        }, repeat: false, tag: "archon_end");
    }
}

// --- Weapon Mastery, XP & Headshot Defense Primitives ---

// Boosts weapon fire rate ("multiplier" clamped to [1.0, 2.5], optional timed "duration").
public sealed class AttackSpeedPrimitive : ISkillPrimitive
{
    public string Type => "attack_speed";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float multiplier = Math.Clamp(action.GetLevelFloat("multiplier", ctx.SkillLevel, 1.25f), 1.0f, 2.5f);
        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));

        ctx.Services.State.SetAttackSpeed(target!, multiplier, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string multStr = multiplier.ToString("0.##");
            string pctStr = ((int)Math.Round((multiplier - 1.0f) * 100f)).ToString();
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: multStr, pct: pctStr, duration: durStr));
        }
    }
}

// Suppresses weapon recoil/aim punch permanently until death/reset or for a timed "duration".
public sealed class NoRecoilPrimitive : ISkillPrimitive
{
    public string Type => "no_recoil";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        float duration = MathF.Max(0f, action.GetLevelFloat("duration", ctx.SkillLevel, 0f));

        ctx.Services.State.SetNoRecoil(target!, true, duration);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string durStr = duration.ToString("0.#");
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: durStr, duration: durStr));
        }
    }
}

// Awards instant race XP ("amount", optional "reason") to a valid connected player (alive or dead).
public sealed class GiveXpPrimitive : ISkillPrimitive
{
    public string Type => "give_xp";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsValidPlayer(target))
        {
            ctx.Activated = false;
            return;
        }

        int amount = action.GetLevelInt("amount", ctx.SkillLevel, 50);
        if (amount <= 0)
            return;

        string reason = action.GetString("reason");
        ctx.Services.Sessions.GiveXp(target!, amount, string.IsNullOrWhiteSpace(reason) ? null : reason, applyEventMultiplier: true, enforceMinPlayers: false);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string amtStr = amount.ToString();
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: amtStr, amount: amtStr));
        }
    }
}

// Grants consumable headshot-block charges ("charges") that negate incoming headshots one by one.
public sealed class HeadshotBlockPrimitive : ISkillPrimitive
{
    public string Type => "headshot_block";

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var target = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(target))
        {
            ctx.Activated = false;
            return;
        }

        int charges = action.GetLevelInt("charges", ctx.SkillLevel, 1);
        if (charges <= 0)
            return;

        ctx.Services.State.AddHeadshotBlockCharges(target!, charges);

        string msg = action.GetString("message");
        if (!string.IsNullOrEmpty(msg) && !ctx.SuppressGenericSpawnChat)
        {
            string countStr = charges.ToString();
            ctx.Services.Effects.PrintChat(target!, SkillHelpers.FormatMessage(msg, ctx, value: countStr, amount: countStr, count: countStr));
        }
    }
}
