using System.Drawing;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills;

// Durations are in seconds. A default window represents a single untimed impact.
public readonly record struct SkillFxTiming(float Duration, float Elapsed = 0, float Interval = 0)
{
    public float Remaining => MathF.Max(0, Duration - Elapsed);
    public float Slice => Interval > 0 ? MathF.Min(Interval, Remaining) : Remaining;
    public float Limit(float lifetime) => Duration > 0 ? MathF.Min(lifetime, Remaining) : lifetime;
}


public enum SkillFx
{
    Fire, Frost, Strike, Roots, Shadow, Heal, Revive, Fury, Rewind, Swap, Hex, Soul, Vortex, Blood, Critical,
    Quake, Lift, Bolt, Shield, Archon, Frenzy, Banish,
    Mana, Haste, IceArmor, Permafrost, Impale, Locust, Palm,
    Dash, Flash, Dressing, Inferno, Bash, Thorns, Dodge,
    Grenade, Solar, Ward, Voodoo, Wings, Decoy, Plague,
    Knives, Poison, Cloud, Spirit, Slow, Immune, Reflect,
    Level, Prestige, Arrival, Guard, Slam,
    Phoenix, Beetles, Serpent, Totem, Crystals, Echo, Mirage, Fracture, Venomcloud, Chitin,
     Snack, Crumbs, Siphon, Bubbles, Cinders, Frozen, Devotion, Barrier, Ascension, Sunbeam, Clockwork, Bounce, Fissure
}

// --- Core Skill Triggers, Sessions & Execution Context ---

/// <summary>
/// Gameplay events and player commands that can invoke declarative skills, race actions, or shop items.
/// </summary>
public enum SkillTrigger
{
    PlayerSpawn,
    PlayerAttacker,
    PlayerVictim,
    PlayerDeath,
    PlayerKill,
    PlayerUltimate,
    PlayerAbility,
    PlayerRoundStart,
    PlayerRoundEnd,
    PlayerBuy
}

/// <summary>
/// Read/control view over a connected player's WCS progression, active shop items, cooldowns, and preferences.
/// </summary>
public interface IPlayerSession
{
    ulong SteamId { get; }
    int Slot { get; }
    string PlayerName { get; }
    bool IsBot { get; }
    string CurrentRaceKey { get; }
    string? PendingRaceKey { get; }
    int RaceLevel { get; }
    int RaceXp { get; }
    int TotalLevel { get; }
    int CurrentRacePrestige { get; }
    int TotalPrestige { get; }
    int UnusedPoints { get; }
    int BankLevel { get; }
    int RestedXp { get; }
    IReadOnlyDictionary<string, int> SkillLevels { get; }
    IReadOnlyDictionary<string, int> ActiveItems { get; }
    bool HasActiveItems { get; }
    int ActiveItemCount { get; }
    (string ItemKey, int Count) GetActiveItemAt(int index);
    bool UltimateBlocked { get; set; }
    bool SkillsDisabled { get; set; }
    string UltimateNotifications { get; }
    bool UltimateSounds { get; }
    bool KillRecapEnabled { get; }
    bool ShopAutoBuyEnabled { get; }
    bool SpawnTextEnabled { get; }
    bool SpectatorInfoEnabled { get; }

    int GetRacePrestige(string raceKey);
    int GetSkillLevel(string skillKey);
    bool IsOnCooldown(string skillKey, out float remainingSeconds);
    void SetCooldown(string skillKey, float seconds);
    void ResetCooldown(string skillKey);
    void ResetAllCooldowns();
}

/// <summary>
/// Per-event invocation state passed to primitives and custom handlers, carrying combat metadata
/// and mutable pre-damage outputs (cancellation, multipliers, bonus damage, and activation status).
/// </summary>
public sealed class SkillContext
{
    internal Primitives.SkillWorld World { get; init; } = Primitives.SkillWorld.Live;
    internal string? SpawnItemKey { get; init; }
    internal bool SameLifeReapply { get; init; }
    // Set by the dispatcher when this PlayerSpawn skill's once-per-life weapon
    // grant attempt was already consumed earlier in the same life (including a
    // failed chance roll), so give_weapon must not re-roll or re-grant.
    internal bool SpawnWeaponAttemptConsumed { get; set; }
    public required ISkillServices Services { get; init; }
    public required CCSPlayerController Owner { get; init; }
    public required IPlayerSession OwnerSession { get; init; }
    public required RaceDefinition Race { get; init; }
    public SkillDefinition? Skill { get; set; }
    public int SkillLevel { get; set; }
    public SkillTrigger Trigger { get; init; }

