using System.IO.Compression;
using System.Net;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// UpdateService cores behind the native player paths (admin notify dedupe,
// manual-check lifecycle and chat wording, requester identity guard) plus
// hostile-archive and atomic-install failure behavior.
public sealed class UpdateServiceCoreTests : IDisposable
{
    private readonly string _root = HttpTestPlugin.NewTempDir("wcs2-update-core-");
    private readonly List<UpdateService> _services = new();

    public void Dispose()
    {
        foreach (var svc in _services) svc.Dispose();
        HttpTestPlugin.DeleteTempDir(_root);
    }

    private (UpdateService Svc, CapturingHttpLogger Log) Create(
        WcsConfig? config = null, Action<Action>? marshal = null)
    {
        var log = new CapturingHttpLogger();
        var svc = new UpdateService(
            HttpTestPlugin.Create(Path.Combine(_root, "module")),
            config ?? new WcsConfig(), log,
            new FakeHttpHandler(FakeHttpHandler.Respond(HttpStatusCode.OK, "{}")),
            gameDirectory: Path.Combine(_root, "game"),
            marshalOverride: marshal ?? (action => action()));
        _services.Add(svc);
        return (svc, log);
    }

    private static UpdateCheckResult Result(bool success = true, bool update = true,
        string? latest = "9.9.9", string status = "status") => new(
        Success: success, UpdateAvailable: update, CurrentVersion: "3.6.11",
        LatestVersion: latest, TagName: latest == null ? null : "v" + latest,
        AssetName: null, BrowserDownloadUrl: null, ApiAssetUrl: null,
        Sha256AssetBrowserUrl: null, Sha256AssetApiUrl: null,
        StatusMessage: status, CheckedAtUtc: DateTimeOffset.UtcNow);

    // --- Root admin decision ---

    [Fact]
    public void IsRootAdmin_ConfiguredSteamIdSkipsPermissionLookup()
    {
        var config = new WcsConfig { AdminSteamIds = new List<ulong> { 42 } };
        Assert.True(UpdateService.IsRootAdmin(42, config,
            () => throw new InvalidOperationException("must not look up")));
        Assert.True(UpdateService.IsRootAdmin(7, config, () => true));
        Assert.False(UpdateService.IsRootAdmin(7, config, () => false));
    }

    // --- Admin join notification ---

    [Fact]
    public async Task NotifyAdmin_UpdateAvailableNotifiesOncePerMap()
    {
        var (svc, _) = Create();
        var notified = new List<(string, string)>();
        int checks = 0;
        Task Check() => svc.NotifyAdminOnJoinAsync(42,
            check: () => { checks++; return Task.FromResult(Result()); },
            notify: (cur, latest) => notified.Add((cur, latest)));

        await Check();
        await Check(); // second team join on the same map: no re-check, no spam
        Assert.Equal(1, checks);
        Assert.Equal(new[] { ("3.6.11", "9.9.9") }, notified);

        svc.OnMapStart();
        await Check(); // new map: notify again
        Assert.Equal(2, checks);
        Assert.Equal(2, notified.Count);
    }

    [Theory]
    [InlineData(false, true, "9.9.9")]  // check failed
    [InlineData(true, false, "3.6.11")] // up to date
    [InlineData(true, true, null)]      // no version reported
    [InlineData(true, true, "  ")]
    public async Task NotifyAdmin_NoUpdateDoesNotMarkAdminAsNotified(
        bool success, bool update, string? latest)
    {
        var (svc, _) = Create();
        int checks = 0;
        var notified = new List<string>();
        for (int i = 0; i < 2; i++)
            await svc.NotifyAdminOnJoinAsync(42,
                check: () => { checks++; return Task.FromResult(Result(success, update, latest)); },
                notify: (_, l) => notified.Add(l));
        Assert.Equal(2, checks); // retried on the next join
        Assert.Empty(notified);
    }

