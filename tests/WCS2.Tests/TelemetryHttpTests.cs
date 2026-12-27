using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// TelemetryService report state machine over a fake HttpMessageHandler:
// signed WCS2T1 payload construction, keypair persistence, and the
// 200/202/429/503/error/timeout response handling with its backoff schedule.
// No real network and no CS2 server: the handler and the main-thread marshal
// are injected through the internal test-seam constructor.
public sealed class TelemetryHttpTests : IDisposable
{
    private static readonly Uri Endpoint = new("https://wcs2stats.tactical-waiting.com/api/v1/report");
    private const string KeyFile = "telemetry_key.pkcs8";

    private readonly string _root = HttpTestPlugin.NewTempDir("wcs2-telemetry-");
    private readonly string _moduleDir;
    private readonly List<TelemetryService> _services = new();

    public TelemetryHttpTests() => _moduleDir = Path.Combine(_root, "module");

    public void Dispose()
    {
        foreach (var svc in _services) svc.Dispose();
        HttpTestPlugin.DeleteTempDir(_root);
    }

    private sealed class TagChanges
    {
        public int Count;
    }

    private (TelemetryService Svc, CapturingHttpLogger Log, TagChanges Tags) Create(
        FakeHttpHandler handler,
        bool enabled = true,
        Func<int>? raceCount = null,
        string? moduleDir = null)
    {
        var log = new CapturingHttpLogger();
        var tags = new TagChanges();
        var svc = new TelemetryService(
            HttpTestPlugin.Create(moduleDir ?? _moduleDir),
            new WcsConfig { TelemetryEnabled = enabled },
            log,
            () => Interlocked.Increment(ref tags.Count),
            raceCount ?? (() => 21),
            handler,
            marshalOverride: action => action());
        _services.Add(svc);
        return (svc, log, tags);
    }

    private static Task<int> Report(TelemetryService svc, int races = 21, string keyFile = KeyFile)
        => svc.ExecuteReportAsync(Endpoint, 27015, "3.6.11", races, keyFile, intervalSeconds: 300);

    private string KeyPath(string? moduleDir = null)
        => Path.Combine(moduleDir ?? _moduleDir, "data", KeyFile);

    // --- Signed request construction ---

