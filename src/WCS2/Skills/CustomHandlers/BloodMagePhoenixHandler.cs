using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills.Primitives;

namespace WCS2.Skills.CustomHandlers;

/// <summary>
/// Custom handler for Blood Mage Phoenix resurrection.
/// In team mode, each Blood Mage rolls once per round on spawn to add a shared revival charge to
/// their team's pool; in FFA mode, it rolls a self-revive flag for death-spot resurrection.
/// </summary>
public sealed class BloodMagePhoenixHandler : ISkillHandler, IHandlesOwnChance
{
    internal SkillWorld World { get; init; } = SkillWorld.Live;

    private static readonly float[] DefaultChances = { 15f, 30f, 45f, 60f, 75f, 90f };

    private readonly RoundTracker _roundTracker;
    private readonly Dictionary<CsTeam, int> _teamPhoenixPool = new();
    private readonly HashSet<ulong> _usedPhoenixThisRound = new();

    internal BloodMagePhoenixHandler(RoundTracker roundTracker)
    {
        _roundTracker = roundTracker;
    }

    public string Key => "blood_mage_phoenix";

    // --- Spawn Charge Roll ---

    public void Execute(SkillContext ctx)
    {
        if (ctx.Trigger != SkillTrigger.PlayerSpawn)
        {
            ctx.Activated = false;
            return;
        }

        var owner = ctx.Owner;
        if (!World.IsAlive(owner) || !SkillHelpers.IsPlayableTeam(World.Team(owner)))
        {
            ctx.Activated = false;
            return;
        }

        float chance = ctx.Skill is { Chances.Count: > 0 }
            ? ctx.Skill.GetChance(ctx.SkillLevel)
            : DefaultChances[Math.Clamp(Math.Max(1, ctx.SkillLevel) - 1, 0, DefaultChances.Length - 1)];

        bool ffa = ctx.Services.Sessions.IsFriendlyFireAllowed();
        if (ffa)
        {
            // FFA mode: compound roll (skill chance + 1/3 self-revive gate) stored on the player
            ctx.Services.State.SetCustomData(owner, SkillStateKeys.PhoenixFfa, false);
            if (SkillHelpers.RollChance(ctx.Services.Rng, chance) && ctx.Services.Rng.Next(0, 3) == 0)
            {
                ctx.Services.State.SetCustomData(owner, SkillStateKeys.PhoenixFfa, true);
                ctx.Services.Effects.PrintChat(owner, "Phoenix activated! You will revive at your death spot.");
                ctx.Activated = true;
            }
            else
            {
                ctx.Activated = false;
            }
            return;
        }

        // Team mode: once per round per Blood Mage (matches has_used_phoenix)
        ulong key = World.SteamId(owner) != 0 ? World.SteamId(owner) : (ulong)(World.Slot(owner) + 1);
        if (!_usedPhoenixThisRound.Add(key))
        {
            ctx.Activated = false;
            return;
        }

        if (SkillHelpers.RollChance(ctx.Services.Rng, chance))
        {
            _teamPhoenixPool.TryGetValue(World.Team(owner), out int current);
            _teamPhoenixPool[World.Team(owner)] = current + 1;
            ctx.Services.Effects.PrintChat(owner, $"Phoenix activated! Your team now has {current + 1} revival charge(s).");
            ctx.Activated = true;
        }
        else
        {
            ctx.Activated = false;
        }
    }

    // --- Death Consumption & Countdown Revival ---

    /// <summary>
    /// Called by SkillExecutionEngine on EVERY player death so a Blood Mage's team Phoenix pool
    /// can revive any fallen teammate regardless of the teammate's race.
    /// </summary>
    internal void TryConsumeTeamPhoenix(SkillContext deathCtx)
    {
        var victim = deathCtx.Owner;
        if (!_roundTracker.IsRoundActive || !World.IsValidPlayer(victim))
            return;
        if (!SkillHelpers.IsPlayableTeam(World.Team(victim)))
            return;

        // Don't waste a Phoenix charge if another skill (e.g. Orcish Reincarnation) is already reviving this player
        if (_roundTracker.IsPendingRespawn(World.Slot(victim)))
            return;

        bool ffa = deathCtx.Services.Sessions.IsFriendlyFireAllowed();
        if (ffa)
        {
            if (!deathCtx.Services.State.GetCustomData<bool>(victim, SkillStateKeys.PhoenixFfa))
                return;

            deathCtx.Services.State.SetCustomData(victim, SkillStateKeys.PhoenixFfa, false);
            QueuePhoenixRespawn(deathCtx.Services, victim, atDeathOrigin: true);
            return;
        }

        if (_teamPhoenixPool.TryGetValue(World.Team(victim), out int charges) && charges > 0)
        {
            _teamPhoenixPool[World.Team(victim)] = charges - 1;
            QueuePhoenixRespawn(deathCtx.Services, victim, atDeathOrigin: false);
        }
    }

