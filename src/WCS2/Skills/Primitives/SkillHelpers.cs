using System.Drawing;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;

namespace WCS2.Skills.Primitives;

// Shared per-player custom-data keys coordinating cross-primitive status flags,
// evasion/absorb values, and active form/stacking guards.
internal static class SkillStateKeys
{
    public const string DodgeSource = "hud_dodge_source";
    public const string TimedDodgeSource = "hud_timed_dodge_source";
    public const string AbsorbSource = "hud_absorb_source";
    public const string BaseEvasionChance = "base_evasion_chance";
    public const string EvasionChance = "evasion_chance";
    public const string EvasionCount = "evasion_count";
    public const string LastRoundEvasionCount = "last_round_evasion_count";
    public const string VoodooActive = "voodoo_active";
    public const string VoodooEvaded = "voodoo_evaded";
    public const string DamageAbsorb = "damage_absorb";
    public const string DamageAbsorbLabel = "damage_absorb_label";
    public const string SpikedCarapaceMin = "spiked_carapace_min";
    public const string SpikedCarapaceMax = "spiked_carapace_max";
    public const string UltimateImmunity = "ulti_immunity";
    public const string IsFrozen = "is_frozen";
    public const string IsSlowed = "is_slowed";
    public const string IsBurning = "is_burning";
    public const string PendingRespawn = "pending_respawn";
    public const string ArchmageFlying = "archmage_flying";
    public const string ArchmageBonusHp = "archmage_bonus_hp";
    public const string PhoenixUsed = "phoenix_used";
    public const string PhoenixFfa = "phoenix_ffa";
    public const string WardCharges = "ward_charges";
    public const string SuccubusTransformSpeedBonus = "succubus_transform_speed_bonus";
    public const string ArchonActive = "archon_active";
}

// Tracks round lifecycle generations and pending respawn slots outside player transient state
// so delayed timers and queued reincarnations safely self-cancel across round boundaries.
internal sealed class RoundTracker
{
    private readonly HashSet<int> _pendingRespawnSlots = new();

    public int CurrentRoundId { get; private set; } = 1;
    public bool IsRoundActive { get; private set; } = true;

    public void MarkRoundStart()
    {
        CurrentRoundId++;
        IsRoundActive = true;
        _pendingRespawnSlots.Clear();
    }

    public void MarkRoundEnd()
    {
        CurrentRoundId++;
        IsRoundActive = false;
        _pendingRespawnSlots.Clear();
    }

    public void MarkPendingRespawn(int slot) => _pendingRespawnSlots.Add(slot);
    public bool IsPendingRespawn(int slot) => _pendingRespawnSlots.Contains(slot);
    public void ClearPendingRespawn(int slot) => _pendingRespawnSlots.Remove(slot);
}

// Carries each player's previous-round evasion count across round resets so spawn messages
// can report last round's dodges; keyed by SteamID with a (slot + 1) fallback for bots.
internal sealed class EvasionHistory
{
    private readonly Dictionary<ulong, int> _lastRoundEvaded = new();

    private static ulong GetKey(CCSPlayerController player, IPlayerSession? session = null)
    {
        if (session is { SteamId: > 0 }) return session.SteamId;
        if (player is { IsValid: true, SteamID: > 0 }) return player.SteamID;
        if (session != null) return (ulong)(session.Slot + 1);
        return player is { IsValid: true } ? (ulong)(player.Slot + 1) : 0;
    }

    public void Record(CCSPlayerController player, IPlayerSession? session, int count)
    {
        ulong key = GetKey(player, session);
        if (key != 0) _lastRoundEvaded[key] = count;
    }

    public int ConsumeOrRead(CCSPlayerController player, IPlayerSession? session)
    {
        ulong key = GetKey(player, session);
        return key != 0 && _lastRoundEvaded.Remove(key, out int count) ? count : 0;
    }

    public void Clear(CCSPlayerController player, IPlayerSession? session)
    {
        ulong key = GetKey(player, session);
        if (key != 0) _lastRoundEvaded.Remove(key);
    }
}

// Shared player validation, geometry snapshot, RNG, weapon filtering, config parsing,
// message formatting, and multi-target resolution helpers used by skill primitives.
internal static class SkillHelpers
{
    // --- Player Validation & Geometry Snapshots ---

    public static bool IsValidPlayer(CCSPlayerController? player)
    {
        return player is { IsValid: true }
            && player.Connected == PlayerConnectedState.Connected;
    }

