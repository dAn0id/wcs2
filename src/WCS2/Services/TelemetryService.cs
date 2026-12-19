using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using Microsoft.Extensions.Logging;
using WCS2.Config;

namespace WCS2.Services;

/// <summary>
/// Signed WCS2T1 server-statistics telemetry client implementing keypair persistence,
/// IPv4-first / multi-homed socket binding, sv_tags ownership verification, and backoff scheduling.
/// </summary>
public sealed class TelemetryService : IDisposable
{
    private const string ProtocolTag = "WCS2T1";
    private const string DefaultKeyFileName = "telemetry_key.pkcs8";
    private const int DefaultHostPort = 27015;
    private const int MaxBodyBytes = 2048;
    private const int InitialDelaySeconds = 15;
    private const int MinReportIntervalSeconds = 58;
    private const int MinManualIntervalSeconds = 60;
    private const int MinConfiguredIntervalSeconds = 60;
    private const int MinChallengeRetrySeconds = 62;
    private const int DefaultRetryAfterSeconds = 300;
    private const int MinRetryAfterSeconds = 60;
    private const int MaxRetryAfterSeconds = 3600;
    private const int SpkiP256Length = 91;

    // ASN.1 DER SubjectPublicKeyInfo prefix for ECDSA NIST P-256 (prime256v1 / 1.2.840.10045.3.1.7)
    private static readonly byte[] P256SpkiPrefix =
    [
        0x30, 0x59, 0x30, 0x13,
        0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01,
        0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07,
        0x03, 0x42, 0x00
    ];

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly Regex ChallengeTagRegex = new(@"^wcs2v-[0-9a-f]{12}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly BasePlugin _plugin;
    private readonly ILogger _logger;
    private readonly Action _onChallengeTagChanged;
    private readonly Func<int> _getRaceCount;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly object _timerLock = new();
    private readonly object _keyLock = new();
    private readonly object _stateLock = new();

    private Timer? _timer;
    private volatile WcsConfig _config;
    private volatile IPAddress? _localBindIp;
    private volatile string? _activeChallengeTag;

    private ECDsa? _ecdsa;
    private byte[]? _spkiDer;
    private string _spkiBase64 = string.Empty;
    private string _keyFingerprint = string.Empty;
    private string? _loadedKeyPath;

    private string _state = "idle";
    private string? _lastError;
    private int? _lastHttpStatus;
    private int _lastRaceCount;
    private DateTimeOffset _lastAttemptUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastSuccessUtc = DateTimeOffset.MinValue;
    private int _consecutiveFailures;
    private bool _started;
    private int _inFlight;
    private int _disposed;
    private int _activeOps = 1; // 1 = service ownership until Dispose()

    public TelemetryService(
        BasePlugin plugin,
        WcsConfig config,
        ILogger logger,
        Action onChallengeTagChanged,
        Func<int> getRaceCount)
    {
        _plugin = plugin;
        _config = config;
        _logger = logger;
        _onChallengeTagChanged = onChallengeTagChanged;
        _getRaceCount = getRaceCount;
        _lastRaceCount = ReadRaceCount();
        _disposeToken = _disposeCts.Token;

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(45),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectIpv4FirstAsync
        };

        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };

        _timer = new Timer(OnTimerTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public string? ActiveChallengeTag => _activeChallengeTag;

    public string KeyFingerprint
    {
        get
        {
            lock (_keyLock)
                return _keyFingerprint;
        }
    }

    public static bool IsValidChallengeTag(string? tag)
        => !string.IsNullOrEmpty(tag) && ChallengeTagRegex.IsMatch(tag);

    // --- Lifecycle & Configuration ---

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var tel = GetTelemetryConfig(_config);
        lock (_stateLock)
        {
            _started = true;
        }

        if (!tel.Enabled)
        {
            SetState("disabled", lastError: null);
            return;
        }

        if (!TryParseEndpoint(tel.Endpoint, out _))
        {
            SetState("disabled (invalid endpoint)", lastError: "Invalid endpoint URI");
            return;
        }

        EnsureKeyPairLoaded(tel.KeyFile);
        SetState("scheduled", lastError: null);
        ScheduleNext(InitialDelaySeconds);
    }

    public void UpdateConfig(WcsConfig config)
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var prevTel = GetTelemetryConfig(_config);
        var nextTel = GetTelemetryConfig(config);
        _config = config;

