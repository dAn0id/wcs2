using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;

namespace WCS2.Skills.Primitives;

internal static class ShopEconomy
{
    // Only Pickpocket follows FFA. Bounty Contract still needs a native enemy kill award.
    internal static bool ValidPair(int ownerSlot, CsTeam ownerTeam, int victimSlot, CsTeam victimTeam,
        bool allowSameTeam = false) =>
        ownerSlot != victimSlot &&
        ownerTeam is CsTeam.Terrorist or CsTeam.CounterTerrorist &&
        victimTeam is CsTeam.Terrorist or CsTeam.CounterTerrorist &&
        (ownerTeam != victimTeam || allowSameTeam);

    internal static bool Eligible(SkillContext ctx, bool allowSameTeam = false) =>
        !ctx.IsSkillDamage && ctx.Victim is { } victim && ctx.World.EntityValid(victim) &&
        ValidPair(ctx.World.Slot(ctx.Owner), ctx.World.Team(ctx.Owner),
            ctx.World.Slot(victim), ctx.World.Team(victim), allowSameTeam) && ctx.World.AwardsEnabled;

    internal static int Room(CCSPlayerController player) =>
        player.InGameMoneyServices is { } money
            ? Math.Max(0, (ConVar<int>.Find("mp_maxmoney")?.Value ?? 16000) - money.Account)
            : 0;

    internal static void Adjust(CCSPlayerController player, int delta)
    {
        player.InGameMoneyServices!.Account += delta;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }
}

internal sealed class BountyContractPrimitive : ISkillPrimitive
{
    public string Type => "bounty_contract";

    internal static int Bonus(int award, float factor, float multiplier, int room)
    {
        if (award <= 0 || !float.IsFinite(factor) || factor <= 0 ||
            !float.IsFinite(multiplier) || multiplier <= 1 || room <= 0) return 0;
        return (int)Math.Min(room, Math.Truncate(award * (double)factor) * (multiplier - 1));
    }

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        if (ctx.Trigger != SkillTrigger.PlayerKill || !ShopEconomy.Eligible(ctx)) return;
        var name = ctx.WeaponName.Replace("weapon_", "", StringComparison.OrdinalIgnoreCase);
        if (name is "" or "world" or "worldspawn" or "trigger_hurt" or "planted_c4") return;
        // A grenade may detonate while an unrelated weapon is equipped.
        bool grenade = name is "hegrenade" or "inferno" or "molotov" or "incgrenade" or "flashbang" or "smokegrenade" or "decoy";
        var world = ctx.World;
        int bonus = Bonus(world.KillAward(ctx.Owner, grenade), world.AwardFactor,
            action.GetLevelFloat("multiplier", ctx.SkillLevel, 2), world.CashRoom(ctx.Owner));
        if (bonus <= 0) return;
        world.AdjustCash(ctx.Owner, bonus);
        ctx.Services.Effects.PrintChat(ctx.Owner,
            $"Bounty Contract: {ChatColors.Green}+${bonus}{ChatColors.Default} kill bonus");
    }
}

internal sealed class PickpocketPrimitive : ISkillPrimitive
{
    public string Type => "pickpocket";
    private readonly Dictionary<ulong, float> _ready = new();
    private readonly Dictionary<ulong, int> _loss = new();

    internal void Reset()
    {
        _ready.Clear();
        _loss.Clear();
    }

    internal int Transfer(ulong buyer, ulong target, float now, int cash, int room,
        int amount = 100, float delay = 2, int limit = 300)
    {
        if (buyer == target || now < _ready.GetValueOrDefault(buyer) ||
            !float.IsFinite(delay) || delay < 0 || limit <= 0) return 0;
        int lost = _loss.GetValueOrDefault(target);
        int take = Math.Min(Math.Min(cash, room), Math.Min(amount, limit - lost));
        if (take <= 0) return 0;
        _loss[target] = lost + take;
        _ready[buyer] = now + delay;
        return take;
    }

    private static ulong Id(SkillWorld world, CCSPlayerController p) =>
        world.IsBot(p) ? (ulong)world.Slot(p) + 1 : world.SteamId(p);

    public void Execute(SkillContext ctx, SkillActionConfig action)
    {
        var world = ctx.World;
        if (ctx.Trigger != SkillTrigger.PlayerAttacker ||
            (world.HitType(ctx) & (DamageTypes_t.DMG_BULLET | DamageTypes_t.DMG_SLASH)) == 0 ||
            !ShopEconomy.Eligible(ctx, allowSameTeam: ctx.Services.Sessions.IsFriendlyFireAllowed()) ||
            world.Account(ctx.Victim!) is not { } cash) return;
        int amount = Transfer(Id(world, ctx.Owner), Id(world, ctx.Victim!), world.Time, cash,
            world.CashRoom(ctx.Owner), action.GetLevelInt("amount", ctx.SkillLevel, 100),
            action.GetLevelFloat("cooldown", ctx.SkillLevel, 2), action.GetLevelInt("victim_limit", ctx.SkillLevel, 300));
        if (amount <= 0) return;
        world.AdjustCash(ctx.Victim!, -amount);
        world.AdjustCash(ctx.Owner, amount);
        ctx.Services.Effects.PrintChat(ctx.Owner,
            $"Pickpocket: {ChatColors.Green}+${amount}{ChatColors.Default} from {world.Name(ctx.Victim!)}");
        ctx.Services.Effects.PrintChat(ctx.Victim!,
            $"Pickpocket: {ChatColors.Red}-${amount}{ChatColors.Default} stolen by {world.Name(ctx.Owner)}");
    }
}
