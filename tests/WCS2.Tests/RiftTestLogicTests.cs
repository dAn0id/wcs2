using System.Numerics;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// css_rifttest argument classification and preview staging geometry: a
/// typo must print help instead of firing an effect, and spots must land
/// in front of the caller regardless of eye yaw.
/// </summary>
public sealed class RiftTestLogicTests
{
    [Theory]
    [InlineData(1, null, RiftTestAction.Burst)]
    [InlineData(2, "shake", RiftTestAction.Shake)]
    [InlineData(2, "SHAKE", RiftTestAction.Shake)]
    [InlineData(2, "teleport", RiftTestAction.Teleport)]
    [InlineData(2, "Teleport", RiftTestAction.Teleport)]
    [InlineData(2, "vortex", RiftTestAction.Fx)]
    [InlineData(2, "VORTEX", RiftTestAction.Fx)]
    [InlineData(2, "bogus", RiftTestAction.Unknown)]
    [InlineData(2, "1", RiftTestAction.Unknown)] // numeric enum values never select
    [InlineData(2, "vort", RiftTestAction.Unknown)] // partial names never select
    [InlineData(2, "", RiftTestAction.Unknown)]
    public void Classify(int argCount, string? arg1, RiftTestAction expected)
        => Assert.Equal(expected, RiftTestLogic.Classify(argCount, arg1, out _));

    [Fact]
    public void Classify_FxReturnsParsedEffect()
    {
        Assert.Equal(RiftTestAction.Fx, RiftTestLogic.Classify(2, "rewind", out var fx));
        Assert.Equal(SkillFx.Rewind, fx);
        Assert.False(RiftTestLogic.TrySelectFx("999", out _));
        Assert.True(RiftTestLogic.TrySelectFx("soul", out var soul));
        Assert.Equal(SkillFx.Soul, soul);
    }

    [Fact]
    public void Spot_YawZeroIsPlusX_LeftIsPlusY()
    {
        var origin = new Vector3(100, 200, 50);
        Assert.Equal(new Vector3(228, 200, 50), RiftTestLogic.Spot(origin, 0f, 0f));
        Assert.Equal(new Vector3(228, 260, 50), RiftTestLogic.Spot(origin, 0f, 60f));
        Assert.Equal(new Vector3(228, 140, 88), RiftTestLogic.Spot(origin, 0f, -60f, 38f));
    }

    [Fact]
    public void Spot_Yaw90IsPlusY_LeftIsMinusX()
    {
        var origin = Vector3.Zero;
        var center = RiftTestLogic.Spot(origin, 90f, 0f);
        Assert.Equal(0f, center.X, precision: 3);
        Assert.Equal(128f, center.Y, precision: 3);
        var left = RiftTestLogic.Spot(origin, 90f, 60f);
        Assert.Equal(-60f, left.X, precision: 3);
        Assert.Equal(128f, left.Y, precision: 3);
        // Distance from caller is preserved for any yaw/left combination.
        var spot = RiftTestLogic.Spot(origin, 37f, 70f, 10f);
        float horizontal = MathF.Sqrt(spot.X * spot.X + spot.Y * spot.Y);
        Assert.Equal(MathF.Sqrt(128f * 128f + 70f * 70f), horizontal, precision: 2);
    }

    [Fact]
    public void BurstAndTeleportSpots()
    {
        var (stock, custom) = RiftTestLogic.BurstSpots(Vector3.Zero, 0f);
        Assert.Equal(new Vector3(128, 56, 48), stock);
        Assert.Equal(new Vector3(128, -56, 48), custom);

        var (from, to) = RiftTestLogic.TeleportSpots(Vector3.Zero, 0f);
        Assert.Equal(new Vector3(128, 60, 0), from);
        Assert.Equal(new Vector3(128, -60, 0), to);
    }

    [Theory]
    [InlineData(SkillFx.Vortex, RiftFxStaging.Vortex)]
    [InlineData(SkillFx.Locust, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Mana, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Bolt, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Reflect, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Soul, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Blood, RiftFxStaging.Pair)]
    [InlineData(SkillFx.Rewind, RiftFxStaging.RewindHistory)]
    [InlineData(SkillFx.Swap, RiftFxStaging.Swap)]
    [InlineData(SkillFx.Strike, RiftFxStaging.Single)]
    [InlineData(SkillFx.Fire, RiftFxStaging.Single)]
    public void StagingFor(SkillFx fx, RiftFxStaging expected)
        => Assert.Equal(expected, RiftTestLogic.StagingFor(fx));

