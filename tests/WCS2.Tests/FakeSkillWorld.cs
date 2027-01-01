using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using WCS2.Services;
using WCS2.Skills;
using WCS2.Skills.Primitives;
using GameTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace WCS2.Tests;

// Recording SkillWorld fake: controllers/pawns/weapons are opaque identity
// tokens, every native read is supplied from plain fields and every native
// write is recorded, so PlayerStateManager/TeleportService state logic can
// be driven end to end without a CS2 server.
internal sealed class FakeSkillWorld : SkillWorld
{
    internal static T Token<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    public readonly CCSPlayerController Owner = Token<CCSPlayerController>();
    public readonly CCSPlayerController Victim = Token<CCSPlayerController>();
    public readonly CCSPlayerController Stranger = Token<CCSPlayerController>();
    private readonly Dictionary<CCSPlayerController, int> _slots = new(ReferenceEqualityComparer.Instance);
    private readonly CCSPlayerPawn[] _pawns = [Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>(), Token<CCSPlayerPawn>()];
    public readonly CBasePlayerWeapon Weapon = Token<CBasePlayerWeapon>();
    public readonly CBaseModelEntity Gear1 = Token<CBaseModelEntity>();
    public readonly CBaseModelEntity Gear2 = Token<CBaseModelEntity>();
    public readonly CDynamicProp Prop = Token<CDynamicProp>();
    private readonly CCSWeaponBase _wrappedWeapon = Token<CCSWeaponBase>();
    private readonly CCSPlayer_MovementServices _movementServices = Token<CCSPlayer_MovementServices>();

    public readonly HashSet<CCSPlayerController> Valid = new(ReferenceEqualityComparer.Instance);
    public readonly HashSet<CCSPlayerController> Alive = new(ReferenceEqualityComparer.Instance);
    public readonly HashSet<CCSPlayerController> ConnectedSet = new(ReferenceEqualityComparer.Instance);
    public readonly Dictionary<int, ulong> Steam = new() { [1] = 101, [2] = 102, [3] = 103 };
    public readonly Dictionary<int, bool> Bot = new();
    public readonly Dictionary<int, CsTeam> Teams = new()
    {
        [1] = CsTeam.Terrorist, [2] = CsTeam.CounterTerrorist, [3] = CsTeam.Spectator
    };
    public float Now = 10f;
    public int TickCountValue = 1000;

    // Pawn reads
    public Vector OriginValue = new(10, 20, 30);
    public QAngle AnglesValue = new(0, 0, 0);
    public Vector VelocityValue = new(0, 0, 0);
    public uint FlagsValue;
    public float ViewOffsetZValue = 64f;
    public MoveType_t MoveTypeValue = MoveType_t.MOVETYPE_WALK;
    public float VelocityModifierValue = 1f;
    public Color RenderValue = Color.FromArgb(255, 255, 255, 255);
    public PlayerButtons ButtonsValue;
    public bool ControllingBotValue;
    public CCSPlayerPawn? ControlledPawnValue;
    public CCSPlayerPawn? OriginalBotPawnValue;
    public override bool ControllingBot(CCSPlayerController player) => ControllingBotValue;
    public override CCSPlayerPawn? ControlledPlayerPawn(CCSPlayerController player) => ControlledPawnValue;
    public override CCSPlayerPawn? OriginalBotPawn(CCSPlayerController player) => OriginalBotPawnValue;
    public override string WeaponDesignerName(CBasePlayerWeapon weapon) => "weapon_ak47";
    public bool PawnPresent = true;
    public bool PawnEntityAliveValue = true;
    public bool HasCollisionValue = true;
    public uint PawnIndexValue;
    public bool HasPawnHandleValue = true;
    public uint PawnRawValue = 77;
    public readonly int[] Hp = [0, 80, 100, 100];
    public readonly int[] MaxHp = [0, 100, 100, 100];
    public readonly int[] Armor = [0, 25, 0, 0];
    public int? CashValue = 1000;

    // Weapon reads
    public bool WeaponPresent = true;
    public bool WeaponValid = true;
    public uint WeaponRaw = 555;
    public int Clip = 30;
    public int Reserve = 90;
    public int BaseMaxClipValue = 30;
    public bool InReloadValue;
    public int NextAttackTickValue;
    public nint WeaponHandleValue = 1234;
    public nint? MovementHandleValue = 4321;
    public ulong? MovementButtonsValue;
    public readonly HashSet<object> ValidEntities = new(ReferenceEqualityComparer.Instance);

