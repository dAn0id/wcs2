using System.Reflection;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Data;
using Xunit;

namespace WCS2.Tests;

// ProgressionService behaviour through the SkillWorld boundary (session
// lookup, XP/levels, skill allocation, prestige, race switching, bank, kill
// awards, round-end evaluations, DB hydration) and its pure helpers.
public sealed class ProgressionCoverageTests
{
    private sealed class Game : PrimitiveScenario
    {
        public readonly ulong[] Id = [0, 101, 102, 103];
        public readonly bool[] Bot = new bool[4];
        public readonly bool[] AliveSlots = [false, true, true, true];
        public readonly CsTeam[] Teams = [CsTeam.None, CsTeam.Terrorist, CsTeam.CounterTerrorist, CsTeam.CounterTerrorist];
        public bool AlivePawn = true;
        public string Map = "de_dust2";
        public readonly List<string> Broadcasts = [];
        public readonly List<Action> Frames = [];
        public override ulong SteamId(CCSPlayerController p) => Id[Slot(p)];
        public override bool IsBot(CCSPlayerController p) => Bot[Slot(p)];
        public override bool IsHltv(CCSPlayerController p) => false;
        public override bool PawnAlive(CCSPlayerController p) => AlivePawn && AliveSlots[Slot(p)] && !Disconnected;
        public override CsTeam Team(CCSPlayerController p) => Teams[Slot(p)];
        public override CounterStrikeSharp.API.Modules.Utils.Vector? PlayerOrigin(CCSPlayerController p) => CloneOrigin(p);
        public override IEnumerable<CCSPlayerController> Players() => [Owner, Victim, Second];
        public override bool Connected(CCSPlayerController p) => !Disconnected;
        public override string MapName => Map;
        public override void PrintToChatAll(string message) => Broadcasts.Add(message);
        public override void NextFrame(Action action) { lock (Frames) Frames.Add(action); }
        public void PumpFrames()
        {
            while (true)
            {
                Action[] pending;
                lock (Frames) { pending = Frames.ToArray(); Frames.Clear(); }
                if (pending.Length == 0) return;
                foreach (var action in pending) action();
            }
        }
        public bool WaitForFrames(int count = 1) =>
            SpinWait.SpinUntil(() => { lock (Frames) return Frames.Count >= count; }, TimeSpan.FromSeconds(5));
    }

    private sealed class Repo : IWcsRepository
    {
        public bool Accept = true;
        public int Saves;
        public PlayerRecord? LastPlayer;
        public bool EnqueueSavePlayer(PlayerRecord player, IReadOnlyCollection<RaceRecord> races, IReadOnlyCollection<SkillRecord> skills)
        {
            Saves++;
            LastPlayer = player;
            return Accept;
        }
        public LoadedPlayerData LoadResult = new();
        public (int Rank, int TotalPlayers, int TotalLevel) Rank = (0, 0, 0);
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<LoadedPlayerData> LoadPlayerAsync(ulong steamId) => Task.FromResult(LoadResult);
        public Task<List<TopPlayerEntry>> GetTopPlayersAsync(int limit = 10) => Task.FromResult(new List<TopPlayerEntry>());
        public Task<List<RaceTopPlayerEntry>> GetTopPlayersByRaceAsync(string raceKey, int limit = 10) => Task.FromResult(new List<RaceTopPlayerEntry>());
        public Task<(int Rank, int TotalPlayers, int TotalLevel)> GetPlayerRankAsync(ulong steamId) => Task.FromResult(Rank);
        public Task<bool> FlushAsync() => Task.FromResult(true);
        public bool EnqueueRaceStats(IReadOnlyCollection<RaceStatsRecord> deltas) => true;
        public bool EnqueueResetRaceStats() => true;
        public Task<List<RaceStatsRecord>> GetRaceStatsAsync() => Task.FromResult(new List<RaceStatsRecord>());
        public bool EnqueueAdminLog(AdminLogRecord entry) => true;
        public Task<List<AdminLogRecord>> GetRecentAdminLogsAsync(int limit = 20, string? actionFilter = null) => Task.FromResult(new List<AdminLogRecord>());
        public Task<DbBackupResult> CreateBackupAsync(int keep) => Task.FromResult(new DbBackupResult("", 0, 0));
        public Task<DbRestoreResult> RestoreBackupAsync(string? backupFileName = null) => Task.FromResult(new DbRestoreResult("", ""));
        public void Dispose() { }
    }

    private readonly Game game = new();
    private readonly Repo repo = new();
    private readonly WcsConfig config = new()
    {
        DefaultRace = "alpha",
        RaceClanTag = false,
        XpInterval = 100,
        PrestigeBankBonus = 10,
        PrestigeMax = 2,
        RestedXpEnabled = false,
    };
    private readonly RaceRegistry registry = new(NullLogger.Instance);
    private readonly ProgressionService service;
    private readonly RaceDefinition alpha;
    private readonly RaceDefinition beta;
    private readonly RaceDefinition gamma;

    public ProgressionCoverageTests()
    {
        alpha = new RaceDefinition
        {
            Key = "alpha", Name = "Alpha",
            Skills =
            [
                new SkillDefinition { Key = "bash", Name = "Bash", MaxLevel = 4 },
                new SkillDefinition { Key = "aura", Name = "Aura", MaxLevel = 2, RequiredLevel = 3 },
            ],
        };
        beta = new RaceDefinition { Key = "beta", Name = "Beta", RequiredLevel = 5 };
        gamma = new RaceDefinition
        {
            Key = "gamma", Name = "Gamma", MaxLevel = 3,
            Skills = [new SkillDefinition { Key = "only", Name = "Only", MaxLevel = 10 }],
        };
        AddRace(alpha);
        AddRace(beta);
        AddRace(gamma);
        service = new ProgressionService(null!, config, registry, repo, game.Effects, NullLogger.Instance) { World = game };
    }

