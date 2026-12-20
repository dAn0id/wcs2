using WCS2.Config;
using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

public sealed class ReviveContractTrackerTests
{
    private const ulong Medic = 76561198000000001;
    private const ulong MateA = 76561198000000002;
    private const ulong MateB = 76561198000000003;

    [Fact]
    public void DisabledWhenContractXpIsZeroOrNegative_TracksNothing()
    {
        var tracker = new ReviveContractTracker();
        Assert.False(tracker.RecordRevive(Medic, MateA, false, false, contractXp: 0));
        Assert.False(tracker.RecordRevive(Medic, MateA, false, false, contractXp: -10));
        Assert.Equal(0, tracker.ActiveReviverCount);

        var winners = tracker.EvaluateRoundEnd(new HashSet<ulong> { Medic, MateA });
        Assert.Empty(winners);
    }

    [Fact]
    public void BotsAndSelfReviveAreIgnored()
    {
        var tracker = new ReviveContractTracker();
        Assert.False(tracker.RecordRevive(Medic, MateA, reviverIsBot: true, revivedIsBot: false, contractXp: 15));
        Assert.False(tracker.RecordRevive(Medic, MateA, reviverIsBot: false, revivedIsBot: true, contractXp: 15));
        Assert.False(tracker.RecordRevive(Medic, Medic, reviverIsBot: false, revivedIsBot: false, contractXp: 15));
        Assert.Equal(0, tracker.ActiveReviverCount);
    }

    [Fact]
    public void SurvivingRevivedTeammateAwardsReviverOncePerRound_AndClearsState()
    {
        var tracker = new ReviveContractTracker();
        Assert.True(tracker.RecordRevive(Medic, MateA, false, false, contractXp: 15));
        Assert.True(tracker.RecordRevive(Medic, MateB, false, false, contractXp: 15));

        var teams = new Dictionary<ulong, int> { [Medic] = 2, [MateA] = 2, [MateB] = 2 };
        var winners = tracker.EvaluateRoundEnd(new HashSet<ulong> { MateA, MateB }, teams);

        // Paid strictly once even though both revived teammates survived
        Assert.Equal([Medic], winners);
        Assert.Equal(0, tracker.ActiveReviverCount);

        // Re-evaluating cannot double-pay
        Assert.Empty(tracker.EvaluateRoundEnd(new HashSet<ulong> { MateA, MateB }, teams));
    }

    [Fact]
    public void RevivedTeammateDeathCancelsContract()
    {
        var tracker = new ReviveContractTracker();
        tracker.RecordRevive(Medic, MateA, false, false, contractXp: 15);
        tracker.OnPlayerDeath(MateA);

        var winners = tracker.EvaluateRoundEnd(new HashSet<ulong> { Medic, MateA });
        Assert.Empty(winners);
    }

    [Fact]
    public void DisconnectOrTeamChangeCancelsContract()
    {
        var tracker = new ReviveContractTracker();
        tracker.RecordRevive(Medic, MateA, false, false, contractXp: 15);
        tracker.OnPlayerDisconnectOrTeamChange(MateA);
        Assert.Empty(tracker.EvaluateRoundEnd(new HashSet<ulong> { Medic, MateA }));

        // Team mismatch at round end also does not award
        tracker.RecordRevive(Medic, MateA, false, false, contractXp: 15);
        var mismatchedTeams = new Dictionary<ulong, int> { [Medic] = 2, [MateA] = 3 };
        Assert.Empty(tracker.EvaluateRoundEnd(new HashSet<ulong> { Medic, MateA }, mismatchedTeams));
    }

    [Fact]
    public void ClearResetsPendingContractsOnRoundOrMapChange()
    {
        var tracker = new ReviveContractTracker();
        tracker.RecordRevive(Medic, MateA, false, false, contractXp: 15);
        tracker.Clear();

        Assert.Equal(0, tracker.ActiveReviverCount);
        Assert.Empty(tracker.EvaluateRoundEnd(new HashSet<ulong> { Medic, MateA }));
    }

    [Fact]
    public void WcsConfig_ReviveContractXpDefaultsToZeroAndClampsTo100()
    {
        var defaults = new WcsConfig();
        Assert.Equal(0, defaults.ReviveContractXp);

        var warnings = new List<string>();
        var bad = new WcsConfig { ReviveContractXp = 250 };
        bad.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(ReviveContractTracker.MaxContractXp, bad.ReviveContractXp);
        Assert.Contains("revive_contract_xp", warnings);

        warnings.Clear();
        var neg = new WcsConfig { ReviveContractXp = -5 };
        neg.ValidateAndSanitize(onWarning: (k, _) => warnings.Add(k));
        Assert.Equal(0, neg.ReviveContractXp);
        Assert.Contains("revive_contract_xp", warnings);
    }
}
