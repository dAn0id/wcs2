using Microsoft.Extensions.Logging;

namespace WCS2.Core;

/// <summary>
/// Thread-safe <see cref="ILogger"/> wrapper that filters log entries below a runtime-configurable
/// <see cref="LogLevel"/> threshold (<c>log_level</c> in <c>wcs.json</c>). Supports live threshold
/// updates on <c>wcs_reload</c> without reconstructing downstream services.
/// </summary>
public sealed class FilteringLogger : ILogger
{
    public const string DefaultLevelName = "info";

    private readonly ILogger _inner;
    private volatile int _minLevel;

    public FilteringLogger(ILogger inner, LogLevel minimumLevel = LogLevel.Information)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _minLevel = (int)minimumLevel;
    }

    public FilteringLogger(ILogger inner, string? levelName)
        : this(inner, ParseLevel(levelName))
    {
    }

    public LogLevel MinimumLevel
    {
        get => (LogLevel)_minLevel;
        set => _minLevel = (int)value;
    }

    /// <summary>Updates the active threshold from a config value (falls back to <see cref="LogLevel.Information"/>).</summary>
    public LogLevel SetMinimumLevel(string? levelName)
    {
        LogLevel parsed = ParseLevel(levelName);
        _minLevel = (int)parsed;
        return parsed;
    }

    /// <summary>
    /// Parses a configured <c>log_level</c> value (<c>debug</c>, <c>info</c>, <c>warn</c>, <c>error</c>,
    /// case-insensitive) into its canonical lowercase name and <see cref="LogLevel"/>.
    /// </summary>
    public static bool TryParseLevel(string? raw, out LogLevel level, out string canonicalName)
    {
        switch (raw?.Trim().ToLowerInvariant())
        {
            case "debug":
                level = LogLevel.Debug;
                canonicalName = "debug";
                return true;
            case "info":
                level = LogLevel.Information;
                canonicalName = "info";
                return true;
            case "warn":
                level = LogLevel.Warning;
                canonicalName = "warn";
                return true;
            case "error":
                level = LogLevel.Error;
                canonicalName = "error";
                return true;
            default:
                level = LogLevel.Information;
                canonicalName = DefaultLevelName;
                return false;
        }
    }

    public static LogLevel ParseLevel(string? raw)
        => TryParseLevel(raw, out var level, out _) ? level : LogLevel.Information;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        => _inner.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel)
        => logLevel != LogLevel.None
           && (int)logLevel >= _minLevel
           && _inner.IsEnabled(logLevel);

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        _inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
