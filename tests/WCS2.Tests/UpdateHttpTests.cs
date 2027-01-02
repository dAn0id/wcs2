using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// UpdateService GitHub check + install pipeline over a fake
// HttpMessageHandler routed by absolute URL. No real network: unknown URLs
// fail loudly, redirects/auth scoping/size caps are asserted from the
// recorded requests, and installs land in a temp module directory.
internal sealed class UpdateHarness : IDisposable
{
    public string Root { get; } = HttpTestPlugin.NewTempDir("wcs2-update-");
    public string ModuleDir => Path.Combine(Root, "module");
    public string GameDir => Path.Combine(Root, "game");
    public Dictionary<string, Func<FakeHttpHandler.RecordedRequest, CancellationToken, Task<HttpResponseMessage>>> Routes { get; } = new();
    public FakeHttpHandler Handler { get; }
    public CapturingHttpLogger Log { get; } = new();
    public UpdateService Svc { get; }

    public const string ReleaseUrl = "https://api.github.com/repos/dAn0id/wcs2/releases/latest";

    public UpdateHarness(WcsConfig? config = null)
    {
        Directory.CreateDirectory(GameDir);
        Handler = new FakeHttpHandler((req, ct) =>
            Routes.TryGetValue(req.Uri.AbsoluteUri, out var step)
                ? step(req, ct)
                : throw new InvalidOperationException($"Unexpected HTTP request: {req.Method} {req.Uri}"));
        Svc = new UpdateService(
            HttpTestPlugin.Create(ModuleDir),
            config ?? new WcsConfig(),
            Log,
            Handler,
            gameDirectory: GameDir,
            marshalOverride: _ => { }); // notifications dropped; logger is asserted
    }

    public string CurrentVersion => Svc.CurrentVersion;

    public string NewerTag
    {
        get
        {
            var v = Version.Parse(CurrentVersion);
            return $"v{v.Major}.{v.Minor + 1}.0";
        }
    }

    public string NewerVersion => NewerTag[1..];
    public string SameTag => "v" + CurrentVersion;

    public string OlderTag
    {
        get
        {
            var v = Version.Parse(CurrentVersion);
            return $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build - 1)}";
        }
    }

    public string AssetName(string tag) => $"WCS2-{tag}-linux-x64.zip";
    public string AssetBrowserUrl(string tag)
        => $"https://github.com/dAn0id/wcs2/releases/download/{tag}/{AssetName(tag)}";
    public string ShaBrowserUrl(string tag)
        => $"https://github.com/dAn0id/wcs2/releases/download/{tag}/SHA256SUMS.txt";
    public const string AssetApiUrl = "https://api.github.com/repos/dAn0id/wcs2/releases/assets/101";
    public const string ShaApiUrl = "https://api.github.com/repos/dAn0id/wcs2/releases/assets/102";

    public string ReleaseJson(string tag, bool draft = false, bool prerelease = false,
        bool includeZip = true, bool includeSha = true, string? zipBrowserUrl = null)
    {
        var assets = new List<object>();
        if (includeZip)
            assets.Add(new
            {
                name = AssetName(tag),
                browser_download_url = zipBrowserUrl ?? AssetBrowserUrl(tag),
                url = AssetApiUrl
            });
        if (includeSha)
            assets.Add(new
            {
                name = "SHA256SUMS.txt",
                browser_download_url = ShaBrowserUrl(tag),
                url = ShaApiUrl
            });
        return JsonSerializer.Serialize(new { tag_name = tag, draft, prerelease, assets });
    }

    public void RouteRelease(string tag, bool draft = false, bool prerelease = false,
        bool includeZip = true, bool includeSha = true, string? zipBrowserUrl = null)
        => Routes[ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            ReleaseJson(tag, draft, prerelease, includeZip, includeSha, zipBrowserUrl));

    public int RequestsTo(string url) => Handler.Requests.Count(r => r.Uri.AbsoluteUri == url);

    public void Dispose()
    {
        Svc.Dispose();
        HttpTestPlugin.DeleteTempDir(Root);
    }
}

