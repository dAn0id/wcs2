using WCS2.Data;
using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public class ProgressionLifecycleTests
{
    private readonly ProgressionService service = new(null!, new WcsConfig
    {
        DefaultRace = "starter", KillXp = 30, KillBotXp = 5, HeadshotXp = 7, KnifeXp = 13,
        BonusXpPerLevelDiff = 3, BonusXpLevelCap = 4
    }, new RaceRegistry(null!), null!, null!, null!);

    [Theory]
    [InlineData(true, "ak47", false, 1, 5, 0)]
    [InlineData(false, "knife", true, 20, 62, 12)]
    [InlineData(false, "weapon_BAYONET", false, 7, 49, 6)]
    [InlineData(true, "deagle", true, 5, 12, 0)]
    public void KillBonuses_RespectBotBaseAndUnderdogCap(bool bot, string weapon, bool headshot,
        int victim, int expected, int bonus)
    {
        var award = service.CalculateKillXp(bot, weapon, headshot, 5, victim);
        Assert.Equal(expected, award.Xp);
        Assert.Equal(bonus, award.LevelBonus);
        Assert.Equal(headshot, award.Parts.Contains("headshot"));
        Assert.Equal(bonus > 0, ProgressionService.KillXpReason(award.Parts, bonus).Contains("level bonus"));
    }

    [Fact]
    public void Reconnect_RestartsPendingLoadOnSlotChangeAndProtectsNewOccupant()
    {
        var loads = new List<PlayerSession>();
        void Load(PlayerSession player)
        {
            player.IsLoadingFromDb = true;
            loads.Add(player);
        }
        service.AttachSession(1, 42, false, "old", false, Load);
        var original = Assert.Single(loads);
        service.AttachSession(1, 42, false, "renamed", false, Load);
        Assert.Single(loads);
        Assert.Equal("renamed", original.PlayerName);
        service.AttachSession(2, 42, false, null, true, Load);
        Assert.Equal(2, loads.Count);
        Assert.Same(original, loads[1]);
        Assert.True(original.SpawnedBeforeDbLoad);
        Assert.Null(service.GetSessionBySlot(1));
        Assert.Same(original, service.GetSessionBySlot(2));
        service.AttachSession(2, 0, true, "bot", true, Load);
        Assert.Equal((1, 1), service.GetSessionCounts());
        service.AttachSession(3, 42, false, "return", false, Load);
        Assert.NotSame(original, loads.Last());
        Assert.Equal((1, 2), service.GetSessionCounts());
        service.OnPlayerDisconnectBySlot(2);
        service.OnPlayerDisconnectBySlot(3);
        Assert.Equal((0, 0), service.GetSessionCounts());
    }

    [Fact]
    public void MapChange_ClearsInventoryAndLocksButKeepsProgress()
    {
        service.AttachSession(7, 0, true, null, true, _ => throw new InvalidOperationException());
        var player = service.GetSessionBySlot(7)!;
        player.AddItemCount("boots", 1);
        player.RecordRoundPurchase("boots");
        player.UltimateBlocked = player.SkillsDisabled = true;
        player.MapSession.RecordXpAward(300, 0);
        player.CurrentProgress.Xp = 70;
        player.BankLevel = 5;
        service.OnMapChange();
        Assert.Equal(0, player.EquippedCount);
        Assert.Equal(0, player.GetRoundPurchaseCount("boots"));
        Assert.False(player.SkillsDisabled || player.UltimateBlocked);
        Assert.Equal(0, player.MapSession.XpGained);
        Assert.Equal(70, player.CurrentProgress.Xp);
        Assert.Equal(5, player.BankLevel);
    }

    [Theory]
    [InlineData(0, 4, 4)]
    [InlineData(3, 4, 2)]
    [InlineData(1, 4, 0)]
    [InlineData(0, 6, 0)]
    [InlineData(0, -1, 0)]
    public void Bank_OnlyDebitsGrantedLevels(int cap, int requested, int expected)
    {
        var player = new PlayerSession { BankLevel = 5 };
        var race = new RaceDefinition { Name = "Test", Key = "test", MaxLevel = cap };
        bool ok = ProgressionService.WithdrawLevels(player, race, requested,
            levels => ProgressionService.ApplyLevels(player, cap, levels), out var message);
        Assert.Equal(expected > 0, ok);
        Assert.Equal(5 - expected, player.BankLevel);
        Assert.Equal(1 + expected, player.RaceLevel);
        Assert.False(string.IsNullOrEmpty(message));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1100, 5)]
    [InlineData(970, 8)]
    [InlineData(1, 9)]
    public void RestoreProfile_ReplacesPlaceholderAndCapsOfflineXp(long lastConnect, int rested)
    {
        service.UpdateConfig(new WcsConfig { DefaultRace = "starter", RestedXpEnabled = true,
            RestedXpOfflineIntervalSeconds = 10, RestedXpOfflineMaxSeconds = 60, RestedXpPoolCap = 9 });
        var player = new PlayerSession { SpawnedBeforeDbLoad = true, IsLoadingFromDb = true };
        player.GetOrCreateRaceProgress("placeholder");
        var data = new LoadedPlayerData
        {
            Player = new() { CurrentRace = "removed", LastConnect = lastConnect, BankLevel = 8,
                RestedXp = 5, MenuSelectKey = "e", ItemHudEnabled = false, ShopAutoBuyEnabled = true },
            Races = [new() { RaceKey = "starter", Level = 8, Xp = 21, Unused = 5, Prestige = 2,
                MasteryKills = -1, MasteryTier = -2 }],
            Skills = [new() { RaceKey = "starter", SkillKey = "aura", Level = 3 }]
        };
        Assert.True(service.RestoreProfile(player, data, 1000));
        Assert.False(player.SpawnedBeforeDbLoad || player.IsLoadingFromDb);
        Assert.True(player.IsLoaded);
        Assert.Single(player.AllRaces);
        Assert.Equal("starter", player.CurrentRaceKey);
        Assert.Equal((8, 21, 5), (player.RaceLevel, player.CurrentProgress.Xp, player.CurrentProgress.Unused));
        Assert.Equal(3, player.GetSkillLevel("aura"));
        Assert.Equal(2, player.CurrentProgress.Prestige);
        Assert.Equal(0, player.CurrentProgress.MasteryKills);
        Assert.Equal(0, player.CurrentProgress.MasteryTier);
        Assert.Equal(8, player.BankLevel);
        Assert.Equal(rested, player.RestedXp);
        Assert.Equal(1000, player.LastConnect);
        Assert.Equal("E", player.MenuSelectKey);
        Assert.False(player.ItemHudEnabled);
        Assert.True(player.ShopAutoBuyEnabled);
    }

    [Fact]
    public void MissingActiveRaceRecord_IsCreatedAndMarkedForSave()
    {
        var player = new PlayerSession();
        Assert.False(service.RestoreProfile(player, new LoadedPlayerData { Player = new() }, 1000));
        Assert.Equal(1, player.RaceLevel);
        Assert.Equal("starter", Assert.Single(player.ToDbRecords(dirtyRacesOnly: true).Races).RaceKey);
    }

    [Fact]
    public void OnlineRestedXp_OnlyMarksLoadedHumansDirtyWhenPoolChanges()
    {
        service.UpdateConfig(new WcsConfig { RestedXpEnabled = true, RestedXpPoolCap = 1 });
        service.AttachSession(1, 21, false, "human", true, s => s.IsLoaded = true);
        service.AttachSession(2, 22, false, "loading", false, _ => { });
        service.AttachSession(3, 0, true, "bot", true, _ => throw new InvalidOperationException());
        var player = service.GetSessionBySlot(1)!;
        player.IsDirty = false;
        service.TickOnlineRestedXp();
        Assert.Equal(1, player.RestedXp);
        Assert.True(player.IsDirty);
        Assert.Equal(0, service.GetSessionBySlot(2)!.RestedXp);
        Assert.Equal(0, service.GetSessionBySlot(3)!.RestedXp);
        player.IsDirty = false;
        service.TickOnlineRestedXp();
        Assert.False(player.IsDirty);
        Assert.Equal(1, player.RestedXp);
    }
}
