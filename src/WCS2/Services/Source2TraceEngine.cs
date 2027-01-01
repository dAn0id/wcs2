using System.Numerics;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Core;

namespace WCS2.Services;

/// <summary>
/// Source 2 interaction layers matching CS2 HL2SDK / libserver.so (CS2 1.42.0.1).
/// </summary>
[Flags]
public enum Cs2InteractionLayers : ulong
{
    None = 0,
    Solid = 0x1,              // World walls / floors / ceilings
    Window = 0x2,             // Windows / glass
    Trigger = 0x4,
    PassBullets = 0x8,        // Grates / fences / pass-bullets
    Sky = 0x10,
    Water = 0x20,
    Slime = 0x40,
    Ladder = 0x80,
    Pickup = 0x100,
    BlockLos = 0x200,
    BlockLight = 0x400,
    NoDraw = 0x800,
    PlayerClip = 0x1000,
    NpcClip = 0x2000,
    WorldGeometry = 0x4000,
    Hitboxes = 0x8000,
    TouchAll = 0x20000,
    Player = 0x40000,
    Npc = 0x80000,
    PhysicsProp = 0x100000,   // Solid / physics props & doors
    Debris = 0x200000,
    StaticLevel = 0x40000000,

    /// <summary>
    /// Valve CS2 1.42.0.1 live libserver.so MASK_PLAYERSOLID | 0x8 (0x1C300BUL):
    /// Solid | Window | PassBullets | PlayerClip | NpcClip | Player | Npc | PhysicsProp.
    /// </summary>
    MaskPlayerSolid = Solid | Window | PassBullets | PlayerClip | NpcClip | Player | Npc | PhysicsProp
}

/// <summary>
/// Managed projection of a Source 2 CGameTrace result returned by line or hull traces.
/// </summary>
public readonly struct TraceHitResult
{
    public Vector3 StartPos { get; init; }
    public Vector3 EndPos { get; init; }
    public Vector3 Normal { get; init; }
    public Vector3 HitPosition { get; init; }
    public float Fraction { get; init; }
    public bool StartInSolid { get; init; }
    public IntPtr HitEntity { get; init; }

    public bool DidHit => Fraction < 1.0f || StartInSolid;
}

/// <summary>
/// Self-contained, crash-safe Source 2 physics raycast &amp; AABB hull tracer for Linux x64 CS2.
/// Supports dynamic ELF64 auto-resolution (RTTI + VProf xref + caller consensus) with
/// configurable fallback/override via configs/gamedata.json and 32-byte aligned native buffers.
///
/// The native ABI layouts below were verified against one specific libserver.so
/// build (see <see cref="Config.AbiGateConfig"/>). A new build-id/SHA-256 alone
/// does NOT force degraded mode: an unknown build triggers revalidation instead.
/// Resolution (dynamic discovery and/or signatures, all-or-nothing, bounds,
/// segment contracts, pattern strength, caller/RTTI consensus, and a
/// dynamic-vs-signature cross-check in auto mode) plus the diagnostic probe at a
/// known geometry must pass before gameplay traces run; until the probe passes,
/// gameplay stays in the same degraded mode as <c>use_native_trace=false</c>
/// (line-of-sight checks fail open, dash-teleport fallback) and only the
/// controlled verification probe may make native calls. Finding the expected
/// addresses alone cannot establish ABI compatibility — see MANUAL.md,
/// "Native trace revalidation after a CS2 update", for exactly which checks
/// establish which confidence and what residual risk remains. If targets cannot
/// be resolved reliably, module identity/ABI is uncertain, or the probe fails,
/// native tracing is disabled early with the reason and resolution source logged.
/// </summary>
public unsafe class Source2TraceEngine
{
    // --- Native Source 2 Trace ABI Structs ---

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    internal delegate bool TraceShapeDelegate(
        IntPtr gameTraceManager,
        NativeRay* ray,
        Vector3* start,
        Vector3* end,
        NativeTraceFilter* filter,
        NativeGameTrace* trace);

    [StructLayout(LayoutKind.Explicit, Size = 0x30)]
    internal struct NativeRay
    {
        [FieldOffset(0x00)] public Vector3 Mins;
        [FieldOffset(0x0C)] public Vector3 Maxs;
        [FieldOffset(0x28)] public byte Type; // 0 = Line, 2 = Hull

        public static NativeRay Line() => new() { Type = 0 };

        public static NativeRay Hull(Vector3 mins, Vector3 maxs) => new()
        {
            Mins = mins,
            Maxs = maxs,
            Type = 2
        };
    }

    // Verified against HL2SDK cs2 gametrace.h & CS2 1.42.0.1 TraceFunc (0x1742a82..0x1742acb)
    [StructLayout(LayoutKind.Explicit, Size = 0x48)]
    internal struct NativeTraceFilter
    {
        [FieldOffset(0x00)] public IntPtr Vtable;
        [FieldOffset(0x08)] public ulong InteractsWith;
        [FieldOffset(0x10)] public ulong InteractsExclude;
        [FieldOffset(0x18)] public ulong InteractsAs;
        [FieldOffset(0x20)] public uint SkipEntity0;
        [FieldOffset(0x24)] public uint SkipEntity1;
        [FieldOffset(0x28)] public uint SkipOwner0;
        [FieldOffset(0x2C)] public uint SkipOwner1;
        [FieldOffset(0x30)] public ushort Hierarchy0;
        [FieldOffset(0x32)] public ushort Hierarchy1;
        [FieldOffset(0x34)] public ushort IncludedDetailLayers;
        [FieldOffset(0x36)] public byte TargetDetailLayer;
        [FieldOffset(0x37)] public byte ObjectSetMask;
        [FieldOffset(0x38)] public byte CollisionGroup;
        [FieldOffset(0x39)] public byte Bits;
        [FieldOffset(0x3A)] public byte IterateEntities;

