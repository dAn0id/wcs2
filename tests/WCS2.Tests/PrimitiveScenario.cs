using CounterStrikeSharp.API.Modules.Entities.Constants;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Config;
using WCS2.Core;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

// Controllers and pawns are opaque identity tokens. All game reads are supplied
// by this scenario. Service calls are recorded at the boundary with CS2.
internal class PrimitiveScenario : SkillWorld, ISkillServices
{
    private static T Token<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    public readonly CCSPlayerController Owner = Token<CCSPlayerController>();
    public readonly CCSPlayerController Victim = Token<CCSPlayerController>();
    public readonly CCSPlayerController Second = Token<CCSPlayerController>();
    protected readonly CCSPlayerPawn[] pawns = [Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>()];
    public readonly PlayerSession Session;
    public RaceDefinition Race { get; init; } = new() { Key = "test", Name = "Test" };
    public readonly SkillExecutionEngine Engine;
    public bool Dead, Immune, FreeForAll, OnGround = true, Blocked, Disconnected;
    public int Health = 60, Money = 500;
    public float Now = 10;
    public DamageTypes_t Hit;
    public uint Life = 1;
    public int Balance = 500, VictimBalance = 500;
    public readonly Dictionary<(int Slot, string Key), object?> Data = new();
    public bool Reviving;
    public float PassiveEvasion;
    public float AimDistance = 200;
    public float Evasion, Absorb, TimedAbsorb;
    public bool Voodoo;
    public object?[]? Mirror;
    public bool BurnImmune;
    // Control/movement branch switches (defaults preserve the happy path).
    public bool FreezeImmune, Hexed, RewindMissing, NoEnemies, CrosshairMissing, OriginMissing;
    public bool AllTeammates;
    public CsTeam? OwnerTeam;
    public int RoundProcCountValue;
    public Queue<bool>? TeleportSafeResults;
    public Queue<Vector>? OwnerOrigins;
    // Once-per-life spawn grant consumption, keyed like PlayerStateManager.
    public readonly Dictionary<string, int> SpawnGrants = new(StringComparer.OrdinalIgnoreCase);
    public Action TimerFor(string tag) => (Action)Invocations("SchedulePlayerTimer")
        .Single(a => Equals(a[4], tag))[2]!;
    public override IEnumerable<CCSPlayerController> DeadPlayers() => [Victim, Second];
    public override bool EntityValid(CCSPlayerController player) => IsValidPlayer(player);
    public override DamageTypes_t HitType(SkillContext ctx) => Hit;
    public override int? CurrentHealth(CCSPlayerController player) => Health;
    public override bool AwardsEnabled => true;
    public override int? Account(CCSPlayerController player) => Slot(player) == 1 ? Balance : VictimBalance;
    public override int CashRoom(CCSPlayerController player) => 16000 - Balance;
    public override void AdjustCash(CCSPlayerController player, int delta)
    {
        if (Slot(player) == 1) Balance += delta;
        else VictimBalance += delta;
    }
    public override float AwardFactor => 1f;
    public override int KillAward(CCSPlayerController player, bool grenade) => grenade ? 300 : 600;
    public override float Time => Now;
    public override int Slot(CCSPlayerController p) => ReferenceEquals(p, Owner) ? 1 : ReferenceEquals(p, Victim) ? 2 : 3;
    public override ulong SteamId(CCSPlayerController p) => (ulong)Slot(p) + 100;
    public override bool IsBot(CCSPlayerController p) => false;
    public override CsTeam Team(CCSPlayerController p) => AllTeammates ? CsTeam.Terrorist
        : Slot(p) == 1 && OwnerTeam.HasValue ? OwnerTeam.Value
        : Slot(p) == 1 || (Reviving && Slot(p) == 3) ? CsTeam.Terrorist : CsTeam.CounterTerrorist;
    public override bool IsEnemy(CCSPlayerController a, CCSPlayerController b, bool ffa) =>
        SkillHelpers.IsEnemyPair(Slot(a), Team(a), Slot(b), Team(b), ffa);
    public override string Name(CCSPlayerController p) => $"Player{Slot(p)}";
    public override bool IsValidPlayer([NotNullWhen(true)] CCSPlayerController? p) => p is not null && !Disconnected;
    public override bool IsAlive([NotNullWhen(true)] CCSPlayerController? p) => IsValidPlayer(p) && !Dead;
    public bool OwnsDecoy, AcceptDecoy = true;
    public override bool HasWeapon(CCSPlayerController player, IWeaponService weapons, string weapon) =>
        weapon == "weapon_decoy" && OwnsDecoy;
    public override bool TryEquipDecoy(CCSPlayerController player) =>
        OwnsDecoy || (AcceptDecoy && Invocations("GiveWeapon").Any(a => Equals(a[1], "weapon_decoy")));
    public override void ExecuteClientCommand(CCSPlayerController player, string command) =>
        Calls.Add(("Select", [command]));
    public override bool IsHidden(CCSPlayerController player) => !IsVisible(player);
    public override bool IsVisible(CCSPlayerController p) => true;
    public override CCSPlayerController? Find(int slot) => Disconnected ? null : slot switch
    {
        1 => Owner, 2 => Victim, 3 => Second, _ => null
    };
    public override int HealthOf(CCSPlayerPawn pawn) => Health;
    public override int MaxHealthOf(CCSPlayerPawn pawn) => 100;
    public override int ArmorOf(CCSPlayerPawn pawn) => 25;
    public override int GetCash(CCSPlayerController? p) => Money;
    public override CCSPlayerPawn? GetAlivePawn(CCSPlayerController? p) => IsAlive(p) ? pawns[Slot(p) - 1] : null;
    public override Vector? Origin(CCSPlayerPawn? pawn) => pawn is null ? null :
        new(ReferenceEquals(pawn, pawns[0]) ? 0 : ReferenceEquals(pawn, pawns[1]) ? 100 : 150, 0, 0);
    public override Vector? CloneOrigin(CCSPlayerController? p) => p is null || OriginMissing ? null
        : Slot(p) == 1 && OwnerOrigins is { Count: > 0 } ? OwnerOrigins.Dequeue()
        : Origin(pawns[Slot(p) - 1]);
    public override Vector? AnyOrigin(CCSPlayerController p) => CloneOrigin(p);
    public override Vector? PlayerOrigin(CCSPlayerController p) => CloneOrigin(p);
    public override Vector? PawnOrigin(CCSPlayerController p) => CloneOrigin(p);
    public override QAngle Angles(CCSPlayerPawn pawn) => new(0, 0, 0);
    public override float EyeHeight(CCSPlayerPawn pawn) => 36;
    public override float VerticalSpeed(CCSPlayerPawn pawn) => 0;
    public override bool Grounded(CCSPlayerPawn pawn) => OnGround;
    public override uint PawnId(CCSPlayerController p) => (uint)Slot(p) + Life * 10;
    public override void Move(CCSPlayerPawn pawn, Vector? destination, QAngle? angles, Vector velocity) =>
        Calls.Add(("Move", [pawn, destination, angles, velocity]));

