using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// PlayerModels decision cores: VPK manifest verification, precache and
// after-start recheck state machine, spawn settling window, and the
// model-swap logic behind Apply (adoption, restore, team switch, error
// model rejection) with recording fakes instead of native pawns.
public sealed class PlayerModelCoreTests
{
    private const string AgentT = "characters/models/tm_phoenix/tm_phoenix.vmdl";
    private const string AgentCt = "characters/models/ctm_sas/ctm_sas.vmdl";
    private static string FatGuyT => PlayerModels.TeamModel(PlayerModels.FatGuy, CsTeam.Terrorist)!;
    private static string FatGuyCt => PlayerModels.TeamModel(PlayerModels.FatGuy, CsTeam.CounterTerrorist)!;

    // --- Manifest verification ---

    [Fact]
    public void VerifyEntries_PerfectPackagePassesAndChecksEveryAsset()
    {
        var assets = PlayerModels.Models[PlayerModels.FatGuy];
        var lookedUp = new List<string>();
        bool ok = PlayerModels.VerifyEntries(assets, name =>
        {
            lookedUp.Add(name);
            return (true, 1024L, assets[name]);
        });
        Assert.True(ok);
        Assert.Equal(assets.Count, lookedUp.Count);
    }

    [Fact]
    public void VerifyEntries_MissingAssetRejectsWholeModelAndStopsEarly()
    {
        var assets = PlayerModels.Models[PlayerModels.FatGuy];
        string missing = assets.Keys.ElementAt(2);
        int lookups = 0;
        bool ok = PlayerModels.VerifyEntries(assets, name =>
        {
            lookups++;
            return name == missing ? (false, 0L, null) : (true, 1024L, assets[name]);
        });
        Assert.False(ok);
        Assert.Equal(3, lookups); // first failure short-circuits the rest
    }

    [Fact]
    public void VerifyEntries_OversizedOrHashMismatchedAssetRejects()
    {
        var assets = PlayerModels.Models[PlayerModels.Undead];
        string first = assets.Keys.First();
        Assert.False(PlayerModels.VerifyEntries(assets, name =>
            name == first
                ? (true, 8L * 1024 * 1024 + 1, assets[name]) // correct hash, still too big
                : (true, 1L, assets[name])));
        Assert.False(PlayerModels.VerifyEntries(assets, name =>
            (true, 1L, name == first ? new string('0', 64) : assets[name])));
        Assert.True(PlayerModels.VerifyEntries(
            new Dictionary<string, string>(), _ => (false, 0L, null)));
    }

    [Fact]
    public void RegisterModels_GarbagePackageWarnsPerModelAndRequestsNothing()
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk");
        File.WriteAllBytes(file, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        try
        {
            var models = new PlayerModels();
            var log = new CapturingHttpLogger();
            var paths = new List<string>();
            models.RegisterModels(file, paths.Add, log);
            Assert.Empty(paths);
            Assert.False(models.Ready);
            Assert.Contains("verifiedModels=0", models.Status);
            Assert.Contains("requested=0", models.Status);
            Assert.Equal(PlayerModels.Models.Count,
                log.Entries.Count(e => e.Message.Contains("Unable to precache")));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void RegisterModels_MissingPackageIsQuiet()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        models.RegisterModels(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk"), _ => { }, log);
        Assert.Empty(log.Entries);
        Assert.Contains("fat_guy=unverified", models.Detail);
    }

    // --- Package path & precache ---

    [Fact]
    public void PackagePathIn_PrefersDirIndexAndFallsBackToSingleFile()
    {
        string bin = HttpTestPlugin.NewTempDir("wcs2-models-");
        try
        {
            string root = Path.Combine(bin, "steamapps", "workshop", "content", "730",
                WorkshopMigration.Item);
            Assert.Equal(Path.Combine(root, WorkshopMigration.Item + ".vpk"),
                PlayerModels.PackagePathIn(bin));
            Directory.CreateDirectory(root);
            File.WriteAllBytes(Path.Combine(root, WorkshopMigration.Item + ".vpk"), new byte[] { 1 });
            Assert.Equal(Path.Combine(root, WorkshopMigration.Item + ".vpk"),
                PlayerModels.PackagePathIn(bin));
            File.WriteAllBytes(Path.Combine(root, WorkshopMigration.Item + "_dir.vpk"), new byte[] { 1 });
            Assert.Equal(Path.Combine(root, WorkshopMigration.Item + "_dir.vpk"),
                PlayerModels.PackagePathIn(bin));
        }
        finally { HttpTestPlugin.DeleteTempDir(bin); }
    }

    [Fact]
    public void Precache_UnmountedResetsStateAndNeverTouchesPackage()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        models.RequestModel(PlayerModels.FatGuy);
        models.CheckEngine(_ => true, log);
        Assert.True(models.Ready);

        bool packageAsked = false;
        models.Precache(_ => Assert.Fail("must not precache"), log, mounted: () => false,
            packagePath: () => { packageAsked = true; return "unused.vpk"; });
        Assert.False(packageAsked);
        Assert.False(models.Ready);
        Assert.Contains("Waiting", models.Advice);
    }

    [Fact]
    public void Precache_PackageFailureKeepsDefaultAgentsWithWarning()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        models.Precache(_ => Assert.Fail("must not precache"), log, mounted: () => true,
            packagePath: () => throw new InvalidOperationException("No CS2 path"));
        Assert.False(models.Ready);
        Assert.True(log.Contains("Custom model unavailable. Keeping default agents."));
    }

