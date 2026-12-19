using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using WCS2.Config;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Consistency guard (WCS-66): the top-level keys of the bundled
/// <c>src/WCS2/configs/wcs.json</c> must match the <see cref="JsonPropertyNameAttribute"/>
/// names of <see cref="WcsConfig"/> exactly, so a new config field cannot be added to
/// the code without showing up in the shipped config (and dead keys cannot linger).
/// Nested blocks such as <c>telemetry.*</c> are intentionally out of scope: only the
/// top-level <c>telemetry</c> key itself is compared.
/// </summary>
public sealed class BundledWcsJsonKeysTests
{
    /// <summary>
    /// Pure set comparison behind the consistency test. Returns the keys that exist in
    /// code but are missing from the bundled JSON, and the keys that exist only in the
    /// bundled JSON, both sorted for stable failure messages.
    /// </summary>
    internal static (string[] MissingFromJson, string[] UnknownInJson) DiffKeys(
        IEnumerable<string> codeKeys,
        IEnumerable<string> jsonKeys)
    {
        var code = new HashSet<string>(codeKeys, StringComparer.Ordinal);
        var json = new HashSet<string>(jsonKeys, StringComparer.Ordinal);

        string[] missing = code.Except(json).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        string[] unknown = json.Except(code).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        return (missing, unknown);
    }

    private static string FindBundledWcsJson()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "configs", "wcs.json");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            "Could not locate bundled src/WCS2/configs/wcs.json from test base directory.");
    }

    private static string[] TopLevelJsonPropertyNames()
    {
        // Only WcsConfig's own properties: the nested TelemetryConfig fields
        // (enabled, endpoint, ...) are not top-level keys and stay out of scope.
        return typeof(WcsConfig)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .ToArray();
    }

    [Fact]
    public void BundledWcsJson_TopLevelKeys_MatchWcsConfigProperties()
    {
        string[] codeKeys = TopLevelJsonPropertyNames();
        Assert.NotEmpty(codeKeys);

        // A duplicated JsonPropertyName would silently shadow a config field.
        string[] duplicates = codeKeys
            .GroupBy(k => k, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        Assert.True(duplicates.Length == 0,
            $"Duplicate JsonPropertyName values on WcsConfig: {string.Join(", ", duplicates)}");

        using var doc = JsonDocument.Parse(
            File.ReadAllText(FindBundledWcsJson()),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        string[] jsonKeys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray();

        var (missing, unknown) = DiffKeys(codeKeys, jsonKeys);
        Assert.True(missing.Length == 0 && unknown.Length == 0,
            "Bundled configs/wcs.json is out of sync with WcsConfig. " +
            $"Missing from wcs.json: [{string.Join(", ", missing)}]. " +
            $"Unknown in wcs.json (no WcsConfig property): [{string.Join(", ", unknown)}].");
    }

    [Fact]
    public void DiffKeys_ReportsKeysPresentOnOnlyOneSide()
    {
        var (missing, unknown) = DiffKeys(
            codeKeys: ["kill_xp", "new_option", "telemetry"],
            jsonKeys: ["kill_xp", "telemetry", "dead_key"]);

        Assert.Equal(["new_option"], missing);
        Assert.Equal(["dead_key"], unknown);
    }

    [Fact]
    public void DiffKeys_IdenticalSets_ReportNoDifference()
    {
        var (missing, unknown) = DiffKeys(
            codeKeys: ["kill_xp", "telemetry"],
            jsonKeys: ["telemetry", "kill_xp"]);

        Assert.Empty(missing);
        Assert.Empty(unknown);
    }
}