    [Fact]
    public async Task SignedRequest_PayloadHeadersAndSignatureVerify()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler);

        int delay = await Report(svc);

        Assert.Equal(300, delay);
        var req = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, req.Method);
        Assert.Equal(Endpoint, req.Uri);
        Assert.Equal("application/json", req.Header("Accept"));
        Assert.Equal("WCS2/3.6.11", req.Header("User-Agent"));
        Assert.StartsWith("application/json", req.Header("Content-Type"));

        string ts = req.Header("X-Timestamp")!;
        long tsUnix = long.Parse(ts);
        Assert.InRange(tsUnix, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5);
        string nonce = req.Header("X-Nonce")!;
        Assert.Matches("^[0-9a-f]{32}$", nonce);

        using var doc = JsonDocument.Parse(req.BodyText);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal(27015, root.GetProperty("port").GetInt32());
        Assert.Equal("3.6.11", root.GetProperty("version").GetString());
        Assert.Equal(21, root.GetProperty("races").GetInt32());

        byte[] spki = Convert.FromBase64String(root.GetProperty("pub").GetString()!);
        Assert.Equal(91, spki.Length); // ECDSA P-256 SubjectPublicKeyInfo
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(spki, out int read);
        Assert.Equal(spki.Length, read);
        byte[] signed = Encoding.UTF8.GetBytes($"WCS2T1\n{ts}\n{nonce}\n{req.BodyText}");
        byte[] signature = Convert.FromBase64String(req.Header("X-Signature")!);
        Assert.True(ecdsa.VerifyData(signed, signature, HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));

        string fingerprint = Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant()[..32];
        Assert.Equal(fingerprint, svc.KeyFingerprint);
        string status = svc.GetStatusSummary();
        Assert.Contains("state=verified", status);
        Assert.Contains($"key_id={fingerprint}", status);
        Assert.Contains("http=200", status);
        Assert.DoesNotContain("(attempt)", status);

        Assert.True(File.Exists(KeyPath()));
        if (OperatingSystem.IsLinux())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(KeyPath()));
    }

    [Fact]
    public async Task Reports_UseFreshNonceEachTime()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"),
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler);

        await Report(svc);
        await Report(svc);

        Assert.NotEqual(handler.Requests[0].Header("X-Nonce"), handler.Requests[1].Header("X-Nonce"));
        Assert.NotEqual(handler.Requests[0].Header("X-Signature"), handler.Requests[1].Header("X-Signature"));
        // Same keypair across reports: identical public key in both payloads.
        Assert.Equal(
            JsonDocument.Parse(handler.Requests[0].BodyText).RootElement.GetProperty("pub").GetString(),
            JsonDocument.Parse(handler.Requests[1].BodyText).RootElement.GetProperty("pub").GetString());
    }

    // --- Keypair persistence ---

    [Fact]
    public async Task KeyPair_PersistedAndReusedAcrossInstances()
    {
        var handler1 = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc1, _, _) = Create(handler1);
        await Report(svc1);
        byte[] keyBytes = File.ReadAllBytes(KeyPath());
        string fingerprint = svc1.KeyFingerprint;
        svc1.Dispose();

        var handler2 = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc2, log2, _) = Create(handler2);
        await Report(svc2);

        Assert.Equal(fingerprint, svc2.KeyFingerprint);
        Assert.Equal(keyBytes, File.ReadAllBytes(KeyPath())); // not rewritten
        Assert.False(log2.Contains("Generated new telemetry"));
    }

    [Fact]
    public async Task CorruptKeyFile_IsRegenerated()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath())!);
        File.WriteAllBytes(KeyPath(), Encoding.UTF8.GetBytes("not a pkcs8 key"));
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log, _) = Create(handler);

        Assert.Equal(300, await Report(svc));

        Assert.Contains("state=verified", svc.GetStatusSummary());
        Assert.True(log.Contains("could not be loaded; regenerating"));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(File.ReadAllBytes(KeyPath()), out _);
        Assert.Equal(256, ecdsa.KeySize);
    }

    [Fact]
    public async Task KeyFileWithTrailingBytes_IsRegenerated()
    {
        using var original = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath())!);
        File.WriteAllBytes(KeyPath(), original.ExportPkcs8PrivateKey().Concat(new byte[] { 0x00 }).ToArray());
        string originalFingerprint = Convert.ToHexString(
            SHA256.HashData(original.ExportSubjectPublicKeyInfo())).ToLowerInvariant()[..32];
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log, _) = Create(handler);

        await Report(svc);

        Assert.True(log.Contains("contains trailing bytes; regenerating"));
        Assert.NotEqual(originalFingerprint, svc.KeyFingerprint);
    }

    [Fact]
    public async Task NonP256KeyFile_IsRegenerated()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath())!);
        File.WriteAllBytes(KeyPath(), p384.ExportPkcs8PrivateKey());
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log, _) = Create(handler);

        await Report(svc);

        Assert.True(log.Contains("not a valid NIST P-256 key"));
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(File.ReadAllBytes(KeyPath()), out _);
        Assert.Equal(256, ecdsa.KeySize);
    }

    [Fact]
    public async Task OversizedKeyFile_IsRegenerated()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath())!);
        File.WriteAllBytes(KeyPath(), new byte[5000]);
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log, _) = Create(handler);

        await Report(svc);

        Assert.True(log.Contains("unexpected size"));
        Assert.Contains("state=verified", svc.GetStatusSummary());
    }

    [Fact]
    public async Task UnwritableDataDir_FallsBackToEphemeralKey()
    {
        // data/ exists as a regular file, so creating the directory (and the
        // key file inside it) must fail; reporting continues with an
        // in-memory key instead of aborting.
        Directory.CreateDirectory(_moduleDir);
        File.WriteAllText(Path.Combine(_moduleDir, "data"), "blocking file");
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log, _) = Create(handler);

        Assert.Equal(300, await Report(svc));

        Assert.Contains("state=verified", svc.GetStatusSummary());
        Assert.True(log.Contains("using ephemeral in-memory key"));
        Assert.NotEqual(string.Empty, svc.KeyFingerprint);
    }

    [Fact]
    public async Task KeyFileNameTraversal_StaysInsideDataDir()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler);

        await Report(svc, keyFile: "../../evil.pkcs8");

        Assert.True(File.Exists(Path.Combine(_moduleDir, "data", "evil.pkcs8")));
        Assert.False(File.Exists(Path.Combine(_root, "evil.pkcs8")));
    }

    [Theory]
    [InlineData(null, "telemetry_key.pkcs8")]
    [InlineData("", "telemetry_key.pkcs8")]
    [InlineData("   ", "telemetry_key.pkcs8")]
    [InlineData("..", "telemetry_key.pkcs8")]
    [InlineData("../secret.pkcs8", "secret.pkcs8")]
    [InlineData("a/b/c.pkcs8", "c.pkcs8")]
    [InlineData(@"a\b.pkcs8", "b.pkcs8")]
    [InlineData("custom.pkcs8", "custom.pkcs8")]
    public void SanitizeKeyFileName_StripsDirectories(string? raw, string expected)
        => Assert.Equal(expected, TelemetryService.SanitizeKeyFileName(raw));

    [Theory]
    [InlineData(null, "0.0.0")]
    [InlineData("", "0.0.0")]
    [InlineData("   ", "0.0.0")]
    [InlineData("!!!", "0.0.0")]
    [InlineData("3.6.11", "3.6.11")]
    [InlineData("1.2-beta+build", "1.2-beta+build")]
    [InlineData("3.6.11\r\nX-Injected: 1", "3.6.11X-Injected1")] // header injection stripped
    [InlineData("123456789012345678901234567890", "123456789012345678901234")] // truncated to 24
    public void SanitizeVersion_KeepsOnlyHeaderSafeChars(string? raw, string expected)
        => Assert.Equal(expected, TelemetryService.SanitizeVersion(raw));

    [Theory]
    [InlineData("{\"error\":\"db_down\"}", "db_down")]
    [InlineData("{\"error\":42}", null)]
    [InlineData("{\"other\":\"x\"}", null)]
    [InlineData("[\"error\"]", null)]
    [InlineData("not json", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ExtractJsonError_OnlyStringErrorField(string? body, string? expected)
        => Assert.Equal(expected, TelemetryService.ExtractJsonError(body));

    // --- 200 / 202 handling ---

    [Fact]
    public async Task Verified_ProbeFailed_IsReportedButStillVerified()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{\"probe\":\"failed\"}"));
        var (svc, log, _) = Create(handler);

        Assert.Equal(300, await Report(svc));

        string status = svc.GetStatusSummary();
        Assert.Contains("state=verified (probe_failed)", status);
        Assert.Contains("detail=A2S probe failed", status);
        Assert.True(log.Contains("A2S probe failed"));
    }

    [Fact]
    public async Task Verified_UnparseableBody_StillCountsAsVerified()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "<html>ok</html>"));
        var (svc, _, _) = Create(handler);

        Assert.Equal(300, await Report(svc));
        Assert.Contains("state=verified,", svc.GetStatusSummary());
    }

    [Fact]
    public async Task Pending_ValidTag_InjectedThenClearedOnVerified()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.Accepted,
                "{\"tag\":\"wcs2v-0123456789ab\",\"retry\":30}"),
            FakeHttpHandler.Respond(HttpStatusCode.Accepted,
                "{\"tag\":\"wcs2v-0123456789ab\",\"retry\":600}"),
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{\"probe\":\"ok\"}"));
        var (svc, log, tags) = Create(handler);

        // Server asked for 30s; the client enforces its 62s minimum so the
        // sv_tags challenge is visible to the verifier before the retry.
        Assert.Equal(62, await Report(svc));
        Assert.Equal("wcs2v-0123456789ab", svc.ActiveChallengeTag);
        Assert.Equal(1, tags.Count);
        Assert.Contains("state=pending", svc.GetStatusSummary());
        Assert.Contains("http=202", svc.GetStatusSummary());
        Assert.True(log.Contains("challenge received"));

        // Same tag again: still re-applied to sv_tags (a map change may have
        // cleared it), and a longer server retry is honored.
        Assert.Equal(600, await Report(svc));
        Assert.Equal(2, tags.Count);

        Assert.Equal(300, await Report(svc));
        Assert.Null(svc.ActiveChallengeTag);
        Assert.Equal(3, tags.Count); // cleared tag is pushed to sv_tags too
        Assert.Contains("state=verified,", svc.GetStatusSummary());
    }

    [Fact]
    public async Task Pending_NonNumericRetry_FallsBackToMinimumDelay()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.Accepted,
            "{\"tag\":\"wcs2v-abcdef012345\",\"retry\":\"soon\"}"));
        var (svc, _, _) = Create(handler);

        Assert.Equal(62, await Report(svc));
        Assert.Equal("wcs2v-abcdef012345", svc.ActiveChallengeTag);
    }

    [Fact]
    public async Task Pending_InvalidTag_IgnoredWithGrowingBackoff()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.Accepted, "{}"),
            FakeHttpHandler.Respond(HttpStatusCode.Accepted, "{\"tag\":\"evil-tag\"}"),
            FakeHttpHandler.Respond(HttpStatusCode.Accepted, "{\"tag\":\"wcs2v-XYZ\"}"),
            FakeHttpHandler.Respond(HttpStatusCode.Accepted, "not json"),
            FakeHttpHandler.Respond(HttpStatusCode.Accepted, "{\"tag\":\"wcs2v-0123456789abc\"}"));
        var (svc, log, tags) = Create(handler);

        // A 202 without a valid challenge tag is a failure: exponential
        // backoff 300/600/1200, capped at 1800, and no tag is ever applied.
        Assert.Equal(300, await Report(svc));
        Assert.Equal(600, await Report(svc));
        Assert.Equal(1200, await Report(svc));
        Assert.Equal(1800, await Report(svc));
        Assert.Equal(1800, await Report(svc));

        Assert.Null(svc.ActiveChallengeTag);
        Assert.Equal(0, tags.Count);
        string status = svc.GetStatusSummary();
        Assert.Contains("state=error", status);
        Assert.Contains("detail=Invalid challenge tag in 202 response", status);
        Assert.Contains("http=202", status);
        Assert.True(log.Contains("invalid challenge tag"));
    }

    // --- 429 / 503 / other errors ---

    [Fact]
    public async Task RateLimited_RetryAfterDelta_IsClamped()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.TooManyRequests, "{\"error\":\"slow_down\"}",
                configure: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(5))),
            FakeHttpHandler.Respond(HttpStatusCode.TooManyRequests, "{}",
                configure: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7200))),
            FakeHttpHandler.Respond(HttpStatusCode.ServiceUnavailable, "{\"error\":\"maintenance\"}"));
        var (svc, log, _) = Create(handler);

        Assert.Equal(60, await Report(svc));   // clamped up to the 60s floor
        string status = svc.GetStatusSummary();
        Assert.Contains("state=backoff (429)", status);
        Assert.Contains("detail=slow_down (retry in 60s)", status);

        Assert.Equal(3600, await Report(svc)); // clamped down to the 1h ceiling
        Assert.Equal(300, await Report(svc));  // 503 without header: default
        Assert.Contains("state=backoff (503)", svc.GetStatusSummary());
        Assert.Contains("detail=maintenance (retry in 300s)", svc.GetStatusSummary());
        Assert.True(log.Contains("retrying in 60s"));
    }

    [Fact]
    public async Task RateLimited_RetryAfterDate_IsHonoredAndClamped()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.TooManyRequests, "{}",
                configure: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                    DateTimeOffset.UtcNow.AddSeconds(120))),
            FakeHttpHandler.Respond(HttpStatusCode.TooManyRequests, "{}",
                configure: r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                    DateTimeOffset.UtcNow.AddSeconds(-120))));
        var (svc, _, _) = Create(handler);

        Assert.InRange(await Report(svc), 110, 120);
        Assert.Equal(60, await Report(svc)); // past date clamps to the floor
    }

    [Fact]
    public async Task HttpErrors_BackoffGrowsAndSuccessResetsIt()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Respond(HttpStatusCode.InternalServerError, "{\"error\":\"db_down\"}"),
            FakeHttpHandler.Respond(HttpStatusCode.BadRequest, "plain failure", "text/plain"),
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"),
            FakeHttpHandler.Respond(HttpStatusCode.InternalServerError, "{}"));
        var (svc, log, _) = Create(handler);

        Assert.Equal(300, await Report(svc));
        string status = svc.GetStatusSummary();
        Assert.Contains("state=error", status);
        Assert.Contains("detail=HTTP 500 (db_down)", status);
        Assert.Contains("http=500", status);

        Assert.Equal(600, await Report(svc));
        Assert.Contains("detail=HTTP 400 (Bad Request)", svc.GetStatusSummary());

        Assert.Equal(300, await Report(svc)); // verified, failure streak reset
        Assert.Equal(300, await Report(svc)); // first failure again, not 1200
        Assert.True(log.Contains("backing off 600s"));
    }

    [Fact]
    public async Task TransportFailures_TimeoutAndNetworkErrorBackoff()
    {
        var handler = new FakeHttpHandler(
            FakeHttpHandler.Throw(new HttpRequestException("connection refused")),
            FakeHttpHandler.Throw(new TaskCanceledException("The request was canceled due to timeout")));
        var (svc, _, _) = Create(handler);

        Assert.Equal(300, await Report(svc));
        Assert.Contains("detail=connection refused", svc.GetStatusSummary());
        Assert.DoesNotContain("http=", svc.GetStatusSummary());

        Assert.Equal(600, await Report(svc));
        Assert.Contains("detail=request timed out", svc.GetStatusSummary());
    }

    // --- Mid-flight disable / dispose ---

    [Fact]
    public async Task DisabledMidFlight_LateResponseIsDiscarded()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var handler = new FakeHttpHandler(FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}")));
        var (svc, _, _) = Create(handler);

        var report = Report(svc);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        svc.UpdateConfig(new WcsConfig { TelemetryEnabled = false });
        release.SetResult();

        Assert.Equal(300, await report);
        string status = svc.GetStatusSummary();
        Assert.Contains("enabled=false", status);
        Assert.Contains("state=disabled", status);
        Assert.DoesNotContain("http=200", status);
    }

    [Fact]
    public async Task DisposeMidFlight_CancelsCleanlyAndBlocksFurtherReports()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource(); // never released; dispose cancels
        var handler = new FakeHttpHandler(FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}")));
        var (svc, _, _) = Create(handler);

        var report = Report(svc);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        svc.Dispose();

        Assert.Equal(300, await report.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.DoesNotContain("state=error", svc.GetStatusSummary());

        // No further HTTP after dispose, manual trigger reports shutdown.
        Assert.Equal(300, await Report(svc));
        Assert.Equal(1, handler.RequestCount);
        Assert.False(svc.TryTriggerManualReport(out string message));
        Assert.Contains("shutting down", message);
    }

    // --- Manual trigger & lifecycle ---

    [Fact]
    public async Task ManualReport_EndToEnd_ThenRateLimited()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, tags) = Create(handler, raceCount: () => 5000); // clamped to 1000

        Assert.True(svc.TryTriggerManualReport(out string message));
        Assert.Contains("Sending telemetry report", message);
        Assert.Contains("races=1000", message);

        await HttpTestPlugin.WaitForAsync(
            () => svc.GetStatusSummary().Contains("state=verified"), "manual report verified");
        var req = Assert.Single(handler.Requests);
        using var doc = JsonDocument.Parse(req.BodyText);
        Assert.Equal(1000, doc.RootElement.GetProperty("races").GetInt32());
        Assert.InRange(doc.RootElement.GetProperty("port").GetInt32(), 1024, 65535);
        Assert.True(tags.Count >= 1); // sv_tags sync before reporting

        Assert.False(svc.TryTriggerManualReport(out string limited));
        Assert.Contains("rate-limited", limited);
        Assert.Equal(1, handler.RequestCount);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(0)]
    public async Task ManualReport_RaceCountClampedAtZero(int races)
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler, raceCount: () => races);

        Assert.True(svc.TryTriggerManualReport(out _));
        await HttpTestPlugin.WaitForAsync(() => handler.RequestCount == 1, "request sent");
        using var doc = JsonDocument.Parse(handler.Requests[0].BodyText);
        Assert.Equal(0, doc.RootElement.GetProperty("races").GetInt32());
    }

    [Fact]
    public async Task ManualReport_ThrowingRaceCountGetter_ReportsZero()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler, raceCount: () => throw new InvalidOperationException("registry gone"));

        Assert.True(svc.TryTriggerManualReport(out _));
        await HttpTestPlugin.WaitForAsync(() => handler.RequestCount == 1, "request sent");
        using var doc = JsonDocument.Parse(handler.Requests[0].BodyText);
        Assert.Equal(0, doc.RootElement.GetProperty("races").GetInt32());
    }

    [Fact]
    public async Task ManualReport_WhileInFlight_IsRejected()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var handler = new FakeHttpHandler(FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}")));
        var (svc, _, _) = Create(handler);

        Assert.True(svc.TryTriggerManualReport(out _));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(svc.TryTriggerManualReport(out string message));
        Assert.Contains("already in progress", message);

        release.SetResult();
        await HttpTestPlugin.WaitForAsync(
            () => svc.GetStatusSummary().Contains("state=verified"), "report verified");
    }

    [Fact]
    public void DisabledService_ManualReportRejectedAndStatusShowsDisabled()
    {
        var handler = new FakeHttpHandler();
        var (svc, _, _) = Create(handler, enabled: false);

        svc.Start();

        Assert.False(svc.TryTriggerManualReport(out string message));
        Assert.Contains("telemetry_enabled=false", message);
        Assert.Equal(0, handler.RequestCount);
        string status = svc.GetStatusSummary();
        Assert.Contains("enabled=false", status);
        Assert.Contains("state=disabled", status);
        Assert.Contains("last_report=never", status);
        Assert.False(File.Exists(KeyPath())); // no keypair generated while disabled
    }

    [Fact]
    public void Start_Enabled_LoadsKeyAndSchedules()
    {
        var handler = new FakeHttpHandler();
        var (svc, _, _) = Create(handler);

        string before = svc.GetStatusSummary();
        Assert.Contains("state=idle", before);
        Assert.Contains("key_id=none", before);
        Assert.Contains("challenge_tag=none", before);
        Assert.Contains("races=21", before);
        Assert.Contains("endpoint=https://wcs2stats.tactical-waiting.com/api/v1/report", before);

        svc.Start();

        Assert.Contains("state=scheduled", svc.GetStatusSummary());
        Assert.True(File.Exists(KeyPath()));
        Assert.Equal(0, handler.RequestCount); // first report is timer-delayed
    }

    [Fact]
    public async Task UpdateConfig_ToggleLifecycle_ClearsChallengeTagOnDisable()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.Accepted,
            "{\"tag\":\"wcs2v-0123456789ab\",\"retry\":120}"));
        var (svc, _, tags) = Create(handler, enabled: false);
        svc.Start();
        Assert.Contains("state=disabled", svc.GetStatusSummary());

        svc.UpdateConfig(new WcsConfig { TelemetryEnabled = true });
        Assert.Contains("state=scheduled", svc.GetStatusSummary());
        Assert.True(File.Exists(KeyPath()));

        await Report(svc);
        Assert.Equal("wcs2v-0123456789ab", svc.ActiveChallengeTag);
        int tagsBeforeDisable = tags.Count;

        svc.UpdateConfig(new WcsConfig { TelemetryEnabled = false });
        Assert.Null(svc.ActiveChallengeTag);
        Assert.Equal(tagsBeforeDisable + 1, tags.Count); // tag removal pushed to sv_tags
        Assert.Contains("state=disabled", svc.GetStatusSummary());

        svc.UpdateConfig(new WcsConfig { TelemetryEnabled = true });
        Assert.Contains("state=scheduled", svc.GetStatusSummary());
    }

    [Fact]
    public void UpdateConfig_BeforeStart_LoadsKeyButDoesNotSchedule()
    {
        var handler = new FakeHttpHandler();
        var (svc, _, _) = Create(handler, enabled: false);

        svc.UpdateConfig(new WcsConfig { TelemetryEnabled = true });

        // Enabling before Start() prepares the keypair; scheduling is left to
        // Start() so plugin load order cannot double-schedule reports.
        Assert.True(File.Exists(KeyPath()));
        Assert.Contains("state=idle", svc.GetStatusSummary());
        Assert.Equal(0, handler.RequestCount);

        svc.Start();
        Assert.Contains("state=scheduled", svc.GetStatusSummary());
    }

    // --- Scheduled (timer) path ---

    [Fact]
    public async Task ScheduledReport_SendsAndVerifies()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, tags) = Create(handler);

        svc.TriggerScheduledReportFromMainThread();

        await HttpTestPlugin.WaitForAsync(
            () => svc.GetStatusSummary().Contains("state=verified"), "scheduled report verified");
        Assert.Equal(1, handler.RequestCount);
        Assert.True(tags.Count >= 1); // sv_tags sync before reporting
    }

    [Fact]
    public async Task ScheduledReport_WithinCooldown_IsSkipped()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _, _) = Create(handler);

        svc.TriggerScheduledReportFromMainThread();
        await HttpTestPlugin.WaitForAsync(
            () => svc.GetStatusSummary().Contains("state=verified"), "first report verified");

        // A timer tick right after an attempt must not report again
        // (58s minimum interval); it only reschedules.
        svc.TriggerScheduledReportFromMainThread();
        await Task.Delay(100);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public void ScheduledReport_Disabled_DoesNotSend()
    {
        var handler = new FakeHttpHandler();
        var (svc, _, _) = Create(handler, enabled: false);

        svc.TriggerScheduledReportFromMainThread();

        Assert.Equal(0, handler.RequestCount);
        Assert.Contains("state=disabled", svc.GetStatusSummary());
    }

    [Fact]
    public async Task ScheduledReport_WhileManualInFlight_DoesNotDoubleSend()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var handler = new FakeHttpHandler(FakeHttpHandler.Gated(entered, release,
            FakeHttpHandler.Respond(HttpStatusCode.OK, "{}")));
        var (svc, _, _) = Create(handler);

        Assert.True(svc.TryTriggerManualReport(out _));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

        svc.TriggerScheduledReportFromMainThread();
        await Task.Delay(100);
        Assert.Equal(1, handler.RequestCount);

        release.SetResult();
        await HttpTestPlugin.WaitForAsync(
            () => svc.GetStatusSummary().Contains("state=verified"), "manual report verified");
    }

    [Fact]
    public void PublicConstructor_DisabledConfig_StartsWithoutNetwork()
    {
        // Production wiring (real socket handler) with telemetry off: Start
        // must not generate a keypair or schedule anything.
        var log = new CapturingHttpLogger();
        using var svc = new TelemetryService(
            HttpTestPlugin.Create(_moduleDir),
            new WcsConfig { TelemetryEnabled = false },
            log,
            () => { },
            () => 21);

        svc.Start();

        Assert.Contains("state=disabled", svc.GetStatusSummary());
        Assert.False(File.Exists(KeyPath()));
    }
}
