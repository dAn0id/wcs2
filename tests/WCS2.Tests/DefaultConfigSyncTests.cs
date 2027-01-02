using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// wcs_sync_defaults decision logic: keyword classification, path-traversal
/// rejection, default-config matching precedence, syncable enumeration and
/// pending-list formatting.
/// </summary>
public sealed class DefaultConfigSyncTests : IDisposable
{
    private readonly string _moduleDir;

    public DefaultConfigSyncTests()
    {
        _moduleDir = Path.Combine(Path.GetTempPath(), "wcs2-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_moduleDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_moduleDir, recursive: true); } catch { /* temp cleanup */ }
    }

    private static RaceRegistry.DefaultConfigDiff Diff(string rel, string display, bool isNew = true)
        => new(rel, display, "/src/" + rel, "/dst/" + rel, isNew);

    [Theory]
    [InlineData("", SyncDefaultsAction.List)]
    [InlineData("list", SyncDefaultsAction.List)]
    [InlineData("LIST", SyncDefaultsAction.List)]
    [InlineData("patch", SyncDefaultsAction.Patch)]
    [InlineData("Patch", SyncDefaultsAction.Patch)]
    [InlineData("all", SyncDefaultsAction.LegacyAll)]
    [InlineData("ALL", SyncDefaultsAction.LegacyAll)]
    [InlineData("replace", SyncDefaultsAction.InstallAll)]
    [InlineData("replace trickster", SyncDefaultsAction.InstallOne)]
    [InlineData("diff trickster", SyncDefaultsAction.Diff)]
    [InlineData("reviewed", SyncDefaultsAction.Reviewed)]
    [InlineData("reject items", SyncDefaultsAction.Reject)]
    [InlineData("reject ../items", SyncDefaultsAction.InvalidName)]
    [InlineData("patch all", SyncDefaultsAction.Patch)]
    [InlineData("patch races", SyncDefaultsAction.Patch)]
    [InlineData("patch items", SyncDefaultsAction.Patch)]
    [InlineData("patch trickster", SyncDefaultsAction.Patch)]
    [InlineData("patch ../outside", SyncDefaultsAction.InvalidName)]
    [InlineData("patch all extra", SyncDefaultsAction.InvalidName)]
    [InlineData("barbarian", SyncDefaultsAction.InstallOne)]
    [InlineData("races/barbarian.json", SyncDefaultsAction.InstallOne)]
    [InlineData("../secret", SyncDefaultsAction.InvalidName)]
    [InlineData("/etc/passwd", SyncDefaultsAction.InvalidName)]
    public void Classify_KeywordsAndNames(string arg, SyncDefaultsAction expected)
        => Assert.Equal(expected, DefaultConfigSync.Classify(arg));

    [Theory]
    [InlineData("barbarian", true)]
    [InlineData("races/barbarian", true)]
    [InlineData("races\\barbarian.json", true)]
    [InlineData("items.json", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("..", false)]
    [InlineData("../wcs.json", false)]
    [InlineData("races/../../wcs.json", false)]
    [InlineData("./barbarian", false)]
    [InlineData("races//barbarian", false)]
    [InlineData("/barbarian", false)]
    [InlineData("barbarian/", false)]
    [InlineData("C:/windows/win.ini", false)]
    [InlineData("races:barbarian", false)]
    [InlineData("barbarian\0.json", false)]
    public void IsSafeQuery_RejectsTraversalAndRootedPaths(string query, bool expected)
        => Assert.Equal(expected, DefaultConfigSync.IsSafeQuery(query));

    [Fact]
    public void FindMatching_ExactRelativePathWithOrWithoutExtension()
    {
        var candidates = new List<RaceRegistry.DefaultConfigDiff>
        {
            Diff("items.json", "items.json (Shop Items)"),
            Diff("races/barbarian.json", "barbarian.json"),
        };
        Assert.Equal("races/barbarian.json",
            DefaultConfigSync.FindMatching("races/barbarian", candidates)?.RelativePath);
        Assert.Equal("races/barbarian.json",
            DefaultConfigSync.FindMatching("RACES\\BARBARIAN.JSON", candidates)?.RelativePath);
        Assert.Equal("items.json",
            DefaultConfigSync.FindMatching("items", candidates)?.RelativePath);
    }

    [Fact]
    public void FindMatching_StemMatchAndExactPathPrecedence()
    {
        var candidates = new List<RaceRegistry.DefaultConfigDiff>
        {
            Diff("races/items.json", "items.json"),
            Diff("items.json", "items.json (Shop Items)"),
        };
        // Exact path "items" -> shop items, not the race named items.
        Assert.Equal("items.json", DefaultConfigSync.FindMatching("items", candidates)?.RelativePath);
        Assert.Equal("races/items.json",
            DefaultConfigSync.FindMatching("races/items", candidates)?.RelativePath);
    }

    [Fact]
    public void FindMatching_UnknownReturnsNull()
    {
        var candidates = new List<RaceRegistry.DefaultConfigDiff> { Diff("races/barbarian.json", "barbarian.json") };
        Assert.Null(DefaultConfigSync.FindMatching("paladin", candidates));
        Assert.Null(DefaultConfigSync.FindMatching("barbarian", []));
    }

    [Fact]
    public void EnumerateSyncable_OnlyItemsAndRacesWithNewFlag()
    {
        string defaults = Path.Combine(_moduleDir, "defaults", "configs");
        Directory.CreateDirectory(Path.Combine(defaults, "races"));
        Directory.CreateDirectory(Path.Combine(_moduleDir, "configs", "races"));
        File.WriteAllText(Path.Combine(defaults, "items.json"), "{}");
        File.WriteAllText(Path.Combine(defaults, "races", "barbarian.json"), "{}");
        File.WriteAllText(Path.Combine(defaults, "races", "archmage.json"), "{}");
        File.WriteAllText(Path.Combine(defaults, "races", "notes.txt"), "not json");
        File.WriteAllText(Path.Combine(defaults, "wcs.json"), "{}");
        // barbarian already exists live -> not new; archmage/items are new.
        File.WriteAllText(Path.Combine(_moduleDir, "configs", "races", "barbarian.json"), "{}");

        var syncable = DefaultConfigSync.EnumerateSyncable(_moduleDir);

        Assert.Equal(3, syncable.Count);
        Assert.Equal("items.json", syncable[0].RelativePath);
        Assert.True(syncable[0].IsNew);
        var barbarian = syncable.Single(d => d.RelativePath.EndsWith("barbarian.json"));
        Assert.False(barbarian.IsNew);
        Assert.True(syncable.Single(d => d.RelativePath.EndsWith("archmage.json")).IsNew);
        Assert.DoesNotContain(syncable, d => d.RelativePath.Contains("wcs.json"));
        Assert.DoesNotContain(syncable, d => d.RelativePath.Contains("notes"));
    }

    [Fact]
    public void EnumerateSyncable_MissingDefaultsDir_Empty()
    {
        Assert.Empty(DefaultConfigSync.EnumerateSyncable(_moduleDir));
    }

    [Theory]
    [InlineData("races/barbarian.json", "barbarian.json", true, "  [NEW] races/barbarian.json")]
    [InlineData("races/barbarian.json", "barbarian.json", false, "  [UPDATED] races/barbarian.json")]
    [InlineData("items.json", "items.json (Shop Items)", true, "  [NEW] items.json (Shop Items)")]
    [InlineData("races/barbarian.json", "Barbarian (Race)", false, "  [UPDATED] races/barbarian.json (Barbarian (Race))")]
    public void FormatPendingLine_TagAndLabel(string rel, string display, bool isNew, string expected)
        => Assert.Equal(expected, DefaultConfigSync.FormatPendingLine(Diff(rel, display, isNew)));

    [Fact]
    public void OutcomeMessages_ExactWording()
    {
        Assert.Equal("Pending default configs (3):", DefaultConfigSync.FormatPendingHeader(3));
        Assert.Contains("wcs_sync_defaults patch", DefaultConfigSync.PendingListFooter);
        Assert.Equal("Invalid config name '../x' (path traversal and rooted paths are not allowed).",
            DefaultConfigSync.FormatInvalidName("../x"));
        Assert.Equal("No default config matched 'paladin'. Run 'wcs_sync_defaults list' to see pending defaults.",
            DefaultConfigSync.FormatNoMatch("paladin"));
        Assert.Equal("Patching wcs.json failed: boom", DefaultConfigSync.FormatPatchFailed("boom"));
        Assert.Equal(
            "Patched wcs.json with 2 missing default key(s) (a, b), backup in wcs.json.bak, and reloaded WCS2.",
            DefaultConfigSync.FormatPatchSuccess(["a", "b"]));
        Assert.Equal("Installed 4 default config(s) and reloaded WCS2 (21 races, 34 items).",
            DefaultConfigSync.FormatInstallAllSuccess(4, 21, 34));
        Assert.Equal("Installed default config 'races/barbarian.json' and reloaded WCS2 (21 races, 34 items).",
            DefaultConfigSync.FormatInstallOneSuccess("races\\barbarian.json", 21, 34));
        Assert.Equal("Failed installing default config 'races/barbarian.json'. Check server logs.",
            DefaultConfigSync.FormatInstallOneFailed("races\\barbarian.json"));
    }
}
