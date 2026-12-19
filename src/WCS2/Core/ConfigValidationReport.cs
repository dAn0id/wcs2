namespace WCS2.Core;

/// <summary>
/// Severity level for a single configuration validation finding.
/// </summary>
public enum ConfigValidationSeverity
{
    Warning,
    Error
}

/// <summary>
/// Structured diagnostic emitted during dry-run configuration validation (<c>wcs_reload validate</c>),
/// pinpointing the relative config file and field/path that triggered the warning or error.
/// </summary>
public sealed record ConfigValidationIssue(
    ConfigValidationSeverity Severity,
    string File,
    string Field,
    string Message)
{
    public string FormatLine()
    {
        string tag = Severity == ConfigValidationSeverity.Error ? "ERROR" : "WARN";
        return $"[{tag}] {File} ({Field}): {Message}";
    }
}

/// <summary>
/// Immutable result of validating a WCS2 config directory against the skill engine using
/// a disposable <see cref="RaceRegistry"/> without mutating live plugin state or player sessions.
/// </summary>
public sealed class ConfigValidationReport
{
    public ConfigValidationReport(
        int raceCount,
        int categoryCount,
        int itemCount,
        int skippedRaceFiles,
        IReadOnlyList<ConfigValidationIssue> issues,
        int disabledRaceCount = 0)
    {
        RaceCount = raceCount;
        CategoryCount = categoryCount;
        ItemCount = itemCount;
        SkippedRaceFiles = skippedRaceFiles;
        DisabledRaceCount = disabledRaceCount;
        Issues = issues;

        int errors = 0;
        int warnings = 0;
        for (int i = 0; i < issues.Count; i++)
        {
            if (issues[i].Severity == ConfigValidationSeverity.Error)
                errors++;
            else
                warnings++;
        }

        ErrorCount = errors;
        WarningCount = warnings;
    }

    public int RaceCount { get; }
    public int CategoryCount { get; }
    public int ItemCount { get; }
    public int SkippedRaceFiles { get; }
    public int DisabledRaceCount { get; }
    public IReadOnlyList<ConfigValidationIssue> Issues { get; }
    public int ErrorCount { get; }
    public int WarningCount { get; }
    public bool IsClean => ErrorCount == 0 && WarningCount == 0;

    public string FormatSummary()
    {
        string disabledPart = DisabledRaceCount > 0 ? $", {DisabledRaceCount} disabled" : string.Empty;
        if (IsClean)
        {
            return $"Validation OK: {RaceCount} races ({CategoryCount} categories{disabledPart}), {ItemCount} items — 0 errors, 0 warnings. Live state unchanged.";
        }

        string skippedPart = SkippedRaceFiles > 0 ? $", {SkippedRaceFiles} skipped" : string.Empty;
        return $"Validation finished: {RaceCount} races ({CategoryCount} categories{disabledPart}), {ItemCount} items{skippedPart} — {ErrorCount} error(s), {WarningCount} warning(s). Live state unchanged.";
    }

    public IReadOnlyList<string> FormatLines(int maxIssues = 0)
    {
        var lines = new List<string>(Issues.Count + 2) { FormatSummary() };
        int limit = maxIssues > 0 ? Math.Min(maxIssues, Issues.Count) : Issues.Count;
        for (int i = 0; i < limit; i++)
            lines.Add(Issues[i].FormatLine());

        if (limit < Issues.Count)
            lines.Add($"... and {Issues.Count - limit} more issue(s).");

        return lines;
    }
}