    public static bool IsAlive(CCSPlayerController? player)
    {
        if (!IsValidPlayer(player) || !player!.PawnIsAlive)
            return false;

        var pawn = player.PlayerPawn?.Value;
        return pawn is { IsValid: true }
            && pawn.LifeState == (byte)LifeState_t.LIFE_ALIVE;
    }

    public static CCSPlayerPawn? GetAlivePawn(CCSPlayerController? player)
    {
        if (!IsValidPlayer(player) || !player!.PawnIsAlive)
            return null;

        var pawn = player.PlayerPawn?.Value;
        if (pawn is not { IsValid: true } || pawn.LifeState != (byte)LifeState_t.LIFE_ALIVE)
            return null;

        return pawn;
    }

    public static CCSPlayerPawn? GetAnyPawn(CCSPlayerController? player)
    {
        if (!IsValidPlayer(player))
            return null;

        var pawn = player!.PlayerPawn?.Value;
        return pawn is { IsValid: true } ? pawn : null;
    }

    // Returns a detached Vector copy of the pawn's AbsOrigin so callers can store or offset
    // positions safely without aliasing live engine memory across ticks.
    public static Vector? CloneOrigin(CCSPlayerController? player)
    {
        var pawn = GetAnyPawn(player);
        var origin = pawn?.AbsOrigin;
        if (origin == null)
            return null;

        return new Vector(origin.X, origin.Y, origin.Z);
    }

    public static Vector? CloneEyePosition(CCSPlayerController? player, float zOffset = 64f)
    {
        var origin = CloneOrigin(player);
        if (origin == null)
            return null;

        return new Vector(origin.X, origin.Y, origin.Z + zOffset);
    }

    public static int GetCash(CCSPlayerController? player)
    {
        if (!IsValidPlayer(player))
            return 0;

        return player!.InGameMoneyServices?.Account ?? 0;
    }

    // --- Teams, RNG & Immunity Checks ---

    public static CsTeam? GetEnemyTeam(CsTeam team) => team switch
    {
        CsTeam.Terrorist => CsTeam.CounterTerrorist,
        CsTeam.CounterTerrorist => CsTeam.Terrorist,
        _ => null
    };

    public static bool IsPlayableTeam(CsTeam team)
        => team is CsTeam.Terrorist or CsTeam.CounterTerrorist;

    public static bool IsEnemy(CCSPlayerController a, CCSPlayerController b, bool ffa)
    {
        if (!IsValidPlayer(a) || !IsValidPlayer(b))
            return false;
        return IsEnemyPair(a.Slot, a.Team, b.Slot, b.Team, ffa);
    }

    internal static bool IsEnemyPair(int slot, CsTeam team, int otherSlot, CsTeam otherTeam, bool ffa)
        => slot != otherSlot && IsPlayableTeam(team) && IsPlayableTeam(otherTeam) && (ffa || team != otherTeam);

    public static bool RollChance(Random rng, float chance)
    {
        if (chance >= 100f) return true;
        if (chance <= 0f) return false;
        return rng.NextDouble() * 100.0 <= chance;
    }

    public static int RollInclusive(Random rng, int min, int max)
    {
        if (max <= min) return min;
        return rng.Next(min, max + 1);
    }

    // Refresh on the same player lifetime as the buff, including early cancellation.
    internal static void FollowFx(ISkillServices services, CCSPlayerController player, SkillFx style, float duration)
    {
        int slot = player.Slot;
        ulong steam = player.SteamID;
        bool bot = player.IsBot;
        float start = Server.CurrentTime;
        string tag = "visual_" + style;
        float interval = style == SkillFx.Haste ? .32f : .65f;
        Vector? last = null;
        services.State.CancelPlayerTimers(player, tag);
        void Pulse()
        {
            var live = Utilities.GetPlayerFromSlot(slot);
            float age = Server.CurrentTime - start;
            if (!IsAlive(live) || live!.IsBot != bot || (!bot && live.SteamID != steam) ||
                (duration > 0 && age >= duration) || age < 0 ||
                (style == SkillFx.Lift && !services.State.GetCustomData<bool>(live, SkillStateKeys.ArchmageFlying)))
            {
                services.State.CancelPlayerTimersBySlot(slot, tag);
                return;
            }
            if (style == SkillFx.Frozen && !services.State.GetCustomData<bool>(live, SkillStateKeys.IsFrozen))
            {
                services.State.CancelPlayerTimersBySlot(slot, tag);
                return;
            }
            if (style == SkillFx.Guard && !services.State.IsGodMode(live)) return;
            if (CloneOrigin(live) is not { } pos || live.PlayerPawn.Value?.Render.A < 100) return;
            if (style == SkillFx.Haste && last != null && SwapPositionPrimitive.DistSq(last, pos) < 225) return;
            last = pos;
            services.Effects.PlaySkillFx(style, pos, age < interval ? live : null, timing: new(duration, age, interval));
        }
        services.State.SchedulePlayerTimer(player, interval, Pulse, repeat: true, tag: tag);
        Pulse();
    }

