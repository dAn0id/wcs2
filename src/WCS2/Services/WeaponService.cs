using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using WCS2.Core;
using WCS2.Skills;

namespace WCS2.Services;

/// <summary>
/// Manages weapon name normalization (including legacy CS:S/WCS aliases), slot-aware stripping
/// and dropping, per-player weapon restrictions, ammo updates, and loadout snapshots.
/// </summary>
public sealed class WeaponService : IWeaponService
{
    internal sealed class RestrictionRule
    {
        public bool RestrictAllExceptAllowed { get; set; }
        public HashSet<string> Allowed { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Blocked { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    // Maps legacy CS:S weapon names and grenade projectile entities to canonical CS2 weapon_* designer names.
    private static readonly Dictionary<string, string> LegacyWeaponAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["scout"] = "weapon_ssg08",
        ["weapon_scout"] = "weapon_ssg08",
        ["sg552"] = "weapon_sg556",
        ["weapon_sg552"] = "weapon_sg556",
        ["m3"] = "weapon_nova",
        ["weapon_m3"] = "weapon_nova",
        ["tmp"] = "weapon_mp9",
        ["weapon_tmp"] = "weapon_mp9",
        ["galil"] = "weapon_galilar",
        ["weapon_galil"] = "weapon_galilar",
        ["mp5navy"] = "weapon_mp5sd",
        ["weapon_mp5navy"] = "weapon_mp5sd",
        ["p228"] = "weapon_p250",
        ["weapon_p228"] = "weapon_p250",
        ["usp"] = "weapon_usp_silencer",
        ["weapon_usp"] = "weapon_usp_silencer",
        ["m4a1_silencer"] = "weapon_m4a1_silencer",
        ["knife_t"] = "weapon_knife",
        ["weapon_knife_t"] = "weapon_knife",
        ["hegrenade_projectile"] = "weapon_hegrenade",
        ["weapon_hegrenade_projectile"] = "weapon_hegrenade",
        ["flashbang_projectile"] = "weapon_flashbang",
        ["weapon_flashbang_projectile"] = "weapon_flashbang",
        ["smokegrenade_projectile"] = "weapon_smokegrenade",
        ["weapon_smokegrenade_projectile"] = "weapon_smokegrenade",
        ["molotov_projectile"] = "weapon_molotov",
        ["weapon_molotov_projectile"] = "weapon_molotov",
        ["inferno"] = "weapon_molotov"
    };

    private static readonly HashSet<string> SecondaryWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_glock", "weapon_usp_silencer", "weapon_hkp2000", "weapon_p250",
        "weapon_fiveseven", "weapon_tec9", "weapon_cz75a", "weapon_deagle",
        "weapon_revolver", "weapon_elite"
    };

    private static readonly HashSet<string> UtilityAndKnife = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_knife", "weapon_knife_t", "weapon_c4", "weapon_hegrenade",
        "weapon_flashbang", "weapon_smokegrenade", "weapon_molotov",
        "weapon_incgrenade", "weapon_decoy", "weapon_taser", "weapon_healthshot"
    };

    private readonly Dictionary<int, RestrictionRule> _rules = new();

    // --- Classification & Name Normalization ---

