using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Skills.Primitives;

namespace WCS2.Skills.CustomHandlers;

/// <summary>
/// Custom handler for Shadow Hunter Serpent Wards: grants per-round charges on spawn, spawns
/// stationary ward zones on ability press that slow enemies every 0.25s and zap them every 1.0s,
/// and keeps placed wards alive across owner death until expiry, race change, disconnect, or round end.
/// </summary>
public sealed class ShadowHunterWardHandler : ISkillHandler
{
    internal SkillWorld World { get; init; } = SkillWorld.Live;

    private static readonly float[] DefaultDurations = { 10f, 12f, 13f, 14f, 15f };
    private static readonly float[] DefaultDamages = { 10f, 13f, 16f, 18f, 20f };
    private static readonly float[] DefaultRadii = { 150f, 155f, 160f, 165f, 175f };
    private const int DefaultChargesPerRound = 3;
    private const int MaxActiveWardsPerOwner = 6;

    private readonly RoundTracker _roundTracker;
    private readonly ISessionProvider _sessions;
    private readonly List<ActiveWard> _activeWards = new();
    private readonly Dictionary<ulong, int> _lastChargeRound = new();
    private readonly Dictionary<ulong, int> _remainingCharges = new();
    private int _nextWardId = 1;

    private sealed class ActiveWard
    {
        public int Id;
        public required ISkillServices Services;
        public int OwnerSlot;
        public ulong OwnerSteamId;
        public bool OwnerIsBot;
        public ulong OwnerKey;
        public CsTeam OwnerTeam;
        public required Vector Origin;
        public float Radius;
        public float Damage;
        public bool IgnoreArmor;
        public string DamageType = "physical";
        public int RemainingTicks; // 0.25s ticks
        public int TickCounter;
        public int RoundId;
        public CounterStrikeSharp.API.Modules.Timers.Timer? Timer;
    }

    internal ShadowHunterWardHandler(RoundTracker roundTracker, ISessionProvider sessions)
    {
        _roundTracker = roundTracker;
        _sessions = sessions;
    }

    public string Key => "shadow_hunter_ward";

    // --- Charge Initialization & Placement ---

    internal static int ResolveConfiguredCharges(WCS2.Config.RaceDefinition race, IPlayerSession session)
    {
        var wardSkill = race.Skills.FirstOrDefault(s =>
            string.Equals(s.CustomHandler, "shadow_hunter_ward", StringComparison.OrdinalIgnoreCase));
        if (wardSkill == null)
            return DefaultChargesPerRound;

        int level = Math.Max(1, session.GetSkillLevel(wardSkill.Key));
        var action = wardSkill.Actions.FirstOrDefault();
        return action != null && SkillHelpers.HasKey(action, "charges")
            ? Math.Max(1, action.GetLevelInt("charges", level, DefaultChargesPerRound))
            : DefaultChargesPerRound;
    }

    public void InitializeSpawnCharges(CCSPlayerController player, ISkillServices services, int charges = DefaultChargesPerRound)
    {
        if (!World.IsValidPlayer(player)) return;

        ulong ownerKey = GetOwnerKey(player);
        int currentRound = _roundTracker.CurrentRoundId;

        // Replenish ward charges at most once per round so revive/respawn loops cannot farm extra wards;
        // on mid-round respawn, restore only the unused charges remaining from earlier in the same round.
        if (!_lastChargeRound.TryGetValue(ownerKey, out int lastRound) || lastRound != currentRound)
        {
            _lastChargeRound[ownerKey] = currentRound;
            _remainingCharges[ownerKey] = Math.Max(0, charges);
        }

        int currentRemaining = _remainingCharges.TryGetValue(ownerKey, out int saved) ? saved : 0;
        services.State.SetCustomData(player, SkillStateKeys.WardCharges, currentRemaining);
    }

