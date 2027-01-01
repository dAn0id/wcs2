using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace WCS2.Services;

/// <summary>
/// Half-open virtual address range [Start, End) of a loaded ELF segment, with the
/// segment's ELF program-header permission flags (PF_R=4, PF_W=2, PF_X=1).
/// </summary>
public readonly record struct ElfAddressRange(ulong Start, ulong End, uint Flags = 0)
{
    public const uint FlagExecute = 1;
    public const uint FlagWrite = 2;
    public const uint FlagRead = 4;

    public bool Contains(ulong addr) => End > Start && addr >= Start && addr < End;

    public bool ContainsRange(ulong addr, ulong size)
        => size > 0 && Contains(addr) && size <= End - addr;
}

/// <summary>
/// Which native trace symbol an address is supposed to hold. Each kind has a different
/// segment contract (executable code, writable global slot, read-only-after-relocation
/// vtable) that resolved addresses are validated against before any native call.
/// </summary>
public enum TraceSymbolKind
{
    TraceShape,
    GameTraceManager,
    TraceFilterVtable
}

/// <summary>
/// Runtime load bias and mapped PT_LOAD virtual address ranges for a loaded ELF64 module.
/// </summary>
public sealed class ElfModuleBounds
{
    public static readonly ElfModuleBounds Empty = new();

    public IntPtr RuntimeBase { get; init; }
    public IReadOnlyList<ElfAddressRange> LoadRanges { get; init; } = Array.Empty<ElfAddressRange>();
    public bool HasBounds => LoadRanges.Count > 0;

    public bool ContainsAddress(IntPtr addr)
    {
        if (addr == IntPtr.Zero || LoadRanges.Count == 0) return false;
        ulong value = unchecked((ulong)addr.ToInt64());
        for (int i = 0; i < LoadRanges.Count; i++)
        {
            if (LoadRanges[i].Contains(value)) return true;
        }
        return false;
    }

    /// <summary>
    /// True when [addr, addr+size) lies fully inside one PT_LOAD range carrying all
    /// <paramref name="requiredFlags"/>. Fails closed when no bounds are known: an
    /// address that cannot be proven to be inside the mapped module is never trusted.
    /// </summary>
    public bool ContainsRange(IntPtr addr, ulong size, uint requiredFlags = 0)
    {
        if (addr == IntPtr.Zero || LoadRanges.Count == 0) return false;
        ulong value = unchecked((ulong)addr.ToInt64());
        for (int i = 0; i < LoadRanges.Count; i++)
        {
            ElfAddressRange range = LoadRanges[i];
            if ((range.Flags & requiredFlags) == requiredFlags && range.ContainsRange(value, size))
                return true;
        }
        return false;
    }
}

/// <summary>
/// Resolved virtual offsets and runtime load bias for Source 2 trace symbols inside libserver.so.
/// </summary>
public sealed class ElfResolvedSymbols
{
    public IntPtr RuntimeBase { get; init; }
    public ElfModuleBounds ModuleBounds { get; init; } = ElfModuleBounds.Empty;
    public ulong TraceShapeOffset { get; init; }
    public ulong GameTraceManagerOffset { get; init; }
    public ulong TraceFilterVtableOffset { get; init; }

    public IntPtr TraceShapeAddress => TraceShapeOffset != 0 && RuntimeBase != IntPtr.Zero
        ? (IntPtr)(RuntimeBase.ToInt64() + (long)TraceShapeOffset)
        : IntPtr.Zero;

    public IntPtr GameTraceManagerAddress => GameTraceManagerOffset != 0 && RuntimeBase != IntPtr.Zero
        ? (IntPtr)(RuntimeBase.ToInt64() + (long)GameTraceManagerOffset)
        : IntPtr.Zero;

    public IntPtr TraceFilterVtableAddress => TraceFilterVtableOffset != 0 && RuntimeBase != IntPtr.Zero
        ? (IntPtr)(RuntimeBase.ToInt64() + (long)TraceFilterVtableOffset)
        : IntPtr.Zero;
}

/// <summary>
/// Parsed disk image and runtime load bounds for a Linux x86_64 ELF64 module.
/// Reused across dynamic resolution and bounded byte-signature scanning so the binary is read once.
/// </summary>
public class ElfLoadedModule
{
    private readonly byte[] _data;
    private readonly Dictionary<string, ElfSymbolResolver.ElfSection> _sections;

    public IntPtr RuntimeBase { get; }
    public ElfModuleBounds Bounds { get; }

    /// <summary>ELF GNU build-id (lowercase hex) of the disk image, or null when the
    /// binary carries no build-id note. Used by the trace ABI build gate.</summary>
    public string? BuildId { get; }

    /// <summary>SHA-256 (lowercase hex) of the disk image, or null when unknown
    /// (test doubles). Used by the trace ABI build gate.</summary>
    public string? Sha256 { get; }

    internal ElfLoadedModule(
        byte[] data,
        IntPtr runtimeBase,
        ElfModuleBounds bounds,
        Dictionary<string, ElfSymbolResolver.ElfSection> sections,
        string? buildId = null,
        string? sha256 = null)
    {
        _data = data;
        RuntimeBase = runtimeBase;
        Bounds = bounds;
        _sections = sections;
        BuildId = buildId;
        Sha256 = sha256;
    }

    public virtual ElfResolvedSymbols ResolveDynamic(
        string traceShapeVprofString,
        string traceFilterRttiName,
        ILogger logger)
        => ElfSymbolResolver.ResolveDynamicFromLoaded(
            _data, RuntimeBase, Bounds, _sections, traceShapeVprofString, traceFilterRttiName, logger);

    public virtual IntPtr ResolveUniqueSignature(
        string pattern,
        int ripOffset,
        int instrSize,
        string symbolName,
        TraceSymbolKind kind,
        ILogger logger)
        => ElfSymbolResolver.ResolveUniqueSignatureFromLoaded(
            _data, RuntimeBase, Bounds, _sections, pattern, ripOffset, instrSize, symbolName, kind, logger);

    /// <summary>
    /// Validates that a resolved runtime address satisfies the segment contract for
    /// <paramref name="kind"/> (see <see cref="TraceSymbolKind"/>) inside this module.
    /// </summary>
    public virtual bool ValidateSymbolAddress(TraceSymbolKind kind, IntPtr addr, ILogger logger)
        => ElfSymbolResolver.ValidateSymbolAddress(_sections, Bounds, RuntimeBase, kind, addr, logger);
}

/// <summary>
/// Pure-managed, disk-only ELF64 analyzer for Linux x86_64 libserver.so.
/// Resolves TraceShape (via VProf string xref + .eh_frame_hdr/prologue),
/// GameTraceManager (via TraceShape caller consensus), and CTraceFilter vtable
/// (via Itanium ELF RTTI in .rodata / .data.rel.ro / .rela.dyn).
/// Never dereferences unmapped runtime memory.
/// </summary>
public static class ElfSymbolResolver
{
    private const uint ShtRela = 4;
    private const uint ShtNoBits = 8;
    private const uint PtLoad = 1;
    private const uint PtNote = 4;
    private const uint RelTypeX8664Relative = 8;

    // Section header flags (sh_flags).
    internal const ulong ShfWrite = 0x1;
    internal const ulong ShfAlloc = 0x2;
    internal const ulong ShfExecInstr = 0x4;

    internal readonly struct ElfSection
    {
        public string Name { get; init; }
        public uint Type { get; init; }
        public ulong Flags { get; init; }
        public ulong Vaddr { get; init; }
        public ulong FileOffset { get; init; }
        public ulong Size { get; init; }

        public bool ContainsVaddr(ulong addr) => Size > 0 && addr >= Vaddr && addr < Vaddr + Size;

        public bool ContainsRange(ulong addr, ulong size)
            => ContainsVaddr(addr) && size > 0 && size <= Vaddr + Size - addr;
    }

    internal static bool IsValidRipBounds(int ripOffset, int instrSize)
        => ripOffset >= 1 && ripOffset <= 16 && instrSize >= ripOffset + 4 && instrSize <= 24;

    // Minimum strength for an operator-supplied gamedata byte pattern. The shipped
    // patterns are 12-26 bytes with 8-18 concrete bytes; anything much weaker can
    // match a unique-but-wrong location after an update and would then be called or
    // dereferenced natively, so it is rejected before scanning.
    internal const int MinPatternLength = 12;
    internal const int MinPatternConcreteBytes = 8;
    internal const int MinPatternDistinctBytes = 4;

    internal static bool TryValidatePatternStrength(string? pattern, out string reason)
    {
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            reason = "pattern is empty";
            return false;
        }
        if (!TryParseBytePattern(pattern, out byte[] bytes, out bool[] mask, out _))
        {
            reason = "pattern does not parse";
            return false;
        }
        if (bytes.Length < MinPatternLength)
        {
            reason = $"pattern is only {bytes.Length} bytes (minimum {MinPatternLength})";
            return false;
        }

