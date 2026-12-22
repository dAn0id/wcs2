using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WCS2.Core;

namespace WCS2.Config;

/// <summary>
/// Root plugin configuration schema deserialized from `configs/wcs.json`, covering XP rates,
/// rested XP, gameplay/UI preferences, bot behavior, admin access, auto-updater, telemetry, and stock asset paths.
/// </summary>
public sealed class WcsConfig
{
    // --- Core & Server Identity ---

    [JsonPropertyName("default_race")]
    public string DefaultRace { get; set; } = "undead_scourge";

    [JsonPropertyName("database_file")]
    public string DatabaseFile { get; set; } = "wcs2.sqlite";

    // Number of wcs_db_backup snapshots kept next to the database (oldest pruned first)
    [JsonPropertyName("database_backup_keep")]
    public int DatabaseBackupKeep { get; set; } = 5;

    [JsonPropertyName("chat_prefix")]
    public string ChatPrefix { get; set; } = "[WCS]";

    // Minimum log verbosity for internal WCS2 services: "debug" | "info" | "warn" | "error".
    // Default "info" preserves standard startup/diagnostic messages; admins can switch live via wcs_reload.
    [JsonPropertyName("log_level")]
    public string LogLevel { get; set; } = FilteringLogger.DefaultLevelName;

    // Server browser tag appended to sv_tags for external server indexers (leave empty to disable)
    [JsonPropertyName("server_tag")]
    public string ServerTag { get; set; } = "wcs2";

    // --- XP & Leveling (matches legacy cfg/source-python/wcs/config.cfg) ---

    [JsonPropertyName("xp_interval")]
    public int XpInterval { get; set; } = 80;

    // Minimum number of connected human players required before match XP is awarded
    // (0 = disabled, exact pre-WCS-61 behavior). Admin XP grants and skill/item give_xp
    // bypass this gate.
    [JsonPropertyName("min_players_for_xp")]
    public int MinPlayersForXp { get; set; } = 0;

    [JsonPropertyName("kill_xp")]
    public int KillXp { get; set; } = 20;

    [JsonPropertyName("kill_bot_xp")]
    public int KillBotXp { get; set; } = 20;

    [JsonPropertyName("knife_xp")]
    public int KnifeXp { get; set; } = 40;

    [JsonPropertyName("headshot_xp")]
    public int HeadshotXp { get; set; } = 15;

    [JsonPropertyName("assist_xp")]
    public int AssistXp { get; set; } = 15;

    [JsonPropertyName("bonus_xp_per_level_diff")]
    public int BonusXpPerLevelDiff { get; set; } = 4;

    [JsonPropertyName("bonus_xp_level_cap")]
    public int BonusXpLevelCap { get; set; } = 40;

    // Nemesis bounty (WCS-53): consecutive kills of the same human victim (without
    // dying to them in between) that mark the attacker as the victim's nemesis.
    // Values <= 0 disable the feature entirely (exactly the pre-WCS-53 behavior).
    [JsonPropertyName("nemesis_kills")]
    public int NemesisKills { get; set; } = 3;

    // Flat bonus XP for killing your nemesis, added to the normal kill XP before the
    // XP-event multiplier applies. This value is the hard cap of the bonus; sanitizing
    // clamps it to [0, 1000] so a config typo cannot create an XP fountain.
    [JsonPropertyName("nemesis_bonus_xp")]
    public int NemesisBonusXp { get; set; } = 25;

    // Opt-in Most-Wanted bounty (WCS-81): consecutive human kills without dying required
    // to place a map-wide bounty on a player. Values <= 0 disable the feature completely.
    [JsonPropertyName("bounty_streak_threshold")]
    public int BountyStreakThreshold { get; set; } = 0;

    // Flat bonus XP awarded once to the human player who eliminates a Most-Wanted player
    // (does not stack with XP event multipliers; clamped to [0, 1000] during sanitize).
    [JsonPropertyName("bounty_xp")]
    public int BountyXp { get; set; } = 50;

    // Weekly Featured Race XP rotation (WCS-54): opt-in deterministic ISO-week bonus.
    // featured_race_max_required_level = 60 keeps the weekly pool accessible to new/mid-level players (0 = uncapped).
    [JsonPropertyName("featured_race_enabled")]
    public bool FeaturedRaceEnabled { get; set; } = false;

    [JsonPropertyName("featured_race_xp_factor")]
    public float FeaturedRaceXpFactor { get; set; } = FeaturedRaceHelper.DefaultXpFactor;