    public void Execute(SkillContext ctx)
    {
        var owner = ctx.Owner;
        if (ctx.Trigger == SkillTrigger.PlayerSpawn)
        {
            int charges = ResolveConfiguredCharges(ctx.Race, ctx.OwnerSession);
            InitializeSpawnCharges(owner, ctx.Services, charges);
            return;
        }

        if (ctx.Trigger != SkillTrigger.PlayerAbility)
            return;

        if (!World.IsAlive(owner) || !SkillHelpers.IsPlayableTeam(World.Team(owner)))
        {
            ctx.Activated = false;
            return;
        }

        ulong ownerKey = GetOwnerKey(owner);
        int remaining = _remainingCharges.TryGetValue(ownerKey, out int storedCharges)
            ? storedCharges
            : ctx.Services.State.GetCustomData<int>(owner, SkillStateKeys.WardCharges);
        if (remaining <= 0)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, "You have no Serpent Wards remaining this round!");
            return;
        }

        int activeForOwner = 0;
        for (int i = 0; i < _activeWards.Count; i++)
        {
            if (_activeWards[i].OwnerKey == ownerKey)
                activeForOwner++;
        }
        if (activeForOwner >= MaxActiveWardsPerOwner)
        {
            ctx.Activated = false;
            ctx.Services.Effects.PrintChat(owner, $"You already have the maximum of {MaxActiveWardsPerOwner} active Serpent Wards!");
            return;
        }

        var origin = World.CloneOrigin(owner);
        if (origin == null)
        {
            ctx.Activated = false;
            return;
        }

        remaining--;
        _remainingCharges[ownerKey] = remaining;
        ctx.Services.State.SetCustomData(owner, SkillStateKeys.WardCharges, remaining);

        // Resolve level-scaled ward stats with fallback to built-in defaults
        int lvlIdx = Math.Clamp(Math.Max(1, ctx.SkillLevel) - 1, 0, DefaultDurations.Length - 1);
        var action = ctx.Skill?.Actions.FirstOrDefault();

        float duration = action != null && SkillHelpers.HasKey(action, "duration")
            ? action.GetLevelFloat("duration", ctx.SkillLevel, DefaultDurations[lvlIdx])
            : DefaultDurations[lvlIdx];

        float damage = action != null && SkillHelpers.HasKey(action, "damage")
            ? action.GetLevelFloat("damage", ctx.SkillLevel, DefaultDamages[lvlIdx])
            : DefaultDamages[lvlIdx];

        float radius = action != null && SkillHelpers.HasKey(action, "radius")
            ? action.GetLevelFloat("radius", ctx.SkillLevel, DefaultRadii[lvlIdx])
            : DefaultRadii[lvlIdx];

        var ward = new ActiveWard
        {
            Id = _nextWardId++,
            Services = ctx.Services,
            OwnerSlot = World.Slot(owner),
            OwnerSteamId = World.SteamId(owner),
            OwnerIsBot = World.IsBot(owner),
            OwnerKey = GetOwnerKey(owner),
            OwnerTeam = World.Team(owner),
            Origin = origin,
            Radius = radius,
            Damage = damage,
            IgnoreArmor = action?.IgnoresArmor() ?? false,
            DamageType = action?.ResolveDamageType() ?? "physical",
            RemainingTicks = Math.Max(4, (int)Math.Round(duration / 0.25f)),
            TickCounter = 0,
            RoundId = _roundTracker.CurrentRoundId
        };

        _activeWards.Add(ward);
        DrawWardVisuals(ward, owner);

        ward.Timer = ctx.Services.AddTimer(0.25f, () => TickWard(ward), TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        ctx.Services.Effects.PrintChat(owner, $"Serpent Ward placed! ({remaining} remaining this round)");
        ctx.Activated = true;
    }

    // --- Active Ward Tick Loop & Visuals ---

    private void TickWard(ActiveWard ward)
    {
        // Abort and remove ward if the round ended or the owner disconnected/swapped teams
        if (ward.RoundId != _roundTracker.CurrentRoundId || !_roundTracker.IsRoundActive)
        {
            DestroyWard(ward);
            return;
        }

        var liveOwner = World.Find(ward.OwnerSlot);
        if (!World.IsValidPlayer(liveOwner)
            || World.IsBot(liveOwner!) != ward.OwnerIsBot
            || (!ward.OwnerIsBot && World.SteamId(liveOwner) != ward.OwnerSteamId)
            || World.Team(liveOwner) != ward.OwnerTeam)
        {
            DestroyWard(ward);
            return;
        }

        if (ward.RemainingTicks <= 0)
        {
            DestroyWard(ward);
            return;
        }

        ward.RemainingTicks--;
        ward.TickCounter++;

        bool ffa = ward.Services.Sessions.IsFriendlyFireAllowed();
        CsTeam? enemyTeam = ffa ? null : SkillHelpers.GetEnemyTeam(ward.OwnerTeam);
        var enemies = ward.Services.Combat.GetPlayersInRadius(ward.Origin, ward.Radius, teamFilter: enemyTeam, exclude: liveOwner, aliveOnly: true);

        string slowSource = $"serpent_ward_{ward.Id}";
        bool isDamageTick = (ward.TickCounter % 4) == 0; // Every 1.0s

        if (isDamageTick)
        {
            if (ward.RemainingTicks > 0) DrawWardVisuals(ward);
        }

        var wardTop = new Vector(ward.Origin.X, ward.Origin.Y, ward.Origin.Z + 80f);
        foreach (var enemy in enemies)
        {
            if (!World.IsAlive(enemy)) continue;

            // Apply -30% slow multiplier while inside ward radius so multiple wards / Hex slows compose cleanly
            ward.Services.State.SetSpeedMultiplier(enemy, slowSource, 0.70f, duration: 0.4f);

            if (isDamageTick)
            {
                ward.Services.Combat.DealDamage(enemy, liveOwner, ward.Damage, "world", ignoreArmor: ward.IgnoreArmor, damageType: ward.DamageType);
                var enemyPos = World.CloneOrigin(enemy);
                if (enemyPos != null)
                {
                    ward.Services.Effects.DrawJaggedLightning(
                        wardTop,
                        new Vector(enemyPos.X, enemyPos.Y, enemyPos.Z + 38f),
                        Color.FromArgb(255, 255, 175, 60), width: 2.6f, duration: 0.4f, segments: 4, jitter: 16f);
                }
            }
        }
    }

    private static void DrawWardVisuals(ActiveWard ward, CCSPlayerController? owner = null)
    {
        ward.Services.Effects.PlaySkillFx(SkillFx.Ward, ward.Origin, owner, timing: new(ward.RemainingTicks * .25f));
        // Keep a team-colored marker and the damage radius even on older Workshop clients.
        Color pillarColor = ward.OwnerTeam == CsTeam.Terrorist
            ? Color.FromArgb(255, 255, 60, 40)
            : Color.FromArgb(255, 60, 140, 255);
        ward.Services.Effects.DrawBeamRing(ward.Origin, 16, pillarColor, 3f, 1.05f, 8, 7f);
        ward.Services.Effects.DrawBeamRing(ward.Origin, ward.Radius, Color.FromArgb(220, 255, 150, 70), 2.5f, 1.05f, 16, 12f);
    }

    private void DestroyWard(ActiveWard ward)
    {
        try { ward.Timer?.Kill(); } catch { /* ignore already-killed timer */ }
        ward.Timer = null;
        _activeWards.Remove(ward);
    }

    // --- Cleanup & Round Lifecycle ---

    public void OnCleanup(CCSPlayerController player, IPlayerSession session, bool isDisconnect = false)
    {
        // On disconnect or race change away from any race using this handler, destroy owned wards.
        // Note: on normal death, wards already placed remain active for their duration unless team/race/round changes.
        bool disconnected = isDisconnect || !World.IsValidPlayer(player);
        var race = _sessions.GetRace(session.CurrentRaceKey);
        bool stillUsesHandler = race != null &&
            (string.Equals(race.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)
             || race.Skills.Any(s => string.Equals(s.CustomHandler, Key, StringComparison.OrdinalIgnoreCase)));
        bool changedRace = !stillUsesHandler;

        if (!disconnected && !changedRace)
            return;

        ulong key = session.SteamId != 0 ? session.SteamId : (ulong)(session.Slot + 1);
        _remainingCharges.Remove(key);
        if (disconnected)
            _lastChargeRound.Remove(key);

        for (int i = _activeWards.Count - 1; i >= 0; i--)
        {
            if (_activeWards[i].OwnerKey == key)
                DestroyWard(_activeWards[i]);
        }
    }

    public void OnRoundStart()
    {
        DestroyAllWards();
        _lastChargeRound.Clear();
        _remainingCharges.Clear();
    }

    public void OnRoundEnd()
    {
        DestroyAllWards();
        _lastChargeRound.Clear();
        _remainingCharges.Clear();
    }

    private void DestroyAllWards()
    {
        for (int i = _activeWards.Count - 1; i >= 0; i--)
        {
            DestroyWard(_activeWards[i]);
        }
    }

    private ulong GetOwnerKey(CCSPlayerController player)
        => World.SteamId(player) != 0 ? World.SteamId(player) : (ulong)(World.Slot(player) + 1);
}