    /// <summary>
    /// For combat/death/kill triggers: the attacking player (may be null for world/fall damage).
    /// </summary>
    public CCSPlayerController? Attacker { get; init; }

    /// <summary>
    /// For combat/death/kill triggers: the victim player.
    /// </summary>
    public CCSPlayerController? Victim { get; init; }

    /// <summary>
    /// For Pre-Damage hooks: raw CTakeDamageInfo.
    /// </summary>
    public CTakeDamageInfo? DamageInfo { get; init; }

    /// <summary>
    /// Incoming or post-mitigation damage amount.
    /// </summary>
    public float DamageDealt { get; set; }

    public string WeaponName { get; init; } = string.Empty;
    public bool IsHeadshot { get; init; }
    public bool IsSkillDamage { get; init; }
    public bool IsLethalSavePhase { get; init; }

    // Mutable outputs honored by CombatService on OnPlayerTakeDamagePre:
    public bool CancelDamage { get; set; }
    public float DamageMultiplier { get; set; } = 1.0f;
    public float BonusDamage { get; set; } = 0f;

    /// <summary>
    /// Set by custom handlers or primitives to indicate whether an ultimate/ability actually fired
    /// (controls whether cooldown is applied). Defaults to true.
    /// </summary>
    public bool Activated { get; set; } = true;
    // A no-op can suppress cosmetic feedback without changing existing cooldown semantics.
    internal bool SuppressPulse { get; set; }

    /// <summary>
    /// Optional collector populated during PlayerSpawn when skills activate, used for consolidated spawn chat summaries.
    /// </summary>
    public List<string>? SpawnSummaryEntries { get; set; }

    /// <summary>
    /// When true (during PlayerSpawn), primitives should suppress generic per-skill "message" chat lines
    /// while still allowing explicit status messages (e.g. last-round evasion history, skull/phoenix counts).
    /// </summary>
    public bool SuppressGenericSpawnChat { get; set; }

    public CCSPlayerController? ResolveSingleTarget(string targetSelector)
    {
        return targetSelector.ToLowerInvariant() switch
        {
            "self" or "owner" => Owner,
            "victim" => Victim,
            "attacker" => Attacker,
            "enemy" => Owner == Attacker ? Victim : Attacker,
            _ => Owner
        };
    }
}

// --- Skill Engine & Extensibility Contracts ---

/// <summary>
/// Reusable declarative action primitive (e.g. "health", "vampiric", "teleport") referenced by JSON configs.
/// </summary>
public interface ISkillPrimitive
{
    string Type { get; }
    void Execute(SkillContext ctx, SkillActionConfig action);
}

/// <summary>
/// Stateful C# handler for race mechanics that cannot be expressed solely through stateless primitives.
/// </summary>
public interface ISkillHandler
{
    string Key { get; }
    void Execute(SkillContext ctx);
    void OnCleanup(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false) { }
    void OnRoundStart() { }
    void OnRoundEnd() { }
}

/// <summary>
/// Outcome of executing a shop item's action list at purchase time (WCS-115).
/// An action counts as failed when its primitive throws or its type is unknown;
/// delayed actions count as applied once scheduled (a later failure of a delayed
/// action cannot refund a completed purchase). Already-applied effects are never
/// rolled back: many primitives (heal, teleport, damage) cannot be undone.
/// </summary>
public enum ItemActionResult
{
    /// <summary>Every action ran (or was scheduled) without failure.</summary>
    FullSuccess,

    /// <summary>At least one action applied and at least one failed; the purchase stands.</summary>
    PartialFailure,

    /// <summary>No action applied and at least one failed; the purchase is refunded.</summary>
    TotalFailure
}

