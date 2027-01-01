using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Core;
using WCS2.Config;

namespace WCS2.Services;

/// <summary>
/// Immutable snapshot of a GitHub release version check and its resolved download/checksum assets.
/// </summary>
public sealed record UpdateCheckResult(
    bool Success,
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? TagName,
    string? AssetName,
    string? BrowserDownloadUrl,
    string? ApiAssetUrl,
    string? Sha256AssetBrowserUrl,
    string? Sha256AssetApiUrl,
    string StatusMessage,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Checks GitHub Releases for newer WCS2 builds and performs atomic, checksum-verified
/// self-updates with zip-slip protection, config/data preservation, and CSSharp hot-reload.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ChecksumTimeout = TimeSpan.FromSeconds(15);
    private const long MaxDownloadBytes = 100L * 1024 * 1024; // 100 MiB archive download cap
    private const int MaxMetadataJsonBytes = 4 * 1024 * 1024; // 4 MiB GitHub release JSON cap
    private const int MaxChecksumsBytes = 256 * 1024;         // 256 KiB SHA256SUMS.txt cap
    private const int MaxArchiveEntries = 500;                // Zip-bomb entry count cap
    private const long MaxArchiveUncompressedBytes = 150L * 1024 * 1024; // 150 MiB uncompressed extraction cap
    private const int MaxRedirects = 5;
    private static readonly Regex RepoFormatRegex = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly HashSet<string> AllowedDownloadHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private readonly BasePlugin _plugin;
    private readonly string _gameDirectory;
    private readonly ILogger _logger;
    private readonly Action<Action>? _marshalOverride;
    private readonly HttpClient _http;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly object _cacheLock = new();
    private readonly object _notifyLock = new();
    private readonly HashSet<ulong> _notifiedAdminsThisMap = new();

    private volatile WcsConfig _config;
    private UpdateCheckResult? _cachedResult;
    private DateTimeOffset _lastCheckUtc = DateTimeOffset.MinValue;
    private int _configGeneration;
    private int _isUpdating;
    private int _disposed;
    private int _activeOps = 1; // 1 = owned by service until Dispose()

    public UpdateService(BasePlugin plugin, WcsConfig config, ILogger logger)
        : this(plugin, config, logger, httpHandler: null, gameDirectory: null, marshalOverride: null)
    {
    }

    // Test seam: a fake HttpMessageHandler replaces the real handler,
    // gameDirectory replaces Server.GameDirectory and marshalOverride
    // replaces Server.NextFrame, so the GitHub check/install HTTP paths can
    // be exercised without network or a running CS2 server. Production
    // behavior is unchanged (all three are null there).
    internal UpdateService(
        BasePlugin plugin,
        WcsConfig config,
        ILogger logger,
        HttpMessageHandler? httpHandler,
        string? gameDirectory,
        Action<Action>? marshalOverride)
    {
        _plugin = plugin;
        _gameDirectory = WorkshopMigration.GameRoot(gameDirectory ?? Server.GameDirectory, plugin.ModuleDirectory);
        _config = config;
        _logger = logger;
        _marshalOverride = marshalOverride;
        _disposeToken = _disposeCts.Token;

        var handler = httpHandler ?? new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            // Manual redirect handling validates every redirect hop against the GitHub host allowlist
            // and ensures Authorization headers are never forwarded off api.github.com.
            AllowAutoRedirect = false
        };
        // Per-request timeouts are enforced via linked CancellationTokenSources rather than HttpClient.Timeout.
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    internal static bool IsStableRelease(JsonElement release) =>
        release.ValueKind == JsonValueKind.Object &&
        release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.False &&
        release.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.False;

    public string CurrentVersion => _plugin.ModuleVersion;
    private int _manualChecks;
    internal bool IsChecking => Volatile.Read(ref _manualChecks) > 0;
    public bool IsUpdating => Volatile.Read(ref _isUpdating) != 0;

    public UpdateCheckResult? CachedResult
    {
        get
        {
            lock (_cacheLock)
                return _cachedResult;
        }
    }

    // --- Configuration & Admin Notifications ---

    public void UpdateConfig(WcsConfig config)
    {
        var previous = _config;
        _config = config;

        bool configChanged = !string.Equals(previous.GitHubRepo, config.GitHubRepo, StringComparison.OrdinalIgnoreCase)
                             || !string.Equals(previous.GitHubToken, config.GitHubToken, StringComparison.Ordinal)
                             || previous.UpdateCheckEnabled != config.UpdateCheckEnabled;
        if (configChanged)
        {
            // Bump generation so any in-flight check against the old repo/token cannot repopulate the cache.
            lock (_cacheLock)
            {
                _configGeneration++;
                _cachedResult = null;
                _lastCheckUtc = DateTimeOffset.MinValue;
            }
        }
    }

    public void OnMapStart()
    {
        lock (_notifyLock)
        {
            _notifiedAdminsThisMap.Clear();
        }
    }

    public bool IsRootAdmin(CCSPlayerController? player)
    {
        if (player == null || !player.IsValid || player.IsBot) return false;
        return IsRootAdmin(player.SteamID, _config,
            () => AdminManager.PlayerHasPermissions(player, "@css/root"));
    }

    // Configured SteamIDs are root without a permission lookup; everyone
    // else needs the @css/root permission.
    internal static bool IsRootAdmin(ulong steamId, WcsConfig config, Func<bool> hasRootPermission)
        => config.AdminSteamIds.Contains(steamId) || hasRootPermission();

    public void NotifyRootAdminOnTeamJoin(CCSPlayerController player)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var cfg = _config;
        if (!cfg.UpdateCheckEnabled) return;
        if (!IsRootAdmin(player)) return;

        ulong steamId = player.SteamID;
        int slot = player.Slot;
        if (steamId == 0) return;

        _ = Task.Run(() => NotifyAdminOnJoinAsync(steamId,
            check: () => CheckLatestAsync(forceRefresh: false),
            notify: (current, latest) => MarshalToMainThread(() =>
            {
                var p = Utilities.GetPlayerFromSlot(slot);
                if (p == null || !p.IsValid || p.IsBot || p.SteamID != steamId) return;
                p.PrintToChat($" {ChatColors.Red}[WCS2] Update available! Current WCS2 Version: {current}, New Version: {latest} (use !wcsadmin to update)");
            })));
    }

    // An admin is notified at most once per map, and only marked as notified
    // when an update was actually reported — a failed or up-to-date check
    // leaves the next team join free to retry. Check failures are logged,
    // never thrown into the join path.
    internal async Task NotifyAdminOnJoinAsync(ulong steamId,
        Func<Task<UpdateCheckResult>> check, Action<string, string> notify)
    {
        lock (_notifyLock)
        {
            if (_notifiedAdminsThisMap.Contains(steamId))
                return;
        }

        try
        {
            var result = await check();
            if (!result.Success || !result.UpdateAvailable || string.IsNullOrWhiteSpace(result.LatestVersion))
                return;

            bool shouldNotify;
            lock (_notifyLock)
            {
                shouldNotify = _notifiedAdminsThisMap.Add(steamId);
            }
            if (!shouldNotify) return;

            notify(result.CurrentVersion, result.LatestVersion);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Background update check on Root-Admin join failed.");
        }
    }

    public void TriggerManualCheck(CCSPlayerController? requester)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (requester != null && !IsRootAdmin(requester)) return;

        int? slot = requester != null && requester.IsValid ? requester.Slot : null;
        ulong steamId = requester != null && requester.IsValid ? requester.SteamID : 0UL;

        BeginManualCheck();
        _ = Task.Run(() => ManualCheckAsync(slot, steamId,
            check: () => CheckLatestAsync(forceRefresh: true),
            notify: result => MarshalToMainThread(() =>
            {
                if (slot.HasValue)
                {
                    var p = Utilities.GetPlayerFromSlot(slot.Value);
                    if (p == null || !p.IsValid || p.IsBot || p.SteamID != steamId) return;
                    p.PrintToChat(ManualCheckChat(result));
                }
                else
                {
                    Server.PrintToConsole($"[WCS2] {result.StatusMessage}");
                }
            })));
    }

    // Chat wording for a manual check: update available stands out in red,
    // up-to-date is green, any failure is light red with the status detail.
    internal static string ManualCheckChat(UpdateCheckResult result)
    {
        if (result.Success && result.UpdateAvailable && !string.IsNullOrWhiteSpace(result.LatestVersion))
            return $" {ChatColors.Red}[WCS2] Update available! Current WCS2 Version: {result.CurrentVersion}, New Version: {result.LatestVersion} (use !wcsadmin to update)";
        if (result.Success)
            return $" {ChatColors.Green}[WCS2]{ChatColors.Default} {result.StatusMessage}";
        return $" {ChatColors.LightRed}[WCS2]{ChatColors.Default} {result.StatusMessage}";
    }

    // Counted synchronously by the trigger so IsChecking is already true
    // when it returns; ManualCheckAsync releases the count in its finally.
    internal void BeginManualCheck() => Interlocked.Increment(ref _manualChecks);

    // Manual check lifecycle: the result is always logged, and an
    // unexpected check error is reported to the requester instead of
    // vanishing. The caller must have called BeginManualCheck first.
    internal async Task ManualCheckAsync(int? slot, ulong steamId,
        Func<Task<UpdateCheckResult>> check, Action<UpdateCheckResult> notify)
    {
        try
        {
            var result = await check();
            _logger.LogInformation("[WCS2] Update check: {Status}", result.StatusMessage);
            notify(result);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WCS2] Manual update check encountered an unexpected error.");
            NotifyRequester(slot, steamId, $"Update check failed: {ex.Message}", isError: true);
        }
        finally
        {
            Interlocked.Decrement(ref _manualChecks);
        }
    }

    public void TriggerInstallUpdate(CCSPlayerController? requester)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (requester != null && !IsRootAdmin(requester))
        {
            if (requester.IsValid && !requester.IsBot)
                requester.PrintToChat($" {ChatColors.LightRed}[WCS2]{ChatColors.Default} Only Root Admins can install updates.");
            return;
        }

        int? slot = requester != null && requester.IsValid ? requester.Slot : null;
        ulong steamId = requester != null && requester.IsValid ? requester.SteamID : 0UL;

        _ = Task.Run(() => InstallLatestUpdateCoreAsync(slot, steamId));
    }

    public Task InstallLatestUpdateAsync(CCSPlayerController? requester)
    {
        if (Volatile.Read(ref _disposed) != 0) return Task.CompletedTask;
        if (requester != null && !IsRootAdmin(requester))
        {
            if (requester.IsValid && !requester.IsBot)
                requester.PrintToChat($" {ChatColors.LightRed}[WCS2]{ChatColors.Default} Only Root Admins can install updates.");
            return Task.CompletedTask;
        }

        int? slot = requester != null && requester.IsValid ? requester.Slot : null;
        ulong steamId = requester != null && requester.IsValid ? requester.SteamID : 0UL;

        return Task.Run(() => InstallLatestUpdateCoreAsync(slot, steamId));
    }

    // --- GitHub Release Lookup ---

    public async Task<UpdateCheckResult> CheckLatestAsync(bool forceRefresh = false)
    {
        var now = DateTimeOffset.UtcNow;
        var cfg = _config;
        int configGen;
        // Return cached lookup within CacheDuration unless caller explicitly forced a refresh.
        lock (_cacheLock)
        {
            configGen = _configGeneration;
            if (!forceRefresh && _cachedResult != null && (now - _lastCheckUtc) < CacheDuration)
                return _cachedResult;
        }

        if (!cfg.UpdateCheckEnabled && !forceRefresh)
        {
            // Do not cache the disabled status so enabling update_check_enabled takes effect immediately
            return new UpdateCheckResult(
                Success: false,
                UpdateAvailable: false,
                CurrentVersion: CurrentVersion,
                LatestVersion: null,
                TagName: null,
                AssetName: null,
                BrowserDownloadUrl: null,
                ApiAssetUrl: null,
                Sha256AssetBrowserUrl: null,
                Sha256AssetApiUrl: null,
                StatusMessage: "Update checks are disabled in configs/wcs.json (update_check_enabled=false).",
                CheckedAtUtc: now);
        }

        string repo = (cfg.GitHubRepo ?? string.Empty).Trim();
        if (!RepoFormatRegex.IsMatch(repo))
        {
            return CacheResult(MakeError($"Invalid github_repo '{repo}' in configs/wcs.json (expected 'owner/repo').", now), configGen);
        }

        if (!TryAcquireOp())
        {
            return MakeError("Update check cancelled (plugin unloading).", now);
        }

        string url = $"https://api.github.com/repos/{repo}/releases/latest";

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeToken);
            cts.CancelAfter(CheckTimeout);

            string token = (cfg.GitHubToken ?? string.Empty).Trim();
            using var resp = await SendWithValidatedRedirectsAsync(url, "application/vnd.github+json", token, cts.Token);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                string hint = string.IsNullOrEmpty(token)
                    ? $"GitHub returned 404 for '{repo}/releases/latest' (no published release, or repo is private — set github_token in configs/wcs.json)."
                    : $"GitHub returned 404 for '{repo}/releases/latest' (no published release or github_token lacks repository read access).";
                _logger.LogInformation("[WCS2] {Msg}", hint);
                return CacheResult(MakeError(hint, now), configGen);
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                string msg = $"GitHub returned 401 Unauthorized for '{repo}' (check github_token in configs/wcs.json).";
                _logger.LogWarning("[WCS2] {Msg}", msg);
                return CacheResult(MakeError(msg, now), configGen);
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden || resp.StatusCode == (HttpStatusCode)429)
            {
                bool rateLimited = resp.Headers.TryGetValues("X-RateLimit-Remaining", out var rem)
                                   && rem.Any(v => v == "0");
                string msg = rateLimited
                    ? "GitHub API rate limit exceeded (60 req/hr unauthenticated). Retry later or configure github_token."
                    : $"GitHub returned {(int)resp.StatusCode} ({resp.ReasonPhrase}) for '{repo}'.";
                _logger.LogWarning("[WCS2] {Msg}", msg);
                return CacheResult(MakeError(msg, now), configGen);
            }

            if (!resp.IsSuccessStatusCode)
            {
                string msg = $"GitHub API returned HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).";
                _logger.LogWarning("[WCS2] {Msg}", msg);
                return CacheResult(MakeError(msg, now), configGen);
            }

            // Parse release tag and locate the linux-x64 release zip plus required SHA256SUMS.txt asset.
            string json = await ReadContentAsStringBoundedAsync(resp.Content, MaxMetadataJsonBytes, "GitHub release metadata", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!IsStableRelease(root))
                return CacheResult(MakeError("Expected a published stable WCS2 release.", now), configGen);

            string? tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(tagName))
            {
                return CacheResult(MakeError("GitHub latest release response is missing tag_name.", now), configGen);
            }

            string normalizedLatest = NormalizeVersionTag(tagName);
            if (!TryParseSemVer(normalizedLatest, out var latestVer))
            {
                return CacheResult(MakeError($"Could not parse release version tag '{tagName}'.", now), configGen);
            }

            if (!TryParseSemVer(CurrentVersion, out var currentVer))
            {
                return CacheResult(MakeError($"Could not parse current plugin version '{CurrentVersion}'.", now), configGen);
            }

            // Only the asset named exactly after the release tag is installable.
            // A differently-versioned WCS2-*-linux-x64.zip must never be picked as
            // a fallback: its (valid) checksum would install the wrong version
            // while the success message claims the tag version (WCS-139).
            var selected = root.TryGetProperty("assets", out var assetsEl)
                ? SelectReleaseAssets(assetsEl, tagName)
                : new ReleaseAssets(null, null, null, null, null);

            bool updateAvailable = latestVer > currentVer;
            string status = updateAvailable
                ? $"Update available: v{CurrentVersion} -> v{normalizedLatest}" + (selected.AssetName != null ? $" ({selected.AssetName})" : $" (no exact {ExactAssetName(tagName)} asset found)")
                : $"WCS2 is up to date (current v{CurrentVersion}, latest v{normalizedLatest}).";

            return CacheResult(new UpdateCheckResult(
                Success: true,
                UpdateAvailable: updateAvailable,
                CurrentVersion: CurrentVersion,
                LatestVersion: normalizedLatest,
                TagName: tagName,
                AssetName: selected.AssetName,
                BrowserDownloadUrl: selected.BrowserDownloadUrl,
                ApiAssetUrl: selected.ApiAssetUrl,
                Sha256AssetBrowserUrl: selected.Sha256BrowserUrl,
                Sha256AssetApiUrl: selected.Sha256ApiUrl,
                StatusMessage: status,
                CheckedAtUtc: now), configGen);
        }
        catch (OperationCanceledException)
        {
            bool unloading = _disposeToken.IsCancellationRequested;
            string msg = unloading
                ? "Update check cancelled (plugin unloading)."
                : $"Update check timed out after {(int)CheckTimeout.TotalSeconds}s.";
            _logger.LogWarning("[WCS2] {Msg}", msg);
            return unloading ? MakeError(msg, now) : CacheResult(MakeError(msg, now), configGen);
        }
        catch (Exception ex)
        {
            string msg = $"Update check failed: {ex.Message}";
            _logger.LogWarning(ex, "[WCS2] Update check failed for '{Repo}'.", repo);
            return CacheResult(MakeError(msg, now), configGen);
        }
        finally
        {
            ReleaseOp();
        }
    }

    // --- Atomic Update Installation Pipeline ---

    private async Task InstallLatestUpdateCoreAsync(int? requesterSlot, ulong requesterSteamId)
    {
        if (!TryAcquireOp())
            return;

        // Single-flight guard prevents concurrent update installations from racing on staging files.
        if (Interlocked.CompareExchange(ref _isUpdating, 1, 0) != 0)
        {
            ReleaseOp();
            NotifyRequester(requesterSlot, requesterSteamId, "An update is already in progress.", isError: true);
            return;
        }

        string tmpDir = Path.Combine(_plugin.ModuleDirectory, ".update_tmp");
        try
        {
            // Reuse a recent successful check that already identified a downloadable update; otherwise re-query GitHub.
            UpdateCheckResult? check = null;
            lock (_cacheLock)
            {
                if (_cachedResult != null
                    && (DateTimeOffset.UtcNow - _lastCheckUtc) < CacheDuration
                    && _cachedResult.Success
                    && _cachedResult.UpdateAvailable
                    && !string.IsNullOrWhiteSpace(_cachedResult.LatestVersion)
                    && !string.IsNullOrWhiteSpace(_cachedResult.AssetName)
                    && (!string.IsNullOrWhiteSpace(_cachedResult.BrowserDownloadUrl)
                        || !string.IsNullOrWhiteSpace(_cachedResult.ApiAssetUrl))
                    && (!string.IsNullOrWhiteSpace(_cachedResult.Sha256AssetBrowserUrl)
                        || !string.IsNullOrWhiteSpace(_cachedResult.Sha256AssetApiUrl)))
                {
                    check = _cachedResult;
                }
            }

            if (check == null)
            {
                NotifyRequester(requesterSlot, requesterSteamId, "Checking GitHub for the latest WCS2 release...");
                check = await CheckLatestAsync(forceRefresh: true);
            }
            else
            {
                NotifyRequester(requesterSlot, requesterSteamId,
                    $"Update available: v{check.CurrentVersion} -> v{check.LatestVersion} ({check.AssetName}).");
            }

            if (!check.Success)
            {
                NotifyRequester(requesterSlot, requesterSteamId, check.StatusMessage, isError: true);
                return;
            }

            if (!check.UpdateAvailable || string.IsNullOrWhiteSpace(check.LatestVersion))
            {
                NotifyRequester(requesterSlot, requesterSteamId, $"WCS2 is already up to date (v{CurrentVersion}).");
                return;
            }

            string exactAssetName = ExactAssetName(check.TagName ?? $"v{check.LatestVersion}");
            if (string.IsNullOrWhiteSpace(check.AssetName)
                || !check.AssetName.Equals(exactAssetName, StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(check.BrowserDownloadUrl) && string.IsNullOrWhiteSpace(check.ApiAssetUrl)))
            {
                NotifyRequester(requesterSlot, requesterSteamId,
                    $"Release v{check.LatestVersion} has no exact {exactAssetName} asset. Update aborted.",
                    isError: true);
                return;
            }

            // SHA256SUMS.txt verification is mandatory — never install an unverified archive.
            if (string.IsNullOrWhiteSpace(check.Sha256AssetApiUrl) && string.IsNullOrWhiteSpace(check.Sha256AssetBrowserUrl))
            {
                NotifyRequester(requesterSlot, requesterSteamId,
                    $"Release v{check.LatestVersion} is missing required SHA256SUMS.txt checksum asset. Update aborted for safety.",
                    isError: true);
                return;
            }

            var cfg = _config;
            string token = (cfg.GitHubToken ?? string.Empty).Trim();

            CleanupDirectory(tmpDir);
            Directory.CreateDirectory(tmpDir);
            string zipPath = Path.Combine(tmpDir, "release.zip");
            string extractDir = Path.Combine(tmpDir, "extracted");
            Directory.CreateDirectory(extractDir);

            NotifyRequester(requesterSlot, requesterSteamId, $"Downloading v{check.LatestVersion} ({check.AssetName})...");
            using (var dlCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeToken))
            {
                dlCts.CancelAfter(DownloadTimeout);
                await DownloadAssetToFileAsync(check.ApiAssetUrl, check.BrowserDownloadUrl, zipPath, token, dlCts.Token);
            }

            // Mandatory SHA256SUMS.txt verification (strict abort on missing entry or mismatch)
            NotifyRequester(requesterSlot, requesterSteamId, "Verifying SHA256SUMS.txt checksum...");
            using (var sumCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeToken))
            {
                sumCts.CancelAfter(ChecksumTimeout);

                string sumsContent = await DownloadAssetAsStringAsync(
                    check.Sha256AssetApiUrl, check.Sha256AssetBrowserUrl, token, MaxChecksumsBytes, "SHA256SUMS.txt", sumCts.Token);

                string? expectedHash = ParseSha256ForAsset(sumsContent, check.AssetName);
                if (string.IsNullOrWhiteSpace(expectedHash))
                {
                    NotifyRequester(requesterSlot, requesterSteamId,
                        $"SHA256SUMS.txt did not contain an entry for '{check.AssetName}'. Update aborted.",
                        isError: true);
                    return;
                }

                string actualHash = await ComputeFileSha256Async(zipPath, sumCts.Token);
                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogError("[WCS2] SHA256 mismatch for {Asset}: expected {Expected}, got {Actual}.",
                        check.AssetName, expectedHash, actualHash);
                    NotifyRequester(requesterSlot, requesterSteamId,
                        "SHA256 checksum mismatch! Update aborted for safety.",
                        isError: true);
                    return;
                }

                _logger.LogInformation("[WCS2] Verified SHA256 for {Asset}: {Hash}", check.AssetName, actualHash);
            }

            // Extract archive safely with zip-slip protection and strict configs/ + data/ exclusion
            int extractedCount = ExtractAndValidateArchive(zipPath, extractDir, _logger, out string? extractError);
            if (extractError != null || extractedCount == 0)
            {
                NotifyRequester(requesterSlot, requesterSteamId,
                    extractError ?? "Release archive contained no installable files. Update aborted.",
                    isError: true);
                return;
            }

            // The checksum only proves the archive is the one the release shipped,
            // not that it was packaged from the tagged version. Verify the
            // extracted assembly version before staging or installing anything,
            // so a mis-packaged release cannot silently downgrade (WCS-139).
            if (!TryValidateExtractedDllVersion(extractDir, check.LatestVersion, out string? dllVersionError))
            {
                NotifyRequester(requesterSlot, requesterSteamId,
                    dllVersionError ?? "Extracted WCS2.dll version could not be verified. Update aborted.",
                    isError: true);
                return;
            }

            // Atomically replace files in ModuleDirectory via POSIX rename() (never truncates live WCS2.dll!)
            // All non-WCS2.dll files are installed first, then WCS2.pdb, then WCS2.dll LAST.
            var workshop = WorkshopMigration.Stage(_gameDirectory, check.LatestVersion, tmpDir);
            var legacyConfig = StageLegacyConfig(_plugin.ModuleDirectory, extractDir, tmpDir);
            // A journal here means an earlier install was interrupted without
            // a restart since (startup recovery normally handles it). Roll it
            // back first; if that fails, ApplyFilesWithRollback refuses to
            // start on top of the partial install.
            InstallJournal.Recover(_plugin.ModuleDirectory, _logger);
            int installedCount = ApplyExtractedFilesAtomically(extractDir, _plugin.ModuleDirectory, workshop, legacyConfig);
            _logger.LogInformation("[WCS2] Atomically installed {Count} file(s) for v{Version}.",
                installedCount, check.LatestVersion);

            CleanupDirectory(tmpDir);

            // Trigger CounterStrikeSharp's native FileSystemWatcher (PluginLoader.Reloaded) via LastWrite/IN_ATTRIB
            // so CSSharp creates a fresh ManagedLoadContext (css_plugins reload reuses the old ManagedLoadContext
            // and fails with FileLoadException on assembly version upgrades).
            string wcs2DllPath = Path.Combine(_plugin.ModuleDirectory, "WCS2.dll");
            if (File.Exists(wcs2DllPath))
            {
                File.SetLastWriteTimeUtc(wcs2DllPath, DateTime.UtcNow);
            }

            string installedVersion = check.LatestVersion;
            string doneMsg = $"Installed v{installedVersion}! Triggering CounterStrikeSharp hot-reload (restart server if PluginHotReloadEnabled is disabled in core.json).";
            if (workshop != null)
                doneMsg = $"Installed v{installedVersion}. Migrated multiaddonmanager.cfg. Restart CS2 and reconnect to apply Workshop changes.";
            NotifyRequester(requesterSlot, requesterSteamId, doneMsg);
        }
        catch (OperationCanceledException)
        {
            NotifyRequester(requesterSlot, requesterSteamId, "Update timed out or was cancelled.", isError: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[WCS2] Failed to install update.");
            NotifyRequester(requesterSlot, requesterSteamId, $"Update failed: {ex.Message}", isError: true);
        }
        finally
        {
            CleanupDirectory(tmpDir);
            Interlocked.Exchange(ref _isUpdating, 0);
            ReleaseOp();
        }
    }

    // --- HTTP Asset Downloads ---

    internal static bool TryValidateAllowedUrl(string? rawUrl, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed)) return false;
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!parsed.IsDefaultPort || !string.IsNullOrEmpty(parsed.UserInfo)) return false;
        if (!AllowedDownloadHosts.Contains(parsed.Host)) return false;
        uri = parsed;
        return true;
    }

    private static bool IsRedirectStatus(HttpStatusCode code)
        => code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        string initialUrl,
        string acceptMediaType,
        string token,
        CancellationToken ct)
    {
        if (!TryValidateAllowedUrl(initialUrl, out var currentUri))
            throw new InvalidOperationException($"Refused disallowed update URL: '{initialUrl}'.");

        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            req.Headers.UserAgent.ParseAdd($"WCS2-Updater/{CurrentVersion}");
            if (!string.IsNullOrEmpty(acceptMediaType))
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));

            // Strictly scope Bearer token and GitHub API headers to api.github.com; never forward to CDN/redirect hosts.
            if (!string.IsNullOrEmpty(token)
                && currentUri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            }

            var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (IsRedirectStatus(resp.StatusCode) && resp.Headers.Location != null)
            {
                Uri location = resp.Headers.Location;
                resp.Dispose();

                if (hop == MaxRedirects)
                    throw new InvalidOperationException($"Update request exceeded maximum redirect count ({MaxRedirects}).");

                if (!Uri.TryCreate(currentUri, location, out var nextUri)
                    || !TryValidateAllowedUrl(nextUri.AbsoluteUri, out var validatedNext))
                {
                    throw new InvalidOperationException($"Refused redirect to disallowed host: '{location}'.");
                }

                currentUri = validatedNext;
                continue;
            }

            return resp;
        }

        throw new InvalidOperationException("Update request failed during redirect handling.");
    }

    internal static string SelectAssetDownloadUrl(string? apiUrl, string? browserUrl, string token)
    {
        // Private repositories require fetching via the api.github.com asset endpoint with Bearer auth;
        // public repositories can download directly from browser_download_url.
        bool useApiAuth = !string.IsNullOrEmpty(token) && !string.IsNullOrWhiteSpace(apiUrl);
        string? targetUrl = useApiAuth
            ? apiUrl
            : (!string.IsNullOrWhiteSpace(browserUrl) ? browserUrl : apiUrl);

        if (!TryValidateAllowedUrl(targetUrl, out var validated))
            throw new InvalidOperationException($"Refused disallowed update asset URL: '{targetUrl}'.");

        return validated.AbsoluteUri;
    }

    internal static async Task<string> ReadContentAsStringBoundedAsync(
        HttpContent content,
        int maxBytes,
        string label,
        CancellationToken ct)
    {
        if (content.Headers.ContentLength is > 0 && content.Headers.ContentLength.Value > maxBytes)
            throw new InvalidOperationException($"{label} exceeds maximum allowed size ({maxBytes} bytes).");

        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidOperationException($"{label} exceeded maximum allowed size ({maxBytes} bytes).");
            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private async Task DownloadAssetToFileAsync(
        string? apiUrl,
        string? browserUrl,
        string destinationPath,
        string token,
        CancellationToken ct)
    {
        string targetUrl = SelectAssetDownloadUrl(apiUrl, browserUrl, token);
        using var resp = await SendWithValidatedRedirectsAsync(targetUrl, "application/octet-stream", token, ct);
        resp.EnsureSuccessStatusCode();

        if (resp.Content.Headers.ContentLength is > MaxDownloadBytes)
            throw new InvalidOperationException($"Download exceeds maximum allowed size ({MaxDownloadBytes / (1024 * 1024)} MiB).");

        await using var input = await resp.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > MaxDownloadBytes)
                throw new InvalidOperationException($"Download exceeded maximum allowed size ({MaxDownloadBytes / (1024 * 1024)} MiB).");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private async Task<string> DownloadAssetAsStringAsync(
        string? apiUrl,
        string? browserUrl,
        string token,
        int maxBytes,
        string label,
        CancellationToken ct)
    {
        string targetUrl = SelectAssetDownloadUrl(apiUrl, browserUrl, token);
        using var resp = await SendWithValidatedRedirectsAsync(targetUrl, "application/octet-stream", token, ct);
        resp.EnsureSuccessStatusCode();
        return await ReadContentAsStringBoundedAsync(resp.Content, maxBytes, label, ct);
    }

    // --- Archive Extraction & Atomic Deployment ---

    internal static int ExtractAndValidateArchive(string zipPath, string extractDir, ILogger logger, out string? error)
    {
        error = null;
        string fullExtractRoot = Path.GetFullPath(extractDir);
        if (!fullExtractRoot.EndsWith(Path.DirectorySeparatorChar))
            fullExtractRoot += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);

        if (archive.Entries.Count > MaxArchiveEntries)
        {
            error = $"Release archive exceeds maximum entry count ({archive.Entries.Count} > {MaxArchiveEntries}). Update aborted.";
            return 0;
        }

        // Detect whether archive wraps files under "WCS2/" (standard release archive) or root
        bool hasWcs2Prefix = false;
        bool hasRootDll = false;
        foreach (var entry in archive.Entries)
        {
            string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (norm.Equals("WCS2/WCS2.dll", StringComparison.OrdinalIgnoreCase))
            {
                hasWcs2Prefix = true;
                break;
            }
            if (norm.Equals("WCS2.dll", StringComparison.OrdinalIgnoreCase))
            {
                hasRootDll = true;
            }
        }

        if (!hasWcs2Prefix && !hasRootDll)
        {
            error = "Release archive does not contain WCS2/WCS2.dll. Update aborted.";
            return 0;
        }

        int extracted = 0;
        long totalUncompressedBytes = 0;
        byte[] copyBuffer = new byte[81920];
        foreach (var entry in archive.Entries)
        {
            // Skip directory entries
            if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            string norm = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(norm) || norm.StartsWith('/'))
            {
                error = $"Refused unsafe rooted archive entry '{entry.FullName}'.";
                return 0;
            }

            string[] rawParts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (rawParts.Any(p => p == ".." || p == "."))
            {
                error = $"Refused unsafe path-traversal archive entry '{entry.FullName}'.";
                return 0;
            }

            string relPath;
            if (hasWcs2Prefix)
            {
                if (rawParts.Length < 2 || !rawParts[0].Equals("WCS2", StringComparison.OrdinalIgnoreCase))
                    continue;
                relPath = string.Join('/', rawParts.Skip(1));
            }
            else
            {
                relPath = string.Join('/', rawParts);
            }

            if (string.IsNullOrWhiteSpace(relPath))
                continue;

            if (IsProtectedOrExcludedRelativePath(relPath))
            {
                logger.LogWarning("[WCS2] Updater skipped protected/excluded archive entry: {Entry}", relPath);
                continue;
            }

            string destPath = Path.GetFullPath(Path.Combine(extractDir, relPath));
            if (!destPath.StartsWith(fullExtractRoot, StringComparison.Ordinal))
            {
                error = $"Refused zip-slip archive entry '{entry.FullName}'.";
                return 0;
            }

            if (entry.Length < 0 || entry.Length > MaxArchiveUncompressedBytes - totalUncompressedBytes)
            {
                error = $"Release archive exceeds maximum uncompressed size ({MaxArchiveUncompressedBytes / (1024 * 1024)} MiB). Update aborted.";
                return 0;
            }

            string? parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            // Stream extraction with live byte accounting to defeat zip bombs with forged central-directory sizes.
            using (var entryStream = entry.Open())
            using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
            {
                int n;
                while ((n = entryStream.Read(copyBuffer, 0, copyBuffer.Length)) > 0)
                {
                    totalUncompressedBytes += n;
                    if (totalUncompressedBytes > MaxArchiveUncompressedBytes)
                    {
                        error = $"Release archive exceeded maximum uncompressed size ({MaxArchiveUncompressedBytes / (1024 * 1024)} MiB). Update aborted.";
                        return 0;
                    }
                    outStream.Write(copyBuffer, 0, n);
                }
            }
            extracted++;
        }

        if (!File.Exists(Path.Combine(extractDir, "WCS2.dll")))
        {
            error = "Extracted archive is missing WCS2.dll. Update aborted.";
            return 0;
        }

        return extracted;
    }

    // An older build cannot read the flat toggle. Translate our local file
    // only when the target ships the old schema, in the same rollback as the DLL.
    internal static WorkshopMigration.Change? StageLegacyConfig(string module, string extracted, string staging)
    {
        string template = Path.Combine(extracted, "defaults", "configs", "wcs.json");
        string path = Path.Combine(module, "configs", "wcs.json");
        if (!File.Exists(template) || !File.Exists(path)) return null;
        using var defaults = JsonDocument.Parse(File.ReadAllText(template), new JsonDocumentOptions
        {
            AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
        });
        if (!defaults.RootElement.TryGetProperty("telemetry", out _) ||
            defaults.RootElement.TryGetProperty("telemetry_enabled", out _)) return null;
        if (new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget != null || new FileInfo(path).LinkTarget != null)
            throw new IOException("Refusing to edit linked wcs.json.");

        string backup = Path.Combine(staging, "wcs-original.json");
        string staged = Path.Combine(staging, "wcs-legacy.json");
        File.Copy(path, backup);
        byte[] bytes = File.ReadAllBytes(backup);
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var encoding = new UTF8Encoding(bom, true);
        string current = encoding.GetString(bytes.AsSpan(bom ? 3 : 0));
        string legacy = ConfigText.ConvertTelemetry(current, legacy: true);
        if (legacy == current) return null;
        if (ConfigText.ConvertTelemetry(legacy, legacy: true) != legacy)
            throw new InvalidDataException("Failed to validate converted wcs.json.");
        File.Copy(backup, staged);
        File.WriteAllText(staged, legacy, encoding);
        return new WorkshopMigration.Change(staged, path, backup);
    }

    internal static int ApplyExtractedFilesAtomically(string extractDir, string moduleDir,
        WorkshopMigration.Change? workshop, WorkshopMigration.Change? legacyConfig)
    {
        string fullModuleRoot = Path.GetFullPath(moduleDir);
        if (!fullModuleRoot.EndsWith(Path.DirectorySeparatorChar))
            fullModuleRoot += Path.DirectorySeparatorChar;

        // Enforce install order: dependencies first, symbols (WCS2.pdb) second, live plugin assembly (WCS2.dll) last.
        // Collect and validate the full list first (protected configs/ and data/ stay
        // untouched) so a refused path aborts before any file is replaced.
        var installs = new List<(string SrcFile, string DestPath)>();
        var orderedFiles = Directory.EnumerateFiles(extractDir, "*", SearchOption.AllDirectories)
            .Select(srcFile => (SrcFile: srcFile, RelPath: Path.GetRelativePath(extractDir, srcFile).Replace('\\', '/')))
            .OrderBy(item =>
                item.RelPath.Equals("WCS2.dll", StringComparison.OrdinalIgnoreCase) ? 2 :
                item.RelPath.Equals("WCS2.pdb", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(item => item.RelPath, StringComparer.OrdinalIgnoreCase);

        foreach (var (srcFile, relPath) in orderedFiles)
        {
            if (IsProtectedOrExcludedRelativePath(relPath))
                continue;

            string destPath = Path.GetFullPath(Path.Combine(moduleDir, relPath));
            if (!destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
                throw new InvalidOperationException($"Refused write outside module directory: '{relPath}'.");

            // The lexical check above cannot see a pre-existing symlinked
            // subdirectory inside the module: staging, backup and the final
            // rename would all follow it and write outside the module.
            EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath, relPath);

            installs.Add((srcFile, destPath));
        }

        // The archive cannot select an external destination. Only our own staged
        // config joins the rollback set, immediately before the live assembly.
        if (workshop is { } change)
            installs.Insert(installs.Count - 1, (change.SrcFile, change.DestPath));
        if (legacyConfig != null)
            installs.Insert(installs.Count - 1, (legacyConfig.SrcFile, legacyConfig.DestPath));
        return ApplyFilesWithRollback(installs, workshop, legacyConfig, fullModuleRoot,
            journalPath: InstallJournal.JournalPath(moduleDir));
    }

    /// <summary>
    /// Refuses a destination whose directory chain below the module root
    /// contains a symlink (or other reparse point); see
    /// <see cref="InstallJournal.EnsureNoLinkedDirectoryComponents"/>, which
    /// the rollback and startup-recovery paths share.
    /// </summary>
    internal static void EnsureNoLinkedDirectoryComponents(string fullModuleRoot, string destPath, string relPath) =>
        InstallJournal.EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath, relPath);

    /// <summary>
    /// Replaces each destination with its staged source file. Existing destinations
    /// are first copied to a sibling <c>.bak</c> file while the original stays in
    /// place, then replaced by a single atomic rename of the staged file, so the
    /// destination name (above all WCS2.dll) exists at every instant; if any step fails, every
    /// already-replaced file is rolled back from its backup (files that did not
    /// exist before are removed again) so an aborted install never leaves a mix
    /// of old and new versions. Backups are deleted after a successful install.
    ///
    /// Crash safety (H6): the full plan is journaled and fsynced before the
    /// first rename (see <see cref="InstallJournal"/>), staged files are
    /// fsynced before they are renamed over their destination, and every
    /// rename is followed by a directory fsync where the platform supports
    /// it. A kill or power loss mid-install therefore leaves a journal that
    /// startup recovery rolls back, instead of a silent version mix.
    /// Internal for unit tests, which simulate mid-install failure and crash.
    /// </summary>
    /// <param name="journalPath">
    /// Where the install journal lives. Defaults to the journal file next to
    /// the first destination; production passes the module directory journal.
    /// </param>
    /// <param name="simulateCrashAfterFile">
    /// Test seam: invoked with the number of files applied so far after each
    /// file lands. If it throws, the exception propagates without any
    /// rollback or cleanup, exactly like a process kill at that point.
    /// Production passes null.
    /// </param>
    /// <param name="simulateCrashBeforeReplace">
    /// Test seam: invoked with the 1-based number of the file about to be
    /// replaced, after its backup copy is durable but before the atomic
    /// rename. If it throws, it propagates like a process kill at exactly
    /// that boundary. Production passes null.
    /// </param>
    internal static int ApplyFilesWithRollback(IReadOnlyList<(string SrcFile, string DestPath)> installs,
        WorkshopMigration.Change? workshop = null, WorkshopMigration.Change? legacyConfig = null,
        string? fullModuleRoot = null,
        string? journalPath = null, Action<int>? simulateCrashAfterFile = null,
        Action<int>? simulateCrashBeforeReplace = null)
    {
        if (installs.Count == 0)
            return 0;

        journalPath ??= Path.Combine(
            Path.GetDirectoryName(installs[0].DestPath) ?? ".", InstallJournal.JournalFileName);

        // Snapshot which destinations exist now; the journal plan (and thus
        // startup recovery) is built from this, so a destination appearing or
        // vanishing mid-install aborts instead of invalidating the plan.
        var plan = installs
            .Select(i => (i.DestPath, Existed: File.Exists(i.DestPath)))
            .ToList();
        InstallJournal.Journal journal = InstallJournal.Begin(journalPath, plan);

        var applied = new List<(string DestPath, string? BackupPath)>();
        bool crashed = false;
        try
        {
            for (int index = 0; index < installs.Count; index++)
            {
                var (srcFile, destPath) = installs[index];
                var entry = journal.Entries[index];
                string stagePath = entry.StagePath;
                string? backupPath = entry.BackupPath;

                // Re-check right before writing so a directory swapped for a
                // link after validation still cannot redirect the install.
                // Staged config destinations outside the module root carry
                // their own link checks and are skipped here.
                if (fullModuleRoot != null && destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
                    EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath,
                        Path.GetRelativePath(fullModuleRoot, destPath));

                string? destDir = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);

                // Stage in same directory and atomically rename() so the live
                // loaded WCS2.dll inode is never truncated.
                bool replaced = false;
                try
                {
                    File.Copy(srcFile, stagePath, overwrite: true);
                    if (OperatingSystem.IsLinux() && destPath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
                    {
                        File.SetUnixFileMode(
                            stagePath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    // The staged bytes must be durable before the destination
                    // name points at them, or power loss can expose a
                    // zero-length/truncated file under the final name.
                    InstallJournal.FsyncFile(stagePath);

                    if (workshop != null && destPath == workshop.DestPath)
                        workshop.CheckUnchanged();
                    if (legacyConfig != null && destPath == legacyConfig.DestPath)
                        legacyConfig.CheckUnchanged();
                    if (File.Exists(destPath) != (backupPath != null))
                    {
                        throw new IOException(
                            $"Destination '{destPath}' {(backupPath != null ? "vanished" : "appeared")} " +
                            "during the update install; aborting so the install journal stays accurate.");
                    }
                    if (backupPath != null)
                    {
                        // Copy, never move: the original stays under its
                        // final name until the atomic rename below, so a
                        // crash here cannot leave the module without
                        // WCS2.dll (which would also prevent the plugin
                        // from loading far enough to run journal recovery).
                        File.Copy(destPath, backupPath, overwrite: false);
                        if (OperatingSystem.IsLinux())
                            File.SetUnixFileMode(backupPath, File.GetUnixFileMode(destPath));
                        InstallJournal.FsyncFile(backupPath);
                        InstallJournal.FsyncDirectory(destDir);
                    }

                    if (simulateCrashBeforeReplace != null)
                    {
                        try { simulateCrashBeforeReplace(index + 1); }
                        catch { crashed = true; throw; }
                    }

                    // Single atomic rename over the destination: at every
                    // instant the name points at either the old or the new
                    // file, never at nothing.
                    File.Move(stagePath, destPath, overwrite: true);
                    replaced = true;
                    InstallJournal.FsyncDirectory(destDir);
                }
                catch
                {
                    if (crashed)
                        throw; // simulated process death: leave journal, backup and stage as-is
                    try { if (File.Exists(stagePath)) File.Delete(stagePath); } catch { /* best-effort cleanup */ }
                    if (replaced)
                    {
                        // The new file landed but a later step failed: hand
                        // it to the rollback below like an applied file.
                        applied.Add((destPath, backupPath));
                    }
                    else if (backupPath != null && File.Exists(backupPath) && !File.Exists(destPath))
                    {
                        // The destination vanished externally between backup
                        // and replace: put the original back (after the same
                        // linked-directory check as the install) before
                        // rolling back the files applied before it.
                        try
                        {
                            if (fullModuleRoot != null && destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
                                EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath,
                                    Path.GetRelativePath(fullModuleRoot, destPath));
                            File.Move(backupPath, destPath);
                            InstallJournal.FsyncDirectory(destDir);
                        }
                        catch { applied.Add((destPath, backupPath)); }
                    }
                    else if (backupPath != null && File.Exists(backupPath))
                    {
                        // Replace never landed, so the destination is still
                        // the original and the backup copy is redundant.
                        // If it cannot be removed, hand it to the rollback,
                        // which restores the original from it and keeps the
                        // journal if even that fails -- an orphaned .bak
                        // must never survive without a journal, or startup
                        // recovery would restore it over a later install.
                        try { File.Delete(backupPath); InstallJournal.FsyncDirectory(destDir); }
                        catch { applied.Add((destPath, backupPath)); }
                    }
                    throw;
                }

                applied.Add((destPath, backupPath));

                if (simulateCrashAfterFile != null)
                {
                    try { simulateCrashAfterFile(applied.Count); }
                    catch { crashed = true; throw; }
                }
            }

            // Every file landed: commit the journal before deleting any
            // backup, so a crash from here on cleans up instead of rolling
            // back a complete install.
            InstallJournal.MarkCommitted(journalPath, journal);
        }
        catch (Exception installEx)
        {
            if (crashed)
                throw; // simulated process death: journal + backups stay for recovery

            var rollbackErrors = new List<Exception>();
            for (int i = applied.Count - 1; i >= 0; i--)
            {
                var (destPath, backupPath) = applied[i];
                try
                {
                    // Same destination check as the install: a directory
                    // swapped for a link mid-install must not redirect the
                    // rollback outside the module. Refusal keeps the backup
                    // and journal for startup recovery / manual repair.
                    if (fullModuleRoot != null && destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
                        EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath,
                            Path.GetRelativePath(fullModuleRoot, destPath));
                    if (backupPath != null)
                    {
                        if (File.Exists(backupPath))
                            File.Move(backupPath, destPath, overwrite: true);
                    }
                    else if (File.Exists(destPath))
                    {
                        File.Delete(destPath);
                    }
                    InstallJournal.FsyncDirectory(Path.GetDirectoryName(destPath));
                }
                catch (Exception rollbackEx)
                {
                    // Keep the .bak file and the journal in place so startup
                    // recovery (or a manual restore) can still finish the
                    // rollback; surface it in the error below.
                    rollbackErrors.Add(new IOException(
                        $"Rollback of '{destPath}' failed" +
                        (backupPath != null ? $"; original kept at '{backupPath}'." : "."),
                        rollbackEx));
                }
            }

            if (rollbackErrors.Count > 0)
            {
                throw new AggregateException(
                    "Update install failed and rollback was incomplete; the install journal " +
                    "was kept so startup recovery can retry. See inner exceptions.",
                    new[] { installEx }.Concat(rollbackErrors));
            }

            InstallJournal.Delete(journalPath);
            throw;
        }

        bool backupsRemain = false;
        foreach (var (destPath, backupPath) in applied)
        {
            if (backupPath == null) continue;
            // Best effort: a still-loaded assembly backup may not be deletable
            // on Windows. If one survives, the committed journal is kept so
            // startup recovery deletes it instead of orphan recovery
            // restoring it over the new file.
            try
            {
                if (fullModuleRoot != null && destPath.StartsWith(fullModuleRoot, StringComparison.Ordinal))
                    EnsureNoLinkedDirectoryComponents(fullModuleRoot, destPath,
                        Path.GetRelativePath(fullModuleRoot, destPath));
                if (File.Exists(backupPath))
                    File.Delete(backupPath);
                InstallJournal.FsyncDirectory(Path.GetDirectoryName(destPath));
            }
            catch { backupsRemain = true; }
        }
        if (!backupsRemain)
            InstallJournal.Delete(journalPath);

        return applied.Count;
    }

    private static bool IsProtectedOrExcludedRelativePath(string relPath)
    {
        string norm = relPath.Replace('\\', '/').TrimStart('/');
        string firstSegment = norm.Split('/', 2)[0];

        if (firstSegment.Equals("configs", StringComparison.OrdinalIgnoreCase)
            || firstSegment.Equals("data", StringComparison.OrdinalIgnoreCase)
            || firstSegment.Equals(".update_tmp", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (norm.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase)
            || norm.Split('/').Any(seg => seg.Equals("__pycache__", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    // --- Checksum, Version Parsing & Lifecycle Helpers ---

    internal static string? ParseSha256ForAsset(string sumsContent, string assetName)
    {
        foreach (string rawLine in sumsContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;

            // Format: "<64-hex>  <filename>" or "<64-hex> *<filename>"
            string[] parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;

            string hash = parts[0].Trim();
            string file = parts[1].Trim().TrimStart('*');
            string fileNameOnly = Path.GetFileName(file.Replace('\\', '/'));

            if (hash.Length == 64 && fileNameOnly.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }
        return null;
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string NormalizeVersionTag(string tag)
    {
        string trimmed = tag.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];
        return trimmed;
    }

    internal static bool TryParseSemVer(string raw, out Version version)
    {
        version = new Version();
        string tag = NormalizeVersionTag(raw);
        if (!Regex.IsMatch(tag, @"^[0-9]+\.[0-9]+\.[0-9]+$") || !Version.TryParse(tag, out var parsed))
            return false;
        version = parsed;
        return true;
    }

    internal sealed record ReleaseAssets(
        string? AssetName,
        string? BrowserDownloadUrl,
        string? ApiAssetUrl,
        string? Sha256BrowserUrl,
        string? Sha256ApiUrl);

    internal static string ExactAssetName(string tagName) => $"WCS2-{tagName.Trim()}-linux-x64.zip";

    /// <summary>
    /// Picks the installable archive and the checksum file out of a release's
    /// asset list. Only the archive named exactly after the release tag counts;
    /// any other WCS2-*-linux-x64.zip is ignored instead of used as a fallback,
    /// so a mis-packaged release is refused rather than silently installed
    /// under the tag's version number (WCS-139). Internal for unit tests.
    /// </summary>
    internal static ReleaseAssets SelectReleaseAssets(JsonElement assets, string tagName)
    {
        string exactTagAsset = ExactAssetName(tagName);
        string? assetName = null, browserUrl = null, apiAssetUrl = null;
        string? sha256BrowserUrl = null, sha256ApiUrl = null;

        if (assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? string.Empty) : string.Empty;
                string bUrl = asset.TryGetProperty("browser_download_url", out var bu) ? (bu.GetString() ?? string.Empty) : string.Empty;
                string aUrl = asset.TryGetProperty("url", out var au) ? (au.GetString() ?? string.Empty) : string.Empty;

                if (assetName == null && name.Equals(exactTagAsset, StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    browserUrl = bUrl;
                    apiAssetUrl = aUrl;
                }
                else if (sha256BrowserUrl == null && sha256ApiUrl == null
                         && name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sha256BrowserUrl = bUrl;
                    sha256ApiUrl = aUrl;
                }
            }
        }

        return new ReleaseAssets(assetName, browserUrl, apiAssetUrl, sha256BrowserUrl, sha256ApiUrl);
    }

    /// <summary>
    /// Numerically compares an assembly version (e.g. 3.6.11.0 as stamped from
    /// the project version) with a stable release tag (e.g. v3.6.11). A missing
    /// or zero revision matches; a nonzero revision or a preview/unsupported
    /// tag never does. Internal for unit tests.
    /// </summary>
    internal static bool AssemblyVersionMatchesTag(Version assemblyVersion, string expectedVersion)
    {
        if (!TryParseSemVer(expectedVersion, out var expected))
            return false;
        return assemblyVersion.Major == expected.Major
               && assemblyVersion.Minor == expected.Minor
               && assemblyVersion.Build == expected.Build
               && assemblyVersion.Revision is -1 or 0;
    }

    /// <summary>
    /// Reads the extracted WCS2.dll's assembly metadata (without loading or
    /// executing it) and verifies it is the WCS2 assembly at exactly the
    /// release tag's version. Any mismatch or unreadable metadata is an error,
    /// so the caller aborts before staging or installing anything (WCS-139).
    /// Internal for unit tests.
    /// </summary>
    internal static bool TryValidateExtractedDllVersion(string extractDir, string expectedVersion, out string? error)
    {
        error = null;
        string dllPath = Path.Combine(extractDir, "WCS2.dll");
        if (!File.Exists(dllPath))
        {
            error = "Extracted archive is missing WCS2.dll. Update aborted.";
            return false;
        }

        string assemblyName;
        Version assemblyVersion;
        try
        {
            using var stream = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                error = "Extracted WCS2.dll has no assembly metadata; its version cannot be verified. Update aborted.";
                return false;
            }

            MetadataReader reader = peReader.GetMetadataReader();
            AssemblyDefinition definition = reader.GetAssemblyDefinition();
            assemblyName = reader.GetString(definition.Name);
            assemblyVersion = definition.Version;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException)
        {
            error = $"Extracted WCS2.dll version could not be read ({ex.Message}). Update aborted.";
            return false;
        }

        if (!assemblyName.Equals("WCS2", StringComparison.OrdinalIgnoreCase))
        {
            error = $"Extracted WCS2.dll is assembly '{assemblyName}', not WCS2. Update aborted.";
            return false;
        }

        if (!AssemblyVersionMatchesTag(assemblyVersion, expectedVersion))
        {
            error = $"Extracted WCS2.dll is version {assemblyVersion}, but the release is v{NormalizeVersionTag(expectedVersion)}. " +
                    "Refusing to install a mis-packaged release. Update aborted.";
            return false;
        }

        return true;
    }

    private UpdateCheckResult MakeError(string message, DateTimeOffset checkedAt)
        => new(
            Success: false,
            UpdateAvailable: false,
            CurrentVersion: CurrentVersion,
            LatestVersion: null,
            TagName: null,
            AssetName: null,
            BrowserDownloadUrl: null,
            ApiAssetUrl: null,
            Sha256AssetBrowserUrl: null,
            Sha256AssetApiUrl: null,
            StatusMessage: message,
            CheckedAtUtc: checkedAt);

    private UpdateCheckResult CacheResult(UpdateCheckResult result, int expectedGeneration)
    {
        lock (_cacheLock)
        {
            if (_configGeneration == expectedGeneration)
            {
                _cachedResult = result;
                _lastCheckUtc = result.CheckedAtUtc;
            }
        }
        return result;
    }

    private void NotifyRequester(int? requesterSlot, ulong requesterSteamId, string message, bool isError = false)
    {
        if (isError)
            _logger.LogWarning("[WCS2] Updater: {Msg}", message);
        else
            _logger.LogInformation("[WCS2] Updater: {Msg}", message);

        MarshalToMainThread(() =>
        {
            if (requesterSlot.HasValue)
            {
                var p = Utilities.GetPlayerFromSlot(requesterSlot.Value);
                bool valid = p != null && p.IsValid;
                bool bot = valid && p!.IsBot;
                bool matches = valid && !bot && p!.SteamID == requesterSteamId;
                if (RequesterChat(p != null, valid, bot, matches, message, isError) is { } chat)
                    p!.PrintToChat(chat);
            }
            else
            {
                Server.PrintToConsole($"[WCS2] {message}");
            }
        });
    }

    // A requester who left, became a bot, or whose slot was taken over by a
    // different SteamID gets nothing; errors are light red, progress green.
    internal static string? RequesterChat(bool playerPresent, bool playerValid, bool isBot,
        bool steamIdMatches, string message, bool isError)
    {
        if (!playerPresent || !playerValid || isBot || !steamIdMatches) return null;
        char color = isError ? ChatColors.LightRed : ChatColors.Green;
        return $" {color}[WCS2]{ChatColors.Default} {message}";
    }

    private void MarshalToMainThread(Action action)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (_marshalOverride != null)
        {
            _marshalOverride(() =>
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                action();
            });
            return;
        }
        Server.NextFrame(() =>
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            action();
        });
    }

    private static void CleanupDirectory(string dirPath)
    {
        try
        {
            if (Directory.Exists(dirPath))
                Directory.Delete(dirPath, recursive: true);
        }
        catch { /* best-effort cleanup */ }
    }

    // Reference-counted operation tracking defers HttpClient/CTS disposal until all in-flight tasks finish.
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
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _disposeCts.Cancel(); } catch { }
        ReleaseOp();
    }
}
