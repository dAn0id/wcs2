using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using State = WCS2.Core.PlayerStateManager.TransientPlayerState;
using Clock = WCS2.Core.PlayerStateManager.PlayerTimerEntry;

namespace WCS2.Hud;

internal readonly record struct EffectTile(string Icon, string Name, string Value, int Sweep = 0);

internal sealed class EffectsHud
{
    internal const int Capacity = 8;
    internal readonly List<EffectTile> Buffs = new(Capacity);
    internal readonly List<EffectTile> Debuffs = new(Capacity);

    internal static int Phase(float now, float start, float duration) => duration > 0
        ? Math.Clamp((int)((now - start) * 100 / duration), 0, 100) : 0;

    internal static EffectsHud? Capture(PlayerSession session, State? state, RaceDefinition race,
        RaceRegistry registry, EnergyShield? shield, float now, bool preview, int maxHealth, bool sampleEffects = false)
    {
        if (!session.EffectsHudEnabled) return null;
        if (preview && !sampleEffects)
        {
            var sample = new EffectsHud();
            sample.Buffs.AddRange([new("blitz","Speed","+45%"), new("wing","Gravity","-15%"),
                new("axe","Damage","+30%",35), new("guard","Defense","+10%")]);
            sample.Debuffs.AddRange([new("flame","Burn","5 HP/s",60), new("snow","Slow","-25%",25)]);
            return sample;
        }
        var result = FromState(state, now, shield);
        if (maxHealth > 0 && maxHealth != 100 && (state == null || state.TempHealthBonuses.Count == 0))
            (maxHealth > 100 ? result.Buffs : result.Debuffs).Add(new("heart","Max HP",$"{maxHealth-100:+0;-0}"));
        if (!session.SkillsDisabled)
        {
            foreach (var skill in race.Skills)
            {
                int level = session.GetSkillLevel(skill.Key);
                if (level <= 0) continue;
                foreach (var action in skill.Actions)
                {
                    if (action.Type == "vampiric" && !SkillHelpers.HasKey(action, "percent"))
                        result.Buffs.Add(new("drop",skill.Key == "vampiric_aura" ? "Drain" : "Proc", Percent(skill.GetChance(level))));
                    if (action.GetString("damage_type") == "critical")
                        result.Buffs.Add(new("crit","Crit", Percent(skill.GetChance(level))));
                }
            }
        }
        for (int i = 0; i < session.ActiveItemCount; i++)
        {
            var (key, count) = session.GetActiveItemAt(i);
            if (count < 1 || registry.GetItem(key) is not { } item) continue;
            foreach (var action in item.Actions)
                if (action.Type == "vampiric" && SkillHelpers.HasKey(action,"percent"))
                    result.Buffs.Add(new("fang","Leech", Percent(100 * Math.Clamp(action.GetLevelFloat("percent",1,.15f),.01f,2f))));
        }
        // Add examples only to the per-frame display. Never touch gameplay state.
        if (sampleEffects)
        {
            FillSlots(result.Buffs, DemoBuffs);
            FillSlots(result.Debuffs, DemoDebuffs);
        }
        return result;
    }

    private static readonly EffectTile[] DemoBuffs = [
        new("blitz","Speed","Demo"), new("guard","Defense","Demo",35),
        new("wing","Gravity","Demo"), new("axe","Damage","Demo"),
        new("regen","Regen","Demo"), new("heart","Max HP","Demo"),
        new("evasion","Dodge","Demo"), new("crit","Crit","Demo")];
    private static readonly EffectTile[] DemoDebuffs = [
        new("flame","Burn","Demo",60), new("snow","Slow","Demo",25),
        new("venom","Poison","Demo"), new("hex_chicken","Hex","Demo"),
        new("armor_break","Break","Demo"), new("eye","Blind","Demo"),
        new("target","Mark","Demo"), new("heart","Max HP","Demo")];

    private static void FillSlots(List<EffectTile> row, EffectTile[] examples)
    {
        foreach (var example in examples)
        {
            if (row.Count >= Capacity) break;
            int i = 0;
            while (i < row.Count && row[i].Icon != example.Icon) i++;
            if (i == row.Count) row.Add(example);
        }
    }

    private static string Percent(float value) => FormattableString.Invariant($"{value:0.#}%");