/// <summary>
/// Central dispatcher that evaluates skill triggers, race lifecycle actions, shop items, and active abilities.
/// </summary>
public interface ISkillExecutionEngine
{
    void TriggerEvent(SkillTrigger trigger, SkillContext ctx);
    void TriggerRaceLifecycleActions(SkillTrigger trigger, CCSPlayerController player, IPlayerSession session, RaceDefinition race);
    ItemActionResult ExecuteItemActions(CCSPlayerController player, IPlayerSession session, ItemDefinition item, bool suppressChat = false, bool sameLife = false);
    bool TryActivateUltimate(CCSPlayerController player, IPlayerSession session);
    bool TryActivateAbility(CCSPlayerController player, IPlayerSession session);
    void CleanupPlayer(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false);
    void OnRoundStart();
    void OnRoundEnd();
    void OnConfigReloaded();
    IReadOnlyCollection<string> RegisteredPrimitives { get; }
    IReadOnlyCollection<string> RegisteredHandlers { get; }
}

/// <summary>
/// Facade aggregating all runtime services exposed to primitives and custom skill handlers.
/// </summary>
public interface ISkillServices
{
    WcsConfig Config { get; }
    IPlayerStateManager State { get; }
    ICombatService Combat { get; }
    IWeaponService Weapons { get; }
    IEffectsService Effects { get; }
    ITeleportService Teleport { get; }
    ISessionProvider Sessions { get; }
    Random Rng { get; }
    CounterStrikeSharp.API.Modules.Timers.Timer AddTimer(float delaySeconds, Action callback, TimerFlags? flags = null);
    void RunNextFrame(Action action);
    void LogWarning(string message) => Console.WriteLine(message);
    void NotifyTeammateRevived(CCSPlayerController reviver, CCSPlayerController revived) { }
}

// --- Value Records for Specialized Mechanics ---

/// <summary>
/// Parameters for the explosive molotov / fireball projectile modifier.
/// </summary>
public sealed record ExplosiveMolotovConfig(
    float BaseDamage = 80f,
    float MinDamage = 5f,
    float Radius = 250f,
    float LaunchSpeed = 1800f,
    bool IncludeIncendiary = true,
    bool FireballVisuals = true,
    string TrailParticle = "particles/inferno_fx/molotov_fire01.vpcf",
    string ImpactParticle1 = "particles/survival_fx/gas_cannister_impact.vpcf",
    string ImpactParticle2 = "particles/ui/ui_electric_exp_glow.vpcf",
    string FireballModel = "models/weapons/w_muzzlefireshape.vmdl",
    bool IgnoreArmor = false,
    string DamageType = "explosion");

/// <summary>
/// Parameters for toxic smoke grenades (custom cloud tint, periodic AoE poison damage, optional fade &amp; slow).
/// </summary>
public readonly record struct PoisonSmokeConfig(
    float DamagePerTick = 5f,
    float Interval = 0.5f,
    float Radius = 150f,
    int ColorR = 40,
    int ColorG = 220,
    int ColorB = 60,
    bool IgnoreArmor = false,
    bool CanKill = true,
    bool Fade = true,
    float SlowAmount = 0f,
    bool AffectSelf = false,
    bool HitAllies = false,
    float MaxCloudDuration = 22f,
    string DamageType = "poison");

/// <summary>
/// Parameters for mid-air jump-triggered dash propulsion.
/// </summary>
public sealed record AirDashConfig(
    float Force = 800f,
    float Cooldown = 4.0f,
    float MinZ = 0.275f,
    float AirPressDelay = 0.12f,
    float GracePeriod = 0.20f,
    string Sound = "Default.WalkJump",
    float SoundVolume = 0.5f,
    string Message = "");

/// <summary>
/// Parameters for decoy-grenade teleportation (land or detonate trigger, distance cap, beam VFX, and decoy removal).
/// </summary>
public readonly record struct DecoyTeleportConfig(
    bool OnDetonate,
    bool RemoveDecoy,
    float MaxDistance,
    int ColorR,
    int ColorG,
    int ColorB,
    string Sound);

