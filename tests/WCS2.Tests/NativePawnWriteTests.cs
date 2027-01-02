using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Core;
using WCS2.Skills;
using Xunit;

namespace WCS2.Tests;

// PlayerStateManager native pawn writes driven through FakeSkillWorld: the
// layered speed/gravity/render state machines, timed expiry callbacks and
// tick enforcement assert on the exact values that would be written to the
// real pawn schema fields.
public sealed class NativePawnWriteTests
{
    private readonly FakeSkillWorld world = new();
    private readonly PlayerStateManager states;
    private readonly EffectsRecorder effects;

    public NativePawnWriteTests()
    {
        var (service, recorder) = EffectsRecorder.Create();
        effects = recorder;
        states = new PlayerStateManager(null!, service) { World = world };
    }

    [Fact]
    public void Speed_BaseAdditiveTimedAndMultipliersLayerAndExpire()
    {
        states.SetSpeed(world.Owner, 1.2f);
        Assert.Equal(1.2f, world.VelocityModifierWrites[^1], 3);
        states.SetSpeed(world.Owner, 0.1f, additive: true);
        Assert.Equal(1.3f, world.VelocityModifierWrites[^1], 3);
        // Base speed floors at 0.1.
        states.SetSpeed(world.Owner, -5f);
        Assert.Equal(0.2f, world.VelocityModifierWrites[^1], 3); // 0.1 base + 0.1 additive

        // Timed absolute slow overrides base+additive while active.
        states.SetSpeed(world.Owner, 0.5f, duration: 3f, source: "slow");
        Assert.Equal(0.5f, world.VelocityModifierWrites[^1], 3);
        // Timed additive stacks on top of the timed set.
        states.SetSpeed(world.Owner, 0.25f, additive: true, duration: 3f, source: "haste");
        Assert.Equal(0.75f, world.VelocityModifierWrites[^1], 3);

        states.SetSpeedMultiplier(world.Owner, "boots", 2f);
        Assert.Equal(1.5f, world.VelocityModifierWrites[^1], 3);
        // Multiplier clamps to [0.1, 3] and overall speed clamps to 3.
        states.SetSpeedMultiplier(world.Owner, "boots", 99f, duration: 2f);
        Assert.Equal(2.25f, world.VelocityModifierWrites[^1], 3);
        world.LastCallback(); // multiplier expiry
        Assert.Equal(0.75f, world.VelocityModifierWrites[^1], 3);

        states.ClearSpeedMultiplier(world.Owner, "boots"); // already gone: no write
        int writes = world.VelocityModifierWrites.Count;
        states.SetSpeedMultiplier(world.Owner, "  ", 2f); // blank source ignored
        Assert.Equal(writes, world.VelocityModifierWrites.Count);

        // Expiring the timed slow leaves the timed additive on base+additive.
        var slowTimer = world.Timers.First(t => t.Delay == 3f);
        slowTimer.Callback();
        Assert.Equal(0.45f, world.VelocityModifierWrites[^1], 3); // 0.2 + 0.25

        // Dead players get no writes.
        world.Alive.Remove(world.Owner);
        writes = world.VelocityModifierWrites.Count;
        states.SetSpeed(world.Owner, 2f);
        states.SetSpeedMultiplier(world.Owner, "x", 2f);
        Assert.Equal(writes, world.VelocityModifierWrites.Count);
    }

    [Fact]
    public void Gravity_BaseTimedLowestWinsAndMultipliersExpire()
    {
        states.SetGravity(world.Owner, 0.5f);
        Assert.Equal(0.5f, world.GravityWrites[^1], 3);
        states.SetGravity(world.Owner, 0.25f, duration: 4f, source: "lowgrav");
        Assert.Equal(0.25f, world.GravityWrites[^1], 3);
        // A second, higher timed override does not raise gravity (lowest wins).
        states.SetGravity(world.Owner, 2f, duration: 4f, source: "heavy");
        Assert.Equal(0.25f, world.GravityWrites[^1], 3);
        states.SetGravityMultiplier(world.Owner, "moon", 2f, duration: 1f);
        Assert.Equal(0.5f, world.GravityWrites[^1], 3);
        world.LastCallback(); // multiplier expiry
        Assert.Equal(0.25f, world.GravityWrites[^1], 3);
        // Expiring the lowest override falls back to the next timed override.
        world.Timers.First(t => t.Delay == 4f).Callback();
        Assert.Equal(2f, world.GravityWrites[^1], 3);
        // Permanent set clears its own timed override and clamps to [0.05, 4].
        states.SetGravity(world.Owner, 99f, source: "heavy");
        Assert.Equal(4f, world.GravityWrites[^1], 3);
        states.SetGravityMultiplier(world.Owner, "", 2f);
        Assert.Equal(4f, world.GravityWrites[^1], 3);
    }

