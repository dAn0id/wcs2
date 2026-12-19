using System.Net;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-30: Unit tests for optional telemetry.bind_ip IPv4 validation, WcsConfig sanitization,
/// and effective bind-IP precedence over the CS2 'ip' ConVar.
/// </summary>
public sealed class TelemetryBindIpTests
{
    [Theory]
    [InlineData("", true, null)]
    [InlineData("   ", true, null)]
    [InlineData(null, true, null)]
    [InlineData("203.0.113.10", true, "203.0.113.10")]
    [InlineData(" 198.51.100.42 ", true, "198.51.100.42")]
    [InlineData("192.168.1.50", true, "192.168.1.50")]
    [InlineData("0.0.0.0", false, null)]
    [InlineData("127.0.0.1", false, null)]
    [InlineData("127.0.1.1", false, null)]
    [InlineData("::1", false, null)]
    [InlineData("2001:db8::1", false, null)]
    [InlineData("not-an-ip", false, null)]
    public void TryParseBindIpv4_ValidatesNonLoopbackIpv4(string? raw, bool expectedOk, string? expectedIp)
    {
        bool ok = WcsConfig.TryParseBindIpv4(raw, out IPAddress? parsed);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedIp, parsed?.ToString());
    }

    [Fact]
    public void ValidateAndSanitize_PreservesValidBindIpAndClearsInvalidWithWarning()
    {
        var validCfg = new WcsConfig();
        validCfg.Telemetry.BindIp = " 203.0.113.7 ";
        var validWarnings = new List<(string Field, string Msg)>();
        validCfg.ValidateAndSanitize(onWarning: (f, m) => validWarnings.Add((f, m)));
        Assert.Equal("203.0.113.7", validCfg.Telemetry.BindIp);
        Assert.Empty(validWarnings);

        var badCfg = new WcsConfig();
        badCfg.Telemetry.BindIp = "127.0.0.1";
        var badWarnings = new List<(string Field, string Msg)>();
        badCfg.ValidateAndSanitize(onWarning: (f, m) => badWarnings.Add((f, m)));
        Assert.Equal(string.Empty, badCfg.Telemetry.BindIp);
        Assert.Contains(badWarnings, w => w.Field == "telemetry.bind_ip");
    }

    [Fact]
    public void ResolveEffectiveBindIp_PrefersExplicitBindIpAndFallsBackToConVar()
    {
        var conVarIp = IPAddress.Parse("198.51.100.1");

        // Explicit valid IPv4 overrides ConVar
        var explicitResult = TelemetryService.ResolveEffectiveBindIp("203.0.113.5", conVarIp);
        Assert.Equal(IPAddress.Parse("203.0.113.5"), explicitResult);

        // Empty falls back to ConVar (unchanged behavior)
        Assert.Equal(conVarIp, TelemetryService.ResolveEffectiveBindIp("", conVarIp));
        Assert.Null(TelemetryService.ResolveEffectiveBindIp("", null));

        // Invalid falls back to ConVar
        Assert.Equal(conVarIp, TelemetryService.ResolveEffectiveBindIp("0.0.0.0", conVarIp));
    }
}
