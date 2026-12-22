using WCS2.Core;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class InspectAndAudioTests
{
    [Fact]
    public void InspectRequiresOptInAndNewPressOutsideMenus()
    {
        var session = new PlayerSession();
        Assert.False(session.PressedInspect(true, false));
        session.InspectUltimate = true;
        Assert.False(session.PressedInspect(false, false));
        Assert.False(session.PressedInspect(true, true));
        Assert.False(session.PressedInspect(true, false));
        Assert.False(session.PressedInspect(false, false));
        Assert.True(session.PressedInspect(true, false));
        Assert.False(session.PressedInspect(true, false));
        Assert.False(session.PressedInspect(false, false));
        Assert.True(session.PressedInspect(true, false));
    }

    [Theory]
    [InlineData("UI.XP.LevelUp", false, true)]
    [InlineData("UIPanorama.equip_musicKit", false, true)]
    [InlineData("HudChat.Message", false, true)]
    [InlineData("Weapon_Taser.ChargeReady", false, false)]
    [InlineData("Default.WalkJump", false, false)]
    [InlineData("Player.DamageHeadShotArmor.Victim", false, false)]
    [InlineData("sounds/common/talk.vsnd", true, false)]
    [InlineData("test.wav", true, false)]
    public void DistinguishFilesAndEvents(string value, bool file, bool ui)
    {
        Assert.True(EffectsService.IsValidSoundEvent(value));
        Assert.Equal(file, EffectsService.IsSoundFile(value));
        Assert.Equal(ui, EffectsService.IsUiSound(value));
    }
}