    // RaceRegistry has no public add API; seed it the way LoadAll would.
    private void AddRace(RaceDefinition race)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var races = (Dictionary<string, RaceDefinition>)typeof(RaceRegistry).GetField("_races", flags)!.GetValue(registry)!;
        var ordered = (List<RaceDefinition>)typeof(RaceRegistry).GetField("_orderedRaces", flags)!.GetValue(registry)!;
        races[race.Key] = race;
        ordered.Add(race);
    }

    private PlayerSession AttachLoaded(int slot = 1, ulong steam = 101, bool bot = false)
    {
        service.AttachSession(slot, steam, bot, "Tester", false, s => s.IsLoaded = true);
        return service.GetSessionBySlot(slot)!;
    }

    private IEnumerable<string> Chats => game.Invocations("PrintChat").Select(a => (string)a[1]!);

    // --- Session attach / lookup / save lifecycle ---

    [Fact]
    public void Attach_StaleOccupantIsSavedAndEvictedBotIsNot()
    {
        var old = AttachLoaded();
        old.IsDirty = true;
        service.AttachSession(1, 999, false, "New", false, s => s.IsLoaded = true);
        Assert.Equal(1, repo.Saves); // outgoing human was saved before eviction
        Assert.Equal(999UL, service.GetSessionBySlot(1)!.SteamId);
        Assert.Null(service.GetTypedSession(game.Owner)); // steam 101 mapping gone

        service.AttachSession(2, 0, true, "bot", true, _ => throw new InvalidOperationException());
        Assert.True(service.GetSessionBySlot(2)!.IsLoaded); // bots load instantly
        service.AttachSession(2, 102, false, "Human", false, s => s.IsLoaded = true);
        Assert.Equal(1, repo.Saves); // bot eviction does not save
        Assert.False(service.GetSessionBySlot(2)!.IsBot);
    }

    [Fact]
    public void Attach_ReloadOnlyWhenNotLoadingAndCooldownElapsed()
    {
        int loads = 0;
        service.AttachSession(1, 101, false, "Tester", true, s => { loads++; s.IsLoadingFromDb = true; });
        var session = service.GetSessionBySlot(1)!;
        Assert.True(session.SpawnedBeforeDbLoad);
        service.AttachSession(1, 101, false, "Renamed", false, s => loads++);
        Assert.Equal(1, loads); // already loading
        Assert.Equal("Renamed", session.PlayerName);

        session.IsLoadingFromDb = false;
        session.LastLoadFailedAt = DateTimeOffset.UtcNow;
        service.AttachSession(1, 101, false, null, false, s => loads++);
        Assert.Equal(1, loads); // retry cooldown
        session.LastLoadFailedAt = DateTimeOffset.UtcNow.AddSeconds(-16);
        service.AttachSession(1, 101, false, null, false, s => loads++);
        Assert.Equal(2, loads);

        // SteamID 0 human placeholder is treated as loaded, no DB load.
        service.AttachSession(3, 0, false, null, false, s => loads++);
        Assert.Equal(2, loads);
        Assert.True(service.GetSessionBySlot(3)!.IsLoaded);
        Assert.Equal("Player", service.GetSessionBySlot(3)!.PlayerName);
        Assert.Equal("alpha", service.GetSessionBySlot(3)!.CurrentRaceKey);
    }

    [Fact]
    public void GetTypedSession_RebindsBySteamIdWhenSlotShifted()
    {
        var session = AttachLoaded();
        game.Id[2] = 101; // same human now reported on slot 2
        Assert.Same(session, service.GetTypedSession(game.Victim));
        Assert.Equal(2, session.Slot);
        Assert.Null(service.GetSessionBySlot(1));
        Assert.Same(session, service.GetSessionBySlot(2));
        Assert.Same(session, service.GetSession(game.Victim));

        Assert.Null(service.GetTypedSession(null));
        Assert.Null(service.GetTypedSession(game.Second)); // no session on slot 3
        game.Disconnected = true;
        Assert.Null(service.GetTypedSession(game.Victim));
    }

    [Fact]
    public void SaveSession_FailureKeepsDirtyAndIneligibleSessionsNeverEnqueue()
    {
        var session = AttachLoaded();
        session.IsDirty = true;
        repo.Accept = false;
        service.SaveSession(session);
        Assert.Equal(1, repo.Saves);
        Assert.True(session.IsDirty); // kept for the next flush
        repo.Accept = true;
        service.SaveSession(session);
        Assert.False(session.IsDirty);
        Assert.Equal(101UL, repo.LastPlayer!.SteamId);

        service.SaveSession(new PlayerSession { IsBot = true, SteamId = 5, IsLoaded = true, IsDirty = true });
        service.SaveSession(new PlayerSession { SteamId = 0, IsLoaded = true, IsDirty = true });
        service.SaveSession(new PlayerSession { SteamId = 5, IsLoaded = false, IsDirty = true });
        Assert.Equal(2, repo.Saves);
    }

    [Fact]
    public void SaveAllDirtyAndDisconnect_OnlyDirtyHumansAreWritten()
    {
        var human = AttachLoaded();
        var clean = AttachLoaded(2, 102);
        service.AttachSession(3, 0, true, "bot", false, _ => { });
        var bot = service.GetSessionBySlot(3)!;
        human.IsDirty = bot.IsDirty = true;
        clean.IsDirty = false;

        service.SaveAllDirty();
        Assert.Equal(1, repo.Saves);
        Assert.False(human.IsDirty);
        Assert.True(bot.IsDirty);

        human.IsDirty = true;
        service.OnPlayerDisconnectBySlot(1);
        Assert.Equal(2, repo.Saves);
        Assert.Null(service.GetSessionBySlot(1));
        service.OnPlayerDisconnectBySlot(3); // bot: no save
        service.OnPlayerDisconnectBySlot(63); // unknown: no-op
        Assert.Equal(2, repo.Saves);
        Assert.Equal((1, 1), service.GetSessionCounts()); // only the clean human remains

        // Steam mapping was removed, so reconnecting creates a fresh session.
        var rejoined = AttachLoaded();
        Assert.NotSame(human, rejoined);
    }

    [Fact]
    public void RestoreProfile_DefaultsFavoritesAndSkillOnlyRaces()
    {
        var player = new PlayerSession();
        var data = new LoadedPlayerData
        {
            Player = new PlayerRecord
            {
                CurrentRace = "alpha", MenuType = " ", MenuSelectKey = "x",
                FavoriteRaces = "beta, alpha,beta", BankLevel = 4,
            },
            Races = [new RaceRecord { RaceKey = "alpha", Level = 3, Xp = 10, Unused = 1 }],
            Skills = [new SkillRecord { RaceKey = "gamma", SkillKey = "only", Level = 2 }],
        };
        Assert.False(service.RestoreProfile(player, data, 2000));
        Assert.Equal(config.DefaultMenuType, player.MenuType);
        Assert.Equal("F", player.MenuSelectKey);
        Assert.Equal(["beta", "alpha"], player.FavoriteRaceKeys);
        Assert.Equal(2, player.GetOrPeekRaceProgress("gamma").Skills["only"]);
        Assert.Equal(0, player.GetOrPeekRaceProgress("gamma").Level);
        // Current race existed in the DB rows: nothing is marked dirty.
        Assert.Empty(player.ToDbRecords(dirtyRacesOnly: true).Races);
        Assert.Equal(2000, player.LastConnect);
        Assert.Throws<ArgumentNullException>(() =>
            service.RestoreProfile(player, new LoadedPlayerData { Player = null }, 0));
    }

    [Fact]
    public void ValidateAfterReload_ClearsRemovedPendingRaceOnly()
    {
        var session = AttachLoaded();
        session.PendingRaceKey = "removed_race";
        service.ValidateSessionRacesAfterReload();
        Assert.Null(session.PendingRaceKey);
        session.PendingRaceKey = "beta";
        service.ValidateSessionRacesAfterReload();
        Assert.Equal("beta", session.PendingRaceKey);
        Assert.Equal(0, repo.Saves);
        service.OnRoundStart(); // clears round trackers, must not throw
    }

    [Fact]
    public void TickOnlineRestedXp_DisabledAndAboveCapAreNoOps()
    {
        var session = AttachLoaded();
        session.RestedXp = 5;
        service.TickOnlineRestedXp(); // disabled in config
        Assert.Equal(5, session.RestedXp);

        config.RestedXpEnabled = true;
        config.RestedXpPoolCap = 3; // pool already above the lowered cap
        session.IsDirty = false;
        service.TickOnlineRestedXp();
        Assert.Equal(5, session.RestedXp); // never taken away
        Assert.False(session.IsDirty);
    }

    // --- Skill allocation ---

    [Fact]
    public void TrySpendSkill_AllRejectionReasonsAndSuccess()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Level = 5;
        prog.Unused = 2;

        Assert.True(service.TrySpendSkill(game.Owner, "BASH", out string feedback));
        Assert.Contains("Bash to level 1/4", feedback);
        Assert.Equal(1, prog.Unused);
        Assert.Equal(1, repo.Saves);

        Assert.False(service.TrySpendSkill(game.Owner, "nope", out feedback));
        Assert.Equal("Skill not found.", feedback);

        prog.Level = 2; // aura requires race level 3
        Assert.False(service.TrySpendSkill(game.Owner, "aura", out feedback));
        Assert.Contains("requires race level 3", feedback);

        prog.Level = 5;
        prog.Skills["bash"] = 4;
        Assert.False(service.TrySpendSkill(game.Owner, "bash", out feedback));
        Assert.Contains("already at max level", feedback);

        prog.Unused = 0;
        Assert.False(service.TrySpendSkill(game.Owner, "aura", out feedback));
        Assert.Contains("no unspent skill points", feedback);
        Assert.Equal(1, repo.Saves); // rejections never save

        Assert.False(service.TrySpendSkill(game.Second, "bash", out feedback));
        Assert.Equal("Player session not loaded.", feedback);
    }

    [Fact]
    public void TrySpendSkill_UnloadedHumanIsRejected()
    {
        service.AttachSession(1, 101, false, "Tester", false, _ => { });
        Assert.False(service.TrySpendSkill(game.Owner, "bash", out string feedback));
        Assert.Equal("Player session not loaded.", feedback);
        Assert.False(service.SpendAllSkillsEvenly(game.Owner, out string summary) > 0);
        Assert.Equal("Player session not loaded.", summary);
    }

    [Fact]
    public void AllocateEvenly_LowestFirstRespectsCapsAndRequirements()
    {
        var session = new PlayerSession { IsLoaded = true };
        var prog = session.CurrentProgress;
        prog.Level = 5;
        prog.Unused = 5;
        prog.Skills["bash"] = 2;
        int spent = ProgressionService.AllocateEvenly(session, alpha, out string summary);
        Assert.Equal(4, spent); // aura 0->2, bash 2->4, one point left over
        Assert.Equal(1, prog.Unused);
        Assert.Equal("Bash 4, Aura 2", summary);

        prog.Unused = 0;
        Assert.Equal(0, ProgressionService.AllocateEvenly(session, alpha, out summary));
        Assert.Contains("no unspent", summary);

        prog.Unused = 3; // everything maxed
        Assert.Equal(0, ProgressionService.AllocateEvenly(session, alpha, out summary));
        Assert.Contains("already at max level", summary);

        Assert.Equal(0, ProgressionService.AllocateEvenly(session, beta, out summary));
        Assert.Contains("no upgradable skills", summary);

        // Requirement-locked skill is skipped even with points available.
        var low = new PlayerSession { IsLoaded = true };
        low.CurrentProgress.Level = 1;
        low.CurrentProgress.Unused = 2;
        low.CurrentProgress.Skills["bash"] = 4;
        Assert.Equal(0, ProgressionService.AllocateEvenly(low, alpha, out summary));
        Assert.Equal(2, low.CurrentProgress.Unused);
    }

    [Fact]
    public void SpendAllSkillsEvenly_SavesOnlyWhenPointsWereSpent()
    {
        var session = AttachLoaded();
        session.CurrentProgress.Level = 5;
        session.CurrentProgress.Unused = 3;
        Assert.Equal(3, service.SpendAllSkillsEvenly(game.Owner, out string summary));
        Assert.Equal("Bash 2, Aura 1", summary);
        Assert.Equal(1, repo.Saves);
        Assert.Equal(0, service.SpendAllSkillsEvenly(game.Owner, out _));
        Assert.Equal(1, repo.Saves);

        game.Disconnected = true;
        Assert.Equal(0, service.SpendAllSkillsEvenly(game.Owner, out summary));
        Assert.Equal("Player session not loaded.", summary);
    }

    // --- Prestige ---

    [Fact]
    public void Prestige_FullCycleAwardsBankAndResetsRace()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Level = 6;
        prog.Skills["bash"] = 4;
        prog.Skills["aura"] = 2;
        session.BankLevel = 5;
        int resets = 0;
        service.OnSkillsReset += (_, _) => resets++;

        Assert.True(service.CanPrestigeCurrentRace(game.Owner, out _, out int prestige, out int maxed, out int total));
        Assert.Equal((0, 2, 2), (prestige, maxed, total));
        Assert.True(service.TryPrestigeCurrentRace(game.Owner, out string message, out int newPrestige, out int bank));
        Assert.Equal((1, 10), (newPrestige, bank));
        Assert.Contains("★1", message);
        Assert.Equal(15, session.BankLevel);
        Assert.Equal(0, prog.Level);
        Assert.Empty(prog.Skills);
        Assert.Equal(6, session.TotalLevel); // prestige levels keep total level
        Assert.Equal(1, resets);
        Assert.True(repo.Saves >= 1);
    }

    [Fact]
    public void Prestige_RejectionsExplainWhy()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Skills["bash"] = 4; // aura not maxed
        Assert.False(service.TryPrestigeCurrentRace(game.Owner, out string message, out _, out int bank));
        Assert.Contains("1/2 maxed", message);
        Assert.Equal(0, bank);

        prog.Skills["aura"] = 2;
        prog.Prestige = 2; // config cap
        Assert.False(service.CanPrestigeCurrentRace(game.Owner, out string reason, out _, out _, out _));
        Assert.Contains("maximum earned prestige", reason);

        Assert.False(ProgressionService.CanPrestige(session, null, 2, out reason, out _, out _, out _));
        Assert.Contains("no skills", reason);
        Assert.False(ProgressionService.CanPrestige(session, beta, 2, out reason, out _, out _, out _));

        game.Bot[3] = true;
        game.Id[3] = 0;
        service.AttachSession(3, 0, true, "bot", false, _ => { });
        Assert.False(service.CanPrestigeCurrentRace(game.Second, out reason, out _, out _, out _));
        Assert.Equal("Bots cannot prestige.", reason);

        game.Disconnected = true;
        Assert.False(service.CanPrestigeCurrentRace(game.Owner, out reason, out _, out _, out _));
        Assert.Equal("Invalid player.", reason);
    }

    [Fact]
    public void ApplyPrestige_NegativeBankBonusAwardsNothing()
    {
        var session = new PlayerSession { IsLoaded = true, BankLevel = 5, PendingSkillReset = true };
        session.CurrentProgress.Level = 3;
        session.CurrentProgress.Skills["bash"] = 3;
        var (prestige, bank) = ProgressionService.ApplyPrestige(session, -4);
        Assert.Equal((1, 0), (prestige, bank));
        Assert.Equal(5, session.BankLevel);
        Assert.False(session.PendingSkillReset);
        Assert.Equal(3, session.TotalLevel);
    }

    // --- Preferences, reset, refund ---

    [Fact]
    public void PreferenceSetters_PersistAndIgnoreUnloaded()
    {
        var session = AttachLoaded();
        service.SetKillRecapEnabled(game.Owner, false);
        service.SetShopAutoBuyEnabled(game.Owner, true);
        service.SetItemHudEnabled(game.Owner, false);
        service.SetSpawnTextEnabled(game.Owner, false);
        service.SetSpectatorInfoEnabled(game.Owner, false);
        Assert.False(session.KillRecapEnabled);
        Assert.True(session.ShopAutoBuyEnabled);
        Assert.False(session.ItemHudEnabled);
        Assert.False(session.SpawnTextEnabled);
        Assert.False(session.SpectatorInfoEnabled);
        Assert.Equal(5, repo.Saves);

        Assert.True(service.ToggleFavoriteRace(game.Owner, "beta"));
        Assert.True(session.IsFavoriteRace("BETA"));
        Assert.False(service.ToggleFavoriteRace(game.Owner, "BETA"));
        Assert.False(session.IsFavoriteRace("beta"));
        Assert.False(service.ToggleFavoriteRace(game.Second, "beta")); // no session

        service.AttachSession(2, 102, false, "Loading", false, _ => { });
        var loading = service.GetSessionBySlot(2)!;
        int saves = repo.Saves;
        service.SetKillRecapEnabled(game.Victim, false);
        Assert.True(loading.KillRecapEnabled);
        Assert.Equal(saves, repo.Saves);
    }

    [Fact]
    public void ResetSkills_ImmediateResetRefundsAllPoints()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Level = 4;
        prog.Unused = 1;
        prog.Skills["bash"] = 3;
        session.PendingSkillReset = true;
        int resets = 0;
        service.OnSkillsReset += (_, _) => resets++;

        service.ResetSkills(game.Owner);
        Assert.Equal(4, prog.Unused);
        Assert.Empty(prog.Skills);
        Assert.False(session.PendingSkillReset);
        Assert.Equal(1, resets);
        Assert.Contains(Chats, c => c.Contains("Skills reset!"));

        service.ApplySkillResetNow(game.Owner, session, fireEvent: false);
        Assert.Equal(1, resets);

        var unloaded = new PlayerSession { SteamId = 7, IsLoaded = false };
        unloaded.CurrentProgress.Skills["bash"] = 1;
        service.ApplySkillResetNow(game.Owner, unloaded);
        Assert.Equal(1, unloaded.CurrentProgress.Skills["bash"]); // untouched

        service.ResetSkills(game.Second); // no session: no-op
    }

    [Fact]
    public void RefundSkill_GuardsAndSinglePointRefund()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Level = 4;
        prog.Unused = 2;
        prog.Skills["bash"] = 2;
        int resets = 0;
        service.OnSkillsReset += (_, _) => resets++;

        Assert.True(service.TryRefundSkill(game.Owner, "BASH", out string feedback));
        Assert.Contains("now 1/4", feedback);
        Assert.Equal((1, 3), (prog.Skills["bash"], prog.Unused));
        Assert.Equal(1, resets);

        Assert.False(service.TryRefundSkill(game.Owner, "aura", out feedback));
        Assert.Contains("already at level 0", feedback);
        Assert.False(service.TryRefundSkill(game.Owner, "nope", out feedback));
        Assert.Contains("Skill not found", feedback);
        Assert.False(service.TryRefundSkill(game.Second, "bash", out feedback));
        Assert.Contains("still loading", feedback);

        session.PendingSkillReset = true;
        Assert.False(service.TryRefundSkill(game.Owner, "bash", out feedback));
        Assert.Contains("already scheduled", feedback);
        session.PendingSkillReset = false;

        config.ResetskillsNextRound = true;
        Assert.False(service.TryRefundSkill(game.Owner, "bash", out feedback));
        Assert.Contains("only refund skill points while dead", feedback);
        game.AlivePawn = false;
        Assert.True(service.TryRefundSkill(game.Owner, "bash", out _));
        Assert.False(prog.Skills.ContainsKey("bash")); // last point removes the entry
        Assert.Equal(4, prog.Unused);
    }

    [Fact]
    public void RefundHelpers_PureGuardMatrix()
    {
        Assert.False(ProgressionService.CanRefundSkillNow(false, false, false, false, out string reason));
        Assert.Contains("loading", reason);
        Assert.False(ProgressionService.CanRefundSkillNow(true, true, false, false, out reason));
        Assert.False(ProgressionService.CanRefundSkillNow(true, false, true, true, out reason));
        Assert.True(ProgressionService.CanRefundSkillNow(true, false, true, false, out reason));
        Assert.Equal("", reason);
        Assert.True(ProgressionService.CanRefundSkillNow(true, false, false, true, out _));

        var prog = new RaceProgress { Unused = 1 };
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(null!, "bash", out _, out int unused));
        Assert.Equal(0, unused);
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, " ", out _, out unused));
        Assert.Equal(1, unused);
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, "bash", out _, out _));
        prog.Skills["bash"] = 0;
        Assert.False(ProgressionService.TryRefundSingleSkillPoint(prog, "bash", out _, out _));
    }

    // --- Race switching ---

    [Fact]
    public void ChangeRace_ValidatesLevelAndCurrentRaceForceBypasses()
    {
        var session = AttachLoaded();
        session.CurrentProgress.Level = 1;
        int changes = 0;
        service.OnRaceChanged += (_, _, _) => changes++;

        Assert.False(service.TryChangeRace(game.Owner, "missing", false, out string feedback));
        Assert.Equal("Race not found.", feedback);
        Assert.False(service.TryChangeRace(game.Owner, "alpha", false, out feedback));
        Assert.Contains("already playing Alpha", feedback);
        Assert.False(service.TryChangeRace(game.Owner, "beta", false, out feedback));
        Assert.Contains("requires Total Level 5 (you have 1)", feedback);
        Assert.Equal(0, changes);

        Assert.True(service.TryChangeRace(game.Owner, "gamma", false, out feedback));
        Assert.Contains("Changed race to Gamma", feedback);
        Assert.Equal("gamma", session.CurrentRaceKey);
        Assert.True(session.ShowRaceArrival);
        Assert.Contains("gamma", session.RecentRaceKeys);
        Assert.Equal(1, changes);

        // Admin force bypasses both the level requirement and same-race check.
        Assert.True(service.TryChangeRace(game.Owner, "beta", true, out _));
        Assert.True(service.TryChangeRace(game.Owner, "beta", true, out _));
        Assert.False(session.ShowRaceArrival); // same race: no arrival banner
        Assert.Equal(3, changes);
    }

    [Fact]
    public void ChangeRace_UnloadedHumanMustWait()
    {
        service.AttachSession(1, 101, false, "Tester", false, _ => { });
        Assert.False(service.TryChangeRace(game.Owner, "gamma", false, out string feedback));
        Assert.Contains("still loading", feedback);
    }

    [Fact]
    public void PendingRaceOnSpawn_AppliesCancelsOrDrops()
    {
        var session = AttachLoaded();
        session.CurrentProgress.Level = 1;
        int changes = 0;
        service.OnRaceChanged += (_, _, _) => changes++;

        service.TryApplyPendingRaceOnSpawn(game.Owner, session); // nothing pending
        session.PendingRaceKey = "removed";
        service.TryApplyPendingRaceOnSpawn(game.Owner, session);
        Assert.Null(session.PendingRaceKey);
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Empty(Chats);

        session.PendingRaceKey = "beta"; // required level not met
        service.TryApplyPendingRaceOnSpawn(game.Owner, session);
        Assert.Null(session.PendingRaceKey);
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Contains(Chats, c => c.Contains("Pending race change cancelled"));

        session.PendingRaceKey = "gamma";
        service.TryApplyPendingRaceOnSpawn(game.Owner, session);
        Assert.Equal("gamma", session.CurrentRaceKey);
        Assert.Equal(0, changes); // spawn application does not re-fire the event
    }

    // --- Level bank ---

    [Fact]
    public void WithdrawLevels_ClampsToBankAndRaceRoom()
    {
        var session = new PlayerSession { IsLoaded = true, BankLevel = 5 };
        session.CurrentProgress.Level = 4;
        var granted = new List<int>();
        Assert.False(ProgressionService.WithdrawLevels(session, alpha, 10, granted.Add, out string feedback));
        Assert.Contains("Not enough levels in bank (available: 5)", feedback);
        Assert.False(ProgressionService.WithdrawLevels(session, alpha, 0, granted.Add, out _));
        Assert.False(ProgressionService.WithdrawLevels(session, alpha, -2, granted.Add, out _));
        Assert.Empty(granted);
        Assert.Equal(5, session.BankLevel);

        Assert.True(ProgressionService.WithdrawLevels(session, alpha, 3, granted.Add, out feedback));
        Assert.Equal([3], granted);
        Assert.Equal(2, session.BankLevel);
        Assert.Contains("Bank remaining: 2", feedback);

        // Race cap room clamps the withdrawal, bank is only debited for granted levels.
        var capped = new PlayerSession { IsLoaded = true, BankLevel = 5, CurrentRaceKey = "gamma" };
        capped.CurrentProgress.Level = 2; // gamma max level 3
        Assert.True(ProgressionService.WithdrawLevels(capped, gamma, 5, granted.Add, out _));
        Assert.Equal(1, granted[^1]);
        Assert.Equal(4, capped.BankLevel);
        capped.CurrentProgress.Level = 3;
        Assert.False(ProgressionService.WithdrawLevels(capped, gamma, 1, granted.Add, out feedback));
        Assert.Contains("already at max level (3)", feedback);
        Assert.Equal(4, capped.BankLevel);
    }

    [Fact]
    public void DebitNeededBankLevels_BoundedByNeedBankAndCap()
    {
        var session = new PlayerSession { IsLoaded = true, BankLevel = 10 };
        session.CurrentProgress.Level = 1;
        session.CurrentProgress.Unused = 0;
        int taken = ProgressionService.DebitNeededBankLevels(session, alpha, out string feedback);
        Assert.Equal(6, taken); // bash 4 + aura 2
        Assert.Equal(4, session.BankLevel);
        Assert.Contains("capped at 6 open skill point(s)", feedback);

        session.BankLevel = 3;
        session.CurrentProgress.Unused = 0;
        taken = ProgressionService.DebitNeededBankLevels(session, alpha, out feedback);
        Assert.Equal(3, taken);
        Assert.Equal(0, session.BankLevel);
        Assert.DoesNotContain("capped", feedback);

        Assert.Equal(0, ProgressionService.DebitNeededBankLevels(session, alpha, out feedback));
        Assert.Contains("Level Bank is empty", feedback);

        session.BankLevel = 10;
        session.CurrentProgress.Unused = 6; // already enough points
        Assert.Equal(0, ProgressionService.DebitNeededBankLevels(session, alpha, out feedback));
        Assert.Contains("already have enough skill points", feedback);
        Assert.Equal(10, session.BankLevel);

        var capped = new PlayerSession { IsLoaded = true, BankLevel = 5, CurrentRaceKey = "gamma" };
        capped.CurrentProgress.Level = 3; // at race cap, skill still needs points
        Assert.Equal(0, ProgressionService.DebitNeededBankLevels(capped, gamma, out feedback));
        Assert.Contains("already at max level (3", feedback);
        Assert.Equal(5, capped.BankLevel);
    }

    [Fact]
    public void WithdrawWrappers_RequireLoadedSession()
    {
        Assert.False(service.TryWithdrawBankLevels(game.Owner, 1, out string feedback));
        Assert.Equal("Session not loaded.", feedback);
        Assert.False(service.TryWithdrawAllNeededBankLevels(game.Owner, out feedback));
        Assert.Equal("Session not loaded.", feedback);
    }

    // --- Pure helpers & gates ---

    [Fact]
    public void MapRestriction_LongestPrefixWinsCaseInsensitive()
    {
        var rules = new Dictionary<string, List<string>>
        {
            ["de_"] = ["alpha"],
            ["de_dust"] = ["beta"],
        };
        Assert.True(ProgressionService.IsMapRestricted(rules, "de_nuke", "ALPHA"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "de_dust2", "alpha")); // longer prefix allows
        Assert.True(ProgressionService.IsMapRestricted(rules, "DE_DUST2", "beta"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "cs_office", "alpha"));
        Assert.False(ProgressionService.IsMapRestricted(rules, "de_nuke", "alpha", forceAdmin: true));
        Assert.False(ProgressionService.IsMapRestricted(null, "de_nuke", "alpha"));
        Assert.False(ProgressionService.IsMapRestricted(new Dictionary<string, List<string>>(), "de_nuke", "alpha"));
        Assert.False(service.RestrictedHere("alpha")); // no restrictions configured
    }

    [Fact]
    public void FeaturedRaceAndRequiredXp_Gates()
    {
        Assert.Null(service.GetFeaturedRaceKey(new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc)));
        Assert.False(service.IsFeaturedRace("alpha"));
        config.FeaturedRaceEnabled = true;
        string? featured = service.GetFeaturedRaceKey(new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc));
        Assert.Contains(featured, new[] { "alpha", "beta", "gamma" });
        Assert.True(service.IsFeaturedRace(featured!.ToUpperInvariant(), new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc)));
        Assert.False(service.IsFeaturedRace("  "));
        Assert.False(service.IsFeaturedRace(null));

        Assert.Equal(100, service.GetRequiredXp(0)); // level floored at 1
        Assert.Equal(300, service.GetRequiredXp(3));
        config.XpInterval = 5; // below the minimum interval
        Assert.Equal(10, service.GetRequiredXp(1));
        Assert.Equal(30, service.GetRequiredXp(3));
    }

    [Fact]
    public void KillXpAndReason_EdgeCases()
    {
        config.KillXp = 30;
        config.KnifeXp = 13;
        config.HeadshotXp = 7;
        config.BonusXpPerLevelDiff = 0; // underdog bonus disabled
        var award = service.CalculateKillXp(false, "ak47", false, 1, 50);
        Assert.Equal((30, 0), (award.Xp, award.LevelBonus));
        config.BonusXpPerLevelDiff = 3;
        config.BonusXpLevelCap = -1; // degenerate cap never pays a bonus
        award = service.CalculateKillXp(false, "ak47", false, 1, 50);
        Assert.Equal((30, 0), (award.Xp, award.LevelBonus));
        award = service.CalculateKillXp(false, "ak47", false, 50, 1); // victim weaker
        Assert.Equal(0, award.LevelBonus);

        Assert.Equal("a kill + knife", ProgressionService.KillXpReason(["a kill", "knife"], 0));
        Assert.Equal("a kill (level bonus: +6 base XP)", ProgressionService.KillXpReason(["a kill"], 6));
        Assert.Equal("", ProgressionService.KillXpReason([], 0));
    }

    [Fact]
    public void SpectatorSpawnAndBountyFormatting()
    {
        Assert.True(ProgressionService.ShouldShowSpectatorInfo(true, false, false, false));
        Assert.False(ProgressionService.ShouldShowSpectatorInfo(false, false, false, false));
        Assert.False(ProgressionService.ShouldShowSpectatorInfo(true, true, false, false));
        Assert.False(ProgressionService.ShouldShowSpectatorInfo(true, false, true, false));
        Assert.False(ProgressionService.ShouldShowSpectatorInfo(true, false, false, true));
        Assert.Equal("Spectating Bob — Alpha Lv. 3", ProgressionService.FormatSpectatorInfo("Bob", "Alpha", 3, 0));
        Assert.Contains("★2", ProgressionService.FormatSpectatorInfo("Bob", "Alpha", -1, 2));
        Assert.Contains("Lv. 0", ProgressionService.FormatSpectatorInfo("Bob", "Alpha", -1, 2));

        Assert.True(ProgressionService.ShouldShowSpawnText(true, true, 5, 20));
        Assert.False(ProgressionService.ShouldShowSpawnText(true, true, 20, 20));
        Assert.False(ProgressionService.ShouldShowSpawnText(false, true, 5, 20));
        Assert.False(ProgressionService.ShouldShowSpawnText(true, false, 5, 20));

        Assert.Contains("(+50 XP)", ProgressionService.FormatBountyClaimedMessage("[WCS]", "Ann", "Bob", 7, 50));
        Assert.DoesNotContain("XP)", ProgressionService.FormatBountyClaimedMessage("[WCS]", "Ann", "Bob", 7, 0));
        Assert.Contains("7-kill streak", ProgressionService.FormatBountyClaimedMessage("[WCS]", "Ann", "Bob", 7, 0));

        Assert.True(ProgressionService.ShouldAwardMatchXp(0, 0));
        Assert.True(ProgressionService.ShouldAwardMatchXp(4, 1, enforceMinPlayers: false));
        Assert.False(ProgressionService.ShouldAwardMatchXp(4, 3));
        Assert.True(ProgressionService.ShouldAwardMatchXp(4, 4));
    }

    [Fact]
    public void XpMultiplier_ParseSetExpireAndFormat()
    {
        var now = new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        Assert.True(XpMultiplierState.TryParseArgs([], out var cmd, out _));
        Assert.Equal(XpMultiplierAction.Status, cmd.Action);
        Assert.True(XpMultiplierState.TryParseArgs([" OFF "], out cmd, out _));
        Assert.Equal(XpMultiplierAction.Reset, cmd.Action);
        Assert.False(XpMultiplierState.TryParseArgs(["reset", "5"], out _, out string error));
        Assert.Contains("Usage", error);
        Assert.False(XpMultiplierState.TryParseArgs(["2", "5", "6"], out _, out error));
        Assert.False(XpMultiplierState.TryParseArgs(["abc"], out _, out error));
        Assert.Contains("Invalid XP multiplier", error);
        Assert.False(XpMultiplierState.TryParseArgs(["0.05"], out _, out _));
        Assert.False(XpMultiplierState.TryParseArgs(["11"], out _, out _));
        Assert.False(XpMultiplierState.TryParseArgs(["NaN"], out _, out _));
        Assert.False(XpMultiplierState.TryParseArgs(["2", "-1"], out _, out error));
        Assert.Contains("Invalid duration", error);
        Assert.False(XpMultiplierState.TryParseArgs(["2", "10081"], out _, out _));
        Assert.True(XpMultiplierState.TryParseArgs(["1.0", "30"], out cmd, out _));
        Assert.Equal(XpMultiplierAction.Reset, cmd.Action); // 1x is a reset
        Assert.True(XpMultiplierState.TryParseArgs(["2.5", "30"], out cmd, out _));
        Assert.Equal((XpMultiplierAction.Set, 2.5f, 30), (cmd.Action, cmd.Multiplier, cmd.DurationMinutes));

        var state = new XpMultiplierState();
        Assert.Equal("XP multiplier is 1x (default).", state.FormatStatus(now));
        Assert.False(state.Reset());
        state.Set(99f, 30, now); // clamped to 10x
        Assert.Equal(10f, state.GetEffectiveMultiplier(now));
        Assert.Contains("10x", state.FormatStatus(now));
        Assert.Contains("30m remaining", state.FormatStatus(now));
        Assert.False(state.CheckAndExpire(now.AddMinutes(29)));
        Assert.True(state.CheckAndExpire(now.AddMinutes(30))); // expires exactly at deadline, once
        Assert.False(state.CheckAndExpire(now.AddMinutes(31)));
        Assert.Equal(1f, state.GetEffectiveMultiplier(now.AddMinutes(31)));

        state.Set(0.01f, -5, now); // clamped to 0.1x, unlimited duration
        Assert.Equal(0.1f, state.GetEffectiveMultiplier(now));
        Assert.Contains("no time limit", state.FormatStatus(now));
        Assert.True(state.Reset());
        state.Set(float.NaN, 30, now); // non-finite resets
        Assert.Equal(1f, state.GetEffectiveMultiplier(now));

        Assert.Equal(0, XpMultiplierState.Apply(0, 5f));
        Assert.Equal(0, XpMultiplierState.Apply(-10, 5f));
        Assert.Equal(10, XpMultiplierState.Apply(10, float.NaN));
        Assert.Equal(1, XpMultiplierState.Apply(1, 0.1f)); // never rounds a gain to zero
        Assert.Equal(3, XpMultiplierState.Apply(5, 0.5f)); // midpoint away from zero
        Assert.Equal("0s", XpMultiplierState.FormatRemaining(TimeSpan.Zero));
        Assert.Equal("1s", XpMultiplierState.FormatRemaining(TimeSpan.FromMilliseconds(400)));
        Assert.Equal("45s", XpMultiplierState.FormatRemaining(TimeSpan.FromSeconds(45)));
        Assert.Equal("1m", XpMultiplierState.FormatRemaining(TimeSpan.FromSeconds(60)));
        Assert.Equal("1h 1m", XpMultiplierState.FormatRemaining(TimeSpan.FromMinutes(61)));
        Assert.Equal("2h", XpMultiplierState.FormatRemaining(TimeSpan.FromMinutes(120)));
    }

    [Fact]
    public void NullAndDisabledEntryPoints_AreSafeNoOps()
    {
        Assert.Equal(0, service.GiveXp(null!, 10));
        Assert.Equal(0, service.GiveXp(game.Owner, 0));
        service.GiveLevels(null!, 3);
        service.GiveLevels(game.Owner, 0);
        Assert.False(service.TrySetRaceLevel(null!, 5, out int oldLevel, out int newLevel, out int removed, out string raceName));
        Assert.Equal((0, 0, 0, ""), (oldLevel, newLevel, removed, raceName));
        service.EnsureSession(null!);
        service.OnPlayerDisconnect(null!);
        Assert.False(service.UnloadForgottenOnlineSession(null!));
        Assert.False(service.IsFriendlyFireAllowed());
        config.FfaEnabled = true;
        Assert.True(service.IsFriendlyFireAllowed());

        service.HandleMostWantedDeath(null, null!); // bounty disabled
        config.BountyStreakThreshold = 3;
        service.HandleMostWantedDeath(null, null!); // no victim
        service.RecordReviveContract(null!, null!); // disabled
        config.ReviveContractXp = 10;
        service.RecordReviveContract(null!, null!);
        service.OnReviveContractPlayerDied(null!);
        service.OnReviveContractPlayerLeft(null!);
        service.ResetReviveContracts();
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: true);
        config.ReviveContractXp = 0;
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: false);

        service.HandlePrediction(null!, null, null);
        config.PredictionXp = 10;
        service.MaybeHintPredictionOnDeath(null!, isWarmup: false);
        service.MaybeHintPredictionOnDeath(game.Owner, isWarmup: true);
        service.EvaluatePredictionsAtRoundEnd(CsTeam.Terrorist, isWarmup: true);

        service.RecordSpawnRaceForDiversity(null!, "alpha", true, false);
        service.EvaluateTeamDiversityAtRoundEnd(isWarmup: true);
        service.EvaluateTeamDiversityAtRoundEnd(isWarmup: false); // nothing recorded

        service.ShowMapSessionStats(null!);
        config.DailyQuestXp = 10;
        service.RecordDailyQuestEvent(null!, DailyQuestEvent.HeadshotKill, isWarmup: false);
        service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.HeadshotKill, isWarmup: true);
        service.ShowDailyQuestStatus(null!);
        Assert.Null(service.BuildRoundStartQuestToastHtml(null!));
        Assert.Empty(Chats);
    }

    [Fact]
    public void TeamConstraintsAndClanTag_WithoutLimitsOrFeatureAreNoOps()
    {
        // No team restriction/limit configured on the race: always allowed,
        // and a team limit with nobody else on the race is not reached.
        Assert.True(service.CheckTeamConstraintsForBot(game.Owner, alpha));
        var limited = new RaceDefinition { Key = "limited", Name = "Limited", TeamLimit = 1 };
        Assert.True(service.CheckTeamConstraintsForBot(game.Owner, limited));

        var session = AttachLoaded();
        service.ApplyClanTag(game.Owner, session); // RaceClanTag disabled: no native write
        Assert.Same(alpha, service.GetRace("ALPHA"));
        Assert.Null(service.GetRace("missing"));
        Assert.Null(service.GetItem("missing"));
    }

    [Fact]
    public void ApplyXpAndLevels_AdditionalBoundaries()
    {
        var session = new PlayerSession { IsLoaded = true };
        config.XpInterval = 100;
        config.RestedXpEnabled = true;
        // Zero/negative XP never touches rested pool or progress.
        session.RestedXp = 40;
        Assert.Equal(0, ProgressionService.ApplyXp(session, 0, 0, 2, false, config).Total);
        Assert.Equal(40, session.RestedXp);
        // Rested draw is at least 1 when the pool is non-empty.
        config.RestedXpGainedBase = 0;
        config.RestedXpGainedPercent = 0f;
        var award = ProgressionService.ApplyXp(session, 0, 10, 1, false, config);
        Assert.Equal(1, award.Rested);
        Assert.Equal(39, session.RestedXp);

        // Removing levels when spent points fit keeps the allocation.
        var prog = session.CurrentProgress;
        prog.Level = 5;
        prog.Skills["bash"] = 2;
        prog.Unused = 3;
        Assert.Equal(-1, ProgressionService.ApplyLevels(session, 0, -1));
        Assert.Equal((4, 2), (prog.Level, prog.Unused));
        Assert.Equal(2, prog.Skills["bash"]);
        Assert.Equal(0, ProgressionService.ApplyLevels(session, 0, 0));
    }

    [Fact]
    public void GiveXp_LevelUpsUnlockNotificationAndChat()
    {
        var session = AttachLoaded();
        config.LevelUpEffect = true;
        Assert.Equal(450, service.GiveXp(game.Owner, 450, "a kill"));
        Assert.Equal(3, session.RaceLevel);
        Assert.Equal(150, session.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("+450 XP") && c.Contains("for a kill"));
        Assert.Contains(Chats, c => c.Contains("LEVEL UP!"));
        Assert.DoesNotContain(Chats, c => c.Contains("Unlocked new race"));
        Assert.True(repo.Saves >= 1);

        Assert.Equal(1000, service.GiveXp(game.Owner, 1000));
        Assert.Equal(5, session.RaceLevel);
        Assert.Contains(Chats, c => c.Contains("Unlocked new race") && c.Contains("Beta"));
    }

    [Fact]
    public void GiveXp_MinPlayersGateEventMultiplierAndBotSilence()
    {
        var session = AttachLoaded();
        config.MinPlayersForXp = 5; // only 3 humans in the fake world
        Assert.Equal(0, service.GiveXp(game.Owner, 50));
        Assert.Equal(0, service.GiveXp(game.Owner, 50));
        Assert.Single(Chats, c => c.Contains("Match XP is paused")); // notified once per round
        Assert.Equal(50, service.GiveXp(game.Owner, 50, null, applyEventMultiplier: false, enforceMinPlayers: false));
        service.OnRoundStart(); // notification budget resets
        Assert.Equal(0, service.GiveXp(game.Owner, 50));
        Assert.Equal(2, Chats.Count(c => c.Contains("Match XP is paused")));
        config.MinPlayersForXp = 0;

        service.XpMultiplier.Set(2f, 0, DateTimeOffset.UtcNow);
        Assert.Equal(20, service.GiveXp(game.Owner, 10));
        Assert.Contains(Chats, c => c.Contains("(2x event)"));
        Assert.Equal(10, service.GiveXp(game.Owner, 10, null, applyEventMultiplier: false));

        service.XpMultiplier.Reset();
        game.Bot[3] = true;
        game.Id[3] = 0;
        var bot = AttachLoaded(3, 0, bot: true);
        int chatsBefore = Chats.Count();
        Assert.Equal(50, service.GiveXp(game.Second, 50));
        Assert.Equal(50, bot.CurrentProgress.Xp);
        Assert.Equal(chatsBefore, Chats.Count()); // bots get no chat
        Assert.Equal(0, bot.MapSession.XpGained);

        session.CurrentRaceKey = "missing";
        Assert.Equal(0, service.GiveXp(game.Owner, 10)); // unknown race
        service.AttachSession(2, 102, false, "Loading", false, _ => { });
        Assert.Equal(0, service.GiveXp(game.Victim, 10)); // unloaded human
    }

    [Fact]
    public void GiveLevelsAndSetRaceLevel_ApplyAndTrim()
    {
        var session = AttachLoaded();
        var prog = session.CurrentProgress;
        prog.Level = 1;
        prog.Unused = 1;
        service.GiveLevels(game.Owner, 2);
        Assert.Equal((3, 3), (prog.Level, prog.Unused));
        Assert.Contains(Chats, c => c.Contains("LEVEL UP!"));
        service.GiveLevels(game.Owner, -1);
        Assert.Equal((2, 2), (prog.Level, prog.Unused));
        int saves = repo.Saves;
        service.GiveLevels(game.Second, 2); // no session
        Assert.Equal(saves, repo.Saves);

        prog.Level = 5;
        prog.Unused = 0;
        prog.Skills["bash"] = 3;
        prog.Skills["aura"] = 2;
        int resets = 0;
        service.OnSkillsReset += (_, _) => resets++;
        Assert.True(service.TrySetRaceLevel(game.Owner, 2, out int oldLevel, out int newLevel, out int removed, out string raceName));
        Assert.Equal((5, 2, "Alpha"), (oldLevel, newLevel, raceName));
        Assert.True(removed > 0);
        Assert.Equal(1, resets); // trimmed points tear down active effects
        Assert.Equal(prog.Level, prog.Unused + prog.Skills.Values.Sum());
        Assert.False(prog.Skills.ContainsKey("aura")); // required level 3 > 2

        // Raising the level removes nothing and does not fire the reset event.
        Assert.True(service.TrySetRaceLevel(game.Owner, 4, out _, out newLevel, out removed, out _));
        Assert.Equal((4, 0), (newLevel, removed));
        Assert.Equal(1, resets);
        // Clamped to the race's computed cap (bash 4 + aura 2).
        Assert.True(service.TrySetRaceLevel(game.Owner, 999, out _, out newLevel, out _, out _));
        Assert.Equal(6, newLevel);
    }

    [Fact]
    public void AwardKillXp_TeamKillSelfAndBotVictimRules()
    {
        var attacker = AttachLoaded();
        var victim = AttachLoaded(2, 102);
        config.KillXp = 30;
        config.KillBotXp = 5;
        config.KnifeXp = 13;
        config.HeadshotXp = 7;
        config.BonusXpPerLevelDiff = 0;
        config.MasteryKillThresholds = [];
        victim.CurrentProgress.Level = 1;

        service.AwardKillXp(game.Owner, game.Owner, "ak47", false); // self
        Assert.Equal(0, attacker.CurrentProgress.Xp);
        game.Teams[2] = CsTeam.Terrorist; // same team as attacker
        service.AwardKillXp(game.Owner, game.Victim, "ak47", false);
        Assert.Equal(0, attacker.CurrentProgress.Xp);
        config.FfaEnabled = true; // FFA counts team kills
        service.AwardKillXp(game.Owner, game.Victim, "knife", true);
        Assert.Equal(50, attacker.CurrentProgress.Xp); // 30 + 13 + 7
        config.FfaEnabled = false;
        game.Teams[2] = CsTeam.CounterTerrorist;

        game.Bot[2] = true;
        service.AwardKillXp(game.Owner, game.Victim, "ak47", false);
        Assert.Equal(55, attacker.CurrentProgress.Xp); // bot base XP
        game.Bot[2] = false;

        service.AwardKillXp(game.Second, game.Victim, "ak47", false); // no attacker session
        Assert.Equal(55, attacker.CurrentProgress.Xp);
    }

    [Fact]
    public void AwardKillXp_NemesisMarkingRevengeAndMasteryTier()
    {
        var attacker = AttachLoaded();
        var victim = AttachLoaded(2, 102);
        config.KillXp = 10;
        config.BonusXpPerLevelDiff = 0;
        config.NemesisKills = 2;
        config.NemesisBonusXp = 25;
        config.MasteryKillThresholds = [2];
        config.MasteryBankRewards = [3];
        attacker.CurrentProgress.Xp = 0;

        service.AwardKillXp(game.Owner, game.Victim, "ak47", false);
        Assert.Equal(10, attacker.CurrentProgress.Xp);
        service.AwardKillXp(game.Owner, game.Victim, "ak47", false); // nemesis marked + mastery tier
        Assert.Equal(20, attacker.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("is your nemesis"));
        Assert.Contains(Chats, c => c.Contains("Mastery unlocked"));
        Assert.Equal(3, attacker.BankLevel);
        Assert.Equal(1, attacker.CurrentProgress.MasteryTier);
        Assert.Equal(2, attacker.CurrentProgress.MasteryKills);

        // Victim kills their nemesis: revenge bonus on top of kill XP.
        victim.CurrentProgress.Xp = 0;
        service.AwardKillXp(game.Victim, game.Owner, "ak47", false);
        Assert.Equal(35, victim.CurrentProgress.Xp); // 10 + 25 revenge
        Assert.Contains(Chats, c => c.Contains("Revenge!"));
    }

    [Fact]
    public void MostWanted_StreakAnnouncementAndBountyClaim()
    {
        var attacker = AttachLoaded();
        AttachLoaded(2, 102);
        config.BountyStreakThreshold = 2;
        config.BountyXp = 40;
        config.KillXp = 10;
        config.BonusXpPerLevelDiff = 0;

        // Owner builds a 2-kill streak (victim is Second, then Victim).
        service.HandleMostWantedDeath(game.Owner, game.Second);
        Assert.Empty(game.Broadcasts);
        service.HandleMostWantedDeath(game.Owner, game.Victim);
        Assert.Contains(game.Broadcasts, b => b.Contains("MOST WANTED") && b.Contains("2-kill streak"));

        // Victim ends the streak and claims the bounty XP.
        int xpBefore = service.GetSessionBySlot(2)!.CurrentProgress.Xp;
        service.HandleMostWantedDeath(game.Victim, game.Owner);
        Assert.Contains(game.Broadcasts, b => b.Contains("Bounty claimed!") && b.Contains("(+40 XP)"));
        Assert.Equal(xpBefore + 40, service.GetSessionBySlot(2)!.CurrentProgress.Xp);

        // World death (no attacker) resets a streak without a bounty.
        service.HandleMostWantedDeath(game.Owner, game.Second);
        service.HandleMostWantedDeath(null, game.Owner);
        service.HandleMostWantedDeath(game.Victim, game.Owner);
        Assert.Single(game.Broadcasts, b => b.Contains("Bounty claimed!"));
        Assert.Equal(0, attacker.CurrentProgress.Xp); // bounty logic never pays the streak owner
    }

    [Fact]
    public void ReviveContracts_PaySurvivingReviverOnly()
    {
        AttachLoaded();
        AttachLoaded(2, 102);
        game.Teams[2] = CsTeam.Terrorist; // revive contracts are teammate-only
        config.ReviveContractXp = 30;
        service.RecordReviveContract(game.Owner, game.Victim);
        game.AliveSlots[2] = false; // revived teammate died anyway
        service.OnReviveContractPlayerDied(game.Victim);
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: false);
        Assert.Equal(0, service.GetSessionBySlot(1)!.CurrentProgress.Xp);

        game.AliveSlots[2] = true;
        service.RecordReviveContract(game.Owner, game.Victim);
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: false);
        Assert.Equal(30, service.GetSessionBySlot(1)!.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("support contract"));

        // Warmup evaluation clears contracts without paying.
        service.RecordReviveContract(game.Owner, game.Victim);
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: true);
        service.EvaluateReviveContractsAtRoundEnd(isWarmup: false);
        Assert.Equal(30, service.GetSessionBySlot(1)!.CurrentProgress.Xp);
        service.OnReviveContractPlayerLeft(game.Owner);
    }

    [Fact]
    public void Predictions_LockWhileDeadAndPayWinners()
    {
        var session = AttachLoaded();
        config.PredictionXp = 25;
        game.AliveSlots[1] = false;
        service.HandlePrediction(game.Owner, null, null); // usage hint
        Assert.Contains(Chats, c => c.Contains("!twin"));
        service.HandlePrediction(game.Owner, null, "banana");
        Assert.Contains(Chats, c => c.Contains("Invalid team"));
        service.HandlePrediction(game.Owner, (int)CsTeam.Terrorist, null);
        Assert.Contains(Chats, c => c.Contains("Prediction locked"));
        service.HandlePrediction(game.Owner, null, null); // shows locked pick
        Assert.Contains(Chats, c => c.Contains("Your prediction is locked"));
        service.HandlePrediction(game.Owner, (int)CsTeam.CounterTerrorist, null); // cannot change
        Assert.Contains(Chats, c => c.Contains("already locked"));

        service.EvaluatePredictionsAtRoundEnd(CsTeam.CounterTerrorist, isWarmup: false);
        Assert.Equal(0, session.CurrentProgress.Xp); // wrong pick pays nothing

        service.HandlePrediction(game.Owner, null, "t");
        service.EvaluatePredictionsAtRoundEnd(CsTeam.Terrorist, isWarmup: false);
        Assert.Equal(25, session.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("Prediction correct!"));

        game.AliveSlots[1] = true;
        service.HandlePrediction(game.Owner, (int)CsTeam.Terrorist, null);
        Assert.Contains(Chats, c => c.Contains("Only dead players"));
        service.MaybeHintPredictionOnDeath(game.Owner, isWarmup: false);
        service.MaybeHintPredictionOnDeath(game.Owner, isWarmup: false); // once per round
        Assert.Single(Chats, c => c.Contains("Predict the round winner while waiting"));
    }

    [Fact]
    public void TeamDiversity_FirstSpawnRaceCountsAndPaysEligibleTeam()
    {
        var owner = AttachLoaded();
        var victim = AttachLoaded(2, 102);
        game.Teams[2] = CsTeam.Terrorist; // same team as owner
        config.TeamDiversityBonus = true;
        config.TeamDiversityBonusXp = 15;
        config.TeamDiversityMinRaces = 2;
        service.RecordSpawnRaceForDiversity(game.Owner, "alpha", true, false);
        service.RecordSpawnRaceForDiversity(game.Owner, "gamma", true, false); // respawn never overwrites
        service.RecordSpawnRaceForDiversity(game.Victim, "gamma", true, false);
        service.EvaluateTeamDiversityAtRoundEnd(isWarmup: false);
        Assert.Equal(15, owner.CurrentProgress.Xp);
        Assert.Equal(15, victim.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("Team diversity bonus!"));

        // Warmup rounds record nothing and pay nothing.
        service.RecordSpawnRaceForDiversity(game.Owner, "alpha", true, isWarmup: true);
        service.EvaluateTeamDiversityAtRoundEnd(isWarmup: false);
        Assert.Equal(15, owner.CurrentProgress.Xp);
    }

    [Fact]
    public void DailyQuest_ProgressCompletionAndStatus()
    {
        var session = AttachLoaded();
        config.DailyQuestXp = 100;
        service.ShowDailyQuestStatus(game.Owner);
        Assert.NotEmpty(Chats);
        Assert.NotNull(service.BuildRoundStartQuestToastHtml(game.Owner));

        service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.HeadshotKill, isWarmup: false);
        Assert.Equal(0, session.CurrentProgress.Xp);
        Assert.True(session.ToDbRecords(dirtyRacesOnly: true).Races.Count > 0); // progress marked dirty
        for (int i = 0; i < 4; i++)
            service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.HeadshotKill, isWarmup: false);
        service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.ObjectivePlantOrDefuse, isWarmup: false);
        for (int i = 0; i < 5; i++)
            service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.Assist, isWarmup: false);
        Assert.Equal(0, session.CurrentProgress.Xp); // knife kill still missing
        service.RecordDailyQuestEvent(game.Owner, DailyQuestEvent.KnifeKill, isWarmup: false);
        Assert.Equal(2, session.RaceLevel); // 100 quest XP exactly levels up
        Assert.Equal(0, session.CurrentProgress.Xp);
        Assert.Contains(Chats, c => c.Contains("Daily Quest completed!"));

        service.ShowMapSessionStats(game.Owner);
        Assert.Contains(Chats, c => c.Contains("Alpha"));
        service.AttachSession(2, 102, false, "Loading", false, _ => { });
        service.ShowMapSessionStats(game.Victim);
        Assert.Contains(Chats, c => c.Contains("still loading"));
        service.ShowDailyQuestStatus(game.Victim);
        Assert.Null(service.BuildRoundStartQuestToastHtml(game.Victim));
    }

    [Fact]
    public void EnsureSession_BotLoadsInstantlyHumanHydratesFromDb()
    {
        game.Bot[3] = true;
        game.Id[3] = 0;
        service.EnsureSession(game.Second);
        Assert.True(service.GetSessionBySlot(3)!.IsLoaded);
        Assert.Equal("Player3", service.GetSessionBySlot(3)!.PlayerName);

        repo.LoadResult = new LoadedPlayerData
        {
            Player = new PlayerRecord { CurrentRace = "gamma", BankLevel = 7, LastConnect = 100 },
            Races = [new RaceRecord { RaceKey = "gamma", Level = 4, Xp = 20, Unused = 2 }],
        };
        repo.Rank = (1, 100, 4);
        int raceChanges = 0;
        service.OnRaceChanged += (_, _, _) => raceChanges++;
        game.AliveSlots[1] = true;
        service.EnsureSession(game.Owner);
        var session = service.GetSessionBySlot(1)!;
        Assert.False(session.IsLoaded);
        Assert.True(game.WaitForFrames());
        game.PumpFrames();
        Assert.True(session.IsLoaded);
        Assert.Equal("gamma", session.CurrentRaceKey);
        Assert.Equal(4, session.RaceLevel);
        Assert.Equal(7, session.BankLevel);
        Assert.Equal(1, raceChanges); // spawned before load on a different race
        Assert.True(SpinWait.SpinUntil(() =>
        {
            game.PumpFrames();
            return game.Broadcasts.Any(b => b.Contains("Rank #1/100"));
        }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void EnsureSession_NewPlayerGetsBankBonus()
    {
        repo.LoadResult = new LoadedPlayerData { Player = null };
        config.NewPlayerBankBonus = 15;
        service.EnsureSession(game.Owner);
        Assert.True(game.WaitForFrames());
        game.PumpFrames();
        var session = service.GetSessionBySlot(1)!;
        Assert.True(session.IsLoaded);
        Assert.Equal(15, session.BankLevel);
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Contains(Chats, c => c.Contains("bonus levels"));
        Assert.True(repo.Saves >= 1); // fresh profile persisted
    }

    [Fact]
    public void UnloadForgotten_RemovesSessionAndBlocksReattach()
    {
        var session = AttachLoaded();
        session.CurrentProgress.Skills["bash"] = 2;
        int resets = 0;
        service.OnSkillsReset += (_, _) => resets++;
        Assert.True(service.UnloadForgottenOnlineSession(game.Owner));
        Assert.Null(service.GetSessionBySlot(1));
        Assert.False(session.IsLoaded);
        Assert.Empty(session.CurrentProgress.Skills);
        Assert.Equal(1, resets);
        Assert.Contains(Chats, c => c.Contains("data has been deleted"));

        // Tombstone: spawn-time EnsureSession must not resurrect the profile.
        service.EnsureSession(game.Owner);
        Assert.Null(service.GetSessionBySlot(1));
        // Disconnect clears the tombstone for the next connection.
        service.OnPlayerDisconnect(game.Owner);
        repo.LoadResult = new LoadedPlayerData { Player = null };
        service.EnsureSession(game.Owner);
        Assert.NotNull(service.GetSessionBySlot(1));
        Assert.True(game.WaitForFrames());
        game.PumpFrames();

        game.Bot[3] = true;
        Assert.False(service.UnloadForgottenOnlineSession(game.Second)); // bots have no stored profile
    }

    [Fact]
    public void MapRestrictionsAndTeamLimits_BlockRaceChange()
    {
        var session = AttachLoaded();
        session.CurrentProgress.Level = 10;
        config.MapRaceRestrictions = new Dictionary<string, List<string>> { ["de_"] = ["gamma"] };
        game.Map = "de_dust2";
        Assert.True(service.RestrictedHere("gamma"));
        Assert.False(service.TryChangeRace(game.Owner, "gamma", false, out string feedback));
        Assert.Contains("disabled on de_dust2", feedback);
        Assert.True(service.TryChangeRace(game.Owner, "gamma", true, out _)); // admin force bypasses
        Assert.True(service.TryChangeRace(game.Owner, "alpha", true, out _));

        // Pending change to a now-restricted race is cancelled on spawn.
        session.PendingRaceKey = "gamma";
        service.TryApplyPendingRaceOnSpawn(game.Owner, session);
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Contains(Chats, c => c.Contains("Pending race change cancelled"));
        config.MapRaceRestrictions.Clear();

        // Team limit: victim already plays gamma on the owner's team.
        var victim = AttachLoaded(2, 102);
        game.Teams[2] = CsTeam.Terrorist;
        victim.CurrentRaceKey = "gamma";
        gamma.TeamLimit = 1;
        Assert.False(service.TryChangeRace(game.Owner, "gamma", false, out feedback));
        Assert.Contains("team limit", feedback);
        Assert.False(service.CheckTeamConstraintsForBot(game.Owner, gamma));
        gamma.TeamLimit = 0;
        gamma.RestrictTeam = (int)CsTeam.Terrorist;
        Assert.False(service.TryChangeRace(game.Owner, "gamma", false, out feedback));
        Assert.Contains("restricted for your team", feedback);
        Assert.False(service.CheckTeamConstraintsForBot(game.Owner, gamma));
        gamma.RestrictTeam = 0;
    }

    [Fact]
    public void ValidateAfterReload_MigratesRemovedRaceToFallback()
    {
        var session = AttachLoaded();
        session.CurrentRaceKey = "removed_race";
        session.PendingRaceKey = "also_removed";
        int changes = 0;
        service.OnRaceChanged += (_, _, _) => changes++;
        service.ValidateSessionRacesAfterReload();
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Null(session.PendingRaceKey);
        Assert.Equal(1, changes);
        Assert.True(repo.Saves >= 1); // loaded human migration persisted
    }

    [Fact]
    public void GetAlivePlayers_FiltersByTeamAndLife()
    {
        game.AliveSlots[3] = false;
        Assert.Equal([game.Owner, game.Victim], service.GetAlivePlayers());
        Assert.Equal([game.Owner], service.GetAlivePlayers(CsTeam.Terrorist));
        Assert.Equal([game.Victim], service.GetAlivePlayers(CsTeam.CounterTerrorist));
        game.Disconnected = true;
        Assert.Empty(service.GetAlivePlayers());
    }

    [Fact]
    public void ChangeRace_NextRoundQueuesPendingUntilSpawn()
    {
        var session = AttachLoaded();
        config.ChangeraceNextRound = true;
        Assert.True(service.TryChangeRace(game.Owner, "gamma", false, out string feedback));
        Assert.Contains("on next spawn", feedback);
        Assert.Equal("alpha", session.CurrentRaceKey);
        Assert.Equal("gamma", session.PendingRaceKey);
        service.TryApplyPendingRaceOnSpawn(game.Owner, session);
        Assert.Equal("gamma", session.CurrentRaceKey);

        config.ResetskillsNextRound = true;
        session.CurrentProgress.Level = 3;
        session.CurrentProgress.Skills["bash"] = 2;
        service.ResetSkills(game.Owner); // alive: deferred
        Assert.True(session.PendingSkillReset);
        Assert.Equal(2, session.CurrentProgress.Skills["bash"]);
        Assert.Contains(Chats, c => c.Contains("reset at the start of next round"));
    }
}