    private void QueuePhoenixRespawn(ISkillServices services, CCSPlayerController player, bool atDeathOrigin)
    {
        int playerSlot = World.Slot(player);
        ulong playerSteamId = World.SteamId(player);
        bool playerIsBot = World.IsBot(player);
        CsTeam originalTeam = World.Team(player);
        var deathOrigin = atDeathOrigin ? World.CloneOrigin(player) : null;
        int capturedRound = _roundTracker.CurrentRoundId;

        _roundTracker.MarkPendingRespawn(playerSlot);
        services.Effects.PrintChat(player, "Phoenix — You will be resurrected in 3 seconds!");
        services.Effects.PrintCenter(player, "Phoenix revival in 3...");

        if (deathOrigin != null)
        {
            services.Effects.DrawPillar(deathOrigin, radius: 44f, height: 115f, color: Color.FromArgb(225, 255, 110, 30), duration: 2.8f, rays: 4, width: 3.0f);
        }

        // Revalidate slot, SteamID, team, and dead state on every countdown tick to ignore reconnects or mid-round respawns
        CCSPlayerController? ResolveEligible()
        {
            var live = World.Find(playerSlot);
            if (!World.IsValidPlayer(live) || World.IsAlive(live)) return null;
            if (World.IsBot(live!) != playerIsBot || (!playerIsBot && World.SteamId(live) != playerSteamId)) return null;
            if (World.Team(live) != originalTeam) return null;
            return live;
        }

        services.AddTimer(1.0f, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive) return;
            var live = ResolveEligible();
            if (live != null) services.Effects.PrintCenter(live, "Phoenix revival in 2...");
        }, TimerFlags.STOP_ON_MAPCHANGE);

        services.AddTimer(2.0f, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive) return;
            var live = ResolveEligible();
            if (live != null) services.Effects.PrintCenter(live, "Phoenix revival in 1...");
        }, TimerFlags.STOP_ON_MAPCHANGE);

        services.AddTimer(3.0f, () =>
        {
            if (capturedRound != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
                return;

            _roundTracker.ClearPendingRespawn(playerSlot);

            var live = ResolveEligible();
            if (live == null)
                return;

            if (services.Teleport.RespawnPlayer(live, deathOrigin))
            {
                services.Effects.PrintCenter(live, "Resurrected by Phoenix!");
                var reviveOrigin = World.CloneOrigin(live) ?? deathOrigin;
                if (reviveOrigin != null)
                {
                    Color flamePrimary = Color.FromArgb(245, 255, 95, 25);
                    Color flameSecondary = Color.FromArgb(245, 255, 215, 70);
                    services.Effects.DrawPillar(reviveOrigin, radius: 46f, height: 145f, color: flamePrimary, duration: 1.3f, rays: 4, width: 3.6f);
                    services.Effects.DrawHelix(reviveOrigin, radius: 52f, height: 110f, color: flamePrimary, secondaryColor: flameSecondary, duration: 1.4f, width: 2.8f, doubleHelix: true, turns: 1.5f);
                    services.Effects.PlaySkillFx(SkillFx.Phoenix, reviveOrigin, live);
                    services.Effects.SpawnParticle(new Vector(reviveOrigin.X, reviveOrigin.Y, reviveOrigin.Z + 22f), "particles/ui/ui_electric_exp_glow.vpcf", 1.6f);
                }
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    // --- Round Lifecycle ---

    public void OnRoundStart()
    {
        _teamPhoenixPool.Clear();
        _usedPhoenixThisRound.Clear();
    }

    public void OnRoundEnd()
    {
        _teamPhoenixPool.Clear();
        _usedPhoenixThisRound.Clear();
    }
}