    // Recorded writes
    public readonly List<float> VelocityModifierWrites = [];
    public readonly List<float> GravityWrites = [];
    public readonly List<MoveType_t> MoveTypeWrites = [];
    public readonly List<(CBaseModelEntity Entity, Color Color)> RenderWrites = [];
    public readonly List<(bool Enabled, Color Color)> GlowWrites = [];
    public readonly List<uint> FovWrites = [];
    public readonly List<float> ScaleWrites = [];
    public readonly List<byte> CollisionGroupWrites = [];
    public readonly List<int> CashWrites = [];
    public int HelmetWrites;
    public readonly List<(Vector? Dest, QAngle? Angles, Vector Vel)> Moves = [];
    public readonly List<CBaseEntity> RemovedEntities = [];
    public readonly List<string> ChatMessages = [];
    public readonly List<string> ClientCommands = [];
    public readonly List<CCSPlayerController> Respawned = [];
    public readonly List<Action> NextFrameCallbacks = [];
    public readonly List<int> ClipWrites = [];
    public int ClipNotifyCount;
    public readonly List<int> NextAttackTickWrites = [];
    public int SuppressRecoilCalls;
    public string? LastPropModel;
    public bool PropCreationFails;
    public uint PropIndexValue = 900;
    public readonly Dictionary<CsTeam, List<Vector>> Spawns = new();
    // EffectsService sound/message routing
    public readonly List<CCSPlayerController> PlayerList = [];
    public readonly Dictionary<int, Vector> Origins = new();
    public readonly HashSet<int> HiddenSlots = new();
    public readonly List<string> CenterMessages = [];
    public bool OriginMissing;
    public bool EntityOriginThrows;

    public readonly List<(GameTimer Token, Action Callback, TimerFlags Flags, float Delay)> Timers = [];
    public readonly List<GameTimer> Cancelled = [];

    public FakeSkillWorld()
    {
        _slots[Owner] = 1;
        _slots[Victim] = 2;
        _slots[Stranger] = 3;
        Valid.Add(Owner);
        Valid.Add(Victim);
        Alive.Add(Owner);
        Alive.Add(Victim);
        ConnectedSet.Add(Owner);
        ConnectedSet.Add(Victim);
        ValidEntities.Add(Weapon);
        ValidEntities.Add(Prop);
        ValidEntities.Add(Gear1);
        ValidEntities.Add(Gear2);
        PlayerList.Add(Owner);
        PlayerList.Add(Victim);
    }

    public CCSPlayerPawn PawnOf(int slot) => _pawns[slot];
    public Action LastCallback => Timers[^1].Callback;
    public void RunNextFrameCallbacks()
    {
        var callbacks = NextFrameCallbacks.ToArray();
        NextFrameCallbacks.Clear();
        foreach (var callback in callbacks) callback();
    }

