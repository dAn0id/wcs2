using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Core;

/// <summary>
/// Immutable execution plan produced by <see cref="ShopService.PlanRebuy"/>, partitioning a player's
/// prior shop loadout into affordable, valid purchases and skipped entries with brief user-facing reasons.
/// </summary>
public sealed record RebuyPlan(
    List<ItemDefinition> ToBuy,
    List<(string Name, string Reason)> Skipped,
    int TotalCost);

// Handles WCS2 shop purchases, spawn re-application of persistent items, and death/round item expiry.
public sealed class ShopService
{
    private readonly RaceRegistry _registry;
    private readonly ProgressionService _progression;
    private readonly IEffectsService _effects;
    private readonly ShopGiftTracker _giftTracker = new();
    private ISkillExecutionEngine? _engine;
    internal int MaxItems { get; set; } = 8;

    internal bool InventoryFull(PlayerSession session, ItemDefinition item)
        => item.Duration != ItemDuration.Instant && session.EquippedCount >= MaxItems;

    public ShopService(RaceRegistry registry, ProgressionService progression, IEffectsService effects)
    {
        _registry = registry;
        _progression = progression;
        _effects = effects;
    }

    public void BindEngine(ISkillExecutionEngine engine) => _engine = engine;

    internal const string WarmupMessage = "Shop purchases are disabled during warmup.";
    internal static bool PurchasesBlocked() =>
        Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
            .FirstOrDefault()?.GameRules?.WarmupPeriod == true;

    private Skills.Primitives.SkillWorld World => _progression.World;

    public bool TryBuyItem(CCSPlayerController player, string itemKey, out string feedback, bool isRebuy = false)
    {
        if (player == null || !World.EntityValid(player))
        {
            feedback = "Invalid player.";
            return false;
        }

        if (World.Warmup) { feedback = WarmupMessage; return false; }

        if (World.Team(player) is CsTeam.Spectator or CsTeam.None)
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

        if (HealthLimitReached(player, session, item))
        {
            feedback = "Shop health limit reached. No money spent.";
            return false;
        }

        return TryPurchase(session, item, World.PawnAlive(player), isRebuy, World.Account(player),
            delta => World.AdjustCash(player, delta),
            () => _engine.ExecuteItemActions(player, session, item, suppressChat: item.Trigger == SkillTrigger.PlayerSpawn),
            out feedback);
    }

    private bool HealthLimitReached(CCSPlayerController player, PlayerSession session, ItemDefinition item)
    {
        if (!ShopHealthLimit.IsHealthPurchase(item)) return false;
        int cap = _registry.GetRace(session.CurrentRaceKey)?.TotalMaxHealth ?? 0;
        if (cap <= 0 || !World.PawnAlive(player) || World.CurrentHealth(player) is not int hp) return false;
        return session.ShopHealth.Full(hp, cap, World.Time);
    }

    internal bool TryPurchase(PlayerSession session, ItemDefinition item, bool isAlive, bool isRebuy,
        int? balance, Action<int> changeBalance, Func<ItemActionResult> applyEffects, out string feedback)
    {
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

        if (InventoryFull(session, item))
        {
            feedback = $"You can equip up to {MaxItems} shop items.";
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
        if (balance == null || balance < cost)
        {
            int have = balance ?? 0;
            feedback = $"Not enough money for {item.Name} (need ${cost}, have ${have}).";
            return false;
        }

        changeBalance(-cost);
        session.RecordRoundPurchase(item.Key);

        // Persist non-instant items in the session so spawn/passive hooks and expiry logic can track them
        bool addedToInventory = item.Duration != ItemDuration.Instant;
        if (addedToInventory)
        {
            session.AddItemCount(item.Key, 1);
        }

        // Apply item actions immediately only for instant PlayerBuy items or alive PlayerSpawn items.
        // WCS-115 semantics: a total failure (nothing applied) rolls back money, round
        // limit and inventory; a partial failure keeps the purchase (already-applied
        // effects cannot be undone) but is reported honestly instead of as a success.
        bool partiallyApplied = false;
        if (item.Trigger == SkillTrigger.PlayerBuy || (item.Trigger == SkillTrigger.PlayerSpawn && isAlive))
        {
            ItemActionResult result;
            try
            {
                result = applyEffects();
            }
            catch
            {
                result = ItemActionResult.TotalFailure;
            }

            if (result == ItemActionResult.TotalFailure)
            {
                changeBalance(cost);
                session.RevertRoundPurchase(item.Key);
                if (addedToInventory)
                    session.AddItemCount(item.Key, -1);

                feedback = $"Failed to apply {item.Name}; your ${cost} has been refunded.";
                return false;
            }

            partiallyApplied = result == ItemActionResult.PartialFailure;
        }

        if (!isRebuy && addedToInventory)
        {
            RecordManualPurchaseHistory(session, item);
        }

        char itemColor = SkillExecutionEngine.GetActionBuffColor(item.Actions);
        feedback = partiallyApplied
            ? $"Purchased {itemColor}{item.Name}{ChatColors.Default} for ${cost}, but part of its effect could not be applied."
            : $"Purchased {itemColor}{item.Name}{ChatColors.Default} for ${cost}!";
        return true;
    }

    /// <summary>
    /// Evaluates a player's saved item keys against current funds, level, alive state, stack caps, and
    /// per-round limits without mutating session or economy state.
    /// </summary>
    public static RebuyPlan PlanRebuy(
        IReadOnlyList<string> lastItemKeys,
        Func<string, ItemDefinition?> getItem,
        int availableMoney,
        int totalLevel,
        bool isAlive,
        Func<string, int> getOwnedCount,
        Func<string, int> getRoundPurchaseCount,
        int freeSlots = int.MaxValue)
    {
        var toBuy = new List<ItemDefinition>();
        var skipped = new List<(string Name, string Reason)>();
        if (lastItemKeys == null || lastItemKeys.Count == 0)
            return new RebuyPlan(toBuy, skipped, 0);

        int remainingMoney = Math.Max(0, availableMoney);
        int totalCost = 0;
        var plannedOwned = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var plannedRound = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawKey in lastItemKeys)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                skipped.Add(("unknown", "item unavailable"));
                continue;
            }

