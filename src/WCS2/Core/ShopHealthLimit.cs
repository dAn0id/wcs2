using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Core;

// Include queued self bonuses in the purchase check, even during a single rebuy.
internal sealed class ShopHealthLimit
{
    internal sealed record Pending(SkillActionConfig Action, float Due);
    private readonly List<Pending> pending = new();

    private static bool IsBonus(SkillActionConfig a) =>
        a.Type.Equals("health", StringComparison.OrdinalIgnoreCase) &&
        (a.Target.Equals("self", StringComparison.OrdinalIgnoreCase) || a.Target.Equals("owner", StringComparison.OrdinalIgnoreCase)) &&
        a.GetLevelInt("amount", 1) > 0;

    internal static bool IsHealthPurchase(ItemDefinition item) =>
        item.Trigger is SkillTrigger.PlayerBuy or SkillTrigger.PlayerSpawn &&
        item.Actions.Any(IsBonus) && item.Actions.All(a => IsBonus(a) ||
            a.Type is "message" or "sound" or "particle");

    internal Pending? Reserve(SkillActionConfig action, float now)
    {
        if (!IsBonus(action)) return null;
        var entry = new Pending(action, now + action.Delay);
        pending.Add(entry);
        return entry;
    }

    internal void Release(Pending entry) => pending.Remove(entry);
    internal void Clear() => pending.Clear();

    internal bool Full(int hp, int cap, float now)
    {
        if (cap <= 0) return false;
        pending.RemoveAll(p => p.Due + 0.5f < now);
        foreach (var p in pending)
        {
            var a = p.Action;
            long value = a.GetLevelInt("amount", 1);
            if (!a.GetString("mode", "add").Equals("set", StringComparison.OrdinalIgnoreCase))
                value += hp;
            int local = a.GetLevelInt("max_cap", 1);
            hp = Math.Max(hp, (int)Math.Min(value, local > 0 ? Math.Min(cap, local) : cap));
        }
        return hp >= cap;
    }
}