    internal static void ImmunityFeedback(ISkillServices services, CCSPlayerController target, string message)
    {
        services.Effects.PrintChat(target, message);
        if (CloneOrigin(target) is { } point) services.Effects.PlaySkillFx(SkillFx.Immune, point, target);
    }

    public static bool IsUltimateImmune(ISkillServices services, CCSPlayerController target)
    {
        return IsValidPlayer(target)
            && services.State.IsUltimateImmune(target.Slot);
    }

    /// <summary>
    /// Default value for <c>respect_immunity</c>: true for active ultimate/ability triggers,
    /// false for passive spawns and on-hit/on-kill procs to preserve existing race balance.
    /// </summary>
    public static bool DefaultRespectImmunity(SkillTrigger trigger)
        => trigger is SkillTrigger.PlayerUltimate or SkillTrigger.PlayerAbility;

    /// <summary>
    /// Resolves whether an action should honor Ultimate Immunity, using the explicit
    /// <c>respect_immunity</c> param when present or falling back to <see cref="DefaultRespectImmunity"/>.
    /// </summary>
    public static bool ShouldRespectImmunity(SkillTrigger trigger, SkillActionConfig action)
        => action.GetBool("respect_immunity", DefaultRespectImmunity(trigger));

    public static bool ShouldRespectImmunity(SkillContext ctx, SkillActionConfig action)
        => ShouldRespectImmunity(ctx.Trigger, action);

    /// <summary>
    /// Pure decision helper used by CC and aura primitives to determine whether Ultimate Immunity
    /// blocks an effect on a target (never blocks self-targeted or beneficial effects).
    /// </summary>
    public static bool ShouldBlockByUltimateImmunity(
        bool respectImmunity,
        bool targetIsUltimateImmune,
        bool targetIsSelf,
        bool isBeneficialEffect = false)
        => respectImmunity && targetIsUltimateImmune && !targetIsSelf && !isBeneficialEffect;

    // --- Weapon Classification & Filtering ---

    // Checks whether actualWeapon satisfies an allow-list, normalizing names, treating all
    // knife/bayonet variants as interchangeable, and tolerating omitted "weapon_" prefixes.
    public static bool MatchesWeaponFilter(IWeaponService weapons, IReadOnlyList<string> allowedWeapons, string actualWeapon)
    {
        if (allowedWeapons.Count == 0)
            return true;

        if (string.IsNullOrWhiteSpace(actualWeapon))
            return false;

        string normalizedActual = weapons.NormalizeWeaponName(actualWeapon).ToLowerInvariant();
        bool actualIsKnife = IsKnifeWeapon(normalizedActual);

        foreach (var filter in allowedWeapons)
        {
            if (string.IsNullOrWhiteSpace(filter))
                continue;

            string normalizedFilter = weapons.NormalizeWeaponName(filter).ToLowerInvariant();
            if (actualIsKnife && IsKnifeWeapon(normalizedFilter))
                return true;

            if (string.Equals(normalizedActual, normalizedFilter, StringComparison.OrdinalIgnoreCase))
                return true;

            // Also match stripped "weapon_" prefix
            string shortActual = normalizedActual.StartsWith("weapon_") ? normalizedActual[7..] : normalizedActual;
            string shortFilter = normalizedFilter.StartsWith("weapon_") ? normalizedFilter[7..] : normalizedFilter;
            if (string.Equals(shortActual, shortFilter, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static void TrackDebuff(IPlayerStateManager state, CCSPlayerController player, string key)
    {
        const string id = "wcs2.cleanse_guards";
        var keys = state.GetCustomData<HashSet<string>>(player, id) ?? new(StringComparer.OrdinalIgnoreCase);
        keys.Add(key);
        state.SetCustomData(player, id, keys);
    }

    public static bool IsKnifeWeapon(string weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName))
            return false;

        string w = weaponName.ToLowerInvariant();
        return w.Contains("knife") || w.Contains("bayonet") || w == "weapon_melee" || w == "melee";
    }

    public static bool IsFireGrenade(string weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName))
            return false;

        string w = weaponName.ToLowerInvariant();
        return w is "weapon_molotov" or "weapon_incgrenade" or "molotov" or "incgrenade";
    }

