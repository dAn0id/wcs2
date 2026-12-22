using System.Text.Json;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class UpdateChannelTests
{
    [Fact]
    public void PicksHighestNumericPreviewIgnoringDraftStableAndBeta()
    {
        using var json = JsonDocument.Parse("""
        [
          {"draft":false,"prerelease":true,"tag_name":"v3.0.0-preview.10"},
          {"draft":false,"prerelease":true,"tag_name":"v3.0.0-preview.2"},
          {"draft":true,"prerelease":true,"tag_name":"v3.0.0-preview.11"},
          {"draft":false,"prerelease":false,"tag_name":"v4.0.0"},
          {"draft":false,"prerelease":true,"tag_name":"v5.0.0-beta.1"}
        ]
        """);
        Assert.Equal("v3.0.0-preview.10", UpdateService.SelectPreview(json.RootElement).GetProperty("tag_name").GetString());
    }

    [Fact]
    public void StableIsNeverFallbackForMissingPreview()
    {
        using var json = JsonDocument.Parse("""[{"draft":false,"prerelease":false,"tag_name":"v2.1.0"}]""");
        Assert.Equal(JsonValueKind.Undefined, UpdateService.SelectPreview(json.RootElement).ValueKind);
    }

    [Theory]
    [InlineData("v3.0.0-preview.0")]
    [InlineData("v3.0.0-preview.")]
    [InlineData("v3.0.0-preview.1-extra")]
    [InlineData("v3.0.0-beta.1")]
    public void RejectsUnsupportedTags(string tag) => Assert.False(UpdateService.TryParseSemVer(tag, out _));

    [Fact]
    public void FinalSortsAfterPreview()
    {
        Assert.True(UpdateService.TryParseSemVer("3.0.0-preview.42", out var preview));
        Assert.True(UpdateService.TryParseSemVer("v3.0.0", out var stable));
        Assert.True(stable > preview);
    }
}
