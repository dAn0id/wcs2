using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class FilteringLoggerTests
{
    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    [Theory]
    [InlineData("debug", LogLevel.Debug, "debug", true)]
    [InlineData("DEBUG", LogLevel.Debug, "debug", true)]
    [InlineData("info", LogLevel.Information, "info", true)]
    [InlineData(" Info ", LogLevel.Information, "info", true)]
    [InlineData("warn", LogLevel.Warning, "warn", true)]
    [InlineData("error", LogLevel.Error, "error", true)]
    [InlineData("verbose", LogLevel.Information, "info", false)]
    [InlineData("", LogLevel.Information, "info", false)]
    [InlineData(null, LogLevel.Information, "info", false)]
    public void TryParseLevel_HandlesCanonicalValuesAndFallback(
        string? raw,
        LogLevel expectedLevel,
        string expectedCanonical,
        bool expectedOk)
    {
        bool ok = FilteringLogger.TryParseLevel(raw, out var level, out var canonical);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedLevel, level);
        Assert.Equal(expectedCanonical, canonical);
    }

    [Theory]
    [InlineData("debug", new[] { LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical })]
    [InlineData("info", new[] { LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical })]
    [InlineData("warn", new[] { LogLevel.Warning, LogLevel.Error, LogLevel.Critical })]
    [InlineData("error", new[] { LogLevel.Error, LogLevel.Critical })]
    public void FilteringLogger_ForwardsOnlyMessagesAtOrAboveConfiguredLevel(
        string configuredLevel,
        LogLevel[] expectedForwarded)
    {
        var inner = new RecordingLogger();
        var logger = new FilteringLogger(inner, configuredLevel);

        logger.LogTrace("trace");
        logger.LogDebug("debug");
        logger.LogInformation("info");
        logger.LogWarning("warn");
        logger.LogError("error");
        logger.LogCritical("critical");

        Assert.Equal(expectedForwarded, inner.Entries.Select(e => e.Level).ToArray());
    }

    [Fact]
    public void FilteringLogger_AppliesLiveReloadLevelSwitchToExistingReferences()
    {
        var inner = new RecordingLogger();
        var shared = new FilteringLogger(inner, "warn");
        ILogger downstreamRef = shared;

        downstreamRef.LogInformation("hidden-before-reload");
        downstreamRef.LogDebug("hidden-debug-before-reload");
        downstreamRef.LogWarning("visible-warn");
        Assert.Single(inner.Entries);

        // Simulate wcs_reload switching log_level to "debug"
        shared.SetMinimumLevel("debug");
        downstreamRef.LogDebug("visible-debug-after-reload");
        downstreamRef.LogInformation("visible-info-after-reload");

        Assert.Equal(3, inner.Entries.Count);
        Assert.Equal("visible-debug-after-reload", inner.Entries[1].Message);
        Assert.Equal("visible-info-after-reload", inner.Entries[2].Message);

        // Switch to "error" — warnings stop, errors/criticals still pass
        shared.SetMinimumLevel("error");
        downstreamRef.LogWarning("hidden-warn-at-error");
        downstreamRef.LogError("visible-error-at-error");

        Assert.Equal(4, inner.Entries.Count);
        Assert.Equal("visible-error-at-error", inner.Entries[3].Message);
    }

    [Fact]
    public void WcsConfig_LogLevelDefaultsToInfo_NormalizesAndFallsBackWithWarning()
    {
        var defaults = new WcsConfig();
        Assert.Equal("info", defaults.LogLevel);

        var normalized = new WcsConfig { LogLevel = " WARN " };
        var warnings = new List<string>();
        normalized.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal("warn", normalized.LogLevel);
        Assert.DoesNotContain("log_level", warnings);

        var invalid = new WcsConfig { LogLevel = "trace" };
        invalid.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal("info", invalid.LogLevel);
        Assert.Contains("log_level", warnings);
    }
}