    [Fact]
    public async Task NotifyAdmin_CheckFailureIsLoggedNotThrownAndRetries()
    {
        var (svc, log) = Create();
        await svc.NotifyAdminOnJoinAsync(42,
            check: () => throw new HttpRequestException("offline"),
            notify: (_, _) => Assert.Fail("must not notify"));
        Assert.True(log.Contains("Background update check on Root-Admin join failed"));

        var notified = new List<string>();
        await svc.NotifyAdminOnJoinAsync(42,
            check: () => Task.FromResult(Result()),
            notify: (_, l) => notified.Add(l));
        Assert.Equal(new[] { "9.9.9" }, notified);
    }

    [Fact]
    public async Task NotifyAdmin_DifferentAdminsAreTrackedSeparately()
    {
        var (svc, _) = Create();
        var notified = new List<string>();
        foreach (ulong id in new ulong[] { 1, 2, 1 })
            await svc.NotifyAdminOnJoinAsync(id,
                check: () => Task.FromResult(Result()),
                notify: (_, l) => notified.Add(l));
        Assert.Equal(2, notified.Count);
    }

    // --- Manual check ---

    [Fact]
    public void ManualCheckChat_WordingAndColorsPerOutcome()
    {
        Assert.Equal(
            $" {ChatColors.Red}[WCS2] Update available! Current WCS2 Version: 3.6.11, New Version: 9.9.9 (use !wcsadmin to update)",
            UpdateService.ManualCheckChat(Result()));
        Assert.Equal($" {ChatColors.Green}[WCS2]{ChatColors.Default} up to date",
            UpdateService.ManualCheckChat(Result(update: false, latest: "3.6.11", status: "up to date")));
        Assert.Equal($" {ChatColors.LightRed}[WCS2]{ChatColors.Default} boom",
            UpdateService.ManualCheckChat(Result(success: false, update: false, latest: null, status: "boom")));
        // Update flag without a version must not claim an update.
        Assert.Contains("status", UpdateService.ManualCheckChat(Result(latest: null)));
    }

    [Fact]
    public async Task ManualCheck_HoldsIsCheckingAndNotifiesResult()
    {
        var (svc, log) = Create();
        var gate = new TaskCompletionSource<UpdateCheckResult>();
        UpdateCheckResult? notified = null;
        svc.BeginManualCheck();
        var run = svc.ManualCheckAsync(slot: 1, steamId: 42,
            check: () => gate.Task, notify: r => notified = r);
        Assert.True(svc.IsChecking);
        gate.SetResult(Result(status: "done"));
        await run;
        Assert.False(svc.IsChecking);
        Assert.Equal("done", notified!.StatusMessage);
        Assert.True(log.Contains("Update check: done"));
    }

    [Fact]
    public async Task ManualCheck_FailureReportsToRequesterAndReleasesIsChecking()
    {
        // Console notification would call the native Server.PrintToConsole;
        // drop the marshaled callback and assert the logged error instead.
        var (svc, log) = Create(marshal: _ => { });
        svc.BeginManualCheck();
        await svc.ManualCheckAsync(slot: null, steamId: 0,
            check: () => throw new InvalidOperationException("dns exploded"),
            notify: _ => Assert.Fail("must not notify a result"));
        Assert.False(svc.IsChecking);
        Assert.True(log.Contains("Manual update check encountered an unexpected error"));
        // NotifyRequester logs the error for the console requester.
        Assert.True(log.Contains("Update check failed: dns exploded"));
    }

