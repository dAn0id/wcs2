using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// TelemetryService seams: IPv4-first socket connector (against a real
// loopback listener), hostport/bind-IP ConVar resolution, signed-request
// guards, atomic key persistence and the manual/scheduled entry guards.
// Telemetry semantics and defaults are unchanged; these only pin behavior.
public sealed class TelemetryConnectorTests : IDisposable
{
    private readonly string _root = HttpTestPlugin.NewTempDir("wcs2-telemetry-core-");
    private readonly List<TelemetryService> _services = new();

    public void Dispose()
    {
        foreach (var svc in _services) svc.Dispose();
        HttpTestPlugin.DeleteTempDir(_root);
    }

    private (TelemetryService Svc, CapturingHttpLogger Log) Create(
        FakeHttpHandler handler, bool enabled = true, Action<Action>? marshal = null)
    {
        var log = new CapturingHttpLogger();
        var svc = new TelemetryService(
            HttpTestPlugin.Create(Path.Combine(_root, "module")),
            new WcsConfig { TelemetryEnabled = enabled },
            log, () => { }, () => 21, handler,
            marshalOverride: marshal ?? (action => action()));
        _services.Add(svc);
        return (svc, log);
    }

    // --- IPv4-first ordering & connecting ---

    [Fact]
    public void OrderAddresses_Ipv4FirstKeepingResolverOrderWithinFamily()
    {
        var v6a = IPAddress.Parse("2001:db8::1");
        var v4a = IPAddress.Parse("192.0.2.1");
        var v6b = IPAddress.Parse("2001:db8::2");
        var v4b = IPAddress.Parse("192.0.2.2");
        Assert.Equal(new[] { v4a, v4b, v6a, v6b },
            TelemetryService.OrderAddresses(new[] { v6a, v4a, v6b, v4b }));
        Assert.Empty(TelemetryService.OrderAddresses(Array.Empty<IPAddress>()));
    }