    [Fact]
    public void Longjump_ScalesHorizontalVelocityOnJumpOnly()
    {
        states.OnPlayerJump(world.Owner); // no state yet
        states.SetLongjump(world.Owner, 1.5f);
        world.VelocityValue = new Vector(100, -50, 300);
        states.OnPlayerJump(world.Owner);
        Assert.Empty(world.Moves);
        world.TickCountValue++;
        states.OnTick();
        var move = Assert.Single(world.Moves);
        Assert.Null(move.Dest);
        Assert.Equal(150f, move.Vel.X, 3);
        Assert.Equal(-75f, move.Vel.Y, 3);
        Assert.Equal(300f, move.Vel.Z, 3);

        // Additive stacking clamps at 3.5; resetting to 1 disables the boost.
        world.FlagsValue = (uint)PlayerFlags.FL_ONGROUND;
        states.OnTick();
        world.FlagsValue = 0;
        states.SetLongjump(world.Owner, 99f, additive: true);
        states.OnPlayerJump(world.Owner);
        states.OnTick();
        Assert.Equal(350f, world.Moves[^1].Vel.X, 3);
        states.SetLongjump(world.Owner, 1f);
        int moves = world.Moves.Count;
        states.OnPlayerJump(world.Owner);
        states.OnTick();
        Assert.Equal(moves, world.Moves.Count);
        // Invalid player cannot arm longjump.
        states.SetLongjump(world.Stranger, 2f);
        Assert.Equal(1f, states.GetOrCreate(3).LongjumpMultiplier);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Longjump_WithoutEventTriggersOncePerTakeoff(bool pressedOnGround)
    {
        states.SetLongjump(world.Owner, 3f, additive: true);
        for (int jump = 1; jump <= 2; jump++)
        {
            world.FlagsValue = (uint)PlayerFlags.FL_ONGROUND;
            world.ButtonsValue = pressedOnGround ? PlayerButtons.Jump : 0;
            states.OnTick();
            world.FlagsValue = 0;
            world.ButtonsValue = pressedOnGround ? 0 : PlayerButtons.Jump;
            world.VelocityValue = new Vector(200, 0, 280);
            states.OnTick();
            Assert.Equal(jump, world.Moves.Count);
            Assert.Equal(700f, world.Moves[^1].Vel.X);
            Assert.Equal(280f, world.Moves[^1].Vel.Z);
            states.OnPlayerJump(world.Owner); // delayed event for the same jump
            states.OnTick();
            Assert.Equal(jump, world.Moves.Count);
        }
    }

    [Fact]
    public void Longjump_WaitsForAirborneVelocityAndIgnoresDuplicateEvents()
    {
        states.SetLongjump(world.Owner, 2f);
        world.FlagsValue = (uint)PlayerFlags.FL_ONGROUND;
        states.OnPlayerJump(world.Owner);
        states.OnTick();
        Assert.Empty(world.Moves);
        world.TickCountValue++;
        world.FlagsValue = 0;
        world.VelocityValue = new Vector(180, 0, 230);
        states.OnTick();
        states.OnPlayerJump(world.Owner);
        states.OnTick();
        Assert.Equal(360f, Assert.Single(world.Moves).Vel.X);
    }

    [Theory]
    [InlineData(200, -50, true)] // walking off a ledge
    [InlineData(200, 250, false)] // external upward impulse
    [InlineData(0, 250, true)] // stationary jump
    public void Longjump_RejectsStaleEventsAndNonRunningJumps(float x, float z, bool jump)
    {
        states.SetLongjump(world.Owner, 2f);
        world.FlagsValue = (uint)PlayerFlags.FL_ONGROUND;
        states.OnPlayerJump(world.Owner);
        states.OnTick();
        world.TickCountValue += 3;
        world.FlagsValue = 0;
        world.VelocityValue = new Vector(x, 0, z);
        world.ButtonsValue = jump ? PlayerButtons.Jump : 0;
        states.OnTick();
        world.ButtonsValue = PlayerButtons.Jump;
        world.VelocityValue = new Vector(200, 0, 100);
        states.OnTick();
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void Longjump_ResetDropsPendingEventBeforeRearming()
    {
        states.SetLongjump(world.Owner, 2f);
        states.OnPlayerJump(world.Owner);
        PlayerStateManager.ResetModifiers(states.GetOrCreate(world.Slot(world.Owner)), true);
        states.SetLongjump(world.Owner, 2f);
        world.VelocityValue = new Vector(200, 0, 220);
        states.OnTick();
        Assert.Empty(world.Moves);
    }

    [Fact]
    public void ColorAndInvisibility_LowestAlphaWinsGearFollowsAndExpiryRestores()
    {
        states.SetInvisibility(world.Owner, 100);
        // Pawn + both gear pieces get the render write.
        Assert.Equal(3, world.RenderWrites.Count);
        Assert.All(world.RenderWrites, w => Assert.Equal(100, w.Color.A));
        // Stacking a weaker passive cloak keeps the stronger alpha.
        states.SetInvisibility(world.Owner, 180);
        Assert.Equal(100, world.RenderWrites[^1].Color.A);
        states.SetInvisibility(world.Owner, 40);
        Assert.Equal(40, world.RenderWrites[^1].Color.A);

        // Timed tint: RGB from the newest override, alpha stays the minimum.
        states.SetColor(world.Owner, 255, 0, 0, a: 200, duration: 5f, source: "rage");
        Assert.Equal(Color.FromArgb(40, 255, 0, 0), world.RenderWrites[^1].Color);
        world.LastCallback();
        Assert.Equal(Color.FromArgb(40, 255, 255, 255), world.RenderWrites[^1].Color);

        // Full invisibility hides from enemy CheckTransmit; restoring unhides.
        states.SetInvisibility(world.Owner, 0);
        Assert.True(states.IsPlayerHiddenFromEnemies(1));
        Assert.True(states.HasAnyCheckTransmitFilters());
        var hidden = new List<int> { 99 };
        states.FillHiddenFromEnemySlots(hidden);
        Assert.Equal([1], hidden);
        states.SetColor(world.Owner, 300, -5, 128); // channels clamp
        Assert.Equal(Color.FromArgb(255, 255, 0, 128), world.RenderWrites[^1].Color);
        Assert.False(states.IsPlayerHiddenFromEnemies(1));
        states.FillHiddenFromEnemySlots(hidden);
        Assert.Empty(hidden);

        // Reapply only writes when a custom non-white render or speed is active.
        int writes = world.RenderWrites.Count;
        states.ReapplyRenderState(world.Owner);
        Assert.Equal(writes + 3, world.RenderWrites.Count);
        states.ReapplyRenderState(world.Stranger); // dead: nothing
        Assert.Equal(writes + 3, world.RenderWrites.Count);
    }

    [Fact]
    public void Glow_TimedExpiryAndClear()
    {
        states.SetGlow(world.Owner, Color.Red, duration: 2f);
        Assert.Equal((true, Color.Red), world.GlowWrites[^1]);
        Assert.True(states.GetOrCreate(1).IsGlowing);
        world.LastCallback();
        Assert.False(world.GlowWrites[^1].Enabled);
        Assert.False(states.GetOrCreate(1).IsGlowing);

        states.SetGlow(world.Owner, Color.Blue);
        states.ClearGlow(world.Owner);
        Assert.False(world.GlowWrites[^1].Enabled);
        states.ClearGlow(null!);
        world.Alive.Remove(world.Owner);
        int writes = world.GlowWrites.Count;
        states.SetGlow(world.Owner, Color.Green);
        Assert.Equal(writes, world.GlowWrites.Count);
    }

    [Fact]
    public void Freeze_ImmunityTimedUnfreezeAndMoveType()
    {
        states.SetFreezeImmune(world.Owner, true);
        states.SetFreeze(world.Owner, true, duration: 3f);
        Assert.Empty(world.MoveTypeWrites);
        Assert.False(states.GetOrCreate(1).IsFrozen);

        states.SetFreezeImmune(world.Owner, false);
        states.SetFreeze(world.Owner, true, duration: 3f);
        Assert.Equal(MoveType_t.MOVETYPE_NONE, world.MoveTypeWrites[^1]);
        world.LastCallback();
        Assert.Equal(MoveType_t.MOVETYPE_WALK, world.MoveTypeWrites[^1]);
        Assert.False(states.GetOrCreate(1).IsFrozen);

        states.SetMoveType(world.Owner, MoveType_t.MOVETYPE_FLY);
        Assert.Equal(MoveType_t.MOVETYPE_FLY, world.MoveTypeWrites[^1]);
        Assert.True(states.GetOrCreate(1).HasCustomMoveType);
        world.Alive.Remove(world.Owner);
        int writes = world.MoveTypeWrites.Count;
        states.SetFreeze(world.Owner, true);
        states.SetMoveType(world.Owner, MoveType_t.MOVETYPE_WALK);
        Assert.Equal(writes, world.MoveTypeWrites.Count);
    }

    [Fact]
    public void Cleanse_RemovesFreezeDotsSlowsAndGuardsButKeepsBuffs()
    {
        states.SetFreeze(world.Owner, true);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "dot_poison");
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "burn_tick_1");
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "keep_me");
        states.SetSpeedMultiplier(world.Owner, "aura_slow_2", 0.5f);
        states.SetSpeedMultiplier(world.Owner, "boots", 1.5f);
        states.SetSpeed(world.Owner, 0.6f, duration: 5f, source: "hex_slow");
        states.SetSpeed(world.Owner, 0.2f, additive: true, duration: 5f, source: "haste");
        var state = states.GetOrCreate(1);
        state.CustomData["is_frozen"] = true;
        state.CustomData["wcs2.cleanse_guards"] = new HashSet<string> { "freeze" };
        state.CustomData["freeze"] = true;
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "guard_freeze");
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "guard_is_frozen");

        states.Cleanse(world.Owner);

        Assert.False(state.IsFrozen);
        Assert.Equal(MoveType_t.MOVETYPE_WALK, world.MoveTypeWrites[^1]);
        Assert.DoesNotContain(state.Timers, t => t.Tag is "dot_poison" or "burn_tick_1"
            or "guard_freeze" or "guard_is_frozen");
        Assert.Contains(state.Timers, t => t.Tag == "keep_me");
        Assert.False(state.SpeedMultipliers.ContainsKey("aura_slow_2"));
        Assert.True(state.SpeedMultipliers.ContainsKey("boots"));
        Assert.False(state.TimedSpeedEffects.ContainsKey("hex_slow"));
        Assert.True(state.TimedSpeedEffects.ContainsKey("haste"));
        Assert.False(state.CustomData.ContainsKey("is_frozen"));
        Assert.False(state.CustomData.ContainsKey("freeze"));
        // Speed re-applied after cleansing: (1 + 0.2) * 1.5 = 1.8.
        Assert.Equal(1.8f, world.VelocityModifierWrites[^1], 3);

        states.Cleanse(world.Stranger); // dead/no state: no-op
    }

    [Fact]
    public void SilentFootsteps_IndexedUnindexedReindexAndClear()
    {
        // Pawn not spawned yet: unindexed, entity check falls back to a scan.
        states.SetSilentFootsteps(world.Owner, true);
        Assert.True(states.IsSilentFootsteps(1));
        Assert.True(states.HasAnySilentFootsteps());
        Assert.False(states.IsSilentFootstepsEntity(1234));
        world.PawnIndexValue = 1234;
        Assert.True(states.IsSilentFootstepsEntity(1234)); // scan indexes it
        Assert.True(states.IsSilentFootstepsEntity(1234)); // now O(1)
        Assert.False(states.IsSilentFootstepsEntity(999));
        Assert.False(states.IsSilentFootstepsEntity(0));

        // Respawn with a new pawn index re-indexes.
        world.PawnIndexValue = 2222;
        states.SetSilentFootsteps(world.Owner, true);
        Assert.False(states.IsSilentFootstepsEntity(1234));
        Assert.True(states.IsSilentFootstepsEntity(2222));

        states.SetSilentFootsteps(world.Owner, false);
        Assert.False(states.HasAnySilentFootsteps());
        Assert.False(states.IsSilentFootstepsEntity(2222));
        states.SetSilentFootsteps(world.Stranger, true); // invalid player ignored
        Assert.False(states.HasAnySilentFootsteps());
    }

    [Fact]
    public void CashNoBlockFovScaleAndHelmetWrites()
    {
        states.SetCash(world.Owner, 500);
        Assert.Equal(1500, world.CashWrites[^1]);
        states.SetCash(world.Owner, 99999);
        Assert.Equal(16000, world.CashWrites[^1]);
        states.SetCash(world.Owner, -5, add: false);
        Assert.Equal(0, world.CashWrites[^1]);
        world.CashValue = null;
        states.SetCash(world.Owner, 100);
        Assert.Equal(3, world.CashWrites.Count);

        states.SetNoBlock(world.Owner, true);
        Assert.Equal((byte)CollisionGroup.COLLISION_GROUP_DISSOLVING, world.CollisionGroupWrites[^1]);
        states.SetNoBlock(world.Owner, false);
        Assert.Equal((byte)CollisionGroup.COLLISION_GROUP_PLAYER, world.CollisionGroupWrites[^1]);
        world.HasCollisionValue = false;
        states.SetNoBlock(world.Owner, true);
        Assert.Equal(2, world.CollisionGroupWrites.Count);
        Assert.False(states.GetOrCreate(1).NoBlockEnabled);
        world.HasCollisionValue = true;

        states.SetFov(world.Owner, 110, duration: 2f);
        Assert.Equal(110u, world.FovWrites[^1]);
        Assert.True(states.GetOrCreate(1).HasCustomFov);
        world.LastCallback();
        Assert.Equal(90u, world.FovWrites[^1]);
        Assert.False(states.GetOrCreate(1).HasCustomFov);
        states.SetFov(world.Owner, 90);
        Assert.False(states.GetOrCreate(1).HasCustomFov);

        states.SetScale(world.Owner, 1.5f);
        Assert.Equal(1.5f, world.ScaleWrites[^1], 3);
        states.SetScale(world.Owner, 0.5f, durationSeconds: 2f);
        Assert.Equal(0.5f, world.ScaleWrites[^1], 3);
        world.LastCallback(); // restores base scale, still custom
        Assert.Equal(1.5f, world.ScaleWrites[^1], 3);
        Assert.True(states.GetOrCreate(1).HasCustomScale);
        states.SetScale(world.Owner, 99f); // clamps to 2
        Assert.Equal(2f, world.ScaleWrites[^1], 3);

        states.SetArmor(world.Owner, 100, giveHelmet: true);
        Assert.Equal(1, world.HelmetWrites);
        states.SetArmor(world.Owner, 100);
        Assert.Equal(1, world.HelmetWrites);
    }
}

