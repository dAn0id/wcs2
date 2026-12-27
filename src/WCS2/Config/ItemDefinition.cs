using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WCS2.Skills;

namespace WCS2.Config;

/// <summary>
/// Controls whether a shop item can be purchased while dead, alive, or in either state.
/// </summary>
public enum ItemBuyMode
{
    DeadOnly = 0,
    AliveOnly = 1,
    Both = 2
}

/// <summary>
/// Defines how long an active shop item remains in a player's inventory before expiring.
/// </summary>
public enum ItemDuration
{
    Instant = 0,
    UntilDeath = 1,
    Round = 2
}

/// <summary>
/// JSON-backed schema for a purchasable WCS shop item, sharing the declarative
/// <see cref="SkillActionConfig"/> execution pipeline used by race skills.
/// </summary>
public sealed class ItemDefinition
{
    // --- Identity & Economy ---

    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    // Optional shop artwork shared by the purchase list and equipped item bar.
    // Omit to use the item key. New artwork such as coin_purse requires UI 2.
    [JsonPropertyName("icon")]
    public string? Icon { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = "Shop";

    [JsonPropertyName("cost")]
    public int Cost { get; set; } = 0;

    [JsonPropertyName("required_level")]
    public int RequiredLevel { get; set; } = 0;

    // --- Purchase Lifecycle & Stacking ---

    [JsonPropertyName("buy_mode")]
    public ItemBuyMode BuyMode { get; set; } = ItemBuyMode.AliveOnly;

    [JsonPropertyName("duration")]
    public ItemDuration Duration { get; set; } = ItemDuration.UntilDeath;

    [JsonPropertyName("max_count")]
    public int MaxCount { get; set; } = 1;

    // Optional per-round purchase limit per player (0 = unlimited)
    [JsonPropertyName("max_per_round")]
    public int MaxPerRound { get; set; } = 0;

    // --- Trigger & Execution Pipeline ---

    [JsonPropertyName("trigger")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SkillTrigger Trigger { get; set; } = SkillTrigger.PlayerSpawn;

    [JsonPropertyName("chance")]
    public float Chance { get; set; } = 100f;

    [JsonPropertyName("actions")]
    public List<SkillActionConfig> Actions { get; set; } = new();

    // --- Precomputed Hot-Path Metadata ---

    [JsonIgnore]
    public bool HasCheatDeath { get; internal set; }

    [JsonIgnore]
    public bool HasRewind { get; internal set; }

    /// <summary>
    /// Scans configured actions once at load time so combat hooks and tick trackers can check
    /// lethal-save and rewind participation in O(1) without scanning action lists per damage event.
    /// </summary>
    internal void PrecomputeMetadata()
    {
        bool hasCheatDeath = false;
        bool hasRewind = false;
        if (Actions != null)
        {
            for (int i = 0; i < Actions.Count; i++)
            {
                var a = Actions[i];
                if (a == null) continue;
                if (string.Equals(a.Type, "cheat_death", StringComparison.OrdinalIgnoreCase))
                    hasCheatDeath = true;
                else if (string.Equals(a.Type, "rewind", StringComparison.OrdinalIgnoreCase))
                    hasRewind = true;
            }
        }
        HasCheatDeath = hasCheatDeath;
        HasRewind = hasRewind;
    }

    /// <summary>
    /// Validates and clamps numeric and enum fields to safe bounds to prevent economy exploits
    /// or undefined enum values from malformed shop item configs.
    /// </summary>
    public void ValidateAndSanitize(ILogger? logger = null, Action<string, string>? onWarning = null)
    {
        if (!string.IsNullOrWhiteSpace(Icon) && !Core.ShopIcons.ByKey.ContainsKey(Core.ShopMenuSorter.IconKey(Icon)))
        {
            const string message = "Unknown shop icon. Using shop_custom. See hud/menu-icons.html for valid shop keys.";
            logger?.LogWarning("[WCS2] Shop item '{Key}' icon: {Message}", Key, message);
            onWarning?.Invoke("icon", message);
        }

        // Existing servers retain items.json on update. Honor custom prices, but
        // migrate the previous stock rune price for all shop and rebuy paths.
        if (Cost == 9000 && string.Equals(Key, "rune_of_wisdom", StringComparison.OrdinalIgnoreCase))
            Cost = 10000;

        if (Cost < 0)
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has negative cost ({Cost}); clamping to 0.", Key, Cost);
            onWarning?.Invoke("cost", $"Negative value ({Cost}); clamping to 0.");
            Cost = 0;
        }

        if (RequiredLevel < 0)
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has negative required_level ({RequiredLevel}); clamping to 0.", Key, RequiredLevel);
            onWarning?.Invoke("required_level", $"Negative value ({RequiredLevel}); clamping to 0.");
            RequiredLevel = 0;
        }

        if (MaxCount < 0)
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has negative max_count ({MaxCount}); clamping to 0.", Key, MaxCount);
            onWarning?.Invoke("max_count", $"Negative value ({MaxCount}); clamping to 0.");
            MaxCount = 0;
        }

        if (MaxPerRound < 0)
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has negative max_per_round ({MaxPerRound}); clamping to 0.", Key, MaxPerRound);
            onWarning?.Invoke("max_per_round", $"Negative value ({MaxPerRound}); clamping to 0.");
            MaxPerRound = 0;
        }

        if (!Enum.IsDefined(BuyMode))
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has invalid buy_mode ({BuyMode}); defaulting to AliveOnly.", Key, (int)BuyMode);
            onWarning?.Invoke("buy_mode", $"Invalid value ({(int)BuyMode}); defaulting to AliveOnly.");
            BuyMode = ItemBuyMode.AliveOnly;
        }

        if (!Enum.IsDefined(Duration))
        {
            logger?.LogWarning("[WCS2] Shop item '{Key}' has invalid duration ({Duration}); defaulting to UntilDeath.", Key, (int)Duration);
            onWarning?.Invoke("duration", $"Invalid value ({(int)Duration}); defaulting to UntilDeath.");
            Duration = ItemDuration.UntilDeath;
        }

        if (!float.IsFinite(Chance) || Chance < 0f || Chance > 100f)
        {
            float clamped = float.IsFinite(Chance) ? Math.Clamp(Chance, 0f, 100f) : 100f;
            logger?.LogWarning("[WCS2] Shop item '{Key}' has out-of-range chance ({Chance}); clamping to {Clamped}.", Key, Chance, clamped);
            onWarning?.Invoke("chance", $"Value {Chance} out of [0, 100]; clamping to {clamped}.");
            Chance = clamped;
        }
    }
}
