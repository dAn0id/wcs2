using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace WCS2.Tests;

// Shared doubles for the TelemetryService/UpdateService HTTP tests: a fake
// HttpMessageHandler (no real network), a capturing logger, an uninitialized
// plugin shell whose ModulePath points into a temp module directory, and a
// poll helper for the fire-and-forget entry points.
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    internal sealed record RecordedRequest(
        HttpMethod Method,
        Uri Uri,
        IReadOnlyDictionary<string, string> Headers,
        byte[] Body)
    {
        public string BodyText => Encoding.UTF8.GetString(Body);
        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
    }

    private readonly Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly object _lock = new();
    private readonly List<RecordedRequest> _requests = new();

    public FakeHttpHandler(Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> responder)
        => _responder = responder;

    // Queue-based: each request consumes the next scripted step; running out
    // of steps fails the test loudly instead of silently hitting a default.
    public FakeHttpHandler(params Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>>[] steps)
    {
        var queue = new Queue<Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>>>(steps);
        _responder = (req, ct) =>
        {
            Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> step;
            lock (queue)
            {
                if (queue.Count == 0)
                    throw new InvalidOperationException($"Unexpected HTTP request: {req.Method} {req.Uri}");
                step = queue.Dequeue();
            }
            return step(req, ct);
        };
    }

    public IReadOnlyList<RecordedRequest> Requests
    {
        get { lock (_lock) return _requests.ToArray(); }
    }

    public int RequestCount
    {
        get { lock (_lock) return _requests.Count; }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        byte[] body = request.Content == null
            ? Array.Empty<byte>()
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in request.Headers)
            headers[h.Key] = string.Join(",", h.Value);
        if (request.Content != null)
            foreach (var h in request.Content.Headers)
                headers[h.Key] = string.Join(",", h.Value);

        var recorded = new RecordedRequest(request.Method, request.RequestUri!, headers, body);
        lock (_lock) _requests.Add(recorded);
        return await _responder(recorded, cancellationToken);
    }

    // --- Scripted step helpers ---

    public static Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> Respond(
        HttpStatusCode status, string body = "", string mediaType = "application/json",
        Action<HttpResponseMessage>? configure = null)
        => (_, _) =>
        {
            var resp = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            };
            configure?.Invoke(resp);
            return Task.FromResult(resp);
        };

    public static Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> RespondBytes(
        HttpStatusCode status, byte[] body, string mediaType = "application/octet-stream",
        Action<HttpResponseMessage>? configure = null)
        => (_, _) =>
        {
            var resp = new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(body)
            };
            resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
            configure?.Invoke(resp);
            return Task.FromResult(resp);
        };

    public static Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> Throw(Exception ex)
        => (_, _) => Task.FromException<HttpResponseMessage>(ex);

    // Blocks until the gate is released (or the request token cancels, which
    // is how dispose-during-flight is simulated), then runs the inner step.
    public static Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> Gated(
        TaskCompletionSource entered,
        TaskCompletionSource release,
        Func<RecordedRequest, CancellationToken, Task<HttpResponseMessage>> inner)
        => async (req, ct) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return await inner(req, ct);
        };
}

internal sealed class CapturingHttpLogger : ILogger
{
    private readonly object _lock = new();
    private readonly List<(LogLevel Level, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get { lock (_lock) return _entries.ToArray(); }
    }

    public bool Contains(string fragment)
        => Entries.Any(e => e.Message.Contains(fragment, StringComparison.Ordinal));

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_lock) _entries.Add((logLevel, formatter(state, exception)));
    }
}

internal static class HttpTestPlugin
{
    // Same pattern as MenuCoverageTests: an uninitialized WcsPlugin whose
    // ModulePath points into a temp directory, so ModuleDirectory resolves
    // there and ModuleVersion is the compiled-in override.
    public static WcsPlugin Create(string moduleDir)
    {
        Directory.CreateDirectory(moduleDir);
        var plugin = (WcsPlugin)RuntimeHelpers.GetUninitializedObject(typeof(WcsPlugin));
        plugin.ModulePath = Path.Combine(moduleDir, "WCS2.dll");
        plugin.Logger = NullLogger.Instance;
        Assert.Equal(moduleDir, plugin.ModuleDirectory);
        return plugin;
    }

    public static string NewTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteTempDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    public static async Task WaitForAsync(Func<bool> condition, string what, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail($"Timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }
}