    // --- After-start recheck ---

    private sealed class AfterStart
    {
        public readonly PlayerModels Models = new();
        public readonly CapturingHttpLogger Log = new();
        public int Probes;
        public Func<string, bool> ProbeResult = _ => true;
        public Func<string, bool> VerifyResult = _ => false;
        public Action? Background;
        public Action? Marshaled;

        public void Run(bool mounted, bool retry = false, bool report = false) =>
            Models.CheckAfterStart(Log, retry, report, mounted,
                probe: _ => { Probes++; return ProbeResult(_); },
                verify: VerifyResult,
                marshal: cb => Marshaled = cb,
                runAsync: cb => Background = cb);

        public void DrainBackground()
        {
            Background?.Invoke();
            Background = null;
            Marshaled?.Invoke();
            Marshaled = null;
        }

        public void SeedReady()
        {
            Models.RequestModel(PlayerModels.FatGuy);
            Models.CheckEngine(_ => true, Log);
            Assert.True(Models.Ready);
        }
    }

    [Fact]
    public void CheckAfterStart_UnmountedClearsReadyAndWarnsOncePerAdvice()
    {
        var h = new AfterStart();
        h.SeedReady();
        h.Run(mounted: false, report: true);
        Assert.False(h.Models.Ready);
        Assert.Contains("mm_extra_addons", h.Models.Advice);
        int warnings = h.Log.Entries.Count(e => e.Level == LogLevel.Warning);
        Assert.Equal(1, warnings);
        h.Run(mounted: false, report: true);
        Assert.Equal(warnings, h.Log.Entries.Count(e => e.Level == LogLevel.Warning));
    }

    [Fact]
    public void CheckAfterStart_LateDownloadVerifiedInBackgroundThenAllOnDisk()
    {
        var h = new AfterStart { VerifyResult = _ => true };
        h.Run(mounted: true);
        Assert.Contains("verifiedModels=0", h.Models.Status); // nothing before background runs
        h.DrainBackground();
        Assert.Contains($"verifiedModels={PlayerModels.Models.Count}", h.Models.Status);

        int verifyCalls = 0;
        h.VerifyResult = _ => { verifyCalls++; return true; };
        h.Run(mounted: true, report: true);
        Assert.Equal(0, verifyCalls); // all on disk: no re-verification
        Assert.Null(h.Background);
    }

    [Fact]
    public void CheckAfterStart_FoundModelsWarnEvenWithoutReport_NoneFoundStaysQuiet()
    {
        var found = new AfterStart { VerifyResult = m => m == PlayerModels.FatGuy };
        found.Run(mounted: true, report: false);
        found.DrainBackground();
        Assert.Contains("verifiedModels=1", found.Models.Status);
        Assert.True(found.Log.Contains("Custom player models"));

        var none = new AfterStart { VerifyResult = _ => false };
        none.Run(mounted: true, report: false);
        none.DrainBackground();
        Assert.False(none.Log.Contains("Custom player models"));
    }

    [Fact]
    public void CheckAfterStart_VerifyFailureIsDebugLoggedAndOthersStillCount()
    {
        var h = new AfterStart
        {
            VerifyResult = m => m == PlayerModels.FatGuy
                ? throw new InvalidDataException("bad vpk")
                : m == PlayerModels.MetroCop
        };
        h.Run(mounted: true);
        h.DrainBackground();
        Assert.Contains("verifiedModels=1", h.Models.Status);
        Assert.Contains(h.Log.Entries, e =>
            e.Level == LogLevel.Debug && e.Message.Contains("Workshop package unavailable"));
    }