        public static NativeTraceFilter Create(IntPtr vtable, ulong interactsWith, uint skipEntityId, ushort hierarchyId)
        {
            return new NativeTraceFilter
            {
                Vtable = vtable,
                InteractsWith = interactsWith,
                InteractsExclude = 0,
                InteractsAs = 0,
                SkipEntity0 = skipEntityId,
                SkipEntity1 = 0xFFFFFFFFu,
                SkipOwner0 = skipEntityId,
                SkipOwner1 = 0xFFFFFFFFu,
                Hierarchy0 = hierarchyId,
                Hierarchy1 = 0,
                IncludedDetailLayers = 0xFFFF,
                TargetDetailLayer = 0,
                ObjectSetMask = 0x0F, // RNQUERY_OBJECTS_ALL (static | keyframed | dynamic | locatable)
                CollisionGroup = 3,   // Matches TraceFunc 0x4903 at [0x38..0x39] in live CS2 1.42.0.1 libserver.so
                Bits = 0x49,          // HitSolid | ShouldIgnoreDisabledPairs | IterateEntities
                IterateEntities = 0   // Both native callers (TraceFunc 0x1742acb & 0xab7c28) write 0 at [0x3A]
            };
        }
    }

    // Verified against HL2SDK cs2 gametrace.h & CS2 1.42.0.1 CGameTrace::Init (0x1e79800).
    // Padded to 0x100 (256 bytes) and allocated 32-byte aligned so 0x30 movaps can never fault.
    [StructLayout(LayoutKind.Explicit, Size = 0x100)]
    internal struct NativeGameTrace
    {
        [FieldOffset(0x08)] public IntPtr HitEntity;
        [FieldOffset(0x78)] public Vector3 StartPos;
        [FieldOffset(0x84)] public Vector3 EndPos;
        [FieldOffset(0x90)] public Vector3 Normal;
        [FieldOffset(0x9C)] public Vector3 HitPosition;
        [FieldOffset(0xAC)] public float Fraction;
        [FieldOffset(0xB0)] public int Unk001;
        [FieldOffset(0xB4)] public int Triangle;
        [FieldOffset(0xB8)] public short HitboxBoneIndex;
        [FieldOffset(0xBA)] public byte RayType;
        [FieldOffset(0xBB)] public byte StartInSolid;
        [FieldOffset(0xBC)] public byte ExactHitPoint;

        public static NativeGameTrace Initialized() => new()
        {
            Fraction = 1.0f,
            Unk001 = -1,
            Triangle = -1,
            HitboxBoneIndex = -1,
            RayType = 0,
            StartInSolid = 0,
            ExactHitPoint = 0
        };
    }

    // --- Lifecycle & Configuration Reload ---

    private readonly ILogger _logger;
    private GamedataConfig _gamedata;
    private TraceShapeDelegate? _traceShape;
    private IntPtr _traceShapeAddr;
    private IntPtr _gameTraceManagerPtrAddr;
    private IntPtr _traceFilterVtable;
    private IntPtr _moduleRuntimeBase;
    private string _traceShapeSource = "unresolved";
    private string _gtmSource = "unresolved";
    private string _vtableSource = "unresolved";
    private bool _initialized;
    private bool _selfTestFailed;
    // Resolution + static compatibility checks passed, but the diagnostic probe
    // has not yet passed for this build/config (unknown build, manual override
    // on an unknown build, or reload after failed probes). Gameplay traces stay
    // on the dash fallback; only the controlled verification probe may run.
    private bool _revalidationPending;
    private bool _manualOverrideInvalid;
    private string? _moduleBuildId;
    private string? _moduleSha256;
    private string _compatibilityStatus = "uninitialized";
    private string? _unavailableReason;
    private bool _lastEnabled;
    private string? _lastGamedataFingerprint;

    public bool IsEnabled { get; private set; }

    /// <summary>Gameplay traces may run: enabled, resolved, probe-verified.</summary>
    public virtual bool IsAvailable => IsEnabled && _initialized && !_selfTestFailed && !_revalidationPending;

    /// <summary>
    /// The controlled verification probe (self-test at a known geometry) may run:
    /// resolution and static compatibility checks passed, even while gameplay is
    /// still degraded pending revalidation or after failed probes + reload.
    /// </summary>
    internal bool CanRunVerificationProbe => IsEnabled && _initialized && _traceShape != null;

    // Diagnostics for tests/status: identity and compatibility state of the
    // last seen libserver.so build.
    internal bool RevalidationPending => _revalidationPending;
    internal bool SelfTestFailed => _selfTestFailed;
    internal string CompatibilityStatus => _compatibilityStatus;
    internal string? UnavailableReason => _unavailableReason;
    internal bool ManualOverrideActive => _gamedata.ManualOverrideActive;
    internal bool ManualOverrideInvalid => _manualOverrideInvalid;
    internal string? ModuleBuildId => _moduleBuildId;
    internal string? ModuleSha256 => _moduleSha256;

    // Test seam: replaces libserver.so loading so resolution branches can run
    // against a fake module; null in production (real ELF64 loader).
    private readonly Func<string, ILogger, ElfLoadedModule?>? _moduleLoader;

    public Source2TraceEngine(ILogger logger, bool enabled = false, GamedataConfig? gamedata = null)
        : this(logger, enabled, gamedata, moduleLoader: null)
    {
    }

    internal Source2TraceEngine(ILogger logger, bool enabled, GamedataConfig? gamedata,
        Func<string, ILogger, ElfLoadedModule?>? moduleLoader)
    {
        _moduleLoader = moduleLoader;
        _logger = logger;
        _gamedata = gamedata ?? new GamedataConfig();
        _gamedata.Normalize();
        IsEnabled = enabled;
        _lastEnabled = enabled;
        _lastGamedataFingerprint = ComputeGamedataFingerprint(_gamedata);

        if (!enabled)
        {
            _logger.LogInformation("[WCS2] Source2TraceEngine disabled by config (use_native_trace=false); using safe managed teleport fallback.");
            return;
        }

        EnsureInitialized(forceReinitialize: true);
    }