        bool wasEnabled = prevTel.Enabled;
        bool nowEnabled = nextTel.Enabled;
        bool endpointChanged = !string.Equals(
            (prevTel.Endpoint ?? string.Empty).Trim(),
            (nextTel.Endpoint ?? string.Empty).Trim(),
            StringComparison.Ordinal);
        bool keyFileChanged = !string.Equals(
            SanitizeKeyFileName(prevTel.KeyFile),
            SanitizeKeyFileName(nextTel.KeyFile),
            StringComparison.Ordinal);

        if (!nowEnabled)
        {
            StopTimer();
            SetState("disabled", lastError: null);
            if (ClearActiveChallengeTag())
                MarshalToMainThread(_onChallengeTagChanged);
            return;
        }

        if (!TryParseEndpoint(nextTel.Endpoint, out _))
        {
            StopTimer();
            SetState("disabled (invalid endpoint)", lastError: "Invalid endpoint URI");
            if (ClearActiveChallengeTag())
                MarshalToMainThread(_onChallengeTagChanged);
            return;
        }

        if (keyFileChanged || !HasLoadedKeyPair())
        {
            EnsureKeyPairLoaded(nextTel.KeyFile);
        }

        if (endpointChanged || keyFileChanged)
        {
            lock (_stateLock)
                _consecutiveFailures = 0;

            if (ClearActiveChallengeTag())
                MarshalToMainThread(_onChallengeTagChanged);
        }

        bool isStarted;
        lock (_stateLock)
            isStarted = _started;

        if (!isStarted)
            return;

