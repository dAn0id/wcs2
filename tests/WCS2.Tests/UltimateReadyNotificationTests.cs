using WCS2.Services;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

public sealed class UltimateReadyNotificationTests
{
    [Fact]
    public void CooldownReadySoundEvent_PassesWhitelist()
    {
        Assert.True(EffectsService.IsValidSoundEvent(SkillExecutionEngine.CooldownReadySoundEvent));
    }

    [Theory]
    [InlineData("infobox", "chat", "infobox")]
    [InlineData("chat", "infobox", "chat")]
    [InlineData("off", "infobox", "off")]
    [InlineData("OFF", "chat", "off")]
    [InlineData("  Chat  ", "infobox", "chat")]
    [InlineData("", "infobox", "infobox")]
    [InlineData("", "chat", "chat")]
    [InlineData("", "off", "off")]
    [InlineData("   ", "chat", "chat")]
    [InlineData(null, "infobox", "infobox")]
    [InlineData("unknown", "chat", "chat")]
    [InlineData("", "", "infobox")]
    [InlineData(null, null, "infobox")]
    [InlineData("unknown", "invalid", "infobox")]
    public void ResolveUltimateNotificationMode_NormalizesAndInheritsServerDefault(
        string? playerPref, string? serverDefault, string expected)
    {
        string actual = SkillExecutionEngine.ResolveUltimateNotificationMode(playerPref, serverDefault);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShouldNotifyCooldownReady_Infobox_RespectsSoundToggle(bool soundEnabled)
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: true,
            isNowReady: true,
            isPlayerAlive: true,
            isSameRace: true,
            isSameRoundOrLife: true,
            modePref: "infobox",
            serverDefaultMode: "chat",
            soundEnabled: soundEnabled,
            out var decision);

        Assert.True(notify);
        Assert.Equal(new UltimateReadyDecision(SendInfobox: true, SendChat: false, PlaySound: soundEnabled), decision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShouldNotifyCooldownReady_Chat_RespectsSoundToggle(bool soundEnabled)
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: true,
            isNowReady: true,
            isPlayerAlive: true,
            isSameRace: true,
            isSameRoundOrLife: true,
            modePref: "chat",
            serverDefaultMode: "infobox",
            soundEnabled: soundEnabled,
            out var decision);

        Assert.True(notify);
        Assert.Equal(new UltimateReadyDecision(SendInfobox: false, SendChat: true, PlaySound: soundEnabled), decision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShouldNotifyCooldownReady_Off_SuppressesTextAndSound(bool soundEnabled)
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: true,
            isNowReady: true,
            isPlayerAlive: true,
            isSameRace: true,
            isSameRoundOrLife: true,
            modePref: "off",
            serverDefaultMode: "infobox",
            soundEnabled: soundEnabled,
            out var decision);

        Assert.False(notify);
        Assert.Equal(default(UltimateReadyDecision), decision);
    }

    [Theory]
    [InlineData("infobox", true, false)]
    [InlineData("chat", false, true)]
    public void ShouldNotifyCooldownReady_EmptyPref_InheritsServerDefault(
        string serverDefault, bool expectInfobox, bool expectChat)
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: true,
            isNowReady: true,
            isPlayerAlive: true,
            isSameRace: true,
            isSameRoundOrLife: true,
            modePref: "",
            serverDefaultMode: serverDefault,
            soundEnabled: true,
            out var decision);

        Assert.True(notify);
        Assert.Equal(new UltimateReadyDecision(expectInfobox, expectChat, PlaySound: true), decision);
    }

    [Fact]
    public void ShouldNotifyCooldownReady_ServerDefaultOff_SuppressesWhenPlayerInherits()
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: true,
            isNowReady: true,
            isPlayerAlive: true,
            isSameRace: true,
            isSameRoundOrLife: true,
            modePref: "",
            serverDefaultMode: "off",
            soundEnabled: true,
            out var decision);

        Assert.False(notify);
        Assert.Equal(default(UltimateReadyDecision), decision);
    }

    [Theory]
    [InlineData(false, true, true, true, true)]  // already ready (fresh spawn / reload)
    [InlineData(true, false, true, true, true)]  // cooldown still active
    [InlineData(true, true, false, true, true)]  // player dead / disconnected
    [InlineData(true, true, true, false, true)]  // switched race / skill unleveled
    [InlineData(true, true, true, true, false)]  // respawn / new round / reload
    public void ShouldNotifyCooldownReady_SuppressesNonTransitionOrStaleState(
        bool wasOnCooldown, bool isNowReady, bool isPlayerAlive, bool isSameRace, bool isSameRoundOrLife)
    {
        bool notify = SkillExecutionEngine.ShouldNotifyCooldownReady(
            wasOnCooldown: wasOnCooldown,
            isNowReady: isNowReady,
            isPlayerAlive: isPlayerAlive,
            isSameRace: isSameRace,
            isSameRoundOrLife: isSameRoundOrLife,
            modePref: "infobox",
            serverDefaultMode: "infobox",
            soundEnabled: true,
            out var decision);

        Assert.False(notify);
        Assert.Equal(default(UltimateReadyDecision), decision);
    }
}