    [JsonPropertyName("featured_race_max_required_level")]
    public int FeaturedRaceMaxRequiredLevel { get; set; } = FeaturedRaceHelper.DefaultMaxRequiredLevel;

    [JsonPropertyName("round_survival_xp")]
    public int RoundSurvivalXp { get; set; } = 10;

    [JsonPropertyName("round_win_xp")]
    public int RoundWinXp { get; set; } = 20;

    // Opt-in comeback XP bonus for the losing team after consecutive round losses (WCS-65).
    // Default 0 = disabled (exact previous behavior); clamped to [0, 200] on sanitize.
    [JsonPropertyName("comeback_xp")]
    public int ComebackXp { get; set; } = 0;

    // Consecutive round losses required before comeback_xp is awarded (clamped >= 2).
    [JsonPropertyName("comeback_after_losses")]
    public int ComebackAfterLosses { get; set; } = 4;

    [JsonPropertyName("bomb_plant_xp")]
    public int BombPlantXp { get; set; } = 10;

    [JsonPropertyName("bomb_explode_xp")]
    public int BombExplodeXp { get; set; } = 10;

    [JsonPropertyName("bomb_defuse_xp")]
    public int BombDefuseXp { get; set; } = 20;

    [JsonPropertyName("hostage_rescue_xp")]
    public int HostageRescueXp { get; set; } = 10;

    // Opt-in round MVP XP (WCS-86): awarded once per round to the player CS2 picks
    // as round MVP. Default 0 = disabled (exact previous behavior); clamped [0, 200].
    [JsonPropertyName("mvp_xp")]
    public int MvpXp { get; set; } = 0;

    // Opt-in teammate revive support contract (WCS-88): capped bonus XP paid once per
    // reviver per round if a revived human teammate survives to round end (0 = disabled).
    [JsonPropertyName("revive_contract_xp")]
    public int ReviveContractXp { get; set; } = 0;

    // Opt-in dead/spectator round-winner prediction XP (WCS-94, !predict / !twin / !ctwin).
    // Default 0 disables predictions and hides death hints; clamped to [0, 200] during sanitize.
    [JsonPropertyName("prediction_xp")]
    public int PredictionXp { get; set; } = 0;

    // Opt-in team race-diversity bonus (WCS-96): at round end, human players on a
    // team that fielded at least team_diversity_min_races distinct spawn races earn
    // team_diversity_bonus_xp. Default false = disabled (exact previous behavior).
    [JsonPropertyName("team_diversity_bonus")]
    public bool TeamDiversityBonus { get; set; } = false;

    // Bonus XP per qualifying player; clamped to [0, 200] on sanitize.
    [JsonPropertyName("team_diversity_bonus_xp")]
    public int TeamDiversityBonusXp { get; set; } = 10;

    // Distinct spawn races a team needs for the bonus; clamped to [2, 10] on sanitize.
    [JsonPropertyName("team_diversity_min_races")]
    public int TeamDiversityMinRaces { get; set; } = 4;

    // Opt-in daily multi-objective quest XP (WCS-95, !quest): 5 headshot kills,
    // 1 bomb plant/defuse, 5 assists, 1 knife kill. Default 0 disables tracking and toast.
    [JsonPropertyName("daily_quest_xp")]
    public int DailyQuestXp { get; set; } = 0;

    // --- Rested XP & Level Bank ---

    [JsonPropertyName("rested_xp_enabled")]
    public bool RestedXpEnabled { get; set; } = true;

    [JsonPropertyName("rested_xp_gained_base")]
    public int RestedXpGainedBase { get; set; } = 10;

    [JsonPropertyName("rested_xp_gained_percent")]
    public float RestedXpGainedPercent { get; set; } = 0.01f;

    [JsonPropertyName("rested_xp_online_interval_seconds")]
    public int RestedXpOnlineIntervalSeconds { get; set; } = 60;

    [JsonPropertyName("rested_xp_offline_interval_seconds")]
    public int RestedXpOfflineIntervalSeconds { get; set; } = 120;

    [JsonPropertyName("rested_xp_offline_max_seconds")]
    public int RestedXpOfflineMaxSeconds { get; set; } = 604800;

    // Maximum rested-XP pool a player can accumulate (0 = unlimited). Accrual stops at the cap
    // instead of growing without bound; existing pools above the cap are never reduced.
    [JsonPropertyName("rested_xp_pool_cap")]
    public int RestedXpPoolCap { get; set; } = 5000;

    [JsonPropertyName("new_player_bank_bonus")]
    public int NewPlayerBankBonus { get; set; } = 15;

    // --- Prestige ---

