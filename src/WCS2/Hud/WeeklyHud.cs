using WCS2.Core;

namespace WCS2.Hud;

internal readonly record struct WeeklyHud(WeeklyPlan Plan, WeeklyBook Book, int Position, string? FeaturedRace, bool Preview, bool Paused)
{
    internal static WeeklyHud? Capture(PlayerSession session, WeeklyPlan? plan, string? featuredRace = null, bool preview = false)
    {
        if (plan == null || !session.WeeklyHudEnabled || !session.IsLoaded || session.IsBot) return null;
        bool paused = session.CurrentRaceKey != plan.Race;
        string? title = featuredRace ?? (paused || preview ? plan.Race : null);
        if (preview)
        {
            var copy = WeeklyBook.Parse(session.Weekly.Serialize());
            copy.Sync(plan);
            return new(plan, copy, session.WeeklyHudPosition, title, true, paused);
        }
        if (!session.Weekly.Valid) return null;
        if (session.Weekly.Sync(plan)) session.IsDirty = true;
        return new(plan, session.Weekly, session.WeeklyHudPosition, title, false, paused);
    }
}