/// <summary>
/// Point-in-time spatial and health sample recorded for time-rewind skills.
/// </summary>
public readonly record struct RewindSnapshot(
    float Timestamp,
    Vector Origin,
    QAngle Angles,
    int Health);

// --- Runtime Subsystem Service Interfaces ---

/// <summary>
/// Manages per-player transient gameplay modifiers (stats, immunities, visuals, timers, and passive defense state)
/// that reset cleanly across deaths, race changes, and disconnects.
/// </summary>
public interface IPlayerStateManager
{
    // Core stats, movement & rendering
    void ResetTransientState(CCSPlayerController player, bool isDisconnect = false, bool sameLife = false);
    void RecordSpawnHealth(CCSPlayerController player, int healthDelta, int maxHealthDelta);
    void RecordSpawnArmor(CCSPlayerController player, int armorDelta);
    void SetMaxHealth(CCSPlayerController player, int value);
    int SpawnGrantCount(CCSPlayerController player, string grantKey);
    bool IsSpawnGrantConsumed(CCSPlayerController player, string grantKey, int maxGrants = 1);
    void RecordSpawnGrant(CCSPlayerController player, string grantKey);
    void SetHealth(CCSPlayerController player, int value, bool add = false, bool updateMaxHealth = true, bool allowLowerMaxHealth = false);
    void SetArmor(CCSPlayerController player, int value, bool add = false, bool giveHelmet = false);
    void SetSpeed(CCSPlayerController player, float value, bool additive = false, float duration = 0f, string? source = null);
    void SetSpeedMultiplier(CCSPlayerController player, string source, float multiplier, float duration = 0f);
    void ClearSpeedMultiplier(CCSPlayerController player, string source);
    void SetGravity(CCSPlayerController player, float scale, float duration = 0f, string? source = null);
    void SetGravityMultiplier(CCSPlayerController player, string source, float multiplier, float duration = 0f);
    void SetLongjump(CCSPlayerController player, float multiplier, bool additive = false);
    void SetInvisibility(CCSPlayerController player, int alpha, int r = 255, int g = 255, int b = 255, float duration = 0f, string? source = null);
    void SetColor(CCSPlayerController player, int r, int g, int b, int a = 255, float duration = 0f, string? source = null);
    void SetGlow(CCSPlayerController player, Color color, float duration = 0f);
    void ClearGlow(CCSPlayerController player);
    void ReapplyRenderState(CCSPlayerController player);
    // Crowd control, god-mode & immunities
    void Cleanse(CCSPlayerController player);
    void SetFreeze(CCSPlayerController player, bool frozen, float duration = 0f);
    void SetGodMode(CCSPlayerController player, bool enabled, float duration = 0f);
    bool IsGodMode(CCSPlayerController player);
    void SetJetpack(CCSPlayerController player, bool enabled, float thrust = 320f, float duration = 0f);
    void SetFallDamageImmune(CCSPlayerController player, bool immune);
    bool IsFallDamageImmune(CCSPlayerController player);
    void SetHeadshotImmune(CCSPlayerController player, bool immune);
    bool IsHeadshotImmune(CCSPlayerController player);
    void AddHeadshotBlockCharges(CCSPlayerController player, int charges);
    bool TryConsumeHeadshotBlock(CCSPlayerController player);
    void RecordTotalDamageDealt(int victimSlot, int attackerSlot, float totalDamage);
    void RecordWcsDamageDealt(int victimSlot, int attackerSlot, float wcsBonusDamage, string? sourceName = null);
    (float TotalWcsDamage, float TotalDamage, string? LastSource) GetAndClearWcsDamageRecap(int victimSlot, int attackerSlot);
    void SetBurnImmune(CCSPlayerController player, bool immune);
    bool IsBurnImmune(CCSPlayerController player);
    void SetFreezeImmune(CCSPlayerController player, bool immune);
    bool IsFreezeImmune(CCSPlayerController player);
    void SetSilentFootsteps(CCSPlayerController player, bool enabled);
    bool IsSilentFootsteps(int slot);
    bool HasAnySilentFootsteps();
    // Combat buffs, weapon handling, specialized abilities & disguises
    void SetCash(CCSPlayerController player, int amount, bool add = true);
    void SetNoBlock(CCSPlayerController player, bool enabled);
    void SetAttackSpeed(CCSPlayerController player, float multiplier, float duration = 0f);
    void SetTimedDamageMultiplier(CCSPlayerController player, float multiplier, float duration);
    float GetDamageMultiplier(CCSPlayerController player);
    void SetTimedDamageAbsorb(CCSPlayerController player, float absorb, float duration);
    float GetTimedDamageAbsorb(CCSPlayerController player);
    void SetNoRecoil(CCSPlayerController player, bool enabled, float duration = 0f);
    void SetClipMultiplier(CCSPlayerController player, float multiplier);
    void SetFov(CCSPlayerController player, uint fov, float duration = 0f);
    void SetScale(CCSPlayerController player, float scale, float durationSeconds = 0f);
    void SetInfiniteAmmo(CCSPlayerController player, float chancePercent, float durationSeconds = 0f);
    float GetInfiniteAmmoChance(int slot);
    int GetRoundProcCount(int slot, string key);
    int IncrementRoundProcCount(int slot, string key);
    void SetExplosiveMolotov(CCSPlayerController player, ExplosiveMolotovConfig config, float durationSeconds = 0f);
    bool TryGetExplosiveMolotov(int slot, out ExplosiveMolotovConfig config);
    void SetPoisonSmoke(CCSPlayerController player, PoisonSmokeConfig config, float durationSeconds = 0f);
    bool TryGetPoisonSmoke(int slot, out PoisonSmokeConfig config);
    void SetDecoyTeleport(CCSPlayerController player, DecoyTeleportConfig config, float durationSeconds = 0f);
    bool TryGetDecoyTeleport(int slot, out DecoyTeleportConfig config);
    void SetHexChicken(CCSPlayerController player, float durationSeconds, float incomingDamageMultiplier = 1.0f, bool knifeOnly = true, string? chickenModel = null);
    bool IsHexed(int slot);
    bool IsHexKnifeOnly(int slot);
    float GetIncomingDamageMultiplier(int slot);
    void SetSpiritWalk(CCSPlayerController player, float durationSeconds, float speedMultiplier, int alpha, bool breakOnAttack, Color tintColor);
    bool IsSpiritWalking(int slot);
    bool ShouldBreakSpiritWalkOnAttack(int slot);
    void CancelSpiritWalk(CCSPlayerController player, bool silent = false);
    void AddTemporaryHealth(CCSPlayerController player, int bonusHp, float durationSeconds, string tag);
    void SetAirDash(CCSPlayerController player, AirDashConfig config, float durationSeconds = 0f);
    void SetRewindTracking(int slot, bool enabled);
    bool TryGetRewindSnapshot(CCSPlayerController player, float secondsAgo, out RewindSnapshot snapshot);
    void ClearRewindHistory(CCSPlayerController player);
    void SetPropDisguise(CCSPlayerController player, string modelPath);
    void ClearPropDisguise(CCSPlayerController player);
    // Owned entities, player-scoped timers & custom handler state
    void TrackSpawnedEntity(CCSPlayerController player, CBaseEntity entity);
    void SchedulePlayerTimer(CCSPlayerController player, float delaySeconds, Action callback, bool repeat = false, string? tag = null);
    void CancelPlayerTimers(CCSPlayerController player, string? tag = null);
    void CancelPlayerTimersBySlot(int slot, string? tag = null);
    void CancelPlayerTimersBySlot(int slot, string? tag, ulong steamId, bool isBot);
    void SetCustomData<T>(CCSPlayerController player, string key, T value);
    T? GetCustomData<T>(CCSPlayerController player, string key, T? defaultValue = default);

