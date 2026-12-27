using System.Text.Json;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// WCS-139: a mis-packaged release (fallback zip with an older version, or an
// exactly named zip containing an older DLL) must be refused instead of being
// installed under the tag's version number. The SHA256 check cannot catch
// this, because the checksum file ships in the same release.
public sealed class UpdateVersionValidationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-updver-" + Guid.NewGuid().ToString("N"));

    public UpdateVersionValidationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private static JsonElement Assets(params string[] names) =>
        JsonSerializer.SerializeToElement(names.Select(name => new
        {
            name,
            browser_download_url = $"https://github.com/example/{name}",
            url = $"https://api.github.com/example/{name}",
        }).ToArray());

    [Fact]
    public void SelectReleaseAssets_PicksExactTagAssetOverOlderZip()
    {
        var selected = UpdateService.SelectReleaseAssets(
            Assets("WCS2-v3.6.3-linux-x64.zip", "SHA256SUMS.txt", "WCS2-v3.7.0-linux-x64.zip"),
            "v3.7.0");

        Assert.Equal("WCS2-v3.7.0-linux-x64.zip", selected.AssetName);
        Assert.Equal("https://github.com/example/WCS2-v3.7.0-linux-x64.zip", selected.BrowserDownloadUrl);
        Assert.Equal("https://api.github.com/example/SHA256SUMS.txt", selected.Sha256ApiUrl);
    }

    [Fact]
    public void SelectReleaseAssets_RejectsFallbackZipWithoutExactAsset()
    {
        // The WCS-139 reproduction: release v3.7.0 accidentally ships only the
        // 3.6.3 zip (with a matching SHA256SUMS.txt entry).
        var selected = UpdateService.SelectReleaseAssets(
            Assets("WCS2-v3.6.3-linux-x64.zip", "SHA256SUMS.txt"),
            "v3.7.0");

        Assert.Null(selected.AssetName);
        Assert.Null(selected.BrowserDownloadUrl);
        Assert.NotNull(selected.Sha256ApiUrl);
    }

    [Theory]
    [InlineData("3.6.11.0", "v3.6.11", true)]
    [InlineData("3.6.11", "3.6.11", true)]
    [InlineData("3.6.3.0", "v3.7.0", false)]
    [InlineData("3.6.11.1", "v3.6.11", false)]
    [InlineData("3.7.0.0", "v3.7.0-preview.1", false)]
    [InlineData("3.7.0.0", "not-a-version", false)]
    public void AssemblyVersionMatchesTag_NormalizesNumerically(string assembly, string tag, bool expected) =>
        Assert.Equal(expected, UpdateService.AssemblyVersionMatchesTag(Version.Parse(assembly), tag));

    private string StageRealDll()
    {
        // The test output carries the real WCS2.dll built from the project
        // version; copy it into a fake extraction directory.
        string source = typeof(UpdateService).Assembly.Location;
        Assert.EndsWith("WCS2.dll", source, StringComparison.OrdinalIgnoreCase);
        File.Copy(source, Path.Combine(_root, "WCS2.dll"));
        return _root;
    }

    private static string BuiltVersion()
    {
        Version v = typeof(UpdateService).Assembly.GetName().Version!;
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    [Fact]
    public void TryValidateExtractedDllVersion_AcceptsMatchingDll()
    {
        string dir = StageRealDll();

        Assert.True(UpdateService.TryValidateExtractedDllVersion(dir, BuiltVersion(), out string? error));
        Assert.Null(error);
    }

    [Fact]
    public void TryValidateExtractedDllVersion_RejectsDllOlderThanTag()
    {
        string dir = StageRealDll();
        Version v = typeof(UpdateService).Assembly.GetName().Version!;
        string newerTag = $"{v.Major}.{v.Minor}.{v.Build + 1}";

        Assert.False(UpdateService.TryValidateExtractedDllVersion(dir, newerTag, out string? error));
        Assert.Contains(BuiltVersion(), error);
        Assert.Contains(newerTag, error);
    }

    [Fact]
    public void TryValidateExtractedDllVersion_RejectsPreviewTag()
    {
        string dir = StageRealDll();

        Assert.False(UpdateService.TryValidateExtractedDllVersion(dir, $"{BuiltVersion()}-preview.1", out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TryValidateExtractedDllVersion_RejectsUnreadableDll()
    {
        File.WriteAllText(Path.Combine(_root, "WCS2.dll"), "not a PE file");

        Assert.False(UpdateService.TryValidateExtractedDllVersion(_root, BuiltVersion(), out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void TryValidateExtractedDllVersion_RejectsMissingDll()
    {
        Assert.False(UpdateService.TryValidateExtractedDllVersion(_root, BuiltVersion(), out string? error));
        Assert.Contains("missing WCS2.dll", error);
    }
}
