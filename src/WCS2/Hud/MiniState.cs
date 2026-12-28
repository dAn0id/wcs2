using CounterStrikeSharp.API.Core;
namespace WCS2.Hud;

internal enum HudDesign { Classic, Minimal, Vektor, Runes, Orbit }

internal readonly record struct HudPreference(HudDesign? Style, bool HideSkills, RadarSettings Radar)
{
    internal static HudDesign? Design(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "classic" => HudDesign.Classic, "minimal" => HudDesign.Minimal,
        "vektor" => HudDesign.Vektor, "runes" => HudDesign.Runes, "orbit" => HudDesign.Orbit,
        _ => null
    };

    internal static HudPreference Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return default;
        var fields = value.Trim().Split('|');
        bool hide = fields[0].EndsWith("NoSkills", StringComparison.Ordinal);
        return new(Design(hide ? fields[0][..^8] : fields[0]), hide, RadarSettings.Parse(fields));
    }

    internal string? Save() => this == default ? null :
        $"{Style}{(HideSkills ? "NoSkills" : "")}|{Radar.Vektor}|{Radar.Orbit}";
}

internal enum RadarMode { Beside, Below, Off }
internal readonly record struct RadarSettings(RadarMode? Vektor = null, RadarMode? Orbit = null)
{
    internal static bool Supports(HudDesign style) => style is HudDesign.Vektor or HudDesign.Orbit;
    internal RadarMode? Resolve(HudDesign style, bool enabled) => style switch
    {
        HudDesign.Vektor => Vektor ?? (enabled ? RadarMode.Beside : RadarMode.Off),
        HudDesign.Orbit => Orbit ?? (enabled ? RadarMode.Below : RadarMode.Off),
        _ => null
    };

    internal RadarSettings Cycle(HudDesign style, bool enabled)
    {
        var next = Resolve(style, enabled) switch
        {
            RadarMode.Beside => RadarMode.Below,
            RadarMode.Below => RadarMode.Off,
            _ => RadarMode.Beside
        };
        return style switch
        {
            HudDesign.Vektor => this with { Vektor = next },
            HudDesign.Orbit => this with { Orbit = next },
            _ => this
        };
    }

    internal string Save(HudDesign style, bool skills) => this == default ? HudDesignCycle.Save(style,skills) : $"{HudDesignCycle.Save(style,skills)}|{Vektor}|{Orbit}";
    internal static RadarSettings Parse(string[] fields)
    {
        RadarMode? Read(int i) => Enum.TryParse<RadarMode>(fields.ElementAtOrDefault(i), out var mode)
            && Enum.IsDefined(mode) ? mode : null;
        return new(Read(1), Read(2));
    }
}

internal static class HudDesignCycle
{
    internal static HudDesign Next(HudDesign s) => (HudDesign)(((int)s+1)%5);
    internal static string Save(HudDesign s,bool skills) => s.ToString()+(skills?"":"NoSkills");
    internal static HudDesign Parse(string value) => value.Replace("NoSkills","").Trim() switch {
        "Minimal"=>HudDesign.Minimal,"Vektor"=>HudDesign.Vektor,"Runes"=>HudDesign.Runes,
        "Orbit"=>HudDesign.Orbit,_=>HudDesign.Classic };
}

internal sealed record MiniState(int Hp, int MaxHp, int Armor, int Cash, string Portrait, string Gun, string Clip, string Reserve)
{
    internal HudDesign Style { get; init; } = HudDesign.Minimal;
    internal int AmmoPercent { get; init; }
    internal static int Arc(float remaining,float total) => remaining <= 0 ? 0 :
        total <= 0 ? 100 : Math.Clamp((int)Math.Ceiling(100f * remaining / total),1,100);

    internal static MiniState Capture(CCSPlayerController p,CCSPlayerPawn pawn,string? icon)
    {
        int ammo=0;
        string gun="",clip="",reserve="";
        if (pawn.WeaponServices?.ActiveWeapon.Value is {IsValid:true} weapon)
        {
            gun = weapon.DesignerName.Replace("weapon_","").ToUpperInvariant();
            if (gun.StartsWith("KNIFE") || gun=="BAYONET") gun="KNIFE";
            if (gun=="GLOCK") gun="GLOCK-18";
            if (weapon.Clip1 >= 0 && weapon.VData is { MaxClip1: > 0 })
            {
                clip=weapon.Clip1.ToString();
                ammo=SkillHud.Percent(weapon.Clip1,weapon.VData.MaxClip1);
                reserve="/ "+Math.Max(0,weapon.ReserveAmmo[0]);
            }
        }
        return new(pawn.Health,Math.Max(1,pawn.MaxHealth),pawn.ArmorValue,p.InGameMoneyServices?.Account ?? 0,
            icon?.StartsWith("race_")==true ? icon : "race_custom",gun,clip,reserve) { AmmoPercent=ammo };
    }
}
