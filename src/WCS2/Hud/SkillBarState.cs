using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;

namespace WCS2.Hud;

internal sealed record SkillSlot(string Key, string Name, int Level, bool Ultimate, int SecondsLeft);

internal sealed record SkillBarState(string RaceName, int Level, int Prestige, int Xp,
    int RequiredXp, bool Disabled, IReadOnlyList<SkillSlot> Slots)
{
    // Capture on the game thread. A queued race change must not expose the next race early.
    public static SkillBarState? Capture(PlayerSession session, RaceDefinition race, int requiredXp)
    {
        if (!string.Equals(session.CurrentRaceKey, race.Key, StringComparison.OrdinalIgnoreCase))
            return null;

        var progress = session.GetOrPeekRaceProgress(race.Key);
        var slots = new List<SkillSlot>(race.Skills.Count);
        foreach (var skill in race.Skills)
        {
            int level = progress.Skills.GetValueOrDefault(skill.Key);
            int seconds = level > 0 && session.IsOnCooldown(skill.Key, out float remaining)
                ? Countdown(remaining) : 0;
            slots.Add(new(skill.Key, skill.Name, level, skill.Trigger == SkillTrigger.PlayerUltimate, seconds));
        }
        return new(race.Name, progress.Level, progress.Prestige, progress.Xp, requiredXp, session.SkillsDisabled, slots);
    }

    internal static int Countdown(float remaining) => Math.Max(0, (int)MathF.Ceiling(remaining));
}