    [Fact]
    public void CheckAfterStart_ResetDuringBackgroundDiscardsLateResults()
    {
        var h = new AfterStart { VerifyResult = _ => true };
        h.Run(mounted: true);
        h.Models.Reset(); // map change while verification was in flight
        h.DrainBackground();
        Assert.Contains("verifiedModels=0", h.Models.Status);
    }

    [Fact]
    public void CheckAfterStart_ProbeRunsOnceUntilRetryOrRemount()
    {
        // Probe keeps failing so the model never becomes ready (ready models
        // are skipped by CheckEngine even on retry).
        var h = new AfterStart { ProbeResult = _ => false };
        h.Models.RequestModel(PlayerModels.FatGuy);
        h.Run(mounted: true);
        Assert.Equal(2, h.Probes); // T + CT variant
        h.DrainBackground();

        h.Run(mounted: true, retry: false);
        Assert.Equal(2, h.Probes);
        h.DrainBackground();

        h.Run(mounted: true, retry: true);
        Assert.Equal(4, h.Probes);
        h.DrainBackground();

        h.Run(mounted: false);
        h.Run(mounted: true, retry: false); // remount forces a fresh engine check
        Assert.Equal(6, h.Probes);
    }

    [Fact]
    public void CheckEngine_FailureDetailDistinguishesTeamAndProbeError()
    {
        var log = new CapturingHttpLogger();
        var models = new PlayerModels();
        models.RequestModel(PlayerModels.FatGuy);
        Assert.Contains("fat_guy=pending", models.Detail);

        models.CheckEngine(p => p.EndsWith("_t.vmdl"), log);
        Assert.Contains("fat_guy=failed:CT", models.Detail);
        models.CheckEngine(p => p.EndsWith("_ct.vmdl"), log);
        Assert.Contains("fat_guy=failed:T", models.Detail);
        models.CheckEngine(_ => false, log);
        Assert.Contains("fat_guy=failed:T+CT", models.Detail);
        models.CheckEngine(_ => throw new InvalidOperationException("no entity"), log);
        Assert.Contains("fat_guy=failed:probe error", models.Detail);
        Assert.True(log.Contains("Unable to test"));
        Assert.False(models.Ready);
    }

    // --- Settling window ---

    [Fact]
    public void SettledWindow_FirstSightAndTeamOrPawnChangeRestartDelay()
    {
        var models = new PlayerModels();
        Assert.Null(models.SettledWindow(1, 10, CsTeam.Terrorist, now: 100f));
        Assert.Null(models.SettledWindow(1, 10, CsTeam.Terrorist, now: 100.5f));
        Assert.NotNull(models.SettledWindow(1, 10, CsTeam.Terrorist, now: 101f));
        // Team change on the same pawn restarts the settling period.
        Assert.Null(models.SettledWindow(1, 10, CsTeam.CounterTerrorist, now: 105f));
        Assert.NotNull(models.SettledWindow(1, 10, CsTeam.CounterTerrorist, now: 106f));
        // A new pawn handle (respawn) does the same.
        Assert.Null(models.SettledWindow(1, 11, CsTeam.CounterTerrorist, now: 110f));
        models.Forget(1);
        Assert.Null(models.SettledWindow(1, 11, CsTeam.CounterTerrorist, now: 120f));
        Assert.False(models.NeedsUpdate);
    }

    // --- Apply core ---

    private sealed class ApplyFake
    {
        public readonly List<string> Set = new();
        public readonly List<PlayerModels.ActiveModel?> Persisted = new();
        public readonly List<string> Rejected = new();
        public string? Current = AgentT;
        public bool CurrentRead;
        public ModelChangeWindow Window = new(10, CsTeam.Terrorist, start: 0f);
        public float Now = 10f;

        public void Run(PlayerModels.ActiveModel? saved, string? target,
            CsTeam team = CsTeam.Terrorist, uint pawn = 10, string? baseModel = null) =>
            PlayerModels.ApplyCore(saved, pawn, team, target,
                baseModel ?? PlayerModels.FatGuy, AgentT, AgentCt, Window, Now,
                readCurrent: () => { CurrentRead = true; return Current; },
                setModel: Set.Add,
                persist: Persisted.Add,
                reject: Rejected.Add);

