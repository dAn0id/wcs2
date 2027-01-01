using System.Security.Cryptography;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public sealed class CryomancerModelTests
{
    private const string T = "models/wcs2/cryomancer/cryomancer_t.vmdl";
    private const string Ct = "models/wcs2/cryomancer/cryomancer_ct.vmdl";

    [Fact]
    public void OnlyCryomancerCanUseTheLogicalKeyAndOnlyTeamFilesArePrecached()
    {
        var paths = new List<string>();
        new PlayerModels().RegisterModels(paths.Add, NullLogger.Instance, m => m == PlayerModels.Cryomancer);
        Assert.Equal(new[] { T, Ct }, paths);
        var race = new RaceDefinition { Key = "cryomancer", PlayerModel = PlayerModels.Cryomancer };
        Assert.Equal(PlayerModels.Cryomancer, PlayerModels.Select(race, true, true));
        foreach (var key in new[] { "custom", "human_alliance", "field_medic", "barbarian" })
        {
            race.Key = key;
            Assert.Null(PlayerModels.Select(race, true, true));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void BothTeamProbesRequiredEvenIfOtherModelsAreReady(bool verified, bool both)
    {
        var models = new PlayerModels();
        var log = NullLogger.Instance;
        models.RegisterModels(_ => { }, log, m => verified || m != PlayerModels.Cryomancer);
        models.CheckEngine(path => both || path != Ct, log);
        Assert.True(models.Ready);
        var race = new RaceDefinition { Key = "cryomancer", PlayerModel = PlayerModels.Cryomancer };
        var changes = new List<string>();
        void Spawn(uint pawn, CsTeam team, float time)
        {
            models.BeginSpawn(1, pawn, team, time);
            models.ApplyResolved(1, pawn, team, race, true, "characters/models/t.vmdl", "characters/models/ct.vmdl",
                time + 2, () => "characters/models/agent.vmdl", changes.Add, log);
        }
        Spawn(1, CsTeam.Terrorist, 0);
        Spawn(2, CsTeam.CounterTerrorist, 5);
        Assert.Equal(verified && both ? new[] { T, Ct } : Array.Empty<string>(), changes);
    }

    [Fact]
    public void BothVariantsAndAllDependenciesMustMatch()
    {
        var assets = PlayerModels.CryomancerAssets;
        Assert.Equal(10, assets.Count);
        Assert.Equal(new[] { Ct + "_c", T + "_c" }, assets.Keys.Where(k => k.EndsWith(".vmdl_c")).Order());
        Assert.True(PlayerModels.VerifyEntries(assets, k => (true, 123, assets[k])));
        foreach (var file in assets.Keys)
        {
            Assert.False(PlayerModels.VerifyEntries(assets, k => (k != file, 123, assets[k])));
            Assert.False(PlayerModels.VerifyEntries(assets, k => (true, 123, k == file ? "bad" : assets[k])));
        }
    }

    [Fact]
    public void TeamSwitchRespawnAndFallbackUseOnlyTeamPathsAndStockAgents()
    {
        const string agentT = "characters/models/tm_phoenix/tm_phoenix.vmdl";
        const string agentCt = "characters/models/ctm_sas/ctm_sas.vmdl";
        PlayerModels.ActiveModel? state = null;
        string current = agentT;
        var changes = new List<string>();
        void Apply(uint pawn, CsTeam team, bool ready)
        {
            var target = ready ? PlayerModels.TeamModel(PlayerModels.Cryomancer, team) : null;
            PlayerModels.ApplyCore(state, pawn, team, target, PlayerModels.Cryomancer, agentT, agentCt,
                new ModelChangeWindow(pawn, team, 0), 2, () => current, path => changes.Add(current = path),
                value => state = value, _ => Assert.Fail("Unexpected model rejection"));
        }
        Apply(1, CsTeam.Terrorist, true);
        Apply(1, CsTeam.CounterTerrorist, true);
        Apply(1, CsTeam.CounterTerrorist, false);
        current = agentCt;
        Apply(2, CsTeam.CounterTerrorist, true);
        Apply(2, CsTeam.Terrorist, true);
        Apply(2, CsTeam.Terrorist, false);
        Assert.Equal(new[] { T, Ct, agentCt, Ct, T, agentT }, changes);
        Assert.Null(PlayerModels.TeamModel(PlayerModels.Cryomancer, CsTeam.Spectator));
    }

    [Fact]
    public void CheckAnonymousWorkshopDownloadWhenProvided()
    {
        if (Environment.GetEnvironmentVariable("WCS2_CRYOMANCER_VPK") is not string directory) return;
        string CheckFile(string suffix, string expected)
        {
            string path = Path.Combine(directory, $"3861001356_{suffix}.vpk");
            using var stream = File.OpenRead(path);
            Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream)));
            return path;
        }
        CheckFile("000", "27CC096E49662933875DB91B05C7CF9D3CD8AB53F8A59393CC214A1F10C65204");
        string index = CheckFile("dir", "D4598B6B4297CFDA0BD1283A9EE900E631F6482119576E08BC0AF922EC4F51CC");
        Assert.True(PlayerModels.VerifyPackage(index, PlayerModels.CryomancerAssets));
        foreach (string model in PlayerModels.Models.Keys) Assert.True(PlayerModels.Verify(index, model), model);
    }
}