            var item = getItem(rawKey);
            if (item == null)
            {
                skipped.Add((rawKey, "item unavailable"));
                continue;
            }

            if (item.Duration == ItemDuration.Instant)
            {
                skipped.Add((item.Name, "instant item"));
                continue;
            }

            int owned = Math.Max(0, getOwnedCount(item.Key)) + plannedOwned.GetValueOrDefault(item.Key);
            if (item.MaxCount > 0 && owned >= item.MaxCount)
            {
                skipped.Add((item.Name, "already owned"));
                continue;
            }

            int roundCount = Math.Max(0, getRoundPurchaseCount(item.Key)) + plannedRound.GetValueOrDefault(item.Key);
            if (item.MaxPerRound > 0 && roundCount >= item.MaxPerRound)
            {
                skipped.Add((item.Name, "round limit reached"));
                continue;
            }

            if (totalLevel < item.RequiredLevel)
            {
                skipped.Add((item.Name, $"requires lvl {item.RequiredLevel}"));
                continue;
            }

            if (item.BuyMode == ItemBuyMode.AliveOnly && !isAlive)
            {
                skipped.Add((item.Name, "must be alive"));
                continue;
            }

            if (item.BuyMode == ItemBuyMode.DeadOnly && isAlive)
            {
                skipped.Add((item.Name, "must be dead"));
                continue;
            }

            if (toBuy.Count >= freeSlots)
            {
                skipped.Add((item.Name, "inventory full"));
                continue;
            }

            int cost = Math.Max(0, item.Cost);
            if (remainingMoney < cost)
            {
                skipped.Add((item.Name, "not enough money"));
                continue;
            }