    public readonly List<(string Method, object?[] Args)> Calls = [];
    public IEnumerable<object?[]> Invocations(string name) => Calls.Where(c => c.Method == name).Select(c => c.Args);
    public WcsConfig Config { get; } = new();
    public Random Rng { get; init; } = new(7);
    public IPlayerStateManager State { get; }
    public ICombatService Combat { get; }
    public IWeaponService Weapons { get; }
    public IEffectsService Effects { get; }
    public ITeleportService Teleport { get; }
    public ISessionProvider Sessions { get; }
    public Timer AddTimer(float delay, Action callback, TimerFlags? flags = null)
    {
        Calls.Add(("AddTimer", [delay, callback, flags]));
        return null!;
    }
    public void RunNextFrame(Action action) => Calls.Add(("NextFrame", [action]));
    public void LogWarning(string message) => throw new InvalidOperationException(message);

    public PrimitiveScenario(bool simulateCombat = false)
    {
        Session = new() { Slot = 1, IsLoaded = true, CurrentRaceKey = "test", CooldownClock = () => Now };
        Weapons = Record<IWeaponService>();
        Effects = Record<IEffectsService>();
        Teleport = Record<ITeleportService>();
        Sessions = Record<ISessionProvider>();
        State = simulateCombat ? new PlayerStateManager(null!, Effects) { World = this } : Record<IPlayerStateManager>();
        Combat = simulateCombat ? new Services.CombatService(State, Effects, Sessions) { World = this } : Record<ICombatService>();
        Engine = new(this, new SkillExecutionEngine.DelayedPlayers(this, this));
    }

    internal T Record<T>() where T : class
    {
        var proxy = DispatchProxy.Create<T, ServiceRecorder>();
        ((ServiceRecorder)(object)proxy).Scenario = this;
        return proxy;
    }

