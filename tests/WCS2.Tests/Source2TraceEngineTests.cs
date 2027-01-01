using System.Numerics;
using System.Runtime.InteropServices;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Core;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

// Source2TraceEngine resolution and trace-invocation logic driven through
// the module-loader seam: a fake ElfLoadedModule supplies dynamic/gamedata
// symbol results, and the "native" TraceShape function is a managed
// delegate behind a real function pointer, so the aligned-buffer call,
// filter construction and result projection run exactly as in production.
// Only the actual libserver.so physics query needs a live CS2 server.
public sealed unsafe class Source2TraceEngineTests : IDisposable
{
    private const string FakeBuildId = "0123456789abcdef0123456789abcdef01234567";
    private const string FakeSha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private sealed class FakeModule : ElfLoadedModule
    {
        public Func<ElfResolvedSymbols> DynamicHandler = () => new ElfResolvedSymbols();
        public readonly Dictionary<string, IntPtr> Signatures = new();
        public int DynamicCalls;
        public readonly List<string> SignatureCalls = [];

        public FakeModule(ElfModuleBounds? bounds = null, IntPtr runtimeBase = default,
            string? buildId = FakeBuildId, string? sha256 = FakeSha256)
            : base([], runtimeBase == default ? (IntPtr)0x10000 : runtimeBase,
                bounds ?? new ElfModuleBounds
                {
                    RuntimeBase = runtimeBase == default ? (IntPtr)0x10000 : runtimeBase,
                    LoadRanges = [new ElfAddressRange(1, ulong.MaxValue, 7)]
                },
                new Dictionary<string, ElfSymbolResolver.ElfSection>(),
                buildId, sha256)
        {
        }

        // The fake has no section table; segment contracts are covered by the ELF
        // resolver tests against synthetic modules.
        public override bool ValidateSymbolAddress(TraceSymbolKind kind, IntPtr addr, ILogger logger) => true;

        public override ElfResolvedSymbols ResolveDynamic(string vprof, string rtti, ILogger logger)
        {
            DynamicCalls++;
            return DynamicHandler();
        }

        public override IntPtr ResolveUniqueSignature(string pattern, int ripOffset, int instrSize,
            string symbolName, TraceSymbolKind kind, ILogger logger)
        {
            SignatureCalls.Add(symbolName);
            return Signatures.GetValueOrDefault(symbolName);
        }
    }

    // Captured native call + scripted native result.
    private sealed class FakeNativeTrace
    {
        public int Calls;
        public IntPtr GameTraceManager;
        public Source2TraceEngine.NativeRay Ray;
        public Vector3 Start;
        public Vector3 End;
        public Source2TraceEngine.NativeTraceFilter Filter;
        public float Fraction = 0.5f;
        public Vector3 EndPos = new(10, 20, 30);
        public Vector3 Normal = Vector3.UnitZ;
        public byte StartInSolid;
        public IntPtr HitEntity = (IntPtr)0xBEEF;

        public bool Invoke(IntPtr gtm, Source2TraceEngine.NativeRay* ray, Vector3* start, Vector3* end,
            Source2TraceEngine.NativeTraceFilter* filter, Source2TraceEngine.NativeGameTrace* trace)
        {
            Calls++;
            GameTraceManager = gtm;
            Ray = *ray;
            Start = *start;
            End = *end;
            Filter = *filter;
            trace->HitEntity = HitEntity;
            trace->StartPos = *start;
            trace->EndPos = EndPos;
            trace->Normal = Normal;
            trace->HitPosition = EndPos;
            trace->Fraction = Fraction;
            trace->StartInSolid = StartInSolid;
            return true;
        }
    }

    private readonly FakeNativeTrace native = new();
    private readonly Source2TraceEngine.TraceShapeDelegate nativeDelegate;
    private readonly IntPtr nativeFn;
    private readonly IntPtr gtmCell;
    private const long FakeGtm = 0x1234000;
    private const long FakeVtable = 0x777000;

    public Source2TraceEngineTests()
    {
        nativeDelegate = native.Invoke;
        nativeFn = Marshal.GetFunctionPointerForDelegate(nativeDelegate);
        gtmCell = (IntPtr)NativeMemory.Alloc((nuint)IntPtr.Size);
        *(IntPtr*)gtmCell = (IntPtr)FakeGtm;
    }

    public void Dispose() => NativeMemory.Free((void*)gtmCell);