    public static bool IsKnifeName(string? weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName)) return false;
        return weaponName.Contains("knife", StringComparison.OrdinalIgnoreCase)
            || weaponName.Contains("bayonet", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsPrimaryWeapon(string normalizedName)
    {
        if (string.IsNullOrEmpty(normalizedName)) return false;
        if (normalizedName.StartsWith("item_", StringComparison.OrdinalIgnoreCase)) return false;
        if (IsKnifeName(normalizedName)) return false;
        return !SecondaryWeapons.Contains(normalizedName) && !UtilityAndKnife.Contains(normalizedName);
    }

    internal static bool IsSecondaryWeapon(string normalizedName)
        => SecondaryWeapons.Contains(normalizedName);

    // Collapses all knife/bayonet skin variants under "weapon_knife" so restriction rules match uniformly.
    internal static string NormalizeRuleKey(string weaponName)
    {
        var norm = weaponName;
        if (IsKnifeName(norm)) return "weapon_knife";
        return norm;
    }

    public string NormalizeWeaponName(string weaponName) => NormalizeName(weaponName);

    internal static string NormalizeName(string? weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName)) return string.Empty;
        var clean = weaponName.Trim().ToLowerInvariant();
        if (LegacyWeaponAliases.TryGetValue(clean, out var mapped))
            return mapped;
        if (!clean.StartsWith("weapon_") && !clean.StartsWith("item_"))
            clean = "weapon_" + clean;
        return LegacyWeaponAliases.TryGetValue(clean, out var mapped2) ? mapped2 : clean;
    }

    // --- Granting, Stripping & Dropping Weapons ---

    public void GiveWeapon(CCSPlayerController player, string weaponName, bool keepActiveWeapon = false)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        ExecuteGive(player.Slot, weaponName, name =>
        {
            if (keepActiveWeapon && pawn.WeaponServices is { } weapons &&
                weapons.ActiveWeapon.Value is { IsValid: true })
            {
                var csWeapons = weapons.As<CCSPlayer_WeaponServices>();
                WithoutAutoDeploy(ref csWeapons.DisableAutoDeploy, () => player.GiveNamedItem(name));
                return;
            }
            player.GiveNamedItem(name);
        });
    }

    // Suppress only the grant itself. A delayed switch back could interrupt planting or user input.
    internal static void WithoutAutoDeploy(ref bool disabled, Action grant)
    {
        bool previous = disabled;
        disabled = true;
        try { grant(); }
        finally { disabled = previous; }
    }

    // Grants only the normalized, restriction-approved name; returns whether
    // anything was given so callers/tests can distinguish a blocked give.
    internal bool ExecuteGive(int slot, string weaponName, Action<string> give)
    {
        if (PlanGive(slot, weaponName) is not { } normalized) return false;
        give(normalized);
        return true;
    }

    // Designer names of the carried weapons; null marks an invalid/missing handle,
    // which every planner below skips exactly like the native loops did.
    private static List<string?> InventoryNames(CCSPlayerPawn pawn)
        => MapDesignerNames(pawn.WeaponServices!.MyWeapons.Select(h => h?.Value),
            w => w.IsValid, w => w.DesignerName);

    // Maps carried weapon entities to designer names, keeping positions aligned
    // with the handle list; missing/invalid entities become null for the planners.
    internal static List<string?> MapDesignerNames<T>(
        IEnumerable<T?> items, Func<T, bool> isValid, Func<T, string?> designerName)
        where T : class
    {
        var names = new List<string?>();
        foreach (var item in items)
            names.Add(item != null && isValid(item) ? designerName(item) : null);
        return names;
    }

    public void StripWeapons(CCSPlayerController player, bool keepKnife = true, bool keepC4 = true)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        ExecuteStripWeapons(InventoryNames(pawn), keepKnife, keepC4,
            player.RemoveWeapons,
            name => player.RemoveItemByDesignerName(name),
            () => InventoryNames(pawn),
            name => player.GiveNamedItem(name));
    }

    // Strip orchestration: a full RemoveWeapons short-circuits the re-grant
    // check (knife/C4 were not meant to survive), otherwise knife and C4 are
    // re-granted only when the post-strip inventory actually lost them.
    // Remove via RemoveItemByDesignerName so weapons detach synchronously
    // from MyWeapons before same-frame GiveNamedItem.
    internal static void ExecuteStripWeapons(
        IReadOnlyList<string?> designerNames, bool keepKnife, bool keepC4,
        Action removeAll, Action<string> removeByName,
        Func<IReadOnlyList<string?>> namesAfter, Action<string> give)
    {
        var plan = PlanStrip(designerNames, keepKnife, keepC4);
        if (ExecuteStrip(plan, removeAll, removeByName))
            return;

        var after = namesAfter();
        var regrant = PlanRegrant(keepKnife, HasKnife(after), keepC4, plan.HadC4, HasC4(after));
        if (regrant.Knife)
            give("weapon_knife");
        if (regrant.C4)
            give("weapon_c4");
    }

    public void StripSlotWeapons(CCSPlayerController player, bool stripPrimary, bool stripSecondary)
    {
        if (!stripPrimary && !stripSecondary) return;
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        ExecuteStripSlots(InventoryNames(pawn), stripPrimary, stripSecondary,
            name => player.RemoveItemByDesignerName(name));
    }

    internal static int ExecuteStripSlots(
        IReadOnlyList<string?> designerNames, bool stripPrimary, bool stripSecondary,
        Action<string> removeByName)
    {
        var remove = PlanStripSlots(designerNames, stripPrimary, stripSecondary);
        foreach (var rawName in remove)
            removeByName(rawName);
        return remove.Count;
    }

    public void DropWeapon(CCSPlayerController player, bool primaryOnly = false)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        ExecuteDropWeapon(primaryOnly,
            inventory: () =>
            {
                if (pawn.WeaponServices?.MyWeapons == null) return null;
                var handles = pawn.WeaponServices.MyWeapons.ToList();
                var names = MapDesignerNames(
                    handles.Select(h => h?.Value), w => w.IsValid, w => w.DesignerName);
                return (names,
                    EquipNeeded: index => handles[index] != null &&
                        pawn.WeaponServices.ActiveWeapon.Raw != handles[index]!.Raw,
                    Equip: index => pawn.WeaponServices.ActiveWeapon.Raw = handles[index]!.Raw);
            },
            drop: player.DropActiveWeapon);
    }

    // Drop routing: a plain drop never reads the inventory, a primary-only
    // drop without weapon services or without a primary drops nothing.
    internal static bool ExecuteDropWeapon(bool primaryOnly,
        Func<(IReadOnlyList<string?> Names, Func<int, bool> EquipNeeded, Action<int> Equip)?> inventory,
        Action drop)
    {
        if (!primaryOnly)
        {
            drop();
            return true;
        }
        if (inventory() is not { } inv) return false;
        int index = PrimaryWeaponIndex(inv.Names);
        return ExecuteDropPrimary(index,
            equipPrimary: index >= 0 && inv.EquipNeeded(index),
            equip: () => inv.Equip(index), drop);
    }

    // Primary-only drop: without a primary nothing drops (the active knife or
    // pistol must stay), and a non-active primary is equipped first so it
    // actually drops to the ground instead of vanishing.
    internal static bool ExecuteDropPrimary(int primaryIndex, bool equipPrimary,
        Action equip, Action drop)
    {
        if (primaryIndex < 0) return false;
        if (equipPrimary) equip();
        drop();
        return true;
    }

    // --- Per-Player Weapon Restrictions ---

    public void RestrictAllExcept(CCSPlayerController player, IEnumerable<string> allowedWeapons)
    {
        if (!player.IsValid) return;
        EnforceRestrictionsOnInventory(player, RestrictAllExceptBySlot(player.Slot, allowedWeapons));
    }

    internal RestrictionRule RestrictAllExceptBySlot(int slot, IEnumerable<string> allowedWeapons)
    {
        var rule = new RestrictionRule { RestrictAllExceptAllowed = true };
        foreach (var w in allowedWeapons)
        {
            var norm = NormalizeRuleKey(NormalizeName(w));
            if (!string.IsNullOrEmpty(norm))
                rule.Allowed.Add(norm);
        }
        // Always allow C4 so bomb gameplay never breaks
        rule.Allowed.Add("weapon_c4");
        _rules[slot] = rule;
        return rule;
    }

    public void RestrictWeapons(CCSPlayerController player, IEnumerable<string> restrictedWeapons)
    {
        if (!player.IsValid) return;
        EnforceRestrictionsOnInventory(player, RestrictWeaponsBySlot(player.Slot, restrictedWeapons));
    }

    internal RestrictionRule RestrictWeaponsBySlot(int slot, IEnumerable<string> restrictedWeapons)
    {
        if (!_rules.TryGetValue(slot, out var rule))
        {
            rule = new RestrictionRule();
            _rules[slot] = rule;
        }
        foreach (var w in restrictedWeapons)
        {
            var norm = NormalizeRuleKey(NormalizeName(w));
            if (!string.IsNullOrEmpty(norm))
            {
                rule.Blocked.Add(norm);
                rule.Allowed.Remove(norm);
            }
        }
        return rule;
    }

    public void UnrestrictWeapon(CCSPlayerController player, string weaponName)
    {
        if (!player.IsValid) return;
        UnrestrictWeaponBySlot(player.Slot, weaponName);
    }

    internal bool UnrestrictWeaponBySlot(int slot, string weaponName)
    {
        if (!_rules.TryGetValue(slot, out var rule)) return false;
        var norm = NormalizeRuleKey(NormalizeName(weaponName));
        if (string.IsNullOrEmpty(norm)) return false;
        rule.Blocked.Remove(norm);
        if (rule.RestrictAllExceptAllowed)
            rule.Allowed.Add(norm);
        return true;
    }

    public void ClearRestrictions(CCSPlayerController player)
    {
        if (player == null || !player.IsValid) return;
        _rules.Remove(player.Slot);
    }

    public void ClearRestrictionsBySlot(int slot) => _rules.Remove(slot);

    public void ClearAllRestrictions() => _rules.Clear();

    public bool HasAnyRestrictions => _rules.Count > 0;

    public bool HasRestrictions(int slot) => _rules.ContainsKey(slot);

    public bool IsWeaponAllowed(CCSPlayerController player, string weaponName)
    {
        if (player == null || !player.IsValid) return true;
        return IsWeaponAllowedBySlot(player.Slot, weaponName);
    }

    internal bool IsWeaponAllowedBySlot(int slot, string? weaponName)
        => IsAllowedByRule(_rules.GetValueOrDefault(slot), weaponName);

    internal static bool IsAllowedByRule(RestrictionRule? rule, string? weaponName)
    {
        if (rule == null) return true;

        var norm = NormalizeRuleKey(NormalizeName(weaponName));
        if (string.IsNullOrEmpty(norm)) return true;
        if (norm.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase)) return true;

        if (rule.Blocked.Contains(norm))
            return false;

        // Allow non-weapon gear (item_kevlar, item_assaultsuit, item_defuser, etc.)
        // under RestrictAllExcept unless explicitly listed in rule.Blocked.
        if (norm.StartsWith("item_", StringComparison.OrdinalIgnoreCase))
            return true;

        if (rule.RestrictAllExceptAllowed)
            return rule.Allowed.Contains(norm);

        return true;
    }

    private void EnforceRestrictionsOnInventory(CCSPlayerController player, RestrictionRule rule)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        ExecuteEnforceRestrictions(InventoryNames(pawn), rule,
            name => player.RemoveItemByDesignerName(name));
    }

    // Removes exactly the carried weapons the rule disallows, in inventory
    // order, and reports how many were taken.
    internal static int ExecuteEnforceRestrictions(
        IReadOnlyList<string?> designerNames, RestrictionRule rule, Action<string> removeByName)
    {
        var disallowed = PlanDisallowed(designerNames, rule);
        foreach (var rawName in disallowed)
            removeByName(rawName);
        return disallowed.Count;
    }

    // --- Ammo Manipulation & Loadout Snapshots ---

    public void SetClipAndAmmo(CCSPlayerController player, string slotOrWeapon, int? clip = null, int? reserve = null)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        var handles = pawn.WeaponServices.MyWeapons.ToList();
        ExecuteSetClipAndAmmo(
            names: () => MapDesignerNames(
                handles.Select(h => h?.Value), w => w.IsValid, w => w.DesignerName),
            slotOrWeapon, clip, reserve,
            index => ResolveAmmoTarget(index,
                active: () => pawn.WeaponServices.ActiveWeapon?.Value,
                at: i => handles[i]?.Value,
                isValid: target => target.IsValid,
                setters: target => (
                    value =>
                    {
                        target.Clip1 = value;
                        Utilities.SetStateChanged(target, "CBasePlayerWeapon", "m_iClip1");
                    },
                    value =>
                    {
                        target.ReserveAmmo[0] = value;
                        Utilities.SetStateChanged(target, "CBasePlayerWeapon", "m_pReserveAmmo");
                    })));
    }

    // Ammo target resolution: a null index means the active weapon, any
    // other index the carried weapon at that position; a missing or invalid
    // target yields no setters, so nothing is written.
    internal static (Action<int> SetClip, Action<int> SetReserve)? ResolveAmmoTarget<T>(
        int? index, Func<T?> active, Func<int, T?> at, Func<T, bool> isValid,
        Func<T, (Action<int> SetClip, Action<int> SetReserve)> setters)
        where T : class
    {
        var target = index == null ? active() : at(index.Value);
        return target != null && isValid(target) ? setters(target) : null;
    }

    // Target resolution + clamped ammo application. targetAt receives null
    // for the active weapon or the inventory index of the matched weapon and
    // returns its clip/reserve setters, or null when that weapon is gone or
    // invalid — then nothing is written.
    internal static bool ExecuteSetClipAndAmmo(
        IReadOnlyList<string?> designerNames, string slotOrWeapon, int? clip, int? reserve,
        Func<int?, (Action<int> SetClip, Action<int> SetReserve)?> targetAt) =>
        ExecuteSetClipAndAmmo(() => designerNames, slotOrWeapon, clip, reserve, targetAt);

    // The inventory names are only read for slot/name targets; the active
    // weapon resolves without touching the carried-weapon list.
    internal static bool ExecuteSetClipAndAmmo(
        Func<IReadOnlyList<string?>> names, string slotOrWeapon, int? clip, int? reserve,
        Func<int?, (Action<int> SetClip, Action<int> SetReserve)?> targetAt)
    {
        int? index;
        if (IsActiveSlotKey(slotOrWeapon))
        {
            index = null;
        }
        else
        {
            int matched = ClipTargetIndex(names(), slotOrWeapon);
            if (matched < 0) return false;
            index = matched;
        }

        if (targetAt(index) is not { } setters) return false;
        ApplyAmmoUpdate(PlanAmmoUpdate(clip, reserve), setters.SetClip, setters.SetReserve);
        return true;
    }

    /// <summary>
    /// Computes the scaled magazine size for a weapon's base clip (e.g. +50% via <c>multiplier = 1.5</c>).
    /// Pure helper for unit tests and consistent scaling across buy/spawn and reload completion.
    /// </summary>
    public static int ResolveExtendedClip(int baseMaxClip, float multiplier)
    {
        if (baseMaxClip <= 0) return 0;
        if (!float.IsFinite(multiplier) || multiplier <= 1.0f) return baseMaxClip;
        return Math.Clamp((int)Math.Round(baseMaxClip * multiplier, MidpointRounding.AwayFromZero), 1, 250);
    }

    /// <summary>
    /// CS2 manages spare magazines separately. Only extend a full clip, even on the last reload.
    /// </summary>
    public static int ExtendFullClip(int currentClip, int baseMaxClip, float multiplier)
        => currentClip == baseMaxClip
            ? Math.Max(currentClip, ResolveExtendedClip(baseMaxClip, multiplier))
            : currentClip;

    // Only repair a jump to the native limit (or one below if clamped before firing).
    // Never replenish a normally depleted clip or subtract a shot twice.
    public static int ReconcileExtendedClip(int previous, int observed, int capacity, int shots)
    {
        if (shots <= 0 || capacity <= 0 || previous <= capacity ||
            observed < capacity - 1 || observed > capacity)
            return observed;

        return Math.Max(observed, previous - shots);
    }

    /// <summary>
    /// Pure gate detecting when a reload just finished on a weapon whose magazine should be boosted
    /// (clip jumped upward from <paramref name="previousClip"/> to <paramref name="baseMaxClip"/>).
    /// </summary>
    public static bool ShouldApplyReloadClipBoost(int previousClip, int currentClip, int baseMaxClip, float multiplier)
        => float.IsFinite(multiplier)
           && multiplier > 1.001f
           && baseMaxClip > 0
           && previousClip >= 0
           && currentClip > previousClip
           && currentClip == baseMaxClip;

    /// <summary>
    /// Pure per-handle tick gate: boosts an unseen weapon handle once if it starts at full base capacity,
    /// and for already-tracked handles only boosts on an actual reload completion (never on weapon switch-back).
    /// </summary>
    public static bool ShouldBoostActiveWeapon(
        bool hasTrackedHandle,
        int previousClipForHandle,
        int currentClip,
        int baseMaxClip,
        float multiplier,
        int previousReserve = -1,
        int currentReserve = -1,
        bool reloading = false)
    {
        if (reloading || !float.IsFinite(multiplier) || multiplier <= 1.001f || baseMaxClip <= 0)
            return false;

        if (!hasTrackedHandle)
            return currentClip == baseMaxClip;

        // A tactical magazine swap can leave the same or fewer rounds than before.
        // Reading the reserve distinguishes it from shooting down to base capacity.
        if (currentClip == baseMaxClip && currentReserve >= 0 && currentReserve < previousReserve)
            return true;

        return ShouldApplyReloadClipBoost(previousClipForHandle, currentClip, baseMaxClip, multiplier);
    }

    /// <summary>Returns the weapon's unmodified base magazine capacity from its CS2 VData.</summary>
    internal static int GetBaseMaxClip(CBasePlayerWeapon? weapon)
    {
        if (weapon == null || !weapon.IsValid) return 0;
        return ResolveBaseMaxClip(
            () => weapon.As<CCSWeaponBase>()?.VData?.MaxClip1 ?? 0);
    }

    // VData can be unavailable for some entities; any read failure means "unknown".
    internal static int ResolveBaseMaxClip(Func<int> readVDataClip)
    {
        try
        {
            int vdataClip = readVDataClip();
            return vdataClip > 0 ? vdataClip : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Applies a relative magazine size multiplier (e.g. 1.5 = +50%) to matching carried firearms
    /// (<c>primary</c>, <c>secondary</c>, <c>both</c>/<c>all</c>, <c>active</c>, or a specific <c>weapon_*</c>).
    /// </summary>
    public void ApplyClipMultiplier(CCSPlayerController player, string slotOrWeapon, float multiplier)
    {
        if (!IsClipMultiplierActive(multiplier)) return;
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn) || pawn.WeaponServices == null) return;

        ExecuteApplyClipMultiplier(slotOrWeapon, multiplier,
            boostActive: () => BoostWeaponClip(pawn.WeaponServices.ActiveWeapon?.Value, multiplier),
            inventory: () =>
            {
                if (pawn.WeaponServices.MyWeapons == null) return null;
                var handles = pawn.WeaponServices.MyWeapons.ToList();
                var names = MapDesignerNames(
                    handles.Select(h => h?.Value), w => w.IsValid, w => w.DesignerName);
                return (names,
                    BoostAt: (Action<int>)(index =>
                        BoostWeaponClip(handles[index]?.Value, multiplier)));
            });
    }

    // Clip-multiplier routing: an inactive multiplier boosts nothing, the
    // active slot boosts only the active weapon without reading the
    // inventory, and a missing inventory boosts nothing.
    internal static int ExecuteApplyClipMultiplier(string? slotOrWeapon, float multiplier,
        Action boostActive,
        Func<(IReadOnlyList<string?> Names, Action<int> BoostAt)?> inventory)
    {
        if (!IsClipMultiplierActive(multiplier)) return 0;
        if (IsActiveSlotKey(slotOrWeapon ?? "both"))
        {
            boostActive();
            return 1;
        }
        return inventory() is { } inv
            ? ExecuteClipMultiplier(inv.Names, slotOrWeapon, multiplier, inv.BoostAt)
            : 0;
    }

    // Boosts exactly the carried firearms matching the slot keyword or weapon
    // name; an inactive multiplier (<= 1, NaN, infinite) boosts nothing.
    internal static int ExecuteClipMultiplier(
        IReadOnlyList<string?> designerNames, string? slotOrWeapon, float multiplier,
        Action<int> boostAt)
    {
        if (!IsClipMultiplierActive(multiplier)) return 0;
        var indices = ClipMultiplierIndices(designerNames, slotOrWeapon);
        foreach (int index in indices)
            boostAt(index);
        return indices.Count;
    }

    internal static void BoostWeaponClip(CBasePlayerWeapon? weapon, float multiplier) =>
        ExecuteBoostWeaponClip(weapon != null && weapon.IsValid,
            clip: () => weapon!.Clip1,
            baseMaxClip: () => GetBaseMaxClip(weapon),
            multiplier,
            setClip: value =>
            {
                weapon!.Clip1 = value;
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
            });

    // A missing/invalid weapon is never read (clip or VData) or written.
    internal static bool ExecuteBoostWeaponClip(bool weaponValid, Func<int> clip,
        Func<int> baseMaxClip, float multiplier, Action<int> setClip) =>
        weaponValid && ExecuteBoostClip(clip(), baseMaxClip(), multiplier, setClip);

    // Writes the boosted clip only when the magazine actually grows: a
    // partially spent clip, unknown base capacity or inactive multiplier
    // must never touch the weapon.
    internal static bool ExecuteBoostClip(int currentClip, int baseMaxClip, float multiplier,
        Action<int> setClip)
    {
        if (PlanBoostedClip(currentClip, baseMaxClip, multiplier) is not { } newClip)
            return false;
        setClip(newClip);
        return true;
    }

    public List<string> SnapshotWeapons(CCSPlayerController player)
    {
        if (!player.IsValid || player.PlayerPawn?.Value?.WeaponServices?.MyWeapons == null)
            return new List<string>();
        return SnapshotNames(MapDesignerNames(
            player.PlayerPawn.Value.WeaponServices.MyWeapons.Select(h => h?.Value),
            w => w.IsValid, w => w.DesignerName));
    }

    public void RestoreWeapons(CCSPlayerController player, IEnumerable<string> weapons)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out _)) return;
        ExecuteRestore(player.Slot, weapons,
            strip: () => StripWeapons(player, keepKnife: true, keepC4: true),
            give: name => player.GiveNamedItem(name));
    }

    // Restore always strips first (keeping knife/C4), then re-grants the
    // snapshot in order, skipping anything the current restrictions forbid.
    internal int ExecuteRestore(int slot, IEnumerable<string> weapons, Action strip, Action<string> give)
    {
        strip();
        var restore = PlanRestore(slot, weapons);
        foreach (var norm in restore)
            give(norm);
        return restore.Count;
    }

    // --- Pure inventory/restriction planning (native loops above only apply these) ---

    internal string? PlanGive(int slot, string weaponName)
    {
        var normalized = NormalizeName(weaponName);
        if (string.IsNullOrEmpty(normalized)) return null;
        return IsWeaponAllowedBySlot(slot, normalized) ? normalized : null;
    }

    internal static (bool RemoveAll, List<string> Remove, bool HadC4) PlanStrip(
        IReadOnlyList<string?> designerNames, bool keepKnife, bool keepC4)
    {
        if (!keepKnife && !keepC4)
            return (true, new List<string>(), false);

        bool hadC4 = false;
        var remove = new List<string>();
        foreach (var raw in designerNames)
        {
            if (raw == null) continue;
            var name = raw;
            if (keepC4 && name.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase))
            {
                hadC4 = true;
                continue;
            }
            if (keepKnife && IsKnifeName(name))
                continue;
            if (!string.IsNullOrEmpty(name))
                remove.Add(name);
        }
        return (false, remove, hadC4);
    }

    internal static (bool Knife, bool C4) PlanRegrant(
        bool keepKnife, bool knifePresentAfter, bool keepC4, bool hadC4, bool c4PresentAfter)
        => (keepKnife && !knifePresentAfter, keepC4 && hadC4 && !c4PresentAfter);

    internal static List<string> PlanStripSlots(
        IReadOnlyList<string?> designerNames, bool stripPrimary, bool stripSecondary)
    {
        var remove = new List<string>();
        foreach (var raw in designerNames)
        {
            if (raw == null) continue;
            var norm = NormalizeName(raw);
            if (stripPrimary && IsPrimaryWeapon(norm))
                remove.Add(raw);
            else if (stripSecondary && IsSecondaryWeapon(norm))
                remove.Add(raw);
        }
        return remove;
    }

    internal static int PrimaryWeaponIndex(IReadOnlyList<string?> designerNames)
    {
        for (int i = 0; i < designerNames.Count; i++)
        {
            if (designerNames[i] is { } name && IsPrimaryWeapon(NormalizeName(name)))
                return i;
        }
        return -1;
    }

    internal static List<string> PlanDisallowed(
        IReadOnlyList<string?> designerNames, RestrictionRule rule)
    {
        var disallowed = new List<string>();
        foreach (var raw in designerNames)
        {
            if (raw == null) continue;
            if (!IsAllowedByRule(rule, raw) && !string.IsNullOrEmpty(raw))
                disallowed.Add(raw);
        }
        return disallowed;
    }

    internal static bool IsActiveSlotKey(string slotOrWeapon)
        => slotOrWeapon.Trim().ToLowerInvariant() == "active";

    internal static int ClipTargetIndex(IReadOnlyList<string?> designerNames, string slotOrWeapon)
    {
        string key = slotOrWeapon.Trim().ToLowerInvariant();
        for (int i = 0; i < designerNames.Count; i++)
        {
            if (designerNames[i] is not { } raw) continue;
            var norm = NormalizeName(raw);
            bool match = key switch
            {
                "primary" or "1st" => IsPrimaryWeapon(norm),
                "secondary" or "2nd" => IsSecondaryWeapon(norm),
                _ => norm.Equals(NormalizeName(key), StringComparison.OrdinalIgnoreCase)
            };
            if (match) return i;
        }
        return -1;
    }

    internal static (int? Clip, int? Reserve) PlanAmmoUpdate(int? clip, int? reserve)
        => (clip.HasValue ? Math.Max(0, clip.Value) : null,
            reserve.HasValue ? Math.Max(0, reserve.Value) : null);

    internal static bool IsClipMultiplierActive(float multiplier)
        => float.IsFinite(multiplier) && multiplier > 1.001f;

    internal static List<int> ClipMultiplierIndices(
        IReadOnlyList<string?> designerNames, string? slotOrWeapon)
    {
        string key = (slotOrWeapon ?? "both").Trim().ToLowerInvariant();
        var indices = new List<int>();
        for (int i = 0; i < designerNames.Count; i++)
        {
            if (designerNames[i] is not { } raw) continue;
            string norm = NormalizeName(raw);
            bool match = key switch
            {
                "primary" or "1st" => IsPrimaryWeapon(norm),
                "secondary" or "2nd" => IsSecondaryWeapon(norm),
                "both" or "all" => IsPrimaryWeapon(norm) || IsSecondaryWeapon(norm),
                _ => norm.Equals(NormalizeName(key), StringComparison.OrdinalIgnoreCase)
            };
            if (match) indices.Add(i);
        }
        return indices;
    }

    internal static int? PlanBoostedClip(int currentClip, int baseMaxClip, float multiplier)
    {
        if (baseMaxClip <= 0) return null;
        int newClip = ExtendFullClip(currentClip, baseMaxClip, multiplier);
        return newClip > currentClip ? newClip : null;
    }

    internal static List<string> SnapshotNames(IReadOnlyList<string?> designerNames)
    {
        var list = new List<string>();
        foreach (var raw in designerNames)
        {
            if (raw == null) continue;
            var name = NormalizeName(raw);
            if (!string.IsNullOrEmpty(name) && name != "weapon_c4" && !IsKnifeName(name)
                && !name.StartsWith("item_", StringComparison.OrdinalIgnoreCase))
                list.Add(name);
        }
        return list;
    }

    internal List<string> PlanRestore(int slot, IEnumerable<string> weapons)
    {
        var restore = new List<string>();
        foreach (var w in weapons)
        {
            var norm = NormalizeName(w);
            if (string.IsNullOrEmpty(norm) || IsKnifeName(norm) || norm == "weapon_c4"
                || norm.StartsWith("item_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsWeaponAllowedBySlot(slot, norm))
                restore.Add(norm);
        }
        return restore;
    }

    internal static bool HasKnife(IReadOnlyList<string?> designerNames)
        => designerNames.Any(IsKnifeName);

    internal static bool HasC4(IReadOnlyList<string?> designerNames)
        => designerNames.Any(n => n != null
            && n.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase));

    // Returns true when everything was removed at once (no re-grant check follows).
    internal static bool ExecuteStrip(
        (bool RemoveAll, List<string> Remove, bool HadC4) plan,
        Action removeAll, Action<string> removeByName)
    {
        if (plan.RemoveAll)
        {
            removeAll();
            return true;
        }
        foreach (var rawName in plan.Remove)
            removeByName(rawName);
        return false;
    }

    internal static void ApplyAmmoUpdate(
        (int? Clip, int? Reserve) ammo, Action<int> setClip, Action<int> setReserve)
    {
        if (ammo.Clip.HasValue) setClip(ammo.Clip.Value);
        if (ammo.Reserve.HasValue) setReserve(ammo.Reserve.Value);
    }
}
