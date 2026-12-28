using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

// One shield per life. Compute regeneration on read, without per-player timers.
internal sealed class EnergyShield(int capacity, float delay, float rate, float duration, float now)
{
    internal const string Key = "wcs2.energy_shield";
    internal string? ItemKey { get; init; }

    internal EnergyShield? ForSameLife(IReadOnlyDictionary<string, int> items)
        => ItemKey != null && items.GetValueOrDefault(ItemKey) > 0 ? this : null;
    internal int Capacity { get; } = capacity;
    internal float Duration { get; } = duration;
    internal float Start { get; } = now;
    private readonly float _expires = duration > 0 ? now + duration : float.PositiveInfinity;
    private int _remaining = capacity;
    private float _lastHit = now;

    internal bool Active(float time) => time < _expires;

    internal int Value(float time) => !Active(time) ? 0 :
        (int)Math.Min(Capacity, _remaining + Math.Max(0, time - _lastHit - delay) * rate);

    internal int Absorb(float damage, float time)
    {
        if (!Active(time) || damage <= 0 || !float.IsFinite(damage)) return 0;
        int available = Value(time);
        int absorbed = (int)Math.Min(available, MathF.Ceiling(damage));
        _remaining = available - absorbed;
        _lastHit = time;
        return absorbed;
    }
}

public sealed class EnergyShieldPrimitive : ISkillPrimitive
{
    public string Type => "energy_shield";
    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var player = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(player)) return;
        float Read(string key, float fallback, float max)
        {
            float value = action.GetLevelFloat(key, ctx.SkillLevel, fallback);
            return float.IsFinite(value) ? Math.Clamp(value, 0, max) : fallback;
        }
        // The original item shield is restored separately, including zero/expired shields.
        // Never recreate one that an ultimate has replaced.
        if (ctx.SameLifeReapply) return;
        var shield = new EnergyShield((int)Read("capacity", 40, 10000), Read("regen_delay", 5, 600),
            Read("regen_per_second", 0, 1000), Read("duration", 0, 3600), world.Time) { ItemKey = ctx.SpawnItemKey };
        if (shield.Capacity == 0) { ctx.Activated = false; return; }
        ctx.Services.State.SetCustomData(player!, EnergyShield.Key, shield);
    }
}

public sealed class CleansePrimitive : ISkillPrimitive
{
    public string Type => "cleanse";
    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        var player = ctx.ResolveSingleTarget(action.Target);
        if (!world.IsAlive(player)) return;
        ctx.Services.State.Cleanse(player!);
        if (world.CloneOrigin(player) is { } pos)
            ctx.Services.Effects.PlaySkillFx(SkillFx.Dressing, pos, player);
    }
}

// Trigger on a real bullet hit. Never amplify grenades, knives or recursive skill damage.
public sealed class ElementalWeaponPrimitive : ISkillPrimitive
{
    public string Type => "elemental_weapon";
    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        if (ctx.IsSkillDamage || (world.HitType(ctx) & DamageTypes_t.DMG_BULLET) == 0 ||
            !world.IsAlive(ctx.Victim)) return;
        int threshold = action.GetLevelInt("below_hp", ctx.SkillLevel, 0);
        if (threshold > 0 && world.CurrentHealth(ctx.Owner) >= threshold) return;
        string type = action.ResolveDamageType();
        if (type == "fire" && ctx.Services.State.IsBurnImmune(ctx.Victim!)) return;
        float damage = action.GetLevelFloat("damage", ctx.SkillLevel, 3);
        if (!float.IsFinite(damage) || damage <= 0) return;
        if (!action.IgnoresArmor())
        {
            ctx.BonusDamage += ctx.Services.Combat.ReduceSkillDamage(ctx.Victim!, damage, type);
            return;
        }
        // The original bullet must resolve before a separate lethal skill hit can fire.
        // Match pawn handles as well as slots so a respawn cannot inherit the hit.
        var services = ctx.Services;
        int attackerSlot = world.Slot(ctx.Owner), victimSlot = world.Slot(ctx.Victim!);
        uint source = world.PawnId(ctx.Owner), target = world.PawnId(ctx.Victim);
        services.RunNextFrame(() =>
        {
            var owner = world.Find(attackerSlot);
            var victim = world.Find(victimSlot);
            if (!world.IsValidPlayer(owner) || world.PawnId(owner!) != source ||
                !world.IsAlive(victim) || world.PawnId(victim!) != target) return;
            services.Combat.DealDamage(victim, owner, damage, type, ignoreArmor: true, damageType: type);
        });
    }
}
