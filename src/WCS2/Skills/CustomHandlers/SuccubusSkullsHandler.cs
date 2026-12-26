using System.Drawing;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills.Primitives;

namespace WCS2.Skills.CustomHandlers;

/// <summary>
/// Custom handler for the Succubus Hunter skull state machine (0..5 skulls persisted across rounds):
/// Head Hunter collects skulls on attack procs, death rolls a 33% chance to lose a skull,
/// Incantation converts current skulls into spawn HP/cash, and Transformation spends a skull for capped round buffs.
/// </summary>
public sealed class SuccubusSkullsHandler : ISkillHandler, IHandlesOwnChance
{
    internal SkillWorld World { get; init; } = SkillWorld.Live;

    private const int MaxSkulls = 5;
    private static readonly float[] DefaultHeadHunterChances = { 2f, 4f, 5f, 6f, 7f, 8f, 9f, 10f };
    private static readonly float[] DefaultIncantationChances = { 15f, 30f, 45f, 60f, 70f, 80f, 90f, 100f };

    // Persists across rounds in a match; cleared on disconnect or race change away from any race using this handler
    private readonly RoundTracker _roundTracker;
    private readonly ISessionProvider _sessions;
    private readonly Dictionary<ulong, int> _skullsByPlayer = new();
    private readonly Dictionary<ulong, int> _lastIncantationRound = new();

    internal SuccubusSkullsHandler(RoundTracker roundTracker, ISessionProvider sessions)
    {
        _roundTracker = roundTracker;
        _sessions = sessions;
    }

    public string Key => "succubus_skulls";

    // --- Dispatch & Race Lifecycle Hooks ---

    public void Execute(SkillContext ctx)
    {
        var owner = ctx.Owner;
        if (!World.IsValidPlayer(owner))
        {
            ctx.Activated = false;
            return;
        }

        // Race-level lifecycle hooks (ctx.Skill == null)
        if (ctx.Skill == null)
        {
            if (ctx.Trigger == SkillTrigger.PlayerSpawn)
                HandleRaceSpawn(ctx);
            else if (ctx.Trigger == SkillTrigger.PlayerDeath)
                HandleRaceDeath(ctx);
            return;
        }

        string skillKey = ctx.Skill.Key.ToLowerInvariant();
        if (skillKey.Contains("head_hunter") || ctx.Trigger == SkillTrigger.PlayerAttacker)
        {
            HandleHeadHunter(ctx);
        }
        else if (skillKey.Contains("incantation") || ctx.Trigger == SkillTrigger.PlayerSpawn)
        {
            HandleIncantation(ctx);
        }
        else if (skillKey.Contains("transformation") || ctx.Trigger == SkillTrigger.PlayerUltimate)
        {
            HandleTransformation(ctx);
        }
    }

    public void HandleRaceSpawn(SkillContext ctx)
    {
        if (!World.IsAlive(ctx.Owner)) return;
        int skulls = GetSkulls(ctx.Owner);
        ctx.Services.Effects.PrintChat(ctx.Owner, $"You have collected {skulls} / {MaxSkulls} skulls.");
    }

    public void HandleRaceDeath(SkillContext ctx)
    {
        if (!World.IsValidPlayer(ctx.Owner)) return;
        int skulls = GetSkulls(ctx.Owner);
        if (skulls <= 0) return;

        // 33% chance (rand(0, 2) == 0) to lose 1 skull on death
        if (ctx.Services.Rng.Next(0, 3) == 0)
        {
            skulls--;
            SetSkulls(ctx.Owner, skulls);
            ctx.Services.Effects.PrintChat(ctx.Owner, $"You lost a skull on death! ({skulls} / {MaxSkulls} remaining)");
        }
    }

    // --- Skill Handlers (Head Hunter, Incantation, Transformation) ---