    [JsonPropertyName("prestige_bank_bonus")]
    public int PrestigeBankBonus { get; set; } = 10;

    // Maximum prestige tier per race (0 = unlimited)
    [JsonPropertyName("prestige_max")]
    public int PrestigeMax { get; set; } = 0;

    // --- Race Mastery (WCS-57) ---

    // Human-vs-human kills with a race required for each mastery tier
    // (Bronze/Silver/Gold by default). Empty list disables mastery tracking.
    [JsonPropertyName("mastery_kill_thresholds")]
    public List<int> MasteryKillThresholds { get; set; } = new() { 100, 500, 2000 };

    // One-time Level Bank reward per mastery tier, index-aligned with
    // mastery_kill_thresholds. Missing entries pay 0, extra entries are ignored.
    [JsonPropertyName("mastery_bank_rewards")]
    public List<int> MasteryBankRewards { get; set; } = new() { 1, 3, 5 };

    // --- Gameplay, UI & Physics ---

    [JsonPropertyName("ffa_enabled")]
    public bool FfaEnabled { get; set; } = false;

    [JsonPropertyName("changerace_next_round")]
    public bool ChangeraceNextRound { get; set; } = false;

    // Opt-in shop gifting (WCS-100, !gift): false = disabled (exact previous behavior).
    [JsonPropertyName("shop_gift_enabled")]
    public bool ShopGiftEnabled { get; set; } = false;

    [JsonPropertyName("resetskills_next_round")]
    public bool ResetskillsNextRound { get; set; } = false;

    [JsonPropertyName("race_clan_tag")]
    public bool RaceClanTag { get; set; } = true;

    [JsonPropertyName("spawn_text")]
    public bool SpawnText { get; set; } = true;

    [JsonPropertyName("spawn_text_disable_level")]
    public int SpawnTextDisableLevel { get; set; } = 20;

    [JsonPropertyName("level_up_effect")]
    public bool LevelUpEffect { get; set; } = true;

    [JsonPropertyName("top_announcement_enable")]
    public bool TopAnnouncementEnable { get; set; } = true;

    [JsonPropertyName("top_announcement_limit")]
    public int TopAnnouncementLimit { get; set; } = 10;

    [JsonPropertyName("unlock_race_notification")]
    public bool UnlockRaceNotification { get; set; } = true;

    [JsonPropertyName("default_menu_type")]
    public string DefaultMenuType { get; set; } = "wasd";

    [JsonPropertyName("allow_inspect_ultimate_bind")]
    public bool AllowInspectUltimateBind { get; set; } = true;

    // Ultimate & Ability cooldown/ready text: "infobox", "chat" or "off"
    [JsonPropertyName("ultimate_notifications")]
    public string UltimateNotifications { get; set; } = "infobox";

    [JsonPropertyName("ultimate_ready_sound")]
    public bool UltimateReadySound { get; set; } = true;

    [JsonPropertyName("skill_sounds")]
    public bool SkillSounds { get; set; } = true;

    [JsonPropertyName("skill_sound_volume")]
    public int SkillSoundVolume { get; set; } = 100;

    [JsonPropertyName("damage_numbers_enabled")]
    public bool DamageNumbersEnabled { get; set; } = true;

    public const float DefaultDamageNumbersSize = 100f;

    [JsonPropertyName("damage_numbers_size")]
    public float DamageNumbersSize { get; set; } = DefaultDamageNumbersSize;

    // Enables post-death HTML kill recap toast (players can opt out individually via !settings)
    [JsonPropertyName("kill_recap_enabled")]
    public bool KillRecapEnabled { get; set; } = true;

    // Kill-switch for native Source 2 TraceShape physics tracing (set false to fall back to pure managed teleport)
    [JsonPropertyName("use_native_trace")]
    public bool UseNativeTrace { get; set; } = true;

    // --- Bots ---

    [JsonPropertyName("bot_random_race")]
    public bool BotRandomRace { get; set; } = true;

    [JsonPropertyName("bot_ability_chance")]
    public float BotAbilityChance { get; set; } = 0.15f;

    [JsonPropertyName("bot_ignore_level_requirement")]
    public bool BotIgnoreLevelRequirement { get; set; } = false;

    // Race keys (case-insensitive) never assigned to bots by the random bot race
    // picker, e.g. VFX-heavy or complex teleport/ward races. Empty = no exclusions.
    // Human players are unaffected (that is the per-race "enabled" flag, WCS-48).
    [JsonPropertyName("bot_excluded_races")]
    public List<string> BotExcludedRaces { get; set; } = new();

