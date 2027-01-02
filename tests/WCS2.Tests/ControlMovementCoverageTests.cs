using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;

namespace WCS2.Tests;

// Guard/refund/rollback branches of the control & movement primitives that the
// happy-path execution scenarios in PrimitiveExecutionTests do not reach.
// Every case asserts the observable contract: activation refund, feedback
// message, and that no gameplay effect was applied on a refused cast.
public sealed class ControlMovementCoverageTests
{
    private static IEnumerable<string> Chat(PrimitiveScenario game)
        => game.Invocations("PrintChat").Select(a => (string)a[1]!);
    private static IEnumerable<string> Center(PrimitiveScenario game)
        => game.Invocations("PrintCenter").Select(a => (string)a[1]!);

    // --- Freeze / AoE freeze ---

    [Fact]
    public void Freeze_UltimateImmunityRefundsAndNotifiesVictim()
    {
        var game = new PrimitiveScenario { Immune = true };
        var ctx = game.Cast("freeze", new { duration = 2 });
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("SetFreeze"));
        Assert.Contains(Chat(game), m => m.Contains("Ultimate Immunity blocked"));
    }

    [Fact]
    public void Freeze_FreezeImmunityAndStackingAreRefusedSilently()
    {
        var immune = new PrimitiveScenario { FreezeImmune = true };
        Assert.False(immune.Cast("freeze").Activated);
        Assert.Empty(immune.Invocations("SetFreeze"));

        var stacked = new PrimitiveScenario();
        stacked.Data[(2, SkillStateKeys.IsFrozen)] = true;
        Assert.False(stacked.Cast("freeze").Activated);
        Assert.Empty(stacked.Invocations("SetFreeze"));

        // prevent_stack=false explicitly re-freezes and refreshes the guard.
        var refreshed = new PrimitiveScenario();
        refreshed.Data[(2, SkillStateKeys.IsFrozen)] = true;
        Assert.True(refreshed.Cast("freeze", new { prevent_stack = false }).Activated);
        Assert.Single(refreshed.Invocations("SetFreeze"));
    }

    [Fact]
    public void Freeze_IceExpiryShattersAndClearsFlag()
    {
        var game = new PrimitiveScenario();
        game.Cast("freeze", new { duration = 2 }, skillKey: "frost_nova");
        var expiry = game.TimerFor("guard_is_frozen");
        game.Calls.Clear();
        expiry();
        Assert.Contains(game.Invocations("PlaySkillFx"), a => (SkillFx)a[0]! == SkillFx.Fracture);
        Assert.Equal(false, game.Invocations("SetCustomData").Last()[2]);
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("radius")]
    [InlineData("spectator")]
    [InlineData("empty")]
    public void AoEFreeze_InvalidCastIsRefunded(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { };
        switch (reason)
        {
            case "origin": game.OriginMissing = true; break;
            case "radius": parameters = new { radius = 0 }; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "empty": game.NoEnemies = true; break;
        }
        var ctx = game.Cast("aoe_freeze", parameters);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("SetFreeze"));
        if (reason == "empty")
            Assert.Contains(Chat(game), m => m.Contains("No enemies within range"));
    }

    [Fact]
    public void AoEFreeze_AllUltimateImmuneRefundsWithFeedback()
    {
        var game = new PrimitiveScenario { Immune = true };
        var ctx = game.Cast("aoe_freeze", new { damage = 30 });
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("DealDamage"));
        Assert.Empty(game.Invocations("SetFreeze"));
        Assert.Contains(Chat(game), m => m.Contains("immune to ultimates"));
    }

    [Fact]
    public void AoEFreeze_FreezeImmuneStillTakesDamageButIsNotFrozen()
    {
        var noDamage = new PrimitiveScenario { FreezeImmune = true };
        Assert.False(noDamage.Cast("aoe_freeze").Activated);
        Assert.Contains(Chat(noDamage), m => m.Contains("immune to freeze"));

        var game = new PrimitiveScenario { FreezeImmune = true };
        var ctx = game.Cast("aoe_freeze", new { damage = 25, sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        Assert.Equal(2, game.Invocations("DealDamage").Count());
        Assert.Empty(game.Invocations("SetFreeze"));
        // Per-enemy cue plus the caster cue.
        Assert.Equal(3, game.Invocations("PlaySound").Count());
    }

    [Fact]
    public void AoEFreeze_AlreadyFrozenEnemiesAreReportedNotRefrozen()
    {
        var game = new PrimitiveScenario();
        game.Data[(2, SkillStateKeys.IsFrozen)] = true;
        game.Data[(3, SkillStateKeys.IsFrozen)] = true;
        var ctx = game.Cast("aoe_freeze");
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("SetFreeze"));
        Assert.Equal(2, Chat(game).Count(m => m.Contains("already frozen")));
    }

    [Fact]
    public void AoEFreeze_FrostExpiryShattersEachEnemy()
    {
        var game = new PrimitiveScenario();
        game.Cast("aoe_freeze", new { duration = 2 }, skillKey: "frost_nova");
        var timers = game.Invocations("SchedulePlayerTimer")
            .Where(a => Equals(a[4], "guard_is_frozen"))
            .Select(a => (Action)a[2]!).ToList();
        Assert.Equal(2, timers.Count);
        game.Calls.Clear();
        foreach (var timer in timers) timer();
        Assert.Equal(2, game.Invocations("PlaySkillFx").Count(a => (SkillFx)a[0]! == SkillFx.Fracture));
        Assert.All(game.Invocations("SetCustomData"), a => Assert.Equal(false, a[2]));
    }

    // --- Push / teleport / dash ---

    [Fact]
    public void Push_UltimateImmunityRefunds()
    {
        var game = new PrimitiveScenario { Immune = true };
        var ctx = game.Cast("push");
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("PushPlayer"));
        Assert.Contains(Chat(game), m => m.Contains("Ultimate Immunity blocked"));
    }

    [Fact]
    public void Teleport_DeadCasterAndPushModeWithoutDestinationRefund()
    {
        var dead = new PrimitiveScenario { Dead = true };
        Assert.False(dead.Cast("teleport").Activated);
        Assert.Empty(dead.Invocations("TeleportToCrosshair"));

        var atCrosshair = new PrimitiveScenario { AimDistance = 0 };
        Assert.False(atCrosshair.Cast("teleport", new { mode = "push" }).Activated);
        Assert.Empty(atCrosshair.Invocations("PushPlayer"));
        Assert.Contains(Chat(atCrosshair), m => m.Contains("Teleport failed"));

        var noPoint = new PrimitiveScenario { CrosshairMissing = true };
        Assert.False(noPoint.Cast("teleport", new { mode = "push" }).Activated);
        Assert.Empty(noPoint.Invocations("PushPlayer"));
    }

    [Fact]
    public void Teleport_SafeLandingDrawsTrailBetweenOrigins()
    {
        var game = new PrimitiveScenario
        {
            OwnerOrigins = new Queue<Vector>([new Vector(0, 0, 0), new Vector(300, 0, 0)])
        };
        var ctx = game.Cast("teleport", new { sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        Assert.Single(game.Invocations("DrawJaggedLightning"));
        Assert.Single(game.Invocations("EmitSound"));
        Assert.Single(game.Invocations("DrawHelix"));
    }

    [Fact]
    public void DashAndAirDash_DeadTargetRefunds()
    {
        var dash = new PrimitiveScenario { Dead = true };
        Assert.False(dash.Cast("teleport_dash").Activated);
        Assert.Empty(dash.Invocations("Move"));

        var air = new PrimitiveScenario { Dead = true };
        Assert.False(air.Cast("air_dash").Activated);
        Assert.Empty(air.Invocations("SetAirDash"));
    }

    // --- Respawn / revive ---

    [Fact]
    public void Respawn_SpectatorAndRoundCapQueueNothing()
    {
        var spectator = new PrimitiveScenario { OwnerTeam = CsTeam.Spectator };
        spectator.Cast("respawn", new { delay = 1 });
        Assert.Empty(spectator.Invocations("AddTimer"));

        var capped = new PrimitiveScenario { RoundProcCountValue = 1 };
        capped.Cast("respawn", new { delay = 1, max_per_round = 1 });
        Assert.Empty(capped.Invocations("AddTimer"));
        Assert.Empty(capped.Invocations("IncrementRoundProcCount"));
    }

    [Fact]
    public void Respawn_CountdownTicksAndFinalTimerReviveDeadOwner()
    {
        var game = new PrimitiveScenario();
        game.Cast("respawn", new { delay = 3.5, max_per_round = 2 });
        Assert.Single(game.Invocations("IncrementRoundProcCount"));
        var timers = game.Invocations("AddTimer").Select(a => (Action)a[1]!).ToList();
        Assert.Equal(4, timers.Count); // countdown at 0.5/1.5/2.5 + final respawn
        Assert.Contains(Center(game), m => m.Contains("Respawning in 4"));

        game.Dead = true;
        game.Calls.Clear();
        timers[0]();
        Assert.Contains(Center(game), m => m.Contains("Respawning in 3"));
        timers[^1]();
        Assert.Single(game.Invocations("RespawnPlayer"));
        Assert.Contains(Center(game), m => m.Contains("reincarnated"));
    }

    [Fact]
    public void Revive_ShufflePicksOneAndStopsAtCount()
    {
        var game = new PrimitiveScenario { AllTeammates = true };
        var ctx = game.Cast("revive_teammate", new { count = 1, health = 55 });
        Assert.True(ctx.Activated);
        Assert.Single(game.Invocations("RespawnPlayer"));
    }

    [Fact]
    public void Revive_FailedRespawnRefunds()
    {
        var game = new PrimitiveScenario { Reviving = true, Blocked = true };
        var ctx = game.Cast("revive_teammate");
        Assert.False(ctx.Activated);
        Assert.Contains(Chat(game), m => m.Contains("Could not revive any teammate"));
    }

    // --- Rewind ---

    [Fact]
    public void Rewind_DeadOrMissingHistoryRefunds()
    {
        var dead = new PrimitiveScenario { Dead = true };
        Assert.False(dead.Cast("rewind").Activated);

        var noHistory = new PrimitiveScenario { RewindMissing = true };
        Assert.False(noHistory.Cast("rewind").Activated);
        Assert.Contains(Center(noHistory), m => m.Contains("Not enough time history"));
        Assert.Empty(noHistory.Invocations("TeleportSafe"));
    }

    [Fact]
    public void Rewind_HealthRestoreIsCappedAndAnnounced()
    {
        var game = new PrimitiveScenario { Health = 60 };
        var ctx = game.Cast("rewind", new
        {
            max_health_restore = 80,
            sound = "Gloves.Swish",
            message = "Rewound, healed {heal} HP"
        });
        Assert.True(ctx.Activated);
        var setHealth = Assert.Single(game.Invocations("SetHealth"));
        Assert.Equal(80, setHealth[1]); // snapshot HP 95 capped at 80
        Assert.Single(game.Invocations("PlaySound"));
        Assert.Contains(Center(game), m => m.Contains("healed 20 HP"));
    }

    // --- Vortex ---

    [Theory]
    [InlineData("dead")]
    [InlineData("no-center")]
    [InlineData("spectator")]
    [InlineData("immune")]
    [InlineData("empty")]
    public void Vortex_RefusedCastsRefund(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { mode = "self" };
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "no-center": game.CrosshairMissing = true; parameters = new { }; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "immune": game.Immune = true; break;
            case "empty": game.NoEnemies = true; break;
        }
        var ctx = game.Cast("vortex", parameters);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("Move"));
        if (reason == "no-center")
            Assert.Contains(Center(game), m => m.Contains("No valid target location"));
        if (reason == "immune")
            Assert.Contains(Chat(game), m => m.Contains("Ultimate Immunity blocked Vortex"));
        if (reason is "immune" or "empty")
            Assert.Contains(Center(game), m => m.Contains("No enemies within Vortex radius"));
    }

    [Fact]
    public void Vortex_SustainedPulseStopsAfterRaceChange()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("vortex", new { mode = "self", duration = 2, interval = 0.5, sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        Assert.Single(game.Invocations("PlaySound"));
        var tick = game.TimerFor("vortex_vortex");
        int moves = game.Invocations("Move").Count();

        game.Session.CurrentRaceKey = "other_race";
        tick();
        Assert.Equal(moves, game.Invocations("Move").Count());
        Assert.Contains(game.Invocations("CancelPlayerTimersBySlot"), a => Equals(a[1], "vortex_vortex"));
        tick(); // stopped latch: no further work or cancels
        Assert.Equal(moves, game.Invocations("Move").Count());
    }

    // --- Shadow step ---

    [Theory]
    [InlineData("dead")]
    [InlineData("spectator")]
    [InlineData("immune")]
    [InlineData("blocked")]
    public void ShadowStep_RefusedCastsRefund(string reason)
    {
        var game = new PrimitiveScenario();
        object parameters = new { };
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "immune": game.Immune = true; break;
            case "blocked":
                game.TeleportSafeResults = new Queue<bool>([false, false, false]);
                parameters = new { require_los = false };
                break;
        }
        var ctx = game.Cast("shadow_step", parameters);
        Assert.False(ctx.Activated);
        if (reason == "immune")
        {
            Assert.Contains(Center(game), m => m.Contains("immune to ultimates"));
            Assert.Contains(Chat(game), m => m.Contains("blocked Shadow Step"));
            Assert.Empty(game.Invocations("TeleportSafe"));
        }
        if (reason == "blocked")
        {
            Assert.Equal(3, game.Invocations("TeleportSafe").Count()); // rear + both flanks
            Assert.Contains(Center(game), m => m.Contains("No safe space behind target"));
        }
    }

    [Fact]
    public void ShadowStep_SuccessPlaysSound()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("shadow_step", new { sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        Assert.Single(game.Invocations("PlaySound"));
        Assert.Contains(Center(game), m => m.Contains("Shadow Stepped behind"));
    }

    // --- Swap position ---

    [Theory]
    [InlineData("dead")]
    [InlineData("spectator")]
    [InlineData("no-target")]
    [InlineData("immune")]
    public void Swap_RefusedCastsRefund(string reason)
    {
        var game = new PrimitiveScenario();
        bool noVictim = false;
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "no-target": game.NoEnemies = true; noVictim = true; break;
            case "immune": game.Immune = true; break;
        }
        var ctx = game.Cast("swap_position", noVictim: noVictim);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("TeleportSafe"));
        if (reason == "no-target")
            Assert.Contains(Center(game), m => m.Contains("Aim at an enemy in range to swap"));
        if (reason == "immune")
        {
            Assert.Contains(Center(game), m => m.Contains("immune to ultimates"));
            Assert.Contains(Chat(game), m => m.Contains("blocked Position Swap"));
        }
    }

    [Fact]
    public void Swap_SecondTeleportFailureRollsOwnerBack()
    {
        // Owner lands on target spot, target cannot move, safe rollback also
        // fails -> raw Move restores the owner and the cast is refunded.
        var game = new PrimitiveScenario
        {
            TeleportSafeResults = new Queue<bool>([true, false, false])
        };
        var ctx = game.Cast("swap_position");
        Assert.False(ctx.Activated);
        var move = Assert.Single(game.Invocations("Move"));
        var dest = Assert.IsType<Vector>(move[1]);
        Assert.Equal(0f, dest.X); // owner's original origin
        Assert.Contains(Center(game), m => m.Contains("Position swap failed"));
    }

    [Fact]
    public void Swap_TargetFirstVacatesTightSpot()
    {
        var game = new PrimitiveScenario
        {
            TeleportSafeResults = new Queue<bool>([false, true, true])
        };
        var ctx = game.Cast("swap_position", new { sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        var moves = game.Invocations("TeleportSafe").ToArray();
        Assert.Equal(3, moves.Length);
        Assert.Same(game.GetAlivePawn(game.Victim), moves[0][4]);
        Assert.Same(game.GetAlivePawn(game.Owner), moves[1][4]);
        Assert.Null(moves[2][4]);
        Assert.Equal(2, game.Invocations("PlaySound").Count()); // both players hear it
        Assert.Contains(Center(game), m => m.Contains("Swapped positions with"));
    }

    [Fact]
    public void Swap_TargetFirstFailureRollsTargetBack()
    {
        var game = new PrimitiveScenario
        {
            TeleportSafeResults = new Queue<bool>([false, true, false, false])
        };
        var ctx = game.Cast("swap_position");
        Assert.False(ctx.Activated);
        var move = Assert.Single(game.Invocations("Move"));
        var dest = Assert.IsType<Vector>(move[1]);
        Assert.Equal(100f, dest.X); // victim's original origin
    }

    // --- Hex chicken / spirit walk ---

    [Theory]
    [InlineData("dead")]
    [InlineData("spectator")]
    [InlineData("no-target")]
    [InlineData("immune")]
    [InlineData("already-hexed")]
    public void Hex_RefusedCastsRefund(string reason)
    {
        var game = new PrimitiveScenario();
        bool noVictim = false;
        switch (reason)
        {
            case "dead": game.Dead = true; break;
            case "spectator": game.OwnerTeam = CsTeam.Spectator; break;
            case "no-target": game.NoEnemies = true; noVictim = true; break;
            case "immune": game.Immune = true; break;
            case "already-hexed": game.Hexed = true; break;
        }
        var ctx = game.Cast("hex_chicken", noVictim: noVictim);
        Assert.False(ctx.Activated);
        Assert.Empty(game.Invocations("SetHexChicken"));
        if (reason == "no-target")
            Assert.Contains(Center(game), m => m.Contains("Aim at an enemy in range to Hex"));
        if (reason == "immune")
            Assert.Contains(Chat(game), m => m.Contains("blocked Hex"));
        if (reason == "already-hexed")
            Assert.Contains(Center(game), m => m.Contains("already hexed"));
    }

    [Fact]
    public void Hex_BlankModelFallsBackAndFeathersFollowUntilExpiry()
    {
        var game = new PrimitiveScenario();
        var ctx = game.Cast("hex_chicken", new { duration = 2, model = " ", sound = "Gloves.Swish" });
        Assert.True(ctx.Activated);
        var hex = Assert.Single(game.Invocations("SetHexChicken"));
        Assert.Equal(HexChickenPrimitive.DefaultChickenModel, hex[4]);
        Assert.Equal(2, game.Invocations("PlaySound").Count());

        var feathers = game.TimerFor("hex_feathers");
        game.Hexed = true;
        game.Now += 1f; // 1s left: feather pulse, timer keeps running
        game.Calls.Clear();
        feathers();
        Assert.Single(game.Invocations("PlaySkillFx"));
        Assert.Empty(game.Invocations("CancelPlayerTimersBySlot"));

        game.Now += 0.5f; // 0.5s left: last pulse cancels the timer
        feathers();
        Assert.Equal(2, game.Invocations("PlaySkillFx").Count());
        Assert.Single(game.Invocations("CancelPlayerTimersBySlot"));

        game.Now += 5f; // expired: cancels without another pulse
        feathers();
        Assert.Equal(2, game.Invocations("PlaySkillFx").Count());
        Assert.Equal(2, game.Invocations("CancelPlayerTimersBySlot").Count());
    }

    [Fact]
    public void SpiritWalk_DeadRefundsAndSoundPlaysOnSuccess()
    {
        var dead = new PrimitiveScenario { Dead = true };
        Assert.False(dead.Cast("spirit_walk").Activated);
        Assert.Empty(dead.Invocations("SetSpiritWalk"));

        var game = new PrimitiveScenario();
        Assert.True(game.Cast("spirit_walk", new { sound = "Gloves.Swish" }).Activated);
        Assert.Single(game.Invocations("PlaySound"));
    }
}
