using WCS2.Core;
using WCS2.Hud;
using Xunit;

namespace WCS2.Tests;

public partial class MenuWorkflowTests
{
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
        Assert.Single(view.Buffs.Where(x => x.Name=="Defense" && x.Value=="+20%"));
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