    // Hot-path victim passives, ultimate immunity & visibility culling
    bool HasAnyVictimPassives(int slot);
    float GetBaseEvasionChance(int slot);
    void SetBaseEvasionChance(CCSPlayerController player, float chance);
    float GetVictimEvasionChance(int slot);
    void SetVictimEvasionChance(CCSPlayerController player, float chance);
    int GetVictimEvasionCount(int slot);
    int IncrementVictimEvasionCount(int slot);
    void ResetVictimEvasionCount(CCSPlayerController player);
    bool IsVoodooActive(int slot);
    void SetVoodooActive(CCSPlayerController player, bool active);
    int GetVoodooEvadedCount(int slot);
    int IncrementVoodooEvadedCount(int slot);
    float GetVictimDamageAbsorb(int slot);
    void SetVictimDamageAbsorb(CCSPlayerController player, float absorb);
    void GetVictimMirror(int slot, out int minDamage, out int maxDamage, out string label, out bool ignoreArmor, out string damageType);
    void SetVictimMirror(CCSPlayerController player, int minDamage, int maxDamage, string label, bool ignoreArmor, string damageType);
    bool IsUltimateImmune(int slot);
    void SetUltimateImmune(CCSPlayerController player, bool immune);
    bool IsPlayerHiddenFromEnemies(int slot);
    bool IsEntityHiddenFromPlayer(uint entityIndex, int viewerSlot);
}

