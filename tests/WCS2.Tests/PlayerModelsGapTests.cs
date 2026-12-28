using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using ValvePak;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// PlayerModels paths behind the native package/probe/pawn: real VPK entry
// verification, precache registration partial failures, probe lifecycle,
// terminal runtime rejection, and the Apply orchestration (settling window,
// ready gate, failure rejection).
public sealed class PlayerModelsGapTests
{
    private const string AgentT = "characters/models/tm_phoenix/tm_phoenix.vmdl";
    private const string AgentCt = "characters/models/ctm_sas/ctm_sas.vmdl";
    private static string FatGuyT => PlayerModels.TeamModel(PlayerModels.FatGuy, CsTeam.Terrorist)!;

    private static string WriteVpk(params (string Path, byte[] Data)[] entries)
    {
        string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vpk");
        using var package = new Package();
        foreach (var (path, data) in entries)
            package.AddFile(path, data, multiChunk: false);
        package.Write(file, repack: false);
        return file;
    }

    [Fact]
    public void Verify_RealPackageMissingOrWrongHashEntryRejects()
    {
        string firstAsset = PlayerModels.Models[PlayerModels.FatGuy].Keys.First();

        string empty = WriteVpk(("models/wcs2/unrelated.vmdl_c", [1, 2, 3]));
        string wrongHash = WriteVpk((firstAsset, [9, 9, 9]));
        try
        {
            Assert.False(PlayerModels.Verify(empty, PlayerModels.FatGuy));
            Assert.False(PlayerModels.Verify(wrongHash, PlayerModels.FatGuy));
            // Unknown model keys reject without touching the package.
            Assert.False(PlayerModels.Verify(wrongHash, "models/wcs2/nope/nope.vmdl"));
        }
        finally
        {
            File.Delete(empty);
            File.Delete(wrongHash);
        }
    }