    private ElfResolvedSymbols CompleteSymbols()
    {
        // ElfResolvedSymbols requires a non-zero runtime base; offsets are
        // relative to it (wrapping arithmetic lands back on the fake addrs).
        const long runtimeBase = 0x10000;
        return new ElfResolvedSymbols
        {
            RuntimeBase = (IntPtr)runtimeBase,
            TraceShapeOffset = unchecked((ulong)(nativeFn.ToInt64() - runtimeBase)),
            GameTraceManagerOffset = unchecked((ulong)(gtmCell.ToInt64() - runtimeBase)),
            TraceFilterVtableOffset = unchecked((ulong)(FakeVtable - runtimeBase))
        };
    }

    private FakeModule CompleteModule()
    {
        var module = new FakeModule { DynamicHandler = () => CompleteSymbols() };
        module.Signatures["trace_shape"] = nativeFn;
        module.Signatures["game_trace_manager"] = gtmCell;
        module.Signatures["trace_filter_vtable"] = (IntPtr)FakeVtable;
        return module;
    }

    private static GamedataConfig VerifiedGamedata(string mode = "auto")
    {
        var gamedata = new GamedataConfig { ResolutionMode = mode };
        gamedata.AbiGate.VerifiedBuildIds.Add(FakeBuildId);
        return gamedata;
    }

    private Source2TraceEngine Engine(FakeModule? module, bool enabled = true,
        string mode = "auto", Action? onLoad = null)
    {
        return new Source2TraceEngine(NullLogger.Instance, enabled, VerifiedGamedata(mode),
            (_, _) => { onLoad?.Invoke(); return module; });
    }

    [Fact]
    public void DisabledEngine_NeverTracesOrProbes()
    {
        var engine = Engine(CompleteModule(), enabled: false);
        Assert.False(engine.IsEnabled);
        Assert.False(engine.IsAvailable);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        Assert.False(engine.TryTraceHull(Vector3.Zero, Vector3.UnitX,
            -Vector3.One, Vector3.One, null, out _));
        Assert.Equal(ProbeResult.Failed, engine.VerifyAtOrigin(Vector3.Zero, null, out string summary));
        Assert.Equal("disabled", summary);
        Assert.Contains("disabled", engine.RunDiagnosticSelfTest(Vector3.Zero));
        Assert.Equal(0, native.Calls);
    }

    [Fact]
    public void EnabledButUnresolved_FailsSafe()
    {
        // Module load failure.
        var engine = Engine(module: null);
        Assert.True(engine.IsEnabled);
        Assert.False(engine.IsAvailable);
        Assert.Equal(ProbeResult.Failed, engine.VerifyAtOrigin(Vector3.Zero, null, out string summary));
        Assert.Equal("uninitialized", summary);
        Assert.Contains("failed to initialize", engine.RunDiagnosticSelfTest(Vector3.Zero));

        // Loader throwing is caught the same way.
        var throwing = new Source2TraceEngine(NullLogger.Instance, true, VerifiedGamedata(),
            (_, _) => throw new InvalidOperationException("boom"));
        Assert.False(throwing.IsAvailable);

        // Invalid resolution mode never even loads the module.
        int loads = 0;
        var invalid = Engine(CompleteModule(), mode: "banana", onLoad: () => loads++);
        Assert.False(invalid.IsAvailable);
        Assert.Equal(0, loads);
    }