/// <summary>
/// Applies skill-sourced direct/AoE damage, DoTs, healing/regeneration, knockback, and radius queries.
/// </summary>
public interface ICombatService
{
    float ReduceSkillDamage(CCSPlayerController victim, float damage, string damageType);
    bool DealDamage(CCSPlayerController victim, CCSPlayerController? attacker, float damage, string weaponHint = "world", bool ignoreArmor = false, bool isSkillDamage = true, bool allowFriendlyFire = false, string damageType = "physical");
    int DealAreaDamage(Vector origin, float radius, float damage, CCSPlayerController attacker, bool hitAllies = false, string weaponHint = "hegrenade", Action<CCSPlayerController>? onHit = null);
    void ApplyBurn(CCSPlayerController victim, CCSPlayerController attacker, float duration, float damagePerTick = 5f, float interval = 0.5f);
    void ApplyRegen(CCSPlayerController player, int healPerTick, float interval, int maxHealthCap = 0, float duration = 0f, string? tag = null);
    void HealPlayer(CCSPlayerController player, int amount, int maxHealthCap = 0);
    void PushPlayer(CCSPlayerController target, Vector velocity, bool additive = false);
    void PushDirection(CCSPlayerController target, Vector fromOrigin, float force, float upwardBoost = 100f, bool pull = false);
    List<CCSPlayerController> GetPlayersInRadius(Vector origin, float radius, CsTeam? teamFilter = null, CCSPlayerController? exclude = null, bool aliveOnly = true);
}

/// <summary>
/// Handles weapon spawning, stripping, ammo adjustments, weapon allow/deny restrictions, and loadout snapshots.
/// </summary>
public interface IWeaponService
{
    string NormalizeWeaponName(string weaponName);
    void GiveWeapon(CCSPlayerController player, string weaponName, bool keepActiveWeapon = false);
    void StripWeapons(CCSPlayerController player, bool keepKnife = true, bool keepC4 = true);
    void StripSlotWeapons(CCSPlayerController player, bool stripPrimary, bool stripSecondary);
    void DropWeapon(CCSPlayerController player, bool primaryOnly = false);
    void RestrictAllExcept(CCSPlayerController player, IEnumerable<string> allowedWeapons);
    void RestrictWeapons(CCSPlayerController player, IEnumerable<string> restrictedWeapons);
    void UnrestrictWeapon(CCSPlayerController player, string weaponName);
    void ClearRestrictions(CCSPlayerController player);
    bool IsWeaponAllowed(CCSPlayerController player, string weaponName);
    void SetClipAndAmmo(CCSPlayerController player, string slotOrWeapon, int? clip = null, int? reserve = null);
    void ApplyClipMultiplier(CCSPlayerController player, string slotOrWeapon, float multiplier);
    List<string> SnapshotWeapons(CCSPlayerController player);
    void RestoreWeapons(CCSPlayerController player, IEnumerable<string> weapons);
}