        if (!wasEnabled || endpointChanged || keyFileChanged)
        {
            int delay = ComputeCooldownAwareDelay(InitialDelaySeconds);
            SetState("scheduled", lastError: null);
            ScheduleNext(delay);
        }
    }

    public string GetStatusSummary()
    {
        var tel = GetTelemetryConfig(_config);
        string endpoint = string.IsNullOrWhiteSpace(tel.Endpoint) ? "(none)" : tel.Endpoint.Trim();
        string keyId = KeyFingerprint;
        if (string.IsNullOrEmpty(keyId)) keyId = "none";
        string challengeTag = _activeChallengeTag ?? "none";

        string state;
        DateTimeOffset lastSuccess;
        DateTimeOffset lastAttempt;
        int? lastStatus;
        string? lastError;
        int lastRaceCount;

        lock (_stateLock)
        {
            state = _state;
            lastSuccess = _lastSuccessUtc;
            lastAttempt = _lastAttemptUtc;
            lastStatus = _lastHttpStatus;
            lastError = _lastError;
            lastRaceCount = _lastRaceCount;
        }

        string lastReport = lastSuccess != DateTimeOffset.MinValue
            ? lastSuccess.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : lastAttempt != DateTimeOffset.MinValue
                ? $"{lastAttempt.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)} (attempt)"
                : "never";

        var sb = new StringBuilder();
        sb.Append($"Telemetry: enabled={tel.Enabled.ToString().ToLowerInvariant()}, ");
        sb.Append($"state={state}, ");
        sb.Append($"key_id={keyId}, ");
        sb.Append($"challenge_tag={challengeTag}, ");
        sb.Append($"races={lastRaceCount}, ");
        sb.Append($"last_report={lastReport}, ");
        sb.Append($"endpoint={endpoint}");
        if (lastStatus.HasValue)
            sb.Append($", http={lastStatus.Value}");
        if (!string.IsNullOrEmpty(lastError))
            sb.Append($", detail={lastError}");

        return sb.ToString();
    }

    public bool TryTriggerManualReport(out string message)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            message = "Telemetry service is shutting down.";
            return false;
        }

        var tel = GetTelemetryConfig(_config);
        if (!tel.Enabled)
        {
            message = "Telemetry is disabled in configs/wcs.json (telemetry.enabled=false).";
            return false;
        }

        if (!TryParseEndpoint(tel.Endpoint, out var endpointUri))
        {
            message = "Telemetry endpoint is empty or invalid in configs/wcs.json.";
            return false;
        }

        if (Volatile.Read(ref _inFlight) != 0)
        {
            message = "A telemetry report is already in progress.";
            return false;
        }

        double elapsed = (DateTimeOffset.UtcNow - GetLastAttemptUtc()).TotalSeconds;
        if (elapsed < MinManualIntervalSeconds)
        {
            int wait = Math.Max(1, (int)Math.Ceiling(MinManualIntervalSeconds - elapsed));
            message = $"Telemetry rate-limited: wait {wait}s before triggering another report.";
            return false;
        }

        if (!TryReadGameHostPort(out int port))
        {
            message = "Could not read a valid CS2 hostport (1024-65535); aborting telemetry report.";
            return false;
        }

        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
        {
            message = "A telemetry report is already in progress.";
            return false;
        }

        // Pause periodic timer while manual report runs; ExecuteReportAsync will reschedule on completion.
        StopTimer();
        // Ensure wcs/wcs2 and any active challenge tag are synced in sv_tags before reporting (handles cold-boot hibernation).
        _onChallengeTagChanged();

        _localBindIp = ResolveEffectiveBindIp(tel.BindIp, ReadGameBindIp());
        int raceCount = ReadRaceCount();
        lock (_stateLock)
            _lastRaceCount = raceCount;
        SetLastAttemptUtc(DateTimeOffset.UtcNow);

        int intervalSeconds = Math.Max(tel.IntervalSeconds, MinConfiguredIntervalSeconds);
        string keyFile = tel.KeyFile;
        string version = SanitizeVersion(_plugin.ModuleVersion);

        EnsureKeyPairLoaded(keyFile);
        string keyId = KeyFingerprint;

        _ = Task.Run(() => ExecuteReportAsync(endpointUri, port, version, raceCount, keyFile, intervalSeconds));

        message = $"Sending telemetry report to {endpointUri} (port={port}, races={raceCount}, key_id={keyId})...";
        return true;
    }

    // --- Scheduling & Game-Thread Dispatch ---

    private void OnTimerTick(object? _)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        MarshalToMainThread(TriggerScheduledReportFromMainThread);
    }

    private void TriggerScheduledReportFromMainThread()
    {
        if (Volatile.Read(ref _disposed) != 0) return;

        var tel = GetTelemetryConfig(_config);
        if (!tel.Enabled)
        {
            SetState("disabled", lastError: null);
            return;
        }

        if (!TryParseEndpoint(tel.Endpoint, out var endpointUri))
        {
            SetState("disabled (invalid endpoint)", lastError: "Invalid endpoint URI");
            return;
        }

        double elapsed = (DateTimeOffset.UtcNow - GetLastAttemptUtc()).TotalSeconds;
        if (elapsed < MinReportIntervalSeconds)
        {
            int wait = Math.Max(2, (int)Math.Ceiling(MinReportIntervalSeconds - elapsed) + 1);
            ScheduleNext(wait);
            return;
        }

        if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
            return;

        if (!TryReadGameHostPort(out int port))
        {
            Interlocked.Exchange(ref _inFlight, 0);
            _logger.LogWarning("[WCS2] Telemetry skipped: CS2 hostport is outside valid range 1024..65535.");
            ScheduleNext(Math.Max(tel.IntervalSeconds, MinConfiguredIntervalSeconds));
            return;
        }

        // Ensure wcs/wcs2 and any active challenge tag are synced in sv_tags even if AddTimer was paused by hibernation.
        _onChallengeTagChanged();

        _localBindIp = ResolveEffectiveBindIp(tel.BindIp, ReadGameBindIp());
        int raceCount = ReadRaceCount();
        lock (_stateLock)
            _lastRaceCount = raceCount;
        SetLastAttemptUtc(DateTimeOffset.UtcNow);

        int intervalSeconds = Math.Max(tel.IntervalSeconds, MinConfiguredIntervalSeconds);
        string keyFile = tel.KeyFile;
        string version = SanitizeVersion(_plugin.ModuleVersion);

        _ = Task.Run(() => ExecuteReportAsync(endpointUri, port, version, raceCount, keyFile, intervalSeconds));
    }

    // --- Async Report Execution & State Machine ---

    private async Task ExecuteReportAsync(
        Uri endpointUri,
        int port,
        string version,
        int raceCount,
        string keyFile,
        int intervalSeconds)
    {
        if (!TryAcquireOp())
        {
            Interlocked.Exchange(ref _inFlight, 0);
            return;
        }

        int nextDelaySeconds = intervalSeconds;
        bool shouldReschedule = true;

        try
        {
            if (!EnsureKeyPairLoaded(keyFile))
            {
                nextDelaySeconds = RecordFailureAndComputeBackoff(null, "Failed to initialize ECDSA P-256 keypair.");
                _logger.LogWarning("[WCS2] Telemetry keypair initialization failed; retrying in {Delay}s.", nextDelaySeconds);
                return;
            }

            if (!TryBuildSignedRequest(endpointUri, port, version, raceCount, out var request))
            {
                nextDelaySeconds = RecordFailureAndComputeBackoff(null, "Failed to build signed WCS2T1 request.");
                _logger.LogWarning("[WCS2] Telemetry request signing failed; retrying in {Delay}s.", nextDelaySeconds);
                return;
            }

            using (request)
            {
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, _disposeToken);
                SetLastAttemptUtc(DateTimeOffset.UtcNow);

                // Discard late responses if telemetry was disabled or disposed while the request was in flight.
                if (Volatile.Read(ref _disposed) != 0 || !GetTelemetryConfig(_config).Enabled)
                {
                    shouldReschedule = false;
                    return;
                }

                int statusCode = (int)response.StatusCode;
                string responseBody = await response.Content.ReadAsStringAsync(_disposeToken);

                if (response.StatusCode == HttpStatusCode.OK)
                {
                    nextDelaySeconds = HandleVerifiedResponse(responseBody, port, intervalSeconds);
                }
                else if (response.StatusCode == HttpStatusCode.Accepted)
                {
                    nextDelaySeconds = HandlePendingResponse(responseBody);
                }
                else if (response.StatusCode == HttpStatusCode.TooManyRequests
                         || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    nextDelaySeconds = HandleRateLimitedOrBusyResponse(response, responseBody, statusCode);
                }
                else
                {
                    string errCode = ExtractJsonError(responseBody) ?? response.ReasonPhrase ?? "error";
                    nextDelaySeconds = RecordFailureAndComputeBackoff(statusCode, $"HTTP {statusCode} ({errCode})");
                    _logger.LogWarning("[WCS2] Telemetry HTTP {Code} ({Error}); backing off {Delay}s.",
                        statusCode, errCode, nextDelaySeconds);
                }
            }
        }
        catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
        {
            shouldReschedule = false;
        }
        catch (Exception ex)
        {
            SetLastAttemptUtc(DateTimeOffset.UtcNow);
            string detail = ex is TaskCanceledException ? "request timed out" : ex.Message;
            nextDelaySeconds = RecordFailureAndComputeBackoff(null, detail);
            _logger.LogWarning("[WCS2] Telemetry report failed ({Detail}); backing off {Delay}s.",
                detail, nextDelaySeconds);
        }
        finally
        {
            Interlocked.Exchange(ref _inFlight, 0);

            if (shouldReschedule && Volatile.Read(ref _disposed) == 0)
            {
                var currentTel = GetTelemetryConfig(_config);
                if (currentTel.Enabled && TryParseEndpoint(currentTel.Endpoint, out _))
                {
                    ScheduleNext(Math.Max(nextDelaySeconds, MinReportIntervalSeconds));
                }
            }

            ReleaseOp();
        }
    }

    private int HandleVerifiedResponse(string responseBody, int port, int intervalSeconds)
    {
        string? probe = null;
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("probe", out var probeEl)
                && probeEl.ValueKind == JsonValueKind.String)
            {
                probe = probeEl.GetString();
            }
        }
        catch
        {
            // Treat 200 OK as verified even if body parsing fails.
        }

        bool probeFailed = string.Equals(probe, "failed", StringComparison.OrdinalIgnoreCase);
        string nextState = probeFailed ? "verified (probe_failed)" : "verified";
        string? nextError = probeFailed ? "A2S probe failed" : null;

        string prevState;
        lock (_stateLock)
        {
            prevState = _state;
            _consecutiveFailures = 0;
            _lastHttpStatus = 200;
            _lastSuccessUtc = DateTimeOffset.UtcNow;
            _state = nextState;
            _lastError = nextError;
        }

        if (ClearActiveChallengeTag())
        {
            MarshalToMainThread(_onChallengeTagChanged);
        }

        if (probeFailed)
        {
            _logger.LogWarning("[WCS2] Telemetry verified, but server A2S probe failed (check UDP port {Port} reachability and sv_tags 'wcs2').", port);
        }
        else if (!string.Equals(prevState, "verified", StringComparison.Ordinal))
        {
            _logger.LogInformation("[WCS2] Telemetry verified (key_id={KeyId}, port={Port}).", KeyFingerprint, port);
        }

        return Math.Max(intervalSeconds, MinConfiguredIntervalSeconds);
    }

    private int HandlePendingResponse(string responseBody)
    {
        string? tag = null;
        int retry = 30;

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("tag", out var tagEl) && tagEl.ValueKind == JsonValueKind.String)
                    tag = tagEl.GetString();
                if (root.TryGetProperty("retry", out var retryEl) && retryEl.ValueKind == JsonValueKind.Number
                    && retryEl.TryGetInt32(out int parsedRetry))
                {
                    retry = parsedRetry;
                }
            }
        }
        catch
        {
            tag = null;
        }

        if (!IsValidChallengeTag(tag))
        {
            int backoff = RecordFailureAndComputeBackoff(202, "Invalid challenge tag in 202 response");
            _logger.LogWarning("[WCS2] Telemetry received 202 with invalid challenge tag; ignoring and retrying in {Delay}s.", backoff);
            return backoff;
        }

        int delay = Math.Max(retry, MinChallengeRetrySeconds);
        string? previousTag = Interlocked.Exchange(ref _activeChallengeTag, tag);

        lock (_stateLock)
        {
            _consecutiveFailures = 0;
            _lastHttpStatus = 202;
            _state = "pending";
            _lastError = null;
        }

        // Always re-apply to sv_tags (recovers if a map change or config exec cleared sv_tags).
        MarshalToMainThread(_onChallengeTagChanged);

        if (!string.Equals(previousTag, tag, StringComparison.Ordinal))
        {
            _logger.LogInformation("[WCS2] Telemetry challenge received ({Tag}); injected into sv_tags, retrying in {Delay}s.", tag, delay);
        }

        return delay;
    }

    private int HandleRateLimitedOrBusyResponse(HttpResponseMessage response, string responseBody, int statusCode)
    {
        int delay = DefaultRetryAfterSeconds;
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter != null)
        {
            if (retryAfter.Delta.HasValue)
            {
                delay = (int)Math.Ceiling(retryAfter.Delta.Value.TotalSeconds);
            }
            else if (retryAfter.Date.HasValue)
            {
                delay = (int)Math.Ceiling((retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalSeconds);
            }
        }

        delay = Math.Clamp(delay, MinRetryAfterSeconds, MaxRetryAfterSeconds);
        string errCode = ExtractJsonError(responseBody) ?? response.ReasonPhrase ?? "throttled";

        lock (_stateLock)
        {
            _lastHttpStatus = statusCode;
            _state = $"backoff ({statusCode})";
            _lastError = $"{errCode} (retry in {delay}s)";
        }

        _logger.LogWarning("[WCS2] Telemetry HTTP {Code} ({Error}); retrying in {Delay}s.", statusCode, errCode, delay);
        return delay;
    }

    private int RecordFailureAndComputeBackoff(int? httpStatus, string detail)
    {
        int failures;
        lock (_stateLock)
        {
            _consecutiveFailures++;
            failures = _consecutiveFailures;
            _lastHttpStatus = httpStatus;
            _state = "error";
            _lastError = detail;
        }

        return failures switch
        {
            <= 1 => 300,
            2 => 600,
            3 => 1200,
            _ => 1800
        };
    }

    // --- Wire Protocol Construction & Signing ---

    private bool TryBuildSignedRequest(
        Uri endpointUri,
        int port,
        string version,
        int raceCount,
        out HttpRequestMessage request)
    {
        request = null!;

        string pubBase64;
        string rawBody;
        byte[] bodyBytes;
        string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        string signatureBase64;

        lock (_keyLock)
        {
            if (_ecdsa == null || string.IsNullOrEmpty(_spkiBase64))
                return false;

            pubBase64 = _spkiBase64;
            var payload = new TelemetryReportPayload
            {
                VersionTag = 1,
                PublicKey = pubBase64,
                Port = port,
                PluginVersion = version,
                Races = raceCount
            };

            rawBody = JsonSerializer.Serialize(payload, PayloadJsonOptions);
            bodyBytes = Utf8NoBom.GetBytes(rawBody);
            if (bodyBytes.Length == 0 || bodyBytes.Length > MaxBodyBytes)
                return false;

            byte[] signedMessage = Utf8NoBom.GetBytes($"{ProtocolTag}\n{ts}\n{nonce}\n{rawBody}");
            byte[] sigDer = _ecdsa.SignData(signedMessage, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            signatureBase64 = Convert.ToBase64String(sigDer);
        }

        var req = new HttpRequestMessage(HttpMethod.Post, endpointUri);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.UserAgent.ParseAdd($"WCS2/{version}");
        req.Headers.TryAddWithoutValidation("X-Timestamp", ts);
        req.Headers.TryAddWithoutValidation("X-Nonce", nonce);
        req.Headers.TryAddWithoutValidation("X-Signature", signatureBase64);

        var content = new ByteArrayContent(bodyBytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        req.Content = content;

        request = req;
        return true;
    }

    // --- IPv4-First & Multi-Homed Socket Connector ---

    private async ValueTask<Stream> ConnectIpv4FirstAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        string host = context.DnsEndPoint.Host;
        int port = context.DnsEndPoint.Port;

        IPAddress[] addresses = IPAddress.TryParse(host, out var literalIp)
            ? [literalIp]
            : await Dns.GetHostAddressesAsync(host, cancellationToken);

        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        // CS2 A2S only answers on IPv4; always attempt IPv4 addresses before falling back to IPv6.
        var ordered = new List<IPAddress>(addresses.Length);
        foreach (var addr in addresses)
        {
            if (addr.AddressFamily == AddressFamily.InterNetwork)
                ordered.Add(addr);
        }
        foreach (var addr in addresses)
        {
            if (addr.AddressFamily != AddressFamily.InterNetwork)
                ordered.Add(addr);
        }

        var bindIp = _localBindIp;
        Exception? lastException = null;

        foreach (var address in ordered)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            try
            {
                if (bindIp != null && bindIp.AddressFamily == address.AddressFamily)
                {
                    socket.Bind(new IPEndPoint(bindIp, 0));
                }

                if (ordered.Count > 1)
                {
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    attemptCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await socket.ConnectAsync(new IPEndPoint(address, port), attemptCts.Token);
                }
                else
                {
                    await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
                }

                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                socket.Dispose();
                lastException = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw lastException ?? new SocketException((int)SocketError.HostUnreachable);
    }

    // --- Keypair Persistence ---

    private bool HasLoadedKeyPair()
    {
        lock (_keyLock)
            return _ecdsa != null && _spkiDer != null;
    }

    private bool EnsureKeyPairLoaded(string? rawKeyFileName)
    {
        string safeName = SanitizeKeyFileName(rawKeyFileName);
        string dataDir = Path.Combine(_plugin.ModuleDirectory, "data");
        string keyPath = Path.Combine(dataDir, safeName);

        lock (_keyLock)
        {
            if (_ecdsa != null
                && _spkiDer != null
                && string.Equals(_loadedKeyPath, keyPath, StringComparison.Ordinal))
            {
                return true;
            }

            if (TryLoadExistingKeyPair(keyPath, out var loadedKey, out var loadedSpki))
            {
                ReplaceKeyPairLocked(loadedKey, loadedSpki, keyPath);
                return true;
            }

            ECDsa generatedKey;
            byte[] generatedSpki;
            try
            {
                generatedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                generatedSpki = generatedKey.ExportSubjectPublicKeyInfo();
                if (!IsValidP256Spki(generatedSpki))
                {
                    generatedKey.Dispose();
                    return false;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WCS2] Failed generating ECDSA P-256 telemetry keypair.");
                return false;
            }

            try
            {
                Directory.CreateDirectory(dataDir);
                byte[] pkcs8 = generatedKey.ExportPkcs8PrivateKey();
                WritePrivateKeyAtomically(keyPath, pkcs8);
                _logger.LogInformation("[WCS2] Generated new telemetry ECDSA P-256 keypair at '{Path}' (key_id={KeyId}).",
                    keyPath, ComputeKeyFingerprint(generatedSpki));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[WCS2] Failed persisting telemetry keypair to '{Path}'; using ephemeral in-memory key.", keyPath);
            }

            ReplaceKeyPairLocked(generatedKey, generatedSpki, keyPath);
            return true;
        }
    }

    private bool TryLoadExistingKeyPair(string keyPath, out ECDsa key, out byte[] spkiDer)
    {
        key = null!;
        spkiDer = null!;

        if (!File.Exists(keyPath))
            return false;

        ECDsa? candidate = null;
        try
        {
            byte[] pkcs8 = File.ReadAllBytes(keyPath);
            if (pkcs8.Length == 0 || pkcs8.Length > 4096)
            {
                _logger.LogWarning("[WCS2] Existing telemetry key '{Path}' has unexpected size ({Len}B); regenerating.", keyPath, pkcs8.Length);
                return false;
            }

            candidate = ECDsa.Create();
            candidate.ImportPkcs8PrivateKey(pkcs8, out int bytesRead);
            if (bytesRead != pkcs8.Length)
            {
                _logger.LogWarning("[WCS2] Existing telemetry key '{Path}' contains trailing bytes; regenerating.", keyPath);
                candidate.Dispose();
                return false;
            }

            byte[] spki = candidate.ExportSubjectPublicKeyInfo();
            if (!IsValidP256Spki(spki))
            {
                _logger.LogWarning("[WCS2] Existing telemetry key '{Path}' is not a valid NIST P-256 key (SPKI={Len}B); regenerating.", keyPath, spki.Length);
                candidate.Dispose();
                return false;
            }

            key = candidate;
            spkiDer = spki;
            return true;
        }
        catch (Exception ex)
        {
            candidate?.Dispose();
            _logger.LogWarning(ex, "[WCS2] Existing telemetry key '{Path}' could not be loaded; regenerating.", keyPath);
            return false;
        }
    }

    private void ReplaceKeyPairLocked(ECDsa newKey, byte[] spkiDer, string keyPath)
    {
        var oldKey = _ecdsa;
        _ecdsa = newKey;
        _spkiDer = spkiDer;
        _spkiBase64 = Convert.ToBase64String(spkiDer);
        _keyFingerprint = ComputeKeyFingerprint(spkiDer);
        _loadedKeyPath = keyPath;
        try { oldKey?.Dispose(); } catch { }
    }

    private static bool IsValidP256Spki(byte[] spkiDer)
        => spkiDer.Length == SpkiP256Length
           && spkiDer.AsSpan(0, P256SpkiPrefix.Length).SequenceEqual(P256SpkiPrefix);

    private static string ComputeKeyFingerprint(byte[] spkiDer)
        => Convert.ToHexString(SHA256.HashData(spkiDer)).ToLowerInvariant()[..32];

    private static void WritePrivateKeyAtomically(string destinationPath, byte[] pkcs8Bytes)
    {
        string tmpPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                };
                using var fs = new FileStream(tmpPath, options);
                fs.Write(pkcs8Bytes);
                fs.Flush(flushToDisk: true);
            }
            else
            {
                using var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(pkcs8Bytes);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tmpPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch { }
            throw;
        }
    }

    // --- ConVar & Helpers ---

    private int ReadRaceCount()
    {
        try
        {
            return Math.Clamp(_getRaceCount(), 0, 1000);
        }
        catch
        {
            return 0;
        }
    }

    private static bool TryReadGameHostPort(out int port)
    {
        port = DefaultHostPort;

        if (TryReadConVarInt("hostport", out int intPort))
        {
            port = intPort;
        }
        else if (TryReadConVarUShort("hostport", out ushort ushortPort))
        {
            port = ushortPort;
        }
        else if (TryReadConVarUInt("hostport", out uint uintPort) && uintPort <= 65535)
        {
            port = (int)uintPort;
        }
        else if (TryReadConVarString("hostport", out string? strPort)
                 && int.TryParse(strPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            port = parsed;
        }

        return port >= 1024 && port <= 65535;
    }

    /// <summary>
    /// Resolves the outbound socket bind address: prefers an explicit valid IPv4 <c>telemetry.bind_ip</c>,
    /// falling back to the CS2 <c>ip</c> ConVar when unset.
    /// </summary>
    public static IPAddress? ResolveEffectiveBindIp(string? configuredBindIp, IPAddress? conVarBindIp)
    {
        if (!string.IsNullOrWhiteSpace(configuredBindIp)
            && WcsConfig.TryParseBindIpv4(configuredBindIp, out var explicitIp)
            && explicitIp != null)
        {
            return explicitIp;
        }

        return conVarBindIp;
    }

    private static IPAddress? ReadGameBindIp()
    {
        if (TryReadConVarString("ip", out string? raw))
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(trimmed)
                && IPAddress.TryParse(trimmed, out var parsed)
                && !parsed.Equals(IPAddress.Any)
                && !parsed.Equals(IPAddress.IPv6Any)
                && !IPAddress.IsLoopback(parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static bool TryReadConVarInt(string name, out int value)
    {
        try
        {
            var cvar = ConVar<int>.Find(name);
            if (cvar != null)
            {
                value = cvar.Value;
                return true;
            }
        }
        catch { }

        value = 0;
        return false;
    }

    private static bool TryReadConVarUShort(string name, out ushort value)
    {
        try
        {
            var cvar = ConVar<ushort>.Find(name);
            if (cvar != null)
            {
                value = cvar.Value;
                return true;
            }
        }
        catch { }

        value = 0;
        return false;
    }

    private static bool TryReadConVarUInt(string name, out uint value)
    {
        try
        {
            var cvar = ConVar<uint>.Find(name);
            if (cvar != null)
            {
                value = cvar.Value;
                return true;
            }
        }
        catch { }

        value = 0;
        return false;
    }

    private static bool TryReadConVarString(string name, out string? value)
    {
        try
        {
            var cvar = ConVar<string>.Find(name);
            if (cvar != null)
            {
                value = cvar.Value;
                return true;
            }
        }
        catch { }

        value = null;
        return false;
    }

    private static WcsConfig.TelemetryConfig GetTelemetryConfig(WcsConfig config)
        => config.Telemetry ?? new WcsConfig.TelemetryConfig();

    private static string SanitizeKeyFileName(string? raw)
    {
        string normalized = (raw ?? string.Empty).Replace('\\', '/').Trim();
        string name = Path.GetFileName(normalized);
        if (string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || name.Contains('/')
            || name.Contains('\\')
            || name.Contains('\0')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return DefaultKeyFileName;
        }

        return name;
    }

    private static string SanitizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "0.0.0";

        var sb = new StringBuilder(24);
        foreach (char c in raw)
        {
            if (sb.Length >= 24)
                break;

            if ((c >= '0' && c <= '9')
                || (c >= 'A' && c <= 'Z')
                || (c >= 'a' && c <= 'z')
                || c == '.'
                || c == '+'
                || c == '-')
            {
                sb.Append(c);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "0.0.0";
    }

    private static bool TryParseEndpoint(string? raw, out Uri uri)
    {
        uri = null!;
        string trimmed = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
            return false;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
            return false;

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string? ExtractJsonError(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var errEl)
                && errEl.ValueKind == JsonValueKind.String)
            {
                return errEl.GetString();
            }
        }
        catch
        {
            // Ignore non-JSON error bodies.
        }

        return null;
    }

    private bool ClearActiveChallengeTag()
        => Interlocked.Exchange(ref _activeChallengeTag, null) != null;

    private void SetState(string state, string? lastError)
    {
        lock (_stateLock)
        {
            _state = state;
            _lastError = lastError;
        }
    }

    private DateTimeOffset GetLastAttemptUtc()
    {
        lock (_stateLock)
            return _lastAttemptUtc;
    }

    private void SetLastAttemptUtc(DateTimeOffset utc)
    {
        lock (_stateLock)
            _lastAttemptUtc = utc;
    }

    private int ComputeCooldownAwareDelay(int desiredDelaySeconds)
    {
        double elapsed = (DateTimeOffset.UtcNow - GetLastAttemptUtc()).TotalSeconds;
        if (elapsed >= MinReportIntervalSeconds)
            return desiredDelaySeconds;

        int remaining = (int)Math.Ceiling(MinReportIntervalSeconds - elapsed) + 1;
        return Math.Max(desiredDelaySeconds, remaining);
    }

    private void ScheduleNext(int delaySeconds)
    {
        int clamped = Math.Max(1, delaySeconds);
        lock (_timerLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _timer == null)
                return;

            try
            {
                _timer.Change(TimeSpan.FromSeconds(clamped), Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Ignore if racing with Dispose().
            }
        }
    }

    private void StopTimer()
    {
        lock (_timerLock)
        {
            if (_timer == null)
                return;

            try
            {
                _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Ignore if already disposed.
            }
        }
    }

    private void MarshalToMainThread(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        // NextWorldUpdate runs on the game thread even when CS2 is hibernating (unlike NextFrame).
        Server.NextWorldUpdate(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            action();
        });
    }

    // Reference-counted teardown prevents HttpClient/CTS/ECDsa disposal while an async report is still unwinding.
    private bool TryAcquireOp()
    {
        while (true)
        {
            int cur = Volatile.Read(ref _activeOps);
            if (cur <= 0 || Volatile.Read(ref _disposed) != 0)
                return false;
            if (Interlocked.CompareExchange(ref _activeOps, cur + 1, cur) == cur)
                return true;
        }
    }

    private void ReleaseOp()
    {
        if (Interlocked.Decrement(ref _activeOps) == 0)
        {
            try { _http.Dispose(); } catch { }
            try { _disposeCts.Dispose(); } catch { }
            lock (_keyLock)
            {
                try { _ecdsa?.Dispose(); } catch { }
                _ecdsa = null;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        ClearActiveChallengeTag();

        lock (_timerLock)
        {
            try { _timer?.Dispose(); } catch { }
            _timer = null;
        }

        try { _disposeCts.Cancel(); } catch { }
        ReleaseOp();
    }

    private sealed class TelemetryReportPayload
    {
        [JsonPropertyName("v")]
        public int VersionTag { get; init; } = 1;

        [JsonPropertyName("pub")]
        public string PublicKey { get; init; } = string.Empty;

        [JsonPropertyName("port")]
        public int Port { get; init; }

        [JsonPropertyName("version")]
        public string PluginVersion { get; init; } = string.Empty;

        [JsonPropertyName("races")]
        public int Races { get; init; }
    }
}
