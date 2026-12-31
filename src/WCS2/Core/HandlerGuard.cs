using Microsoft.Extensions.Logging;

namespace WCS2.Core;

/// <summary>
/// Exception containment for engine-facing handlers (audit M14): a throwing
/// event/command/timer/listener callback is logged and swallowed so it cannot
/// abort the remaining handler logic or take the process down, whatever
/// CounterStrikeSharp itself does with handler exceptions. Repeat failures
/// of the same handler (e.g. a REPEAT timer) are log-throttled to one entry
/// per minute with a suppressed count, instead of spamming every interval.
/// </summary>
internal static class HandlerGuard
{
    internal const long LogThrottleMs = 60_000;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, (long LastLogMs, int Suppressed)> State = new();

    // Test seam: monotonic millisecond clock.
    internal static Func<long> ClockMs { get; set; } =
        () => Environment.TickCount64;

    internal static void ResetForTests()
    {
        lock (Gate) State.Clear();
    }

    internal static bool Run(string name, Action body, ILogger? logger)
    {
        try
        {
            body();
            return true;
        }
        catch (Exception ex)
        {
            LogThrottled(name, ex, logger);
            return false;
        }
    }

    internal static T Run<T>(string name, Func<T> body, ILogger? logger, T fallback)
    {
        try
        {
            return body();
        }
        catch (Exception ex)
        {
            LogThrottled(name, ex, logger);
            return fallback;
        }
    }

    private static void LogThrottled(string name, Exception ex, ILogger? logger)
    {
        if (logger == null) return;
        long now = ClockMs();
        int suppressed;
        lock (Gate)
        {
            if (State.TryGetValue(name, out var state)
                && now - state.LastLogMs < LogThrottleMs)
            {
                State[name] = (state.LastLogMs, state.Suppressed + 1);
                return;
            }
            suppressed = state.Suppressed;
            // Bound growth: handler names are a fixed registration set, but
            // never let the table grow without limit.
            if (State.Count > 512) State.Clear();
            State[name] = (now, 0);
        }
        if (suppressed > 0)
            logger.LogError(ex,
                "[WCS2] Handler '{Handler}' failed ({Suppressed} further failures suppressed in the last minute).",
                name, suppressed);
        else
            logger.LogError(ex, "[WCS2] Handler '{Handler}' failed.", name);
    }
}