/// <summary>
/// Renders visual/audio feedback (beams, particles, screen fades/shakes, sounds, physics props, and HUD/chat text).
/// </summary>
public interface IEffectsService
{
    void DrawBeamPoints(Vector start, Vector end, Color color, float width = 2f, float duration = 1f);
    void DrawBeamRing(Vector center, float radius, Color color, float width = 2f, float duration = 1f, int segments = 16, float zOffset = 10f);
    void DrawHelix(Vector origin, float radius, float height, Color color, Color? secondaryColor = null, float duration = 1.2f, float width = 2.5f, bool doubleHelix = true, float turns = 1.5f);
    void DrawShockwave(Vector center, float startRadius, float endRadius, Color color, int waves = 3, float waveInterval = 0.12f, float ringLife = 0.35f, float width = 3.0f, float zOffset = 18f);
    void DrawJaggedLightning(Vector start, Vector end, Color color, float width = 3.0f, float duration = 0.55f, int segments = 5, float jitter = 22f);
    void DrawCage(Vector origin, float radius, float height, Color color, float duration = 1.2f, int pillars = 6, float width = 2.5f);
    void DrawPillar(Vector origin, float radius, float height, Color color, float duration = 1.0f, int rays = 4, float width = 3.5f);
    void DrawPlayerTrail(CCSPlayerController player, Color color, float duration, float interval = 0.10f, float segmentLife = 0.45f, float width = 3.0f, float zOffset = 36f);
    bool TryHumanRift(Vector from, Vector to) => false;
    void ShowHealing(CCSPlayerController player, int amount) { }
    void MarkCritical(CCSPlayerController attacker, CCSPlayerController victim) { }
    void PlaySkillFx(SkillFx effect, Vector origin, CCSPlayerController? listener = null,
        Vector? destination = null, IReadOnlyList<Vector>? history = null, SkillFxTiming timing = default) { }
    void SpawnParticle(string effectName, Vector origin, float duration = 2f);
    void SpawnParticle(Vector origin, string particlePath, float durationSeconds = 3f, CBaseEntity? parent = null);
    void SendFade(CCSPlayerController player, Color color, int durationMs, int holdTimeMs, int flags = 0x0001);
    void SendShake(CCSPlayerController player, float amplitude, float frequency, float duration);
    void PlayNotificationSound(CCSPlayerController player, string soundEvent) => PlaySound(player, soundEvent);
    void PlaySound(CCSPlayerController player, string soundEvent);
    void EmitSound(CCSPlayerController player, string soundEvent, float volume = 1.0f);
    void PlaySoundAll(string soundEvent);
    CBreakableProp? SpawnPhysicsProp(Vector origin, QAngle angles, string modelPath, bool explosive = false, float explosionDamage = 90f, float explosionRadius = 220f, CCSPlayerController? owner = null, float lifetime = 30f);
    void PrintChat(CCSPlayerController player, string message);
    void PrintCenter(CCSPlayerController player, string message);
}

/// <summary>
/// Provides safe hull-checked teleportation, crosshair/LOS raycasts, respawning, and team spawn lookup.
/// </summary>
public interface ITeleportService
{
    bool TeleportToCrosshair(CCSPlayerController player, float maxDistance = 1200f);
    bool TeleportSafe(CCSPlayerController player, Vector destination, QAngle? angles = null, Vector? velocity = null);
    Vector? GetCrosshairPoint(CCSPlayerController player, float maxDistance = 1500f);
    bool HasLineOfSight(CCSPlayerController viewer, Vector targetPoint);
    bool RespawnPlayer(CCSPlayerController player, Vector? atOrigin = null, IEnumerable<string>? restoreWeapons = null);
    Vector? GetRandomTeamSpawn(CsTeam team);
}

/// <summary>
/// Provides read/progression access to active player sessions, race/item catalogs, and FFA state.
/// </summary>
public interface ISessionProvider
{
    IPlayerSession? GetSession(CCSPlayerController player);
    RaceDefinition? GetRace(string raceKey);
    ItemDefinition? GetItem(string itemKey);
    IReadOnlyList<CCSPlayerController> GetAlivePlayers(CsTeam? team = null);
    void GiveLevels(CCSPlayerController player, int levels);
    int GiveXp(CCSPlayerController player, int xp, string? reason = null);
    int GiveXp(CCSPlayerController player, int xp, string? reason, bool applyEventMultiplier, bool enforceMinPlayers);
    bool IsFriendlyFireAllowed();
}