    [Fact]
    public async Task ConnectOrdered_ConnectsToLoopbackListenerAndTransfersBytes()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptTcpClientAsync();
            using var stream = await TelemetryService.ConnectOrderedAsync(
                new[] { IPAddress.Loopback }, port, bindIp: null, CancellationToken.None);
            using var server = await accept;
            await stream.WriteAsync(new byte[] { 42 });
            var buffer = new byte[1];
            Assert.Equal(1, await server.GetStream().ReadAsync(buffer));
            Assert.Equal(42, buffer[0]);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ConnectOrdered_FallsBackToNextAddressAfterRefusal()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptTcpClientAsync();
            // 127.0.0.2 has no listener on this port: refused, then fallback.
            using var stream = await TelemetryService.ConnectOrderedAsync(
                new[] { IPAddress.Parse("127.0.0.2"), IPAddress.Loopback },
                port, bindIp: null, CancellationToken.None);
            using var server = await accept;
            Assert.True(stream.CanWrite);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ConnectOrdered_AllRefusedThrowsLastSocketError()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await Assert.ThrowsAsync<SocketException>(async () =>
            await TelemetryService.ConnectOrderedAsync(
                new[] { IPAddress.Loopback }, port, bindIp: null, CancellationToken.None));
    }

    [Fact]
    public async Task ConnectOrdered_NoAddressesThrowsHostNotFound()
    {
        var ex = await Assert.ThrowsAsync<SocketException>(async () =>
            await TelemetryService.ConnectOrderedAsync(
                Array.Empty<IPAddress>(), 443, bindIp: null, CancellationToken.None));
        Assert.Equal(SocketError.HostNotFound, ex.SocketErrorCode);
    }

    [Fact]
    public async Task ConnectOrdered_BindIpOfOtherFamilyIsIgnored()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptTcpClientAsync();
            // IPv6 bind address must not be bound to the IPv4 socket.
            using var stream = await TelemetryService.ConnectOrderedAsync(
                new[] { IPAddress.Loopback }, port,
                bindIp: IPAddress.Parse("2001:db8::1"), CancellationToken.None);
            using var server = await accept;
            Assert.True(stream.CanWrite);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task ConnectOrdered_CancelledTokenAbortsInsteadOfTryingNext()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await TelemetryService.ConnectOrderedAsync(
                new[] { IPAddress.Loopback, IPAddress.Loopback }, 443,
                bindIp: null, cts.Token));
    }

    // --- Hostport resolution ---

    private static (bool Ok, int Port, List<string> Asked) Resolve(
        int? i = null, ushort? u = null, uint? ui = null, string? s = null)
    {
        var asked = new List<string>();
        bool ok = TelemetryService.TryResolveHostPort(
            () => { asked.Add("int"); return i; },
            () => { asked.Add("ushort"); return u; },
            () => { asked.Add("uint"); return ui; },
            () => { asked.Add("string"); return s; },
            out int port);
        return (ok, port, asked);
    }

    [Fact]
    public void ResolveHostPort_FirstReadableTypeWinsAndShortCircuits()
    {
        var (ok, port, asked) = Resolve(i: 27016, u: 1, ui: 2, s: "3");
        Assert.True(ok);
        Assert.Equal(27016, port);
        Assert.Equal(new[] { "int" }, asked);

        (ok, port, asked) = Resolve(u: 27017, ui: 2, s: "3");
        Assert.True(ok);
        Assert.Equal(27017, port);
        Assert.Equal(new[] { "int", "ushort" }, asked);

        (ok, port, asked) = Resolve(ui: 27018, s: "3");
        Assert.True(ok);
        Assert.Equal(27018, port);
        Assert.Equal(new[] { "int", "ushort", "uint" }, asked);
    }

    [Fact]
    public void ResolveHostPort_OversizedUintFallsThroughToString()
    {
        var (ok, port, asked) = Resolve(ui: 70000, s: "27019");
        Assert.True(ok);
        Assert.Equal(27019, port);
        Assert.Equal(new[] { "int", "ushort", "uint", "string" }, asked);
    }

    [Theory]
    [InlineData("27020", true, 27020)]
    [InlineData(" 27021 ", true, 27021)]
    [InlineData("not-a-port", true, 27015)] // unreadable keeps the CS2 default
    [InlineData(null, true, 27015)]
    [InlineData("80", false, 80)]           // privileged range rejected
    [InlineData("70000", false, 70000)]
    public void ResolveHostPort_StringFallbackAndRangeCheck(string? raw, bool expectedOk, int expectedPort)
    {
        var (ok, port, _) = Resolve(s: raw);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedPort, port);
    }

    [Theory]
    [InlineData(1023, false)]
    [InlineData(1024, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void ResolveHostPort_IntRangeBoundaries(int raw, bool expectedOk)
    {
        var (ok, port, _) = Resolve(i: raw);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(raw, port);
    }

    // --- Bind IP parsing ---

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10")]
    [InlineData(" 2001:db8::5 ", "2001:db8::5")]
    [InlineData("0.0.0.0", null)]   // wildcard: OS chooses
    [InlineData("::", null)]
    [InlineData("127.0.0.1", null)] // loopback would break A2S ownership checks
    [InlineData("::1", null)]
    [InlineData("", null)]
    [InlineData("not-an-ip", null)]
    [InlineData(null, null)]
    public void ParseBindIp_OnlyConcreteNonLoopback(string? raw, string? expected)
        => Assert.Equal(expected, TelemetryService.ParseBindIp(raw)?.ToString());

    // --- ConVar read guard ---

    [Fact]
    public void TryReadConVar_FoundMissingAndThrowing()
    {
        Assert.True(TelemetryService.TryReadConVar(() => (true, 42), out int value));
        Assert.Equal(42, value);
        Assert.False(TelemetryService.TryReadConVar(() => (false, 42), out value));
        Assert.Equal(0, value);
        Assert.False(TelemetryService.TryReadConVar<int>(
            () => throw new InvalidOperationException("native"), out value));
        Assert.True(TelemetryService.TryReadConVar(() => (true, "x"), out string? text));
        Assert.Equal("x", text);
    }

    // --- Signed request guards ---

    [Fact]
    public void BuildSignedRequest_WithoutKeyOrOverCapBuildsNothing()
    {
        var uri = new Uri("https://example.invalid/report");
        Assert.False(TelemetryService.TryBuildSignedRequest(
            uri, 27015, "3.6.11", 21, ecdsa: null, "AAAA", 2048, out var request));
        Assert.Null(request);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        Assert.False(TelemetryService.TryBuildSignedRequest(
            uri, 27015, "3.6.11", 21, key, "", 2048, out request));
        Assert.False(TelemetryService.TryBuildSignedRequest(
            uri, 27015, "3.6.11", 21, key, spki, maxBodyBytes: 16, out request));

        Assert.True(TelemetryService.TryBuildSignedRequest(
            uri, 27015, "3.6.11", 21, key, spki, 2048, out request));
        using (request)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.True(request.Headers.Contains("X-Signature"));
            Assert.True(request.Headers.Contains("X-Nonce"));
            Assert.True(request.Headers.Contains("X-Timestamp"));
        }
    }

    // --- Atomic key persistence ---

    [Fact]
    public void WritePrivateKeyAtomically_WritesOwnerOnlyAndOverwrites()
    {
        string dir = Path.Combine(_root, "keys");
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, "telemetry_key.pkcs8");
        TelemetryService.WritePrivateKeyAtomically(dest, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(dest));
        if (OperatingSystem.IsLinux())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(dest));

        TelemetryService.WritePrivateKeyAtomically(dest, new byte[] { 9 });
        Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(dest));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void WritePrivateKeyAtomically_FailureCleansUpTempFile()
    {
        string dir = Path.Combine(_root, "keys2");
        Directory.CreateDirectory(dir);
        string destAsDir = Path.Combine(dir, "telemetry_key.pkcs8");
        Directory.CreateDirectory(destAsDir); // move onto a directory must fail
        Assert.ThrowsAny<IOException>(() =>
            TelemetryService.WritePrivateKeyAtomically(destAsDir, new byte[] { 1 }));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public async Task EmptyKeyFile_IsRegenerated()
    {
        string dataDir = Path.Combine(_root, "module", "data");
        Directory.CreateDirectory(dataDir);
        string keyPath = Path.Combine(dataDir, "telemetry_key.pkcs8");
        File.WriteAllBytes(keyPath, Array.Empty<byte>());

        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log) = Create(handler);
        int delay = await svc.ExecuteReportAsync(
            new Uri("https://example.invalid/report"), 27015, "3.6.11", 21,
            "telemetry_key.pkcs8", intervalSeconds: 300);
        Assert.Equal(300, delay);
        Assert.Equal(1, handler.RequestCount);
        Assert.True(new FileInfo(keyPath).Length > 0);
        Assert.True(log.Contains("unexpected size"));
    }

    // --- Manual / scheduled entry guards ---

    [Fact]
    public void ManualReport_InvalidHostportAbortsBeforeSending()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _) = Create(handler);
        bool ok = svc.TryTriggerManualReport(out string message,
            readPort: () => (false, 80), readBindIp: () => null);
        Assert.False(ok);
        Assert.Contains("hostport", message);
        Assert.Equal(0, handler.RequestCount);
        // The rate-limit clock was not consumed: a retry with a valid port
        // is not rejected as rate-limited (it sends instead).
        ok = svc.TryTriggerManualReport(out message,
            readPort: () => (true, 27015), readBindIp: () => null);
        Assert.True(ok);
    }

    [Fact]
    public async Task ScheduledReport_InvalidHostportSkipsAndReschedules()
    {
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, log) = Create(handler);
        svc.TriggerScheduledReportFromMainThread(
            readPort: () => (false, 0), readBindIp: () => null);
        Assert.Equal(0, handler.RequestCount);
        Assert.True(log.Contains("Telemetry skipped: CS2 hostport"));
        // In-flight flag was released: a manual report can still go out.
        Assert.True(svc.TryTriggerManualReport(out _,
            readPort: () => (true, 27015), readBindIp: () => null));
        await HttpTestPlugin.WaitForAsync(() => handler.RequestCount == 1, "manual report sent");
    }

    [Fact]
    public void TimerTick_MarshalsToMainThreadAndStopsAfterDispose()
    {
        var marshaled = new List<Action>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _) = Create(handler, marshal: marshaled.Add);
        svc.OnTimerTick(null);
        Assert.Single(marshaled);

        svc.Dispose();
        svc.OnTimerTick(null);
        Assert.Single(marshaled); // no further marshal after dispose
        // Scheduling/stopping after dispose is a quiet no-op, not a crash.
        svc.ScheduleNext(60);
        svc.StopTimer();
    }

    [Fact]
    public void MarshaledCallbackAfterDisposeDoesNotRun()
    {
        var marshaled = new List<Action>();
        var handler = new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}"));
        var (svc, _) = Create(handler, marshal: marshaled.Add);
        svc.OnTimerTick(null);
        svc.Dispose();
        // The queued main-thread callback rechecks disposal before running
        // the scheduled report, so nothing is sent after shutdown.
        marshaled[0]();
        Assert.Equal(0, handler.RequestCount);
    }
}
