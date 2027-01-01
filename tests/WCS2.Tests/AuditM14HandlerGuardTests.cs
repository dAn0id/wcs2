using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.CustomHandlers;
using Xunit;

namespace WCS2.Tests;

// Split from PR #116 (crash/gamebreaking audit 2026-12-31).
// Audit M14: handler exception guard.
public sealed class AuditM14HandlerGuardTests
{
    private enum HookFallback { Continue }

    [Fact]
    public void HandlerGuard_ContainsExceptionsAndThrottlesRepeatLogs()
    {
        var log = new CapturingHttpLogger();
        long now = 0;
        var previousClock = HandlerGuard.ClockMs;
        HandlerGuard.ClockMs = () => now;
        HandlerGuard.ResetForTests();
        try
        {
            Assert.True(HandlerGuard.Run("ok", () => { }, log));
            Assert.False(HandlerGuard.Run("boom",
                () => throw new InvalidOperationException("x"), log));
            // Repeats within a minute are suppressed, then summarized.
            for (int i = 0; i < 5; i++)
                HandlerGuard.Run("boom", () => throw new InvalidOperationException("x"), log);
            Assert.Single(log.Entries);
            now += HandlerGuard.LogThrottleMs + 1;
            HandlerGuard.Run("boom", () => throw new InvalidOperationException("x"), log);
            Assert.Equal(2, log.Entries.Count);
            Assert.Contains("5 further failures suppressed", log.Entries[1].Message);

            Assert.Equal(HookFallback.Continue, HandlerGuard.Run("value",
                () => throw new InvalidOperationException("x"), log, HookFallback.Continue));
        }
        finally
        {
            HandlerGuard.ClockMs = previousClock;
            HandlerGuard.ResetForTests();
        }
    }
}
