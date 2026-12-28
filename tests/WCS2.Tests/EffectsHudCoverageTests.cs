using System.Drawing;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Hud;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Xunit;
using State = WCS2.Core.PlayerStateManager.TransientPlayerState;
using Clock = WCS2.Core.PlayerStateManager.PlayerTimerEntry;

namespace WCS2.Tests;

// EffectsHud branches the menu workflow tests never reach: preview sample,
// max-health tile, crit/proc/leech passives, shield/regen/poison/resistance/
// stealth/temp-health tiles and the status-tile sweep clocks.
public sealed class EffectsHudCoverageTests
{
    private static readonly RaceRegistry EmptyRegistry = new(NullLogger.Instance);

    private static RaceDefinition Race(params SkillDefinition[] skills) =>
        new() { Key = "test_race", Skills = [.. skills] };

    private static SkillDefinition Skill(string key, float chance, params SkillActionConfig[] actions) =>
        new() { Key = key, Chances = [chance], Actions = [.. actions] };

    private static SkillActionConfig Action(string type, string? paramKey = null, string? paramJson = null)
    {
        var action = new SkillActionConfig { Type = type };
        if (paramKey != null)
            action.Params[paramKey] = JsonDocument.Parse(paramJson!).RootElement.Clone();
        return action;
    }

    private static Clock Timer(string tag, float start = 0, float duration = 10,
        float damageRate = 0, bool poison = false) =>
        new(tag, null!, 0, false, 1, start, duration, damageRate, poison);

    [Fact]
    public void Capture_DisabledHudIsNullEvenForPreview()
    {
        var session = new PlayerSession { EffectsHudEnabled = false };
        Assert.Null(EffectsHud.Capture(session, null, Race(), EmptyRegistry, null, 0, preview: true, 150));
        Assert.Null(EffectsHud.Capture(session, new State(), Race(), EmptyRegistry, null, 0, preview: false, 150));
    }

    [Fact]
    public void Capture_PreviewIsTheFixedSampleRegardlessOfState()
    {
        var session = new PlayerSession();
        var hud = EffectsHud.Capture(session, new State { IsFrozen = true }, Race(),
            EmptyRegistry, null, 99, preview: true, maxHealth: 250)!;
        Assert.Equal(
            [new EffectTile("blitz", "Speed", "+45%"), new EffectTile("wing", "Gravity", "-15%"),
             new EffectTile("axe", "Damage", "+30%", 35), new EffectTile("guard", "Defense", "+10%")],
            hud.Buffs);
        Assert.Equal(
            [new EffectTile("flame", "Burn", "5 HP/s", 60), new EffectTile("snow", "Slow", "-25%", 25)],
            hud.Debuffs);
    }

