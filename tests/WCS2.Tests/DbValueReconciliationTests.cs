using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Audit M11: persisted values are reconciled against sanity bounds
/// and current race/config caps on load, save and RestoreProfile.
/// Split out of PR #116 (DataSafetyAuditTests).
/// </summary>
public sealed class DbValueReconciliationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wcs2-split-" + Guid.NewGuid().ToString("N"));

    public DbValueReconciliationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort temp cleanup */ }
    }

    private string DbPath(string name = "wcs2.sqlite") => Path.Combine(_root, name);

    private string ConfigDir()
    {
        string dir = Path.Combine(_root, "configs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task SaveAndLoad_ClampNegativeAndExplodedValues()
    {
        string dbPath = DbPath();
        const ulong sid = 76561198000000013UL;
        using var repo = new SqliteWcsRepository(dbPath, NullLogger.Instance);
        await repo.InitializeAsync();

        Assert.True(repo.EnqueueSavePlayer(
            new PlayerRecord
            {
                SteamId = sid, Name = "Clamp", CurrentRace = "undead_scourge",
                BankLevel = -50, RestedXp = int.MaxValue, TotalLevel = -1,
                EffectQuality = 99, KillRecapSeconds = 12345, SkillSoundVolume = 500,
            },
            new[]
            {
                new RaceRecord
                {
                    SteamId = sid, RaceKey = "undead_scourge", Xp = -10, Level = int.MaxValue,
                    Unused = -3, Prestige = -1, PrestigeLevels = int.MaxValue,
                },
            },
            new[] { new SkillRecord { SteamId = sid, RaceKey = "undead_scourge", SkillKey = "aura", Level = -2 } }));
        Assert.True(await repo.FlushAsync());

        var data = await repo.LoadPlayerAsync(sid);
        Assert.Equal(0, data.Player!.BankLevel);
        Assert.Equal(SqliteWcsRepository.MaxSaneProgressionValue, data.Player.RestedXp);
        Assert.Equal(0, data.Player.TotalLevel);
        Assert.Equal(3, data.Player.EffectQuality);
        Assert.Equal(7, data.Player.KillRecapSeconds);
        Assert.Equal(100, data.Player.SkillSoundVolume);
        var race = Assert.Single(data.Races);
        Assert.Equal(0, race.Xp);
        Assert.Equal(SqliteWcsRepository.MaxSaneProgressionValue, race.Level);
        Assert.Equal(0, race.Unused);
        Assert.Equal(0, race.Prestige);
        Assert.Empty(data.Skills); // level <= 0 rows are not persisted
    }


    [Fact]
    public void RestoreProfile_ReconcilesToRaceAndConfigCaps()
    {
        string dir = ConfigDir();
        string racesDir = Path.Combine(dir, "races");
        Directory.CreateDirectory(racesDir);
        File.WriteAllText(Path.Combine(racesDir, "capped.json"), """
            {"key":"capped","name":"Capped","max_level":10,"skills":[
              {"key":"aura","name":"Aura","max_level":4,"required_level":0},
              {"key":"bolt","name":"Bolt","max_level":6,"required_level":0}]}
            """);
        File.WriteAllText(Path.Combine(dir, "items.json"), "[]");
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(dir);
        Assert.NotNull(registry.GetRace("capped"));

        var config = new WcsConfig
        {
            DefaultRace = "capped",
            PrestigeMax = 5,
            RestedXpPoolCap = 100,
            MasteryKillThresholds = new List<int> { 10, 20 },
            MasteryBankRewards = new List<int> { 1, 2 },
        };
        var service = new ProgressionService(null!, config, registry, null!, null!, NullLogger.Instance);
        var session = new PlayerSession { SteamId = 4242 };
        var data = new LoadedPlayerData
        {
            Player = new PlayerRecord
            {
                CurrentRace = "capped", BankLevel = -5, RestedXp = 99999,
                EffectQuality = 42, KillRecapSeconds = 999,
            },
            Races = new List<RaceRecord>
            {
                new()
                {
                    RaceKey = "capped", Xp = -1, Level = 500, Unused = -2,
                    Prestige = 99, PrestigeLevels = -1, MasteryKills = -1, MasteryTier = 99,
                },
                // Unknown race: values preserved (generic bounds only).
                new() { RaceKey = "removed_race", Level = 500, Prestige = 99 },
            },
            Skills = new List<SkillRecord>
            {
                new() { RaceKey = "capped", SkillKey = "aura", Level = 99 },
                new() { RaceKey = "capped", SkillKey = "bolt", Level = -1 },
            },
        };

        service.RestoreProfile(session, data, now: 2000);

        Assert.Equal(0, session.BankLevel);
        Assert.Equal(100, session.RestedXp);
        Assert.Equal(3, session.EffectQuality);
        Assert.Equal(7, session.KillRecapSeconds);
        var prog = session.CurrentProgress;
        Assert.Equal(10, prog.Level);
        Assert.Equal(0, prog.Xp);
        Assert.Equal(0, prog.Unused);
        Assert.Equal(5, prog.Prestige);
        Assert.Equal(0, prog.PrestigeLevels);
        Assert.Equal(0, prog.MasteryKills);
        Assert.Equal(2, prog.MasteryTier);
        Assert.Equal(4, session.GetSkillLevel("aura"));
        Assert.Equal(0, prog.Skills["bolt"]);
        var removed = session.GetOrPeekRaceProgress("removed_race");
        Assert.Equal(500, removed.Level); // race cap unknown: preserved
        Assert.Equal(5, removed.Prestige); // prestige_max is a global cap
        // Corrected values are marked for saving.
        Assert.True(session.IsDirty);
        Assert.Contains(session.ToDbRecords(dirtyRacesOnly: true).Races,
            r => r.RaceKey == "capped" && r.Level == 10);
    }


}
