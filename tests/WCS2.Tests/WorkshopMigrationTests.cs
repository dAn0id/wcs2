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
    [InlineData("3.0.7", false)]
    [InlineData("v3.1.0-preview.1", true)]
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
    public void LegacyUpdaterAndRepeatedChannelSwitch()
    {
        const string version = "3.1.0-preview.2";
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
    public void DirectUpgradeAndPreviewRoundTripKeepSingleServerMount()
    {
        File.WriteAllText(_path, Old);
        var configStamp = Path.Combine(_game, "configs", ".wcs-config-version");
        File.WriteAllText(configStamp, "3.0.7");
        foreach (var target in new[] { "3.1.0", "3.1.0-preview.5", "3.1.0" })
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
