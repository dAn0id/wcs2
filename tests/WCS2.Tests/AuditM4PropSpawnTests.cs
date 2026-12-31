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
// Audit M4: KeyValues prop spawn lifecycle.
public sealed class AuditM4PropSpawnTests
{
    private sealed class FakeEntity
    {
        public bool Valid = true;
    }

    [Fact]
    public void ExecuteSpawnProp_FailureRemovesHalfSpawnedProp()
    {
        var calls = new List<string>();
        var prop = EffectsService.ExecuteSpawnProp(
            "models/barrel.vmdl", explosive: false, 0f, 0f, hasOwner: false, lifetime: 30f,
            create: () => new FakeEntity(),
            isValid: e => e.Valid,
            teleport: _ => calls.Add("teleport"),
            setExplosion: (_, _, _) => calls.Add("explode"),
            dispatchSpawn: _ => throw new InvalidOperationException("spawn"),
            setHealth: (_, _) => calls.Add("health"),
            bindOwner: _ => calls.Add("owner"),
            scheduleRemoval: (_, _) => calls.Add("schedule"),
            remove: _ => calls.Add("remove"),
            log: ex => calls.Add("log:" + ex.Message));
        Assert.Null(prop);
        Assert.Equal(["log:spawn", "remove"], calls);
    }
}
