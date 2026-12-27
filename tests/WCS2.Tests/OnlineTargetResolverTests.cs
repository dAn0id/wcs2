using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Shared online-target resolution for admin/support commands: an admin
/// command must act on exactly the intended player or reject with the
/// command family's exact wording, never guess.
/// </summary>
public sealed class OnlineTargetResolverTests
{
    private const ulong AliceId = 76561198000000001UL;
    private const ulong BobId = 76561198000000002UL;
    private const ulong BobbyId = 76561198000000003UL;

    private static readonly List<(ulong, string)> Online =
    [
        (AliceId, "Alice"),
        (BobId, "Bob"),
        (BobbyId, "Bobby"),
    ];

    [Fact]
    public void Resolve_SteamId64_MatchesExactly()
    {
        var result = OnlineTargetResolver.Resolve(Online, BobId.ToString());
        Assert.True(result.Found);
        Assert.Equal(1, result.Index);
        Assert.Equal(BobId, result.SteamId);
        Assert.Equal(string.Empty,
            OnlineTargetResolver.FormatError(BobId.ToString(), result, OnlineTargetErrorStyle.Admin));
    }

    [Fact]
    public void Resolve_SteamId64NotOnline_ReportsPerStyle()
    {
        const string query = "76561198000000999";
        var result = OnlineTargetResolver.Resolve(Online, query);
        Assert.Equal(OnlineTargetOutcome.SteamIdNotOnline, result.Outcome);
        Assert.Equal(-1, result.Index);
        Assert.Equal(76561198000000999UL, result.SteamId);
        Assert.Equal("No online player with SteamID64 76561198000000999 found.",
            OnlineTargetResolver.FormatError(query, result, OnlineTargetErrorStyle.Admin));
        Assert.Equal(
            "No online player with SteamID64 76561198000000999. For stored data use wcs_export_player 76561198000000999.",
            OnlineTargetResolver.FormatError(query, result, OnlineTargetErrorStyle.DumpPlayer));
    }

    [Fact]
    public void Resolve_ExactNameWinsOverSubstring()
    {
        // "Bob" is a substring of "Bobby" but the exact match must win.
        var result = OnlineTargetResolver.Resolve(Online, "bob");
        Assert.True(result.Found);
        Assert.Equal(1, result.Index);
    }

    [Fact]
    public void Resolve_UniqueSubstringMatches()
    {
        var result = OnlineTargetResolver.Resolve(Online, "lic");
        Assert.True(result.Found);
        Assert.Equal(0, result.Index);
    }

    [Fact]
    public void Resolve_AmbiguousSubstring_ListsAllMatches()
    {
        var result = OnlineTargetResolver.Resolve(Online, "ob");
        Assert.Equal(OnlineTargetOutcome.AmbiguousName, result.Outcome);
        Assert.Equal(["Bob", "Bobby"], result.AmbiguousNames);
        Assert.Equal("Ambiguous name 'ob' matches 2 players: Bob, Bobby. Use a SteamID64.",
            OnlineTargetResolver.FormatError("ob", result, OnlineTargetErrorStyle.Admin));
        Assert.Equal("Ambiguous name 'ob' matches 2 players: Bob, Bobby. Use a SteamID64.",
            OnlineTargetResolver.FormatError("ob", result, OnlineTargetErrorStyle.PlayerInfo));
    }

    [Fact]
    public void Resolve_NameNotFound_ReportsPerStyle()
    {
        var result = OnlineTargetResolver.Resolve(Online, "Zed");
        Assert.Equal(OnlineTargetOutcome.NameNotFound, result.Outcome);
        Assert.Equal("No online player matches 'Zed'.",
            OnlineTargetResolver.FormatError("Zed", result, OnlineTargetErrorStyle.Admin));
        Assert.Equal("No online player matches 'Zed'. Offline lookup needs a SteamID64.",
            OnlineTargetResolver.FormatError("Zed", result, OnlineTargetErrorStyle.PlayerInfo));
        Assert.Equal("No online player matches 'Zed'. Offline lookup needs wcs_export_player <steamid64>.",
            OnlineTargetResolver.FormatError("Zed", result, OnlineTargetErrorStyle.DumpPlayer));
    }

    [Fact]
    public void Resolve_EmptyCandidateList_NeverFinds()
    {
        var byName = OnlineTargetResolver.Resolve([], "Alice");
        Assert.Equal(OnlineTargetOutcome.NameNotFound, byName.Outcome);
        var byId = OnlineTargetResolver.Resolve([], AliceId.ToString());
        Assert.Equal(OnlineTargetOutcome.SteamIdNotOnline, byId.Outcome);
    }

    [Fact]
    public void ResolveByName_GiftStyleMessages()
    {
        var names = new List<string> { "Alice", "Bob", "Bobby", "Bobbina", "Bobbert", "Bobson", "Bobina" };

        var none = OnlineTargetResolver.ResolveByName(names, "Zed");
        Assert.Equal("No alive human teammate matches 'Zed'. Use !gift to pick from a menu.",
            OnlineTargetResolver.FormatError("Zed", none, OnlineTargetErrorStyle.GiftTeammate));

        // Ambiguous gift matches are capped at five names in the message.
        var ambiguous = OnlineTargetResolver.ResolveByName(names, "ob");
        Assert.Equal(OnlineTargetOutcome.AmbiguousName, ambiguous.Outcome);
        Assert.Equal(6, ambiguous.AmbiguousNames.Count);
        Assert.Equal(
            "Ambiguous teammate 'ob': Bob, Bobby, Bobbina, Bobbert, Bobson. Use !gift to pick from a menu.",
            OnlineTargetResolver.FormatError("ob", ambiguous, OnlineTargetErrorStyle.GiftTeammate));
    }

    [Fact]
    public void ResolveByName_DoesNotTreatSteamIdAsId()
    {
        // The !gift shortcut is name-only: a SteamID64 query matches no name.
        var result = OnlineTargetResolver.ResolveByName(["Alice", "Bob"], AliceId.ToString());
        Assert.Equal(OnlineTargetOutcome.NameNotFound, result.Outcome);
    }
}
