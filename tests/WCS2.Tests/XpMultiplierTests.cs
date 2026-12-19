using WCS2.Core;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// WCS-18: Unit tests for runtime XP multiplier scaling, command argument parsing,
/// timed UTC expiry, and formatting helpers.
/// </summary>
public sealed class XpMultiplierTests
{
    [Theory]
    [InlineData(20, 1.0f, 20)]
    [InlineData(20, 2.0f, 40)]
    [InlineData(15, 1.5f, 23)]   // 22.5 rounds away from zero -> 23
    [InlineData(20, 0.5f, 10)]
    [InlineData(1, 0.1f, 1)]     // small positive XP never silently zeroes out
    [InlineData(2, 0.1f, 1)]
    [InlineData(0, 2.0f, 0)]     // non-positive XP stays 0
    [InlineData(-5, 2.0f, 0)]
    [InlineData(20, float.NaN, 20)]
    [InlineData(20, float.PositiveInfinity, 20)]
    public void Apply_ScalesGameplayXpCleanly(int baseXp, float multiplier, int expected)
    {
        Assert.Equal(expected, XpMultiplierState.Apply(baseXp, multiplier));
    }

    [Fact]
    public void TryParseArgs_StatusResetAndValidSet()
    {
        Assert.True(XpMultiplierState.TryParseArgs([], out var statusCmd, out _));
        Assert.Equal(XpMultiplierAction.Status, statusCmd.Action);

        Assert.True(XpMultiplierState.TryParseArgs(["reset"], out var resetCmd, out _));
        Assert.Equal(XpMultiplierAction.Reset, resetCmd.Action);

        Assert.True(XpMultiplierState.TryParseArgs(["1.0"], out var oneCmd, out _));
        Assert.Equal(XpMultiplierAction.Reset, oneCmd.Action);

        Assert.True(XpMultiplierState.TryParseArgs(["2.0"], out var unlimitedCmd, out _));
        Assert.Equal(XpMultiplierAction.Set, unlimitedCmd.Action);
        Assert.Equal(2.0f, unlimitedCmd.Multiplier);
        Assert.Equal(0, unlimitedCmd.DurationMinutes);

        Assert.True(XpMultiplierState.TryParseArgs(["1.5", "45"], out var timedCmd, out _));
        Assert.Equal(XpMultiplierAction.Set, timedCmd.Action);
        Assert.Equal(1.5f, timedCmd.Multiplier);
        Assert.Equal(45, timedCmd.DurationMinutes);
    }

    [Theory]
    [InlineData("0.05")]
    [InlineData("10.5")]
    [InlineData("abc")]
    [InlineData("NaN")]
    public void TryParseArgs_RejectsInvalidMultipliers(string raw)
    {
        Assert.False(XpMultiplierState.TryParseArgs([raw], out _, out string error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("2.0", "-5")]
    [InlineData("2.0", "99999")]
    [InlineData("2.0", "thirty")]
    public void TryParseArgs_RejectsInvalidDuration(string factor, string minutes)
    {
        Assert.False(XpMultiplierState.TryParseArgs([factor, minutes], out _, out string error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TimedMultiplier_ExpiresOnceAtUtcDeadline()
    {
        var state = new XpMultiplierState();
        var t0 = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);

        state.Set(2.0f, durationMinutes: 30, utcNow: t0);
        Assert.Equal(2.0f, state.GetEffectiveMultiplier(t0.AddMinutes(10)));
        Assert.False(state.CheckAndExpire(t0.AddMinutes(29)));
        Assert.Contains("2x", state.FormatStatus(t0.AddMinutes(15)));
        Assert.Contains("15m remaining", state.FormatStatus(t0.AddMinutes(15)));

        // Exactly at expiry: transitions once and returns true
        Assert.True(state.CheckAndExpire(t0.AddMinutes(30)));
        Assert.Equal(1.0f, state.GetEffectiveMultiplier(t0.AddMinutes(30)));
        // Subsequent checks do not re-trigger expiry broadcast
        Assert.False(state.CheckAndExpire(t0.AddMinutes(31)));
    }

    [Fact]
    public void UnlimitedMultiplier_DoesNotExpireUntilReset()
    {
        var state = new XpMultiplierState();
        var t0 = new DateTimeOffset(2026, 12, 19, 1, 0, 0, TimeSpan.Zero);

        state.Set(2.5f, durationMinutes: 0, utcNow: t0);
        Assert.False(state.CheckAndExpire(t0.AddDays(30)));
        Assert.Equal(2.5f, state.GetEffectiveMultiplier(t0.AddDays(30)));
        Assert.Contains("no time limit", state.FormatStatus(t0.AddDays(1)));

        Assert.True(state.Reset());
        Assert.False(state.Reset());
        Assert.Equal(1.0f, state.GetEffectiveMultiplier(t0.AddDays(30)));
    }
}
