using WCS2.Config;
using WCS2.Skills;

namespace WCS2.Hud;

internal readonly record struct SkillVisual(string Caption, string Icon)
{
    private static readonly Dictionary<string, SkillVisual> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["thick_skin"] = new("Skin", "armor"),
        ["comfort_food"] = new("Food", "heart"),
        ["belly_bounce"] = new("Bounce", "burst"),
        ["midnight_snack"] = new("Snack", "cross"),
        ["belly_stomp"] = new("Stomp", "quake"),
        ["earthquake"] = new("Quake", "quake"),
        ["broom_of_velocity"] = new("Broom", "dash"),
        ["weapon_of_the_sorcerer"] = new("Weapon", "crystal"),
        ["lift_off"] = new("Lift", "arrow"),
        ["arcane_bolts"] = new("Bolts", "blitz"),
        ["energy_armor"] = new("Armor", "armor"),
        ["arcane_splash"] = new("Splash", "burst"),
        ["archon_form"] = new("Archon", "aura"),
        ["tough_as_nails"] = new("Tough", "armor"),
        ["frenzy"] = new("Frenzy", "axe"),
        ["nerves_of_steel"] = new("Steel", "guard"),
        ["ignore_pain"] = new("Pain", "heart"),
        ["phoenix"] = new("Phoenix", "wing"),
        ["banish"] = new("Banish", "portal"),
        ["siphon_mana"] = new("Siphon", "drop"),
        ["flame_strike"] = new("Flame", "flame"),
        ["curing_ritual"] = new("Cure", "cross"),
        ["temporal_haste"] = new("Haste", "dash"),
        ["chrono_bullets"] = new("Chrono", "bullet"),
        ["time_distortion"] = new("Time", "clock"),
        ["temporal_rewind"] = new("Rewind", "rewind"),
        ["chilling_bullets"] = new("Chill", "bullet"),
        ["frost_armor"] = new("Armor", "guard"),
        ["permafrost_aura"] = new("Frost", "crystal"),
        ["frost_nova"] = new("Nova", "snow"),
        ["impale"] = new("Impale", "arrow"),
        ["spiked_carapace"] = new("Spikes", "armor"),
        ["shadow_strike"] = new("Strike", "moon"),
        ["locust_swarm"] = new("Swarm", "wing"),
        ["exploding_palm"] = new("Palm", "burst"),
        ["dashing_strike"] = new("Dash", "dash"),
        ["blinding_flash"] = new("Flash", "spark"),
        ["cyclone_strike"] = new("Cyclone", "wind"),
        ["triage"] = new("Triage", "heart"),
        ["field_dressing"] = new("Dress", "cross"),
        ["combat_medic"] = new("Medic", "guard"),
        ["mass_resurrection"] = new("Revive", "reinc"),
        ["berserk"] = new("Rage", "axe"),
        ["cloak_of_invisibility"] = new("Cloak", "eye"),
        ["fp_levitation"] = new("Float", "wing"),
        ["claw_attack"] = new("Claw", "claws"),
        ["burning_blade"] = new("Blade", "crit"),
        ["burning_inferno"] = new("Fire", "flame"),
        ["invisibility"] = new("Invis", "eye"),
        ["devotion_aura"] = new("Aura", "heart"),
        ["bash"] = new("Bash", "hammer"),
        ["teleport"] = new("Teleport", "portal"),
        ["evasion"] = new("Evade", "dash"),
        ["thorns_aura"] = new("Thorns", "claws"),
        ["trueshot_aura"] = new("Aim", "target"),
        ["entangling_roots"] = new("Roots", "roots"),
        ["critical_strike"] = new("Crit", "crit"),
        ["critical_grenade"] = new("Nade", "nade"),
        ["reincarnation"] = new("Reinc.", "reinc"),
        ["chain_lightning"] = new("Blitz", "blitz"),
        ["explosive_throwables"] = new("Blast", "burst"),
        ["restock_throwables"] = new("Stock", "nade"),
        ["ignite_enemies"] = new("Ignite", "flame"),
        ["pyro_detonation"] = new("Detonate", "skull"),
        ["healing_wave"] = new("Heal", "cross"),
        ["hex"] = new("Hex", "mask"),
        ["serpent_ward"] = new("Ward", "fang"),
        ["big_bad_voodoo"] = new("Voodoo", "skull"),
        ["head_hunter"] = new("Hunter", "target"),
        ["incantation"] = new("Spell", "crystal"),
        ["tackle"] = new("Tackle", "dash"),
        ["transformation"] = new("Morph", "mask"),
        ["decoy_blink"] = new("Blink", "portal"),
        ["shadow_step"] = new("Step", "moon"),
        ["mirage_veil"] = new("Veil", "eye"),
        ["position_swap"] = new("Swap", "swap"),
        ["vampiric_aura"] = new("Drain", "fang"),
        ["unholy_aura"] = new("Unholy", "skull"),
        ["levitation"] = new("Float", "wing"),
        ["suicide_bomber"] = new("Bomb", "burst"),
        ["fan_of_knives"] = new("Knives", "claws"),
        ["resistance"] = new("Resist", "guard"),
        ["warden_shadow_strike"] = new("Shadow", "moon"),
        ["restoration"] = new("Restore", "cross"),
        ["toxic_cloud"] = new("Toxic", "venom"),
        ["spirit_walk"] = new("Spirit", "wind"),
        ["soul_harvest"] = new("Souls", "skull"),
    };

    private static readonly Dictionary<string, (string Icon, string Color)> PrimitiveIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aim_explosion"] = ("aim_explosion", "red"),
        ["air_dash"] = ("wing", "brown"),
        ["aoe_damage"] = ("burst", "red"),
        ["aoe_freeze"] = ("aoe_freeze", "red"),
        ["archon"] = ("archon", "red"),
        ["armor"] = ("armor", "blue"),
        ["attack_speed"] = ("attack_speed", "red"),
        ["aura"] = ("aura", "blue"),
        ["beam"] = ("beam", "brown"),
        ["beam_ring"] = ("beam_ring", "brown"),
        ["bonus_damage"] = ("crit", "red"),
        ["bounty_contract"] = ("bounty_contract", "red"),
        ["burn_dot"] = ("flame", "red"),
        ["burn_immunity"] = ("burn_immunity", "blue"),
        ["cash_to_health"] = ("cash_to_health", "blue"),
        ["chain_lightning"] = ("blitz", "red"),
        ["cheat_death"] = ("cheat_death", "blue"),
        ["cleanse"] = ("drop", "blue"),
        ["damage_absorb"] = ("damage_absorb", "blue"),
        ["damage_resistance"] = ("guard", "blue"),
        ["decoy_teleport"] = ("decoy_teleport", "brown"),
        ["drop_weapon"] = ("drop_weapon", "red"),
        ["elemental_weapon"] = ("elemental_weapon", "red"),
        ["energy_shield"] = ("energy_shield", "blue"),
        ["evasion"] = ("evasion", "blue"),
        ["explosive_molotov"] = ("explosive_molotov", "red"),
        ["fade"] = ("fade", "red"),
        ["fall_dmg_immunity"] = ("fall_dmg_immunity", "blue"),
        ["freeze"] = ("snow", "red"),
        ["freeze_immunity"] = ("freeze_immunity", "blue"),
        ["give_levels"] = ("give_levels", "brown"),
        ["give_weapon"] = ("give_weapon", "brown"),
        ["give_xp"] = ("star", "brown"),
        ["gravity"] = ("arrow", "brown"),
        ["ground_slam"] = ("quake", "red"),
        ["headshot_block"] = ("headshot_block", "blue"),
        ["health"] = ("heart", "blue"),
        ["hex_chicken"] = ("hex_chicken", "red"),
        ["infinite_ammo"] = ("infinite_ammo", "red"),
        ["instant_restock"] = ("instant_restock", "brown"),
        ["invisibility"] = ("eye", "blue"),
        ["longjump"] = ("longjump", "brown"),
        ["message"] = ("message", "brown"),
        ["no_recoil"] = ("target", "red"),
        ["pickpocket"] = ("pickpocket", "red"),
        ["player_scale"] = ("player_scale", "brown"),
        ["poison_smoke"] = ("venom", "red"),
        ["push"] = ("wind", "red"),
        ["random_enemy_drain"] = ("random_enemy_drain", "red"),
        ["reflect_damage"] = ("reflect_damage", "blue"),
        ["regen"] = ("regen", "blue"),
        ["respawn"] = ("reinc", "blue"),
        ["revive_teammate"] = ("cross", "blue"),
        ["rewind"] = ("rewind", "blue"),
        ["set_clip_ammo"] = ("set_clip_ammo", "brown"),
        ["set_ultimate_cooldown"] = ("clock", "brown"),
        ["shadow_step"] = ("moon", "red"),
        ["shake"] = ("shake", "red"),
        ["silent_footsteps"] = ("silent_footsteps", "blue"),
        ["skill_fx"] = ("spark", "brown"),
        ["soul_harvest"] = ("skull", "red"),
        ["sound"] = ("sound", "brown"),
        ["speed"] = ("dash", "brown"),
        ["spirit_walk"] = ("spirit_walk", "blue"),
        ["splash_damage"] = ("splash_damage", "red"),
        ["steal_cash"] = ("steal_cash", "red"),
        ["swap_position"] = ("swap", "red"),
        ["teleport"] = ("portal", "brown"),
        ["teleport_dash"] = ("teleport_dash", "brown"),
        ["ultimate_immunity"] = ("ultimate_immunity", "blue"),
        ["vampiric"] = ("fang", "red"),
        ["vortex"] = ("vortex", "red"),
    };

    // Keep the remaining manual motifs available for custom and bundled skills.
    private static readonly HashSet<string> Icons = new(PrimitiveIcons.Values.Select(x => x.Icon), StringComparer.Ordinal)
    {
        "axe", "bullet", "claws", "crystal", "hammer", "mask", "nade", "roots",
    };

    // Two bundled ultimates are passive death effects. Only their appearance changes.
    internal static bool IsUltimateIcon(SkillDefinition skill) =>
        skill.Trigger == SkillTrigger.PlayerUltimate ||
        (skill.Trigger == SkillTrigger.PlayerDeath && skill.Key is "burning_inferno" or "suicide_bomber");

    internal static string IconColor(SkillDefinition skill)
    {
        string? color = skill.IconColor?.Trim().ToLowerInvariant();
        if (color is "red" or "blue" or "gold" or "brown") return color;
        if (IsUltimateIcon(skill)) return "gold";

        foreach (var action in skill.Actions)
        {
            if (action?.Type is not { } type || !PrimitiveIcons.TryGetValue(type.Trim(), out var primitive)) continue;
            // Movement and aura effects can also be hostile debuffs.
            if ((type.Trim().ToLowerInvariant() is "speed" or "aura") && (action.Target?.ToLowerInvariant() is "enemy" or "victim"))
                return "red";
            return primitive.Color;
        }
        return skill.Trigger switch
        {
            SkillTrigger.PlayerAttacker or SkillTrigger.PlayerKill => "red",
            SkillTrigger.PlayerVictim => "blue",
            _ => "brown"
        };
    }

    internal static bool IsExtra(string icon) =>
        !Icons.Contains(icon) && Menus.MenuIcons.Keys.Contains("skill_" + icon);

    internal static string ForLayout(string icon, bool v2) => !v2 && IsExtra(icon) ? "star" : icon;

    internal static SkillVisual Resolve(SkillDefinition skill)
    {
        bool known = Known.TryGetValue(skill.Key, out var visual);
        string caption = known ? visual.Caption : string.IsNullOrWhiteSpace(skill.Name) ? skill.Key : skill.Name;
        string? icon = skill.Icon?.Trim().ToLowerInvariant();
        if (icon != null && (Icons.Contains(icon) || IsExtra(icon))) return new(caption, icon);

        foreach (var action in skill.Actions)
            if (action?.Type is { } type && PrimitiveIcons.TryGetValue(type.Trim(), out var automatic))
                return new(caption, automatic.Icon);

        return known ? visual : new(caption, TriggerIcon(skill.Trigger));
    }

    private static string TriggerIcon(SkillTrigger trigger) => trigger switch
        {
            SkillTrigger.PlayerUltimate => "blitz",
            SkillTrigger.PlayerAbility => "spark",
            SkillTrigger.PlayerDeath => "reinc",
            SkillTrigger.PlayerVictim => "guard",
            SkillTrigger.PlayerAttacker or SkillTrigger.PlayerKill => "crit",
            _ => "star"
        };
}
