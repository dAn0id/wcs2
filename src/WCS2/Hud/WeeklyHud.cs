using WCS2.Core;

namespace WCS2.Hud;

internal readonly record struct WeeklyHud(WeeklyPlan Plan, WeeklyBook Book, int Position, string? PreviewRace)
{
    internal static WeeklyHud? Capture(PlayerSession session, WeeklyPlan? plan, string? previewRace = null)
    {
        if (plan == null || !session.WeeklyHudEnabled || !session.IsLoaded || session.IsBot) return null;
        if (previewRace != null)
        {
            var copy = WeeklyBook.Parse(session.Weekly.Serialize());
            copy.Sync(plan);
            return new(plan, copy, session.WeeklyHudPosition, previewRace);
        }
        if (!session.Weekly.Valid || session.CurrentRaceKey != plan.Race) return null;
        if (session.Weekly.Sync(plan)) session.IsDirty = true;
        return new(plan, session.Weekly, session.WeeklyHudPosition, null);
    }
}
