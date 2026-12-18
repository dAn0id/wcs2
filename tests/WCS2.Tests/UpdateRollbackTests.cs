using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// WCS-22: a failed update install must roll back every file it already
// replaced instead of leaving a mix of old and new versions behind.
public sealed class UpdateRollbackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-upd-" + Guid.NewGuid().ToString("N"));
    private readonly string _srcDir;
    private readonly string _destDir;

    public UpdateRollbackTests()
    {
        _srcDir = Path.Combine(_root, "src");
        _destDir = Path.Combine(_root, "dest");
        Directory.CreateDirectory(_srcDir);
        Directory.CreateDirectory(_destDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private string Src(string name, string content)
    {
        string path = Path.Combine(_srcDir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string Dest(string name, string? content)
    {
        string path = Path.Combine(_destDir, name);
        if (content != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }
        return path;
    }

    private void AssertNoLeftovers()
    {
        string[] leftovers = Directory.EnumerateFiles(_destDir, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(leftovers);
    }

    [Fact]
    public void ApplyFilesWithRollback_SuccessReplacesCreatesAndCleansBackups()
    {
        string existing = Dest("WCS2.dll", "old-dll");
        string created = Dest(Path.Combine("sub", "new.txt"), null);

        int count = UpdateService.ApplyFilesWithRollback(new[]
        {
            (Src("WCS2.dll", "new-dll"), existing),
            (Src("new.txt", "fresh"), created),
        });

        Assert.Equal(2, count);
        Assert.Equal("new-dll", File.ReadAllText(existing));
        Assert.Equal("fresh", File.ReadAllText(created));
        AssertNoLeftovers();
    }

    [Fact]
    public void ApplyFilesWithRollback_FailureRollsBackReplacedAndCreatedFiles()
    {
        string existing = Dest("dep.dll", "old-dep");
        string created = Dest("brand-new.dll", null);
        string missingSrc = Path.Combine(_srcDir, "does-not-exist.dll");
        string untouched = Dest("WCS2.dll", "old-main");

        // Third install fails (missing source) after the first two landed.
        Assert.ThrowsAny<IOException>(() => UpdateService.ApplyFilesWithRollback(new[]
        {
            (Src("dep.dll", "new-dep"), existing),
            (Src("brand-new.dll", "new-file"), created),
            (missingSrc, untouched),
        }));

        Assert.Equal("old-dep", File.ReadAllText(existing));
        Assert.False(File.Exists(created));
        Assert.Equal("old-main", File.ReadAllText(untouched));
        AssertNoLeftovers();
    }

    [Fact]
    public void ApplyFilesWithRollback_FailureOnFirstFileLeavesEverythingUntouched()
    {
        string existing = Dest("WCS2.dll", "old-dll");
        string missingSrc = Path.Combine(_srcDir, "does-not-exist.dll");

        Assert.ThrowsAny<IOException>(() => UpdateService.ApplyFilesWithRollback(new[]
        {
            (missingSrc, existing),
        }));

        Assert.Equal("old-dll", File.ReadAllText(existing));
        AssertNoLeftovers();
    }
}