    [Theory]
    [InlineData(150, true, "+50")]
    [InlineData(80, false, "-20")]
    public void Capture_MaxHealthTileSideFollowsDirection(int maxHealth, bool buff, string value)
    {
        var hud = EffectsHud.Capture(new PlayerSession(), null, Race(), EmptyRegistry,
            null, 0, preview: false, maxHealth)!;
        var tile = new EffectTile("heart", "Max HP", value);
        Assert.Contains(tile, buff ? hud.Buffs : hud.Debuffs);
        Assert.DoesNotContain(tile, buff ? hud.Debuffs : hud.Buffs);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    [InlineData(-50)]
    public void Capture_StandardOrUnknownMaxHealthAddsNoTile(int maxHealth)
    {
        var hud = EffectsHud.Capture(new PlayerSession(), null, Race(), EmptyRegistry,
            null, 0, preview: false, maxHealth)!;
        Assert.Empty(hud.Buffs);
        Assert.Empty(hud.Debuffs);
    }

    [Fact]
    public void Capture_TempHealthBonusSuppressesMaxHealthTile()
    {
        var state = new State();
        state.TempHealthBonuses["spell"] = 30;
        state.Timers.Add(Timer("temphp_spell", start: 0, duration: 10));
        var hud = EffectsHud.Capture(new PlayerSession(), state, Race(), EmptyRegistry,
            null, now: 5, preview: false, maxHealth: 130)!;
        Assert.DoesNotContain(hud.Buffs, t => t.Name == "Max HP");
        Assert.Contains(new EffectTile("heart", "Health", "+30", 50), hud.Buffs);
    }

    [Fact]
    public void Capture_CritAndProcPassivesShowLearnedChanceOnly()
    {
        var race = Race(
            Skill("crit_skill", 20, Action("bonus_damage", "damage_type", "\"critical\"")),
            Skill("drain_skill", 25, Action("vampiric")),
            Skill("item_like_drain", 40, Action("vampiric", "percent", "0.2")),
            Skill("unlearned_crit", 90, Action("bonus_damage", "damage_type", "\"critical\"")));
        var session = new PlayerSession();
        session.SetSkillLevel("crit_skill", 1);
        session.SetSkillLevel("drain_skill", 1);
        session.SetSkillLevel("item_like_drain", 1);

        var hud = EffectsHud.Capture(session, null, race, EmptyRegistry, null, 0, false, 100)!;
        Assert.Contains(new EffectTile("crit", "Crit", "20%"), hud.Buffs);
        Assert.Contains(new EffectTile("drop", "Proc", "25%"), hud.Buffs);
        // A percent-based vampiric action is an item leech, not a proc passive,
        // and unlearned skills never show.
        Assert.Equal(2, hud.Buffs.Count);
    }

    [Fact]
    public void Capture_SkillsDisabledHidesPassivesButKeepsStateTiles()
    {
        var race = Race(Skill("crit_skill", 20, Action("bonus_damage", "damage_type", "\"critical\"")));
        var session = new PlayerSession { SkillsDisabled = true };
        session.SetSkillLevel("crit_skill", 1);
        var hud = EffectsHud.Capture(session, new State { IsGodMode = true }, race,
            EmptyRegistry, null, 0, false, 100)!;
        Assert.DoesNotContain(hud.Buffs, t => t.Name == "Crit");
        Assert.Contains(hud.Buffs, t => t.Name == "Immune");
    }

    [Fact]
    public void Capture_LeechItemShowsPercentAndUnknownItemsAreSkipped()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src/WCS2/WcsPlugin.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var registry = new RaceRegistry(NullLogger.Instance);
        registry.LoadAll(Path.Combine(root!.FullName, "src/WCS2/configs"));

        var session = new PlayerSession();
        session.AddItemCount("vampire_dagger"); // vampiric percent 0.15 in items.json
        session.AddItemCount("no_such_item");
        session.AddItemCount("sock_of_feathers"); // known item, no vampiric action
        var hud = EffectsHud.Capture(session, null, Race(), registry, null, 0, false, 100)!;
        Assert.Equal([new EffectTile("fang", "Leech", "15%")], hud.Buffs);
    }

    [Fact]
    public void FromState_ShieldTileOnlyWhileActive()
    {
        var shield = new EnergyShield(capacity: 40, delay: 5, rate: 0, duration: 20, now: 0);
        var hud = EffectsHud.FromState(null, now: 10, shield);
        Assert.Equal([new EffectTile("energy_shield", "Shield", "40 HP", 50)], hud.Buffs);
        Assert.Empty(EffectsHud.FromState(null, now: 20, shield).Buffs); // expiry tick
        Assert.Empty(EffectsHud.FromState(null, now: 10, shield: null).Buffs);
    }

    [Fact]
    public void FromState_RegenShowsWithoutDurationBurnAndPoisonNeedOne()
    {
        var state = new State();
        state.Timers.Add(Timer("regen_aura", start: 0, duration: 0, damageRate: -2.5f));
        state.Timers.Add(Timer("dot_burn", start: 0, duration: 0, damageRate: 5));
        state.Timers.Add(Timer("dot_poison", start: 0, duration: 10, damageRate: 3, poison: true));
        state.Timers.Add(Timer(null!, start: 0, duration: 10, damageRate: 9)); // untagged: ignored
        var hud = EffectsHud.FromState(state, now: 5);
        Assert.Contains(new EffectTile("regen", "Regen", "2.5 HP/s", 0), hud.Buffs);
        Assert.Equal([new EffectTile("venom", "Poison", "3 HP/s", 50)], hud.Debuffs);
    }

    [Fact]
    public void FromState_SpeedAndGravitySweepsEndAtEarliestModifierChange()
    {
        var state = new State { EffectiveSpeed = 1.2f, TargetGravity = 0.8f };
        state.TimedSpeedEffects["haste"] = (0.2f, false);
        state.Timers.Add(Timer("haste", start: 0, duration: 20));
        state.Timers.Add(Timer("spd_mult_boots", start: 0, duration: 10));
        state.Timers.Add(Timer("grav_mult_wings", start: 2, duration: 8));
        state.TimedGravityOverrides["float"] = 0.8f;
        state.Timers.Add(Timer("float", start: 0, duration: 40));

        var hud = EffectsHud.FromState(state, now: 5);
        // Speed sweep follows the boots timer ending at 10 (50%), not haste (25%).
        Assert.Contains(new EffectTile("blitz", "Speed", "+20%", 50), hud.Buffs);
        // Gravity sweep follows wings ending at 10: (5-2)/8 = 37%.
        Assert.Contains(new EffectTile("wing", "Gravity", "-20%", 37), hud.Buffs);
    }