    [Fact]
    public void DynamicResolutionComplete_TraceCallBuildsFilterAndProjectsResult()
    {
        var engine = Engine(CompleteModule(), mode: "dynamic");
        Assert.True(engine.IsAvailable);

        Assert.True(engine.TryTraceLine(new Vector3(1, 2, 3), new Vector3(101, 2, 3), null, out var hit));
        Assert.Equal(1, native.Calls);
        Assert.Equal((IntPtr)FakeGtm, native.GameTraceManager);
        Assert.Equal(0, native.Ray.Type);
        Assert.Equal(new Vector3(1, 2, 3), native.Start);
        Assert.Equal(new Vector3(101, 2, 3), native.End);
        // Filter: vtable, MASK_PLAYERSOLID, no skip entity, verified constants.
        Assert.Equal((IntPtr)FakeVtable, native.Filter.Vtable);
        Assert.Equal(0x1C300BUL, native.Filter.InteractsWith);
        Assert.Equal(0xFFFFFFFFu, native.Filter.SkipEntity0);
        Assert.Equal(0xFFFFFFFFu, native.Filter.SkipOwner0);
        Assert.Equal(0xFFFF, native.Filter.IncludedDetailLayers);
        Assert.Equal(0x0F, native.Filter.ObjectSetMask);
        Assert.Equal(3, native.Filter.CollisionGroup);
        Assert.Equal(0x49, native.Filter.Bits);
        Assert.Equal(0, native.Filter.IterateEntities);
        // Result projection.
        Assert.Equal(0.5f, hit.Fraction, 3);
        Assert.True(hit.DidHit);
        Assert.False(hit.StartInSolid);
        Assert.Equal(new Vector3(10, 20, 30), hit.EndPos);
        Assert.Equal((IntPtr)0xBEEF, hit.HitEntity);

        // Hull trace carries mins/maxs and ray type 2; fraction clamps to 1.
        native.Fraction = 1.5f;
        Assert.True(engine.TryTraceHull(Vector3.Zero, Vector3.UnitX,
            new Vector3(-16, -16, 0), new Vector3(16, 16, 72), null, out hit));
        Assert.Equal(2, native.Ray.Type);
        Assert.Equal(new Vector3(-16, -16, 0), native.Ray.Mins);
        Assert.Equal(new Vector3(16, 16, 72), native.Ray.Maxs);
        Assert.Equal(1f, hit.Fraction, 3);
        Assert.False(hit.DidHit);

        native.Fraction = -0.5f;
        native.StartInSolid = 1;
        Assert.True(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out hit));
        Assert.Equal(0f, hit.Fraction, 3);
        Assert.True(hit.StartInSolid);
        Assert.True(hit.DidHit);
    }

    [Fact]
    public void TraceCall_GuardsRejectBadInputAndBadNativeOutput()
    {
        var engine = Engine(CompleteModule(), mode: "dynamic");
        Assert.False(engine.TryTraceLine(new Vector3(float.NaN, 0, 0), Vector3.UnitX, null, out _));
        Assert.False(engine.TryTraceLine(Vector3.Zero, new Vector3(0, float.PositiveInfinity, 0), null, out _));
        Assert.False(engine.TryTraceHull(Vector3.Zero, Vector3.UnitX,
            new Vector3(float.NaN, 0, 0), Vector3.One, null, out _));
        Assert.Equal(0, native.Calls);

        // GameTraceManager global still null (early startup): no native call.
        *(IntPtr*)gtmCell = IntPtr.Zero;
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        Assert.Equal(0, native.Calls);
        *(IntPtr*)gtmCell = (IntPtr)FakeGtm;

        // NaN fraction / EndPos from the engine is rejected, not propagated.
        native.Fraction = float.NaN;
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        native.Fraction = 0.5f;
        native.EndPos = new Vector3(float.NaN, 0, 0);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        native.EndPos = new Vector3(10, 20, 30);

        // Note: skip-id/hierarchy resolution from a real ignore pawn reads
        // native collision schema and needs a live CS2 pawn.
    }

    [Fact]
    public void ResolutionModes_PartialDynamicFallsBackToGamedataAllOrNothing()
    {
        // Dynamic partial (only TraceShape) + complete gamedata: gamedata wins.
        var module = CompleteModule();
        module.DynamicHandler = () => new ElfResolvedSymbols
        {
            RuntimeBase = (IntPtr)0x10000,
            TraceShapeOffset = unchecked((ulong)(nativeFn.ToInt64() - 0x10000))
        };
        var engine = Engine(module, mode: "auto");
        Assert.True(engine.IsAvailable);
        Assert.Contains("gamedata/gamedata/gamedata", engine.RunDiagnosticSelfTest(Vector3.Zero));

        // Dynamic-only mode never consults signatures.
        var dynamicOnly = CompleteModule();
        dynamicOnly.DynamicHandler = () => new ElfResolvedSymbols();
        var engine2 = Engine(dynamicOnly, mode: "dynamic");
        Assert.False(engine2.IsAvailable);
        Assert.Empty(dynamicOnly.SignatureCalls);

        // Gamedata-only mode never runs dynamic resolution.
        var gamedataOnly = CompleteModule();
        var engine3 = Engine(gamedataOnly, mode: "gamedata");
        Assert.True(engine3.IsAvailable);
        Assert.Equal(0, gamedataOnly.DynamicCalls);

        // Partial gamedata (one signature missing) is all-or-nothing failure.
        var partial = CompleteModule();
        partial.Signatures.Remove("trace_filter_vtable");
        var engine4 = Engine(partial, mode: "gamedata");
        Assert.False(engine4.IsAvailable);
    }

    [Fact]
    public void Resolution_BoundsAndSignatureValidation()
    {
        // Complete dynamic result outside the loaded module bounds: rejected.
        var outOfBounds = new FakeModule(new ElfModuleBounds
        {
            LoadRanges = [new ElfAddressRange(0x1000, 0x2000)]
        })
        { DynamicHandler = () => CompleteSymbols() };
        Assert.False(Engine(outOfBounds, mode: "dynamic").IsAvailable);

        // Same result inside bounds: accepted.
        var inBounds = new FakeModule(new ElfModuleBounds
        {
            LoadRanges = [new ElfAddressRange(1, ulong.MaxValue)]
        })
        { DynamicHandler = () => CompleteSymbols() };
        Assert.True(Engine(inBounds, mode: "dynamic").IsAvailable);

        // Invalid RIP bounds / empty pattern reject that signature entry
        // without consulting the module scanner.
        var module = CompleteModule();
        var gamedata = VerifiedGamedata("gamedata");
        gamedata.LinuxSignatures.GameTraceManager = new SignatureEntry
        {
            Pattern = "48 8D 05", RipOffset = 99, InstrSize = 7
        };
        var engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata, (_, _) => module);
        Assert.False(engine.IsAvailable);
        Assert.DoesNotContain("game_trace_manager", module.SignatureCalls);

        gamedata.LinuxSignatures.GameTraceManager = new SignatureEntry { Pattern = "  " };
        engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata, (_, _) => module);
        Assert.False(engine.IsAvailable);
    }

    [Fact]
    public void Reload_EnableDisableFingerprintReuseAndSelfTestReset()
    {
        int loads = 0;
        var module = CompleteModule();
        var gamedata = VerifiedGamedata("dynamic");
        var engine = new Source2TraceEngine(NullLogger.Instance, false, gamedata,
            (_, _) => { loads++; return module; });
        Assert.False(engine.IsAvailable);

        engine.Reload(true, gamedata);
        Assert.True(engine.IsAvailable);
        Assert.Equal(1, loads);

        // Unchanged config reuses cached symbols (no module reload)...
        engine.Reload(true, VerifiedGamedata("dynamic"));
        Assert.Equal(1, loads);
        // ...and clears a prior self-test failure.
        engine.DisableAfterFailedProbes("test");
        Assert.False(engine.IsAvailable);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        engine.Reload(true, VerifiedGamedata("dynamic"));
        Assert.True(engine.IsAvailable);
        Assert.Equal(1, loads);

        // Changed gamedata forces re-resolution.
        var changed = VerifiedGamedata("dynamic");
        changed.Dynamic.TraceShapeVprofString = "Other/String";
        engine.Reload(true, changed);
        Assert.Equal(2, loads);
        Assert.True(engine.IsAvailable);

        // Disable clears everything; re-enable resolves again.
        engine.Reload(false, changed);
        Assert.False(engine.IsEnabled);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        engine.Reload(true, changed);
        Assert.Equal(3, loads);
        Assert.True(engine.IsAvailable);
    }

    [Fact]
    public void VerifyAtOrigin_PassBlockedFailedAndDiagnostic()
    {
        var engine = Engine(CompleteModule(), mode: "dynamic");
        // LineDown: floor hit at fraction 0.25 with up normal; hull: clear.
        native.Fraction = 0.25f;
        native.EndPos = new Vector3(0, 0, 0);
        native.Normal = Vector3.UnitZ;
        Assert.Equal(ProbeResult.Passed,
            engine.VerifyAtOrigin(new Vector3(0, 0, 64), null, out string summary));
        Assert.Contains("OK", summary);

        string diagnostic = engine.RunDiagnosticSelfTest(new Vector3(0, 0, 64));
        Assert.Contains("dynamic-elf/dynamic-elf/dynamic-elf", diagnostic);
        Assert.Contains("LineDown(ok=True", diagnostic);
        Assert.Contains("HullClear(ok=True", diagnostic);
        Assert.Contains("HullSweepX(ok=True", diagnostic);

        // Starting in solid at this spot is Blocked, not a map-wide failure.
        native.StartInSolid = 1;
        Assert.Equal(ProbeResult.Blocked,
            engine.VerifyAtOrigin(new Vector3(0, 0, 64), null, out summary));
        Assert.Contains("FAIL", summary);
        native.StartInSolid = 0;

        // Floor miss (fraction ~1) is a genuine failure.
        native.Fraction = 0.999f;
        Assert.Equal(ProbeResult.Failed,
            engine.VerifyAtOrigin(new Vector3(0, 0, 64), null, out _));

        Assert.Equal(ProbeResult.Failed,
            engine.VerifyAtOrigin(new Vector3(float.NaN, 0, 0), null, out summary));
        Assert.Equal("non-finite origin", summary);
    }

    [Fact]
    public void NativeAbiLayoutsAndFilterConstants()
    {
        Assert.Equal(0x30, Marshal.SizeOf<Source2TraceEngine.NativeRay>());
        Assert.Equal(0x48, Marshal.SizeOf<Source2TraceEngine.NativeTraceFilter>());
        Assert.Equal(0x100, Marshal.SizeOf<Source2TraceEngine.NativeGameTrace>());
        Assert.Equal(0x28, (int)Marshal.OffsetOf<Source2TraceEngine.NativeRay>("Type"));
        Assert.Equal(0x08, (int)Marshal.OffsetOf<Source2TraceEngine.NativeTraceFilter>("InteractsWith"));
        Assert.Equal(0x38, (int)Marshal.OffsetOf<Source2TraceEngine.NativeTraceFilter>("CollisionGroup"));
        Assert.Equal(0x08, (int)Marshal.OffsetOf<Source2TraceEngine.NativeGameTrace>("HitEntity"));
        Assert.Equal(0xAC, (int)Marshal.OffsetOf<Source2TraceEngine.NativeGameTrace>("Fraction"));
        Assert.Equal(0xBB, (int)Marshal.OffsetOf<Source2TraceEngine.NativeGameTrace>("StartInSolid"));

        var line = Source2TraceEngine.NativeRay.Line();
        Assert.Equal(0, line.Type);
        var hull = Source2TraceEngine.NativeRay.Hull(new Vector3(-16, -16, 0), new Vector3(16, 16, 72));
        Assert.Equal(2, hull.Type);
        Assert.Equal(72f, hull.Maxs.Z, 3);

        var filter = Source2TraceEngine.NativeTraceFilter.Create((IntPtr)0x42, 0x123, 7, 9);
        Assert.Equal((IntPtr)0x42, filter.Vtable);
        Assert.Equal(0x123UL, filter.InteractsWith);
        Assert.Equal(7u, filter.SkipEntity0);
        Assert.Equal(0xFFFFFFFFu, filter.SkipEntity1);
        Assert.Equal(7u, filter.SkipOwner0);
        Assert.Equal(9, filter.Hierarchy0);

        var trace = Source2TraceEngine.NativeGameTrace.Initialized();
        Assert.Equal(1f, trace.Fraction, 3);
        Assert.Equal(-1, trace.Triangle);
        Assert.Equal(0, trace.StartInSolid);

        Assert.Equal(0x1C300BUL, (ulong)Cs2InteractionLayers.MaskPlayerSolid);
        Assert.True(new TraceHitResult { Fraction = 0.99f }.DidHit);
        Assert.False(new TraceHitResult { Fraction = 1f }.DidHit);
        Assert.True(new TraceHitResult { Fraction = 1f, StartInSolid = true }.DidHit);
    }

    [Fact]
    public void FingerprintAndOffsetFormatting()
    {
        var a = new GamedataConfig { ResolutionMode = " Auto " };
        var b = new GamedataConfig { ResolutionMode = "auto" };
        Assert.Equal(Source2TraceEngine.ComputeGamedataFingerprint(a),
            Source2TraceEngine.ComputeGamedataFingerprint(b));
        b.LinuxSignatures.TraceShape.Pattern = "AA BB";
        Assert.NotEqual(Source2TraceEngine.ComputeGamedataFingerprint(a),
            Source2TraceEngine.ComputeGamedataFingerprint(b));
        // Null sub-configs (malformed JSON) must not crash fingerprinting.
        var malformed = new GamedataConfig { Dynamic = null!, LinuxSignatures = null! };
        Assert.NotNull(Source2TraceEngine.ComputeGamedataFingerprint(malformed));

        Assert.Equal("+0x100", Source2TraceEngine.FormatRelOffset((IntPtr)0x1100, (IntPtr)0x1000));
        Assert.Equal("-0x100", Source2TraceEngine.FormatRelOffset((IntPtr)0xF00, (IntPtr)0x1000));
        Assert.Equal("+?", Source2TraceEngine.FormatRelOffset(IntPtr.Zero, (IntPtr)0x1000));
        Assert.Equal("+?", Source2TraceEngine.FormatRelOffset((IntPtr)0x1100, IntPtr.Zero));
    }

    [Fact]
    public void Resolution_NoModuleBounds_FailsClosed()
    {
        // Without PT_LOAD bounds no resolved address can be proven inside the
        // mapped module, so even a complete dynamic result is rejected.
        var module = new FakeModule(ElfModuleBounds.Empty)
        { DynamicHandler = () => CompleteSymbols() };
        Assert.False(Engine(module, mode: "dynamic").IsAvailable);
    }

    // ------------------------------------------------------------------
    // Pattern strength and manager-pointer plausibility (audit M1)
    // ------------------------------------------------------------------

    [Fact]
    public void WeakGamedataPattern_IsRejectedBeforeScanning()
    {
        var module = CompleteModule();
        var gamedata = new GamedataConfig { ResolutionMode = "gamedata" };
        gamedata.LinuxSignatures.TraceShape = new SignatureEntry { Pattern = "55 48 89 E5" };
        var engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata, (_, _) => module);
        Assert.False(engine.IsAvailable);
        Assert.DoesNotContain("trace_shape", module.SignatureCalls);
    }

    [Fact]
    public void TraceInput_ImplausibleManagerPointer_NeverCallsNative()
    {
        var engine = Engine(CompleteModule(), mode: "dynamic");
        foreach (long bogus in new[] { 0L, 0x1000L, 0x1234001L, -8L })
        {
            *(IntPtr*)gtmCell = (IntPtr)bogus;
            Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        }
        Assert.Equal(0, native.Calls);
        *(IntPtr*)gtmCell = (IntPtr)FakeGtm;
        Assert.True(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
    }

    // ------------------------------------------------------------------
    // ABI build gate (audit H3), pattern strength (M1), gamedata null normalization
    // ------------------------------------------------------------------

    [Fact]
    public void AbiGate_UnknownBuild_BlocksTracerAndProbeWithoutNativeCall()
    {
        // Default gamedata records no verified builds: the tracer must stay disabled
        // and neither resolution nor the self-test probe may touch native code.
        var module = CompleteModule();
        var engine = new Source2TraceEngine(NullLogger.Instance, true, new GamedataConfig(),
            (_, _) => module);

        Assert.True(engine.IsEnabled);
        Assert.False(engine.IsAvailable);
        Assert.True(engine.AbiGateBlocked);
        Assert.Equal(FakeBuildId, engine.ModuleBuildId);
        Assert.Equal(0, module.DynamicCalls);
        Assert.Empty(module.SignatureCalls);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        Assert.Equal(ProbeResult.Failed, engine.VerifyAtOrigin(Vector3.Zero, null, out string summary));
        Assert.Contains("abi-gate", summary);
        Assert.Contains("ABI build gate", engine.RunDiagnosticSelfTest(Vector3.Zero));
        Assert.Equal(0, native.Calls);
    }

    [Fact]
    public void AbiGate_VerifiedBySha256OrFormattedBuildId_AllowsTracer()
    {
        var bySha = new GamedataConfig { ResolutionMode = "dynamic" };
        bySha.AbiGate.VerifiedSha256.Add(FakeSha256.ToUpperInvariant());
        var engine = new Source2TraceEngine(NullLogger.Instance, true, bySha,
            (_, _) => CompleteModule());
        Assert.True(engine.IsAvailable);

        // Build-ids pasted with separators/uppercase normalize to the same value.
        var byBuildId = new GamedataConfig { ResolutionMode = "dynamic" };
        byBuildId.AbiGate.VerifiedBuildIds.Add("01234567-89AB-CDEF-0123-456789ABCDEF01234567");
        engine = new Source2TraceEngine(NullLogger.Instance, true, byBuildId,
            (_, _) => CompleteModule());
        Assert.True(engine.IsAvailable);
    }

    [Fact]
    public void AbiGate_OperatorOverride_AllowsUnverifiedBuild()
    {
        var gamedata = new GamedataConfig { ResolutionMode = "dynamic" };
        gamedata.AbiGate.AllowUnverifiedBuild = true;
        var engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata,
            (_, _) => CompleteModule());
        Assert.True(engine.IsAvailable);
        Assert.False(engine.AbiGateBlocked);
    }

    [Fact]
    public void AbiGate_ReloadAfterRecordingBuildId_EnablesTracer()
    {
        var module = CompleteModule();
        var engine = new Source2TraceEngine(NullLogger.Instance, true,
            new GamedataConfig { ResolutionMode = "dynamic" }, (_, _) => module);
        Assert.False(engine.IsAvailable);

        // Operator records the build-id from the log and reloads: fingerprint change
        // must force re-initialization instead of reusing the blocked state.
        engine.Reload(true, VerifiedGamedata("dynamic"));
        Assert.True(engine.IsAvailable);

        // Removing the verification (or the override) blocks again on reload.
        engine.Reload(true, new GamedataConfig { ResolutionMode = "dynamic" });
        Assert.False(engine.IsAvailable);
        Assert.True(engine.AbiGateBlocked);
        Assert.Equal(0, native.Calls);
    }

    [Theory]
    [InlineData(null, null, false, (int)Source2TraceEngine.AbiGateDecision.Blocked)]
    [InlineData(null, null, true, (int)Source2TraceEngine.AbiGateDecision.AllowedByOverride)]
    [InlineData("abc", null, false, (int)Source2TraceEngine.AbiGateDecision.Blocked)]
    public void AbiGate_EvaluationDefaultsToBlocked(
        string? buildId, string? sha256, bool allowOverride, int expected)
    {
        var gate = new AbiGateConfig { AllowUnverifiedBuild = allowOverride };
        Assert.Equal(expected, (int)Source2TraceEngine.EvaluateAbiGate(buildId, sha256, gate));
        Assert.Equal(Source2TraceEngine.AbiGateDecision.Blocked,
            Source2TraceEngine.EvaluateAbiGate(buildId, sha256, null));
    }

    [Fact]
    public void GamedataNulls_AreNormalizedAndGateStaysClosed()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcs2-gamedata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "gamedata.json"), """
                {
                  "resolution_mode": null,
                  "abi_gate": null,
                  "dynamic": null,
                  "linux_signatures": {
                    "trace_shape": null,
                    "game_trace_manager": { "pattern": null },
                    "trace_filter_vtable": null
                  }
                }
                """);
            GamedataConfig loaded = GamedataConfig.Load(dir, NullLogger.Instance);
            Assert.Equal("auto", loaded.ResolutionMode);
            Assert.NotNull(loaded.AbiGate);
            Assert.False(loaded.AbiGate.AllowUnverifiedBuild);
            Assert.NotNull(loaded.Dynamic);
            Assert.NotNull(loaded.Dynamic.TraceShapeVprofString);
            Assert.NotNull(loaded.LinuxSignatures.TraceShape);
            Assert.Equal(string.Empty, loaded.LinuxSignatures.TraceShape.Pattern);
            Assert.Equal(string.Empty, loaded.LinuxSignatures.GameTraceManager.Pattern);

            // Null lists/entries inside abi_gate normalize away instead of crashing.
            File.WriteAllText(Path.Combine(dir, "gamedata.json"), """
                { "abi_gate": { "verified_build_ids": [null, "", "not-hex!"], "verified_sha256": null } }
                """);
            loaded = GamedataConfig.Load(dir, NullLogger.Instance);
            Assert.Empty(loaded.AbiGate.VerifiedBuildIds);
            Assert.Empty(loaded.AbiGate.VerifiedSha256);

            // An engine built from all-null sub-configs does not crash; the gate
            // simply keeps the tracer disabled.
            var malformed = new GamedataConfig
            {
                ResolutionMode = null!,
                AbiGate = null!,
                Dynamic = null!,
                LinuxSignatures = null!
            };
            var engine = new Source2TraceEngine(NullLogger.Instance, true, malformed,
                (_, _) => CompleteModule());
            Assert.False(engine.IsAvailable);
            Assert.True(engine.AbiGateBlocked);
            Assert.Equal(0, native.Calls);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Fingerprint_ChangesWithAbiGate()
    {
        var a = VerifiedGamedata();
        var b = new GamedataConfig();
        Assert.NotEqual(Source2TraceEngine.ComputeGamedataFingerprint(a),
            Source2TraceEngine.ComputeGamedataFingerprint(b));
        b.AbiGate.AllowUnverifiedBuild = true;
        Assert.NotEqual(Source2TraceEngine.ComputeGamedataFingerprint(a),
            Source2TraceEngine.ComputeGamedataFingerprint(b));
    }

    // ------------------------------------------------------------------
    // Manual override + shipped verified build (consolidated libserver check)
    // ------------------------------------------------------------------

    [Fact]
    public void ManualOverride_WinsOverAbiGateOnUnknownBuild()
    {
        // Unknown build (gate would block), but the admin went manual: their
        // signatures are used and the gate is bypassed.
        var module = CompleteModule();
        var gamedata = new GamedataConfig { ResolutionMode = "manual", ManualOverrideActive = true };
        var engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata, (_, _) => module);

        Assert.True(engine.IsAvailable);
        Assert.True(engine.ManualOverrideActive);
        Assert.False(engine.AbiGateBlocked);
        Assert.Equal(0, module.DynamicCalls); // manual = signatures only
        Assert.Equal(3, module.SignatureCalls.Count);
    }

    [Fact]
    public void ManualOverride_Invalid_DegradesWithoutNativeCallOrResolution()
    {
        var module = CompleteModule();
        var gamedata = new GamedataConfig
        {
            ResolutionMode = "auto",
            ManualOverrideInvalid = true,
            ManualOverrideInvalidReason = "invalid JSON: test"
        };
        var engine = new Source2TraceEngine(NullLogger.Instance, true, gamedata, (_, _) => module);

        Assert.False(engine.IsAvailable);
        Assert.True(engine.ManualOverrideInvalid);
        Assert.Equal(0, module.DynamicCalls);
        Assert.Empty(module.SignatureCalls);
        Assert.False(engine.TryTraceLine(Vector3.Zero, Vector3.UnitX, null, out _));
        Assert.Equal(ProbeResult.Failed, engine.VerifyAtOrigin(Vector3.Zero, null, out string summary));
        Assert.Contains("manual-override", summary);
        Assert.Contains("gamedata.override.json", engine.RunDiagnosticSelfTest(Vector3.Zero));
        Assert.Equal(0, native.Calls);
    }

    [Fact]
    public void ResolutionMode_ManualAlias_UsesSignaturesOnly()
    {
        var module = CompleteModule();
        var engine = new Source2TraceEngine(NullLogger.Instance, true,
            VerifiedGamedata("manual"), (_, _) => module);
        Assert.True(engine.IsAvailable);
        Assert.Equal(0, module.DynamicCalls);
        Assert.Equal(3, module.SignatureCalls.Count);
    }

    [Fact]
    public void AbiGate_ShippedVerifiedBuild_PassesWithDefaultGamedata()
    {
        // Known build: the shipped verified build-id passes even with a
        // default/old gamedata (no explicit abi_gate entries by the admin).
        var module = new FakeModule(buildId: AbiGateConfig.ShippedVerifiedBuildId,
            sha256: AbiGateConfig.ShippedVerifiedSha256)
        { DynamicHandler = () => CompleteSymbols() };
        var engine = new Source2TraceEngine(NullLogger.Instance, true,
            new GamedataConfig { ResolutionMode = "dynamic" }, (_, _) => module);
        Assert.True(engine.IsAvailable);
        Assert.False(engine.AbiGateBlocked);
    }

    [Fact]
    public void AbiGate_UnknownBuild_DegradesWithDefaultGamedata()
    {
        // Unknown build, tested separately from the known one: same default
        // gamedata, different build-id -> degraded, no resolution, no native call.
        var module = CompleteModule(); // FakeBuildId is not the shipped build
        var engine = new Source2TraceEngine(NullLogger.Instance, true,
            new GamedataConfig { ResolutionMode = "dynamic" }, (_, _) => module);
        Assert.False(engine.IsAvailable);
        Assert.True(engine.AbiGateBlocked);
        Assert.Equal(0, module.DynamicCalls);
        Assert.Equal(0, native.Calls);
    }

    [Fact]
    public void Fingerprint_ChangesWithManualOverride()
    {
        var a = new GamedataConfig();
        var b = new GamedataConfig { ManualOverrideActive = true };
        var c = new GamedataConfig { ManualOverrideInvalid = true, ManualOverrideInvalidReason = "x" };
        Assert.NotEqual(Source2TraceEngine.ComputeGamedataFingerprint(a),
            Source2TraceEngine.ComputeGamedataFingerprint(b));
        Assert.NotEqual(Source2TraceEngine.ComputeGamedataFingerprint(b),
            Source2TraceEngine.ComputeGamedataFingerprint(c));
    }
}