    public class ServiceRecorder : DispatchProxy
    {
        internal PrimitiveScenario Scenario = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var method = targetMethod!;
            var a = args!;
            var s = Scenario;
            s.Calls.Add((method.Name, a));
            switch (method.Name)
            {
                case "GetRace": return Equals(a[0], s.Race.Key) ? s.Race : null;
                case "SetCustomData":
                    s.Data[(s.Slot((CCSPlayerController)a[0]!), (string)a[1]!)] = a[2];
                    return null;
                case "GetCustomData":
                    return s.Data.TryGetValue((s.Slot((CCSPlayerController)a[0]!), (string)a[1]!), out var value)
                        && method.ReturnType.IsInstanceOfType(value) ? value : a[2];
                case "GetBaseEvasionChance": return s.PassiveEvasion;
                case "IsBurnImmune": return s.BurnImmune;
                case "IsFreezeImmune": return s.FreezeImmune;
                case "IsHexed": return s.Hexed;
                case "GetRoundProcCount": return s.RoundProcCountValue;
                case "GetAlivePlayers":
                case "GetPlayersInRadius": return s.NoEnemies
                    ? new List<CCSPlayerController>()
                    : new List<CCSPlayerController> { s.Second, s.Victim };
                case "GetSession": return s.Session;
                case "IsUltimateImmune": return s.Immune;
                case "IsFriendlyFireAllowed": return s.FreeForAll;
                case "NormalizeWeaponName": return a[0];
                case "SpawnGrantCount": return s.SpawnGrants.GetValueOrDefault((string)a[1]!);
                case "IsSpawnGrantConsumed":
                    return s.SpawnGrants.GetValueOrDefault((string)a[1]!) >= Math.Max(1, (int)a[2]!);
                case "RecordSpawnGrant":
                    s.SpawnGrants[(string)a[1]!] = s.SpawnGrants.GetValueOrDefault((string)a[1]!) + 1;
                    return null;
                case "GetVictimEvasionChance": return s.Evasion;
                case "GetVictimDamageAbsorb": return s.Absorb;
                case "GetTimedDamageAbsorb": return s.TimedAbsorb;
                case "IsVoodooActive": return s.Voodoo;
                case "GetVictimMirror":
                    if (s.Mirror != null)
                    {
                        Array.Copy(s.Mirror, 1, a, 1, 5);
                        return null;
                    }
                    a[1] = a[2] = 0;
                    a[3] = a[5] = "";
                    a[4] = false;
                    return null;
                case "TryGetRewindSnapshot":
                    if (s.RewindMissing) { a[2] = new RewindSnapshot(0, new Vector(0, 0, 0), new QAngle(0, 0, 0), 0); return false; }
                    a[2] = new RewindSnapshot(7, new Vector(50, 0, 0), new QAngle(0, 0, 0), 95);
                    return true;
                case "GetCrosshairPoint": return s.CrosshairMissing ? null : new Vector(s.AimDistance, 0, 0);
                case "TeleportSafe":
                    return s.TeleportSafeResults is { Count: > 0 } ? s.TeleportSafeResults.Dequeue() : !s.Blocked;
                case "RespawnPlayer":
                case "TeleportToCrosshair":
                case "HasLineOfSight":
                case "DealDamage": return !s.Blocked;
                case "ReduceSkillDamage": return a[1];
            }
            return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
                ? Activator.CreateInstance(method.ReturnType) : null;
        }
    }

    public SkillContext Cast(string type, object? parameters = null, int level = 1, string target = "self",
        SkillTrigger trigger = SkillTrigger.PlayerAbility, bool lethal = false, bool reapply = false, string weapon = "ak47",
        Dictionary<string, List<double>>? values = null, int damageDealt = 40,
        bool noVictim = false, string? skillKey = null, bool spawnAttemptConsumed = false)
    {
        var action = new SkillActionConfig { Type = type, Target = target, LevelValues = values ?? new() };
        if (parameters != null)
            action.Params = JsonSerializer.SerializeToElement(parameters).Deserialize<Dictionary<string, JsonElement>>()!;
        var ctx = new SkillContext
        {
            World = this, Services = this, Owner = Owner, OwnerSession = Session, Race = Race,
            Skill = new() { Key = skillKey ?? (type == "freeze" ? "bash" : type), Name = type },
            SkillLevel = level, Trigger = trigger, Attacker = Victim,
            Victim = noVictim ? null : Victim, DamageDealt = damageDealt,
            IsLethalSavePhase = lethal, SameLifeReapply = reapply, WeaponName = weapon,
            SpawnWeaponAttemptConsumed = spawnAttemptConsumed
        };
        Engine.GetPrimitive(type).Execute(ctx, action);
        return ctx;
    }
}