    [Fact]
    public void FromState_ResistanceGrantAndStealthTiles()
    {
        var resist = new DamageResistances();
        resist.Add("fire", 0.3f, duration: 10, now: 5);
        resist.Add("ice", 0.5f, duration: 1, now: 0); // expired by now=10
        var state = new State { RenderColor = Color.FromArgb(128, 255, 255, 255) };
        state.CustomData[DamageResistances.StateKey] = resist;
        state.TimedRenderOverrides["invis"] = (state.RenderColor, 7);
        state.Timers.Add(Timer("invis", start: 0, duration: 20));

        var hud = EffectsHud.FromState(state, now: 10);
        Assert.Contains(new EffectTile("guard", "fire", "-30%", 50), hud.Buffs);
        Assert.DoesNotContain(hud.Buffs, t => t.Name == "ice");
        Assert.Contains(new EffectTile("eye", "Stealth", "+50%", 50), hud.Buffs);

        // Spirit walking replaces the stealth tile, full alpha hides it entirely.
        state.IsSpiritWalking = true;
        hud = EffectsHud.FromState(state, now: 10);
        Assert.DoesNotContain(hud.Buffs, t => t.Name == "Stealth");
        Assert.Contains(hud.Buffs, t => t.Name == "Spirit");
        state.IsSpiritWalking = false;
        state.RenderColor = Color.FromArgb(255, 255, 255, 255);
        Assert.DoesNotContain(EffectsHud.FromState(state, 10).Buffs, t => t.Name == "Stealth");
    }

    [Fact]
    public void FromState_StatusTilesCarryTheirSweepClocks()
    {
        var state = new State
        {
            IsFrozen = true, IsHexed = true, HexIncomingDamageMultiplier = 1.5f,
            IsGodMode = true, VictimEvasionChance = 12.5f, JetpackEnabled = true,
            HeadshotBlockCharges = 2, BurnImmune = true, FreezeImmune = true,
            HeadshotImmune = true
        };
        state.TimedAttackSpeedMultiplier = 1.4f;
        state.Timers.Add(Timer("freeze_temp", start: 0, duration: 4));
        state.Timers.Add(Timer("hex_chicken", start: 0, duration: 10));
        state.Timers.Add(Timer("godmode_temp", start: 0, duration: 20));
        state.Timers.Add(Timer("evasion_end", start: 5, duration: 10));
        state.Timers.Add(Timer("attackspeed_temp", start: 0, duration: 8));
        state.Timers.Add(Timer("jetpack_temp", start: 0, duration: 5));

        var hud = EffectsHud.FromState(state, now: 5);
        Assert.Contains(new EffectTile("snow", "Frozen", "", 100), hud.Debuffs);
        Assert.Contains(new EffectTile("hex_chicken", "Hex", "+50%", 50), hud.Debuffs);
        Assert.Contains(new EffectTile("guard", "Immune", "", 25), hud.Buffs);
        Assert.Contains(new EffectTile("evasion", "Dodge", "12.5%", 0), hud.Buffs);
        Assert.Contains(new EffectTile("attack_speed", "Fire rate", "+40%", 62), hud.Buffs);
        Assert.Contains(new EffectTile("wing", "Jetpack", "", 100), hud.Buffs);
        Assert.Contains(new EffectTile("headshot_block", "Blocks", "x2"), hud.Buffs);
        Assert.Contains(new EffectTile("burn_immunity", "Burn", "Immune"), hud.Buffs);
        Assert.Contains(new EffectTile("freeze_immunity", "Freeze", "Immune"), hud.Buffs);
        Assert.Contains(new EffectTile("armor", "Headshot", "Immune"), hud.Buffs);

        // At/below the fire-rate threshold and without hex bonus the tiles vanish/change.
        state.TimedAttackSpeedMultiplier = 1.01f;
        state.HexIncomingDamageMultiplier = 1f;
        hud = EffectsHud.FromState(state, now: 5);
        Assert.DoesNotContain(hud.Buffs, t => t.Name == "Fire rate");
        Assert.Contains(new EffectTile("hex_chicken", "Hex", "", 50), hud.Debuffs);
    }

    [Theory]
    [InlineData(5, 0, 0, 0)]      // no duration: no sweep
    [InlineData(-1, 0, 10, 0)]    // before start clamps to 0
    [InlineData(5, 0, 10, 50)]
    [InlineData(15, 0, 10, 100)]  // past end clamps to 100
    public void Phase_ClampsToSweepRange(float now, float start, float duration, int expected)
        => Assert.Equal(expected, EffectsHud.Phase(now, start, duration));
}