    // --- Config Parsing & Message Formatting ---

    // Resolves an RGBA color from a JSON array parameter first, then scalar r/g/b/a keys,
    // falling back to the caller-provided default.
    public static Color ReadColor(SkillActionConfig action, string arrayKey, Color fallback)
    {
        if (action.Params.TryGetValue(arrayKey, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            var vals = new List<int>(4);
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Number)
                    vals.Add(Math.Clamp(item.GetInt32(), 0, 255));
            }
            if (vals.Count >= 3)
            {
                int a = vals.Count >= 4 ? vals[3] : 255;
                return Color.FromArgb(a, vals[0], vals[1], vals[2]);
            }
        }

        bool hasR = action.Params.ContainsKey("r") || action.LevelValues.ContainsKey("r");
        bool hasG = action.Params.ContainsKey("g") || action.LevelValues.ContainsKey("g");
        bool hasB = action.Params.ContainsKey("b") || action.LevelValues.ContainsKey("b");
        if (hasR || hasG || hasB)
        {
            int r = Math.Clamp(action.GetLevelInt("r", 1, fallback.R), 0, 255);
            int g = Math.Clamp(action.GetLevelInt("g", 1, fallback.G), 0, 255);
            int b = Math.Clamp(action.GetLevelInt("b", 1, fallback.B), 0, 255);
            int a = Math.Clamp(action.GetLevelInt("a", 1, fallback.A), 0, 255);
            return Color.FromArgb(a, r, g, b);
        }

