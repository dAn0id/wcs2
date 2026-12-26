using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public sealed class WorkshopMigrationTests : IDisposable
{
    private const string Item = WorkshopMigration.Item;
    private const string Old = $"mm_client_extra_addons \"1,{Item}\" // HUD\r\nmm_extra_addons \"2\"\r\n";
    private const string New = $"mm_client_extra_addons \"1\" // HUD\r\nmm_extra_addons \"2,{Item}\"\r\n";
    private readonly string _game = Directory.CreateTempSubdirectory("wcs-workshop-").FullName;
    private readonly string _path;

    public WorkshopMigrationTests()
    {
        _path = Path.Combine(_game, "cfg", "multiaddonmanager", "multiaddonmanager.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Directory.CreateDirectory(Path.Combine(_game, "configs"));
    }

    public void Dispose() => Directory.Delete(_game, true);

    [Theory]
    [InlineData("game")]
    [InlineData("game/bin/linuxsteamrt64")]
    [InlineData("game/csgo")]
    public void AmpWorkshopCheckAndFixUseTheActivePluginInstance(string enginePath)
    {
        string instance = Path.Combine(_game, "CS2WCS01", "counter-strike2", "730");
        string csgo = Path.Combine(instance, "game", "csgo");
        string module = Path.Combine(csgo, "addons", "counterstrikesharp", "plugins", "WCS2");
        Directory.CreateDirectory(module);
        string dir = Directory.CreateDirectory(Path.Combine(csgo, "cfg", "multiaddonmanager")).FullName;
        string config = Path.Combine(dir, "multiaddonmanager.cfg");
        const string enabled = "mm_addon_mount_download\t\t\t1\t\t// Whether to download an addon upon mounting even if it's installed\n";
        File.WriteAllText(config, enabled);
        string root = WorkshopMigration.GameRoot(Path.Combine(instance, enginePath), module);
        Assert.Equal(csgo, root);
        Assert.Equal("1", WorkshopDownloads.Configure(root, false));
        Assert.Equal("1", WorkshopDownloads.Configure(root, true));
        Assert.Empty(Directory.GetFiles(dir, "*.bak"));
        File.WriteAllText(config, enabled.Replace("1", "0"));
        Assert.Equal("1", WorkshopDownloads.Configure(root, true));
        Assert.Equal(enabled, File.ReadAllText(config));
    }

    [Fact]
    public void MissingInstanceConfigDoesNotFallBackToAnotherServer()
    {
        File.WriteAllText(_path, "mm_addon_mount_download 0");
        string module = Path.Combine(_game, "other", "csgo", "addons", "counterstrikesharp", "plugins", "WCS2");
        string root = WorkshopMigration.GameRoot(_game, module);
        var error = Assert.Throws<FileNotFoundException>(() => WorkshopDownloads.Configure(root, true));
        Assert.Equal(Path.Combine(root, "cfg", "multiaddonmanager", "multiaddonmanager.cfg"), error.FileName);
        Assert.Equal("mm_addon_mount_download 0", File.ReadAllText(_path));
    }

    [Fact]
    public void NonstandardPluginLayoutAcceptsGameOrCsgoRoot()
    {
        string csgo = Path.Combine(_game, "game", "csgo");
        Directory.CreateDirectory(Path.Combine(csgo, "cfg"));
        Assert.Equal(csgo, WorkshopMigration.GameRoot(Path.Combine(_game, "game"), "custom"));
        Assert.Equal(csgo, WorkshopMigration.GameRoot(csgo, "custom"));
    }

    [Fact]
    public void MountCheckDoesNotWriteAndFixOnlyChangesTheSetting()
    {
        const string input = Old + "// mm_addon_mount_download 0\r\nMM_Addon_mount_download \"0\" // keep\r\n";
        File.WriteAllText(_path, input, new System.Text.UTF8Encoding(true));
        var original = File.ReadAllBytes(_path);
        Assert.Equal("0", WorkshopDownloads.Configure(_game, false));
        Assert.Equal(original, File.ReadAllBytes(_path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.bak"));
        Assert.Equal("1", WorkshopDownloads.Configure(_game, true));
        Assert.Equal(input.Replace("\"0\"", "\"1\""), File.ReadAllText(_path));
        Assert.True(File.ReadAllBytes(_path).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        Assert.Equal("1", WorkshopDownloads.Configure(_game, true));
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.bak"))));
    }

    [Fact]
    public void MountMissingKeyIsAddedButMissingFileIsNotCreated()
    {
        Assert.Throws<FileNotFoundException>(() => WorkshopDownloads.Configure(_game, true));
        var result = WorkshopDownloads.Inspect("mm_extra_addons 123");
        Assert.Equal("missing", result.Status);
        Assert.Equal("mm_extra_addons 123\nmm_addon_mount_download 1\n", result.Updated);
        Assert.Equal("1", WorkshopDownloads.Inspect("mm_addon_mount_download true").Status);
    }

    [Theory]
    [InlineData("0; quit")]
    [InlineData("1\nmm_addon_mount_download 0")]
    [InlineData("foo")]
    [InlineData("0\nother 1; mm_addon_mount_download 1")]
    public void MountRejectsAmbiguousCommands(string value)
    {
        Assert.Throws<InvalidDataException>(() => WorkshopDownloads.Inspect("mm_addon_mount_download " + value));
    }

    [Theory]
    [InlineData("de_dust2", true)]
    [InlineData("workshop/123/de-example", true)]
    [InlineData("de_dust2;quit", false)]
    [InlineData("de_dust2\n", false)]
    [InlineData("../map", false)]
    [InlineData("", false)]
    public void ReloadAcceptsOnlyMapPaths(string name, bool expected) =>
        Assert.Equal(expected, WorkshopDownloads.ValidMap(name));

    [Theory]
    [InlineData("3.0.7", false)]
    [InlineData("v3.1.1", true)]
    [InlineData("3.1.0", true)]
    [InlineData("3.10.0", true)]
    public void TargetVersionSelectsMount(string version, bool full)
    {
        Assert.Equal(full, WorkshopMigration.RequiresServer(version));
        Assert.Equal(full ? New : Old, WorkshopMigration.Migrate(Old, full));
        Assert.Equal(full ? New : Old, WorkshopMigration.Migrate(New, full));
    }

    [Fact]
    public void MissingKeyDuplicatesAndOptOut()
    {
        string text = $"// {Item}\nmm_extra_addons_timeout 10\nmm_client_extra_addons \"{Item},{Item}\"";
        Assert.Equal($"// {Item}\nmm_extra_addons_timeout 10\nmm_client_extra_addons \"\"\nmm_extra_addons \"{Item}\"\n",
            WorkshopMigration.Migrate(text, true));
        Assert.Equal(New, WorkshopMigration.Migrate(New.Replace("\"1\"", $"\"1,{Item}\""), true));
        string other = $"mm_client_extra_addons \"{Item}0\"";
        Assert.Equal(other, WorkshopMigration.Migrate(other, true));
        Assert.Null(WorkshopMigration.Stage(_game, "3.1.0"));
        Assert.Throws<InvalidDataException>(() => WorkshopMigration.Migrate(Old + Old, true));
        Assert.Throws<InvalidDataException>(() => WorkshopMigration.Migrate("mm_extra_addons \"bad\"", true));
    }

    [Fact]
    public void LegacyUpdaterAndRepeatedVersionChange()
    {
        const string version = "3.1.2";
        string stamp = Path.Combine(_game, "configs", ".wcs-config-version");
        void Load() => WorkshopMigration.OnLoad(_game, _game, version, NullLogger.Instance);
        File.WriteAllText(_path, Old, System.Text.Encoding.UTF8);
        var original = File.ReadAllBytes(_path);
        Load();
        Assert.Equal(New, File.ReadAllText(_path));
        Assert.True(File.ReadAllBytes(_path).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.bak"))));
        File.WriteAllText(stamp, version);
        Load();
        Assert.Null(WorkshopMigration.Stage(_game, "3.1.0"));
        var change = WorkshopMigration.Stage(_game, "3.0.7");
        Assert.NotNull(change);
        UpdateService.ApplyFilesWithRollback([(change.SrcFile, change.DestPath)], change);
        Assert.Equal(original, File.ReadAllBytes(_path));
        File.WriteAllText(stamp, "3.0.7");
        Load();
        Assert.Equal(New, File.ReadAllText(_path));
    }

    [Fact]
    public void DirectUpgradeAndVersionRoundTripKeepSingleServerMount()
    {
        File.WriteAllText(_path, Old);
        var configStamp = Path.Combine(_game, "configs", ".wcs-config-version");
        File.WriteAllText(configStamp, "3.0.7");
        foreach (var target in new[] { "3.1.0", "3.1.5", "3.1.0" })
        {
            WorkshopMigration.OnLoad(_game, _game, target, NullLogger.Instance);
            File.WriteAllText(configStamp, target);
            Assert.Equal(New, File.ReadAllText(_path));
            Assert.Null(WorkshopMigration.Stage(_game, target));
        }
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(_path)!, "*.bak"));
    }

    [Fact]
    public void ConcurrentAdminEditAbortsInstall()
    {
        File.WriteAllText(_path, New);
        var change = WorkshopMigration.Stage(_game, "3.0.7", _game);
        Assert.NotNull(change);
        File.AppendAllText(_path, "// admin edit");
        Assert.Throws<IOException>(() => UpdateService.ApplyFilesWithRollback(
            [(change.SrcFile, change.DestPath)], change));
        Assert.Equal(New + "// admin edit", File.ReadAllText(_path));
    }

    [Fact]
    public void FailedAssemblyInstallRestoresWorkshop()
    {
        File.WriteAllText(_path, New);
        var change = WorkshopMigration.Stage(_game, "3.0.7", _game);
        Assert.NotNull(change);
        Assert.Equal(New, File.ReadAllText(_path));
        Assert.Throws<FileNotFoundException>(() => UpdateService.ApplyFilesWithRollback(
            [(change.SrcFile, change.DestPath), (Path.Combine(_game, "missing"), Path.Combine(_game, "WCS2.dll"))], change));
        Assert.Equal(New, File.ReadAllText(_path));
    }
}
