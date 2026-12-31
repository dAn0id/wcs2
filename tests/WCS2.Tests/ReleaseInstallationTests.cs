using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Core;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public sealed class ReleaseInstallationTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wcs2-release-");
    private readonly RaceRegistry registry = new(NullLogger.Instance);
    private string Module => Path.Combine(root.FullName, "module");
    private string Staging => Path.Combine(root.FullName, "staging");
    private string Archive => Path.Combine(root.FullName, "release.zip");

    public void Dispose() => root.Delete(true);

    private void Write(string relative, string value)
    {
        var path = Path.Combine(Module, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, value);
    }

    private static void Add(ZipArchive zip, string path, string value)
    {
        using var writer = new StreamWriter(zip.CreateEntry(path).Open());
        writer.Write(value);
    }

    [Theory]
    [InlineData("WCS2/")]
    [InlineData("")]
    public void UpdateThenStartup_PreservesLiveSettingsAndRefreshesBundledTools(string prefix)
    {
        Write("WCS2.dll", "old");
        Write("configs/items.json", "[]");
        Write("data/stats.db", "player data");
        Write("configs/races/builder.html", "old editor");
        Write("configs/helper.py", "old script");
        using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create))
        {
            Add(zip, prefix + "WCS2.dll", "new");
            Add(zip, prefix + "WCS2.pdb", "symbols");
            Add(zip, prefix + "lib/helper.dll", "dependency");
            Add(zip, prefix + "configs/items.json", "ignore");
            Add(zip, prefix + "data/stats.db", "ignore");
            Add(zip, prefix + "defaults/configs/items.json", """[{"key":"orb","cost":500}]""");
            Add(zip, prefix + "defaults/configs/races/builder.html", "new editor");
            Add(zip, prefix + "defaults/configs/helper.py", "new script");
            Add(zip, prefix + "defaults/configs/races/test.json", """{"key":"test","name":"Test"}""");
            Add(zip, prefix + "lib/__pycache__/helper.pyc", "cache");
            if (prefix != "") Add(zip, "README.md", "outside plugin");
        }

        Assert.Equal(7, UpdateService.ExtractAndValidateArchive(Archive, Staging, NullLogger.Instance, out var error));
        Assert.Null(error);
        Assert.False(Directory.Exists(Path.Combine(Staging, "configs")));
        Assert.False(Directory.Exists(Path.Combine(Staging, "data")));
        Assert.Equal(7, UpdateService.ApplyExtractedFilesAtomically(Staging, Module, null, null));
        registry.EnsureConfigsSeeded(Module);
        registry.EnsureConfigsSeeded(Module);

        string Read(string path) => File.ReadAllText(Path.Combine(Module, path));
        Assert.Equal("new", Read("WCS2.dll"));
        Assert.Equal("dependency", Read("lib/helper.dll"));
        Assert.Equal("symbols", Read("WCS2.pdb"));
        Assert.Equal("[]", Read("configs/items.json"));
        Assert.Equal("player data", Read("data/stats.db"));
        Assert.Equal("new editor", Read("configs/races/builder.html"));
        Assert.Equal("new script", Read("configs/helper.py"));
        Assert.Equal(Read("defaults/configs/races/test.json"), Read("configs/races/test.json"));
        Assert.Empty(Directory.GetFiles(Module, "*.tmp", SearchOption.AllDirectories));
        if (OperatingSystem.IsLinux())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(Module, "configs/helper.py")).HasFlag(UnixFileMode.UserExecute));
            Assert.False(File.GetUnixFileMode(Path.Combine(Module, "configs/races/builder.html")).HasFlag(UnixFileMode.UserExecute));
        }
        var diff = Assert.Single(registry.GetDefaultConfigDiffs(Module));
        Assert.False(diff.IsNew);
        Assert.Equal("items.json", diff.RelativePath);
        Assert.True(registry.InstallDefaultConfig(Module, diff));
        Assert.Equal(500, registry.GetItem("orb")?.Cost);
        Assert.Empty(registry.GetDefaultConfigDiffs(Module));
    }

    [Fact]
    public void BulkInstall_OnlyReplacesChangedDefaultsAndLeavesCustomRacesAlone()
    {
        Write("configs/races/custom.json", """{"key":"custom","name":"Custom"}""");
        Write("configs/races/keep.json", "{\r\n\"key\":\"keep\"}\r\n");
        Write("defaults/configs/races/keep.json", "{\n\"key\":\"keep\"}");
        Write("defaults/configs/races/added.json", """{"key":"added","name":"Added"}""");
        Write("defaults/configs/items.json", """[{"key":"belt","cost":1800}]""");
        Write("configs/items.json", "[]");
        var changes = registry.GetDefaultConfigDiffs(Module);
        Assert.Equal(2, changes.Count);
        Assert.Equal("added.json", Assert.Single(changes, c => c.IsNew).DisplayName);
        Assert.Equal(2, registry.InstallAllDefaultConfigs(Module));
        Assert.Equal(1800, registry.GetItem("belt")?.Cost);
        Assert.Equal("Custom", registry.GetRace("custom")?.Name);
        Assert.Equal("Added", registry.GetRace("added")?.Name);
        Assert.Equal(0, registry.InstallAllDefaultConfigs(Module));
    }

    [Fact]
    public void SymlinkedSubdirectory_RefusesInstallAndWritesNothingOutside()
    {
        Write("WCS2.dll", "old");
        string outside = Path.Combine(root.FullName, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "helper.dll"), "outside original");
        Directory.CreateDirectory(Module);
        Directory.CreateSymbolicLink(Path.Combine(Module, "lib"), outside);

        Directory.CreateDirectory(Path.Combine(Staging, "lib"));
        File.WriteAllText(Path.Combine(Staging, "WCS2.dll"), "new");
        File.WriteAllText(Path.Combine(Staging, "lib", "helper.dll"), "dependency");

        var ex = Assert.Throws<InvalidOperationException>(
            () => UpdateService.ApplyExtractedFilesAtomically(Staging, Module, null, null));
        Assert.Contains("linked directory", ex.Message);
        // Nothing was installed anywhere: validation aborts before any write.
        Assert.Equal("old", File.ReadAllText(Path.Combine(Module, "WCS2.dll")));
        Assert.Equal("outside original", File.ReadAllText(Path.Combine(outside, "helper.dll")));
        Assert.Empty(Directory.GetFiles(outside, "*.tmp"));
        Assert.Empty(Directory.GetFiles(outside, "*.bak"));
    }

    [Fact]
    public void NestedSymlinkedSubdirectory_RefusesInstall()
    {
        string outside = Path.Combine(root.FullName, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(Path.Combine(Module, "defaults"));
        Directory.CreateSymbolicLink(Path.Combine(Module, "defaults", "configs"), outside);

        Directory.CreateDirectory(Path.Combine(Staging, "defaults", "configs"));
        File.WriteAllText(Path.Combine(Staging, "WCS2.dll"), "new");
        File.WriteAllText(Path.Combine(Staging, "defaults", "configs", "items.json"), "[]");

        Assert.Throws<InvalidOperationException>(
            () => UpdateService.ApplyExtractedFilesAtomically(Staging, Module, null, null));
        Assert.False(File.Exists(Path.Combine(outside, "items.json")));
        Assert.False(File.Exists(Path.Combine(Module, "WCS2.dll")));
    }

    [Fact]
    public void SymlinkedFile_IsReplacedItselfAndTargetStaysUntouched()
    {
        string outside = Path.Combine(root.FullName, "outside.txt");
        File.WriteAllText(outside, "outside original");
        Directory.CreateDirectory(Module);
        File.CreateSymbolicLink(Path.Combine(Module, "notes.txt"), outside);

        Directory.CreateDirectory(Staging);
        File.WriteAllText(Path.Combine(Staging, "WCS2.dll"), "new");
        File.WriteAllText(Path.Combine(Staging, "notes.txt"), "release notes");

        Assert.Equal(2, UpdateService.ApplyExtractedFilesAtomically(Staging, Module, null, null));
        Assert.Equal("release notes", File.ReadAllText(Path.Combine(Module, "notes.txt")));
        Assert.Null(new FileInfo(Path.Combine(Module, "notes.txt")).LinkTarget);
        Assert.Equal("outside original", File.ReadAllText(outside));
    }

    [Fact]
    public void IncompleteRelease_StopsBeforeStaging()
    {
        using (var zip = ZipFile.Open(Archive, ZipArchiveMode.Create))
            Add(zip, "WCS2/WCS2.pdb", "symbols");
        Assert.Equal(0, UpdateService.ExtractAndValidateArchive(Archive, Staging, NullLogger.Instance, out var error));
        Assert.Contains("WCS2.dll", error);
        Assert.False(Directory.Exists(Staging));
    }
}
