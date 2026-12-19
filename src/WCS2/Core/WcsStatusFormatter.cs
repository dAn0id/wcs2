using System.Globalization;

namespace WCS2.Core;

/// <summary>
/// Immutable diagnostic snapshot for the <c>wcs_status</c> support command (WCS-41).
/// Intentionally excludes secrets, tokens, SteamIDs, and telemetry details.
/// </summary>
public sealed record WcsStatusSnapshot(
    string Version,
    int RaceCount,
    int CategoryCount,
    int ItemCount,
    string DefaultRaceKey,
    bool DefaultRacePresent,
    string DatabaseFileName,
    long? DatabaseSizeBytes,
    bool NativeTraceEnabled,
    bool NativeTraceAvailable,
    int LoadedSessions,
    int TotalSessions);

/// <summary>
/// Pure formatter and safe file-stat helper for <c>wcs_status</c> (WCS-41).
/// </summary>
public static class WcsStatusFormatter
{
    /// <summary>
    /// Safely reads the byte length of <paramref name="filePath"/>, returning
    /// <c>null</c> if the file is missing or cannot be stat'd (never throws).
    /// </summary>
    public static long? TryStatFileSize(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        try
        {
            var info = new FileInfo(filePath);
            return info.Exists ? info.Length : null;
        }
        catch
        {
            return null;
        }
    }

    public static string SafeDatabaseFileName(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return "unknown";

        try
        {
            string name = Path.GetFileName(filePath);
            return string.IsNullOrWhiteSpace(name) ? "unknown" : name;
        }
        catch
        {
            return "unknown";
        }
    }

    public static string FormatSize(long? sizeBytes)
    {
        if (sizeBytes is null || sizeBytes.Value < 0)
            return "unknown";

        long bytes = sizeBytes.Value;
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F1} KB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):F2} MB");
    }

    public static string FormatTracerState(bool enabled, bool available)
        => !enabled ? "disabled" : (available ? "active" : "degraded");

    public static IReadOnlyList<string> FormatLines(WcsStatusSnapshot s)
    {
        string defaultKey = string.IsNullOrWhiteSpace(s.DefaultRaceKey) ? "(none)" : s.DefaultRaceKey;
        string defaultState = s.DefaultRacePresent ? "ok" : "MISSING";
        string dbName = string.IsNullOrWhiteSpace(s.DatabaseFileName) ? "unknown" : s.DatabaseFileName;
        string dbSize = FormatSize(s.DatabaseSizeBytes);
        string tracer = FormatTracerState(s.NativeTraceEnabled, s.NativeTraceAvailable);

        return
        [
            $"[WCS2] Status v{s.Version}",
            $"[WCS2] Content: {s.RaceCount} races ({s.CategoryCount} categories), {s.ItemCount} items | default_race={defaultKey} ({defaultState})",
            $"[WCS2] Database: {dbName} ({dbSize})",
            $"[WCS2] Tracer: {tracer} | Sessions: {s.LoadedSessions}/{s.TotalSessions} loaded"
        ];
    }
}