public sealed class UpdateCheckHttpTests
{
    [Fact]
    public async Task Check_UpdateAvailable_ParsesReleaseAndAssets()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);

        var result = await h.Svc.CheckLatestAsync();

        Assert.True(result.Success);
        Assert.True(result.UpdateAvailable);
        Assert.Equal(h.CurrentVersion, result.CurrentVersion);
        Assert.Equal(h.NewerVersion, result.LatestVersion);
        Assert.Equal(h.NewerTag, result.TagName);
        Assert.Equal(h.AssetName(h.NewerTag), result.AssetName);
        Assert.Equal(h.AssetBrowserUrl(h.NewerTag), result.BrowserDownloadUrl);
        Assert.Equal(UpdateHarness.AssetApiUrl, result.ApiAssetUrl);
        Assert.Equal(h.ShaBrowserUrl(h.NewerTag), result.Sha256AssetBrowserUrl);
        Assert.Equal(UpdateHarness.ShaApiUrl, result.Sha256AssetApiUrl);
        Assert.Contains($"Update available: v{h.CurrentVersion} -> v{h.NewerVersion}", result.StatusMessage);
        Assert.Same(result, h.Svc.CachedResult);

        var req = Assert.Single(h.Handler.Requests);
        Assert.Equal("application/vnd.github+json", req.Header("Accept"));
        Assert.Equal($"WCS2-Updater/{h.CurrentVersion}", req.Header("User-Agent"));
        Assert.Null(req.Header("Authorization")); // no token configured
        Assert.Null(req.Header("X-GitHub-Api-Version"));
    }

    [Fact]
    public async Task Check_WithToken_SendsBearerAndApiVersionOnlyToGitHubApi()
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubToken = "  secret-token  " });
        h.RouteRelease(h.NewerTag);

        await h.Svc.CheckLatestAsync();

        var req = Assert.Single(h.Handler.Requests);
        Assert.Equal("Bearer secret-token", req.Header("Authorization")); // trimmed
        Assert.Equal("2022-11-28", req.Header("X-GitHub-Api-Version"));
    }

    [Theory]
    [InlineData("same")]
    [InlineData("older")]
    public async Task Check_UpToDateOrOlder_NoUpdateAvailable(string which)
    {
        using var h = new UpdateHarness();
        h.RouteRelease(which == "same" ? h.SameTag : h.OlderTag);

        var result = await h.Svc.CheckLatestAsync();

        Assert.True(result.Success);
        Assert.False(result.UpdateAvailable);
        Assert.Contains("up to date", result.StatusMessage);
    }

    [Fact]
    public async Task Check_ResultIsCachedUntilForced()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);

        var first = await h.Svc.CheckLatestAsync();
        var second = await h.Svc.CheckLatestAsync();
        Assert.Same(first, second);
        Assert.Equal(1, h.Handler.RequestCount);

        var forced = await h.Svc.CheckLatestAsync(forceRefresh: true);
        Assert.NotSame(first, forced);
        Assert.Equal(2, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Check_ErrorResultIsCachedToo()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.NotFound, "{}");

        var first = await h.Svc.CheckLatestAsync();
        var second = await h.Svc.CheckLatestAsync();

        Assert.False(first.Success);
        Assert.Same(first, second);
        Assert.Equal(1, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Check_Disabled_SkipsHttpAndIsNotCached_ForceOverrides()
    {
        using var h = new UpdateHarness(new WcsConfig { UpdateCheckEnabled = false });
        h.RouteRelease(h.NewerTag);

        var disabled = await h.Svc.CheckLatestAsync();
        Assert.False(disabled.Success);
        Assert.Contains("update_check_enabled=false", disabled.StatusMessage);
        Assert.Equal(0, h.Handler.RequestCount);
        Assert.Null(h.Svc.CachedResult); // enabling must take effect immediately

        var forced = await h.Svc.CheckLatestAsync(forceRefresh: true);
        Assert.True(forced.Success);
        Assert.Equal(1, h.Handler.RequestCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("noslash")]
    [InlineData("a/b/c")]
    [InlineData("owner/re po")]
    [InlineData("https://github.com/dAn0id/wcs2")]
    [InlineData("owner/repo?x=1")]
    public async Task Check_InvalidRepo_RejectedWithoutHttp(string repo)
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubRepo = repo });

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("Invalid github_repo", result.StatusMessage);
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Check_NotFound_HintDependsOnToken()
    {
        using (var h = new UpdateHarness())
        {
            h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.NotFound, "{}");
            var result = await h.Svc.CheckLatestAsync();
            Assert.Contains("set github_token", result.StatusMessage);
        }
        using (var h = new UpdateHarness(new WcsConfig { GitHubToken = "tok" }))
        {
            h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.NotFound, "{}");
            var result = await h.Svc.CheckLatestAsync();
            Assert.Contains("lacks repository read access", result.StatusMessage);
        }
    }

    [Fact]
    public async Task Check_Unauthorized_ReportsTokenProblem()
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubToken = "bad" });
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.Unauthorized, "{}");

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("401 Unauthorized", result.StatusMessage);
        Assert.Contains("check github_token", result.StatusMessage);
    }

    [Theory]
    [InlineData(403, "0", "rate limit exceeded")]
    [InlineData(429, "0", "rate limit exceeded")]
    [InlineData(403, "59", "GitHub returned 403")]
    [InlineData(429, null, "GitHub returned 429")]
    [InlineData(500, null, "GitHub API returned HTTP 500")]
    public async Task Check_HttpErrors_MappedToMessages(int status, string? remaining, string expected)
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond((HttpStatusCode)status, "{}",
            configure: r =>
            {
                if (remaining != null) r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", remaining);
            });

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains(expected, result.StatusMessage);
    }

    [Theory]
    [InlineData("{\"tag_name\":\"v9.9.9\",\"draft\":true,\"prerelease\":false,\"assets\":[]}")]
    [InlineData("{\"tag_name\":\"v9.9.9\",\"draft\":false,\"prerelease\":true,\"assets\":[]}")]
    [InlineData("{\"tag_name\":\"v9.9.9\",\"assets\":[]}")] // missing draft/prerelease flags
    public async Task Check_NonStableRelease_Rejected(string json)
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK, json);

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Equal("Expected a published WCS2 release.", result.StatusMessage);
    }

    [Theory]
    [InlineData("{\"draft\":false,\"prerelease\":false,\"assets\":[]}", "missing tag_name")]
    [InlineData("{\"tag_name\":\"  \",\"draft\":false,\"prerelease\":false,\"assets\":[]}", "missing tag_name")]
    [InlineData("{\"tag_name\":\"release-1\",\"draft\":false,\"prerelease\":false,\"assets\":[]}", "Could not parse release version tag")]
    [InlineData("{\"tag_name\":\"v1.2\",\"draft\":false,\"prerelease\":false,\"assets\":[]}", "Could not parse release version tag")]
    [InlineData("not json at all", "Update check failed")]
    public async Task Check_MalformedReleasePayload_Rejected(string json, string expected)
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK, json);

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains(expected, result.StatusMessage);
    }

    [Fact]
    public async Task Check_NoAssetsProperty_StillReportsUpdateWithoutAsset()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            JsonSerializer.Serialize(new { tag_name = h.NewerTag, draft = false, prerelease = false }));

        var result = await h.Svc.CheckLatestAsync();

        Assert.True(result.Success);
        Assert.True(result.UpdateAvailable);
        Assert.Null(result.AssetName);
        Assert.Contains($"no exact {h.AssetName(h.NewerTag)} asset found", result.StatusMessage);
    }

    [Fact]
    public async Task Check_OversizedMetadata_RejectedByContentLength()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK, "{}",
            configure: r => r.Content.Headers.ContentLength = 5L * 1024 * 1024);

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("exceeds maximum allowed size", result.StatusMessage);
    }

    [Fact]
    public async Task Check_OversizedMetadata_RejectedWhileStreaming()
    {
        using var h = new UpdateHarness();
        byte[] big = new byte[4 * 1024 * 1024 + 1];
        Array.Fill(big, (byte)'a');
        h.Routes[UpdateHarness.ReleaseUrl] = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamingContent(big) // no Content-Length to pre-check
        });

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("exceeded maximum allowed size", result.StatusMessage);
    }

    [Fact]
    public async Task Check_Timeout_ReportsTimeout()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] =
            FakeHttpHandler.Throw(new TaskCanceledException("timed out"));

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("timed out after 10s", result.StatusMessage);
    }

    [Fact]
    public async Task Check_TransportError_ReportsFailure()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] =
            FakeHttpHandler.Throw(new HttpRequestException("DNS failure"));

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("Update check failed: DNS failure", result.StatusMessage);
    }

    // --- Redirect validation ---

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.SeeOther)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task Check_RedirectToAllowedHost_FollowedWithoutAuth(HttpStatusCode status)
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubToken = "secret-token" });
        const string cdn = "https://objects.githubusercontent.com/release.json";
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(status, "",
            configure: r => r.Headers.Location = new Uri(cdn));
        h.Routes[cdn] = FakeHttpHandler.Respond(HttpStatusCode.OK, h.ReleaseJson(h.NewerTag));

        var result = await h.Svc.CheckLatestAsync();

        Assert.True(result.Success);
        Assert.Equal(2, h.Handler.RequestCount);
        Assert.Equal("Bearer secret-token", h.Handler.Requests[0].Header("Authorization"));
        Assert.Null(h.Handler.Requests[1].Header("Authorization")); // never forwarded off api.github.com
        Assert.Null(h.Handler.Requests[1].Header("X-GitHub-Api-Version"));
    }

    [Fact]
    public async Task Check_RedirectToDisallowedHost_Refused()
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubToken = "secret-token" });
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.Found, "",
            configure: r => r.Headers.Location = new Uri("https://evil.example.com/release.json"));

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("Refused redirect to disallowed host", result.StatusMessage);
        Assert.Equal(1, h.Handler.RequestCount); // evil host never contacted
    }

    [Fact]
    public async Task Check_RedirectDowngradeToHttp_Refused()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.Found, "",
            configure: r => r.Headers.Location = new Uri("http://github.com/release.json"));

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("Refused redirect", result.StatusMessage);
        Assert.Equal(1, h.Handler.RequestCount);
    }

    [Fact]
    public async Task Check_RedirectLoop_StopsAtHopLimit()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.Found, "",
            configure: r => r.Headers.Location = new Uri(UpdateHarness.ReleaseUrl));

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("exceeded maximum redirect count (5)", result.StatusMessage);
        Assert.Equal(6, h.Handler.RequestCount); // initial + 5 follows
    }

    [Fact]
    public async Task Check_RedirectWithoutLocation_IsPlainHttpError()
    {
        using var h = new UpdateHarness();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.Found, "{}");

        var result = await h.Svc.CheckLatestAsync();

        Assert.False(result.Success);
        Assert.Contains("HTTP 302", result.StatusMessage);
        Assert.Equal(1, h.Handler.RequestCount);
    }

    // --- Config changes / dispose ---

    [Fact]
    public async Task UpdateConfig_RelevantChangesInvalidateCache_UnrelatedDoNot()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);
        await h.Svc.CheckLatestAsync();
        Assert.Equal(1, h.Handler.RequestCount);

        h.Svc.UpdateConfig(new WcsConfig { TelemetryEnabled = false }); // unrelated
        await h.Svc.CheckLatestAsync();
        Assert.Equal(1, h.Handler.RequestCount);

        h.Svc.UpdateConfig(new WcsConfig { GitHubToken = "new-token" }); // relevant
        Assert.Null(h.Svc.CachedResult);
        await h.Svc.CheckLatestAsync();
        Assert.Equal(2, h.Handler.RequestCount);

        h.Svc.UpdateConfig(new WcsConfig { GitHubToken = "new-token", GitHubRepo = "other/repo" });
        Assert.Null(h.Svc.CachedResult);

        h.Svc.UpdateConfig(new WcsConfig { GitHubToken = "new-token", GitHubRepo = "other/repo", UpdateCheckEnabled = false });
        Assert.Null(h.Svc.CachedResult);
    }

    [Fact]
    public async Task Check_ConfigChangedMidFlight_ResultNotCached()
    {
        using var h = new UpdateHarness();
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, h.ReleaseJson(h.NewerTag)));

        var check = h.Svc.CheckLatestAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        h.Svc.UpdateConfig(new WcsConfig { GitHubRepo = "other/repo" });
        release.SetResult();

        var result = await check;
        Assert.True(result.Success);          // caller still gets its answer
        Assert.Null(h.Svc.CachedResult);      // but it must not repopulate the cache
    }

    [Fact]
    public async Task Check_DisposeMidFlight_CancelledAndNotCached()
    {
        using var h = new UpdateHarness();
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource(); // never released
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, h.ReleaseJson(h.NewerTag)));

        var check = h.Svc.CheckLatestAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        h.Svc.Dispose();

        var result = await check.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(result.Success);
        Assert.Contains("cancelled (plugin unloading)", result.StatusMessage);
        Assert.Null(h.Svc.CachedResult);
    }

    [Fact]
    public async Task Check_AfterDispose_NoHttp()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);
        h.Svc.Dispose();

        var result = await h.Svc.CheckLatestAsync(forceRefresh: true);

        Assert.False(result.Success);
        Assert.Contains("cancelled", result.StatusMessage);
        Assert.Equal(0, h.Handler.RequestCount);
    }

    [Fact]
    public async Task TriggerManualCheck_ConsoleRequester_CompletesAndLogs()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);

        h.Svc.TriggerManualCheck(null);

        await HttpTestPlugin.WaitForAsync(
            () => h.Log.Contains("Update check: Update available") && !h.Svc.IsChecking,
            "manual check logged");
        Assert.Equal(1, h.Handler.RequestCount);
    }

    [Fact]
    public void Guards_NullPlayerIsNotRootAdminAndNotifyIsNoOp()
    {
        using var h = new UpdateHarness();

        Assert.False(h.Svc.IsRootAdmin(null));
        h.Svc.NotifyRootAdminOnTeamJoin(null!);
        h.Svc.OnMapStart();
        Assert.Equal(0, h.Handler.RequestCount);
        Assert.False(h.Svc.IsUpdating);
    }

    // --- Pure HTTP helpers ---

    [Theory]
    [InlineData("https://api.github.com/repos/a/b", true)]
    [InlineData("https://github.com/a/b", true)]
    [InlineData("https://objects.githubusercontent.com/x", true)]
    [InlineData("https://release-assets.githubusercontent.com/x", true)]
    [InlineData("http://github.com/a/b", false)]                    // no downgrade
    [InlineData("https://evil.example.com/x", false)]
    [InlineData("https://github.com.evil.example.com/x", false)]    // suffix trick
    [InlineData("https://api.github.com:8443/x", false)]           // non-default port
    [InlineData("https://user:pass@github.com/x", false)]          // userinfo
    [InlineData("not a url", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TryValidateAllowedUrl_AllowlistOnly(string? url, bool expected)
        => Assert.Equal(expected, UpdateService.TryValidateAllowedUrl(url, out _));

    [Fact]
    public void SelectAssetDownloadUrl_TokenPrefersApiUrlOtherwiseBrowser()
    {
        const string api = "https://api.github.com/repos/a/b/releases/assets/1";
        const string browser = "https://github.com/a/b/releases/download/v1/x.zip";

        Assert.Equal(api, UpdateService.SelectAssetDownloadUrl(api, browser, "tok"));
        Assert.Equal(browser, UpdateService.SelectAssetDownloadUrl(api, browser, ""));
        Assert.Equal(api, UpdateService.SelectAssetDownloadUrl(api, null, ""));
        Assert.Equal(browser, UpdateService.SelectAssetDownloadUrl(null, browser, "tok"));
        Assert.Throws<InvalidOperationException>(
            () => UpdateService.SelectAssetDownloadUrl(null, "https://evil.example.com/x.zip", ""));
        Assert.Throws<InvalidOperationException>(
            () => UpdateService.SelectAssetDownloadUrl(null, null, ""));
    }

    [Theory]
    [InlineData("abc123  WCS2-v1.zip", null)] // hash too short
    public void ParseSha256ForAsset_ShortHashIgnored(string line, string? expected)
        => Assert.Equal(expected, UpdateService.ParseSha256ForAsset(line, "WCS2-v1.zip"));

    [Fact]
    public void ParseSha256ForAsset_FormatsAndFiltering()
    {
        string hash = new('a', 64);
        string other = new('b', 64);
        string sums = string.Join("\n",
            "# comment line",
            "",
            $"{other}  WCS2-v0.zip",
            $"{hash} *WCS2-v1.zip",          // binary-mode marker
            $"{other}  sub/dir/WCS2-v2.zip"); // path prefix on another entry

        Assert.Equal(hash, UpdateService.ParseSha256ForAsset(sums, "WCS2-v1.zip"));
        Assert.Equal(hash, UpdateService.ParseSha256ForAsset(sums, "wcs2-V1.ZIP")); // case-insensitive
        Assert.Equal(other, UpdateService.ParseSha256ForAsset(sums, "WCS2-v2.zip"));
        Assert.Null(UpdateService.ParseSha256ForAsset(sums, "missing.zip"));
        Assert.Null(UpdateService.ParseSha256ForAsset("", "WCS2-v1.zip"));
    }

    [Fact]
    public async Task ReadContentAsStringBounded_EnforcesCap()
    {
        using var exact = new StringContent(new string('a', 100), Encoding.UTF8);
        Assert.Equal(100, (await UpdateService.ReadContentAsStringBoundedAsync(
            exact, 100, "label", CancellationToken.None)).Length);

        using var over = new StreamingContent(new byte[101]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UpdateService.ReadContentAsStringBoundedAsync(over, 100, "label", CancellationToken.None));
    }

    internal sealed class StreamingContent : HttpContent
    {
        private readonly byte[] _data;
        public StreamingContent(byte[] data) => _data = data;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(_data, 0, _data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false; // unknown length: forces the streaming cap check
        }
    }
}

public sealed class UpdateInstallHttpTests
{
    // Minimal PE whose assembly metadata says WCS2 <version>, so the
    // extracted-DLL version gate accepts it for the matching release tag.
    private static byte[] FakeWcs2Dll(string version)
    {
        var md = new MetadataBuilder();
        md.AddModule(0, md.GetOrAddString("WCS2.dll"), md.GetOrAddGuid(Guid.NewGuid()), default, default);
        md.AddAssembly(md.GetOrAddString("WCS2"), Version.Parse(version + ".0"),
            default, default, default, AssemblyHashAlgorithm.Sha1);
        var pe = new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(md), new BlobBuilder());
        var blob = new BlobBuilder();
        pe.Serialize(blob);
        return blob.ToArray();
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static string Sha256Hex(byte[] data)
        => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static byte[] ReleaseZip(UpdateHarness h, byte[]? dll = null)
        => Zip(
            ("WCS2/WCS2.dll", dll ?? FakeWcs2Dll(h.NewerVersion)),
            ("WCS2/WCS2.pdb", Encoding.UTF8.GetBytes("symbols")),
            ("WCS2/lang/en.json", Encoding.UTF8.GetBytes("{\"new\":true}")),
            ("WCS2/configs/wcs.json", Encoding.UTF8.GetBytes("{\"shipped\":true}")),
            ("WCS2/data/telemetry_key.pkcs8", Encoding.UTF8.GetBytes("shipped-key")));

    private static void SeedModule(UpdateHarness h)
    {
        Directory.CreateDirectory(Path.Combine(h.ModuleDir, "configs"));
        Directory.CreateDirectory(Path.Combine(h.ModuleDir, "data"));
        Directory.CreateDirectory(Path.Combine(h.ModuleDir, "lang"));
        File.WriteAllText(Path.Combine(h.ModuleDir, "WCS2.dll"), "old dll");
        File.WriteAllText(Path.Combine(h.ModuleDir, "configs", "wcs.json"), "user config");
        File.WriteAllText(Path.Combine(h.ModuleDir, "data", "telemetry_key.pkcs8"), "user key");
        File.WriteAllText(Path.Combine(h.ModuleDir, "lang", "en.json"), "{\"old\":true}");
    }

    private static void RouteDownloads(UpdateHarness h, byte[] zip, string? sums = null)
    {
        h.Routes[h.AssetBrowserUrl(h.NewerTag)] =
            FakeHttpHandler.RespondBytes(HttpStatusCode.OK, zip);
        h.Routes[h.ShaBrowserUrl(h.NewerTag)] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            sums ?? $"{Sha256Hex(zip)}  {h.AssetName(h.NewerTag)}\n", "text/plain");
    }

    [Fact]
    public async Task Install_HappyPath_VerifiesChecksumAndPreservesUserData()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(FakeWcs2Dll(h.NewerVersion).Length,
            File.ReadAllBytes(Path.Combine(h.ModuleDir, "WCS2.dll")).Length);
        Assert.Equal("symbols", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.pdb")));
        Assert.Equal("{\"new\":true}", File.ReadAllText(Path.Combine(h.ModuleDir, "lang", "en.json")));
        // Protected paths from the archive must never overwrite user state.
        Assert.Equal("user config", File.ReadAllText(Path.Combine(h.ModuleDir, "configs", "wcs.json")));
        Assert.Equal("user key", File.ReadAllText(Path.Combine(h.ModuleDir, "data", "telemetry_key.pkcs8")));
        Assert.False(Directory.Exists(Path.Combine(h.ModuleDir, ".update_tmp")));
        Assert.False(h.Svc.IsUpdating);
        Assert.True(h.Log.Contains("Verified SHA256"));
        Assert.True(h.Log.Contains($"Installed v{h.NewerVersion}"));

        // release metadata -> zip -> checksums, downloads ask for octet-stream
        Assert.Equal(3, h.Handler.RequestCount);
        Assert.Equal("application/octet-stream", h.Handler.Requests[1].Header("Accept"));
        Assert.Null(h.Handler.Requests[1].Header("Authorization"));
    }

    [Fact]
    public async Task Install_WithToken_DownloadsViaApiAndStripsAuthOnCdnRedirect()
    {
        using var h = new UpdateHarness(new WcsConfig { GitHubToken = "secret-token" });
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        const string cdn = "https://release-assets.githubusercontent.com/asset.zip";
        h.RouteRelease(h.NewerTag);
        h.Routes[UpdateHarness.AssetApiUrl] = FakeHttpHandler.Respond(HttpStatusCode.Found, "",
            configure: r => r.Headers.Location = new Uri(cdn));
        h.Routes[cdn] = FakeHttpHandler.RespondBytes(HttpStatusCode.OK, zip);
        h.Routes[UpdateHarness.ShaApiUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            $"{Sha256Hex(zip)}  {h.AssetName(h.NewerTag)}\n", "text/plain");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.True(h.Log.Contains($"Installed v{h.NewerVersion}"));
        Assert.Equal(0, h.RequestsTo(h.AssetBrowserUrl(h.NewerTag))); // browser URL unused with token
        var apiAsset = h.Handler.Requests.Single(r => r.Uri.AbsoluteUri == UpdateHarness.AssetApiUrl);
        Assert.Equal("Bearer secret-token", apiAsset.Header("Authorization"));
        var cdnReq = h.Handler.Requests.Single(r => r.Uri.AbsoluteUri == cdn);
        Assert.Null(cdnReq.Header("Authorization"));
        var shaReq = h.Handler.Requests.Single(r => r.Uri.AbsoluteUri == UpdateHarness.ShaApiUrl);
        Assert.Equal("Bearer secret-token", shaReq.Header("Authorization"));
    }

    [Fact]
    public async Task Install_ReusesFreshCachedCheck()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip);

        await h.Svc.CheckLatestAsync();
        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(1, h.RequestsTo(UpdateHarness.ReleaseUrl)); // no second metadata fetch
        Assert.True(h.Log.Contains($"Installed v{h.NewerVersion}"));
    }

    [Fact]
    public async Task Install_ChecksumMismatch_AbortsAndKeepsOldDll()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip, sums: $"{new string('0', 64)}  {h.AssetName(h.NewerTag)}\n");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("SHA256 mismatch"));
        Assert.True(h.Log.Contains("checksum mismatch! Update aborted"));
        Assert.False(Directory.Exists(Path.Combine(h.ModuleDir, ".update_tmp")));
        Assert.False(h.Svc.IsUpdating);
    }

    [Fact]
    public async Task Install_ChecksumEntryMissing_Aborts()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip, sums: $"{Sha256Hex(zip)}  some-other-file.zip\n");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("did not contain an entry"));
    }

    [Fact]
    public async Task Install_OversizedChecksums_Aborts()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip, sums: new string('a', 300 * 1024));

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("SHA256SUMS.txt"));
        Assert.True(h.Log.Contains("maximum allowed size"));
    }

    [Fact]
    public async Task Install_DownloadHttpError_Aborts()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.NewerTag);
        h.Routes[h.AssetBrowserUrl(h.NewerTag)] =
            FakeHttpHandler.Respond(HttpStatusCode.NotFound, "gone", "text/plain");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("Update failed"));
        Assert.False(h.Svc.IsUpdating);
    }

    [Fact]
    public async Task Install_OversizedDownload_RefusedByContentLength()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.NewerTag);
        h.Routes[h.AssetBrowserUrl(h.NewerTag)] = FakeHttpHandler.RespondBytes(
            HttpStatusCode.OK, new byte[16],
            configure: r => r.Content.Headers.ContentLength = 101L * 1024 * 1024);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("exceeds maximum allowed size (100 MiB)"));
    }

    [Fact]
    public async Task Install_DisallowedAssetHost_NeverContacted()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.NewerTag, zipBrowserUrl: "https://evil.example.com/WCS2.zip");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("Refused disallowed update asset URL"));
        Assert.Equal(1, h.Handler.RequestCount); // only the release metadata
    }

    [Fact]
    public async Task Install_NoUpdateAvailable_DoesNotDownload()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.SameTag);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(1, h.Handler.RequestCount);
        Assert.True(h.Log.Contains("already up to date"));
        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
    }

    [Fact]
    public async Task Install_CheckFails_DoesNotDownload()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.NotFound, "{}");

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(1, h.Handler.RequestCount);
        Assert.True(h.Log.Contains("404"));
    }

    [Fact]
    public async Task Install_MissingChecksumAsset_AbortsBeforeDownload()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.NewerTag, includeSha: false);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(1, h.Handler.RequestCount);
        Assert.True(h.Log.Contains("missing required SHA256SUMS.txt"));
    }

    [Fact]
    public async Task Install_MissingExactAsset_AbortsBeforeDownload()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        // Release ships only a differently-versioned zip (WCS-139 scenario).
        h.Routes[UpdateHarness.ReleaseUrl] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            JsonSerializer.Serialize(new
            {
                tag_name = h.NewerTag,
                draft = false,
                prerelease = false,
                assets = new[]
                {
                    new
                    {
                        name = h.AssetName(h.OlderTag),
                        browser_download_url = h.AssetBrowserUrl(h.OlderTag),
                        url = UpdateHarness.AssetApiUrl
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        browser_download_url = h.ShaBrowserUrl(h.NewerTag),
                        url = UpdateHarness.ShaApiUrl
                    }
                }
            }));

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(1, h.Handler.RequestCount);
        Assert.True(h.Log.Contains($"no exact {h.AssetName(h.NewerTag)} asset"));
    }

    [Fact]
    public async Task Install_BackupFailurePreventsReplacement()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, ReleaseZip(h));
        bool invoked = false;
        h.Svc.BeforeInstallAsync = () =>
        {
            invoked = true;
            throw new IOException("Backup failed");
        };
        await h.Svc.InstallLatestUpdateAsync(null);
        Assert.True(invoked);
        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.False(Directory.Exists(Path.Combine(h.ModuleDir, ".update_tmp")));
    }

    [Fact]
    public async Task Install_NotAZip_Aborts()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] garbage = Encoding.UTF8.GetBytes("this is not a zip archive");
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, garbage);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("Update failed"));
        Assert.False(Directory.Exists(Path.Combine(h.ModuleDir, ".update_tmp")));
    }

    [Fact]
    public async Task Install_ArchiveWithoutDll_Aborts()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = Zip(("WCS2/readme.txt", Encoding.UTF8.GetBytes("hello")));
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("does not contain WCS2/WCS2.dll"));
    }

    [Fact]
    public async Task Install_MisPackagedDllVersion_Refused()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        // Archive named for the new tag but containing the current (older)
        // DLL: checksum is valid, version gate must refuse (WCS-139).
        byte[] zip = ReleaseZip(h, dll: FakeWcs2Dll(h.CurrentVersion));
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip);

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal("old dll", File.ReadAllText(Path.Combine(h.ModuleDir, "WCS2.dll")));
        Assert.True(h.Log.Contains("mis-packaged"));
    }

    [Fact]
    public async Task Install_ConcurrentSecondAttempt_Rejected()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        h.RouteRelease(h.NewerTag);
        h.Routes[h.AssetBrowserUrl(h.NewerTag)] = FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.RespondBytes(HttpStatusCode.OK, zip));
        h.Routes[h.ShaBrowserUrl(h.NewerTag)] = FakeHttpHandler.Respond(HttpStatusCode.OK,
            $"{Sha256Hex(zip)}  {h.AssetName(h.NewerTag)}\n", "text/plain");

        var first = h.Svc.InstallLatestUpdateAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(h.Svc.IsUpdating);

        await h.Svc.InstallLatestUpdateAsync(null).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(h.Log.Contains("already in progress"));

        release.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(h.Svc.IsUpdating);
        Assert.True(h.Log.Contains($"Installed v{h.NewerVersion}"));
    }

    [Fact]
    public async Task TriggerInstallUpdate_ConsoleRequester_Installs()
    {
        using var h = new UpdateHarness();
        SeedModule(h);
        byte[] zip = ReleaseZip(h);
        h.RouteRelease(h.NewerTag);
        RouteDownloads(h, zip);

        h.Svc.TriggerInstallUpdate(null);

        await HttpTestPlugin.WaitForAsync(
            () => h.Log.Contains($"Installed v{h.NewerVersion}") && !h.Svc.IsUpdating,
            "triggered install finished");
    }

    [Fact]
    public async Task Install_AfterDispose_NoHttp()
    {
        using var h = new UpdateHarness();
        h.RouteRelease(h.NewerTag);
        h.Svc.Dispose();

        await h.Svc.InstallLatestUpdateAsync(null);

        Assert.Equal(0, h.Handler.RequestCount);
    }
}