            remainingMoney -= cost;
            totalCost += cost;
            plannedOwned[item.Key] = plannedOwned.GetValueOrDefault(item.Key) + 1;
            plannedRound[item.Key] = plannedRound.GetValueOrDefault(item.Key) + 1;
            toBuy.Add(item);
        }

        return new RebuyPlan(toBuy, skipped, totalCost);
    }

    /// <summary>
    /// Re-purchases the player's last non-instant shop loadout via <see cref="PlanRebuy"/> and
    /// <see cref="TryBuyItem"/>. When <paramref name="isAutoBuy"/> is <c>true</c> and nothing could
    /// be purchased, stays silent to avoid chat spam on pistol rounds or respawns.
    /// </summary>
    public bool TryRebuy(CCSPlayerController player, bool isAutoBuy = false)
    {
        if (player == null || !World.EntityValid(player))
            return false;

        if (World.Warmup)
        {
            if (!isAutoBuy) _effects.PrintChat(player, WarmupMessage);
            return false;
        }

        if (World.Team(player) is CsTeam.Spectator or CsTeam.None)
        {
            if (!isAutoBuy)
                _effects.PrintChat(player, "You must join a team before buying shop items.");
            return false;
        }

        if (_engine == null)
        {
            if (!isAutoBuy)
                _effects.PrintChat(player, "Shop engine is not ready.");
            return false;
        }

        var session = _progression.GetTypedSession(player);
        if (session == null)
            return false;

        if (!session.IsBot && !session.IsLoaded)
        {
            if (!isAutoBuy)
                _effects.PrintChat(player, "Your profile is still loading, please try again in a moment.");
            return false;
        }

        if (session.LastPurchasedItems.Count == 0)
        {
            if (!isAutoBuy)
                _effects.PrintChat(player, "No previous non-instant shop items to rebuy.");
            return false;
        }

        int availableMoney = World.Account(player) ?? 0;
        var plan = PlanRebuy(
            session.LastPurchasedItems,
            _registry.GetItem,
            availableMoney,
            session.TotalLevel,
            World.PawnAlive(player),
            session.GetItemCount,
            session.GetRoundPurchaseCount,
            MaxItems - session.EquippedCount);

        bool bought = ExecuteRebuy(plan, isAutoBuy, key => TryBuyItem(player, key, out _, isRebuy: true), out var message);
        if (message != null) _effects.PrintChat(player, message);
        return bought;
    }

    internal static bool ExecuteRebuy(RebuyPlan plan, bool isAutoBuy, Func<string, bool> purchase, out string? message)
    {
        message = null;
        var boughtItems = new List<ItemDefinition>(plan.ToBuy.Count);
        var skipped = new List<(string Name, string Reason)>(plan.Skipped);
        int actualCost = 0;

        foreach (var item in plan.ToBuy)
        {
            if (purchase(item.Key))
            {
                boughtItems.Add(item);
                actualCost += Math.Max(0, item.Cost);
            }
            else
            {
                skipped.Add((item.Name, "purchase failed"));
            }
        }

        if (boughtItems.Count == 0)
        {
            if (isAutoBuy)
                return false;

            if (skipped.Count > 0 && skipped.All(s => string.Equals(s.Reason, "already owned", StringComparison.Ordinal)))
            {
                message = "All previous shop items are already owned.";
                return false;
            }

            string skipSuffix = skipped.Count > 0 ? $"; skipped {FormatSkippedEntries(skipped)}." : ".";
            message = $"Rebuy: Nothing bought{skipSuffix}";
            return false;
        }

        string boughtSummary = FormatBoughtItems(boughtItems);
        message = skipped.Count > 0
            ? $"{ChatColors.Green}Rebuy:{ChatColors.Default} Bought {boughtSummary} (${actualCost}); skipped {FormatSkippedEntries(skipped)}."
            : $"{ChatColors.Green}Rebuy:{ChatColors.Default} Bought {boughtSummary} (${actualCost}).";
        return true;
    }

    private static string FormatBoughtItems(List<ItemDefinition> items)
    {
        var counts = new List<(ItemDefinition Item, int Count)>();
        var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            if (indexByKey.TryGetValue(item.Key, out int idx))
            {
                var cur = counts[idx];
                counts[idx] = (cur.Item, cur.Count + 1);
            }
            else
            {
                indexByKey[item.Key] = counts.Count;
                counts.Add((item, 1));
            }
        }

        var parts = new List<string>(counts.Count);
        foreach (var (item, count) in counts)
        {
            char color = SkillExecutionEngine.GetActionBuffColor(item.Actions);
            string label = count > 1 ? $"{item.Name} x{count}" : item.Name;
            parts.Add($"{color}{label}{ChatColors.Default}");
        }
        return string.Join(", ", parts);
    }

    private static string FormatSkippedEntries(List<(string Name, string Reason)> skipped)
    {
        var counts = new List<(string Name, string Reason, int Count)>();
        var indexByPair = new Dictionary<(string, string), int>();

        foreach (var entry in skipped)
        {
            var key = (entry.Name.ToLowerInvariant(), entry.Reason.ToLowerInvariant());
            if (indexByPair.TryGetValue(key, out int idx))
            {
                var cur = counts[idx];
                counts[idx] = (cur.Name, cur.Reason, cur.Count + 1);
            }
            else
            {
                indexByPair[key] = counts.Count;
                counts.Add((entry.Name, entry.Reason, 1));
            }
        }

        var parts = new List<string>(counts.Count);
        foreach (var (name, reason, count) in counts)
        {
            string label = count > 1 ? $"{name} x{count}" : name;
            parts.Add($"{label} ({reason})");
        }
        return string.Join(", ", parts);
    }

    // Records a manual non-instant purchase into history up to MaxCount without erasing prior items before death
    private static void RecordManualPurchaseHistory(PlayerSession session, ItemDefinition item)
    {
        int existing = 0;
        foreach (var key in session.LastPurchasedItems)
        {
            if (string.Equals(key, item.Key, StringComparison.OrdinalIgnoreCase))
                existing++;
        }
        if (item.MaxCount > 0 && existing >= item.MaxCount)
            return;

        session.LastPurchasedItems.Add(item.Key);
    }

    // Snapshots active non-instant items (preserving multiplicity) into LastPurchasedItems when non-empty
    private void SnapshotActiveLoadoutForRebuy(PlayerSession session)
    {
        if (session.ActiveItems.Count == 0) return;

        var snapshot = new List<string>();
        // Snapshot: executing item actions runs config-driven primitives, which can
        // synchronously mutate ActiveItems (death/round-end clearing) during enumeration.
        foreach (var (itemKey, count) in session.ActiveItems.ToArray())
        {
            if (count <= 0) continue;
            // Removed mid-pass (e.g. owner died from an earlier item): do not re-apply.
            if (session.GetItemCount(itemKey) <= 0) continue;
            var item = _registry.GetItem(itemKey);
            if (item == null || item.Duration == ItemDuration.Instant) continue;

            int clamped = item.MaxCount > 0 ? Math.Min(count, item.MaxCount) : count;
            for (int i = 0; i < clamped; i++)
                snapshot.Add(item.Key);
        }

        if (snapshot.Count > 0)
        {
            session.LastPurchasedItems.Clear();
            session.LastPurchasedItems.AddRange(snapshot);
        }
    }

    // Re-executes owned PlayerSpawn items once per stack when a player spawns or changes race
    public void ReapplySpawnItems(CCSPlayerController player, PlayerSession session, bool sameLife = false)
    {
        session.ShopHealth.Clear();
        if (_engine == null || session.ActiveItems.Count == 0) return;

        foreach (var (itemKey, count) in session.ActiveItems)
        {
            if (count <= 0) continue;
            var item = _registry.GetItem(itemKey);
            if (item == null || item.Trigger != SkillTrigger.PlayerSpawn) continue;

            for (int i = 0; i < count; i++)
            {
                _engine.ExecuteItemActions(player, session, item, suppressChat: true, sameLife: sameLife);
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

    // Snapshots non-instant loadout for !rebuy and evicts UntilDeath items (plus orphaned keys) on player death
    public void OnPlayerDeath(PlayerSession session)
    {
        SnapshotActiveLoadoutForRebuy(session);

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
            // Preserve round-scoped items in rebuy history if the player survived the round without triggering death snapshot
            foreach (var (itemKey, count) in s.ActiveItems)
            {
                if (count <= 0) continue;
                var item = _registry.GetItem(itemKey);
                if (item == null || item.Duration != ItemDuration.Round) continue;

                int existing = s.LastPurchasedItems.Count(k => string.Equals(k, item.Key, StringComparison.OrdinalIgnoreCase));
                int target = item.MaxCount > 0 ? Math.Min(count, item.MaxCount) : count;
                for (int i = existing; i < target; i++)
                    s.LastPurchasedItems.Add(item.Key);
            }

            s.ClearRoundPurchases();
            s.ClearItems(key =>
            {
                var item = _registry.GetItem(key);
                return item == null || item.Duration == ItemDuration.Round;
            });
        }
        _giftTracker.Clear();
    }

    public void OnMapChange() => _giftTracker.Clear();

    public void OnPlayerDisconnect(ulong steamId) => _giftTracker.RemovePlayer(steamId);

    public bool HasGiftedThisRound(ulong steamId) => _giftTracker.HasGiftedThisRound(steamId);

    public bool CanGiftItemTo(
        CCSPlayerController payer,
        CCSPlayerController recipient,
        ItemDefinition item,
        bool featureEnabled,
        out string error)
    {
        if (payer == null || !World.EntityValid(payer) || recipient == null || !World.EntityValid(recipient))
        {
            error = "Player is no longer available.";
            return false;
        }

        if (World.Warmup) { error = WarmupMessage; return false; }

        var recSession = _progression.GetTypedSession(recipient);
        int payerCash = World.Account(payer) ?? 0;
        if (item == null)
        {
            error = "Item not found.";
            return false;
        }
        if (recSession != null && InventoryFull(recSession, item))
        {
            error = $"Recipient already has the maximum of {MaxItems} shop items.";
            return false;
        }
        if (recSession != null && HealthLimitReached(recipient, recSession, item))
        {
            error = "Recipient has reached the shop health limit.";
            return false;
        }
        return ShopGiftHelper.Validate(
            featureEnabled: featureEnabled,
            payerIsBot: World.IsBot(payer),
            payerAlreadyGiftedThisRound: _giftTracker.HasGiftedThisRound(World.SteamId(payer)),
            payerSteamId: World.SteamId(payer),
            payerTeam: (int)World.Team(payer),
            payerCash: payerCash,
            recipientSteamId: World.SteamId(recipient),
            recipientIsBot: World.IsBot(recipient),
            recipientIsAlive: World.PawnAlive(recipient),
            recipientProfileLoaded: recSession != null && (recSession.IsBot || recSession.IsLoaded),
            recipientTeam: (int)World.Team(recipient),
            recipientTotalLevel: recSession?.TotalLevel ?? 0,
            recipientOwnedCount: recSession?.GetItemCount(item.Key) ?? 0,
            recipientRoundBoughtCount: recSession?.GetRoundPurchaseCount(item.Key) ?? 0,
            item: item,
            out error);
    }

    /// <summary>
    /// Purchases <paramref name="itemKey"/> with <paramref name="payer"/>'s cash and grants it
    /// to <paramref name="recipient"/>. Re-validates all eligibility, team, alive, level, and
    /// stack constraints immediately before deducting cash, rolling back on execution failure.
    /// </summary>
    public bool TryGiftItem(
        CCSPlayerController payer,
        CCSPlayerController recipient,
        string itemKey,
        bool featureEnabled,
        out string payerMessage,
        out string? recipientMessage)
    {
        recipientMessage = null;
        if (_engine == null)
        {
            payerMessage = "Shop engine is not ready.";
            return false;
        }

        var item = _registry.GetItem(itemKey);
        if (!CanGiftItemTo(payer, recipient, item!, featureEnabled, out payerMessage))
            return false;

        var recSession = _progression.GetTypedSession(recipient);
        int? payerCash = World.Account(payer);
        if (recSession == null || payerCash == null)
        {
            payerMessage = "Unable to complete gift right now.";
            return false;
        }

        return CompleteGift(recSession, item!, World.SteamId(payer), World.Name(payer), World.Name(recipient),
            World.PawnAlive(recipient), payerCash.Value, delta => World.AdjustCash(payer, delta),
            () => _engine.ExecuteItemActions(recipient, recSession, item!,
                suppressChat: item!.Trigger == SkillTrigger.PlayerSpawn), out payerMessage, out recipientMessage);
    }

    internal bool CompleteGift(PlayerSession recSession, ItemDefinition item, ulong payerId,
        string payerName, string recipientName, bool alive, int cash, Action<int> changeCash,
        Func<ItemActionResult> apply, out string payerMessage, out string? recipientMessage)
    {
        recipientMessage = null;
        int cost = Math.Max(0, item.Cost);
        if (cash < cost)
        {
            payerMessage = $"Not enough money to gift {item.Name} (need ${cost}, have ${cash}).";
            return false;
        }

        changeCash(-cost);
        recSession.RecordRoundPurchase(item.Key);

        bool addedToInventory = item.Duration != ItemDuration.Instant;
        if (addedToInventory)
            recSession.AddItemCount(item.Key, 1);

        // Same WCS-115 semantics as TryBuyItem: total failure refunds the payer
        // and reverts the recipient's round limit/inventory; partial failure
        // keeps the gift and is reported to the payer.
        bool partiallyApplied = false;
        if (item.Trigger == SkillTrigger.PlayerBuy || (item.Trigger == SkillTrigger.PlayerSpawn && alive))
        {
            ItemActionResult result;
            try
            {
                result = apply();
            }
            catch
            {
                result = ItemActionResult.TotalFailure;
            }

            if (result == ItemActionResult.TotalFailure)
            {
                changeCash(cost);
                recSession.RevertRoundPurchase(item.Key);
                if (addedToInventory)
                    recSession.AddItemCount(item.Key, -1);
                payerMessage = $"Failed to apply {item.Name}; your ${cost} was refunded.";
                return false;
            }

            partiallyApplied = result == ItemActionResult.PartialFailure;
        }

        _giftTracker.MarkGifted(payerId);
        payerMessage = partiallyApplied
            ? $"Gifted {ChatColors.Gold}{item.Name}{ChatColors.Default} to {ChatColors.LightBlue}{recipientName}{ChatColors.Default} (${cost}), but part of its effect could not be applied."
            : $"Gifted {ChatColors.Gold}{item.Name}{ChatColors.Default} to {ChatColors.LightBlue}{recipientName}{ChatColors.Default} (${cost}).";
        recipientMessage = $"{ChatColors.LightBlue}{payerName}{ChatColors.Default} gifted you {ChatColors.Gold}{item.Name}{ChatColors.Default}!";
        return true;
    }
}