// Composite effects (hex/spirit walk/disguise), lifecycle resets and the
// weapon-fire / 64Hz tick enforcement paths.
public sealed class NativePawnCompositeTests
{
    private readonly FakeSkillWorld world = new();
    private readonly PlayerStateManager states;
    private readonly EffectsRecorder effects;

    public NativePawnCompositeTests()
    {
        var (service, recorder) = EffectsRecorder.Create();
        effects = recorder;
        states = new PlayerStateManager(null!, service) { World = world };
    }

    [Fact]
    public void PropDisguise_CreateHidesPlayerClearRestoresAndFailureKeepsVisible()
    {
        states.SetColor(world.Owner, 255, 0, 0, a: 128, duration: 5f, source: "tint");
        states.SetPropDisguise(world.Owner, "models/props/crate.vmdl");
        Assert.Equal("models/props/crate.vmdl", world.LastPropModel);
        Assert.Equal(0, world.RenderWrites[^1].Color.A); // player model hidden
        Assert.True(states.IsEntityHiddenFromPlayer(world.PropIndexValue, 1));
        Assert.False(states.IsEntityHiddenFromPlayer(world.PropIndexValue, 2));
        Assert.True(states.HasAnyCheckTransmitFilters());
        var props = states.GetActiveDisguiseProps();
        Assert.Single(props);
        Assert.Equal(1, props[0].OwnerSlot);
        Assert.Same(world.Prop, props[0].Prop);

        states.ClearPropDisguise(world.Owner);
        Assert.Contains(world.Prop, world.RemovedEntities);
        Assert.Equal(255, world.RenderWrites[^1].Color.A);
        Assert.False(states.HasAnyCheckTransmitFilters());
        Assert.Empty(states.GetActiveDisguiseProps());

        // Creation failure must not hide the player.
        world.PropCreationFails = true;
        int renders = world.RenderWrites.Count;
        states.SetPropDisguise(world.Owner, "models/props/crate.vmdl");
        Assert.Equal(renders, world.RenderWrites.Count);
        Assert.Empty(states.GetActiveDisguiseProps());

        // Externally destroyed prop is pruned by the transmit query.
        world.PropCreationFails = false;
        states.SetPropDisguise(world.Owner, "models/props/crate.vmdl");
        world.ValidEntities.Remove(world.Prop);
        Assert.Empty(states.GetActiveDisguiseProps());
        Assert.False(states.HasAnyCheckTransmitFilters());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Hex_EnforcesKnifeOnCastAndTicksOnlyUntilExpiry(bool bot, bool knifeOnly)
    {
        world.Bot[1] = bot;
        states.SetHexChicken(world.Owner, 2f, knifeOnly: knifeOnly);
        Assert.Equal(knifeOnly ? 1 : 0, world.KnifeChecks.Count);
        Assert.Equal(knifeOnly && !bot ? 1 : 0, world.ClientCommands.Count);
        states.OnTick();
        Assert.Equal(knifeOnly ? 2 : 0, world.KnifeChecks.Count);
        world.LastCallback();
        states.OnTick();
        Assert.Equal(knifeOnly ? 2 : 0, world.KnifeChecks.Count);
    }

    [Fact]
    public void HexChicken_DisguiseKnifeSlotAndExpiry()
    {
        states.SetHexChicken(world.Owner, 5f, incomingDamageMultiplier: 99f);
        Assert.True(states.IsHexed(1));
        Assert.True(states.IsHexKnifeOnly(1));
        Assert.Equal(3f, states.GetIncomingDamageMultiplier(1), 3); // clamped
        Assert.Equal("models/chicken/chicken.vmdl", world.LastPropModel);
        Assert.Equal(["slot3"], world.ClientCommands);

        world.LastCallback(); // expiry clears hex + disguise
        Assert.False(states.IsHexed(1));
        Assert.Equal(1f, states.GetIncomingDamageMultiplier(1), 3);
        Assert.Contains(world.Prop, world.RemovedEntities);
        Assert.Equal(255, world.RenderWrites[^1].Color.A);

        // Bots get no client command; custom model and knifeOnly=false honored.
        world.Bot[2] = true;
        states.SetHexChicken(world.Victim, 5f, knifeOnly: false, chickenModel: "models/custom.vmdl");
        Assert.Equal("models/custom.vmdl", world.LastPropModel);
        Assert.Single(world.ClientCommands);
        Assert.False(states.IsHexKnifeOnly(2));

        states.SetHexChicken(world.Stranger, 5f); // dead
        states.SetHexChicken(world.Owner, 0f); // no duration
        Assert.False(states.IsHexed(1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpiritWalk_ClearsHitTaggingUntilAttackOrExpiry(bool attack)
    {
        world.VelocityModifierValue = 0.35f;
        states.SetSpiritWalk(world.Owner, 2.4f, 1.7f, 40, true, Color.Cyan);
        Assert.Equal(1.7f, world.VelocityModifierValue, 3);

        // CS2 can apply the triggering hit after the pre-damage hook returns.
        world.VelocityModifierValue = 0.5f;
        states.OnTick();
        Assert.Equal(1.7f, world.VelocityModifierValue, 3);

        if (attack) states.CancelSpiritWalk(world.Owner);
        else world.LastCallback();
        Assert.Equal(1f, world.VelocityModifierValue, 3);
        world.VelocityModifierValue = 0.35f;
        states.SetSpeedMultiplier(world.Owner, "boots", 1.2f);
        states.OnTick();
        Assert.Equal(0.35f, world.VelocityModifierValue, 3);
    }

    [Fact]
    public void SpiritWalk_KeepsSkillSlowsEvenWhenCombinedSpeedIsNormal()
    {
        states.SetSpeedMultiplier(world.Owner, "slow", 0.8f);
        states.SetSpiritWalk(world.Owner, 2f, 1.25f, 40, true, Color.Cyan);
        world.VelocityModifierValue = 0.3f;
        states.OnTick();
        Assert.Equal(1f, world.VelocityModifierValue, 3);
        states.CancelSpiritWalk(world.Owner);
        Assert.Equal(0.8f, world.VelocityModifierValue, 3);
    }

    [Fact]
    public void SpiritWalk_StacksEffectsAndCancelRestores()
    {
        states.SetSpiritWalk(world.Owner, 4f, speedMultiplier: 1.5f, alpha: 60,
            breakOnAttack: true, tintColor: Color.Cyan);
        Assert.True(states.IsSpiritWalking(1));
        Assert.True(states.ShouldBreakSpiritWalkOnAttack(1));
        Assert.True(states.IsGodMode(world.Owner));
        Assert.True(states.GetOrCreate(1).NoBlockEnabled);
        Assert.Equal(60, world.RenderWrites[^1].Color.A);
        Assert.Equal(1.5f, world.VelocityModifierWrites[^1], 3);

        states.CancelSpiritWalk(world.Owner);
        Assert.False(states.IsSpiritWalking(1));
        Assert.False(states.IsGodMode(world.Owner));
        Assert.False(states.GetOrCreate(1).NoBlockEnabled);
        Assert.Equal(255, world.RenderWrites[^1].Color.A);
        Assert.Equal(1f, world.VelocityModifierWrites[^1], 3);
        Assert.Contains(effects.Calls, c => c.Method == "PlaySkillFx");
        states.CancelSpiritWalk(world.Owner); // already cancelled: no-op

        // Timed expiry cancels silently through the same path.
        states.SetSpiritWalk(world.Owner, 4f, 1.5f, 60, false, Color.Cyan);
        Assert.False(states.ShouldBreakSpiritWalkOnAttack(1));
        world.Timers[^1].Callback();
        Assert.False(states.IsSpiritWalking(1));

        states.SetSpiritWalk(world.Stranger, 4f, 1.5f, 60, false, Color.Cyan);
        Assert.False(states.IsSpiritWalking(3));
    }

    [Fact]
    public void TemporaryHealth_DeltaRefreshAndExpiryFloorsAtOne()
    {
        states.AddTemporaryHealth(world.Owner, 50, 5f, "buff");
        Assert.Equal(130, world.Hp[1]);
        // Refreshing with a smaller bonus removes only the difference.
        states.AddTemporaryHealth(world.Owner, 20, 5f, "buff");
        Assert.Equal(100, world.Hp[1]);
        // Same bonus again: no HP write.
        states.AddTemporaryHealth(world.Owner, 20, 5f, "buff");
        Assert.Equal(100, world.Hp[1]);
        world.Hp[1] = 10;
        world.LastCallback(); // expiry would kill: floors at 1
        Assert.Equal(1, world.Hp[1]);

        states.AddTemporaryHealth(world.Owner, 0, 5f, "x");
        states.AddTemporaryHealth(world.Owner, 10, 0f, "x");
        states.AddTemporaryHealth(world.Stranger, 10, 5f, "x");
        Assert.Equal(1, world.Hp[1]);
        // Blank tag uses the default bucket.
        states.AddTemporaryHealth(world.Owner, 30, 5f, "  ");
        Assert.Equal(31, world.Hp[1]);
        Assert.True(states.GetOrCreate(1).TempHealthBonuses.ContainsKey("default"));
    }

    [Fact]
    public void AirDash_ArmingSnapshotsButtonsAndTimedExpiry()
    {
        world.MovementButtonsValue = (ulong)PlayerButtons.Jump;
        states.SetAirDash(world.Owner, new AirDashConfig(Force: 700f));
        var state = states.GetOrCreate(1);
        Assert.Equal((ulong)PlayerButtons.Jump, state.AirDashPrevButtons);
        Assert.NotNull(state.PassiveAirDash);
        Assert.Equal(world.Now, state.AirDashArmedAt);

        states.SetAirDash(world.Owner, new AirDashConfig(Force: 900f), durationSeconds: 2f);
        Assert.NotNull(state.TimedAirDash);
        world.LastCallback();
        Assert.Null(state.TimedAirDash);
        Assert.NotNull(state.PassiveAirDash);

        states.SetAirDash(world.Stranger, new AirDashConfig());
        Assert.Null(states.GetOrCreate(3).PassiveAirDash);
    }

    [Fact]
    public void ResetTransientState_RestoresEveryNativeOverride()
    {
        states.SetSpeed(world.Owner, 1.4f);
        states.SetGravity(world.Owner, 0.5f);
        states.SetFov(world.Owner, 110);
        states.SetNoBlock(world.Owner, true);
        states.SetScale(world.Owner, 1.5f);
        states.SetInvisibility(world.Owner, 50);
        states.SetGlow(world.Owner, Color.Red);
        states.SetFreeze(world.Owner, true);
        states.TrackSpawnedEntity(world.Owner, world.Gear1);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "x");

        states.ResetTransientState(world.Owner);

        Assert.Equal(90u, world.FovWrites[^1]);
        Assert.Equal(1f, world.VelocityModifierWrites[^1], 3);
        Assert.Equal(1f, world.GravityWrites[^1], 3);
        Assert.Equal(MoveType_t.MOVETYPE_WALK, world.MoveTypeWrites[^1]);
        Assert.Equal((byte)CollisionGroup.COLLISION_GROUP_PLAYER, world.CollisionGroupWrites[^1]);
        Assert.Equal(1f, world.ScaleWrites[^1], 3);
        Assert.Equal(255, world.RenderWrites[^1].Color.A);
        Assert.False(world.GlowWrites[^1].Enabled);
        Assert.Contains(world.Gear1, world.RemovedEntities);
        Assert.NotEmpty(world.Cancelled);
        var state = states.GetOrCreate(1);
        Assert.False(state.HasCustomSpeed || state.HasCustomGravity || state.HasCustomRender
            || state.IsFrozen || state.NoBlockEnabled);
        Assert.Empty(state.Timers);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void BarbarianScale_DeathThenRaceSwitch_ResetsOnlyReusedPawn(bool reuse, bool boosted)
    {
        states.SetScale(world.Owner, 1.2f);
        if (boosted) states.SetScale(world.Owner, 1.28f, durationSeconds: 2f);
        int writes = world.ScaleWrites.Count;
        world.PawnEntityAliveValue = false;
        world.Alive.Remove(world.Owner);
        states.ResetTransientState(world.Owner); // death
        states.ResetTransientState(world.Owner); // race switch while dead
        Assert.Equal(writes, world.ScaleWrites.Count);

        if (!reuse) world.PawnRawValue++;
        world.PawnEntityAliveValue = true;
        world.Alive.Add(world.Owner);
        states.ResetTransientState(world.Owner); // spawn as an unscaled race
        Assert.Equal(writes + (reuse ? 1 : 0), world.ScaleWrites.Count);
        if (reuse) Assert.Equal(1f, world.ScaleWrites[^1]);
        states.ResetTransientState(world.Owner);
        Assert.Equal(writes + (reuse ? 1 : 0), world.ScaleWrites.Count);
    }

    [Fact]
    public void ResetTransientState_DeadPawnDefersRenderResetAndDisconnectDropsState()
    {
        states.SetInvisibility(world.Owner, 0);
        // Corpse pawn: render reset is deferred via PendingRenderReset.
        world.PawnEntityAliveValue = false;
        int renders = world.RenderWrites.Count;
        states.ResetTransientState(world.Owner);
        Assert.Equal(renders, world.RenderWrites.Count);
        var state = states.GetOrCreate(1);
        Assert.NotNull(state.PendingRenderReset);
        Assert.Equal(world.PawnRawValue, state.PendingRenderReset!.Value.Pawn);

        // Next spawn reset with the stale translucent render still on the pawn
        // (matching pending entry) forces the opaque reset write.
        world.PawnEntityAliveValue = true;
        world.RenderValue = Color.FromArgb(0, 255, 255, 255);
        states.ResetTransientState(world.Owner);
        Assert.Equal(255, world.RenderWrites[^1].Color.A);
        Assert.Null(state.PendingRenderReset);

        states.SetGodMode(world.Owner, true);
        states.ResetTransientState(world.Owner, isDisconnect: true);
        Assert.False(states.IsGodMode(world.Owner));
        states.ResetTransientState(world.Stranger); // invalid: no-op
    }

    [Fact]
    public void ResetBySlotAndMapChange_ClearTimersEntitiesAndCounters()
    {
        states.SetSilentFootsteps(world.Owner, true);
        states.SetInvisibility(world.Owner, 0);
        states.TrackSpawnedEntity(world.Owner, world.Gear2);
        states.SchedulePlayerTimer(world.Owner, 5f, () => { }, tag: "x");
        states.RecordWcsDamageDealt(victimSlot: 2, attackerSlot: 1, 30f, "skill");

        states.ResetTransientStateBySlot(1);
        Assert.Contains(world.Gear2, world.RemovedEntities);
        Assert.False(states.HasAnySilentFootsteps());
        Assert.False(states.HasAnyCheckTransmitFilters());
        // Attacker removed from other players' damage recaps.
        Assert.Equal((0f, 0f, null), states.GetAndClearWcsDamageRecap(2, 1));
        states.ResetTransientStateBySlot(99); // unknown slot: no-op

        states.SetInvisibility(world.Victim, 0);
        states.SetRewindTracking(2, true);
        states.ResetAllOnMapChange();
        Assert.False(states.HasAnyCheckTransmitFilters());
        Assert.False(states.TryGetRewindSnapshot(world.Victim, 1f, out _));
    }

    [Fact]
    public void OnWeaponFire_ClipPendingRecoilAndAttackSpeedCompression()
    {
        states.SetClipMultiplier(world.Owner, 99f); // clamps to 5, keeps max
        states.SetClipMultiplier(world.Owner, 1.2f);
        Assert.Equal(5f, states.GetOrCreate(1).ClipMultiplier, 3);
        states.SetNoRecoil(world.Owner, true);
        states.SetAttackSpeed(world.Owner, 2f);
        world.NextAttackTickValue = world.TickCountValue + 20;

        states.OnWeaponFire(world.Owner);
        var state = states.GetOrCreate(1);
        Assert.Equal(1, state.PendingShots[world.WeaponRaw]);
        Assert.Equal((30, 90), state.LastAmmoByWeaponHandle[world.WeaponRaw]);
        Assert.Equal(1, world.SuppressRecoilCalls);
        Assert.Equal(world.TickCountValue + 10, world.NextAttackTickWrites[^1]);

        // Second shot keeps the original ammo snapshot, pending count grows.
        world.Clip = 29;
        states.OnWeaponFire(world.Owner);
        Assert.Equal(2, state.PendingShots[world.WeaponRaw]);
        Assert.Equal((30, 90), state.LastAmmoByWeaponHandle[world.WeaponRaw]);

        // Attack tick already imminent: no compression write.
        world.NextAttackTickValue = world.TickCountValue + 2;
        int writes = world.NextAttackTickWrites.Count;
        states.OnWeaponFire(world.Owner);
        Assert.Equal(writes, world.NextAttackTickWrites.Count);

        // No/invalid weapon and unknown players are no-ops.
        world.WeaponPresent = false;
        states.OnWeaponFire(world.Owner);
        world.WeaponPresent = true;
        world.WeaponValid = false;
        world.ValidEntities.Remove(world.Weapon);
        states.OnWeaponFire(world.Owner);
        states.OnWeaponFire(world.Stranger);
        Assert.Equal(3, world.SuppressRecoilCalls);
    }
}

// 64Hz tick enforcement: speed/gravity correction, jetpack, extended-clip
// reconciliation, air-dash and rewind sampling.
public sealed class NativePawnTickTests
{
    private readonly FakeSkillWorld world = new();
    private readonly PlayerStateManager states;
    private readonly EffectsRecorder effects;

    public NativePawnTickTests()
    {
        var (service, recorder) = EffectsRecorder.Create();
        effects = recorder;
        states = new PlayerStateManager(null!, service) { World = world };
    }

    [Theory]
    [InlineData(false, 1.45f)]
    [InlineData(true, 0.15f)]
    [InlineData(true, 0.01f)]
    public void Tick_PermanentBoostReturnsAfterHitsWithoutEquip(bool additive, float value)
    {
        states.SetSpeed(world.Owner, value, additive: additive);
        int writes = world.VelocityModifierWrites.Count;
        foreach (float hit in new[] { 0.6f, 0.95f, 0.4f, 0.999f })
        {
            world.VelocityModifierValue = hit;
            states.OnTick();
            states.ReapplyRenderState(world.Owner);
            Assert.Equal(writes, world.VelocityModifierWrites.Count);
        }

        world.VelocityModifierValue = 1f;
        for (int i = 0; i < 128; i++) states.OnTick();
        Assert.Equal(additive ? 1f + value : value, world.VelocityModifierValue, 3);
        Assert.Equal(writes + 1, world.VelocityModifierWrites.Count);
    }

    [Fact]
    public void Tick_TimedSlowCapsBoostAndExpiryRespectsStrongerHit()
    {
        states.SetSpeed(world.Owner, 1.45f);
        states.SetSpeed(world.Owner, 0.6f, duration: 3f, source: "slow");
        world.VelocityModifierValue = 1f;
        states.OnTick();
        Assert.Equal(0.6f, world.VelocityModifierValue);
        world.VelocityModifierValue = 0.35f;
        states.OnTick();
        world.LastCallback();
        states.OnTick();
        Assert.Equal(0.35f, world.VelocityModifierValue);
        world.VelocityModifierValue = 1f;
        states.OnTick();
        Assert.Equal(1.45f, world.VelocityModifierValue);
    }

    [Fact]
    public void Tick_SpeedEnforceCorrectsDriftBothWays()
    {
        states.SetSpeedMultiplier(world.Owner, "slow", 0.5f);
        world.VelocityModifierValue = 0.9f; // engine recovered toward 1
        states.OnTick();
        Assert.Equal(0.5f, world.VelocityModifierWrites[^1], 3);
        int writes = world.VelocityModifierWrites.Count;
        states.OnTick(); // already at desired: no write
        Assert.Equal(writes, world.VelocityModifierWrites.Count);

        states.SetSpeedMultiplier(world.Owner, "slow", 2f);
        world.VelocityModifierValue = 1.2f; // boost eroded
        states.OnTick();
        Assert.Equal(2f, world.VelocityModifierWrites[^1], 3);
    }

    [Fact]
    public void Tick_LadderExitRestoresCustomGravity()
    {
        states.SetGravity(world.Owner, 0.4f);
        world.MoveTypeValue = MoveType_t.MOVETYPE_LADDER;
        states.OnTick();
        Assert.True(states.GetOrCreate(1).WasOnLadder);
        int writes = world.GravityWrites.Count;
        world.MoveTypeValue = MoveType_t.MOVETYPE_WALK;
        states.OnTick();
        Assert.Equal(writes + 1, world.GravityWrites.Count);
        Assert.Equal(0.4f, world.GravityWrites[^1], 3);
        Assert.False(states.GetOrCreate(1).WasOnLadder);
    }

    [Fact]
    public void Tick_JetpackThrustWhileJumpHeld()
    {
        states.SetJetpack(world.Owner, true, thrust: 400f);
        world.ButtonsValue = PlayerButtons.Jump;
        world.VelocityValue = new Vector(10, 20, 100);
        states.OnTick();
        var move = Assert.Single(world.Moves);
        Assert.Equal(400f, move.Vel.Z, 3);
        Assert.Equal(10f, move.Vel.X, 3);
        // Already rising faster than thrust: velocity preserved.
        world.VelocityValue = new Vector(0, 0, 600);
        states.OnTick();
        Assert.Equal(600f, world.Moves[^1].Vel.Z, 3);
        // Jump released: no thrust.
        world.ButtonsValue = 0;
        int moves = world.Moves.Count;
        states.OnTick();
        Assert.Equal(moves, world.Moves.Count);
    }

    [Fact]
    public void Tick_NoRecoilSuppressesEveryTick()
    {
        states.SetNoRecoil(world.Owner, true);
        states.OnTick();
        states.OnTick();
        Assert.Equal(2, world.SuppressRecoilCalls);
        world.WeaponPresent = false;
        states.OnTick();
        Assert.Equal(2, world.SuppressRecoilCalls);
    }

    [Fact]
    public void Tick_ExtendedClipBoostsUnseenFullWeaponOnce()
    {
        states.SetClipMultiplier(world.Owner, 1.5f);
        world.Clip = 30; // full base magazine, never tracked
        states.OnTick();
        Assert.Equal(45, world.Clip);
        var state = states.GetOrCreate(1);
        Assert.Equal((45, 90), state.LastAmmoByWeaponHandle[world.WeaponRaw]);
        // Switch-back with a partially spent boosted clip must not re-boost.
        world.Clip = 30;
        states.OnTick();
        Assert.Equal(30, world.Clip);
    }

    [Fact]
    public void Tick_ExtendedClipReconcilesShotsEngineClamped()
    {
        states.SetClipMultiplier(world.Owner, 1.5f);
        var state = states.GetOrCreate(1);
        state.LastAmmoByWeaponHandle[world.WeaponRaw] = (45, 90);
        state.PendingShots[world.WeaponRaw] = 2;
        world.Clip = 30; // engine clamped the extended clip to base capacity
        states.OnTick();
        Assert.Equal(43, world.Clip); // 45 - 2 shots
        Assert.Equal(1, world.ClipNotifyCount);
        Assert.Equal((43, 90), state.LastAmmoByWeaponHandle[world.WeaponRaw]);
    }

    [Fact]
    public void Tick_ReloadCompletionReboostsAndReloadingRetainsSnapshot()
    {
        states.SetClipMultiplier(world.Owner, 1.5f);
        var state = states.GetOrCreate(1);
        state.LastAmmoByWeaponHandle[world.WeaponRaw] = (12, 90);
        world.Clip = 30;
        world.Reserve = 72; // reserve dropped: reload finished
        states.OnTick();
        Assert.Equal(45, world.Clip);

        // Mid-reload: no boost and the pre-reload snapshot is retained.
        state.LastAmmoByWeaponHandle[world.WeaponRaw] = (12, 90);
        world.Clip = 30;
        world.InReloadValue = true;
        states.OnTick();
        Assert.Equal(30, world.Clip);
        Assert.Equal((12, 90), state.LastAmmoByWeaponHandle[world.WeaponRaw]);
    }

    [Fact]
    public void Tick_AirDashGroundAirAndDirectionalLaunch()
    {
        var config = new AirDashConfig(Force: 800f, Cooldown: 4f, MinZ: 0.275f,
            AirPressDelay: 0.12f, GracePeriod: 0.2f, Sound: "dash.sound", Message: "dashed");
        world.MovementButtonsValue = 0;
        states.SetAirDash(world.Owner, config);
        var state = states.GetOrCreate(1);

        // On ground holding jump: arms the jumped-off flag, no dash.
        world.FlagsValue = (uint)PlayerFlags.FL_ONGROUND;
        world.MovementButtonsValue = (ulong)PlayerButtons.Jump;
        states.OnTick();
        Assert.True(state.AirDashJumpedOff);
        Assert.Empty(world.Moves);

        // Airborne, jump released, then pressed again after the delays: dash.
        world.FlagsValue = 0;
        world.MovementButtonsValue = 0;
        world.Now += 0.1f;
        states.OnTick();
        Assert.True(state.AirDashAirSince > 0);
        world.Now += 0.5f;
        world.MovementButtonsValue = (ulong)PlayerButtons.Jump;
        states.OnTick();
        var move = Assert.Single(world.Moves);
        Assert.Equal(800f, move.Vel.X, 1); // yaw 0: +X
        Assert.Equal(0.275f * 800f, move.Vel.Z, 1); // MinZ floor
        Assert.False(state.AirDashJumpedOff);
        Assert.Equal(world.Now + 4f, state.AirDashNextReadyAt, 3);
        Assert.Contains(effects.Calls, c => c.Method == "EmitSound");
        Assert.Contains(effects.Calls, c => c.Method == "PrintChat" && Equals(c.Args[1], "dashed"));

        // Cooldown blocks an immediate second dash.
        world.MovementButtonsValue = 0;
        states.OnTick();
        state.AirDashJumpedOff = true;
        world.MovementButtonsValue = (ulong)(PlayerButtons.Jump | PlayerButtons.Back);
        world.Now += 0.5f;
        states.OnTick();
        Assert.Single(world.Moves);

        // After cooldown, Back+Jump dashes backwards (-X).
        world.MovementButtonsValue = 0;
        states.OnTick();
        state.AirDashJumpedOff = true;
        world.Now += 4f;
        world.MovementButtonsValue = (ulong)(PlayerButtons.Jump | PlayerButtons.Back);
        states.OnTick();
        Assert.Equal(2, world.Moves.Count);
        Assert.Equal(-800f, world.Moves[^1].Vel.X, 1);
    }

    [Fact]
    public void Tick_RewindSamplingAndSnapshotLookup()
    {
        states.SetRewindTracking(1, true);
        states.OnTick(); // first sample at Now
        world.Now += 0.1f;
        states.OnTick(); // inside the 0.25s interval: no new sample
        world.OriginValue = new Vector(110, 20, 30);
        world.Now += 0.2f;
        states.OnTick(); // second sample
        Assert.True(states.TryGetRewindSnapshot(world.Owner, 0.3f, out var snapshot));
        Assert.Equal(10f, snapshot.Origin.X, 3); // closest to 0.3s ago
        Assert.Equal(80, snapshot.Health);
        // Too-recent history is rejected (needs >= 0.25s elapsed).
        world.Now = 10.24f;
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 0.25f, out _));
        states.ClearRewindHistory(world.Owner);
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 1f, out _));
        states.SetRewindTracking(1, false);
        Assert.False(states.TryGetRewindSnapshot(world.Owner, 1f, out _));
    }

