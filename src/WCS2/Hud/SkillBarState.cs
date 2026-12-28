using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;

namespace WCS2.Hud;

internal sealed record SkillSlot(string Key, string Name, int Level, bool Ultimate, int SecondsLeft,
    string Icon, bool Ability, string IconColor, int MaxLevel = 0)
{
    internal int Arc { get; init; }
    internal static SkillSlot Create(SkillDefinition skill, int level, int seconds)
    {
        var visual = SkillVisual.Resolve(skill);
        return new(skill.Key, visual.Caption, level, SkillVisual.IsUltimateIcon(skill),
            seconds, visual.Icon, skill.Trigger == SkillTrigger.PlayerAbility, SkillVisual.IconColor(skill), skill.MaxLevel);
    }
}

internal sealed record SkillBarState(string RaceKey, string RaceName, int Level, int Prestige, int Xp,
    int RequiredXp, bool Disabled, IReadOnlyList<SkillSlot> Slots, int Unspent)
{
    internal IReadOnlyList<string> Items { get; init; } = Array.Empty<string>();

    private static readonly IReadOnlyList<string> HudSettingsItems = Array.AsReadOnly(new[] {
        "shop_bounty_contract", "shop_pickpocket", "shop_boots_of_speed", "shop_belt_of_vitality",
        "shop_gem_of_life", "shop_mirror_shield", "shop_vampire_dagger", "shop_talisman_of_evasion"
    });

    internal static IReadOnlyList<string> EquippedIcons(PlayerSession session, bool enabled,
        RaceRegistry? registry = null, bool extendedIcons = false, bool hudSettings = false)
    {
        if (!enabled || !session.ItemHudEnabled) return Array.Empty<string>();
        if (hudSettings) return HudSettingsItems;
        if (!session.HasActiveItems) return Array.Empty<string>();
        var icons = new List<string>(Math.Min(session.EquippedCount, WcsConfig.ItemHudCapacity));
        for (int i = 0; i < session.ActiveItemCount && icons.Count < WcsConfig.ItemHudCapacity; i++)
        {
            var (key, count) = session.GetActiveItemAt(i);
            string icon = ShopMenuSorter.Icon(key, registry?.GetItem(key)?.Icon, extendedIcons);
            for (int j = 0; j < count && icons.Count < WcsConfig.ItemHudCapacity; j++)
                icons.Add(icon);
        }
        return icons;
    }

    // Capture on the game thread. A queued race change must not expose the next race early.
    public static SkillBarState? Capture(PlayerSession session, RaceDefinition race, int requiredXp, bool itemHudEnabled = true,
        RaceRegistry? registry = null, bool extendedIcons = false, bool hudSettings = false)
    {
        if (!string.Equals(session.CurrentRaceKey, race.Key, StringComparison.OrdinalIgnoreCase))
            return null;

        var progress = session.GetOrPeekRaceProgress(race.Key);
        var slots = new List<SkillSlot>(race.Skills.Count);
        foreach (var skill in race.Skills)
        {
            int level = progress.Skills.GetValueOrDefault(skill.Key);
            float remaining = 0;
            int seconds = level > 0 && session.IsOnCooldown(skill.Key, out remaining)
                ? Countdown(remaining) : 0;
            slots.Add(SkillSlot.Create(skill, level, seconds) with { Arc = MiniState.Arc(remaining,session.HudDuration(skill.Key)) });
        }
        return new(race.Key, race.Name, progress.Level, progress.DisplayPrestige, progress.Xp, requiredXp, session.SkillsDisabled, slots, progress.SpendablePoints(race))
        { Items = EquippedIcons(session, itemHudEnabled, registry, extendedIcons, hudSettings) };
    }

    internal static SkillBarState Demo(RaceDefinition race, int seconds)
    {
        var slots = race.Skills.Select((skill, i) => SkillSlot.Create(skill,
            Math.Min(skill.MaxLevel, i switch { 0 => 5, 1 => 3, 2 when race.Skills.Count > 3 => 0, _ => 4 }),
            skill.Trigger is SkillTrigger.PlayerUltimate or SkillTrigger.PlayerAbility ? seconds : 0)).ToArray();
        return new("", race.Name, 19, 0, 975, 1520, false, slots, Math.Max(0, 19 - slots.Sum(s => s.Level)));
    }

    internal static int Countdown(float remaining) => Math.Max(0, (int)MathF.Ceiling(remaining));
}
