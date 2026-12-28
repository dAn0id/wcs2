using WCS2.Core;
using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
    [Fact]
    public void HudSettingsShowEightShopIconsWithoutChangingEquipment()
    {
        session.ItemHudEnabled = true;
        var live = SkillBarState.EquippedIcons(session, true);
        var demo = SkillBarState.EquippedIcons(session, true, hudSettings: true);
        Assert.Equal(8, demo.Distinct().Count());
        Assert.All(demo, icon => Assert.Equal(icon, ShopMenuSorter.Icon(icon[5..])));
        Assert.Equal(live, SkillBarState.EquippedIcons(session, true));
        Assert.Empty(SkillBarState.EquippedIcons(session, false, hudSettings: true));
        session.ItemHudEnabled = false;
        Assert.Empty(SkillBarState.EquippedIcons(session, true, hudSettings: true));
    }

    [Fact]
    public void HudSettingsFillFreeSlotsAndRespectOff()
    {
        session.CurrentRaceKey = "undead_scourge";
        var race = registry.GetRace(session.CurrentRaceKey)!;
        var state = new PlayerStateManager.TransientPlayerState();
        EffectsHud? Frame(bool sample) => EffectsHud.Capture(session,state,race,registry,null,0,false,100,sample);
        session.SkillsDisabled = true;
        Assert.Equal(EffectsHud.Capacity,Frame(true)!.Buffs.Count);
        Assert.Equal(EffectsHud.Capacity,Frame(true)!.Debuffs.Count);
        Assert.Empty(Frame(false)!.Buffs);
        Assert.Empty(Frame(false)!.Debuffs);
        session.SkillsDisabled = false;
        session.SetSkillLevel("vampiric_aura",8);
        Assert.Equal(Frame(false)!.Buffs,Frame(true)!.Buffs.Take(Frame(false)!.Buffs.Count));
        Assert.Contains(new EffectTile("drop","Drain","15%"),Frame(true)!.Buffs.Take(Frame(false)!.Buffs.Count));
        Assert.All(Frame(true)!.Debuffs, x=>Assert.Equal("Demo",x.Value));
        state.IsFrozen = true;
        Assert.Equal(Frame(false)!.Debuffs,Frame(true)!.Debuffs.Take(Frame(false)!.Debuffs.Count));
        Assert.Single(Frame(false)!.Debuffs);
        Assert.Equal(EffectsHud.Capacity,Frame(true)!.Debuffs.Select(t => t.Icon).Distinct().Count());
        Assert.Equal(EffectsHud.Capacity,Frame(true)!.Buffs.Count);
        session.EffectsHudEnabled = false;
        Assert.Null(Frame(true));
    }

    [Theory]
    [InlineData(1, "5%")]
    [InlineData(8, "15%")]
    public void EffectsHudUndeadDrainShowsTriggerChance(int rank, string chance)
    {
        session.CurrentRaceKey = "undead_scourge";
        session.SetSkillLevel("vampiric_aura", rank);
        var effects = EffectsHud.Capture(session, null, registry.GetRace(session.CurrentRaceKey)!,
            registry, null, 0, false, 100);
        Assert.Contains(new EffectTile("drop", "Drain", chance), effects!.Buffs);
    }
}

public class EffectsHudTests
{
    [Fact]
    public void DisabledMechanicsAreGreenOffTilesOnlyWhileActive()
    {
        var state = new PlayerStateManager.TransientPlayerState
        {
            FallDamageImmune = true, SilentFootsteps = true, NoRecoilEnabled = true
        };
        state.Timers.Add(new("norecoil_temp", null!, 0, false, 1, 10, 4));
        var view = EffectsHud.FromState(state, 12);
        Assert.Empty(view.Debuffs);
        Assert.Contains(new EffectTile("fall_dmg_immunity", "Fall", "OFF"), view.Buffs);
        Assert.Contains(new EffectTile("silent_footsteps", "Steps", "OFF"), view.Buffs);
        Assert.Contains(new EffectTile("target", "Recoil", "OFF", 50), view.Buffs);
        state.FallDamageImmune = state.SilentFootsteps = state.NoRecoilEnabled = false;
        Assert.Empty(EffectsHud.FromState(state, 14).Buffs);
    }

    [Fact]
    public void EffectiveTotalsAndClockFollowRefreshAndRemoval()
    {
        var s = new PlayerStateManager.TransientPlayerState { TargetGravity = .85f, EffectiveSpeed = 1.45f,
            TimedDamageMultiplier = 1.3f, TimedDamageAbsorb = .2f, VictimDamageAbsorb = .1f };
        s.Timers.Add(new("dmg_mult_temp",null!,0,false,1,10,10));
        s.Timers.Add(new("dot_burn",null!,0,false,1,12,4,5));
        var view = EffectsHud.FromState(s,15);
        Assert.Contains(view.Buffs, x => x.Name=="Speed" && x.Value=="+45%");
        Assert.Contains(view.Buffs, x => x.Name=="Gravity" && x.Value=="-15%");
        Assert.Contains(view.Buffs, x => x.Name=="Damage" && x.Value=="+30%" && x.Sweep==50);
        Assert.Single(view.Buffs, x => x.Name=="Defense" && x.Value=="+20%");
        Assert.Equal(75, Assert.Single(view.Debuffs).Sweep);
        s.Timers[0] = s.Timers[0] with { Start = 15 };
        s.TargetGravity = 1.25f;
        s.Timers.RemoveAt(1);
        view = EffectsHud.FromState(s,15);
        Assert.Equal("+25%",Assert.Single(view.Debuffs).Value);
        Assert.Contains(view.Buffs,x => x.Name=="Damage" && x.Sweep==0);
        s.Timers.Clear();
        s.TimedDamageMultiplier = 1;
        Assert.DoesNotContain(EffectsHud.FromState(s,20).Buffs,x => x.Name=="Damage");
    }

    [Fact]
    public void GrantArgumentsSkipCommandAndPreserveTarget()
    {
        string[] tokens = ["wcs_give_money", "Test", "Player", "5000"];
        Assert.Empty(WcsPlugin.CollectCommandArguments(1, _ => throw new InvalidOperationException()));
        var args = WcsPlugin.CollectCommandArguments(tokens.Length, i => tokens[i]);
        Assert.True(AdminGrantCommand.TryParse(args, tokens[0], int.MaxValue, out var query, out int amount, out _));
        Assert.Equal("Test Player",query);
        Assert.Equal(5000,amount);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(2000)]
    [InlineData(5000)]
    [InlineData(10000)]
    public void AdminMoneyRespectsAccountLimit(int amount)
    {
        var world = new PrimitiveScenario { Balance = 0 };
        Assert.Contains(amount, AdminGrantCommand.MoneyPresets);
        Assert.Equal(amount, AdminGrantCommand.GiveMoney(world, world.Owner, amount));
        Assert.Equal(amount, world.Balance);
        world.Balance = 15950;
        Assert.Equal(50, AdminGrantCommand.GiveMoney(world, world.Owner, amount));
        Assert.Equal(0, AdminGrantCommand.GiveMoney(world, world.Owner, amount));
        Assert.Equal(16000, world.Balance);
    }
}