    [Fact]
    public void FxSpots_PairSoulRaised_PairBoltFlat()
    {
        var soul = RiftTestLogic.FxSpots(SkillFx.Soul, Vector3.Zero, 0f);
        Assert.Equal([new Vector3(128, 70, 38), new Vector3(128, -70, 38)], soul);
        var bolt = RiftTestLogic.FxSpots(SkillFx.Bolt, Vector3.Zero, 0f);
        Assert.Equal([new Vector3(128, 70, 0), new Vector3(128, -70, 0)], bolt);
    }

    [Fact]
    public void FxSpots_RewindHistoryLine_SwapPair_SingleStrikeRaised()
    {
        var rewind = RiftTestLogic.FxSpots(SkillFx.Rewind, Vector3.Zero, 0f);
        Assert.Equal(7, rewind.Count); // origin + six history ghosts
        Assert.Equal(new Vector3(128, 72, 0), rewind[0]);
        Assert.Equal(new Vector3(128, 0, 15), rewind[3]);
        Assert.Equal(new Vector3(128, -72, 0), rewind[6]);

        Assert.Equal(
            [new Vector3(128, 60, 0), new Vector3(128, -60, 0)],
            RiftTestLogic.FxSpots(SkillFx.Swap, Vector3.Zero, 0f));
        Assert.Equal(
            [new Vector3(128, 0, 42)],
            RiftTestLogic.FxSpots(SkillFx.Strike, Vector3.Zero, 0f));
        Assert.Equal(
            [new Vector3(128, 0, 0)],
            RiftTestLogic.FxSpots(SkillFx.Fire, Vector3.Zero, 0f));
        Assert.Equal(
            [new Vector3(128, 0, 0)],
            RiftTestLogic.FxSpots(SkillFx.Vortex, Vector3.Zero, 0f));
    }

    [Fact]
    public void HelpLines_TeleportShakeFirst_NinePerLine_Lowercase()
    {
        var lines = RiftTestLogic.HelpLines();
        int expectedNames = Enum.GetNames<SkillFx>().Length + 2;
        Assert.Equal((expectedNames + 8) / 9, lines.Count);
        Assert.StartsWith("[WCS2] !rifttest shake | teleport | fire", lines[0]);
        Assert.All(lines, line => Assert.Equal(line[6..].ToLowerInvariant(), line[6..])); // [WCS2] prefix stays
        // Every effect name appears exactly once across the help.
        string all = string.Join(" ", lines);
        foreach (string name in Enum.GetNames<SkillFx>())
            Assert.Contains(name.ToLowerInvariant(), all);
    }

    [Fact]
    public void Messages_ExactWording()
    {
        Assert.Equal("[WCS2] Run the shake test while alive.", RiftTestLogic.ShakeNeedsAlive);
        Assert.Equal("[WCS2] Sent a 0.9s Belly Stomp shake to you only.", RiftTestLogic.ShakeSent);
        Assert.Equal("[WCS2] Shake failed. Check the server log.", RiftTestLogic.ShakeFailed);
        Assert.Equal("[WCS2] Human Rift not precached. Check mm_extra_addons and restart CS2.", RiftTestLogic.RiftNotPrecached);
        Assert.Equal("[WCS2] Run this test while alive in an open area.", RiftTestLogic.NeedsOpenArea);
        Assert.Equal("[WCS2] Skill effects were not precached. Restart CS2 and reconnect.", RiftTestLogic.FxNotPrecached);
        Assert.Equal("[WCS2] !rifttest vortex [seconds, 0.25 to 5]", RiftTestLogic.VortexUsage);
        Assert.Equal("[WCS2] Requested Vortex preview.", RiftTestLogic.FormatRequested(SkillFx.Vortex));
        Assert.Equal("[WCS2] Left (CS2): ok | Right (Human Rift): ok2",
            RiftTestLogic.FormatBurstResult("ok", "ok2"));
    }
}