        public PlayerModels.ActiveModel Tracked(string applied = null!, CsTeam team = CsTeam.Terrorist)
            => new(10, team, AgentT, applied ?? FatGuyT, PlayerModels.FatGuy);
    }

    [Fact]
    public void Apply_UntrackedWithoutTargetNeverReadsCurrentModel()
    {
        var fake = new ApplyFake();
        fake.Run(saved: null, target: null);
        Assert.False(fake.CurrentRead);
        Assert.Empty(fake.Set);
        Assert.Empty(fake.Persisted);
    }

    [Fact]
    public void Apply_UntrackedAdoptsCustomModelOverDefaultAgent()
    {
        var fake = new ApplyFake();
        fake.Run(saved: null, target: FatGuyT);
        Assert.Equal(new[] { FatGuyT }, fake.Set);
        var active = Assert.Single(fake.Persisted);
        Assert.Equal(new PlayerModels.ActiveModel(10, CsTeam.Terrorist, AgentT, FatGuyT,
            PlayerModels.FatGuy), active);
    }

    [Theory]
    [InlineData("models/wcs2/fat_guy/fat_guy.vmdl")] // another custom base model
    [InlineData("models/props/barrel.vmdl")]          // not an agent model at all
    [InlineData("models/error.vmdl")]
    [InlineData("")]
    [InlineData(null)]
    public void Apply_UntrackedNeverAdoptsOverForeignOrMissingModel(string? current)
    {
        var fake = new ApplyFake { Current = current };
        fake.Run(saved: null, target: FatGuyT);
        Assert.Empty(fake.Set);
        Assert.Empty(fake.Persisted);
        Assert.Empty(fake.Rejected);
    }

    [Fact]
    public void Apply_TrackedWithoutTargetRestoresOriginalAndUntracks()
    {
        var fake = new ApplyFake { Current = FatGuyT };
        fake.Run(fake.Tracked(), target: null);
        Assert.Equal(new[] { AgentT }, fake.Set);
        Assert.Equal(new PlayerModels.ActiveModel?[] { null }, fake.Persisted);
    }

    [Fact]
    public void Apply_TrackedAlreadyOnTargetDoesNothing()
    {
        var fake = new ApplyFake { Current = FatGuyT };
        fake.Run(fake.Tracked(), target: FatGuyT);
        Assert.Empty(fake.Set);
        Assert.Empty(fake.Persisted);
    }

    [Fact]
    public void Apply_TrackedSwitchesTargetKeepingOriginal()
    {
        var fake = new ApplyFake { Current = FatGuyT };
        string pyroT = PlayerModels.TeamModel(PlayerModels.Pyromancer, CsTeam.Terrorist)!;
        fake.Run(fake.Tracked(), target: pyroT, baseModel: PlayerModels.Pyromancer);
        Assert.Equal(new[] { pyroT }, fake.Set);
        var active = Assert.Single(fake.Persisted);
        Assert.Equal(AgentT, active!.Value.Original);
        Assert.Equal(pyroT, active.Value.Applied);
        Assert.Equal(PlayerModels.Pyromancer, active.Value.BaseModel);
    }

    [Fact]
    public void Apply_ErrorModelRejectsBaseAndRestoresOriginal()
    {
        var fake = new ApplyFake { Current = "models/error.vmdl" };
        fake.Run(fake.Tracked(), target: FatGuyT);
        Assert.Equal(new[] { PlayerModels.FatGuy }, fake.Rejected);
        Assert.Equal(new[] { AgentT }, fake.Set);
        Assert.Equal(new PlayerModels.ActiveModel?[] { null }, fake.Persisted);
    }

    [Fact]
    public void Apply_TeamSwitchUpdatesOriginalToNewTeamDefault()
    {
        var fake = new ApplyFake { Current = FatGuyT };
        fake.Window = new ModelChangeWindow(10, CsTeam.CounterTerrorist, start: 0f);
        fake.Run(fake.Tracked(), target: FatGuyCt, team: CsTeam.CounterTerrorist);
        Assert.Equal(new[] { FatGuyCt }, fake.Set);
        Assert.Equal(2, fake.Persisted.Count);
        // First persist: team/original updated while still on the T variant.
        Assert.Equal(CsTeam.CounterTerrorist, fake.Persisted[0]!.Value.Team);
        Assert.Equal(AgentCt, fake.Persisted[0]!.Value.Original);
        Assert.Equal(FatGuyT, fake.Persisted[0]!.Value.Applied);
        // Second persist: CT variant applied, CT default kept as original.
        Assert.Equal(FatGuyCt, fake.Persisted[1]!.Value.Applied);
        Assert.Equal(AgentCt, fake.Persisted[1]!.Value.Original);
    }

