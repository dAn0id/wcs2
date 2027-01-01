using CounterStrikeSharp.API.Core;
using WCS2.Skills.Primitives;
namespace WCS2.Hud;

internal enum HudDesign { Classic, Arcane, Eclipse, Totem }

internal readonly record struct HudPreference(HudDesign? Style, bool HideSkills, RadarSettings Radar)
{
    internal static HudDesign? Design(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "classic" => HudDesign.Classic,
        "veil" or "arcane" => HudDesign.Arcane,
        "eclipse" => HudDesign.Eclipse,
        "totem" => HudDesign.Totem,
        _ => null
    };

    internal static HudPreference Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return default;
        var fields = value.Trim().Split('|');
        bool hide = fields[0].EndsWith("NoSkills", StringComparison.Ordinal);
        // Retired designs follow the configured default. Keep the skill toggle and weekly settings.
        var name = hide ? fields[0][..^8] : fields[0];
        return new(Design(name), hide, RadarSettings.Parse(fields));
    }

    internal string? Save() => this == default ? null :
        $"{Style}{(HideSkills ? "NoSkills" : "")}|{Radar.Fields}";
}

internal enum RadarMode { Beside, Below, Off, Armor }
// Keep the first two fields for compatibility with existing saved preferences.
internal readonly record struct RadarSettings(RadarMode? Vektor = null, RadarMode? Orbit = null, RadarMode? Arcane = null, RadarMode? Eclipse = null, RadarMode? Totem = null)
{
    internal static bool Supports(HudDesign style) => style is HudDesign.Arcane or HudDesign.Eclipse or HudDesign.Totem;
    internal RadarMode? Resolve(HudDesign style, bool enabled) => style switch
    {
        HudDesign.Totem => Totem ?? (enabled ? RadarMode.Beside : RadarMode.Off),
        HudDesign.Eclipse => Eclipse ?? (enabled ? RadarMode.Beside : RadarMode.Off),
        HudDesign.Arcane => Arcane ?? (enabled ? RadarMode.Beside : RadarMode.Off),
        _ => null
    };

    internal RadarSettings Cycle(HudDesign style, bool enabled)
    {
        var next = Resolve(style, enabled) switch
        {
            RadarMode.Beside => RadarMode.Below,
            RadarMode.Below => RadarMode.Armor,
            RadarMode.Armor => RadarMode.Off,
            _ => RadarMode.Beside
        };
        return style switch
        {
            HudDesign.Totem => this with { Totem = next },
            HudDesign.Eclipse => this with { Eclipse = next },
            HudDesign.Arcane => this with { Arcane = next },
            _ => this
        };
    }

    internal string Fields => $"{Vektor}|{Orbit}" + (Arcane is null && Eclipse is null && Totem is null ? "" : $"|{Arcane}") + (Eclipse is null && Totem is null ? "" : $"|{Eclipse}") + (Totem is null ? "" : $"|{Totem}");
    internal string Save(HudDesign style, bool skills) => this == default ? HudDesignCycle.Save(style,skills) : $"{HudDesignCycle.Save(style,skills)}|{Fields}";
    internal static RadarSettings Parse(string[] fields)
    {
        RadarMode? Read(int i) => Enum.TryParse<RadarMode>(fields.ElementAtOrDefault(i), out var mode)
            && Enum.IsDefined(mode) && (i >= 3 || mode != RadarMode.Armor) ? mode : null;
        return new(Read(1), Read(2), Read(3), Read(4), Read(5));
    }
}

internal static class HudDesignCycle
{
    internal static HudDesign Next(HudDesign s) => (HudDesign)(((int)s+1)%((int)HudDesign.Totem+1));
    internal static string Save(HudDesign s,bool skills) => s.ToString()+(skills?"":"NoSkills");
    internal static HudDesign Parse(string value) => HudPreference.Parse(value).Style ?? HudDesign.Classic;
}

internal sealed record MiniState(int Hp, int MaxHp, int Armor, int Cash, string Portrait, string Gun, string Clip, string Reserve)
{
    internal HudDesign Style { get; init; } = HudDesign.Arcane;
    internal int MagazineTicks { get; init; }
    internal static int Ticks(int clip, int capacity) =>
        capacity <= 0 ? 0 : (int)Math.Ceiling(13d * Math.Clamp(clip, 0, capacity) / capacity);

    internal static int Arc(float remaining,float total) => remaining <= 0 ? 0 :
        total <= 0 ? 100 : Math.Clamp((int)Math.Ceiling(100f * remaining / total),1,100);

    // HUD only. A dead human can control a live bot without regaining their own pawn.
    // Never use an observer target or change the player's gameplay eligibility.
    internal static CCSPlayerPawn? ResolveHudPawn(SkillWorld world, CCSPlayerController viewer)
    {
        if (!world.ControllingBot(viewer))
            return world.TryLivePawn(viewer, out var own) ? own : null;

        var current = world.ControlledPlayerPawn(viewer);
        if (world.PawnEntityAlive(current)) return current;
        var bot = world.OriginalBotPawn(viewer);
        if (world.PawnEntityAlive(bot)) return bot;
        var assigned = world.Pawn(viewer);
        return world.PawnEntityAlive(assigned) ? assigned : null;
    }

    internal static MiniState Capture(SkillWorld world, CCSPlayerController p, CCSPlayerPawn pawn, string? icon)
    {
        int ticks = 0;
        string gun="",clip="",reserve="";
        if (world.ActiveWeapon(pawn).Weapon is { } weapon && world.EntityValid(weapon))
        {
            gun = world.WeaponDesignerName(weapon).Replace("weapon_","").ToUpperInvariant();
            if (gun.StartsWith("KNIFE") || gun=="BAYONET") gun="KNIFE";
            if (gun=="GLOCK") gun="GLOCK-18";
            int rounds = world.ClipOf(weapon);
            int capacity = rounds >= 0 ? world.BaseMaxClip(weapon) : 0;
            if (capacity > 0)
            {
                clip=rounds.ToString();
                ticks=Ticks(rounds, capacity);
                reserve="/ "+Math.Max(0,world.ReserveOf(weapon));
            }
        }
        return new(world.HealthOf(pawn), Math.Max(1, world.MaxHealthOf(pawn)), world.ArmorOf(pawn), world.CashAccount(p) ?? 0,
            icon?.StartsWith("race_")==true ? icon : "race_custom",gun,clip,reserve) { MagazineTicks=ticks };
    }
}