        int concrete = 0;
        var distinct = new HashSet<byte>();
        var counts = new Dictionary<byte, int>();
        int mostCommon = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (!mask[i]) continue;
            concrete++;
            distinct.Add(bytes[i]);
            int count = counts.GetValueOrDefault(bytes[i]) + 1;
            counts[bytes[i]] = count;
            mostCommon = Math.Max(mostCommon, count);
        }

        if (concrete < MinPatternConcreteBytes)
        {
            reason = $"pattern has only {concrete} concrete bytes (minimum {MinPatternConcreteBytes})";
            return false;
        }
        if (distinct.Count < MinPatternDistinctBytes)
        {
            reason = $"pattern has only {distinct.Count} distinct concrete byte values (minimum {MinPatternDistinctBytes})";
            return false;
        }
        if (mostCommon * 2 > concrete)
        {
            reason = "pattern is dominated by a single repeated byte value";
            return false;
        }
        return true;
    }

    /// <summary>Bytes that must be readable at a symbol of this kind: a plausible
    /// function entry, one pointer slot, or the first vtable slots.</summary>
    internal static ulong RequiredSymbolSize(TraceSymbolKind kind) => kind switch
    {
        TraceSymbolKind.TraceShape => 16,
        TraceSymbolKind.GameTraceManager => 8,
        TraceSymbolKind.TraceFilterVtable => 0x20,
        _ => 8
    };

    /// <summary>
    /// Segment contract for a resolved symbol virtual address (module-relative):
    /// TraceShape must be executable .text, the GameTraceManager slot must be an
    /// 8-byte-aligned writable .data/.bss global, and the filter vtable must be an
    /// 8-byte-aligned .data.rel.ro object. Anything else means a signature or
    /// heuristic landed on the wrong target and must not be called/dereferenced.
    /// </summary>
    internal static bool ValidateSymbolVaddr(
        Dictionary<string, ElfSection> sections,
        TraceSymbolKind kind,
        ulong vaddr,
        string symbolName,
        ILogger logger)
    {
        ulong size = RequiredSymbolSize(kind);
        bool ok = kind switch
        {
            TraceSymbolKind.TraceShape =>
                sections.TryGetValue(".text", out var text)
                && (text.Flags & ShfExecInstr) != 0
                && (text.Flags & ShfWrite) == 0
                && text.ContainsRange(vaddr, size),
            TraceSymbolKind.GameTraceManager =>
                (vaddr & 7) == 0
                && ((sections.TryGetValue(".data", out var dataSec) && IsWritableGlobalSlot(dataSec, vaddr, size))
                    || (sections.TryGetValue(".bss", out var bssSec) && IsWritableGlobalSlot(bssSec, vaddr, size))),
            TraceSymbolKind.TraceFilterVtable =>
                (vaddr & 7) == 0
                && sections.TryGetValue(".data.rel.ro", out var relRo)
                && (relRo.Flags & ShfAlloc) != 0
                && (relRo.Flags & ShfExecInstr) == 0
                && relRo.ContainsRange(vaddr, size),
            _ => false
        };

        if (!ok)
        {
            logger.LogWarning(
                "[WCS2] ElfSymbolResolver: '{Symbol}' resolved to +0x{Vaddr:X}, which violates the {Kind} segment contract; rejecting.",
                symbolName, vaddr, kind);
        }
        return ok;
    }

    private static bool IsWritableGlobalSlot(ElfSection section, ulong vaddr, ulong size)
        => section.Size > 0
           && (section.Flags & ShfWrite) != 0
           && (section.Flags & ShfExecInstr) == 0
           && section.ContainsRange(vaddr, size);

    /// <summary>
    /// Runtime-address form of <see cref="ValidateSymbolVaddr"/>: additionally requires
    /// the address range to sit inside a PT_LOAD segment with matching permissions.
    /// Fails closed when bounds are unknown.
    /// </summary>
    internal static bool ValidateSymbolAddress(
        Dictionary<string, ElfSection> sections,
        ElfModuleBounds bounds,
        IntPtr runtimeBase,
        TraceSymbolKind kind,
        IntPtr addr,
        ILogger logger)
    {
        if (addr == IntPtr.Zero || runtimeBase == IntPtr.Zero || !bounds.HasBounds)
            return false;

        // The vtable lives in .data.rel.ro: its PT_LOAD is usually RW in the file but
        // may be mapped read-only after relocation, so only readability is required.
        uint requiredFlags = kind switch
        {
            TraceSymbolKind.TraceShape => ElfAddressRange.FlagRead | ElfAddressRange.FlagExecute,
            TraceSymbolKind.GameTraceManager => ElfAddressRange.FlagRead | ElfAddressRange.FlagWrite,
            _ => ElfAddressRange.FlagRead
        };
        if (!bounds.ContainsRange(addr, RequiredSymbolSize(kind), requiredFlags))
        {
            logger.LogWarning(
                "[WCS2] ElfSymbolResolver: {Kind} address 0x{Addr:X} is outside the module PT_LOAD segments with the required permissions; rejecting.",
                kind, addr.ToInt64());
            return false;
        }

        long offset = addr.ToInt64() - runtimeBase.ToInt64();
        if (offset < 0) return false;
        return ValidateSymbolVaddr(sections, kind, (ulong)offset, kind.ToString(), logger);
    }


    // --- Runtime Base Discovery & Disk/Mapped Identity (/proc/self/maps) ---

    internal readonly record struct ProcMapEntry(
        ulong Start, ulong End, string Perms, ulong Offset,
        uint DevMajor, uint DevMinor, ulong Inode, string Path, bool Deleted);

    internal static List<ProcMapEntry> ParseProcMaps(IEnumerable<string> lines)
    {
        var entries = new List<ProcMapEntry>();
        foreach (string line in lines)
        {
            // Format: start-end perms offset dev inode pathname
            string[] parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6) continue;

            int dash = parts[0].IndexOf('-');
            if (dash <= 0) continue;
            if (!ulong.TryParse(parts[0].AsSpan(0, dash), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong start))
                continue;
            if (!ulong.TryParse(parts[0].AsSpan(dash + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong end))
                continue;
            if (!ulong.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong offset))
                continue;

            // dev column is "major:minor" in hex; inode is decimal.
            string[] dev = parts[3].Split(':');
            if (dev.Length != 2
                || !uint.TryParse(dev[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint devMajor)
                || !uint.TryParse(dev[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint devMinor))
                continue;
            if (!ulong.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong inode))
                continue;

            string path = parts[5].Trim();
            bool deleted = path.EndsWith(" (deleted)", StringComparison.Ordinal);
            if (deleted)
                path = path[..^" (deleted)".Length];

            entries.Add(new ProcMapEntry(start, end, parts[1], offset, devMajor, devMinor, inode, path, deleted));
        }
        return entries;
    }

    private static List<ProcMapEntry> ReadProcMaps()
    {
        try
        {
            return File.Exists("/proc/self/maps")
                ? ParseProcMaps(File.ReadLines("/proc/self/maps"))
                : new List<ProcMapEntry>();
        }
        catch
        {
            return new List<ProcMapEntry>();
        }
    }

    // Computes ASLR load bias (mapStart - firstLoadVaddr) from the file-offset-0 mapping
    // of exactly this path. There is deliberately no filename-suffix fallback: another
    // directory's libserver.so must never supply the base for this file's offsets.
    public static IntPtr FindModuleRuntimeBase(string modulePath, ulong firstLoadVaddr = 0)
    {
        if (string.IsNullOrWhiteSpace(modulePath)) return IntPtr.Zero;
        string fullTarget;
        try { fullTarget = Path.GetFullPath(modulePath); }
        catch { return IntPtr.Zero; }

        foreach (ProcMapEntry entry in ReadProcMaps())
        {
            if (entry.Offset == 0 && string.Equals(entry.Path, fullTarget, StringComparison.Ordinal))
                return (IntPtr)unchecked((long)(entry.Start - firstLoadVaddr));
        }
        return IntPtr.Zero;
    }

    // statx(2) via libc: struct statx is 256 bytes; stx_ino is at offset 32,
    // stx_dev_major/minor at 136/140. Only those fields are read.
    [DllImport("libc", EntryPoint = "statx", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int Statx(int dirFd, string path, int flags, uint mask, byte[] buffer);

    internal static bool TryGetDiskFileIdentity(string path, out uint devMajor, out uint devMinor, out ulong inode)
    {
        devMajor = 0;
        devMinor = 0;
        inode = 0;
        try
        {
            var buffer = new byte[256];
            const int AtFdcwd = -100;
            const uint StatxBasicStats = 0x000007FF;
            if (Statx(AtFdcwd, path, 0, StatxBasicStats, buffer) != 0)
                return false;
            inode = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32, 8));
            devMajor = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(136, 4));
            devMinor = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(140, 4));
            return inode != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Verifies that the file on disk is the same file (device + inode) as the module
    /// mapped into this process, and returns its load bias. This closes the window
    /// where libserver.so is replaced by an update while the server keeps running and
    /// a plugin reload would apply the new file's offsets to the old mapped code.
    /// Fails closed on any ambiguity: no exact-path mapping, several distinct inodes,
    /// a deleted mapping, or an identity mismatch.
    /// </summary>
    internal static bool TryFindVerifiedRuntimeBase(
        string modulePath, ulong firstLoadVaddr, ILogger logger, out IntPtr runtimeBase)
    {
        runtimeBase = IntPtr.Zero;
        string fullTarget = Path.GetFullPath(modulePath);

        var candidates = ReadProcMaps()
            .Where(e => e.Offset == 0 && string.Equals(e.Path, fullTarget, StringComparison.Ordinal))
            .ToList();
        if (candidates.Count == 0)
        {
            logger.LogError("[WCS2] ElfSymbolResolver: could not locate runtime base of '{Path}' in /proc/self/maps.", modulePath);
            return false;
        }

        var identities = candidates
            .Select(e => (e.DevMajor, e.DevMinor, e.Inode, e.Deleted))
            .Distinct()
            .ToList();
        if (identities.Count != 1)
        {
            logger.LogError(
                "[WCS2] ElfSymbolResolver: ambiguous mappings for '{Path}' in /proc/self/maps ({Count} distinct files); refusing to resolve native trace symbols.",
                modulePath, identities.Count);
            return false;
        }

        ProcMapEntry mapped = candidates[0];
        if (mapped.Deleted)
        {
            logger.LogError(
                "[WCS2] ElfSymbolResolver: mapped '{Path}' was replaced on disk since the server started (deleted inode); native tracing stays disabled until the server restarts.",
                modulePath);
            return false;
        }

        if (!TryGetDiskFileIdentity(fullTarget, out uint devMajor, out uint devMinor, out ulong inode))
        {
            logger.LogError(
                "[WCS2] ElfSymbolResolver: could not stat '{Path}' to verify it is the mapped module; refusing to resolve native trace symbols.",
                modulePath);
            return false;
        }

        // The inode is the identity check. The device numbers are deliberately not
        // required to match: on overlay/btrfs setups statx and /proc/self/maps report
        // different device ids for the very same file, and game servers commonly run
        // in containers. Exact path + same inode + not-deleted still catches a file
        // replaced by an update while the old one stays mapped.
        if (inode != mapped.Inode)
        {
            logger.LogError(
                "[WCS2] ElfSymbolResolver: '{Path}' on disk (dev {DiskMajor}:{DiskMinor}, inode {DiskInode}) is not the mapped module (dev {MapMajor}:{MapMinor}, inode {MapInode}); it was probably replaced by an update while the server is running. Native tracing stays disabled until the server restarts.",
                modulePath, devMajor, devMinor, inode, mapped.DevMajor, mapped.DevMinor, mapped.Inode);
            return false;
        }

        runtimeBase = (IntPtr)unchecked((long)(mapped.Start - firstLoadVaddr));
        return runtimeBase != IntPtr.Zero;
    }

    // --- Top-Level Module Loading & Resolution Orchestrators ---

    public static bool TryLoadModule(string serverPath, ILogger logger, out ElfLoadedModule? module)
    {
        module = null;
        if (string.IsNullOrWhiteSpace(serverPath) || !File.Exists(serverPath))
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: server binary not found at '{Path}'.", serverPath);
            return false;
        }

        byte[] data;
        try
        {
            data = File.ReadAllBytes(serverPath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[WCS2] ElfSymbolResolver: failed reading '{Path}'.", serverPath);
            return false;
        }

        if (!TryParseElf64(data, out ulong firstLoadVaddr, out var loadSegments, out var sections, out string? buildId))
        {
            logger.LogError("[WCS2] ElfSymbolResolver: '{Path}' is not a valid Linux x86_64 ELF64 binary.", serverPath);
            return false;
        }

        // Bounds are mandatory, not best-effort: without PT_LOAD segments there is no
        // way to prove a resolved address lies inside the mapped module.
        if (loadSegments.Count == 0)
        {
            logger.LogError("[WCS2] ElfSymbolResolver: '{Path}' has no PT_LOAD segments; refusing to resolve native trace symbols without module bounds.", serverPath);
            return false;
        }
        if (!loadSegments.Any(seg => seg.Offset == 0))
        {
            logger.LogError("[WCS2] ElfSymbolResolver: '{Path}' has no file-offset-0 PT_LOAD segment; cannot derive the load bias safely.", serverPath);
            return false;
        }

        if (!TryFindVerifiedRuntimeBase(serverPath, firstLoadVaddr, logger, out IntPtr runtimeBase))
            return false;

        // Convert ELF PT_LOAD segments (covering .text, .rodata, .data.rel.ro, .data, and .bss)
        // into runtime bounds carrying their permission flags.
        var runtimeRanges = new List<ElfAddressRange>(loadSegments.Count);
        long bias = runtimeBase.ToInt64();
        foreach (var (segVaddr, segMemSize, segFlags, _) in loadSegments)
        {
            ulong start = unchecked((ulong)(bias + (long)segVaddr));
            ulong end = unchecked(start + segMemSize);
            if (end > start)
                runtimeRanges.Add(new ElfAddressRange(start, end, segFlags));
        }

        if (runtimeRanges.Count == 0)
        {
            logger.LogError("[WCS2] ElfSymbolResolver: '{Path}' produced no usable PT_LOAD bounds; refusing to resolve native trace symbols.", serverPath);
            return false;
        }

        var bounds = new ElfModuleBounds
        {
            RuntimeBase = runtimeBase,
            LoadRanges = runtimeRanges
        };

        string sha256 = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        module = new ElfLoadedModule(data, runtimeBase, bounds, sections, buildId, sha256);
        return true;
    }

    public static ElfResolvedSymbols Resolve(
        string serverPath,
        string traceShapeVprofString,
        string traceFilterRttiName,
        ILogger logger)
    {
        if (!TryLoadModule(serverPath, logger, out var module) || module == null)
            return new ElfResolvedSymbols();

        return module.ResolveDynamic(traceShapeVprofString, traceFilterRttiName, logger);
    }

    internal static ElfResolvedSymbols ResolveDynamicFromLoaded(
        byte[] data,
        IntPtr runtimeBase,
        ElfModuleBounds bounds,
        Dictionary<string, ElfSection> sections,
        string traceShapeVprofString,
        string traceFilterRttiName,
        ILogger logger)
    {
        sections.TryGetValue(".text", out var textSec);
        sections.TryGetValue(".data.rel.ro", out var dataRelRoSec);
        sections.TryGetValue(".data", out var dataSec);
        sections.TryGetValue(".bss", out var bssSec);
        sections.TryGetValue(".eh_frame_hdr", out var ehFrameHdrSec);
        sections.TryGetValue(".eh_frame", out var ehFrameSec);
        sections.TryGetValue(".rela.dyn", out var relaDynSec);

        // Collect all read-only data/string sections (.rodata, .rodata.str1.1, .rodata.str1.8, etc.)
        var rodataSections = sections.Values
            .Where(s => s.Type != ShtNoBits && s.Size > 0 &&
                        (s.Name == ".rodata" || s.Name.StartsWith(".rodata.", StringComparison.Ordinal)))
            .ToList();

        ulong traceShapeOff = 0;
        ulong gtmOff = 0;
        ulong filterVtableOff = 0;

        // Symbol A: CTraceFilter vtable via ELF RTTI
        if (!string.IsNullOrWhiteSpace(traceFilterRttiName) && rodataSections.Count > 0 && dataRelRoSec.Size > 0 && textSec.Size > 0)
        {
            filterVtableOff = ResolveVtableByRtti(
                data, traceFilterRttiName, rodataSections, dataRelRoSec, relaDynSec, textSec, logger);
        }

        // Symbol B: TraceShape via unique VProf string xref + enclosing function start
        if (!string.IsNullOrWhiteSpace(traceShapeVprofString) && rodataSections.Count > 0 && textSec.Size > 0)
        {
            traceShapeOff = ResolveFunctionByStringXref(
                data, traceShapeVprofString, rodataSections, textSec, ehFrameHdrSec, ehFrameSec, logger);
        }

        // Symbol C: GameTraceManager via TraceShape caller consensus
        if (traceShapeOff != 0 && textSec.Size > 0 && (bssSec.Size > 0 || dataSec.Size > 0))
        {
            gtmOff = ResolveGlobalFromCallerConsensus(
                data, traceShapeOff, textSec, dataSec, bssSec, logger);
        }

        return new ElfResolvedSymbols
        {
            RuntimeBase = runtimeBase,
            ModuleBounds = bounds,
            TraceShapeOffset = traceShapeOff,
            GameTraceManagerOffset = gtmOff,
            TraceFilterVtableOffset = filterVtableOff
        };
    }

    // --- Bounded Disk-Only Unique Signature Scanning ---

    internal static IntPtr ResolveUniqueSignatureFromLoaded(
        byte[] data,
        IntPtr runtimeBase,
        ElfModuleBounds bounds,
        Dictionary<string, ElfSection> sections,
        string pattern,
        int ripOffset,
        int instrSize,
        string symbolName,
        TraceSymbolKind kind,
        ILogger logger)
    {
        if (runtimeBase == IntPtr.Zero || string.IsNullOrWhiteSpace(pattern))
            return IntPtr.Zero;

        // Fail closed: without PT_LOAD bounds a resolved address cannot be proven to
        // lie inside the mapped module, so it must never be called or dereferenced.
        if (!bounds.HasBounds)
        {
            logger.LogWarning(
                "[WCS2] ElfSymbolResolver: no PT_LOAD module bounds known; refusing signature resolution for '{Symbol}'.",
                symbolName);
            return IntPtr.Zero;
        }

        bool isRipRelative = ripOffset != 0 || instrSize != 0;
        if (isRipRelative && !IsValidRipBounds(ripOffset, instrSize))
        {
            logger.LogWarning(
                "[WCS2] ElfSymbolResolver: invalid RIP-relative bounds for '{Symbol}' (rip_offset={Rip}, instr_size={Instr}; expected rip_offset in 1..16 and instr_size in rip_offset+4..24).",
                symbolName, ripOffset, instrSize);
            return IntPtr.Zero;
        }

        if (!TryParseBytePattern(pattern, out byte[] patBytes, out bool[] patMask, out int anchorIdx))
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: invalid byte pattern for '{Symbol}'.", symbolName);
            return IntPtr.Zero;
        }

        if (!sections.TryGetValue(".text", out var textSec) || textSec.Size < (ulong)patBytes.Length)
            return IntPtr.Zero;

        ReadOnlySpan<byte> textSpan = data.AsSpan((int)textSec.FileOffset, (int)textSec.Size);
        int matchCount = 0;
        int matchOffset = -1;
        int patLen = patBytes.Length;
        byte anchorByte = patBytes[anchorIdx];
        int lastCandidateStart = textSpan.Length - patLen;
        int searchStart = anchorIdx;

        // Scan .text for exact pattern occurrences, aborting early once ambiguity (> 1 match) is proven.
        while (searchStart <= lastCandidateStart + anchorIdx)
        {
            int relHit = textSpan.Slice(searchStart).IndexOf(anchorByte);
            if (relHit < 0) break;

            int candidateStart = searchStart + relHit - anchorIdx;
            if (candidateStart > lastCandidateStart) break;

            bool matched = true;
            for (int k = 0; k < patLen; k++)
            {
                if (patMask[k] && textSpan[candidateStart + k] != patBytes[k])
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                matchCount++;
                matchOffset = candidateStart;
                if (matchCount > 1)
                {
                    logger.LogWarning(
                        "[WCS2] ElfSymbolResolver: ambiguous signature for '{Symbol}' matched multiple locations in .text (expected exactly 1); rejecting.",
                        symbolName);
                    return IntPtr.Zero;
                }
            }

            searchStart = candidateStart + anchorIdx + 1;
        }

        if (matchCount != 1 || matchOffset < 0)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: signature for '{Symbol}' matched 0 locations in .text.", symbolName);
            return IntPtr.Zero;
        }

        ulong matchVaddr = textSec.Vaddr + (ulong)matchOffset;
        ulong targetVaddr;

        if (isRipRelative)
        {
            if ((ulong)matchOffset + (ulong)ripOffset + 4UL > textSec.Size)
            {
                logger.LogWarning("[WCS2] ElfSymbolResolver: RIP displacement for '{Symbol}' extends past .text section bounds.", symbolName);
                return IntPtr.Zero;
            }

            int disp32 = BinaryPrimitives.ReadInt32LittleEndian(textSpan.Slice(matchOffset + ripOffset, 4));
            targetVaddr = unchecked(matchVaddr + (ulong)instrSize + (ulong)(long)disp32);
        }
        else
        {
            targetVaddr = matchVaddr;
        }

        IntPtr resolvedAddr = (IntPtr)unchecked(runtimeBase.ToInt64() + (long)targetVaddr);
        if (!bounds.ContainsAddress(resolvedAddr))
        {
            logger.LogWarning(
                "[WCS2] ElfSymbolResolver: signature '{Symbol}' resolved target 0x{Addr:X} outside loaded libserver.so module bounds; rejecting.",
                symbolName, resolvedAddr.ToInt64());
            return IntPtr.Zero;
        }

        // The target must also satisfy the segment contract for its kind: executable
        // .text for TraceShape, a writable aligned .data/.bss slot for the
        // GameTraceManager pointer, .data.rel.ro for the filter vtable. A signature
        // that drifted onto a different LEA lands in the wrong segment and is rejected
        // here instead of being dereferenced natively.
        if (!ValidateSymbolAddress(sections, bounds, runtimeBase, kind, resolvedAddr, logger))
            return IntPtr.Zero;

        return resolvedAddr;
    }

    private static bool TryParseBytePattern(
        string pattern,
        out byte[] bytes,
        out bool[] mask,
        out int firstNonWildcardIdx)
    {
        bytes = Array.Empty<byte>();
        mask = Array.Empty<bool>();
        firstNonWildcardIdx = -1;

        string trimmed = pattern.Trim();
        if (string.IsNullOrEmpty(trimmed)) return false;

        var byteList = new List<byte>(32);
        var maskList = new List<bool>(32);

        if (trimmed.Contains("\\x", StringComparison.OrdinalIgnoreCase))
        {
            // Support escaped \xNN syntax (\x2A treated as wildcard per CSSharp convention).
            int idx = 0;
            while (idx < trimmed.Length)
            {
                if (char.IsWhiteSpace(trimmed[idx])) { idx++; continue; }
                if (idx + 3 >= trimmed.Length || trimmed[idx] != '\\' || (trimmed[idx + 1] != 'x' && trimmed[idx + 1] != 'X'))
                    return false;
                string hex = trimmed.Substring(idx + 2, 2);
                if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                    return false;
                bool isWildcard = b == 0x2A;
                byteList.Add(isWildcard ? (byte)0 : b);
                maskList.Add(!isWildcard);
                idx += 4;
            }
        }
        else
        {
            string[] tokens = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            foreach (string tok in tokens)
            {
                if (tok is "?" or "??")
                {
                    byteList.Add(0);
                    maskList.Add(false);
                }
                else if (tok.Length == 2 && byte.TryParse(tok, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    byteList.Add(b);
                    maskList.Add(true);
                }
                else
                {
                    return false;
                }
            }
        }

        if (byteList.Count == 0) return false;
        for (int i = 0; i < maskList.Count; i++)
        {
            if (maskList[i])
            {
                firstNonWildcardIdx = i;
                break;
            }
        }

        if (firstNonWildcardIdx < 0) return false;

        bytes = byteList.ToArray();
        mask = maskList.ToArray();
        return true;
    }

    // --- ELF64 Header & Section Table Parsing ---

    private static bool TryParseElf64(
        byte[] data,
        out ulong firstLoadVaddr,
        out List<(ulong Vaddr, ulong MemSize, uint Flags, ulong Offset)> loadSegments,
        out Dictionary<string, ElfSection> sections,
        out string? buildId)
    {
        firstLoadVaddr = 0;
        loadSegments = new List<(ulong Vaddr, ulong MemSize, uint Flags, ulong Offset)>(4);
        sections = new Dictionary<string, ElfSection>(StringComparer.Ordinal);
        buildId = null;

        if (data.Length < 64) return false;
        // Magic 0x7F 'E' 'L' 'F', EI_CLASS=2 (64-bit), EI_DATA=1 (LSB)
        if (data[0] != 0x7F || data[1] != (byte)'E' || data[2] != (byte)'L' || data[3] != (byte)'F')
            return false;
        if (data[4] != 2 || data[5] != 1) return false;

        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18, 2));
        if (machine != 62) return false; // EM_X86_64

        ulong phoff = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(32, 8));
        ulong shoff = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(40, 8));
        ushort phentsize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(54, 2));
        ushort phnum = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(56, 2));
        ushort shentsize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(58, 2));
        ushort shnum = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(60, 2));
        ushort shstrndx = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(62, 2));

        ulong dataLen = (ulong)data.Length;

        // Collect all PT_LOAD segments (for module bounds including .bss, with their
        // permission flags) and find the first offset-0 segment for the load bias.
        // PT_NOTE segments are scanned for the GNU build-id at the same time.
        bool foundFirstLoad = false;
        if (phoff > 0 && phentsize >= 56 && phnum > 0)
        {
            for (int i = 0; i < phnum; i++)
            {
                ulong delta = (ulong)i * phentsize;
                if (phoff > dataLen || delta > dataLen - phoff) break;
                ulong off = phoff + delta;
                if (56UL > dataLen - off) break;
                uint pType = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)off, 4));
                uint pFlags = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(off + 4), 4));
                ulong pOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(off + 8), 8));
                ulong pVaddr = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(off + 16), 8));
                ulong pFilesz = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(off + 32), 8));
                ulong pMemsz = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(off + 40), 8));
                if (pType == PtNote && buildId == null)
                {
                    buildId = TryReadBuildIdNote(data, pOffset, pFilesz);
                    continue;
                }
                if (pType != PtLoad) continue;
                if (!foundFirstLoad && pOffset == 0)
                {
                    firstLoadVaddr = pVaddr;
                    foundFirstLoad = true;
                }
                if (pMemsz > 0)
                {
                    loadSegments.Add((pVaddr, pMemsz, pFlags, pOffset));
                }
            }
        }

        if (shoff == 0 || shentsize < 64 || shnum == 0 || shstrndx >= shnum)
            return false;

        ulong shstrDelta = (ulong)shstrndx * shentsize;
        if (shoff > dataLen || shstrDelta > dataLen - shoff) return false;
        ulong shstrHeaderOff = shoff + shstrDelta;
        if (64UL > dataLen - shstrHeaderOff) return false;

        ulong strTabFileOff = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(shstrHeaderOff + 24), 8));
        ulong strTabSize = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(shstrHeaderOff + 32), 8));
        if (strTabFileOff > dataLen || strTabSize > dataLen - strTabFileOff) return false;

        // Index section headers by name via the section string table; SHT_NOBITS (.bss) occupies no file bytes.
        for (int i = 0; i < shnum; i++)
        {
            ulong hdrDelta = (ulong)i * shentsize;
            if (shoff > dataLen || hdrDelta > dataLen - shoff) break;
            ulong hdrOff = shoff + hdrDelta;
            if (64UL > dataLen - hdrOff) break;

            uint nameIdx = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)hdrOff, 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(hdrOff + 4), 4));
            ulong flags = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(hdrOff + 8), 8));
            ulong vaddr = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(hdrOff + 16), 8));
            ulong fileOff = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(hdrOff + 24), 8));
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan((int)(hdrOff + 32), 8));

            if (type != ShtNoBits && (fileOff > (ulong)data.Length || size > (ulong)data.Length - fileOff))
                continue;

            string name = ReadNullTerminatedAscii(data, strTabFileOff, strTabSize, nameIdx);
            if (!string.IsNullOrEmpty(name))
            {
                sections[name] = new ElfSection
                {
                    Name = name,
                    Type = type,
                    Flags = flags,
                    Vaddr = vaddr,
                    FileOffset = fileOff,
                    Size = size
                };
            }
        }

        // Fall back to the .note.gnu.build-id section when no PT_NOTE carried it.
        if (buildId == null
            && sections.TryGetValue(".note.gnu.build-id", out var noteSec)
            && noteSec.Type != ShtNoBits)
        {
            buildId = TryReadBuildIdNote(data, noteSec.FileOffset, noteSec.Size);
        }

        return sections.ContainsKey(".text") && sections.ContainsKey(".rodata");
    }

    /// <summary>
    /// Extracts the GNU build-id (NT_GNU_BUILD_ID, type 3, name "GNU") from an ELF note
    /// segment/section as lowercase hex. Returns null when absent or malformed; the
    /// caller then relies on the file SHA-256 for build identification.
    /// </summary>
    internal static string? TryReadBuildIdNote(byte[] data, ulong offset, ulong size)
    {
        ulong dataLen = (ulong)data.Length;
        if (offset > dataLen || size > dataLen - offset || size < 12)
            return null;

        ulong pos = offset;
        ulong end = offset + size;
        while (pos + 12 <= end)
        {
            uint nameSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)pos, 4));
            uint descSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(pos + 4), 4));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)(pos + 8), 4));
            ulong nameOff = pos + 12;
            ulong descOff = nameOff + ((nameSize + 3UL) & ~3UL);
            ulong next = descOff + ((descSize + 3UL) & ~3UL);
            if (descOff > end || next > end || next <= pos)
                return null;

            if (type == 3 && nameSize == 4 && descSize >= 8 && descSize <= 64
                && data[nameOff] == (byte)'G' && data[nameOff + 1] == (byte)'N'
                && data[nameOff + 2] == (byte)'U' && data[nameOff + 3] == 0)
            {
                return Convert.ToHexString(data.AsSpan((int)descOff, (int)descSize)).ToLowerInvariant();
            }
            pos = next;
        }
        return null;
    }

    private static string ReadNullTerminatedAscii(byte[] data, ulong tableOff, ulong tableSize, uint nameIdx)
    {
        if (nameIdx >= tableSize) return string.Empty;
        int start = (int)(tableOff + nameIdx);
        int maxEnd = (int)(tableOff + tableSize);
        int end = start;
        while (end < maxEnd && data[end] != 0) end++;
        return Encoding.ASCII.GetString(data, start, end - start);
    }

    /// <summary>
    /// Finds all exact null-terminated occurrences of an ASCII string across all read-only data sections
    /// (.rodata, .rodata.str1.1, etc.), requiring a NUL boundary before each match so suffixes never false-match.
    /// </summary>
    private static List<ulong> FindExactStringsInSections(byte[] data, IReadOnlyList<ElfSection> sections, string text)
    {
        var matches = new List<ulong>();
        byte[] needle = Encoding.ASCII.GetBytes(text + "\0");
        if (needle.Length == 0) return matches;

        foreach (var section in sections)
        {
            if (section.Size < (ulong)needle.Length) continue;
            ReadOnlySpan<byte> span = data.AsSpan((int)section.FileOffset, (int)section.Size);
            int searchFrom = 0;

            while (searchFrom <= span.Length - needle.Length)
            {
                int idx = span.Slice(searchFrom).IndexOf(needle);
                if (idx < 0) break;

                int absIdx = searchFrom + idx;
                // Ensure exact string boundary (start of section or preceded by NUL byte)
                if (absIdx == 0 || span[absIdx - 1] == 0)
                {
                    matches.Add(section.Vaddr + (ulong)absIdx);
                }
                searchFrom = absIdx + 1;
            }
        }

        return matches;
    }

    // --- CTraceFilter Vtable Resolution (Itanium RTTI) ---

    /// <summary>
    /// Resolves C++ primary vtable pointer (vtable_start + 0x10) for a given Itanium RTTI mangled name
    /// (e.g. "12CTraceFilter"). Supports both SHT_RELA (.rela.dyn R_X86_64_RELATIVE) and in-place SHT_RELR/raw pointers.
    /// </summary>
    private static ulong ResolveVtableByRtti(
        byte[] data,
        string rttiName,
        IReadOnlyList<ElfSection> rodataSections,
        ElfSection dataRelRo,
        ElfSection relaDyn,
        ElfSection textSec,
        ILogger logger)
    {
        var nameVaddrs = FindExactStringsInSections(data, rodataSections, rttiName);
        if (nameVaddrs.Count != 1)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: RTTI name '{Name}' matched {Count} times in .rodata* (expected 1).",
                rttiName, nameVaddrs.Count);
            return 0;
        }
        ulong nameVaddr = nameVaddrs[0];

        // Index R_X86_64_RELATIVE relocations targeting .data.rel.ro slots (slot_vaddr -> target_vaddr)
        var relocMap = new Dictionary<ulong, ulong>();
        var reverseRelocs = new Dictionary<ulong, List<ulong>>();

        if (relaDyn.Size >= 24 && relaDyn.Type == ShtRela)
        {
            int count = (int)(relaDyn.Size / 24);
            int baseOff = (int)relaDyn.FileOffset;
            for (int i = 0; i < count; i++)
            {
                int off = baseOff + i * 24;
                ulong rOffset = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(off, 8));
                if (!dataRelRo.ContainsVaddr(rOffset)) continue;

                ulong rInfo = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(off + 8, 8));
                if ((uint)rInfo != RelTypeX8664Relative) continue;

                ulong rAddend = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(off + 16, 8));
                relocMap[rOffset] = rAddend;

                if (rAddend == nameVaddr || dataRelRo.ContainsVaddr(rAddend))
                {
                    if (!reverseRelocs.TryGetValue(rAddend, out var list))
                    {
                        list = new List<ulong>(2);
                        reverseRelocs[rAddend] = list;
                    }
                    list.Add(rOffset);
                }
            }
        }

        ulong ReadPointerInDataRelRo(ulong vaddr)
        {
            if (relocMap.TryGetValue(vaddr, out ulong relocTarget))
                return relocTarget;
            if (!dataRelRo.ContainsVaddr(vaddr) || vaddr + 8 > dataRelRo.Vaddr + dataRelRo.Size)
                return 0;
            int fileOff = (int)(dataRelRo.FileOffset + (vaddr - dataRelRo.Vaddr));
            return BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(fileOff, 8));
        }

        // Step 1: Find typeinfo object where [typeinfo + 0x08] == nameVaddr
        var typeinfoCandidates = new HashSet<ulong>();
        if (reverseRelocs.TryGetValue(nameVaddr, out var relocSlots))
        {
            foreach (ulong slot in relocSlots)
            {
                if (slot >= dataRelRo.Vaddr + 8 && (slot & 7) == 0)
                    typeinfoCandidates.Add(slot - 8);
            }
        }

        // Also scan raw .data.rel.ro in case pointers are stored in-place (SHT_RELR)
        if (typeinfoCandidates.Count == 0)
        {
            int baseOff = (int)dataRelRo.FileOffset;
            int len = (int)dataRelRo.Size;
            for (int i = 8; i + 8 <= len; i += 8)
            {
                if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(baseOff + i, 8)) == nameVaddr)
                    typeinfoCandidates.Add(dataRelRo.Vaddr + (ulong)(i - 8));
            }
        }

        if (typeinfoCandidates.Count != 1)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: RTTI '{Name}' found {Count} typeinfo candidates (expected 1).",
                rttiName, typeinfoCandidates.Count);
            return 0;
        }
        ulong typeinfoVaddr = typeinfoCandidates.First();

        // Step 2: Find primary vtable where [vtable + 0x00] == 0 (offset-to-top),
        // [vtable + 0x08] == typeinfoVaddr, and [vtable + 0x10] points into .text.
        var vtableSlots = new List<ulong>();
        if (reverseRelocs.TryGetValue(typeinfoVaddr, out var vtRelocSlots))
        {
            vtableSlots.AddRange(vtRelocSlots);
        }
        else
        {
            int baseOff = (int)dataRelRo.FileOffset;
            int len = (int)dataRelRo.Size;
            for (int i = 8; i + 16 <= len; i += 8)
            {
                if (BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(baseOff + i, 8)) == typeinfoVaddr)
                    vtableSlots.Add(dataRelRo.Vaddr + (ulong)i);
            }
        }

        var validVtables = new List<ulong>();
        foreach (ulong rttiPtrSlot in vtableSlots)
        {
            if (rttiPtrSlot < dataRelRo.Vaddr + 8 || (rttiPtrSlot & 7) != 0) continue;
            ulong vtableStart = rttiPtrSlot - 8;
            if (vtableStart + 24 > dataRelRo.Vaddr + dataRelRo.Size) continue;

            // Offset-to-top at [vtableStart + 0x00] must be 0 for primary vtable
            ulong offsetToTop = ReadPointerInDataRelRo(vtableStart);
            if (offsetToTop != 0) continue;

            // First virtual method pointer at [vtableStart + 0x10] must point into .text
            ulong firstMethod = ReadPointerInDataRelRo(vtableStart + 0x10);
            if (!textSec.ContainsVaddr(firstMethod)) continue;

            validVtables.Add(vtableStart + 0x10);
        }

        if (validVtables.Count != 1)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: RTTI '{Name}' found {Count} primary vtables (expected 1).",
                rttiName, validVtables.Count);
            return 0;
        }

        return validVtables[0];
    }

    // --- TraceShape Function Resolution (VProf Xref & Unwind Table) ---

    /// <summary>
    /// Resolves TraceShape function start by finding the unique RIP-relative LEA in .text
    /// referencing the VProf string, then locating the enclosing function via .eh_frame_hdr
    /// (with backward prologue scan fallback).
    /// </summary>
    private static ulong ResolveFunctionByStringXref(
        byte[] data,
        string vprofString,
        IReadOnlyList<ElfSection> rodataSections,
        ElfSection textSec,
        ElfSection ehFrameHdrSec,
        ElfSection ehFrameSec,
        ILogger logger)
    {
        var strMatches = FindExactStringsInSections(data, rodataSections, vprofString);
        if (strMatches.Count != 1)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: VProf string '{Str}' matched {Count} times in .rodata* (expected 1).",
                vprofString, strMatches.Count);
            return 0;
        }
        ulong strVaddr = strMatches[0];

        // Scan .text for 7-byte RIP-relative LEA instructions (REX.W 0x48/0x4C, opcode 0x8D, ModRM 00_xxx_101).
        var xrefs = new List<ulong>();
        int textBase = (int)textSec.FileOffset;
        int textLen = (int)textSec.Size;

        for (int i = 0; i <= textLen - 7; i++)
        {
            byte b0 = data[textBase + i];
            if (b0 != 0x48 && b0 != 0x4C) continue;
            if (data[textBase + i + 1] != 0x8D) continue;
            if ((data[textBase + i + 2] & 0xC7) != 0x05) continue;

            int disp32 = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(textBase + i + 3, 4));
            ulong target = unchecked(textSec.Vaddr + (ulong)i + 7UL + (ulong)(long)disp32);
            if (target == strVaddr)
            {
                xrefs.Add(textSec.Vaddr + (ulong)i);
            }
        }

        if (xrefs.Count != 1)
        {
            logger.LogWarning("[WCS2] ElfSymbolResolver: VProf string '{Str}' had {Count} .text LEA xrefs (expected 1).",
                vprofString, xrefs.Count);
            return 0;
        }

        ulong xrefVaddr = xrefs[0];

        // Primary: compiler unwind table lookup via .eh_frame_hdr. The table entry
        // alone is not trusted: the FDE it points to must agree on the function start
        // and its address range must actually contain the xref, and the entry bytes
        // must look like a function prologue (or be 16-byte aligned non-padding).
        // A stale/corrupt table that lands mid-function is rejected here and the
        // strict prologue scan below gets its chance instead.
        if (ehFrameHdrSec.Size >= 12 &&
            TryFindFunctionStartFromEhFrameHdr(data, ehFrameHdrSec, xrefVaddr, out ulong ehFuncStart, out ulong fdeVaddr) &&
            textSec.ContainsVaddr(ehFuncStart) &&
            xrefVaddr >= ehFuncStart &&
            xrefVaddr - ehFuncStart <= 4096 &&
            IsPlausibleFunctionEntry(data, textSec, ehFuncStart) &&
            (ehFrameSec.Size == 0
                || TryValidateFdeRange(data, ehFrameSec, ehFrameHdrSec, fdeVaddr, ehFuncStart, xrefVaddr)))
        {
            return ehFuncStart;
        }

        // Fallback: walk backward up to 2048 bytes to a 16-byte aligned function entry (`push rbp` 0x55
        // preceded by 0xCC/0x90 inter-function padding, with `mov rbp, rsp` 48 89 E5 within 16 bytes).
        // VProf string initialization often lives in a cold branch several hundred bytes past entry.
        ulong xrefTextOff = xrefVaddr - textSec.Vaddr;
        int maxBack = (int)Math.Min(2048UL, xrefTextOff);
        for (int back = 1; back <= maxBack; back++)
        {
            int pos = textBase + (int)xrefTextOff - back;
            if (data[pos] != 0x55) continue; // push rbp

            ulong candVaddr = textSec.Vaddr + xrefTextOff - (ulong)back;
            if ((candVaddr & 0xF) != 0) continue;

            bool padded = pos == textBase || data[pos - 1] == 0xCC || data[pos - 1] == 0x90;
            if (!padded) continue;

            // Confirm `mov rbp, rsp` (48 89 E5) appears within 16 bytes of function entry
            int checkLimit = Math.Min(textBase + textLen - 3, pos + 16);
            bool hasFrameSetup = false;
            for (int k = pos + 1; k <= checkLimit; k++)
            {
                if (data[k] == 0x48 && data[k + 1] == 0x89 && data[k + 2] == 0xE5)
                {
                    hasFrameSetup = true;
                    break;
                }
            }
            if (hasFrameSetup)
                return candVaddr;
        }

        logger.LogWarning("[WCS2] ElfSymbolResolver: could not determine enclosing function start for xref 0x{Xref:X}.", xrefVaddr);
        return 0;
    }

    private static bool TryFindFunctionStartFromEhFrameHdr(
        byte[] data,
        ElfSection ehHdr,
        ulong targetVaddr,
        out ulong funcStart,
        out ulong fdeVaddr)
    {
        funcStart = 0;
        fdeVaddr = 0;
        int off = (int)ehHdr.FileOffset;
        int len = (int)ehHdr.Size;
        if (len < 12) return false;

        byte version = data[off];
        byte ehFramePtrEnc = data[off + 1];
        byte fdeCountEnc = data[off + 2];
        byte tableEnc = data[off + 3];

        // Standard Linux x86_64 GCC/Clang encoding:
        // version=1, eh_frame_ptr_enc=0x1B (pcrel|sdata4), fde_count_enc=0x03 (udata4), table_enc=0x3B (datarel|sdata4)
        if (version != 1 || (ehFramePtrEnc & 0x0F) != 0x0B || fdeCountEnc != 0x03 || tableEnc != 0x3B)
            return false;

        uint fdeCount = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off + 8, 4));
        if (fdeCount == 0 || 12UL + (ulong)fdeCount * 8UL > (ulong)len)
            return false;

        // Binary-search the sorted (initial_loc, fde_ptr) table for the greatest function start <= targetVaddr.
        int tableStart = off + 12;
        int lo = 0;
        int hi = (int)fdeCount - 1;
        int best = -1;

        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int rel = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(tableStart + mid * 8, 4));
            ulong entryVaddr = unchecked(ehHdr.Vaddr + (ulong)(long)rel);

            if (entryVaddr <= targetVaddr)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (best < 0) return false;

        ulong EntryVaddr(int index)
        {
            int rel = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(tableStart + index * 8, 4));
            return unchecked(ehHdr.Vaddr + (ulong)(long)rel);
        }

        funcStart = EntryVaddr(best);
        // The table must be strictly increasing around the hit; duplicates or a
        // neighbouring entry on the wrong side mean the table cannot be trusted.
        if (best > 0 && EntryVaddr(best - 1) >= funcStart) return false;
        if (best + 1 < (int)fdeCount && EntryVaddr(best + 1) <= targetVaddr) return false;

        int fdeRel = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(tableStart + best * 8 + 4, 4));
        fdeVaddr = unchecked(ehHdr.Vaddr + (ulong)(long)fdeRel);
        return true;
    }

    /// <summary>
    /// Entry bytes at a candidate function start must not be padding/zero fill, and an
    /// unaligned start must begin with a recognizable prologue instruction. Aligned
    /// starts are accepted with any non-padding bytes because compiler prologues vary.
    /// </summary>
    private static bool IsPlausibleFunctionEntry(byte[] data, ElfSection textSec, ulong funcVaddr)
    {
        if (!textSec.ContainsRange(funcVaddr, 4)) return false;
        int off = (int)(textSec.FileOffset + (funcVaddr - textSec.Vaddr));
        byte b0 = data[off], b1 = data[off + 1], b2 = data[off + 2], b3 = data[off + 3];

        if (b0 is 0x00 or 0xCC or 0x90) return false; // zero fill / int3 / nop padding
        if (b0 == 0x0F && b1 == 0x1F) return false;   // multi-byte nop padding

        bool plausiblePrologue =
            b0 is 0x55 or 0x53 or 0x56 or 0x57                       // push rbp/rbx/rsi/rdi
            || (b0 == 0x41 && b1 is >= 0x54 and <= 0x57)             // push r12-r15
            || (b0 == 0x40 && b1 is 0x53 or 0x55 or 0x56 or 0x57)   // REX push
            || (b0 is 0x48 or 0x4C && b1 is 0x89 or 0x8B or 0x8D)    // mov/lea with REX.W
            || (b0 == 0x48 && b1 == 0x83 && b2 == 0xEC)             // sub rsp, imm8
            || (b0 == 0x48 && b1 == 0x81 && b2 == 0xEC)             // sub rsp, imm32
            || (b0 == 0xF3 && b1 == 0x0F && b2 == 0x1E && b3 == 0xFA); // endbr64

        return plausiblePrologue || (funcVaddr & 0xF) == 0;
    }

    /// <summary>
    /// Cross-checks an .eh_frame_hdr hit against the FDE it references: the FDE's
    /// initial_location must equal the table entry and [initial, initial+range) must
    /// contain the xref. Only the common CIE augmentation shape ("zR" with an FDE
    /// encoding byte) is decoded; anything else fails closed to the prologue scan.
    /// </summary>
    private static bool TryValidateFdeRange(
        byte[] data,
        ElfSection ehFrame,
        ElfSection ehHdr,
        ulong fdeVaddr,
        ulong funcStart,
        ulong xrefVaddr)
    {
        if (!ehFrame.ContainsRange(fdeVaddr, 8)) return false;
        int fdeOff = (int)(ehFrame.FileOffset + (fdeVaddr - ehFrame.Vaddr));

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(fdeOff, 4));
        if (length < 12 || length == 0xFFFFFFFF || !ehFrame.ContainsRange(fdeVaddr, 4UL + length))
            return false;
        uint ciePointer = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(fdeOff + 4, 4));
        if (ciePointer == 0 || ciePointer > fdeVaddr - ehFrame.Vaddr + 4)
            return false;
        ulong cieVaddr = fdeVaddr + 4 - ciePointer;
        if (!ehFrame.ContainsRange(cieVaddr, 8)) return false;
        int cieOff = (int)(ehFrame.FileOffset + (cieVaddr - ehFrame.Vaddr));

        uint cieLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(cieOff, 4));
        if (cieLength < 8 || cieLength == 0xFFFFFFFF || !ehFrame.ContainsRange(cieVaddr, 4UL + cieLength))
            return false;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(cieOff + 4, 4)) != 0)
            return false; // CIE_id must be 0 in .eh_frame
        byte cieVersion = data[cieOff + 8];
        if (cieVersion is not (1 or 3)) return false;

        // Augmentation string, then (for "z") code/data alignment + return register,
        // augmentation length, and per-character augmentation data. We only need the
        // 'R' FDE encoding byte; 'L' carries one byte, 'P' an encoding + encoded value.
        int pos = cieOff + 9;
        int cieEnd = cieOff + 4 + (int)cieLength;
        var augmentation = new List<byte>();
        while (pos < cieEnd && data[pos] != 0) augmentation.Add(data[pos++]);
        if (pos >= cieEnd) return false;
        pos++; // NUL terminator

        byte fdeEncoding = 0xFF; // DW_EH_PE_omit
        if (augmentation.Count > 0 && augmentation[0] == (byte)'z')
        {
            if (!TrySkipUleb128(data, ref pos, cieEnd)) return false; // code alignment
            if (!TrySkipUleb128(data, ref pos, cieEnd)) return false; // data alignment (sleb, same framing)
            if (cieVersion == 3)
            {
                if (!TrySkipUleb128(data, ref pos, cieEnd)) return false; // return register
            }
            else
            {
                if (pos >= cieEnd) return false;
                pos++; // return register (single byte in CIE v1)
            }
            if (!TryReadUleb128(data, ref pos, cieEnd, out ulong augLength)) return false;
            int augEnd = pos + (int)augLength;
            if (augLength > 64 || augEnd > cieEnd) return false;

            for (int i = 1; i < augmentation.Count; i++)
            {
                switch ((char)augmentation[i])
                {
                    case 'R':
                        if (pos >= augEnd) return false;
                        fdeEncoding = data[pos++];
                        break;
                    case 'L':
                        if (pos >= augEnd) return false;
                        pos++;
                        break;
                    case 'P':
                        if (pos >= augEnd) return false;
                        byte personalityEncoding = data[pos++];
                        if (!TrySkipEncodedValue(data, ref pos, augEnd, personalityEncoding)) return false;
                        break;
                    case 'B':
                    case 'G':
                        break;
                    default:
                        return false;
                }
            }
        }
        else if (augmentation.Count != 0)
        {
            return false;
        }

        // Indirect encodings (DW_EH_PE_indirect) would need a relocated pointer
        // dereference from the disk image; refuse them and use the prologue scan.
        if ((fdeEncoding & 0x80) != 0) return false;

        int fieldOff = fdeOff + 8;
        int fdeEnd = fdeOff + 4 + (int)length;
        if (!TryDecodeEncodedValue(data, ehFrame, ehHdr, ref fieldOff, fdeEnd, fdeEncoding, out ulong initialLocation))
            return false;
        if (initialLocation != funcStart)
            return false;

        // address_range uses the same format with no application base.
        byte rangeEncoding = (byte)(fdeEncoding & 0x0F);
        if (!TryDecodeEncodedValue(data, ehFrame, ehHdr, ref fieldOff, fdeEnd, rangeEncoding, out ulong range))
            return false;
        return range > 0 && xrefVaddr >= initialLocation && xrefVaddr - initialLocation < range;
    }

    private static bool TryReadUleb128(byte[] data, ref int pos, int end, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < end && shift < 64)
        {
            byte b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }

    private static bool TrySkipUleb128(byte[] data, ref int pos, int end)
        => TryReadUleb128(data, ref pos, end, out _);

    private static int EncodedValueSize(byte encoding) => (encoding & 0x0F) switch
    {
        0x02 or 0x0A => 2, // udata2 / sdata2
        0x03 or 0x0B => 4, // udata4 / sdata4
        0x04 or 0x0C => 8, // udata8 / sdata8
        _ => -1
    };

    private static bool TrySkipEncodedValue(byte[] data, ref int pos, int end, byte encoding)
    {
        int size = EncodedValueSize(encoding);
        if (size < 0 || pos + size > end) return false;
        pos += size;
        return true;
    }

    private static bool TryDecodeEncodedValue(
        byte[] data,
        ElfSection ehFrame,
        ElfSection ehHdr,
        ref int pos,
        int end,
        byte encoding,
        out ulong value)
    {
        value = 0;
        int size = EncodedValueSize(encoding);
        if (size < 0 || pos + size > end) return false;

        ulong fieldVaddr = ehFrame.Vaddr + (ulong)(pos - (int)ehFrame.FileOffset);
        long raw = (encoding & 0x0F) switch
        {
            0x02 => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos, 2)),
            0x0A => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(pos, 2)),
            0x03 => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4)),
            0x0B => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos, 4)),
            0x04 => unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(pos, 8))),
            0x0C => BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(pos, 8)),
            _ => 0
        };
        pos += size;

        value = (encoding & 0x70) switch
        {
            0x00 => unchecked((ulong)raw),                                  // absolute
            0x10 => unchecked(fieldVaddr + (ulong)raw),                     // pcrel
            0x30 => unchecked(ehHdr.Vaddr + (ulong)raw),                    // datarel (eh_frame_hdr base)
            _ => ulong.MaxValue                                             // unsupported base
        };
        return value != ulong.MaxValue;
    }

    // --- GameTraceManager Resolution (Caller Consensus) ---

    /// <summary>
    /// Resolves &amp;g_pGameTraceManager by scanning all .text call sites of TraceShape
    /// and taking strong consensus over RIP-relative .bss/.data globals loaded into rdi
    /// (the first argument register) within 64 bytes before each call. Two exact arg0
    /// forms count: <c>mov rdi, [rip + disp32]</c>, and the compiler idiom
    /// <c>lea rax, [rip + disp32]</c> followed by <c>mov rdi, [rax]</c> before the call
    /// (the only form present in the shipped verified libserver.so build, where the
    /// direct mov-rdi form never occurs at TraceShape call sites). There is
    /// deliberately no any-register fallback: a different global that callers happen to
    /// load frequently would win that vote and then be dereferenced as the trace
    /// manager, so weak evidence disables the tracer instead.
    /// </summary>
    private static ulong ResolveGlobalFromCallerConsensus(
        byte[] data,
        ulong traceShapeVaddr,
        ElfSection textSec,
        ElfSection dataSec,
        ElfSection bssSec,
        ILogger logger)
    {
        int textBase = (int)textSec.FileOffset;
        int textLen = (int)textSec.Size;

        var rdiCounts = new Dictionary<ulong, int>();
        var leaRaxCounts = new Dictionary<ulong, int>();
        int totalCallers = 0;
        int callersWithRdi = 0;
        int callersWithLeaRax = 0;

        bool IsGlobalData(ulong addr)
            => IsWritableGlobalSlot(dataSec, addr, 8) || IsWritableGlobalSlot(bssSec, addr, 8);

        for (int i = 0; i <= textLen - 5; i++)
        {
            if (data[textBase + i] != 0xE8) continue; // call rel32
            int rel32 = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(textBase + i + 1, 4));
            ulong callTarget = unchecked(textSec.Vaddr + (ulong)i + 5UL + (ulong)(long)rel32);
            if (callTarget != traceShapeVaddr) continue;

            totalCallers++;

            int winStart = Math.Max(0, i - 64);
            int winEnd = i - 7;
            var seenRdi = new HashSet<ulong>();
            var seenLeaRax = new HashSet<ulong>();

            for (int j = winStart; j <= winEnd; j++)
            {
                if (data[textBase + j] != 0x48)
                    continue;
                bool isMovRdi = data[textBase + j + 1] == 0x8B && data[textBase + j + 2] == 0x3D;
                bool isLeaRax = data[textBase + j + 1] == 0x8D && data[textBase + j + 2] == 0x05;
                if (!isMovRdi && !isLeaRax)
                    continue;

                int disp32 = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(textBase + j + 3, 4));
                ulong target = unchecked(textSec.Vaddr + (ulong)j + 7UL + (ulong)(long)disp32);
                if (!IsGlobalData(target) || (target & 7) != 0) continue;

                if (isMovRdi)
                {
                    // Exact arg0 load: `mov rdi, [rip + disp32]` (48 8B 3D).
                    if (seenRdi.Add(target))
                        rdiCounts[target] = rdiCounts.GetValueOrDefault(target) + 1;
                }
                else if (HasMovRdiFromRax(data, textBase, j + 7, i))
                {
                    // `lea rax, [rip + disp32]` (48 8D 05) whose result is dereferenced
                    // into rdi (`mov rdi, [rax]`, 48 8B 38) before the call: the same
                    // arg0 load, split by the compiler's instruction scheduling.
                    if (seenLeaRax.Add(target))
                        leaRaxCounts[target] = leaRaxCounts.GetValueOrDefault(target) + 1;
                }
            }

            if (seenRdi.Count > 0) callersWithRdi++;
            if (seenLeaRax.Count > 0) callersWithLeaRax++;
        }

        // Strict `mov rdi, [rip + disp32]` consensus: >= 5 callers, > 60% of the
        // rdi-loading callers, and at least twice the runner-up (see TryPickConsensus).
        if (TryPickConsensus(rdiCounts, callersWithRdi, minHits: 5, minRatio: 0.60, out ulong bestRdi, out int rdiHits))
        {
            logger.LogInformation(
                "[WCS2] ElfSymbolResolver: GameTraceManager resolved via mov-rdi caller consensus (+0x{Off:X}, {Hits}/{Total} rdi callers, {AllCallers} total TraceShape calls).",
                bestRdi, rdiHits, callersWithRdi, totalCallers);
            return bestRdi;
        }

        // Second strict tier, same thresholds: lea-rax + mov-rdi,[rax] consensus.
        if (TryPickConsensus(leaRaxCounts, callersWithLeaRax, minHits: 5, minRatio: 0.60, out ulong bestLea, out int leaHits))
        {
            logger.LogInformation(
                "[WCS2] ElfSymbolResolver: GameTraceManager resolved via lea-rax/mov-rdi caller consensus (+0x{Off:X}, {Hits}/{Total} lea-rax callers, {AllCallers} total TraceShape calls).",
                bestLea, leaHits, callersWithLeaRax, totalCallers);
            return bestLea;
        }

        logger.LogWarning(
            "[WCS2] ElfSymbolResolver: GameTraceManager caller consensus insufficient (totalCallers={All}, rdiCallers={Rdi}, leaRaxCallers={Lea}).",
            totalCallers, callersWithRdi, callersWithLeaRax);
        return 0;
    }

    private static bool HasMovRdiFromRax(byte[] data, int textBase, int fromOffset, int callOffset)
    {
        for (int k = fromOffset; k + 3 <= callOffset; k++)
        {
            if (data[textBase + k] == 0x48 && data[textBase + k + 1] == 0x8B && data[textBase + k + 2] == 0x38)
                return true;
        }
        return false;
    }

    private static bool TryPickConsensus(
        Dictionary<ulong, int> counts,
        int callerDenominator,
        int minHits,
        double minRatio,
        out ulong bestAddr,
        out int bestHits)
    {
        bestAddr = 0;
        bestHits = 0;
        if (counts.Count == 0 || callerDenominator < minHits) return false;

        int runnerUp = 0;
        foreach (var (addr, hits) in counts)
        {
            if (hits > bestHits)
            {
                runnerUp = bestHits;
                bestHits = hits;
                bestAddr = addr;
            }
            else if (hits > runnerUp)
            {
                runnerUp = hits;
            }
        }

        double ratio = (double)bestHits / callerDenominator;
        return bestHits >= minHits && ratio > minRatio && (runnerUp == 0 || bestHits >= runnerUp * 2);
    }
}