    [Fact]
    public void Apply_TeamSwitchWithErrorModelRestoresNewTeamDefault()
    {
        var fake = new ApplyFake { Current = "models/error.vmdl" };
        fake.Window = new ModelChangeWindow(10, CsTeam.CounterTerrorist, start: 0f);
        fake.Run(fake.Tracked(), target: FatGuyCt, team: CsTeam.CounterTerrorist);
        Assert.Equal(new[] { PlayerModels.FatGuy }, fake.Rejected);
        Assert.Equal(new[] { AgentCt }, fake.Set);
        Assert.Null(fake.Persisted[^1]);
    }

    [Fact]
    public void Apply_PawnMismatchDropsTrackingAndAdoptsFresh()
    {
        var fake = new ApplyFake { Current = AgentT };
        fake.Run(fake.Tracked(), target: FatGuyT, pawn: 11);
        Assert.Equal(new[] { FatGuyT }, fake.Set);
        Assert.Equal(2, fake.Persisted.Count);
        Assert.Null(fake.Persisted[0]);
        Assert.Equal(11u, fake.Persisted[1]!.Value.Pawn);
    }

    [Fact]
    public void Apply_ExternallyResetModelIsAdoptedAsNewOriginal()
    {
        // Engine reset the pawn to a default agent while we still tracked a
        // custom model: tracking is dropped and the visible agent becomes
        // the original to restore later.
        var fake = new ApplyFake { Current = AgentCt };
        fake.Run(fake.Tracked(), target: FatGuyT);
        Assert.Equal(new[] { FatGuyT }, fake.Set);
        Assert.Null(fake.Persisted[0]);
        Assert.Equal(AgentCt, fake.Persisted[1]!.Value.Original);
    }

    [Fact]
    public void Apply_ExternallyResetWithoutTargetJustUntracks()
    {
        var fake = new ApplyFake { Current = AgentCt };
        fake.Run(fake.Tracked(), target: null);
        Assert.Empty(fake.Set);
        Assert.Equal(new PlayerModels.ActiveModel?[] { null }, fake.Persisted);
    }

    [Fact]
    public void Apply_WindowDedupeBlocksRepeatedChangeToSameTarget()
    {
        var fake = new ApplyFake { Current = FatGuyT };
        string pyroT = PlayerModels.TeamModel(PlayerModels.Pyromancer, CsTeam.Terrorist)!;
        // The window already issued a change to pyroT this spawn.
        Assert.True(fake.Window.TryChange(AgentT, pyroT, fake.Now));
        fake.Run(fake.Tracked(), target: pyroT, baseModel: PlayerModels.Pyromancer);
        Assert.Empty(fake.Set);
        Assert.Empty(fake.Persisted); // tracking stays on the old model
    }

    [Fact]
    public void Apply_ClearingTargetAllowsReapplyingSameModelLater()
    {
        var fake = new ApplyFake { Current = AgentT };
        fake.Run(saved: null, target: FatGuyT);
        Assert.Equal(new[] { FatGuyT }, fake.Set);

        // Race disabled: restore original (also clears the window target).
        fake.Current = FatGuyT;
        fake.Run(fake.Tracked(), target: null);
        Assert.Equal(new[] { FatGuyT, AgentT }, fake.Set);

        // Race re-enabled in the same spawn: the same target applies again
        // instead of being swallowed by the window dedupe.
        fake.Current = AgentT;
        fake.Run(saved: null, target: FatGuyT);
        Assert.Equal(new[] { FatGuyT, AgentT, FatGuyT }, fake.Set);
    }

    [Fact]
    public void Apply_UnsettledWindowBlocksChange()
    {
        var fake = new ApplyFake
        {
            Window = new ModelChangeWindow(10, CsTeam.Terrorist, start: 9.5f),
            Now = 10f
        };
        fake.Run(saved: null, target: FatGuyT);
        Assert.Empty(fake.Set);
        Assert.Empty(fake.Persisted);
    }
}