    internal static EffectsHud FromState(State? s, float now, EnergyShield? shield = null)
    {
        var hud = new EffectsHud();
        var good = hud.Buffs;
        var bad = hud.Debuffs;
        if (shield != null && shield.Active(now))
            good.Add(new("energy_shield","Shield",$"{shield.Value(now)} HP", Phase(now,shield.Start,shield.Duration)));
        if (s == null) return hud;
        Clock Find(string tag)
        {
            foreach (var timer in s.Timers)
                if (timer.Tag == tag) return timer;
            return default;
        }
        int Arc(Clock timer) => Phase(now,timer.Start,timer.Duration);
        void Change(string icon, string label, float delta, Clock clock = default, bool inverted = false)
        {
            int pct = (int)MathF.Round(delta * 100);
            if (pct == 0) return;
            var list = (pct > 0) != inverted ? good : bad;
            list.Add(new(icon, label, $"{pct:+0;-0}%", Arc(clock)));
        }
        if (s.TimedDecoyTeleport is { Blink: true })
        {
            var clock = Find(PlayerStateManager.DecoyTimer);
            int seconds = SkillBarState.Countdown(clock.Start + clock.Duration - now);
            if (seconds > 0) good.Add(new("blitz", "Blink", $"{seconds}s", Arc(clock)));
        }
        Clock speed = default, gravity = default;
        foreach (var timer in s.Timers)
        {
            if (timer.Tag is not { } tag) continue;
            if (timer.DamageRate < 0)
                good.Add(new("regen","Regen",FormattableString.Invariant($"{-timer.DamageRate:0.#} HP/s"), Arc(timer)));
            if (timer.Duration <= 0) continue;
            if (timer.DamageRate > 0)
                bad.Add(new(timer.Poison ? "venom" : "flame", timer.Poison ? "Poison" : "Burn",
                    FormattableString.Invariant($"{timer.DamageRate:0.#} HP/s"), Arc(timer)));
            if (s.TimedSpeedEffects.ContainsKey(tag) || tag.StartsWith("spd_mult_",StringComparison.Ordinal))
                speed = Earlier(speed,timer);
            if (s.TimedGravityOverrides.ContainsKey(tag) || tag.StartsWith("grav_mult_",StringComparison.Ordinal))
                gravity = Earlier(gravity,timer);
        }
        // Display the applied total, with the sweep ending at the next modifier change.
        Change(s.EffectiveSpeed < 1 ? "snow" : "blitz",s.EffectiveSpeed < 1 ? "Slow" : "Speed",s.EffectiveSpeed-1,speed);
        Change("wing","Gravity",s.TargetGravity-1,gravity,true);
        Change("axe","Damage",s.TimedDamageMultiplier-1,Find("dmg_mult_temp"));
        Change("guard","Defense",Math.Max(s.VictimDamageAbsorb,s.TimedDamageAbsorb),
            s.TimedDamageAbsorb > s.VictimDamageAbsorb ? Find("dmg_absorb_temp") : default);
        if (s.CustomData.GetValueOrDefault(DamageResistances.StateKey) is DamageResistances resist)
            foreach (var grant in resist.Active(now))
                good.Add(new("guard",grant.Type,"-" + Percent(100 * grant.Fraction),Phase(now,grant.Start,grant.Duration)));
        if (s.RenderColor.A < 255 && !s.IsSpiritWalking)
        {
            var key = s.TimedRenderOverrides.Count == 0 ? "" : s.TimedRenderOverrides.MaxBy(pair => pair.Value.Order).Key;
            Change("eye","Stealth",1 - s.RenderColor.A / 255f, Find(key));
        }
        foreach (var bonus in s.TempHealthBonuses)
            good.Add(new("heart","Health",$"+{bonus.Value}",Arc(Find("temphp_" + bonus.Key))));
        if (s.IsFrozen) bad.Add(new("snow","Frozen","",Arc(Find("freeze_temp"))));
        if (s.IsHexed) bad.Add(new("hex_chicken","Hex",s.HexIncomingDamageMultiplier > 1
            ? "+" + Percent(100*(s.HexIncomingDamageMultiplier-1)) : "",Arc(Find("hex_chicken"))));
        if (s.IsGodMode) good.Add(new("guard","Immune","",Arc(Find("godmode_temp"))));
        if (s.VictimEvasionChance > 0) good.Add(new("evasion","Dodge",Percent(s.VictimEvasionChance),Arc(Find("evasion_end"))));
        if (s.AttackSpeedMultiplier > 1.01f) Change("attack_speed","Fire rate",s.AttackSpeedMultiplier-1,Find("attackspeed_temp"));
        if (s.IsSpiritWalking) good.Add(new("spirit_walk","Spirit","",Arc(Find("spirit_walk"))));
        if (s.NoRecoilEnabled) good.Add(new("target","Recoil","OFF",Arc(Find("norecoil_temp"))));
        if (s.JetpackEnabled) good.Add(new("wing","Jetpack","",Arc(Find("jetpack_temp"))));
        if (s.HeadshotBlockCharges > 0) good.Add(new("headshot_block","Blocks",$"x{s.HeadshotBlockCharges}"));
        if (s.SilentFootsteps) good.Add(new("silent_footsteps","Steps","OFF"));
        if (s.FallDamageImmune) good.Add(new("fall_dmg_immunity","Fall","OFF"));
        if (s.BurnImmune) good.Add(new("burn_immunity","Burn","Immune"));
        if (s.FreezeImmune) good.Add(new("freeze_immunity","Freeze","Immune"));
        if (s.HeadshotImmune) good.Add(new("armor","Headshot","Immune"));
        return hud;
    }

    private static Clock Earlier(Clock a, Clock b) =>
        a.Duration == 0 || b.Start+b.Duration < a.Start+a.Duration ? b : a;
}