        return fallback;
    }

    public static string FormatMessage(
        string template,
        SkillContext ctx,
        string? value = null,
        string? extra = null,
        string? pct = null,
        string? amount = null,
        string? damage = null,
        string? heal = null,
        string? duration = null,
        string? chance = null,
        string? count = null,
        string? victimName = null)
    {
        if (string.IsNullOrEmpty(template))
            return string.Empty;
        if (!template.Contains('{'))
            return template;

        string ownerName = IsValidPlayer(ctx.Owner) ? ctx.Owner.PlayerName : string.Empty;
        string attackerName = IsValidPlayer(ctx.Attacker) ? ctx.Attacker!.PlayerName : ownerName;
        string resolvedVictim = victimName ?? (IsValidPlayer(ctx.Victim) ? ctx.Victim!.PlayerName : string.Empty);

        return FormatMessageNames(
            template,
            ownerName,
            attackerName,
            resolvedVictim,
            value: value,
            extra: extra,
            pct: pct,
            amount: amount,
            damage: damage,
            heal: heal,
            duration: duration,
            chance: chance,
            count: count);
    }

    // Substitutes standard message placeholders ({value}, {pct}, {amount}, {damage}, {owner}, etc.),
    // cascading unset numeric tokens to a single primary value so templates stay flexible.
    public static string FormatMessageNames(
        string template,
        string ownerName,
        string? attackerName = null,
        string? victimName = null,
        string? value = null,
        string? extra = null,
        string? pct = null,
        string? amount = null,
        string? damage = null,
        string? heal = null,
        string? duration = null,
        string? chance = null,
        string? count = null)
    {
        if (string.IsNullOrEmpty(template))
            return string.Empty;
        if (!template.Contains('{'))
            return template;

        string resolvedOwner = ownerName ?? string.Empty;
        string resolvedAttacker = attackerName ?? resolvedOwner;
        string resolvedVictim = victimName ?? string.Empty;
        string primary = value ?? amount ?? damage ?? heal ?? pct ?? duration ?? chance ?? count ?? string.Empty;

        return template
            .Replace("{value}", value ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{extra}", extra ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{pct}", pct ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{amount}", amount ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{damage}", damage ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{heal}", heal ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{duration}", duration ?? extra ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{chance}", chance ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{count}", count ?? primary, StringComparison.OrdinalIgnoreCase)
            .Replace("{owner}", resolvedOwner, StringComparison.OrdinalIgnoreCase)
            .Replace("{attacker}", resolvedAttacker, StringComparison.OrdinalIgnoreCase)
            .Replace("{victim}", resolvedVictim, StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasKey(SkillActionConfig action, string key)
        => action.LevelValues.ContainsKey(key) || action.Params.ContainsKey(key);

    // --- Target & Inventory Resolution ---

    public static List<CCSPlayerController> ResolveTargets(SkillContext ctx, string targetSelector, float radius = 300f)
        => ResolveTargets(ctx.Services, ctx.Owner, targetSelector, radius, ctx);

    // Expands group target selectors ("nearby_teammates", "all_teammates", "nearby_enemies", "all")
    // with FFA-aware team filtering, or delegates single-target selectors to SkillContext.
    public static List<CCSPlayerController> ResolveTargets(
        ISkillServices services,
        CCSPlayerController owner,
        string targetSelector,
        float radius = 300f,
        SkillContext? ctx = null)
    {
        var result = new List<CCSPlayerController>();
        string sel = string.IsNullOrWhiteSpace(targetSelector) ? "self" : targetSelector.Trim().ToLowerInvariant();

        switch (sel)
        {
            case "nearby_teammates":
            case "nearby_allies":
            {
                if (!IsAlive(owner) || !IsPlayableTeam(owner.Team))
                    return result;
                var origin = CloneOrigin(owner);
                if (origin == null)
                    return result;
                var mates = services.Combat.GetPlayersInRadius(origin, MathF.Max(1f, radius), teamFilter: owner.Team, exclude: owner, aliveOnly: true);
                foreach (var m in mates)
                {
                    if (IsAlive(m) && m.Slot != owner.Slot)
                        result.Add(m);
                }
                return result;
            }

            case "all_teammates":
            case "all_allies":
            {
                if (!IsValidPlayer(owner) || !IsPlayableTeam(owner.Team))
                    return result;
                foreach (var m in services.Sessions.GetAlivePlayers(owner.Team))
                {
                    if (IsAlive(m) && m.Slot != owner.Slot)
                        result.Add(m);
                }
                return result;
            }

            case "nearby_enemies":
            {
                if (!IsValidPlayer(owner))
                    return result;
                var origin = CloneOrigin(owner);
                if (origin == null)
                    return result;
                bool ffa = services.Config.FfaEnabled || services.Sessions.IsFriendlyFireAllowed();
                CsTeam? enemyTeam = ffa ? null : GetEnemyTeam(owner.Team);
                if (!ffa && enemyTeam == null)
                    return result;
                foreach (var e in services.Combat.GetPlayersInRadius(origin, MathF.Max(1f, radius), teamFilter: enemyTeam, exclude: owner, aliveOnly: true))
                {
                    if (IsAlive(e) && e.Slot != owner.Slot)
                        result.Add(e);
                }
                return result;
            }

            case "all":
            {
                foreach (var p in services.Sessions.GetAlivePlayers(null))
                {
                    if (IsAlive(p))
                        result.Add(p);
                }
                return result;
            }

            default:
            {
                var single = ctx != null ? ctx.ResolveSingleTarget(sel) : owner;
                if (IsAlive(single))
                    result.Add(single!);
                return result;
            }
        }
    }

    // Scans the player's live weapon handles, grouping knife variants and molotov/incendiary equivalents.
    public static bool PlayerHasWeapon(CCSPlayerController player, IWeaponService weapons, string weaponName)
    {
        var pawn = GetAlivePawn(player);
        var myWeapons = pawn?.WeaponServices?.MyWeapons;
        if (myWeapons == null)
            return false;

        string targetNorm = weapons.NormalizeWeaponName(weaponName).ToLowerInvariant();
        bool targetIsKnife = IsKnifeWeapon(targetNorm);
        bool targetIsFireNade = IsFireGrenade(targetNorm);

        foreach (var handle in myWeapons)
        {
            var wep = handle.Value;
            if (wep is not { IsValid: true })
                continue;

            string actual = weapons.NormalizeWeaponName(wep.DesignerName).ToLowerInvariant();
            if (targetIsKnife && IsKnifeWeapon(actual))
                return true;
            if (targetIsFireNade && IsFireGrenade(actual))
                return true;
            if (string.Equals(actual, targetNorm, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