    public void Reload(bool enabled, GamedataConfig gamedata)
    {
        var nextGamedata = gamedata ?? new GamedataConfig();
        nextGamedata.Normalize();
        string nextFingerprint = ComputeGamedataFingerprint(nextGamedata);

        // A prior probe failure is deliberately NOT cleared by reload: gameplay
        // stays on the dash fallback until a controlled verification probe passes
        // again (scheduled automatically once prerequisites exist). Clearing it
        // here would make IsAvailable true immediately after reload with an
        // unchanged config, before any revalidation happened.
        // Skip re-parsing libserver.so when native tracing stays enabled and the gamedata config has not changed.
        if (enabled && _lastEnabled && _initialized
            && string.Equals(_lastGamedataFingerprint, nextFingerprint, StringComparison.Ordinal))
        {
            _gamedata = nextGamedata;
            IsEnabled = true;
            _logger.LogInformation(
                "[WCS2] Source2TraceEngine config unchanged on reload; reusing cached native trace symbols{Pending}.",
                _selfTestFailed || _revalidationPending
                    ? "; gameplay stays on dash-teleport until the verification probe passes"
                    : string.Empty);
            return;
        }

        _gamedata = nextGamedata;
        IsEnabled = enabled;
        _lastEnabled = enabled;
        _lastGamedataFingerprint = nextFingerprint;

        if (!enabled)
        {
            _initialized = false;
            _traceShape = null;
            _traceShapeAddr = IntPtr.Zero;
            _gameTraceManagerPtrAddr = IntPtr.Zero;
            _traceFilterVtable = IntPtr.Zero;
            _traceShapeSource = "disabled";
            _gtmSource = "disabled";
            _vtableSource = "disabled";
            _compatibilityStatus = "disabled";
            _unavailableReason = "use_native_trace=false";
            _logger.LogInformation("[WCS2] Source2TraceEngine disabled on reload (use_native_trace=false); using safe managed teleport fallback.");
            return;
        }

        EnsureInitialized(forceReinitialize: true);
    }

    internal static string ComputeGamedataFingerprint(GamedataConfig gd)
    {
        static string FormatSig(SignatureEntry? entry)
            => entry == null ? string.Empty : $"{entry.Pattern}|{entry.RipOffset}|{entry.InstrSize}";

        string mode = (gd.ResolutionMode ?? "auto").Trim().ToLowerInvariant();
        string vprof = gd.Dynamic?.TraceShapeVprofString ?? string.Empty;
        string rtti = gd.Dynamic?.TraceFilterRttiName ?? string.Empty;
        var sigs = gd.LinuxSignatures;
        var gate = gd.AbiGate;
        return string.Join('\n',
            mode,
            vprof,
            rtti,
            FormatSig(sigs?.TraceShape),
            FormatSig(sigs?.GameTraceManager),
            FormatSig(sigs?.TraceFilterVtable),
            // The ABI gate is part of the fingerprint: recording a verified build-id
            // (or toggling the operator override) must force re-initialization on
            // wcs_reload instead of reusing a blocked/cached state.
            gate?.AllowUnverifiedBuild == true ? "abi-gate:override" : "abi-gate:enforced",
            gd.ManualOverrideActive ? "manual-override:active"
                : gd.ManualOverrideInvalid ? $"manual-override:invalid:{gd.ManualOverrideInvalidReason}"
                : "manual-override:none",
            string.Join(',', gate?.VerifiedBuildIds ?? Enumerable.Empty<string>()),
            string.Join(',', gate?.VerifiedSha256 ?? Enumerable.Empty<string>()));
    }

    // --- Symbol Resolution (Dynamic ELF64 + Gamedata Fallback) ---

    private bool EnsureInitialized(bool forceReinitialize = false)
    {
        if (_initialized && !forceReinitialize) return true;

        _initialized = false;
        _revalidationPending = false;
        _manualOverrideInvalid = false;
        _compatibilityStatus = "uninitialized";
        _unavailableReason = null;
        _traceShape = null;
        _traceShapeAddr = IntPtr.Zero;
        _gameTraceManagerPtrAddr = IntPtr.Zero;
        _traceFilterVtable = IntPtr.Zero;
        _traceShapeSource = "unresolved";
        _gtmSource = "unresolved";
        _vtableSource = "unresolved";

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            _compatibilityStatus = "check-failed";
            _unavailableReason = "not Linux x64";
            _logger.LogWarning("[WCS2] Source2TraceEngine: Linux x64 resolution only; tracing disabled on this OS.");
            return false;
        }