    // --- Administration ---

    // Admin SteamID64 list — 17-digit SteamID64 integers (e.g. 76561197960265728UL).
    // Also checks CounterStrikeSharp @css/root and @wcs/admin flags from admins.json.
    [JsonPropertyName("admin_steam_ids")]
    public List<ulong> AdminSteamIds { get; set; } = new();

    // --- In-Game GitHub Release Updater ---

    [JsonPropertyName("update_check_enabled")]
    public bool UpdateCheckEnabled { get; set; } = true;

    [JsonPropertyName("github_repo")]
    public string GitHubRepo { get; set; } = "dAn0id/wcs2";

    // Optional read-only token for private GitHub repositories; leave empty for public repos.
    [JsonPropertyName("github_token")]
    public string GitHubToken { get; set; } = string.Empty;

    // --- Server Statistics Telemetry (opt-out) ---

    private TelemetryConfig _telemetry = new();

    [JsonPropertyName("telemetry")]
    public TelemetryConfig Telemetry
    {
        get => _telemetry;
        set => _telemetry = value ?? new();
    }

    // --- Stock CS2 Model Paths (prop disguises / mole / spawned props) ---

    [JsonPropertyName("default_barrel_model")]
    public string DefaultBarrelModel { get; set; } = "models/props/containers/barrels/steel_drum_barrel_01a.vmdl";

    [JsonPropertyName("default_t_agent_model")]
    public string DefaultTAgentModel { get; set; } = "characters/models/tm_phoenix/tm_phoenix.vmdl";

    [JsonPropertyName("default_ct_agent_model")]
    public string DefaultCtAgentModel { get; set; } = "characters/models/ctm_sas/ctm_sas.vmdl";