    [Fact]
    public void Tick_DeadOrIdlePlayersAreSkipped()
    {
        states.OnTick(); // no states at all
        states.SetJetpack(world.Owner, true);
        world.Alive.Remove(world.Owner);
        world.ButtonsValue = PlayerButtons.Jump;
        states.OnTick();
        Assert.Empty(world.Moves);
        // State with nothing tick-relevant is fast-skipped.
        states.SetGodMode(world.Victim, true);
        states.OnTick();
        Assert.Empty(world.Moves);
    }
}

// Remaining branch coverage: render reapply with speed, timed-override
// replacement, silent-footsteps indexing variants, scale restore to 1.
public sealed class NativePawnBranchTests
{
    private readonly FakeSkillWorld world = new();
    private readonly PlayerStateManager states;

    public NativePawnBranchTests()
    {
        var (service, _) = EffectsRecorder.Create();
        states = new PlayerStateManager(null!, service) { World = world };
    }

    [Fact]
    public void ReapplyRenderState_AlsoReappliesCustomSpeed()
    {
        states.SetSpeed(world.Owner, 1.3f);
        int writes = world.VelocityModifierWrites.Count;
        states.ReapplyRenderState(world.Owner);
        Assert.Equal(writes + 1, world.VelocityModifierWrites.Count);
        Assert.Equal(1.3f, world.VelocityModifierWrites[^1], 3);
        // No custom render: no render writes.
        Assert.Empty(world.RenderWrites);
    }

