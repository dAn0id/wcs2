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
// Audit lows: config robustness (barrel caps, admin command parsing).
public sealed class AuditLowsConfigRobustnessTests
{
    [Fact]
    public void AdminGivePrestige_NoArgumentsReportsUsage()
    {
        Assert.False(AdminGivePrestigeCommand.TryParse([], out _, out _, out string error));
        Assert.Contains("Usage:", error);
        Assert.True(AdminGivePrestigeCommand.TryParse(
            ["76561197960265728", "2"], out string query, out int value, out _));
        Assert.Equal("76561197960265728", query);
        Assert.Equal(2, value);
    }

    [Fact]
    public void BarrelCaps_ClampConfigValues()
    {
        Assert.Equal(1, DefiladedDestructorHandler.ClampMaxBarrels(0));
        Assert.Equal(10, DefiladedDestructorHandler.ClampMaxBarrels(10));
        Assert.Equal(DefiladedDestructorHandler.MaxBarrelsPerOwnerCap,
            DefiladedDestructorHandler.ClampMaxBarrels(int.MaxValue));
        Assert.Equal(60f, DefiladedDestructorHandler.ClampBarrelLifetime(0f));
        Assert.Equal(60f, DefiladedDestructorHandler.ClampBarrelLifetime(float.NaN));
        Assert.Equal(DefiladedDestructorHandler.MaxBarrelLifetimeSeconds,
            DefiladedDestructorHandler.ClampBarrelLifetime(1e9f));
        Assert.Equal(30f, DefiladedDestructorHandler.ClampBarrelLifetime(30f));
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
        public bool Has(LogLevel level, string fragment)
            => Entries.Any(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));
    }

    [Fact]
    public void AllRacesDisabled_ColdStart_LogsLoudError()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcs2-lows-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(racesDir, "off.json"),
            """{"key":"off_race","name":"Off","enabled":false,"skills":[]}""");
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        var logger = new CapturingLogger();

        var registry = new RaceRegistry(logger);
        registry.LoadAll(dir);

        Assert.Empty(registry.Races);
        Assert.Single(registry.DisabledRaces);
        Assert.True(logger.Has(LogLevel.Error, "NO ENABLED RACES LOADED"));
    }
}