    /// <summary>
    /// Opt-out server statistics telemetry client settings (`telemetry` block in `configs/wcs.json`).
    /// </summary>
    public sealed class TelemetryConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("endpoint")]
        public string Endpoint { get; set; } = "https://wcs2stats.tactical-waiting.com/api/v1/report";

        [JsonPropertyName("interval_seconds")]
        public int IntervalSeconds { get; set; } = 300;

        [JsonPropertyName("key_file")]
        public string KeyFile { get; set; } = "telemetry_key.pkcs8";

        // Optional explicit IPv4 source address for outbound telemetry sockets on multi-homed servers
        // started without -ip (0.0.0.0). Empty = fall back to CS2 'ip' ConVar / OS default route.
        [JsonPropertyName("bind_ip")]
        public string BindIp { get; set; } = string.Empty;
    }

    /// <summary>
    /// Validates an optional <c>telemetry.bind_ip</c> setting. Empty/whitespace succeeds with
    /// <paramref name="address"/> = <c>null</c>; non-empty values must be a non-wildcard,
    /// non-loopback IPv4 address.
    /// </summary>
    public static bool TryParseBindIpv4(string? raw, out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        string trimmed = raw.Trim();
        if (!IPAddress.TryParse(trimmed, out var parsed)
            || parsed.AddressFamily != AddressFamily.InterNetwork
            || parsed.Equals(IPAddress.Any)
            || IPAddress.IsLoopback(parsed))
        {
            return false;
        }

        address = parsed;
        return true;
    }

    /// <summary>
    /// Normalizes null/blank strings and clamps out-of-range numeric settings to safe runtime bounds,
    /// logging warnings for any malformed values encountered in <c>wcs.json</c>.
    /// </summary>
    public void ValidateAndSanitize(ILogger? logger = null, Action<string, string>? onWarning = null)
    {
        if (string.IsNullOrWhiteSpace(DefaultRace))
        {
            logger?.LogWarning("[WCS2] Config default_race is null/empty; defaulting to 'undead_scourge'.");
            onWarning?.Invoke("default_race", "Null/empty; defaulting to 'undead_scourge'.");
            DefaultRace = "undead_scourge";
        }

        if (string.IsNullOrWhiteSpace(DatabaseFile))
        {
            logger?.LogWarning("[WCS2] Config database_file is null/empty; defaulting to 'wcs2.sqlite'.");
            onWarning?.Invoke("database_file", "Null/empty; defaulting to 'wcs2.sqlite'.");
            DatabaseFile = "wcs2.sqlite";
        }

        SkillSoundVolume = Math.Clamp(SkillSoundVolume, 0, 100);
        if (!float.IsFinite(DamageNumbersSize) || DamageNumbersSize is < 1 or > 250)
        {
            logger?.LogWarning("[WCS2] Invalid damage_numbers_size {Size}. Using 100.", DamageNumbersSize);
            onWarning?.Invoke("damage_numbers_size", "Expected a size from 1 to 250. Using 100.");
            DamageNumbersSize = DefaultDamageNumbersSize;
        }

        if (DatabaseBackupKeep < 1)
        {
            logger?.LogWarning("[WCS2] Config database_backup_keep ({Value}) must be >= 1; clamping to 1.", DatabaseBackupKeep);
            onWarning?.Invoke("database_backup_keep", $"Value {DatabaseBackupKeep} must be >= 1; clamping to 1.");
            DatabaseBackupKeep = 1;
        }

        if (ChatPrefix == null)
        {
            logger?.LogWarning("[WCS2] Config chat_prefix is null; defaulting to '[WCS]'.");
            onWarning?.Invoke("chat_prefix", "Null; defaulting to '[WCS]'.");
            ChatPrefix = "[WCS]";
        }

        if (!FilteringLogger.TryParseLevel(LogLevel, out _, out string canonicalLogLevel))
        {
            logger?.LogWarning("[WCS2] Config log_level ('{Value}') invalid (expected debug|info|warn|error); defaulting to '{Default}'.", LogLevel ?? "", canonicalLogLevel);
            onWarning?.Invoke("log_level", $"Invalid value '{LogLevel ?? ""}' (expected debug|info|warn|error); defaulting to '{canonicalLogLevel}'.");
            LogLevel = canonicalLogLevel;
        }
        else
        {
            LogLevel = canonicalLogLevel;
        }

        if (ServerTag == null)
        {
            logger?.LogWarning("[WCS2] Config server_tag is null; coalescing to empty string.");
            onWarning?.Invoke("server_tag", "Null; coalescing to empty string.");
            ServerTag = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(GitHubRepo))
        {
            logger?.LogWarning("[WCS2] Config github_repo is null/empty; defaulting to 'dAn0id/wcs2'.");
            onWarning?.Invoke("github_repo", "Null/empty; defaulting to 'dAn0id/wcs2'.");
            GitHubRepo = "dAn0id/wcs2";
        }

        GitHubToken ??= string.Empty;

        if (string.IsNullOrWhiteSpace(DefaultMenuType))
            DefaultMenuType = "wasd";

        if (string.IsNullOrWhiteSpace(UltimateNotifications))
            UltimateNotifications = "infobox";

        AdminSteamIds ??= new List<ulong>();

        // bot_excluded_races: null (explicit JSON null) coalesces to empty; entries are
        // trimmed, blanks dropped and duplicates removed case-insensitively so the bot
        // picker can match race keys directly.
        BotExcludedRaces = (BotExcludedRaces ?? new List<string>())
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (string.IsNullOrWhiteSpace(DefaultBarrelModel))
            DefaultBarrelModel = "models/props/containers/barrels/steel_drum_barrel_01a.vmdl";
        if (string.IsNullOrWhiteSpace(DefaultTAgentModel))
            DefaultTAgentModel = "characters/models/tm_phoenix/tm_phoenix.vmdl";
        if (string.IsNullOrWhiteSpace(DefaultCtAgentModel))
            DefaultCtAgentModel = "characters/models/ctm_sas/ctm_sas.vmdl";

        if (XpInterval < 1)
        {
            logger?.LogWarning("[WCS2] Config xp_interval ({Value}) must be >= 1; clamping to 1.", XpInterval);
            onWarning?.Invoke("xp_interval", $"Value {XpInterval} must be >= 1; clamping to 1.");
            XpInterval = 1;
        }
        if (MinPlayersForXp < 0)
        {
            logger?.LogWarning("[WCS2] Config min_players_for_xp ({Value}) cannot be negative; clamping to 0.", MinPlayersForXp);
            onWarning?.Invoke("min_players_for_xp", $"Value {MinPlayersForXp} cannot be negative; clamping to 0.");
            MinPlayersForXp = 0;
        }

        if (PrestigeBankBonus < 0)
        {
            logger?.LogWarning("[WCS2] Config prestige_bank_bonus ({Value}) cannot be negative; clamping to 0.", PrestigeBankBonus);
            onWarning?.Invoke("prestige_bank_bonus", $"Value {PrestigeBankBonus} cannot be negative; clamping to 0.");
            PrestigeBankBonus = 0;
        }

        if (PrestigeMax < 0)
        {
            logger?.LogWarning("[WCS2] Config prestige_max ({Value}) cannot be negative; clamping to 0.", PrestigeMax);
            onWarning?.Invoke("prestige_max", $"Value {PrestigeMax} cannot be negative; clamping to 0.");
            PrestigeMax = 0;
        }

        // mastery_*: null coalesces to the defaults; thresholds keep only positive,
        // strictly increasing values (sorted, de-duplicated), rewards are clamped to
        // >= 0 and index-aligned to the thresholds (padded with 0 / truncated).
        // An explicitly empty threshold list stays empty and disables mastery.
        MasteryKillThresholds = (MasteryKillThresholds ?? new List<int> { 100, 500, 2000 })
            .Where(t => t > 0)
            .Distinct()
            .OrderBy(t => t)
            .ToList();
        var masteryRewards = (MasteryBankRewards ?? new List<int> { 1, 3, 5 })
            .Select(r => Math.Max(0, r))
            .ToList();
        while (masteryRewards.Count < MasteryKillThresholds.Count)
            masteryRewards.Add(0);
        MasteryBankRewards = masteryRewards.Take(MasteryKillThresholds.Count).ToList();

        if (!float.IsFinite(BotAbilityChance) || BotAbilityChance < 0f || BotAbilityChance > 1f)
        {
            float clamped = float.IsFinite(BotAbilityChance) ? Math.Clamp(BotAbilityChance, 0f, 1f) : 0.15f;
            logger?.LogWarning("[WCS2] Config bot_ability_chance ({Value}) out of [0, 1]; clamping to {Clamped}.", BotAbilityChance, clamped);
            onWarning?.Invoke("bot_ability_chance", $"Value {BotAbilityChance} out of [0, 1]; clamping to {clamped}.");
            BotAbilityChance = clamped;
        }

        if (NewPlayerBankBonus < 0)
        {
            logger?.LogWarning("[WCS2] Config new_player_bank_bonus ({Value}) cannot be negative; clamping to 0.", NewPlayerBankBonus);
            onWarning?.Invoke("new_player_bank_bonus", $"Value {NewPlayerBankBonus} cannot be negative; clamping to 0.");
            NewPlayerBankBonus = 0;
        }

        if (RestedXpOnlineIntervalSeconds < 0)
        {
            logger?.LogWarning("[WCS2] Config rested_xp_online_interval_seconds ({Value}) cannot be negative; clamping to 0.", RestedXpOnlineIntervalSeconds);
            onWarning?.Invoke("rested_xp_online_interval_seconds", $"Value {RestedXpOnlineIntervalSeconds} cannot be negative; clamping to 0.");
            RestedXpOnlineIntervalSeconds = 0;
        }
        if (RestedXpOfflineIntervalSeconds < 0)
        {
            logger?.LogWarning("[WCS2] Config rested_xp_offline_interval_seconds ({Value}) cannot be negative; clamping to 0.", RestedXpOfflineIntervalSeconds);
            onWarning?.Invoke("rested_xp_offline_interval_seconds", $"Value {RestedXpOfflineIntervalSeconds} cannot be negative; clamping to 0.");
            RestedXpOfflineIntervalSeconds = 0;
        }
        if (RestedXpOfflineMaxSeconds < 0)
        {
            logger?.LogWarning("[WCS2] Config rested_xp_offline_max_seconds ({Value}) cannot be negative; clamping to 0.", RestedXpOfflineMaxSeconds);
            onWarning?.Invoke("rested_xp_offline_max_seconds", $"Value {RestedXpOfflineMaxSeconds} cannot be negative; clamping to 0.");
            RestedXpOfflineMaxSeconds = 0;
        }
        if (RestedXpPoolCap < 0)
        {
            logger?.LogWarning("[WCS2] Config rested_xp_pool_cap ({Value}) cannot be negative; clamping to 0.", RestedXpPoolCap);
            onWarning?.Invoke("rested_xp_pool_cap", $"Value {RestedXpPoolCap} cannot be negative; clamping to 0.");
            RestedXpPoolCap = 0;
        }
        if (TopAnnouncementLimit < 1)
        {
            logger?.LogWarning("[WCS2] Config top_announcement_limit ({Value}) must be >= 1; clamping to 1.", TopAnnouncementLimit);
            onWarning?.Invoke("top_announcement_limit", $"Value {TopAnnouncementLimit} must be >= 1; clamping to 1.");
            TopAnnouncementLimit = 1;
        }

        // nemesis_kills <= 0 is the documented off switch, not an error: leave it as-is.
        // nemesis_bonus_xp is the hard cap of the revenge bonus; clamp typos into [0, 1000].
        if (NemesisBonusXp < 0 || NemesisBonusXp > 1000)
        {
            int clamped = Math.Clamp(NemesisBonusXp, 0, 1000);
            logger?.LogWarning("[WCS2] Config nemesis_bonus_xp ({Value}) out of [0, 1000]; clamping to {Clamped}.", NemesisBonusXp, clamped);
            onWarning?.Invoke("nemesis_bonus_xp", $"Value {NemesisBonusXp} out of [0, 1000]; clamping to {clamped}.");
            NemesisBonusXp = clamped;
        }

        if (ReviveContractXp < 0 || ReviveContractXp > ReviveContractTracker.MaxContractXp)
        {
            int clamped = Math.Clamp(ReviveContractXp, 0, ReviveContractTracker.MaxContractXp);
            logger?.LogWarning("[WCS2] Config revive_contract_xp ({Value}) out of [0, {Max}]; clamping to {Clamped}.", ReviveContractXp, ReviveContractTracker.MaxContractXp, clamped);
            onWarning?.Invoke("revive_contract_xp", $"Value {ReviveContractXp} out of [0, {ReviveContractTracker.MaxContractXp}]; clamping to {clamped}.");
            ReviveContractXp = clamped;
        }

        if (PredictionXp < 0 || PredictionXp > PredictionTracker.MaxPredictionXp)
        {
            int clamped = Math.Clamp(PredictionXp, 0, PredictionTracker.MaxPredictionXp);
            logger?.LogWarning("[WCS2] Config prediction_xp ({Value}) out of [0, {Max}]; clamping to {Clamped}.", PredictionXp, PredictionTracker.MaxPredictionXp, clamped);
            onWarning?.Invoke("prediction_xp", $"Value {PredictionXp} out of [0, {PredictionTracker.MaxPredictionXp}]; clamping to {clamped}.");
            PredictionXp = clamped;
        }

        if (TeamDiversityBonusXp < 0 || TeamDiversityBonusXp > TeamDiversityBonusHelper.MaxBonusXp)
        {
            int clamped = TeamDiversityBonusHelper.ClampBonusXp(TeamDiversityBonusXp);
            logger?.LogWarning("[WCS2] Config team_diversity_bonus_xp ({Value}) out of [0, {Max}]; clamping to {Clamped}.", TeamDiversityBonusXp, TeamDiversityBonusHelper.MaxBonusXp, clamped);
            onWarning?.Invoke("team_diversity_bonus_xp", $"Value {TeamDiversityBonusXp} out of [0, {TeamDiversityBonusHelper.MaxBonusXp}]; clamping to {clamped}.");
            TeamDiversityBonusXp = clamped;
        }

        if (TeamDiversityMinRaces < TeamDiversityBonusHelper.MinRacesFloor || TeamDiversityMinRaces > TeamDiversityBonusHelper.MinRacesCap)
        {
            int clamped = TeamDiversityBonusHelper.ClampMinRaces(TeamDiversityMinRaces);
            logger?.LogWarning("[WCS2] Config team_diversity_min_races ({Value}) out of [{Min}, {Max}]; clamping to {Clamped}.", TeamDiversityMinRaces, TeamDiversityBonusHelper.MinRacesFloor, TeamDiversityBonusHelper.MinRacesCap, clamped);
            onWarning?.Invoke("team_diversity_min_races", $"Value {TeamDiversityMinRaces} out of [{TeamDiversityBonusHelper.MinRacesFloor}, {TeamDiversityBonusHelper.MinRacesCap}]; clamping to {clamped}.");
            TeamDiversityMinRaces = clamped;
        }

        if (DailyQuestXp < 0 || DailyQuestXp > DailyQuestProgress.MaxDailyQuestXp)
        {
            int clamped = Math.Clamp(DailyQuestXp, 0, DailyQuestProgress.MaxDailyQuestXp);
            logger?.LogWarning("[WCS2] Config daily_quest_xp ({Value}) out of [0, {Max}]; clamping to {Clamped}.", DailyQuestXp, DailyQuestProgress.MaxDailyQuestXp, clamped);
            onWarning?.Invoke("daily_quest_xp", $"Value {DailyQuestXp} out of [0, {DailyQuestProgress.MaxDailyQuestXp}]; clamping to {clamped}.");
            DailyQuestXp = clamped;
        }

        // bounty_streak_threshold <= 0 is the documented off switch; clamp bounty_xp typos into [0, 1000].
        if (BountyXp < 0 || BountyXp > 1000)
        {
            int clamped = Math.Clamp(BountyXp, 0, 1000);
            logger?.LogWarning("[WCS2] Config bounty_xp ({Value}) out of [0, 1000]; clamping to {Clamped}.", BountyXp, clamped);
            onWarning?.Invoke("bounty_xp", $"Value {BountyXp} out of [0, 1000]; clamping to {clamped}.");
            BountyXp = clamped;
        }

        if (!float.IsFinite(FeaturedRaceXpFactor)
            || FeaturedRaceXpFactor < FeaturedRaceHelper.MinXpFactor
            || FeaturedRaceXpFactor > FeaturedRaceHelper.MaxXpFactor)
        {
            float clamped = float.IsFinite(FeaturedRaceXpFactor)
                ? Math.Clamp(FeaturedRaceXpFactor, FeaturedRaceHelper.MinXpFactor, FeaturedRaceHelper.MaxXpFactor)
                : FeaturedRaceHelper.DefaultXpFactor;
            logger?.LogWarning("[WCS2] Config featured_race_xp_factor ({Value}) out of [1.0, 2.0]; clamping to {Clamped}.", FeaturedRaceXpFactor, clamped);
            onWarning?.Invoke("featured_race_xp_factor", $"Value {FeaturedRaceXpFactor} out of [1.0, 2.0]; clamping to {clamped}.");
            FeaturedRaceXpFactor = clamped;
        }

        if (FeaturedRaceMaxRequiredLevel < 0)
        {
            logger?.LogWarning("[WCS2] Config featured_race_max_required_level ({Value}) must be >= 0; clamping to 0.", FeaturedRaceMaxRequiredLevel);
            onWarning?.Invoke("featured_race_max_required_level", $"Value {FeaturedRaceMaxRequiredLevel} must be >= 0; clamping to 0.");
            FeaturedRaceMaxRequiredLevel = 0;
        }

        if (ComebackXp < 0 || ComebackXp > 200)
        {
            int clamped = Math.Clamp(ComebackXp, 0, 200);
            logger?.LogWarning("[WCS2] Config comeback_xp ({Value}) out of [0, 200]; clamping to {Clamped}.", ComebackXp, clamped);
            onWarning?.Invoke("comeback_xp", $"Value {ComebackXp} out of [0, 200]; clamping to {clamped}.");
            ComebackXp = clamped;
        }

        if (MvpXp < 0 || MvpXp > MvpXpHelper.MaxMvpXp)
        {
            int clamped = MvpXpHelper.ClampMvpXp(MvpXp);
            logger?.LogWarning("[WCS2] Config mvp_xp ({Value}) out of [0, {Max}]; clamping to {Clamped}.", MvpXp, MvpXpHelper.MaxMvpXp, clamped);
            onWarning?.Invoke("mvp_xp", $"Value {MvpXp} out of [0, {MvpXpHelper.MaxMvpXp}]; clamping to {clamped}.");
            MvpXp = clamped;
        }

        if (ComebackAfterLosses < 2)
        {
            logger?.LogWarning("[WCS2] Config comeback_after_losses ({Value}) must be >= 2; clamping to 2.", ComebackAfterLosses);
            onWarning?.Invoke("comeback_after_losses", $"Value {ComebackAfterLosses} must be >= 2; clamping to 2.");
            ComebackAfterLosses = 2;
        }

        Telemetry ??= new TelemetryConfig();
        if (string.IsNullOrWhiteSpace(Telemetry.Endpoint))
            Telemetry.Endpoint = "https://wcs2stats.tactical-waiting.com/api/v1/report";
        if (string.IsNullOrWhiteSpace(Telemetry.KeyFile))
            Telemetry.KeyFile = "telemetry_key.pkcs8";
        if (Telemetry.IntervalSeconds < 60)
        {
            logger?.LogWarning("[WCS2] Config telemetry.interval_seconds ({Value}) must be >= 60; clamping to 60.", Telemetry.IntervalSeconds);
            onWarning?.Invoke("telemetry.interval_seconds", $"Value {Telemetry.IntervalSeconds} must be >= 60; clamping to 60.");
            Telemetry.IntervalSeconds = 60;
        }
        Telemetry.BindIp = (Telemetry.BindIp ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(Telemetry.BindIp) && !TryParseBindIpv4(Telemetry.BindIp, out _))
        {
            logger?.LogWarning("[WCS2] Config telemetry.bind_ip ('{Value}') is not a valid non-loopback IPv4 address; ignoring.", Telemetry.BindIp);
            onWarning?.Invoke("telemetry.bind_ip", $"Invalid IPv4 address '{Telemetry.BindIp}'; ignoring.");
            Telemetry.BindIp = string.Empty;
        }
    }
}
