using System.Text.Json;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-90: `wcs_sync_defaults patch` adds missing top-level wcs.json keys from
/// the bundled default (covering skipped versions) without changing existing
/// values or comments, and refuses to touch invalid files.
/// </summary>
public sealed class WcsJsonPatcherTests
{
    private const string Default = """
        {
          "kill_xp": 20,
          "new_feature_xp": 5,
          "telemetry": { "enabled": true, "bind_ip": "" },
          "github_token": ""
        }
        """;

    private static JsonElement Parse(string text)
        => JsonDocument.Parse(text, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        }).RootElement.Clone();

    [Fact]
    public void AddsMissingKeys_PreservingExistingValuesAndComments()
    {
        const string live = """
            {
              // my custom tuning, do not touch
              "kill_xp": 99,
              "github_token": "secret-value"
            }
            """;

        var result = WcsJsonPatcher.TryAddMissingKeys(live, Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        Assert.Equal(new[] { "new_feature_xp", "telemetry" }, result.AddedKeys);
        Assert.Contains("// my custom tuning, do not touch", result.PatchedText);
        Assert.Contains("Added by wcs_sync_defaults patch (WCS2 v9.9.9)", result.PatchedText);
        var root = Parse(result.PatchedText!);
        Assert.Equal(99, root.GetProperty("kill_xp").GetInt32());
        Assert.Equal("secret-value", root.GetProperty("github_token").GetString());
        Assert.Equal(5, root.GetProperty("new_feature_xp").GetInt32());
        Assert.True(root.GetProperty("telemetry").GetProperty("enabled").GetBoolean());
        // Report carries key names only, never values/secrets.
        Assert.DoesNotContain("secret-value", string.Join(",", result.AddedKeys));
    }

    [Fact]
    public void IdenticalKeys_IsNoOp()
    {
        var result = WcsJsonPatcher.TryAddMissingKeys(Default, Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.AddedKeys);
        Assert.Equal(Default, result.PatchedText);
    }

    [Fact]
    public void ExistingKeyWithDifferentCase_CountsAsPresent()
    {
        const string live = """{ "Kill_XP": 7, "new_feature_xp": 1, "telemetry": {}, "github_token": "" }""";

        var result = WcsJsonPatcher.TryAddMissingKeys(live, Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.AddedKeys);
    }

    [Fact]
    public void EmptyObject_GetsAllKeysWithoutLeadingComma()
    {
        var result = WcsJsonPatcher.TryAddMissingKeys("{ }", Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        Assert.Equal(4, result.AddedKeys.Count);
        Assert.Equal(20, Parse(result.PatchedText!).GetProperty("kill_xp").GetInt32());
    }

    [Fact]
    public void TrailingCommaAndCommentBeforeClose_StillPatches()
    {
        const string live = """
            {
              "kill_xp": 20,
              // trailing comment with , and } inside
            }
            """;

        var result = WcsJsonPatcher.TryAddMissingKeys(live, Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        var root = Parse(result.PatchedText!);
        Assert.Equal(20, root.GetProperty("kill_xp").GetInt32());
        Assert.Equal(5, root.GetProperty("new_feature_xp").GetInt32());
    }

    [Fact]
    public void BraceInsideStringValue_DoesNotConfuseInsertion()
    {
        const string live = """{ "chat_prefix": "} {", "kill_xp": 20 }""";

        var result = WcsJsonPatcher.TryAddMissingKeys(live, Default, "WCS2 v9.9.9");

        Assert.True(result.Success, result.Error);
        var root = Parse(result.PatchedText!);
        Assert.Equal("} {", root.GetProperty("chat_prefix").GetString());
        Assert.Equal(5, root.GetProperty("new_feature_xp").GetInt32());
    }

    [Fact]
    public void InvalidLiveJson_FailsWithoutPatchedText()
    {
        var result = WcsJsonPatcher.TryAddMissingKeys("{ \"kill_xp\": ", Default, "WCS2 v9.9.9");

        Assert.False(result.Success);
        Assert.Null(result.PatchedText);
        Assert.Contains("live wcs.json", result.Error);
    }

    [Fact]
    public void InvalidDefaultJson_FailsWithoutPatchedText()
    {
        var result = WcsJsonPatcher.TryAddMissingKeys("{}", "not json", "WCS2 v9.9.9");

        Assert.False(result.Success);
        Assert.Null(result.PatchedText);
        Assert.Contains("default wcs.json", result.Error);
    }

    [Fact]
    public void NonObjectRoot_Fails()
    {
        var result = WcsJsonPatcher.TryAddMissingKeys("[1,2]", Default, "WCS2 v9.9.9");

        Assert.False(result.Success);
        Assert.Null(result.PatchedText);
    }

    [Fact]
    public void PatchingTwice_IsIdempotent()
    {
        const string live = """{ "kill_xp": 20 }""";
        var first = WcsJsonPatcher.TryAddMissingKeys(live, Default, "WCS2 v9.9.9");
        Assert.True(first.Success, first.Error);

        var second = WcsJsonPatcher.TryAddMissingKeys(first.PatchedText!, Default, "WCS2 v9.9.9");

        Assert.True(second.Success, second.Error);
        Assert.Empty(second.AddedKeys);
        Assert.Equal(first.PatchedText, second.PatchedText);
    }
}
