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
    private sealed class RestrictionRule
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

    private static bool IsPrimaryWeapon(string normalizedName)
    {
        if (string.IsNullOrEmpty(normalizedName)) return false;
        if (normalizedName.StartsWith("item_", StringComparison.OrdinalIgnoreCase)) return false;
        if (IsKnifeName(normalizedName)) return false;
        return !SecondaryWeapons.Contains(normalizedName) && !UtilityAndKnife.Contains(normalizedName);
    }

    // Collapses all knife/bayonet skin variants under "weapon_knife" so restriction rules match uniformly.
    private static string NormalizeRuleKey(string weaponName)
    {
        var norm = weaponName;
        if (IsKnifeName(norm)) return "weapon_knife";
        return norm;
    }

    public string NormalizeWeaponName(string weaponName)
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

    public void GiveWeapon(CCSPlayerController player, string weaponName)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out _)) return;
        var normalized = NormalizeWeaponName(weaponName);
        if (string.IsNullOrEmpty(normalized)) return;
        if (!IsWeaponAllowed(player, normalized)) return;
        player.GiveNamedItem(normalized);
    }

    public void StripWeapons(CCSPlayerController player, bool keepKnife = true, bool keepC4 = true)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        if (!keepKnife && !keepC4)
        {
            player.RemoveWeapons();
            return;
        }

        bool hadC4 = false;
        var toRemoveNames = new List<string>();
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            var name = w.DesignerName ?? string.Empty;
            if (keepC4 && name.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase))
            {
                hadC4 = true;
                continue;
            }
            if (keepKnife && IsKnifeName(name))
                continue;
            if (!string.IsNullOrEmpty(name))
                toRemoveNames.Add(name);
        }

        // Remove via RemoveItemByDesignerName so weapons detach synchronously from MyWeapons before same-frame GiveNamedItem
        foreach (var rawName in toRemoveNames)
        {
            player.RemoveItemByDesignerName(rawName);
        }

        // Ensure knife and C4 remain present if requested, re-granting if stripping cleared them.
        if (keepKnife)
        {
            bool hasKnife = pawn.WeaponServices.MyWeapons.Any(h =>
                h?.Value is { IsValid: true } w && IsKnifeName(w.DesignerName));
            if (!hasKnife)
                player.GiveNamedItem("weapon_knife");
        }
        if (keepC4 && hadC4)
        {
            bool hasC4 = pawn.WeaponServices.MyWeapons.Any(h =>
                h?.Value is { IsValid: true } w && w.DesignerName.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase));
            if (!hasC4)
                player.GiveNamedItem("weapon_c4");
        }
    }

    public void StripSlotWeapons(CCSPlayerController player, bool stripPrimary, bool stripSecondary)
    {
        if (!stripPrimary && !stripSecondary) return;
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        var toRemove = new List<string>();
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            var rawName = w.DesignerName ?? string.Empty;
            var norm = NormalizeWeaponName(rawName);
            if (stripPrimary && IsPrimaryWeapon(norm))
                toRemove.Add(rawName);
            else if (stripSecondary && SecondaryWeapons.Contains(norm))
                toRemove.Add(rawName);
        }

        foreach (var rawName in toRemove)
        {
            player.RemoveItemByDesignerName(rawName);
        }
    }

    public void DropWeapon(CCSPlayerController player, bool primaryOnly = false)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (!primaryOnly)
        {
            player.DropActiveWeapon();
            return;
        }

        if (pawn.WeaponServices?.MyWeapons == null) return;
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            var norm = NormalizeWeaponName(w.DesignerName);
            if (IsPrimaryWeapon(norm))
            {
                // Equip-and-drop so the primary weapon actually drops to the ground instead of vanishing
                if (handle != null && pawn.WeaponServices.ActiveWeapon.Raw != handle.Raw)
                {
                    pawn.WeaponServices.ActiveWeapon.Raw = handle.Raw;
                }
                player.DropActiveWeapon();
                break;
            }
        }
    }

    // --- Per-Player Weapon Restrictions ---

    public void RestrictAllExcept(CCSPlayerController player, IEnumerable<string> allowedWeapons)
    {
        if (!player.IsValid) return;
        var rule = new RestrictionRule { RestrictAllExceptAllowed = true };
        foreach (var w in allowedWeapons)
        {
            var norm = NormalizeRuleKey(NormalizeWeaponName(w));
            if (!string.IsNullOrEmpty(norm))
                rule.Allowed.Add(norm);
        }
        // Always allow C4 so bomb gameplay never breaks
        rule.Allowed.Add("weapon_c4");
        _rules[player.Slot] = rule;

        EnforceRestrictionsOnInventory(player, rule);
    }

    public void RestrictWeapons(CCSPlayerController player, IEnumerable<string> restrictedWeapons)
    {
        if (!player.IsValid) return;
        if (!_rules.TryGetValue(player.Slot, out var rule))
        {
            rule = new RestrictionRule();
            _rules[player.Slot] = rule;
        }
        foreach (var w in restrictedWeapons)
        {
            var norm = NormalizeRuleKey(NormalizeWeaponName(w));
            if (!string.IsNullOrEmpty(norm))
            {
                rule.Blocked.Add(norm);
                rule.Allowed.Remove(norm);
            }
        }
        EnforceRestrictionsOnInventory(player, rule);
    }

    public void UnrestrictWeapon(CCSPlayerController player, string weaponName)
    {
        if (!player.IsValid) return;
        if (!_rules.TryGetValue(player.Slot, out var rule)) return;
        var norm = NormalizeRuleKey(NormalizeWeaponName(weaponName));
        if (string.IsNullOrEmpty(norm)) return;
        rule.Blocked.Remove(norm);
        if (rule.RestrictAllExceptAllowed)
            rule.Allowed.Add(norm);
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
        if (!_rules.TryGetValue(player.Slot, out var rule)) return true;

        var norm = NormalizeRuleKey(NormalizeWeaponName(weaponName));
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

        var disallowed = new List<string>();
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            if (!IsWeaponAllowed(player, w.DesignerName) && !string.IsNullOrEmpty(w.DesignerName))
                disallowed.Add(w.DesignerName);
        }

        foreach (var rawName in disallowed)
        {
            player.RemoveItemByDesignerName(rawName);
        }
    }

    // --- Ammo Manipulation & Loadout Snapshots ---

    public void SetClipAndAmmo(CCSPlayerController player, string slotOrWeapon, int? clip = null, int? reserve = null)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        if (pawn.WeaponServices?.MyWeapons == null) return;

        // Resolve target by slot keyword ("active", "primary"/"1st", "secondary"/"2nd") or explicit weapon name.
        CBasePlayerWeapon? target = null;
        string key = slotOrWeapon.Trim().ToLowerInvariant();

        if (key == "active")
        {
            target = pawn.WeaponServices.ActiveWeapon?.Value;
        }
        else
        {
            foreach (var handle in pawn.WeaponServices.MyWeapons)
            {
                var w = handle?.Value;
                if (w == null || !w.IsValid) continue;
                var norm = NormalizeWeaponName(w.DesignerName);

                if (key is "primary" or "1st")
                {
                    if (IsPrimaryWeapon(norm))
                    {
                        target = w;
                        break;
                    }
                }
                else if (key is "secondary" or "2nd")
                {
                    if (SecondaryWeapons.Contains(norm))
                    {
                        target = w;
                        break;
                    }
                }
                else if (norm.Equals(NormalizeWeaponName(key), StringComparison.OrdinalIgnoreCase))
                {
                    target = w;
                    break;
                }
            }
        }

        if (target == null || !target.IsValid) return;

        if (clip.HasValue)
        {
            target.Clip1 = Math.Max(0, clip.Value);
            Utilities.SetStateChanged(target, "CBasePlayerWeapon", "m_iClip1");
        }
        if (reserve.HasValue)
        {
            target.ReserveAmmo[0] = Math.Max(0, reserve.Value);
            Utilities.SetStateChanged(target, "CBasePlayerWeapon", "m_pReserveAmmo");
        }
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
    /// Computes the extended clip and remaining reserve ammo after topping up a magazine from reserve.
    /// Extra rounds are always drawn from <paramref name="reserveAmmo"/> and capped by available reserve
    /// so reloading or equipping Extended Magazine never creates free ammunition.
    /// </summary>
    public static (int NewClip, int NewReserve) ComputeClipExtensionFromReserve(
        int currentClip,
        int reserveAmmo,
        int baseMaxClip,
        float multiplier)
    {
        int safeClip = Math.Max(0, currentClip);
        int safeReserve = Math.Max(0, reserveAmmo);
        int targetClip = ResolveExtendedClip(baseMaxClip, multiplier);
        if (targetClip <= safeClip || safeReserve <= 0)
            return (safeClip, safeReserve);

        int extraNeeded = targetClip - safeClip;
        int taken = Math.Min(extraNeeded, safeReserve);
        return (safeClip + taken, safeReserve - taken);
    }

    /// <summary>
    /// Pure gate detecting when a reload just finished on a weapon whose magazine should be boosted
    /// (clip jumped upward from <paramref name="previousClip"/> to &lt;= <paramref name="baseMaxClip"/>).
    /// </summary>
    public static bool ShouldApplyReloadClipBoost(int previousClip, int currentClip, int baseMaxClip, float multiplier)
        => float.IsFinite(multiplier)
           && multiplier > 1.001f
           && baseMaxClip > 0
           && previousClip >= 0
           && currentClip > previousClip
           && currentClip <= baseMaxClip;

    /// <summary>
    /// Pure per-handle tick gate: boosts an unseen weapon handle once if it starts at full base capacity,
    /// and for already-tracked handles only boosts on an actual reload completion (never on weapon switch-back).
    /// </summary>
    public static bool ShouldBoostActiveWeapon(
        bool hasTrackedHandle,
        int previousClipForHandle,
        int currentClip,
        int baseMaxClip,
        float multiplier)
    {
        if (!float.IsFinite(multiplier) || multiplier <= 1.001f || baseMaxClip <= 0)
            return false;

        if (!hasTrackedHandle)
            return currentClip == baseMaxClip;

        return ShouldApplyReloadClipBoost(previousClipForHandle, currentClip, baseMaxClip, multiplier);
    }

    /// <summary>Returns the weapon's unmodified base magazine capacity from its CS2 VData.</summary>
    internal static int GetBaseMaxClip(CBasePlayerWeapon? weapon)
    {
        if (weapon == null || !weapon.IsValid) return 0;
        try
        {
            var csWeapon = weapon.As<CCSWeaponBase>();
            int vdataClip = csWeapon?.VData?.MaxClip1 ?? 0;
            if (vdataClip > 0) return vdataClip;
        }
        catch
        {
            // Fallback below if VData is unavailable
        }
        return 0;
    }

    /// <summary>
    /// Applies a relative magazine size multiplier (e.g. 1.5 = +50%) to matching carried firearms
    /// (<c>primary</c>, <c>secondary</c>, <c>both</c>/<c>all</c>, <c>active</c>, or a specific <c>weapon_*</c>).
    /// </summary>
    public void ApplyClipMultiplier(CCSPlayerController player, string slotOrWeapon, float multiplier)
    {
        if (!float.IsFinite(multiplier) || multiplier <= 1.001f) return;
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn) || pawn.WeaponServices == null) return;

        string key = (slotOrWeapon ?? "both").Trim().ToLowerInvariant();
        if (key == "active")
        {
            var active = pawn.WeaponServices.ActiveWeapon?.Value;
            BoostWeaponClip(active, multiplier);
            return;
        }

        if (pawn.WeaponServices.MyWeapons == null) return;
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            string norm = NormalizeWeaponName(w.DesignerName);
            bool match = key switch
            {
                "primary" or "1st" => IsPrimaryWeapon(norm),
                "secondary" or "2nd" => SecondaryWeapons.Contains(norm),
                "both" or "all" => IsPrimaryWeapon(norm) || SecondaryWeapons.Contains(norm),
                _ => norm.Equals(NormalizeWeaponName(key), StringComparison.OrdinalIgnoreCase)
            };
            if (match)
                BoostWeaponClip(w, multiplier);
        }
    }

    internal static void BoostWeaponClip(CBasePlayerWeapon? weapon, float multiplier)
    {
        if (weapon == null || !weapon.IsValid) return;
        int baseMax = GetBaseMaxClip(weapon);
        if (baseMax <= 0) return;

        int curClip = weapon.Clip1;
        int curReserve = weapon.ReserveAmmo[0];
        var (newClip, newReserve) = ComputeClipExtensionFromReserve(curClip, curReserve, baseMax, multiplier);
        if (newClip > curClip)
        {
            weapon.Clip1 = newClip;
            Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_iClip1");
            if (newReserve != curReserve)
            {
                weapon.ReserveAmmo[0] = newReserve;
                Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
            }
        }
    }

    public List<string> SnapshotWeapons(CCSPlayerController player)
    {
        var list = new List<string>();
        if (!player.IsValid || player.PlayerPawn?.Value?.WeaponServices?.MyWeapons == null) return list;

        foreach (var handle in player.PlayerPawn.Value.WeaponServices.MyWeapons)
        {
            var w = handle?.Value;
            if (w == null || !w.IsValid) continue;
            var name = NormalizeWeaponName(w.DesignerName);
            if (!string.IsNullOrEmpty(name) && name != "weapon_c4" && !IsKnifeName(name) && !name.StartsWith("item_", StringComparison.OrdinalIgnoreCase))
                list.Add(name);
        }
        return list;
    }

    public void RestoreWeapons(CCSPlayerController player, IEnumerable<string> weapons)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out _)) return;
        StripWeapons(player, keepKnife: true, keepC4: true);
        foreach (var w in weapons)
        {
            var norm = NormalizeWeaponName(w);
            if (string.IsNullOrEmpty(norm) || IsKnifeName(norm) || norm == "weapon_c4" || norm.StartsWith("item_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsWeaponAllowed(player, norm))
                player.GiveNamedItem(norm);
        }
    }
}