        try
        {
            // With a test module loader there is no server process to ask for the path.
            string serverPath = _moduleLoader != null ? "libserver.so" : Addresses.ServerPath;
            string mode = (_gamedata.ResolutionMode ?? "auto").Trim().ToLowerInvariant();
            bool allowDynamic = mode is "auto" or "dynamic";
            bool allowGamedata = mode is "auto" or "gamedata" or "manual";
            if (!allowDynamic && !allowGamedata)
            {
                _compatibilityStatus = "check-failed";
                _unavailableReason = $"invalid resolution_mode '{mode}'";
                _logger.LogError("[WCS2] Source2TraceEngine: invalid resolution_mode '{Mode}' (expected auto, dynamic, gamedata, or manual). Native tracing disabled safely.", mode);
                return false;
            }

            // A present-but-invalid manual override means the admin explicitly wanted
            // manual values; degrading is safer than silently using auto/gamedata
            // values they meant to replace. No native call happens in this state.
            if (_gamedata.ManualOverrideInvalid)
            {
                _manualOverrideInvalid = true;
                _compatibilityStatus = "check-failed";
                _unavailableReason = $"invalid {GamedataConfig.OverrideFileName}: {_gamedata.ManualOverrideInvalidReason ?? "unknown"}";
                _logger.LogWarning(
                    "[WCS2] Source2TraceEngine: {File} is invalid ({Reason}); native tracing stays DISABLED " +
                    "in degraded mode (line-of-sight checks fail open, dash-teleport fallback). " +
                    "Fix or delete configs/{File} and run wcs_reload.",
                    GamedataConfig.OverrideFileName, _gamedata.ManualOverrideInvalidReason ?? "unknown",
                    GamedataConfig.OverrideFileName);
                return false;
            }

            // A valid manual override is signatures-only, enforced here as well as
            // in override validation/loading: dynamic/auto resolution must never
            // silently bypass the admin's patterns (that made the override report
            // success while doing zero manual lookups).
            if (_gamedata.ManualOverrideActive)
            {
                allowDynamic = false;
                allowGamedata = true;
                mode = "manual";
            }

            ElfLoadedModule? elfModule = _moduleLoader != null
                ? _moduleLoader(serverPath, _logger)
                : ElfSymbolResolver.TryLoadModule(serverPath, _logger, out var loaded) ? loaded : null;
            if (elfModule == null)
            {
                _compatibilityStatus = "check-failed";
                _unavailableReason = "module identity/metadata could not be verified";
                _logger.LogError("[WCS2] Source2TraceEngine: failed to load ELF64 metadata/bounds for '{Path}' (module identity unverified). Native tracing disabled safely; dash-teleport fallback active.", serverPath);
                return false;
            }

            IntPtr runtimeBase = elfModule.RuntimeBase;
            ElfModuleBounds moduleBounds = elfModule.Bounds;

            // Bounds are mandatory: without PT_LOAD ranges no resolved address can be
            // proven to lie inside the mapped module.
            if (!moduleBounds.HasBounds)
            {
                _compatibilityStatus = "check-failed";
                _unavailableReason = "no PT_LOAD module bounds";
                _logger.LogError("[WCS2] Source2TraceEngine: no PT_LOAD module bounds for '{Path}'; native tracing disabled safely.", serverPath);
                return false;
            }
            _moduleBuildId = elfModule.BuildId;
            _moduleSha256 = elfModule.Sha256;

            // Build identity is reported, never used as a pre-resolution gate: an
            // unknown build triggers revalidation (resolution + static checks +
            // diagnostic probe) instead of degraded mode. Only a verified build
            // (or the explicit allow_unverified_build operator override) may run
            // gameplay traces before the probe has passed for this build/config.
            AbiGateDecision gateDecision = EvaluateAbiGate(elfModule.BuildId, elfModule.Sha256, _gamedata.AbiGate);
            bool probeRequiredBeforeGameplay =
                gateDecision == AbiGateDecision.UnknownBuildRequiresRevalidation || _selfTestFailed;
            switch (gateDecision)
            {
                case AbiGateDecision.Verified:
                    _logger.LogInformation(
                        "[WCS2] Source2TraceEngine: libserver.so build verified for the native trace ABI (build-id={BuildId}).",
                        elfModule.BuildId ?? "<none>");
                    break;
                case AbiGateDecision.AllowedByOverride:
                    _logger.LogWarning(
                        "[WCS2] Source2TraceEngine: abi_gate.allow_unverified_build=true overrides revalidation " +
                        "for unverified libserver.so build (build-id={BuildId}, sha256={Sha256}); gameplay traces " +
                        "may run before the diagnostic probe passes, at the operator's crash risk.",
                        elfModule.BuildId ?? "<none>", elfModule.Sha256 ?? "<unknown>");
                    break;
                default:
                    _logger.LogWarning(
                        "[WCS2] Source2TraceEngine: unknown libserver.so build (build-id={BuildId}, sha256={Sha256}); " +
                        "revalidating instead of degrading: resolving trace targets{Source} and requiring the " +
                        "diagnostic probe to pass before gameplay traces. Until then Human Alliance teleport " +
                        "uses the physics dash automatically (no race JSON edit needed).",
                        elfModule.BuildId ?? "<none>", elfModule.Sha256 ?? "<unknown>",
                        _gamedata.ManualOverrideActive
                            ? " from the manual override patterns (revalidated against this module; no permanent trust)"
                            : " dynamically and/or via signatures");
                    break;
            }

            IntPtr traceShapeAddr = IntPtr.Zero;
            IntPtr gtmPtrAddr = IntPtr.Zero;
            IntPtr vtableAddr = IntPtr.Zero;
            bool resolvedComplete = false;

            // 1. Dynamic ELF64 resolution (all-or-nothing: require all 3 symbols within loaded module bounds)
            if (allowDynamic)
            {
                var dyn = elfModule.ResolveDynamic(
                    _gamedata.Dynamic.TraceShapeVprofString,
                    _gamedata.Dynamic.TraceFilterRttiName,
                    _logger);

                bool dynComplete = dyn.TraceShapeAddress != IntPtr.Zero
                                   && dyn.GameTraceManagerAddress != IntPtr.Zero
                                   && dyn.TraceFilterVtableAddress != IntPtr.Zero
                                   && moduleBounds.ContainsAddress(dyn.TraceShapeAddress)
                                   && moduleBounds.ContainsAddress(dyn.GameTraceManagerAddress)
                                   && moduleBounds.ContainsAddress(dyn.TraceFilterVtableAddress)
                                   && elfModule.ValidateSymbolAddress(TraceSymbolKind.TraceShape, dyn.TraceShapeAddress, _logger)
                                   && elfModule.ValidateSymbolAddress(TraceSymbolKind.GameTraceManager, dyn.GameTraceManagerAddress, _logger)
                                   && elfModule.ValidateSymbolAddress(TraceSymbolKind.TraceFilterVtable, dyn.TraceFilterVtableAddress, _logger);

                if (dynComplete)
                {
                    traceShapeAddr = dyn.TraceShapeAddress;
                    gtmPtrAddr = dyn.GameTraceManagerAddress;
                    vtableAddr = dyn.TraceFilterVtableAddress;
                    _traceShapeSource = "dynamic-elf";
                    _gtmSource = "dynamic-elf";
                    _vtableSource = "dynamic-elf";
                    resolvedComplete = true;
                }
                else if (allowGamedata)
                {
                    // Discard any partial dynamic matches to prevent mixing dynamic ELF and gamedata.json symbols.
                    _logger.LogWarning(
                        "[WCS2] Source2TraceEngine: dynamic ELF64 resolution incomplete (TraceShape=0x{T:X}, GTM*=0x{G:X}, FilterVtable=0x{V:X}); discarding partial dynamic results and falling back to gamedata.json.",
                        dyn.TraceShapeAddress.ToInt64(), dyn.GameTraceManagerAddress.ToInt64(), dyn.TraceFilterVtableAddress.ToInt64());
                }
            }

            // 2. Signatures (all-or-nothing: require all 3 unique, bounds-checked).
            // In auto mode they are resolved even when dynamic discovery succeeded,
            // as an independent cross-check: two complete routes disagreeing means
            // at least one target identity is uncertain, which disables tracing
            // instead of guessing. Incomplete/stale signatures do not block a
            // complete dynamic rediscovery after an update.
            bool conflictingTargets = false;
            if (allowGamedata && (!resolvedComplete || mode == "auto"))
            {
                var sigs = _gamedata.LinuxSignatures;
                IntPtr gdTraceShape = ResolveSignatureEntry(elfModule, sigs?.TraceShape, "trace_shape", TraceSymbolKind.TraceShape);
                IntPtr gdGtm = ResolveSignatureEntry(elfModule, sigs?.GameTraceManager, "game_trace_manager", TraceSymbolKind.GameTraceManager);
                IntPtr gdVtable = ResolveSignatureEntry(elfModule, sigs?.TraceFilterVtable, "trace_filter_vtable", TraceSymbolKind.TraceFilterVtable);

                bool gdComplete = gdTraceShape != IntPtr.Zero
                                  && gdGtm != IntPtr.Zero
                                  && gdVtable != IntPtr.Zero
                                  && moduleBounds.ContainsAddress(gdTraceShape)
                                  && moduleBounds.ContainsAddress(gdGtm)
                                  && moduleBounds.ContainsAddress(gdVtable);

                if (gdComplete && resolvedComplete)
                {
                    conflictingTargets = gdTraceShape != traceShapeAddr
                                         || gdGtm != gtmPtrAddr
                                         || gdVtable != vtableAddr;
                    if (conflictingTargets)
                    {
                        _logger.LogError(
                            "[WCS2] Source2TraceEngine: dynamic resolution and signatures disagree " +
                            "(dynamic TraceShape=0x{DT:X} GTM*=0x{DG:X} FilterVtable=0x{DV:X}; " +
                            "signatures TraceShape=0x{ST:X} GTM*=0x{SG:X} FilterVtable=0x{SV:X}); " +
                            "target identity/ABI is uncertain, native tracing disabled safely.",
                            traceShapeAddr.ToInt64(), gtmPtrAddr.ToInt64(), vtableAddr.ToInt64(),
                            gdTraceShape.ToInt64(), gdGtm.ToInt64(), gdVtable.ToInt64());
                    }
                    else
                    {
                        _logger.LogInformation(
                            "[WCS2] Source2TraceEngine: dynamic resolution and signatures agree on all three trace targets.");
                    }
                }
                else if (gdComplete)
                {
                    traceShapeAddr = gdTraceShape;
                    gtmPtrAddr = gdGtm;
                    vtableAddr = gdVtable;
                    string sigSource = _gamedata.ManualOverrideActive ? "manual-override" : "gamedata";
                    _traceShapeSource = sigSource;
                    _gtmSource = sigSource;
                    _vtableSource = sigSource;
                    resolvedComplete = true;
                }
                else if (_gamedata.ManualOverrideActive)
                {
                    // Stale override after another update: say so explicitly; the
                    // patterns are kept (never overwritten) but earn no trust
                    // against a module they no longer match uniquely.
                    _logger.LogError(
                        "[WCS2] Source2TraceEngine: manual override patterns in configs/{File} do not resolve " +
                        "uniquely against this libserver.so build (build-id={BuildId}, sha256={Sha256}); " +
                        "the override is stale for this module. Native tracing disabled safely, dash-teleport " +
                        "fallback active. Update the patterns or delete the file and run wcs_reload.",
                        GamedataConfig.OverrideFileName,
                        elfModule.BuildId ?? "<none>", elfModule.Sha256 ?? "<unknown>");
                }
            }

            if (conflictingTargets || !resolvedComplete
                || traceShapeAddr == IntPtr.Zero || gtmPtrAddr == IntPtr.Zero || vtableAddr == IntPtr.Zero)
            {
                _compatibilityStatus = "check-failed";
                _unavailableReason = conflictingTargets
                    ? "dynamic resolution and signatures disagree (uncertain target identity/ABI)"
                    : _gamedata.ManualOverrideActive
                        ? $"manual override patterns stale/unresolved against build-id={elfModule.BuildId ?? "<none>"}"
                        : "trace targets unresolved or ambiguous";
                _logger.LogError(
                    "[WCS2] Source2TraceEngine: native tracing disabled early ({Reason}; mode={Mode}, " +
                    "build-id={BuildId}, sha256={Sha256}, TraceShape=[{TS}] 0x{T:X}, GTM*=[{GS}] 0x{G:X}, " +
                    "FilterVtable=[{VS}] 0x{V:X}). Human Alliance teleport uses the physics dash automatically.",
                    _unavailableReason, mode, elfModule.BuildId ?? "<none>", elfModule.Sha256 ?? "<unknown>",
                    _traceShapeSource, traceShapeAddr.ToInt64(), _gtmSource, gtmPtrAddr.ToInt64(),
                    _vtableSource, vtableAddr.ToInt64());
                return false;
            }

            _moduleRuntimeBase = runtimeBase;
            _traceShapeAddr = traceShapeAddr;
            _gameTraceManagerPtrAddr = gtmPtrAddr;
            _traceFilterVtable = vtableAddr;
            _traceShape = Marshal.GetDelegateForFunctionPointer<TraceShapeDelegate>(traceShapeAddr);
            _initialized = true;
            _revalidationPending = probeRequiredBeforeGameplay;
            _compatibilityStatus = gateDecision switch
            {
                AbiGateDecision.Verified => _revalidationPending ? "verified-build-probe-pending" : "verified-build",
                AbiGateDecision.AllowedByOverride => "unverified-build-operator-override",
                _ => "unknown-build-revalidation-pending"
            };
            _unavailableReason = _revalidationPending
                ? "diagnostic probe has not passed yet for this build/config"
                : null;

            _logger.LogInformation(
                "[WCS2] Source2TraceEngine initialized cleanly (mode={Mode}, compatibility={Status}): " +
                "TraceShape=[{TS}] 0x{T:X} ({TOff}), GTM*=[{GS}] 0x{G:X} ({GOff}), FilterVtable=[{VS}] 0x{V:X} ({VOff}){Pending}.",
                mode, _compatibilityStatus,
                _traceShapeSource, traceShapeAddr.ToInt64(), FormatRelOffset(traceShapeAddr, runtimeBase),
                _gtmSource, gtmPtrAddr.ToInt64(), FormatRelOffset(gtmPtrAddr, runtimeBase),
                _vtableSource, vtableAddr.ToInt64(), FormatRelOffset(vtableAddr, runtimeBase),
                _revalidationPending
                    ? "; gameplay traces stay on dash-teleport until the diagnostic probe passes"
                    : string.Empty);
            return true;
        }
        catch (Exception ex)
        {
            _compatibilityStatus = "check-failed";
            _unavailableReason = $"initialization exception: {ex.GetType().Name}";
            _logger.LogError(ex, "[WCS2] Source2TraceEngine failed to initialize; tracing disabled safely.");
            return false;
        }
    }

    private IntPtr ResolveSignatureEntry(
        ElfLoadedModule elfModule, SignatureEntry? entry, string symbolName, TraceSymbolKind kind)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.Pattern))
            return IntPtr.Zero;

        // A short/low-entropy pattern can match a unique-but-wrong location after an
        // update; reject it before scanning instead of calling/dereferencing the hit.
        if (!ElfSymbolResolver.TryValidatePatternStrength(entry.Pattern, out string patternReason))
        {
            _logger.LogWarning(
                "[WCS2] Source2TraceEngine: rejected weak gamedata pattern for '{Symbol}': {Reason}.",
                symbolName, patternReason);
            return IntPtr.Zero;
        }

        bool isRipRelative = entry.RipOffset != 0 || entry.InstrSize != 0;
        if (isRipRelative && !ElfSymbolResolver.IsValidRipBounds(entry.RipOffset, entry.InstrSize))
        {
            _logger.LogWarning(
                "[WCS2] Source2TraceEngine: rejected invalid gamedata RIP bounds for '{Symbol}' (rip_offset={Rip}, instr_size={Instr}).",
                symbolName, entry.RipOffset, entry.InstrSize);
            return IntPtr.Zero;
        }

        return elfModule.ResolveUniqueSignature(entry.Pattern, entry.RipOffset, entry.InstrSize, symbolName, kind, _logger);
    }

    internal static string FormatRelOffset(IntPtr addr, IntPtr runtimeBase)
    {
        if (addr == IntPtr.Zero || runtimeBase == IntPtr.Zero) return "+?";
        long diff = addr.ToInt64() - runtimeBase.ToInt64();
        return diff >= 0 ? $"+0x{diff:x}" : $"-0x{-diff:x}";
    }

    internal enum AbiGateDecision
    {
        /// <summary>Build-id/SHA-256 recorded as verified for the trace ABI.</summary>
        Verified,

        /// <summary>Operator explicitly accepted unverified builds (allow_unverified_build).</summary>
        AllowedByOverride,

        /// <summary>
        /// Unknown build: not degraded by identity alone, but gameplay traces wait
        /// until resolution, static compatibility checks, and the diagnostic probe
        /// have revalidated this build. Also the default when the binary has no
        /// build-id and no hash could be computed.
        /// </summary>
        UnknownBuildRequiresRevalidation
    }

    /// <summary>
    /// Classifies a libserver.so build against the recorded verified identifiers.
    /// This never blocks resolution; it only decides whether gameplay traces may
    /// run before the diagnostic probe has passed for this build/config.
    /// </summary>
    internal static AbiGateDecision EvaluateAbiGate(string? buildId, string? sha256, AbiGateConfig? gate)
    {
        gate ??= new AbiGateConfig();
        string? normalizedBuildId = AbiGateConfig.NormalizeHex(buildId);
        string? normalizedSha256 = AbiGateConfig.NormalizeHex(sha256);

        bool verified =
            (normalizedBuildId != null && (gate.VerifiedBuildIds ?? Enumerable.Empty<string>())
                .Any(id => AbiGateConfig.NormalizeHex(id) == normalizedBuildId))
            || (normalizedSha256 != null && (gate.VerifiedSha256 ?? Enumerable.Empty<string>())
                .Any(hash => AbiGateConfig.NormalizeHex(hash) == normalizedSha256));
        if (verified) return AbiGateDecision.Verified;
        return gate.AllowUnverifiedBuild ? AbiGateDecision.AllowedByOverride : AbiGateDecision.UnknownBuildRequiresRevalidation;
    }

    // --- Public Tracing & Diagnostics API ---

    /// <summary>
    /// Validates the LineDown + HullClear probe results from <see cref="VerifyAtOrigin"/> to detect broken
    /// native trace symbols or ABI drift before gameplay skills rely on native raycasts.
    /// </summary>
    public static bool IsProbeResultSane(
        bool lineOk,
        TraceHitResult lineHit,
        bool hullOk,
        TraceHitResult hullHit,
        out string reason)
    {
        if (!lineOk)
        {
            reason = "LineDown trace call failed";
            return false;
        }
        if (lineHit.StartInSolid)
        {
            reason = "LineDown started in solid";
            return false;
        }
        if (!float.IsFinite(lineHit.Fraction) || lineHit.Fraction <= 0.001f || lineHit.Fraction >= 0.99f)
        {
            reason = $"LineDown invalid floor fraction ({lineHit.Fraction:F4})";
            return false;
        }
        if (!float.IsFinite(lineHit.EndPos.X) || !float.IsFinite(lineHit.EndPos.Y) || !float.IsFinite(lineHit.EndPos.Z))
        {
            reason = "LineDown produced non-finite EndPos";
            return false;
        }
        if (!float.IsFinite(lineHit.Normal.Z) || lineHit.Normal.Z <= 0.5f)
        {
            reason = $"LineDown non-floor normal Z ({lineHit.Normal.Z:F2})";
            return false;
        }
        if (!hullOk)
        {
            reason = "HullClear trace call failed";
            return false;
        }
        if (hullHit.StartInSolid)
        {
            reason = "HullClear started in solid";
            return false;
        }
        if (!float.IsFinite(hullHit.Fraction))
        {
            reason = "HullClear produced non-finite fraction";
            return false;
        }

        reason = "ok";
        return true;
    }

    // A bad position is not evidence that native tracing is broken across the map.
    internal void DisableAfterFailedProbes(string summary)
    {
        _selfTestFailed = true;
        _revalidationPending = false;
        _compatibilityStatus = "check-failed";
        _unavailableReason = $"diagnostic probe failed: {summary}";
        _logger.LogWarning(
            "[WCS2] Native tracer self-test failed after repeated probes ({Reason}; build-id={BuildId}, " +
            "sources={TS}/{GS}/{VS}). Gameplay stays on dash-teleport until a verification probe passes; " +
            "wcs_reload alone does not re-enable it.",
            summary, _moduleBuildId ?? "<none>", _traceShapeSource, _gtmSource, _vtableSource);
    }

    // Shared by the automatic probe and wcs_tracetest: a sane probe at a known
    // geometry is what completes revalidation for this build/config.
    private void MarkProbePassed()
    {
        _selfTestFailed = false;
        _revalidationPending = false;
        _unavailableReason = null;
        _compatibilityStatus = _compatibilityStatus switch
        {
            "unknown-build-revalidation-pending" => "unknown-build-revalidated",
            "verified-build-probe-pending" => "verified-build",
            "check-failed" => "revalidated-after-probe-failure",
            var status => status
        };
    }

    internal ProbeResult VerifyAtOrigin(Vector3 testOrigin, CCSPlayerPawn? ignorePawn, out string summary)
    {
        if (!IsEnabled)
        {
            summary = "disabled";
            return ProbeResult.Failed;
        }

        if (!EnsureInitialized(forceReinitialize: false))
        {
            // Resolution/static checks failed: no native call, not even the probe.
            summary = _manualOverrideInvalid ? "manual-override: invalid gamedata.override.json"
                : _unavailableReason ?? "uninitialized";
            return ProbeResult.Failed;
        }

        if (!IsFiniteVec3(testOrigin))
        {
            summary = "non-finite origin";
            return ProbeResult.Failed;
        }

        var lineRay = NativeRay.Line();
        bool lineOk = TryTraceInternal(
            ref lineRay,
            testOrigin + new Vector3(0f, 0f, 64f),
            testOrigin + new Vector3(0f, 0f, -256f),
            ignorePawn,
            (ulong)Cs2InteractionLayers.MaskPlayerSolid,
            out var lineHit,
            ignoreSelfTestFailure: true);

        var hullRay = NativeRay.Hull(new Vector3(-16f, -16f, 0f), new Vector3(16f, 16f, 72f));
        bool hullOk = TryTraceInternal(
            ref hullRay,
            testOrigin + new Vector3(0f, 0f, 4f),
            testOrigin + new Vector3(0f, 0f, 4.25f),
            ignorePawn,
            (ulong)Cs2InteractionLayers.MaskPlayerSolid,
            out var hullHit,
            ignoreSelfTestFailure: true);

        if (!IsProbeResultSane(lineOk, lineHit, hullOk, hullHit, out string reason))
        {
            summary = $"FAIL ({reason})";
            return lineOk && hullOk && (lineHit.StartInSolid || hullHit.StartInSolid)
                ? ProbeResult.Blocked : ProbeResult.Failed;
        }

        MarkProbePassed();
        _logger.LogInformation(
            "[WCS2] Native tracer self-test passed (LineDown frac={Frac:F3}, normZ={NormZ:F2}, HullClear ok; " +
            "compatibility={Status}, build-id={BuildId}, sources={TS}/{GS}/{VS}). Gameplay traces enabled.",
            lineHit.Fraction, lineHit.Normal.Z, _compatibilityStatus,
            _moduleBuildId ?? "<none>", _traceShapeSource, _gtmSource, _vtableSource);
        summary = $"OK (LineDown frac={lineHit.Fraction:F3}, normZ={lineHit.Normal.Z:F2}, HullClear ok)";
        return ProbeResult.Passed;
    }

    /// <summary>
    /// Diagnostic self-test invoked ONLY via explicit server console/admin command `wcs_tracetest`.
    /// Honors the use_native_trace kill-switch and tests Line and Player-BBox Hull traces using 32-byte aligned buffers.
    /// </summary>
    public string RunDiagnosticSelfTest(Vector3 testOrigin, CCSPlayerPawn? ignorePawn = null)
    {
        if (!IsEnabled)
            return "Native tracing is disabled via use_native_trace=false (kill-switch active).";

        if (!EnsureInitialized(forceReinitialize: false))
        {
            if (_manualOverrideInvalid)
                return $"FAIL: configs/{GamedataConfig.OverrideFileName} is invalid " +
                       $"({_gamedata.ManualOverrideInvalidReason ?? "unknown"}); native tracing is degraded " +
                       "and no native call was made. Fix or delete the file and run wcs_reload.";
            return $"FAIL: native tracing unavailable ({_unavailableReason ?? "uninitialized"}; " +
                   $"compatibility={_compatibilityStatus}, build-id={_moduleBuildId ?? "<none>"}, " +
                   $"sha256={_moduleSha256 ?? "<unknown>"}); no native call was made. " +
                   "Gameplay uses the dash-teleport fallback; fix the cause and run wcs_reload.";
        }

        var mins = new Vector3(-16f, -16f, 0f);
        var maxs = new Vector3(16f, 16f, 72f);

        // 1. Line trace downward to floor
        var lineStart = testOrigin + new Vector3(0f, 0f, 64f);
        var lineEnd = testOrigin - new Vector3(0f, 0f, 256f);
        var lineRay = NativeRay.Line();
        bool lineOk = TryTraceInternal(ref lineRay, lineStart, lineEnd, ignorePawn, (ulong)Cs2InteractionLayers.MaskPlayerSolid, out var lineHit, ignoreSelfTestFailure: true);

        // 2. Player-BBox hull clearance check at player origin + 4z
        var hullPos = testOrigin + new Vector3(0f, 0f, 4f);
        var hullRay = NativeRay.Hull(mins, maxs);
        bool hullClearOk = TryTraceInternal(ref hullRay, hullPos, hullPos + new Vector3(0f, 0f, 0.25f), ignorePawn, (ulong)Cs2InteractionLayers.MaskPlayerSolid, out var hullClearHit, ignoreSelfTestFailure: true);

        // 3. Player-BBox hull sweep horizontally (+X 1500u) to hit map wall/prop
        var sweepEnd = hullPos + new Vector3(1500f, 0f, 0f);
        bool hullSweepOk = TryTraceInternal(ref hullRay, hullPos, sweepEnd, ignorePawn, (ulong)Cs2InteractionLayers.MaskPlayerSolid, out var hullSweepHit, ignoreSelfTestFailure: true);

        // A sane diagnostic completes revalidation exactly like the automatic
        // probe, so an admin can verify manually with wcs_tracetest.
        bool sane = IsProbeResultSane(lineOk, lineHit, hullClearOk, hullClearHit, out string saneReason);
        if (sane)
            MarkProbePassed();

        return $"{(sane ? "OK" : "FAIL")} [{_traceShapeSource}/{_gtmSource}/{_vtableSource} " +
               $"({FormatRelOffset(_traceShapeAddr, _moduleRuntimeBase)}/{FormatRelOffset(_gameTraceManagerPtrAddr, _moduleRuntimeBase)}/{FormatRelOffset(_traceFilterVtable, _moduleRuntimeBase)}), " +
               $"compatibility={_compatibilityStatus}, build-id={_moduleBuildId ?? "<none>"}, " +
               $"selfTestFailed={_selfTestFailed}, revalidationPending={_revalidationPending}, probe={saneReason}]: " +
               $"LineDown(ok={lineOk}, frac={lineHit.Fraction:F3}, solid={lineHit.StartInSolid}, normZ={lineHit.Normal.Z:F2}, endZ={lineHit.EndPos.Z:F1}) | " +
               $"HullClear(ok={hullClearOk}, frac={hullClearHit.Fraction:F3}, solid={hullClearHit.StartInSolid}) | " +
               $"HullSweepX(ok={hullSweepOk}, frac={hullSweepHit.Fraction:F3}, solid={hullSweepHit.StartInSolid}, end=({hullSweepHit.EndPos.X:F0},{hullSweepHit.EndPos.Y:F0},{hullSweepHit.EndPos.Z:F0}))";
    }

    public virtual bool TryTraceLine(
        Vector3 start,
        Vector3 end,
        CCSPlayerPawn? ignorePawn,
        out TraceHitResult result,
        Cs2InteractionLayers mask = Cs2InteractionLayers.MaskPlayerSolid)
    {
        var ray = NativeRay.Line();
        return TryTraceInternal(ref ray, start, end, ignorePawn, (ulong)mask, out result);
    }

    public virtual bool TryTraceHull(
        Vector3 start,
        Vector3 end,
        Vector3 mins,
        Vector3 maxs,
        CCSPlayerPawn? ignorePawn,
        out TraceHitResult result,
        Cs2InteractionLayers mask = Cs2InteractionLayers.MaskPlayerSolid)
    {
        var ray = NativeRay.Hull(mins, maxs);
        return TryTraceInternal(ref ray, start, end, ignorePawn, (ulong)mask, out result);
    }

    // --- Aligned Native Trace Invocation ---

    private static bool IsFiniteVec3(Vector3 v)
        => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Plausibility check for the dereferenced g_pGameTraceManager value: a real
    /// manager object pointer is 8-byte aligned, in canonical user space, and not a
    /// small integer or a code/data value picked up from a wrong global slot.
    /// </summary>
    internal static bool IsPlausibleManagerPointer(IntPtr ptr)
    {
        long value = ptr.ToInt64();
        return value >= 0x10000
               && value < 0x0000_8000_0000_0000L
               && (value & 7) == 0;
    }

    private bool TryTraceInternal(
        ref NativeRay ray,
        Vector3 start,
        Vector3 end,
        CCSPlayerPawn? ignorePawn,
        ulong interactsWith,
        out TraceHitResult result,
        bool ignoreSelfTestFailure = false)
    {
        result = default;
        bool ready = ignoreSelfTestFailure ? CanRunVerificationProbe : IsAvailable;
        if (!ready || _traceShape == null || _gameTraceManagerPtrAddr == IntPtr.Zero)
            return false;

        if (!IsFiniteVec3(start) || !IsFiniteVec3(end) || !IsFiniteVec3(ray.Mins) || !IsFiniteVec3(ray.Maxs))
            return false;

        // Dereference the global g_pGameTraceManager pointer; may still be null during early startup/map transitions.
        IntPtr gameTraceManager = *(IntPtr*)_gameTraceManagerPtrAddr;
        if (!IsPlausibleManagerPointer(gameTraceManager))
            return false;

        // Resolve collision entity/hierarchy IDs so the trace filter ignores the originating player pawn.
        uint skipId = 0xFFFFFFFFu;
        ushort hierarchyId = 0;
        if (ignorePawn != null && ignorePawn.IsValid)
        {
            uint attrId = ignorePawn.Collision?.CollisionAttribute?.EntityId ?? 0u;
            skipId = attrId != 0u ? attrId : ignorePawn.Index;
            hierarchyId = ignorePawn.Collision?.CollisionAttribute?.HierarchyId ?? 0;
        }

        // Use a single 32-byte-aligned stackalloc slab so CGameTrace (0x30 CTransform movaps!),
        // CTraceFilter, Ray, and start/end vectors are ALL guaranteed >= 16-byte aligned, never moved by GC,
        // and incur zero native heap alloc/free overhead per trace.
        // Layout: [0x000] NativeGameTrace (0x100) | [0x100] NativeTraceFilter (0x50) | [0x150] NativeRay (0x30) | [0x180] start (0x10) | [0x190] end (0x10)
        const int SlabSize = 0x1A0;
        byte* rawSlab = stackalloc byte[SlabSize + 32];
        byte* slab = (byte*)(((nuint)rawSlab + 31u) & ~(nuint)31u);
        NativeMemory.Clear(slab, (nuint)SlabSize);

        NativeGameTrace* pTrace = (NativeGameTrace*)(slab + 0x000);
        NativeTraceFilter* pFilter = (NativeTraceFilter*)(slab + 0x100);
        NativeRay* pRay = (NativeRay*)(slab + 0x150);
        Vector3* pStart = (Vector3*)(slab + 0x180);
        Vector3* pEnd = (Vector3*)(slab + 0x190);

        *pTrace = NativeGameTrace.Initialized();
        *pFilter = NativeTraceFilter.Create(_traceFilterVtable, interactsWith, skipId, hierarchyId);
        *pRay = ray;
        *pStart = start;
        *pEnd = end;

        _traceShape(gameTraceManager, pRay, pStart, pEnd, pFilter, pTrace);

        NativeGameTrace trace = *pTrace;

        // Guard against NaN/invalid outputs from engine
        if (!float.IsFinite(trace.Fraction) || !float.IsFinite(trace.EndPos.X) ||
            !float.IsFinite(trace.EndPos.Y) || !float.IsFinite(trace.EndPos.Z))
        {
            return false;
        }

        result = new TraceHitResult
        {
            StartPos = trace.StartPos,
            EndPos = trace.EndPos,
            Normal = trace.Normal,
            HitPosition = trace.HitPosition,
            Fraction = Math.Clamp(trace.Fraction, 0f, 1f),
            StartInSolid = trace.StartInSolid != 0,
            HitEntity = trace.HitEntity
        };
        return true;
    }
}
