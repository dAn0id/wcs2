using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M6: database_file must be a plain file name inside the data
/// directory; traversal/absolute paths reset to the default with a warning.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class DatabaseFileValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public DatabaseFileValidationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    [Theory]
    [InlineData("../evil.sqlite")]
    [InlineData("/absolute/evil.sqlite")]
    [InlineData("sub/dir.sqlite")]
    [InlineData("sub\\dir.sqlite")]
    [InlineData("..")]
    [InlineData("")]
    public void DatabaseFile_PathTraversalResetsToDefault(string value)
    {
        var cfg = new WcsConfig { DatabaseFile = value };
        cfg.ValidateAndSanitize();
        Assert.Equal("wcs2.sqlite", cfg.DatabaseFile);
    }


    [Fact]
    public void DatabaseFile_PlainNameKept()
    {
        var cfg = new WcsConfig { DatabaseFile = "my-server.sqlite3" };
        cfg.ValidateAndSanitize();
        Assert.Equal("my-server.sqlite3", cfg.DatabaseFile);
    }

}
