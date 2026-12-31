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
// Audit M16: menu query rate limiting.
public sealed class AuditM16QueryRateLimitTests
{
    [Fact]
    public void QueryRateLimiter_DedupCooldownAndGlobalCap()
    {
        var limiter = new QueryRateLimiter();
        Assert.True(limiter.TryAcquire(111, "top", nowSeconds: 100));
        Assert.False(limiter.TryAcquire(111, "top", nowSeconds: 100)); // in-flight dedup
        Assert.True(limiter.TryAcquire(111, "rank", nowSeconds: 100)); // other kind ok
        limiter.Complete(111, "top");
        Assert.False(limiter.TryAcquire(111, "top", nowSeconds: 101)); // cooldown
        Assert.True(limiter.TryAcquire(111, "top",
            nowSeconds: 100 + QueryRateLimiter.CooldownSeconds));
        Assert.False(limiter.TryAcquire(0, "top", nowSeconds: 200)); // no steam id

        var global = new QueryRateLimiter();
        for (int i = 0; i < QueryRateLimiter.MaxGlobalInFlight; i++)
            Assert.True(global.TryAcquire((ulong)(1000 + i), "top", nowSeconds: 0));
        Assert.False(global.TryAcquire(9999, "top", nowSeconds: 0)); // global cap
        global.Complete(1000, "top");
        Assert.True(global.TryAcquire(9999, "top", nowSeconds: 0));
    }
}
