using CounterStrikeSharp.API.Core;
using WCS2.Core;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Admin money grants (3.9.0): GiveMoney must credit at most the account's
/// remaining room and report only what actually landed, so the audit log and
/// the admin-facing message never claim money that was not credited.
/// </summary>
public sealed class AdminMoneyGrantTests
{
    private sealed class CashWorld : SkillWorld
    {
        internal int? Balance = 1000;
        internal int Room = 16000;
        internal int? CreditCap; // engine credits less than requested
        internal bool VanishAfterCredit;
        internal readonly List<int> Adjustments = [];

        public override int? Account(CCSPlayerController player) => Balance;
        public override int CashRoom(CCSPlayerController player) => Room;
        public override void AdjustCash(CCSPlayerController player, int delta)
        {
            Adjustments.Add(delta);
            Balance += CreditCap is { } cap ? Math.Min(delta, cap) : delta;
            if (VanishAfterCredit) Balance = null;
        }
    }

    private static readonly CCSPlayerController Target = FakeSkillWorld.Token<CCSPlayerController>();

    [Theory]
    [InlineData(0)]
    [InlineData(-500)]
    public void GiveMoney_NonPositiveRequestCreditsNothing(int requested)
    {
        var world = new CashWorld();
        Assert.Equal(0, AdminGrantCommand.GiveMoney(world, Target, requested));
        Assert.Empty(world.Adjustments);
        Assert.Equal(1000, world.Balance);
    }

    [Fact]
    public void GiveMoney_UnavailableAccountCreditsNothing()
    {
        var world = new CashWorld { Balance = null };
        Assert.Equal(0, AdminGrantCommand.GiveMoney(world, Target, 5000));
        Assert.Empty(world.Adjustments);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void GiveMoney_FullAccountCreditsNothing(int room)
    {
        var world = new CashWorld { Room = room };
        Assert.Equal(0, AdminGrantCommand.GiveMoney(world, Target, 5000));
        Assert.Empty(world.Adjustments);
    }

    [Fact]
    public void GiveMoney_CreditsRequestedAmountWhenRoomSuffices()
    {
        var world = new CashWorld { Balance = 1000, Room = 15000 };
        Assert.Equal(5000, AdminGrantCommand.GiveMoney(world, Target, 5000));
        Assert.Equal(new[] { 5000 }, world.Adjustments);
        Assert.Equal(6000, world.Balance);
    }

    [Fact]
    public void GiveMoney_CapsAtRemainingRoom()
    {
        var world = new CashWorld { Balance = 15500, Room = 500 };
        Assert.Equal(500, AdminGrantCommand.GiveMoney(world, Target, 10000));
        Assert.Equal(new[] { 500 }, world.Adjustments);
        Assert.Equal(16000, world.Balance);
    }

    [Fact]
    public void GiveMoney_ReportsOnlyWhatActuallyLanded()
    {
        // The engine may credit less than requested (account cap races);
        // the reported/audited amount is the observed balance delta.
        var world = new CashWorld { Balance = 1000, Room = 15000, CreditCap = 300 };
        Assert.Equal(300, AdminGrantCommand.GiveMoney(world, Target, 5000));
        Assert.Equal(1300, world.Balance);
    }

    [Fact]
    public void GiveMoney_AccountVanishingMidGrantReportsZero()
    {
        var world = new CashWorld { Balance = 1000, Room = 15000, VanishAfterCredit = true };
        Assert.Equal(0, AdminGrantCommand.GiveMoney(world, Target, 5000));
    }

    [Fact]
    public void MoneyResult_DistinguishesCreditedFromRefused()
    {
        Assert.Equal("Gave $5000 to Daniel.", AdminGrantCommand.MoneyResult("Daniel", 5000));
        Assert.Equal("No money credited to Daniel. Account unavailable or full.",
            AdminGrantCommand.MoneyResult("Daniel", 0));
    }

    [Fact]
    public void MoneyPresets_ArePositiveAscendingAndWithinAccountCap()
    {
        Assert.NotEmpty(AdminGrantCommand.MoneyPresets);
        Assert.All(AdminGrantCommand.MoneyPresets, amount => Assert.InRange(amount, 1, 16000));
        Assert.Equal(AdminGrantCommand.MoneyPresets.Order(), AdminGrantCommand.MoneyPresets);
        Assert.Equal(AdminGrantCommand.MoneyPresets.Distinct(), AdminGrantCommand.MoneyPresets);
    }

    [Fact]
    public void Parse_MoneyCommandAcceptsLargeAmountsButNotOverflow()
    {
        // wcs_give_money parses with int.MaxValue as its cap; the account room
        // is the real limit, applied in GiveMoney.
        Assert.True(AdminGrantCommand.TryParse(
            new[] { "Daniel", "100000" }, "wcs_give_money", int.MaxValue,
            out string query, out int amount, out _));
        Assert.Equal("Daniel", query);
        Assert.Equal(100000, amount);
        Assert.False(AdminGrantCommand.TryParse(
            new[] { "Daniel", "99999999999999999999" }, "wcs_give_money", int.MaxValue,
            out _, out _, out string error));
        Assert.Contains("Usage: wcs_give_money", error);
    }
}
