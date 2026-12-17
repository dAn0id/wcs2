using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Core;

// Handles WCS2 shop purchases, spawn re-application of persistent items, and death/round item expiry.
public sealed class ShopService
{
    private readonly RaceRegistry _registry;
    private readonly ProgressionService _progression;
    private readonly IEffectsService _effects;
    private ISkillExecutionEngine? _engine;

    public ShopService(RaceRegistry registry, ProgressionService progression, IEffectsService effects)
    {
        _registry = registry;
        _progression = progression;
        _effects = effects;
    }

    public void BindEngine(ISkillExecutionEngine engine) => _engine = engine;

    public bool TryBuyItem(CCSPlayerController player, string itemKey, out string feedback)
    {
        if (player == null || !player.IsValid)
        {
            feedback = "Invalid player.";
            return false;
        }

        if (player.Team is CsTeam.Spectator or CsTeam.None)
        {
            feedback = "You must join a team before buying shop items.";
            return false;
        }

        if (_engine == null)
        {
            feedback = "Shop engine is not ready.";
            return false;
        }

        var session = _progression.GetTypedSession(player);
        var item = _registry.GetItem(itemKey);
        if (session == null || item == null)
        {
            feedback = "Item not found.";
            return false;
        }

        // Validate profile hydration, level gate, alive/dead buy mode, and per-item stack cap
        if (!session.IsBot && !session.IsLoaded)
        {
            feedback = "Your profile is still loading, please try again in a moment.";
            return false;
        }

        if (session.TotalLevel < item.RequiredLevel)
        {
            feedback = $"{item.Name} requires Total Level {item.RequiredLevel}.";
            return false;
        }

        bool isAlive = player.PawnIsAlive;
        if (item.BuyMode == ItemBuyMode.AliveOnly && !isAlive)
        {
            feedback = $"You must be alive to buy {item.Name}.";
            return false;
        }
        if (item.BuyMode == ItemBuyMode.DeadOnly && isAlive)
        {
            feedback = $"You must be dead to buy {item.Name}.";
            return false;
        }

        int owned = session.GetItemCount(item.Key);
        if (item.MaxCount > 0 && owned >= item.MaxCount)
        {
            feedback = $"You already own the maximum ({item.MaxCount}) of {item.Name}.";
            return false;
        }

        if (item.MaxPerRound > 0 && session.GetRoundPurchaseCount(item.Key) >= item.MaxPerRound)
        {
            feedback = $"You can only buy {item.Name} {item.MaxPerRound}x per round.";
            return false;
        }

        // Verify funds and deduct purchase cost from CS2 economy state
        int cost = Math.Max(0, item.Cost);
        var moneyServices = player.InGameMoneyServices;
        if (moneyServices == null || moneyServices.Account < cost)
        {
            int have = moneyServices?.Account ?? 0;
            feedback = $"Not enough money for {item.Name} (need ${cost}, have ${have}).";
            return false;
        }

        moneyServices.Account -= cost;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        session.RecordRoundPurchase(item.Key);

        // Persist non-instant items in the session so spawn/passive hooks and expiry logic can track them
        bool addedToInventory = item.Duration != ItemDuration.Instant;
        if (addedToInventory)
        {
            session.AddItemCount(item.Key, 1);
        }

        // Apply item actions immediately only for instant PlayerBuy items or alive PlayerSpawn items;
        // roll back economy and inventory mutations if instant execution throws.
        if (item.Trigger == SkillTrigger.PlayerBuy || (item.Trigger == SkillTrigger.PlayerSpawn && isAlive))
        {
            try
            {
                _engine.ExecuteItemActions(player, session, item, suppressChat: item.Trigger == SkillTrigger.PlayerSpawn);
            }
            catch
            {
                moneyServices.Account += cost;
                Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
                session.RevertRoundPurchase(item.Key);
                if (addedToInventory)
                    session.AddItemCount(item.Key, -1);

                feedback = $"Failed to apply {item.Name}; your ${cost} has been refunded.";
                return false;
            }
        }

        char itemColor = SkillExecutionEngine.GetActionBuffColor(item.Actions);
        feedback = $"Purchased {itemColor}{item.Name}{ChatColors.Default} for ${cost}!";
        return true;
    }

    // Re-executes owned PlayerSpawn items once per stack when a player spawns or changes race
    public void ReapplySpawnItems(CCSPlayerController player, PlayerSession session)
    {
        if (_engine == null || session.ActiveItems.Count == 0) return;

        foreach (var (itemKey, count) in session.ActiveItems)
        {
            if (count <= 0) continue;
            var item = _registry.GetItem(itemKey);
            if (item == null || item.Trigger != SkillTrigger.PlayerSpawn) continue;

            for (int i = 0; i < count; i++)
            {
                _engine.ExecuteItemActions(player, session, item, suppressChat: true);
            }
        }
    }

    public List<string> GetActiveItemSummaries(PlayerSession session)
    {
        var list = new List<string>();
        if (session.ActiveItems.Count == 0) return list;

        foreach (var (itemKey, count) in session.ActiveItems)
        {
            if (count <= 0) continue;
            var item = _registry.GetItem(itemKey);
            if (item == null) continue;
            char color = SkillExecutionEngine.GetActionBuffColor(item.Actions);
            string label = count > 1 ? $"{item.Name} x{count}" : item.Name;
            list.Add($"{color}{label}{ChatColors.Default}");
        }
        return list;
    }

    // Evicts UntilDeath items (and any keys orphaned by a config reload) on player death
    public void OnPlayerDeath(PlayerSession session)
    {
        session.ClearItems(key =>
        {
            var item = _registry.GetItem(key);
            return item == null || item.Duration == ItemDuration.UntilDeath;
        });
    }

    // Evicts round-scoped items (and orphaned keys) and resets per-round purchase limits at round end
    public void OnRoundEnd(IEnumerable<PlayerSession> sessions)
    {
        foreach (var s in sessions)
        {
            s.ClearRoundPurchases();
            s.ClearItems(key =>
            {
                var item = _registry.GetItem(key);
                return item == null || item.Duration == ItemDuration.Round;
            });
        }
    }
}