    public override bool EntityValid(CCSPlayerController player) => player != null && Valid.Contains(player);
    public override bool EntityValid(CBaseEntity? entity) =>
        entity != null && (ValidEntities.Contains(entity) || (ReferenceEquals(entity, Weapon) && WeaponValid));
    public override int Slot(CCSPlayerController player) => _slots[player];
    public override ulong SteamId(CCSPlayerController player) => Steam[Slot(player)];
    public override bool IsBot(CCSPlayerController player) => Bot.GetValueOrDefault(Slot(player));
    public override bool IsHltv(CCSPlayerController player) => false;
    public override CsTeam Team(CCSPlayerController player) => Teams[Slot(player)];
    public override bool Connected(CCSPlayerController player) => ConnectedSet.Contains(player);
    public override CCSPlayerController? Find(int slot) => Valid.FirstOrDefault(p => _slots[p] == slot);
    public override float Time => Now;
    public override int TickCount => TickCountValue;
    public override bool PawnAlive(CCSPlayerController player) => Alive.Contains(player);
    public override CCSPlayerPawn? Pawn(CCSPlayerController player) =>
        PawnPresent && Valid.Contains(player) ? _pawns[Slot(player)] : null;
    public override bool TryLivePawn([NotNullWhen(true)] CCSPlayerController? player, out CCSPlayerPawn pawn)
    {
        pawn = player != null && Alive.Contains(player) ? _pawns[Slot(player)] : null!;
        return pawn != null;
    }
    public override Vector? PlayerOrigin(CCSPlayerController player) => OriginValue;
    public override Vector? Origin(CCSPlayerPawn? pawn) => pawn == null ? null : OriginValue;
    public override IEnumerable<CCSPlayerController> Players() => PlayerList;
    public override Vector? CloneOrigin(CCSPlayerController? player) => player == null || OriginMissing ? null
        : Origins.GetValueOrDefault(Slot(player), OriginValue);
    public override Vector? PawnOrigin(CCSPlayerController player) =>
        PawnPresent && Valid.Contains(player) && !OriginMissing
            ? Origins.GetValueOrDefault(Slot(player), OriginValue) : null;
    public override bool Concealed(CCSPlayerController player) => HiddenSlots.Contains(Slot(player));
    public override bool IsHidden(CCSPlayerController player) => Concealed(player);
    public override bool IsVisible(CCSPlayerController player) => !Concealed(player);
    public override Vector? EntityOrigin(CBaseEntity entity) => EntityOriginThrows
        ? throw new InvalidOperationException("origin gone")
        : OriginMissing ? null : OriginValue;
    public override bool SameEntity(CCSPlayerController a, CCSPlayerController b) => ReferenceEquals(a, b);
    public override void PrintToCenter(CCSPlayerController player, string message) => CenterMessages.Add(message);
    public override QAngle Angles(CCSPlayerPawn pawn) => AnglesValue;
    public override Vector Velocity(CCSPlayerPawn pawn) => VelocityValue;
    public override uint FlagsOf(CCSPlayerPawn pawn) => FlagsValue;
    public override float ViewOffsetZ(CCSPlayerPawn pawn) => ViewOffsetZValue;
    public override MoveType_t MoveTypeOf(CCSPlayerPawn pawn) => MoveTypeValue;
    public override float VelocityModifierOf(CCSPlayerPawn pawn) => VelocityModifierValue;
    public override Color RenderOf(CCSPlayerPawn pawn) => RenderValue;
    public override PlayerButtons ButtonsOf(CCSPlayerController player) => ButtonsValue;
    public override bool PawnEntityAlive(CCSPlayerPawn? pawn) => pawn != null && PawnEntityAliveValue;
    public override uint PawnIndexOf(CCSPlayerController player) => PawnIndexValue;
    public override bool HasPawnHandle(CCSPlayerController player, out uint raw)
    {
        raw = PawnRawValue;
        return HasPawnHandleValue;
    }
    private int Index(CCSPlayerPawn pawn) => Array.FindIndex(_pawns, p => ReferenceEquals(p, pawn));
    public override int HealthOf(CCSPlayerPawn pawn) => Hp[Index(pawn)];
    public override int MaxHealthOf(CCSPlayerPawn pawn) => MaxHp[Index(pawn)];
    public override int ArmorOf(CCSPlayerPawn pawn) => Armor[Index(pawn)];
    public override void WriteHealth(CCSPlayerPawn pawn, int value, bool setMax = false)
    {
        Hp[Index(pawn)] = value;
        if (setMax) MaxHp[Index(pawn)] = value;
    }
    public override void WriteArmor(CCSPlayerPawn pawn, int value) => Armor[Index(pawn)] = value;
    public override GameTimer Schedule(BasePlugin plugin, float seconds, Action callback, TimerFlags flags)
    {
        var token = Token<GameTimer>();
        Timers.Add((token, callback, flags, seconds));
        return token;
    }
    public override void Cancel(GameTimer timer) => Cancelled.Add(timer);
    public override void NextFrame(Action action) => NextFrameCallbacks.Add(action);
    public override void Move(CCSPlayerPawn pawn, Vector? destination, QAngle? angles, Vector velocity) =>
        Moves.Add((destination, angles, velocity));
    public override void RemoveEntity(CBaseEntity entity) => RemovedEntities.Add(entity);
    public override void PrintToChat(CCSPlayerController player, string message) => ChatMessages.Add(message);
    public readonly List<CCSPlayerPawn> KnifeChecks = [];
    public override void EnforceKnife(CCSPlayerPawn pawn) => KnifeChecks.Add(pawn);
    public override void ExecuteClientCommand(CCSPlayerController player, string command) => ClientCommands.Add(command);
    public override void Respawn(CCSPlayerController player) => Respawned.Add(player);
    public override IReadOnlyList<Vector> SpawnOrigins(CsTeam team) =>
        Spawns.TryGetValue(team, out var list) ? list : Array.Empty<Vector>();

