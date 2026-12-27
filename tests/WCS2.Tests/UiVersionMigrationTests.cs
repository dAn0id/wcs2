using System.Text;
using WCS2.Menus;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    private static MenuCatalog Startup(string dir) =>
        UiVersionMigration.LoadForStartup(dir, _ => { }, e => throw e);

    [Fact]
    public void UiMigration_DefaultsToTwoAndKeepsLaterFallback()
    {
        using var temp = new Folder();
        var dir = temp.FullName;
        Assert.Equal(2, MenuCatalog.Load(MenuDir()).Settings.UiVersion);
        Assert.Equal(2, Startup(dir).Settings.UiVersion);
        var path = Path.Combine(dir, "ui.json");
        const string original = """
            {
              // "uiVersion": 1
              "translations": {"de":{"greeting":"Grüße"}},
              "theme": "ice",
              "uiVersion": /* layout */ 1
            }
            """;
        var before = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(original.ReplaceLineEndings("\r\n"))).ToArray();
        File.WriteAllBytes(path, before);
        Assert.Equal(1, MenuCatalog.Load(dir).Settings.UiVersion);
        Assert.Single(Directory.GetFiles(dir));
        var migrated = Startup(dir);
        Assert.True(migrated.Valid);
        Assert.Equal(2, migrated.Settings.UiVersion);
        Assert.Equal("ice", migrated.Settings.Theme);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, UiVersionMigration.Backup)));
        var expected = before.ToArray();
        expected[Array.LastIndexOf(expected, (byte)'1')] = (byte)'2';
        Assert.Equal(expected, File.ReadAllBytes(path));
        File.WriteAllBytes(path, before);
        Assert.Equal(1, Startup(dir).Settings.UiVersion);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"uiVersion":2}""")]
    public void UiMigration_MarksNewInstallationsWithoutChangingTheirFile(string json)
    {
        using var temp = new Folder();
        var path = Path.Combine(temp.FullName, "ui.json");
        File.WriteAllText(path, json);
        Assert.Equal(2, Startup(temp.FullName).Settings.UiVersion);
        Assert.Equal(json, File.ReadAllText(path));
        Assert.False(File.Exists(Path.Combine(temp.FullName, UiVersionMigration.Backup)));
        File.WriteAllText(path, """{"uiVersion":1}""");
        Assert.Equal(1, Startup(temp.FullName).Settings.UiVersion);
    }

    [Theory]
    [InlineData("""{"uiVersion":1,"main":"missing"}""")]
    [InlineData("""{"uiVersion":9}""")]
    [InlineData("""{"uiVersion":1""")]
    public void UiMigration_InvalidCatalogIsUntouchedAndCanRetry(string json)
    {
        using var temp = new Folder();
        var path = Path.Combine(temp.FullName, "ui.json");
        File.WriteAllText(path, json);
        Assert.False(Startup(temp.FullName).Valid);
        Assert.Equal(json, File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(temp.FullName));
        File.WriteAllText(path, """{"uiVersion":1}""");
        Assert.Equal(2, Startup(temp.FullName).Settings.UiVersion);
    }

    [Fact]
    public void UiMigration_PreservesConflictingBackupAndWarns()
    {
        using var temp = new Folder();
        var backup = Path.Combine(temp.FullName, UiVersionMigration.Backup);
        File.WriteAllText(backup, "existing");
        File.WriteAllText(Path.Combine(temp.FullName, "ui.json"), """{"uiVersion":1}""");
        var warnings = new List<Exception>();
        var result = UiVersionMigration.LoadForStartup(temp.FullName, _ => { }, warnings.Add);
        Assert.Single(warnings);
        Assert.Equal(1, result.Settings.UiVersion);
        Assert.Equal("existing", File.ReadAllText(backup));
        Assert.False(File.Exists(Path.Combine(temp.FullName, UiVersionMigration.Marker)));
    }
}
