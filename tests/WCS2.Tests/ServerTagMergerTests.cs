using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// sv_tags bookkeeping: required/configured/challenge tags merge in without
/// duplicates, stale telemetry challenge tokens are stripped, and no
/// configured tag can break out of the quoted sv_tags console command.
/// </summary>
public sealed class ServerTagMergerTests
{
    private static readonly string[] Required = ["wcs", "wcs2"];

    [Theory]
    [InlineData("wcs", "wcs")]
    [InlineData("  padded  ", "padded")]
    [InlineData("evil\";quit", "evilquit")]
    [InlineData("a,b", "ab")]
    [InlineData("line\r\nbreak", "linebreak")]
    [InlineData("\";\"", "")]
    public void Sanitize_StripsCommandBreakingCharacters(string raw, string expected)
        => Assert.Equal(expected, ServerTagMerger.Sanitize(raw));

    [Fact]
    public void DesiredTags_NoConfiguredTag_NoRequiredTags()
    {
        Assert.Empty(ServerTagMerger.DesiredTags(null, Required, null));
        Assert.Empty(ServerTagMerger.DesiredTags("   ", Required, null));
        // Configured tags that all sanitize away do not pull in the required tags.
        Assert.Empty(ServerTagMerger.DesiredTags("\";\"", Required, null));
    }

    [Fact]
    public void DesiredTags_ConfiguredTag_PullsInRequiredFirst()
    {
        var desired = ServerTagMerger.DesiredTags("myserver, rpg", Required, null);
        Assert.Equal(["wcs", "wcs2", "myserver", "rpg"], desired);
    }

    [Fact]
    public void DesiredTags_DedupesCaseInsensitivelyKeepingFirstSpelling()
    {
        var desired = ServerTagMerger.DesiredTags("WCS, MyServer, myserver, wcs2", Required, null);
        Assert.Equal(["wcs", "wcs2", "MyServer"], desired);
    }

    [Fact]
    public void DesiredTags_ChallengeTagAppendedEvenWithoutConfiguredTag()
    {
        var desired = ServerTagMerger.DesiredTags(null, Required, "wcs2v-abc123");
        Assert.Equal(["wcs2v-abc123"], desired);

        var withConfigured = ServerTagMerger.DesiredTags("rpg", Required, "wcs2v-abc123");
        Assert.Equal(["wcs", "wcs2", "rpg", "wcs2v-abc123"], withConfigured);
    }

    [Fact]
    public void Merge_AppendsMissingDesiredKeepingExistingOrder()
    {
        var merge = ServerTagMerger.Merge("existing,tags", ["wcs", "wcs2"], null);
        Assert.True(merge.Changed);
        Assert.Equal("existing,tags,wcs,wcs2", merge.Updated);
        Assert.Equal(["wcs", "wcs2"], merge.Added);
        Assert.Empty(merge.Removed);
    }

    [Fact]
    public void Merge_AlreadyUpToDate_NoChange()
    {
        var merge = ServerTagMerger.Merge("wcs,wcs2,rpg", ["wcs", "WCS2"], null);
        Assert.False(merge.Changed);
        Assert.Equal("wcs,wcs2,rpg", merge.Updated);
    }

    [Fact]
    public void Merge_StripsStaleChallengeTagsButKeepsActiveOne()
    {
        var merge = ServerTagMerger.Merge(
            "rpg,wcs2v-old,wcs2v-current", ["wcs2v-current"], "wcs2v-current");
        Assert.Equal("rpg,wcs2v-current", merge.Updated);
        Assert.Equal(["wcs2v-old"], merge.Removed);
        Assert.Empty(merge.Added);
    }

    [Fact]
    public void Merge_WithoutActiveChallenge_StripsAllChallengeTags()
    {
        var merge = ServerTagMerger.Merge("WCS2V-OLD,rpg", [], null);
        Assert.Equal("rpg", merge.Updated);
        Assert.Equal(["WCS2V-OLD"], merge.Removed);
    }

    [Fact]
    public void Merge_SanitizesAndDedupesExistingTags()
    {
        var merge = ServerTagMerger.Merge("rpg, RPG ,\"evil\";x,,", [], null);
        Assert.Equal("rpg,evilx", merge.Updated);
        // Sanitizing/deduping alone is not reported as added/removed; the
        // caller only rewrites sv_tags when desired/stale tags change.
        Assert.False(merge.Changed);
    }

    [Fact]
    public void Merge_EmptyCurrent_AddsDesired()
    {
        var merge = ServerTagMerger.Merge(null, ["wcs", "wcs2"], null);
        Assert.Equal("wcs,wcs2", merge.Updated);
        Assert.True(merge.Changed);
    }

    [Fact]
    public void StripChallengeTags_RemovesOnlyChallengeTokens()
    {
        Assert.Equal("rpg,wcs", ServerTagMerger.StripChallengeTags("rpg,wcs2v-abc,wcs"));
        Assert.Equal("", ServerTagMerger.StripChallengeTags("wcs2v-abc"));
    }

    [Fact]
    public void StripChallengeTags_NothingToStrip_ReturnsNull()
    {
        Assert.Null(ServerTagMerger.StripChallengeTags("rpg,wcs"));
        Assert.Null(ServerTagMerger.StripChallengeTags(""));
        Assert.Null(ServerTagMerger.StripChallengeTags(null));
        Assert.Null(ServerTagMerger.StripChallengeTags("   "));
    }

    [Fact]
    public void StripChallengeTags_KeepsDuplicatesUnlikeMerge()
    {
        Assert.Equal("rpg,rpg", ServerTagMerger.StripChallengeTags("rpg,wcs2v-abc,rpg"));
    }
}