    private void HandleHeadHunter(SkillContext ctx)
    {
        var owner = ctx.Owner;
        var victim = ctx.Victim;
        if (!World.IsAlive(owner) || !World.IsAlive(victim))
        {
            ctx.Activated = false;
            return;
        }

        float chance = ctx.Skill is { Chances.Count: > 0 }
            ? ctx.Skill.GetChance(ctx.SkillLevel)
            : DefaultHeadHunterChances[Math.Clamp(Math.Max(1, ctx.SkillLevel) - 1, 0, DefaultHeadHunterChances.Length - 1)];

        if (!SkillHelpers.RollChance(ctx.Services.Rng, chance))
        {
            ctx.Activated = false;
            return;
        }

        int dmg = SkillHelpers.RollInclusive(ctx.Services.Rng, 9, 15);
        var action = ctx.Skill?.Actions.FirstOrDefault();
        bool ignoreArmor = action?.IgnoresArmor() ?? false;
        string damageType = action?.ResolveDamageType() ?? "physical";
        if (ctx.DamageInfo != null && !ignoreArmor)
        {
            dmg = (int)Math.Round(ctx.Services.Combat.ReduceSkillDamage(victim!, dmg, damageType));
            if (dmg <= 0) return;
            ctx.BonusDamage += dmg;
        }
        else
            ctx.Services.Combat.DealDamage(victim!, owner, dmg, "world", ignoreArmor: ignoreArmor, damageType: damageType);

        ctx.Services.Effects.PrintCenter(owner, $"Head Hunter dealt +{dmg} bonus damage!");

        var start = World.CloneOrigin(owner);
        var end = World.CloneOrigin(victim);
        if (start != null && end != null)
        {
            Color crimson = Color.FromArgb(240, 220, 30, 60);
            Color ember = Color.FromArgb(230, 255, 110, 70);
            ctx.Services.Effects.DrawJaggedLightning(
                new Vector(start.X, start.Y, start.Z + 32f),
                new Vector(end.X, end.Y, end.Z + 32f),
                crimson, width: 2.8f, duration: 0.6f, segments: 5, jitter: 20f);
            ctx.Services.Effects.DrawHelix(end, radius: 38f, height: 82f, color: crimson, secondaryColor: ember, duration: 0.9f, width: 2.4f, doubleHelix: true, turns: 1.5f);
        }

        int skulls = GetSkulls(owner);
        if (skulls < MaxSkulls)
        {
            skulls++;
            SetSkulls(owner, skulls);
            ctx.Services.Effects.PrintChat(owner, $"Collected a skull! ({skulls} / {MaxSkulls})");
        }
    }

    private void HandleIncantation(SkillContext ctx)
    {
        var owner = ctx.Owner;
        var pawn = World.GetAlivePawn(owner);
        if (pawn == null)
        {
            ctx.Activated = false;
            return;
        }

        int skulls = GetSkulls(owner);
        if (skulls <= 0)
        {
            ctx.Activated = false;
            return;
        }

        // Apply Incantation spawn bonus at most once per round per player to prevent revive-loop HP/cash farming
        ulong ownerKey = GetKey(owner);
        int currentRound = _roundTracker.CurrentRoundId;
        if (_lastIncantationRound.TryGetValue(ownerKey, out int lastRound) && lastRound == currentRound)
        {
            ctx.Activated = false;
            return;
        }

        float chance = ctx.Skill is { Chances.Count: > 0 }
            ? ctx.Skill.GetChance(ctx.SkillLevel)
            : DefaultIncantationChances[Math.Clamp(Math.Max(1, ctx.SkillLevel) - 1, 0, DefaultIncantationChances.Length - 1)];

        if (!SkillHelpers.RollChance(ctx.Services.Rng, chance))
        {
            ctx.Activated = false;
            return;
        }

        _lastIncantationRound[ownerKey] = currentRound;

        int bonusHp = skulls * 10;
        int bonusCash = skulls * 150;

        int newHp = World.HealthOf(pawn) + bonusHp;
        ctx.Services.State.SetHealth(owner, newHp, add: false, updateMaxHealth: newHp > World.MaxHealthOf(pawn));
        ctx.Services.State.SetCash(owner, bonusCash, add: true);

        ctx.Services.Effects.PrintChat(owner, $"Incantation granted +${bonusCash} and +{bonusHp} HP ({skulls} skulls)!");
        var origin = World.CloneOrigin(owner);
        if (origin != null)
        {
            ctx.Services.Effects.DrawHelix(
                origin,
                radius: 48f,
                height: 92f,
                color: Color.FromArgb(230, 220, 35, 65),
                secondaryColor: Color.FromArgb(230, 255, 130, 60),
                duration: 1.1f,
                width: 2.5f,
                doubleHelix: true,
                turns: 1.5f);
        }
    }

