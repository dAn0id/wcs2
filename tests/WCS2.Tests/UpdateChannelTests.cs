using System.Text.Json;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class UpdateChannelTests
{
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void OnlyPublishedStableReleases(bool draft, bool prerelease, bool expected)
    {
        var release = JsonSerializer.SerializeToElement(new { draft, prerelease });
        Assert.Equal(expected, UpdateService.IsStableRelease(release));
        Assert.False(UpdateService.IsStableRelease(JsonSerializer.SerializeToElement(new { draft })));
    }

    [Theory]
    [InlineData("v3.0.0-preview.0")]
    [InlineData("v3.0.0-preview.")]
    [InlineData("v3.0.0-preview.1-extra")]
    [InlineData("v3.0.0-beta.1")]
    public void RejectsUnsupportedTags(string tag) => Assert.False(UpdateService.TryParseSemVer(tag, out _));

    [Fact]
    public void StableVersionsSortNumerically()
    {
        Assert.False(UpdateService.TryParseSemVer("3.0.0-preview.42", out _));
        Assert.True(UpdateService.TryParseSemVer("v3.10.0", out var newer));
        Assert.True(UpdateService.TryParseSemVer("3.9.9", out var older));
        Assert.True(newer > older);
    }
}
