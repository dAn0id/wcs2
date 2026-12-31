using System.Text.RegularExpressions;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Consistency tests ensuring every registered <c>css_*</c> player chat command in
/// <c>WcsPlugin.cs</c> is documented in <see cref="WcsMenuService.HelpLines"/> or
/// explicitly justified on the allowlist (WCS-72).
/// </summary>
public sealed class HelpCommandsConsistencyTests
{
    private static readonly Regex RegisteredCssCommandRegex =
        new(@"AddCommand\(\s*""(css_[a-z0-9_]+)""", RegexOptions.Compiled);

    private static readonly Regex HelpBangCommandRegex =
        new(@"!([a-z0-9_]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Commands intentionally omitted from the compact player !wcshelp lines (with reasons).
    private static readonly HashSet<string> AllowlistedCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "css_wcshelp",     // self-referential: caller already ran !wcshelp
        "css_wcsmenu",     // alias of !wcs
        "css_wcssettings", // alias of !settings
        "css_levelbank",   // alias of !wcsbank / !bank
        "css_wcsadmin",    // admin-only menu
        "css_rifttest",    // root-only Workshop particle diagnostic
        "css_ultimate",    // console bind alias covered by the Console Binds line
        "css_ability"      // console bind alias covered by the Console Binds line
    };

    public static IReadOnlyList<string> FindUndocumentedCommands(
        IEnumerable<string> registeredCssCommands,
        IEnumerable<string> helpLines,
        ISet<string> allowlist)
    {
        var mentionedInHelp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in helpLines)
        {
            foreach (Match m in HelpBangCommandRegex.Matches(line))
                mentionedInHelp.Add("css_" + m.Groups[1].Value);
        }

        return registeredCssCommands
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(cmd => !mentionedInHelp.Contains(cmd) && !allowlist.Contains(cmd))
            .OrderBy(cmd => cmd, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string FindWcsPluginSourcePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "WCS2", "WcsPlugin.cs");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate src/WCS2/WcsPlugin.cs from test base directory.");
    }

    [Fact]
    public void AllRegisteredCssCommands_AreDocumentedInPrintHelpOrAllowlisted()
    {
        string pluginSource = File.ReadAllText(FindWcsPluginSourcePath());
        var registered = RegisteredCssCommandRegex
            .Matches(pluginSource)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(registered);

        var undocumented = FindUndocumentedCommands(registered, WcsMenuService.HelpLines, AllowlistedCommands);
        Assert.True(
            undocumented.Count == 0,
            $"Registered css_* commands missing from WcsMenuService.HelpLines (and not allowlisted): {string.Join(", ", undocumented)}");

        // Ensure no stale allowlist entries linger if a command is ever removed
        var registeredSet = new HashSet<string>(registered, StringComparer.OrdinalIgnoreCase);
        var staleAllowlist = AllowlistedCommands.Where(c => !registeredSet.Contains(c)).ToList();
        Assert.True(
            staleAllowlist.Count == 0,
            $"Stale entries in AllowlistedCommands that are no longer registered in WcsPlugin.cs: {string.Join(", ", staleAllowlist)}");
    }

    [Fact]
    public void GenericStatsCommands_AreNotRegisteredByDefault()
    {
        // !rank / !session / !top / !top10 collide with stats plugins
        // (gameWE, HLstatsX); allow an explicit opt-in for !session.
        string pluginSource = File.ReadAllText(FindWcsPluginSourcePath());
        var registered = RegisteredCssCommandRegex
            .Matches(pluginSource)
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.False(new WCS2.Menus.MenuSettings().SessionAlias);
        Assert.Matches(@"if \(_menus.Catalog.Settings.SessionAlias\)\s+GuardedAddCommand\(""css_session""", pluginSource);
        foreach (string generic in new[] { "css_rank", "css_top", "css_top10" })
            Assert.DoesNotContain(generic, registered);

        foreach (string wcs in new[] { "css_wcsrank", "css_wcssession", "css_wcstop", "css_showxp" })
            Assert.Contains(wcs, registered);
    }

    [Fact]
    public void FindUndocumentedCommands_ReportsMissingCommandWhenNotInHelpOrAllowlist()
    {
        var undocumented = FindUndocumentedCommands(
            ["css_wcs", "css_wcsadmin", "css_newfeature"],
            ["Chat: !wcs"],
            AllowlistedCommands);

        Assert.Equal(["css_newfeature"], undocumented);
    }
}