    [Fact]
    public void SetColor_PermanentSetCancelsSameKeyTimedOverride()
    {
        states.SetColor(world.Owner, 255, 0, 0, duration: 5f, source: "tint");
        var timer = world.Timers[^1].Token;
        states.SetColor(world.Owner, 0, 255, 0, source: "tint");
        Assert.Contains(timer, world.Cancelled);
        Assert.Equal(Color.FromArgb(255, 0, 255, 0), world.RenderWrites[^1].Color);
        Assert.Empty(states.GetOrCreate(1).TimedRenderOverrides);
    }

    [Fact]
    public void SilentFootsteps_IndexedFromStartAndUnindexedClear()
    {
        world.PawnIndexValue = 4242;
        states.SetSilentFootsteps(world.Owner, true);
        Assert.True(states.IsSilentFootstepsEntity(4242));
        states.SetSilentFootsteps(world.Owner, false);
        Assert.False(states.IsSilentFootstepsEntity(4242));

        // Enabled before pawn spawn, cleared while still unindexed.
        world.PawnIndexValue = 0;
        states.SetSilentFootsteps(world.Owner, true);
        Assert.True(states.HasAnySilentFootsteps());
        states.SetSilentFootsteps(world.Owner, false);
        Assert.False(states.HasAnySilentFootsteps());
        Assert.False(states.IsSilentFootstepsEntity(4242));
    }

    [Fact]
    public void Scale_TimedExpiryBackToOneClearsCustomFlag()
    {
        states.SetScale(world.Owner, 0.5f, durationSeconds: 2f);
        Assert.True(states.GetOrCreate(1).HasCustomScale);
        world.LastCallback();
        Assert.Equal(1f, world.ScaleWrites[^1], 3);
        Assert.False(states.GetOrCreate(1).HasCustomScale);
    }
}