    private void HandleTransformation(SkillContext ctx)
    {
        var owner = ctx.Owner;
        var pawn = World.GetAlivePawn(owner);
        if (pawn == null)
        {
            ctx.Activated = false;
            return;
        }

        int skulls = GetSkulls(owner);
        if (skulls < 1)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "You have no skulls! Collect skulls with Head Hunter first.");
            return;
        }

        skulls--;
        SetSkulls(owner, skulls);
        ctx.Services.Effects.PrintChat(owner, $"Transformation consumed 1 skull ({skulls} / {MaxSkulls} remaining)!");

        var action = ctx.Skill?.Actions.FirstOrDefault();
        float gravity = action != null && SkillHelpers.HasKey(action, "gravity")
            ? action.GetLevelFloat("gravity", ctx.SkillLevel, 0.50f)
            : 0.50f;
        int hpGain = action != null && SkillHelpers.HasKey(action, "bonus_hp")
            ? action.GetLevelInt("bonus_hp", ctx.SkillLevel, 25)
            : 25;
        int hpCap = action != null && SkillHelpers.HasKey(action, "health_cap")
            ? action.GetLevelInt("health_cap", ctx.SkillLevel, 200)
            : 200;
        float speedGain = action != null && SkillHelpers.HasKey(action, "bonus_speed")
            ? action.GetLevelFloat("bonus_speed", ctx.SkillLevel, 0.25f)
            : 0.25f;
        float speedCap = action != null && SkillHelpers.HasKey(action, "speed_cap")
            ? action.GetLevelFloat("speed_cap", ctx.SkillLevel, 2.0f)
            : 2.0f;

        ctx.Services.State.SetGravity(owner, Math.Clamp(gravity, 0.1f, 1.5f), duration: 0f, source: "succubus_transform");

        int oldHp = World.HealthOf(pawn);
        int newHp = Math.Min(hpCap, oldHp + hpGain);
        if (newHp > oldHp)
        {
            ctx.Services.State.SetHealth(owner, newHp, add: false, updateMaxHealth: newHp > World.MaxHealthOf(pawn));
            ctx.Services.Effects.PrintChat(owner, newHp >= hpCap
                ? $"Transformation health cap reached ({hpCap} HP)!"
                : $"Transformation granted +{newHp - oldHp} HP!");
        }
        else
        {
            ctx.Services.Effects.PrintChat(owner, $"Transformation health cap reached ({hpCap} HP)!");
        }

        // Track Transformation speed bonus in CustomData so casting while slowed never sets BaseSpeed < 1.0
        // and Boots of Speed additive speed is never double-counted past speedCap.
        float existingBonus = ctx.Services.State.GetCustomData<float>(owner, SkillStateKeys.SuccubusTransformSpeedBonus);
        float maxBonus = Math.Max(0f, speedCap - 1.0f);
        float delta = Math.Clamp(speedGain, 0f, Math.Max(0f, maxBonus - existingBonus));
        float newTotalBonus = existingBonus + delta;
        if (delta > 0.001f)
        {
            ctx.Services.State.SetCustomData(owner, SkillStateKeys.SuccubusTransformSpeedBonus, newTotalBonus);
            ctx.Services.State.SetSpeed(owner, delta, additive: true, duration: 0f, source: "succubus_transform");
        }
        float effectiveTarget = 1.0f + newTotalBonus;
        ctx.Services.Effects.PrintChat(owner, newTotalBonus >= maxBonus - 0.001f
            ? $"Transformation speed cap reached ({speedCap:0.##}x)!"
            : $"Transformation boosted speed to {effectiveTarget:0.##}x!");

        var origin = World.CloneOrigin(owner);
        if (origin != null)
        {
            Color crimson = Color.FromArgb(245, 220, 25, 55);
            Color ember = Color.FromArgb(235, 255, 120, 55);
            ctx.Services.Effects.PlaySkillFx(SkillFx.Wings, origin, owner);
            ctx.Services.Effects.DrawPillar(origin, radius: 44f, height: 135f, color: crimson, duration: 1.15f, rays: 4, width: 3.4f);
            ctx.Services.Effects.DrawHelix(origin, radius: 54f, height: 105f, color: crimson, secondaryColor: ember, duration: 1.25f, width: 2.6f, doubleHelix: true, turns: 1.5f);
        }

        ctx.Activated = true;
    }

    // --- Cleanup & Skull Storage ---

    public void OnCleanup(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false)
    {
        // Only wipe skulls on disconnect or race change away from any race using this handler!
        bool disconnected = isDisconnect || !World.IsValidPlayer(player);
        var race = _sessions.GetRace(session.CurrentRaceKey);
        bool stillUsesHandler = race != null &&
            (string.Equals(race.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)
             || race.Skills.Any(s => string.Equals(s.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)));
        bool changedRace = !stillUsesHandler;

        if (disconnected || changedRace)
        {
            ulong key = session.SteamId != 0 ? session.SteamId : (ulong)(session.Slot + 1);
            _skullsByPlayer.Remove(key);
            if (disconnected)
                _lastIncantationRound.Remove(key);
        }
    }

    public void OnRoundStart() => _lastIncantationRound.Clear();
    public void OnRoundEnd() => _lastIncantationRound.Clear();

    private int GetSkulls(CCSPlayerController player)
    {
        ulong key = GetKey(player);
        return _skullsByPlayer.TryGetValue(key, out int count) ? Math.Clamp(count, 0, MaxSkulls) : 0;
    }

    private void SetSkulls(CCSPlayerController player, int count)
    {
        _skullsByPlayer[GetKey(player)] = Math.Clamp(count, 0, MaxSkulls);
    }

    private ulong GetKey(CCSPlayerController player)
        => World.SteamId(player) != 0 ? World.SteamId(player) : (ulong)(World.Slot(player) + 1);
}