    public override void WriteVelocityModifier(CCSPlayerPawn pawn, float value)
    {
        VelocityModifierValue = value;
        VelocityModifierWrites.Add(value);
    }
    public override void WriteGravity(CCSPlayerPawn pawn, float scale) => GravityWrites.Add(scale);
    public override void WriteMoveType(CCSPlayerPawn pawn, MoveType_t moveType)
    {
        MoveTypeValue = moveType;
        MoveTypeWrites.Add(moveType);
    }
    public override void WriteRender(CBaseModelEntity entity, Color color)
    {
        RenderWrites.Add((entity, color));
        if (entity is CCSPlayerPawn) RenderValue = color;
    }
    public override IReadOnlyList<CBaseModelEntity> GearEntities(CCSPlayerPawn pawn) => [Gear1, Gear2];
    public override void WriteGlow(CCSPlayerPawn pawn, bool enabled, Color color) => GlowWrites.Add((enabled, color));
    public override void WriteFov(CCSPlayerController player, uint fov) => FovWrites.Add(fov);
    public override void WriteScale(CCSPlayerPawn pawn, float scale) => ScaleWrites.Add(scale);
    public override bool HasCollision(CCSPlayerPawn pawn) => HasCollisionValue;
    public override void WriteCollisionGroup(CCSPlayerPawn pawn, byte group) => CollisionGroupWrites.Add(group);
    public override int? CashAccount(CCSPlayerController player) => CashValue;
    public override void WriteCash(CCSPlayerController player, int amount)
    {
        CashValue = amount;
        CashWrites.Add(amount);
    }
    public override void WriteHelmet(CCSPlayerPawn pawn) => HelmetWrites++;
    public override CDynamicProp? CreatePropDisguise(CCSPlayerPawn pawn, string modelPath)
    {
        LastPropModel = modelPath;
        return PropCreationFails ? null : Prop;
    }
    public override uint PropIndex(CDynamicProp prop) => PropIndexValue;

    public override (CBasePlayerWeapon? Weapon, uint Raw) ActiveWeapon(CCSPlayerPawn pawn) =>
        WeaponPresent ? (Weapon, WeaponRaw) : (null, 0u);
    public override nint WeaponHandle(CBasePlayerWeapon weapon) => WeaponHandleValue;
    public override CCSWeaponBase WrapWeapon(nint handle) => _wrappedWeapon;
    public override bool WeaponInReload(CCSWeaponBase weapon) => InReloadValue;
    public override int ClipOf(CBasePlayerWeapon weapon) => Clip;
    public override int ReserveOf(CBasePlayerWeapon weapon) => Reserve;
    public override void WriteClip(CBasePlayerWeapon weapon, int clip)
    {
        Clip = clip;
        ClipWrites.Add(clip);
    }
    public override void NotifyClipChanged(CBasePlayerWeapon weapon) => ClipNotifyCount++;
    public override int BaseMaxClip(CBasePlayerWeapon weapon) => BaseMaxClipValue;
    public override void BoostClip(CBasePlayerWeapon weapon, float multiplier) =>
        Clip = WeaponService.ExtendFullClip(Clip, BaseMaxClipValue, multiplier);
    public override int NextAttackTickOf(CBasePlayerWeapon weapon) => NextAttackTickValue;
    public override void WriteNextAttackTick(CBasePlayerWeapon weapon, int tick)
    {
        NextAttackTickValue = tick;
        NextAttackTickWrites.Add(tick);
    }
    public override nint? MovementServicesHandle(CCSPlayerPawn pawn) => MovementHandleValue;
    public override CCSPlayer_MovementServices WrapMovementServices(nint handle) => _movementServices;
    public override ulong? MovementButtonState(CCSPlayer_MovementServices services) => MovementButtonsValue;
    public override ulong? MovementButtonState(CCSPlayerPawn pawn) => MovementButtonsValue;
    public override void SuppressRecoil(CCSPlayerPawn pawn, CCSWeaponBase weapon) => SuppressRecoilCalls++;
}

// IEffectsService recorder shared by the native-write tests.
internal class EffectsRecorder : DispatchProxy
{
    public readonly List<(string Method, object?[] Args)> Calls = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        Calls.Add((method!.Name, args ?? []));
        return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
            ? Activator.CreateInstance(method.ReturnType) : null;
    }
    public static (IEffectsService Service, EffectsRecorder Recorder) Create()
    {
        var proxy = DispatchProxy.Create<IEffectsService, EffectsRecorder>();
        return (proxy, (EffectsRecorder)(object)proxy);
    }
}
