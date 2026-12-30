using WCS2.Core;

namespace WCS2.Hud;

internal readonly record struct WeeklyHud(WeeklyPlan Plan, WeeklyBook Book, int Position, string? FeaturedRace, bool Preview, bool Paused)
{
    internal static WeeklyHud? Capture(PlayerSession session, WeeklyPlan? plan, string? featuredRace = null, bool preview = false, RadarMode? radar = null)
    {
        if (plan == null || !session.IsLoaded || session.IsBot || radar == RadarMode.Off
            || (radar == null && !session.WeeklyHudEnabled)) return null;
        int position = radar switch { RadarMode.Beside => 1, RadarMode.Below => 0, RadarMode.Armor => 4, _ => session.WeeklyHudPosition };
        bool paused = session.CurrentRaceKey != plan.Race;
        string? title = featuredRace ?? (paused || preview ? plan.Race : null);
        if (preview)
        {
            var copy = WeeklyBook.Parse(session.Weekly.Serialize());
            copy.Sync(plan);
            return new(plan, copy, position, title, true, paused);
        }
        if (!session.Weekly.Valid) return null;
        if (session.Weekly.Sync(plan)) session.IsDirty = true;
        return new(plan, session.Weekly, position, title, false, paused);
    }
}