    // --- Requester identity guard ---

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(true, true, true, true)]   // bot
    [InlineData(true, true, false, false)] // slot taken over by another SteamID
    public void RequesterChat_GoneBotOrTakenOverSlotGetsNothing(
        bool present, bool valid, bool bot, bool matches)
        => Assert.Null(UpdateService.RequesterChat(present, valid, bot, matches, "hi", isError: false));

    [Fact]
    public void RequesterChat_ColorsBySeverity()
    {
        Assert.Equal($" {ChatColors.Green}[WCS2]{ChatColors.Default} progress",
            UpdateService.RequesterChat(true, true, false, true, "progress", isError: false));
        Assert.Equal($" {ChatColors.LightRed}[WCS2]{ChatColors.Default} failed",
            UpdateService.RequesterChat(true, true, false, true, "failed", isError: true));
    }

    // --- Hostile archives ---

    private string MakeZip(Action<ZipArchive> fill)
    {
        string path = Path.Combine(_root, Guid.NewGuid() + ".zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            fill(zip);
        return path;
    }

    private static void Add(ZipArchive zip, string name, string content = "x")
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    private (int Count, string? Error, string ExtractDir) Extract(string zipPath)
    {
        string dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        int count = UpdateService.ExtractAndValidateArchive(
            zipPath, dir, NullLogger.Instance, out string? error);
        return (count, error, dir);
    }

    [Fact]
    public void Archive_RootedEntryRefused()
    {
        string zip = MakeZip(z => Add(z, "/WCS2.dll", "dll"));
        var (count, error, _) = Extract(zip);
        Assert.Equal(0, count);
        Assert.Contains("rooted", error);
    }

    [Theory]
    [InlineData("WCS2/../../evil.txt")]
    [InlineData("WCS2/sub/../../../evil.txt")]
    [InlineData("WCS2\\..\\..\\evil.txt")]
    [InlineData("WCS2/./file.txt")]
    public void Archive_TraversalEntryRefused(string entry)
    {
        string zip = MakeZip(z =>
        {
            Add(z, "WCS2/WCS2.dll", "dll");
            Add(z, entry, "evil");
        });
        var (count, error, dir) = Extract(zip);
        Assert.Equal(0, count);
        Assert.Contains("traversal", error);
        Assert.False(File.Exists(Path.Combine(_root, "evil.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "WCS2.dll"))); // extracted before the refusal
    }

    [Fact]
    public void Archive_TooManyEntriesRefused()
    {
        string zip = MakeZip(z =>
        {
            Add(z, "WCS2/WCS2.dll", "dll");
            for (int i = 0; i < 500; i++)
                Add(z, $"WCS2/file{i}.txt");
        });
        var (count, error, _) = Extract(zip);
        Assert.Equal(0, count);
        Assert.Contains("entry count", error);
    }

    [Fact]
    public void Archive_OversizedUncompressedEntryRefused()
    {
        string zip = MakeZip(z =>
        {
            Add(z, "WCS2/WCS2.dll", "dll");
            var entry = z.CreateEntry("WCS2/big.bin", CompressionLevel.Optimal);
            using var stream = entry.Open();
            var chunk = new byte[1024 * 1024];
            for (int i = 0; i < 151; i++)
                stream.Write(chunk); // 151 MiB of zeros, tiny on disk
        });
        var (count, error, _) = Extract(zip);
        Assert.Equal(0, count);
        Assert.Contains("uncompressed size", error);
    }

    [Fact]
    public void Archive_ProtectedAndForeignEntriesSkippedBackslashPathsNormalized()
    {
        string zip = MakeZip(z =>
        {
            Add(z, "WCS2/WCS2.dll", "dll");
            Add(z, "WCS2/configs/wcs.json", "evil config");
            Add(z, "WCS2/data/stats.db", "evil data");
            Add(z, "WCS2/.update_tmp/x.txt", "evil tmp");
            Add(z, "WCS2/lib/__pycache__/a.pyc", "cache");
            Add(z, "WCS2/lib/b.pyc", "cache");
            Add(z, "README.md", "foreign");
            Add(z, "WCS2/sub\\win.txt", "windows path");
            Add(z, "WCS2/emptydir/", "");
        });
        var (count, error, dir) = Extract(zip);
        Assert.Null(error);
        Assert.Equal(2, count); // dll + normalized windows path only
        Assert.False(Directory.Exists(Path.Combine(dir, "configs")));
        Assert.False(Directory.Exists(Path.Combine(dir, "data")));
        Assert.Equal("windows path", File.ReadAllText(Path.Combine(dir, "sub", "win.txt")));
    }

    [Fact]
    public void Archive_EmptyOrDllLessRefused()
    {
        var (count, error, _) = Extract(MakeZip(z => Add(z, "WCS2/readme.txt")));
        Assert.Equal(0, count);
        Assert.Contains("WCS2.dll", error);
    }

    // --- Atomic install failures ---

    private string Write(string relative, string content)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Rollback_DestinationIsDirectoryRestoresPreviousFiles()
    {
        string existing = Write("dest/dep.dll", "old-dep");
        string destDir = Path.Combine(_root, "dest", "WCS2.dll");
        Directory.CreateDirectory(destDir); // a directory where the dll belongs
        Assert.ThrowsAny<IOException>(() => UpdateService.ApplyFilesWithRollback(new[]
        {
            (Write("src/dep.dll", "new-dep"), existing),
            (Write("src/WCS2.dll", "new-main"), destDir),
        }));
        Assert.Equal("old-dep", File.ReadAllText(existing));
        Assert.True(Directory.Exists(destDir));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "dest"), "*.tmp"));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "dest"), "*.bak"));
    }

    [Fact]
    public void AtomicInstall_PdbFailureLeavesLiveDllUntouched()
    {
        // Install order is dependencies -> pdb -> dll last; failing at the
        // pdb must roll back dependencies and never touch the live dll.
        string extract = Path.Combine(_root, "extract");
        string module = Path.Combine(_root, "module2");
        Write("extract/dep.dll", "new-dep");
        Write("extract/WCS2.pdb", "new-pdb");
        Write("extract/WCS2.dll", "new-main");
        Write("module2/dep.dll", "old-dep");
        Write("module2/WCS2.dll", "old-main");
        Directory.CreateDirectory(Path.Combine(module, "WCS2.pdb"));

        Assert.ThrowsAny<IOException>(() =>
            UpdateService.ApplyExtractedFilesAtomically(extract, module, null, null));
        Assert.Equal("old-dep", File.ReadAllText(Path.Combine(module, "dep.dll")));
        Assert.Equal("old-main", File.ReadAllText(Path.Combine(module, "WCS2.dll")));
    }

    [Fact]
    public void AtomicInstall_WorkshopAndLegacyChangesInstallWithFiles()
    {
        string extract = Path.Combine(_root, "extract3");
        string module = Path.Combine(_root, "module3");
        Write("extract3/WCS2.dll", "new-main");
        Write("extract3/configs/wcs.json", "protected, must be skipped");
        Write("module3/WCS2.dll", "old-main");
        Write("module3/configs/wcs.json", "live config");

        string workshopDest = Write("game/cfg/multiaddonmanager.cfg", "old workshop");
        var workshop = new WorkshopMigration.Change(
            Write("staging/workshop.cfg", "new workshop"), workshopDest,
            Write("staging/workshop.bak", "old workshop"));
        string legacyDest = Path.Combine(module, "configs", "wcs.json");
        var legacy = new WorkshopMigration.Change(
            Write("staging/legacy.json", "legacy config"), legacyDest,
            Write("staging/legacy.bak", "live config"));

        int count = UpdateService.ApplyExtractedFilesAtomically(extract, module, workshop, legacy);
        Assert.Equal(3, count); // dll + workshop + legacy; protected config skipped
        Assert.Equal("new-main", File.ReadAllText(Path.Combine(module, "WCS2.dll")));
        Assert.Equal("new workshop", File.ReadAllText(workshopDest));
        Assert.Equal("legacy config", File.ReadAllText(legacyDest));
    }

    [Fact]
    public void AtomicInstall_ConfigChangedDuringInstallAbortsAndRollsBack()
    {
        string extract = Path.Combine(_root, "extract4");
        string module = Path.Combine(_root, "module4");
        Write("extract4/dep.dll", "new-dep");
        Write("extract4/WCS2.dll", "new-main");
        Write("module4/dep.dll", "old-dep");
        Write("module4/WCS2.dll", "old-main");

        // The workshop config was edited after staging: CheckUnchanged must
        // abort the whole install instead of overwriting the admin's edit.
        string workshopDest = Write("game2/cfg/multiaddonmanager.cfg", "admin edit");
        var workshop = new WorkshopMigration.Change(
            Write("staging2/workshop.cfg", "new workshop"), workshopDest,
            Write("staging2/workshop.bak", "staged original"));

        var ex = Assert.Throws<IOException>(() =>
            UpdateService.ApplyExtractedFilesAtomically(extract, module, workshop, null));
        Assert.Contains("changed during migration", ex.Message);
        Assert.Equal("admin edit", File.ReadAllText(workshopDest));
        Assert.Equal("old-dep", File.ReadAllText(Path.Combine(module, "dep.dll")));
        Assert.Equal("old-main", File.ReadAllText(Path.Combine(module, "WCS2.dll")));
    }

    // --- Extracted dll identity ---

    [Fact]
    public void DllVersion_ForeignAssemblyRejectedByName()
    {
        string extract = Path.Combine(_root, "extract5");
        Directory.CreateDirectory(extract);
        File.Copy(typeof(UpdateServiceCoreTests).Assembly.Location,
            Path.Combine(extract, "WCS2.dll"));
        Assert.False(UpdateService.TryValidateExtractedDllVersion(
            extract, "3.6.11", out string? error));
        Assert.Contains("not WCS2", error);
    }

    // --- Legacy config staging ---

    private (string Module, string Extracted, string Staging) LegacyDirs(
        string? template, string? current, bool bom = false)
    {
        string module = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        string extracted = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        string staging = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        if (template != null)
        {
            string path = Path.Combine(extracted, "defaults", "configs", "wcs.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, template);
        }
        if (current != null)
        {
            string path = Path.Combine(module, "configs", "wcs.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (bom)
                File.WriteAllBytes(path,
                    System.Text.Encoding.UTF8.Preamble.ToArray()
                        .Concat(System.Text.Encoding.UTF8.GetBytes(current)).ToArray());
            else
                File.WriteAllText(path, current);
        }
        return (module, extracted, staging);
    }

    [Fact]
    public void StageLegacy_MissingTemplateOrCurrentIsNoOp()
    {
        var (m1, e1, s1) = LegacyDirs(template: null, current: """{"telemetry_enabled":false}""");
        Assert.Null(UpdateService.StageLegacyConfig(m1, e1, s1));
        var (m2, e2, s2) = LegacyDirs(template: """{"telemetry":{"enabled":true}}""", current: null);
        Assert.Null(UpdateService.StageLegacyConfig(m2, e2, s2));
    }

    [Fact]
    public void StageLegacy_FlatTemplateOrAlreadyNestedCurrentIsNoOp()
    {
        var (m1, e1, s1) = LegacyDirs(
            template: """{"telemetry_enabled":true}""",
            current: """{"telemetry_enabled":false}""");
        Assert.Null(UpdateService.StageLegacyConfig(m1, e1, s1));

        var (m2, e2, s2) = LegacyDirs(
            template: """{"telemetry":{"enabled":true}}""",
            current: """{"telemetry":{"enabled":false}}""");
        Assert.Null(UpdateService.StageLegacyConfig(m2, e2, s2));
    }

    [Fact]
    public void StageLegacy_ConvertsFlatOptOutAndPreservesBom()
    {
        var (module, extracted, staging) = LegacyDirs(
            template: """{ /* old schema */ "telemetry": { "enabled": true }, }""",
            current: """{"telemetry_enabled": false, "custom": 9}""", bom: true);
        var change = UpdateService.StageLegacyConfig(module, extracted, staging);
        Assert.NotNull(change);
        byte[] staged = File.ReadAllBytes(change!.SrcFile);
        Assert.True(staged.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        string text = System.Text.Encoding.UTF8.GetString(staged.AsSpan(3));
        Assert.Contains("\"telemetry\": { \"enabled\": false }", text);
        Assert.Contains("\"custom\": 9", text);
        // Backup holds the untouched original for rollback/change detection.
        Assert.Equal(File.ReadAllBytes(Path.Combine(module, "configs", "wcs.json")),
            File.ReadAllBytes(change.Backup));
    }

    [Fact]
    public void StageLegacy_LinkedConfigRefused()
    {
        var (module, extracted, staging) = LegacyDirs(
            template: """{"telemetry":{"enabled":true}}""", current: null);
        string target = Write("elsewhere/wcs.json", """{"telemetry_enabled":false}""");
        string link = Path.Combine(module, "configs", "wcs.json");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        File.CreateSymbolicLink(link, target);
        var ex = Assert.Throws<IOException>(() =>
            UpdateService.StageLegacyConfig(module, extracted, staging));
        Assert.Contains("linked", ex.Message);
    }
}
