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

    private static readonly HashSet<string> Icons = new(StringComparer.Ordinal)
    {
        "armor", "arrow", "aura", "axe", "blitz", "bullet", "burst",
        "claws", "clock", "crit", "cross", "crystal", "dash", "drop",
        "eye", "fang", "flame", "guard", "hammer", "heart", "mask",
        "moon", "nade", "portal", "quake", "reinc", "rewind", "roots",
        "skull", "snow", "spark", "star", "swap", "target", "venom",
        "wind", "wing",
    };

    internal static SkillVisual Resolve(SkillDefinition skill)
    {
        var visual = Automatic(skill);
        string? icon = skill.Icon?.Trim().ToLowerInvariant();
        return icon != null && Icons.Contains(icon) ? visual with { Icon = icon } : visual;
    }

    private static SkillVisual Automatic(SkillDefinition skill)
    {
        if (Known.TryGetValue(skill.Key, out var visual)) return visual;
        // Server-defined skills use their actual effect, then their trigger. No client asset names from JSON.
        string icon = skill.Actions.FirstOrDefault()?.Type.ToLowerInvariant() switch
        {
            "ground_slam" => "quake",
            "speed" => "dash",
            "gravity" => "arrow",
            "health" or "heal" => "cross",
            "armor" => "armor",
            "invisibility" => "eye",
            "teleport" or "teleport_dash" => "portal",
            "freeze" => "snow",
            "burn" or "ignite" => "flame",
            _ => TriggerIcon(skill.Trigger)
        };
        return new(string.IsNullOrWhiteSpace(skill.Name) ? skill.Key : skill.Name, icon);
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
