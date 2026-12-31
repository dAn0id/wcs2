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
// Audit lows: entity and timer safety (FOV clamp, module read, trace input).
public sealed class AuditLowsEntityTimerSafetyTests
{
    [Fact]
    public void SetFov_ClampsToSchemaRange()
    {
        Assert.Equal(30u, PlayerStateManager.ClampFov(0));
        Assert.Equal(90u, PlayerStateManager.ClampFov(90));
        Assert.Equal(160u, PlayerStateManager.ClampFov(uint.MaxValue));
    }

    [Fact]
    public void ElfReadModuleBytes_ReadsExactContent()
    {
        string file = Path.Combine(Path.GetTempPath(), $"wcs2-audit-{Guid.NewGuid():N}.so");
        File.WriteAllBytes(file, [0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 2, 3]);
        try
        {
            Assert.Equal(
                [0x7F, (byte)'E', (byte)'L', (byte)'F', 1, 2, 3],
                ElfSymbolResolver.ReadModuleBytes(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void IsTraceInputSane_RejectsExtremeCoordinatesAndInvertedHull()
    {
        var line = Source2TraceEngine.NativeRay.Line();
        Assert.True(Source2TraceEngine.IsTraceInputSane(
            line, new System.Numerics.Vector3(0, 0, 64), new System.Numerics.Vector3(100, 0, 64)));
        Assert.False(Source2TraceEngine.IsTraceInputSane(
            line, new System.Numerics.Vector3(1e9f, 0, 0), System.Numerics.Vector3.Zero));
        Assert.False(Source2TraceEngine.IsTraceInputSane(
            line, new System.Numerics.Vector3(float.NaN, 0, 0), System.Numerics.Vector3.Zero));

        var hull = Source2TraceEngine.NativeRay.Hull(
            new System.Numerics.Vector3(-16, -16, 0), new System.Numerics.Vector3(16, 16, 72));
        Assert.True(Source2TraceEngine.IsTraceInputSane(
            hull, System.Numerics.Vector3.Zero, new System.Numerics.Vector3(0, 0, 100)));
        var inverted = Source2TraceEngine.NativeRay.Hull(
            new System.Numerics.Vector3(16, 16, 72), new System.Numerics.Vector3(-16, -16, 0));
        Assert.False(Source2TraceEngine.IsTraceInputSane(
            inverted, System.Numerics.Vector3.Zero, new System.Numerics.Vector3(0, 0, 100)));
    }
}