    [Fact]
    public void Verify_OversizedEntryRejectsBeforeHashing()
    {
        string firstAsset = PlayerModels.Models[PlayerModels.FatGuy].Keys.First();
        string file = WriteVpk((firstAsset, new byte[8 * 1024 * 1024 + 1]));
        try
        {
            Assert.False(PlayerModels.Verify(file, PlayerModels.FatGuy));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void RegisterModels_VerifiedModelsPrecacheBothTeamsFailuresAreIsolated()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        var paths = new List<string>();
        models.RegisterModels(paths.Add, log, model => model switch
        {
            PlayerModels.FatGuy or PlayerModels.Undead => true,
            PlayerModels.MetroCop => throw new InvalidOperationException("corrupt package"),
            _ => false
        });

        Assert.Equal(
            [FatGuyT, PlayerModels.TeamModel(PlayerModels.FatGuy, CsTeam.CounterTerrorist)!,
             PlayerModels.TeamModel(PlayerModels.Undead, CsTeam.Terrorist)!,
             PlayerModels.TeamModel(PlayerModels.Undead, CsTeam.CounterTerrorist)!],
            paths);
        Assert.Contains("requested=2", models.Status);
        Assert.Contains("verifiedModels=2", models.Status);
        Assert.Contains("fat_guy=pending", models.Detail);
        Assert.Contains("metro_cop=unverified", models.Detail);
        Assert.Single(log.Entries, e => e.Message.Contains("Unable to precache"));
        Assert.False(models.Ready); // precache alone never makes a model ready
    }

    [Fact]
    public void RegisterModels_PrecacheFailureKeepsModelOnDiskForNextMap()
    {
        var models = new PlayerModels();
        var log = new CapturingHttpLogger();
        models.RegisterModels(
            _ => throw new InvalidOperationException("manifest full"), log, _ => true);
        Assert.Contains($"verifiedModels={PlayerModels.Models.Count}", models.Status);
        Assert.Contains("requested=0", models.Status);
        Assert.Contains("barbarian=next-map", models.Detail);
        Assert.Equal(PlayerModels.Models.Count,
            log.Entries.Count(e => e.Message.Contains("Unable to precache")));
    }

    private sealed class ProbeFake
    {
        public bool Valid = true;
        public bool DiesOnSpawn;
        public (string?, ulong)? State;
        public int Removed;
        public bool Run(string path = "models/wcs2/x_t.vmdl") =>
            PlayerModels.ExecuteProbe(path,
                create: () => this,
                isValid: p => p.Valid,
                spawn: p => { if (p.DiesOnSpawn) p.Valid = false; },
                readState: p => p.State,
                remove: p => p.Removed++);
    }

    [Fact]
    public void ExecuteProbe_UncreatablePropIsAnError()
    {
        Assert.Throws<InvalidOperationException>(() => PlayerModels.ExecuteProbe<ProbeFake>(
            "models/wcs2/x_t.vmdl", create: () => null, isValid: _ => true,
            spawn: _ => { }, readState: _ => null, remove: _ => { }));
        var invalid = new ProbeFake { Valid = false };
        Assert.Throws<InvalidOperationException>(() => invalid.Run());
        Assert.Equal(0, invalid.Removed);
    }

    [Fact]
    public void ExecuteProbe_DyingDuringSpawnFailsWithoutReadingStateOrRemoving()
    {
        var probe = new ProbeFake { DiesOnSpawn = true };
        Assert.False(probe.Run());
        Assert.Equal(0, probe.Removed); // already gone: finally must not remove again
    }

    [Theory]
    [InlineData("models/wcs2/x_t.vmdl", 123UL, true)]
    [InlineData("MODELS/WCS2/X_T.VMDL", 123UL, true)] // case-insensitive resolve
    [InlineData("models/wcs2/other_t.vmdl", 123UL, false)]
    [InlineData("models/wcs2/x_t.vmdl", 0UL, false)]
    [InlineData(null, 123UL, false)]
    public void ExecuteProbe_ResolvedStateDecidesAndPropIsAlwaysRemoved(
        string? resolved, ulong handle, bool expected)
    {
        var probe = new ProbeFake { State = (resolved, handle) };
        Assert.Equal(expected, probe.Run());
        Assert.Equal(1, probe.Removed);

        var noState = new ProbeFake { State = null };
        Assert.False(noState.Run());
        Assert.Equal(1, noState.Removed);
    }

    [Fact]
    public void ExecuteProbe_SpawnExceptionPropagatesAndStillRemoves()
    {
        var probe = new ProbeFake();
        Assert.Throws<InvalidOperationException>(() => PlayerModels.ExecuteProbe(
            "models/wcs2/x_t.vmdl", create: () => probe, isValid: p => p.Valid,
            spawn: _ => throw new InvalidOperationException("spawn failed"),
            readState: _ => null, remove: p => p.Removed++));
        Assert.Equal(1, probe.Removed);
    }

    private static PlayerModels ReadyModels(CapturingHttpLogger log)
    {
        var models = new PlayerModels();
        models.RequestModel(PlayerModels.FatGuy);
        models.CheckEngine(_ => true, log);
        Assert.True(models.Ready);
        return models;
    }

    [Fact]
    public void Reject_RuntimeErrorIsTerminalAndWarnsOnce()
    {
        var log = new CapturingHttpLogger();
        var models = ReadyModels(log);
        models.Reject(PlayerModels.FatGuy, log);
        Assert.False(models.Ready);
        Assert.Contains("fat_guy=failed:runtime error", models.Detail);
        int warnings = log.Entries.Count(e => e.Level == LogLevel.Warning);
        Assert.True(warnings >= 1);

        models.Reject(PlayerModels.FatGuy, log); // same advice: no repeated warning
        Assert.Equal(warnings, log.Entries.Count(e => e.Level == LogLevel.Warning));

        int probes = 0;
        models.CheckEngine(_ => { probes++; return true; }, log);
        Assert.Equal(0, probes); // runtime-error models are never re-probed
        Assert.False(models.Ready);
    }

    private sealed class ApplyHarness
    {
        public readonly CapturingHttpLogger Log = new();
        public readonly PlayerModels Models;
        public string Current = AgentT;
        public readonly List<string> Set = new();
        public bool ReadThrows, SetThrows;

        public ApplyHarness() => Models = ReadyModels(Log);

        public void Apply(float now, CsTeam team = CsTeam.Terrorist, string raceKey = "fat_guy",
            bool enabled = true, int slot = 1, uint raw = 77) =>
            Models.ApplyResolved(slot, raw, team, new RaceDefinition { Key = raceKey }, enabled,
                AgentT, AgentCt, now,
                readCurrent: () => ReadThrows
                    ? throw new InvalidOperationException("pawn gone") : Current,
                setModel: path =>
                {
                    if (SetThrows) throw new InvalidOperationException("set failed");
                    Set.Add(path);
                    Current = path;
                },
                Log);
    }

    [Fact]
    public void ApplyResolved_SpectatorAndUnsettledSpawnChangeNothing()
    {
        var h = new ApplyHarness();
        h.Apply(now: 10, team: CsTeam.Spectator);
        h.Apply(now: 10);   // first sighting starts the settling window
        h.Apply(now: 10.5f); // still settling
        Assert.Empty(h.Set);
        Assert.Equal(AgentT, h.Current);

        h.Apply(now: 11); // settled: custom model applied exactly once
        Assert.Equal([FatGuyT], h.Set);
        h.Apply(now: 12); // already wearing it
        Assert.Equal([FatGuyT], h.Set);
    }

    [Fact]
    public void ApplyResolved_UnverifiedRaceModelAndDisabledRestore()
    {
        var h = new ApplyHarness();
        // Pyromancer is selectable (some model is ready) but not probe-verified.
        h.Apply(now: 0, raceKey: "pyromancer");
        h.Apply(now: 2, raceKey: "pyromancer");
        Assert.Empty(h.Set);

        h.Apply(now: 3); // fat_guy, window already settled for this pawn/team
        Assert.Equal([FatGuyT], h.Set);

        h.Apply(now: 4, enabled: false); // disabling restores the original agent
        Assert.Equal([FatGuyT, AgentT], h.Set);

        h.Apply(now: 5); // re-enabling reapplies (target was cleared)
        Assert.Equal([FatGuyT, AgentT, FatGuyT], h.Set);
    }

    [Fact]
    public void ApplyResolved_NativeFailureRejectsModelTerminally()
    {
        var h = new ApplyHarness { ReadThrows = true };
        h.Apply(now: 0);
        h.Apply(now: 2); // settled, readCurrent throws
        Assert.Empty(h.Set);
        Assert.False(h.Models.Ready);
        Assert.Contains("fat_guy=failed:runtime error", h.Models.Detail);
        Assert.True(h.Log.Contains("Failed to change player model"));
    }

    [Fact]
    public void ApplyResolved_RestoreFailureWithoutModelRejectsNothing()
    {
        var h = new ApplyHarness();
        h.Apply(now: 0);
        h.Apply(now: 2);
        Assert.Equal([FatGuyT], h.Set);

        h.SetThrows = true;
        h.Apply(now: 3, enabled: false); // restore setModel throws, model is null
        Assert.True(h.Models.Ready);     // nothing rejected
        Assert.DoesNotContain("runtime error", h.Models.Detail);
        Assert.True(h.Log.Contains("Failed to change player model"));
    }
}
