using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

// WCS-4 hardening: rested-XP pool cap (M2), timer identity (M5), write-queue coalescing (M7).
// M6 (snapshot iteration) is covered by build + code review; it needs a live CS2 runtime.
public sealed class HardeningWcs4Tests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private string CreateTempDbPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"wcs2-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return Path.Combine(dir, "wcs2.sqlite");
    }

    // --- M2: rested-XP pool cap ---

    [Theory]
    [InlineData(0, 1, 5000, 1)]          // normal accrual below cap
    [InlineData(4999, 1, 5000, 5000)]    // reaches cap exactly
    [InlineData(4990, 100, 5000, 5000)]  // offline accrual stops at cap
    [InlineData(5000, 1, 5000, 5000)]    // at cap: unchanged (caller must not mark dirty)
    [InlineData(6000, 1, 5000, 6000)]    // above cap (lowered later): never reduced
    [InlineData(100, 50, 0, 150)]        // cap 0 = unlimited
    [InlineData(100, 0, 5000, 100)]      // no gain: unchanged
    public void ApplyRestedXpAccrual_StopsAtCapWithoutReducing(int pool, int gained, int cap, int expected)
        => Assert.Equal(expected, ProgressionService.ApplyRestedXpAccrual(pool, gained, cap));

    [Fact]
    public void WcsConfig_RestedXpPoolCap_DefaultsAndSanitizes()
    {
        Assert.Equal(5000, new WcsConfig().RestedXpPoolCap);

        var cfg = new WcsConfig { RestedXpPoolCap = -10 };
        cfg.ValidateAndSanitize();
        Assert.Equal(0, cfg.RestedXpPoolCap); // negative becomes "unlimited", never a negative cap
    }

    // --- M5: timer owner identity ---

    [Theory]
    [InlineData(111UL, false, 111UL, false, true)]   // same human
    [InlineData(111UL, false, 222UL, false, false)]  // slot reused by another human
    [InlineData(111UL, false, 0UL, true, false)]     // human slot reused by a bot
    [InlineData(0UL, true, 111UL, false, false)]     // bot slot reused by a human
    [InlineData(0UL, true, 0UL, true, true)]         // bot (guarded further by state generation)
    public void IsSamePlayerIdentity_MatchesSlotOwner(ulong captured, bool capturedBot, ulong live, bool liveBot, bool expected)
        => Assert.Equal(expected, PlayerStateManager.IsSamePlayerIdentity(captured, capturedBot, live, liveBot));

    // --- M7: pending-save merge rules ---

    private static PlayerRecord Profile(ulong steamId, string name, int bank = 0)
        => new() { SteamId = steamId, Name = name, BankLevel = bank };

    private static RaceRecord Race(ulong steamId, string key, int level)
        => new() { SteamId = steamId, RaceKey = key, Level = level };

    private static SkillRecord Skill(ulong steamId, string race, string skill, int level)
        => new() { SteamId = steamId, RaceKey = race, SkillKey = skill, Level = level };

    [Fact]
    public void MergeIntoPending_UnionsDirtyRacesAndLatestProfileWins()
    {
        const ulong sid = 76561198000000201UL;
        var pending = new SqliteWcsRepository.PendingPlayerSave { Player = Profile(sid, "Old", bank: 1) };
        pending.Races.Add(Race(sid, "undead_scourge", 5));
        pending.Skills.Add(Skill(sid, "undead_scourge", "vampiric_aura", 3));

        // Second save only carries a different dirty race: the first race must survive.
        SqliteWcsRepository.MergeIntoPending(
            pending,
            Profile(sid, "New", bank: 7),
            new[] { Race(sid, "human_alliance", 2) },
            new[] { Skill(sid, "human_alliance", "invisibility", 1) },
            incomingWins: true);

        Assert.Equal("New", pending.Player.Name);
        Assert.Equal(7, pending.Player.BankLevel);
        Assert.Equal(2, pending.Races.Count);
        Assert.Contains(pending.Races, r => r.RaceKey == "undead_scourge" && r.Level == 5);
        Assert.Contains(pending.Races, r => r.RaceKey == "human_alliance" && r.Level == 2);
        Assert.Equal(2, pending.Skills.Count);
    }

    [Fact]
    public void MergeIntoPending_ReplacedRaceSkillSetIsWholesale_IncludingReset()
    {
        const ulong sid = 76561198000000202UL;
        var pending = new SqliteWcsRepository.PendingPlayerSave { Player = Profile(sid, "P") };
        pending.Races.Add(Race(sid, "orcish_horde", 10));
        pending.Skills.Add(Skill(sid, "orcish_horde", "critical_strike", 5));
        pending.Skills.Add(Skill(sid, "orcish_horde", "rebirth", 2));

        // Skill reset: same race (different casing) with an empty skill set.
        SqliteWcsRepository.MergeIntoPending(
            pending,
            Profile(sid, "P"),
            new[] { Race(sid, "Orcish_Horde", 10) },
            Array.Empty<SkillRecord>(),
            incomingWins: true);

        Assert.Single(pending.Races);
        Assert.Empty(pending.Skills);
    }

    [Fact]
    public void MergeIntoPending_RecoveryMergesUnderNewerSave()
    {
        const ulong sid = 76561198000000203UL;
        var pending = new SqliteWcsRepository.PendingPlayerSave { Player = Profile(sid, "Newer", bank: 9) };
        pending.Races.Add(Race(sid, "undead_scourge", 8));
        pending.Skills.Add(Skill(sid, "undead_scourge", "vampiric_aura", 4));

        // Stale recovery snapshot: must not overwrite the newer profile/race, but races the
        // newer save does not touch are still contributed.
        SqliteWcsRepository.MergeIntoPending(
            pending,
            Profile(sid, "Stale", bank: 1),
            new[] { Race(sid, "undead_scourge", 3), Race(sid, "blood_mage", 6) },
            new[]
            {
                Skill(sid, "undead_scourge", "vampiric_aura", 1),
                Skill(sid, "blood_mage", "phoenix", 2),
            },
            incomingWins: false);

        Assert.Equal("Newer", pending.Player.Name);
        Assert.Equal(9, pending.Player.BankLevel);
        Assert.Contains(pending.Races, r => r.RaceKey == "undead_scourge" && r.Level == 8);
        Assert.Contains(pending.Races, r => r.RaceKey == "blood_mage" && r.Level == 6);
        Assert.Contains(pending.Skills, s => s.SkillKey == "vampiric_aura" && s.Level == 4);
        Assert.Contains(pending.Skills, s => s.SkillKey == "phoenix" && s.Level == 2);
    }

    // --- M7: end-to-end through the real queue ---

    [Fact]
    public async Task EnqueueSavePlayer_TwoIncrementalSaves_BothRacesPersist()
    {
        using var repo = new SqliteWcsRepository(CreateTempDbPath(), NullLogger.Instance);
        await repo.InitializeAsync();

        const ulong sid = 76561198000000204UL;
        Assert.True(repo.EnqueueSavePlayer(
            Profile(sid, "Coalesce", bank: 1),
            new[] { Race(sid, "undead_scourge", 5) },
            new[] { Skill(sid, "undead_scourge", "vampiric_aura", 3) }));
        Assert.True(repo.EnqueueSavePlayer(
            Profile(sid, "Coalesce", bank: 2),
            new[] { Race(sid, "human_alliance", 2) },
            new[] { Skill(sid, "human_alliance", "invisibility", 1) }));

        await repo.FlushAsync();
        var loaded = await repo.LoadPlayerAsync(sid);

        Assert.NotNull(loaded.Player);
        Assert.Equal(2, loaded.Player!.BankLevel);
        Assert.Equal(2, loaded.Races.Count);
        Assert.Equal(2, loaded.Skills.Count);
    }

    [Fact]
    public async Task EnqueueRaceStats_MultipleFlushes_SumExactly()
    {
        using var repo = new SqliteWcsRepository(CreateTempDbPath(), NullLogger.Instance);
        await repo.InitializeAsync();

        for (int i = 0; i < 5; i++)
        {
            Assert.True(repo.EnqueueRaceStats(new[]
            {
                new RaceStatsRecord { RaceKey = "undead_scourge", Picks = 1, Kills = 2, Deaths = 1 },
            }));
        }
        await repo.FlushAsync();

        var stats = await repo.GetRaceStatsAsync();
        var row = Assert.Single(stats);
        Assert.Equal(5, row.Picks);
        Assert.Equal(10, row.Kills);
        Assert.Equal(5, row.Deaths);
    }
}
