using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

/// <summary>
/// Behavioural tests for <see cref="ElfSymbolResolver"/> driven by synthetic ELF64
/// fixtures built in-memory: section layout, RTTI/vtable shape, VProf string xref,
/// .eh_frame_hdr table, caller-consensus globals and byte-signature scanning are
/// all constructed byte-by-byte so happy paths, boundaries and corrupt-input
/// failure modes can be exercised without a real libserver.so.
/// </summary>
public sealed class ElfSymbolResolverTests : IDisposable
{
    private const ulong TextVaddr = 0x10000;
    private const ulong RodataVaddr = 0x20000;
    private const ulong EhVaddr = 0x28000;
    private const ulong EhFrameVaddr = 0x2C000;
    private const ulong DataRelRoVaddr = 0x30000;
    private const ulong RelaVaddr = 0x38000;
    private const ulong DataVaddr = 0x40000;
    private const ulong BssVaddr = 0x48000;

    private const string Vprof = "CTraceShape::TraceShape";
    private const string Rtti = "12CTraceFilter";

    private const int FuncOff = 0x1000;
    private const int LeaOff = 0x1100;
    private const ulong FuncVaddr = TextVaddr + FuncOff;
    private const ulong VprofVaddr = RodataVaddr + 0x10;
    private const ulong RttiNameVaddr = RodataVaddr + 0x40;
    private const ulong TypeinfoVaddr = DataRelRoVaddr + 0x100;
    private const ulong VtableVaddr = DataRelRoVaddr + 0x200;
    private const ulong MethodVaddr = TextVaddr + 0x500;
    private const ulong GlobalVaddr = BssVaddr + 0x10;

    private static readonly IntPtr DefaultBase = unchecked((IntPtr)0x7F00_0000_0000L);

    private readonly List<string> _tempFiles = new();

    public void Dispose()
    {
        foreach (string path in _tempFiles)
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));

        public bool Has(LogLevel level, string substring)
            => Entries.Any(e => e.Level == level && e.Message.Contains(substring, StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // Synthetic ELF64 builder
    // ------------------------------------------------------------------

    private sealed class Section
    {
        public required string Name { get; init; }
        public uint Type { get; set; } = 1; // SHT_PROGBITS
        public ulong Flags { get; set; }
        public ulong Vaddr { get; init; }
        public byte[] Data { get; set; } = Array.Empty<byte>();
        public ulong? SizeOverride { get; set; }
        public ulong Size => SizeOverride ?? (ulong)Data.Length;
    }

    private sealed record BuiltElf(
        byte[] Data,
        Dictionary<string, ElfSymbolResolver.ElfSection> Sections,
        int ShOff,
        Dictionary<string, int> SectionIndex);

    private sealed class SyntheticElf
    {
        public List<Section> Sections { get; } = new();
        public List<(uint Type, ulong Offset, ulong Vaddr, ulong MemSize, uint Flags)> Phdrs { get; } = new();

        public Section Add(string name, ulong vaddr, int size, uint type = 1)
        {
            // Realistic sh_flags per section name (SHF_WRITE=1, SHF_ALLOC=2, SHF_EXECINSTR=4).
            ulong flags = name switch
            {
                ".text" => 0x6,
                ".data" or ".bss" or ".data.rel.ro" => 0x3,
                _ => 0x2
            };
            var section = new Section { Name = name, Vaddr = vaddr, Type = type, Flags = flags, Data = new byte[size] };
            Sections.Add(section);
            return section;
        }

        public Section Find(string name) => Sections.Single(s => s.Name == name);
        public void Remove(string name) => Sections.RemoveAll(s => s.Name == name);

        public BuiltElf Build()
        {
            // Section-name string table.
            var shstr = new List<byte> { 0 };
            var nameOffsets = new Dictionary<string, uint>();
            foreach (string name in Sections.Select(s => s.Name).Append(".shstrtab"))
            {
                nameOffsets[name] = (uint)shstr.Count;
                shstr.AddRange(Encoding.ASCII.GetBytes(name));
                shstr.Add(0);
            }

            int phoff = 64;
            int cursor = phoff + Phdrs.Count * 56;
            var fileOffsets = new Dictionary<Section, int>();
            foreach (Section section in Sections)
            {
                cursor = Align(cursor, 8);
                fileOffsets[section] = cursor;
                if (section.Type != 8) // SHT_NOBITS occupies no file bytes
                    cursor += section.Data.Length;
            }

            cursor = Align(cursor, 8);
            int shstrOff = cursor;
            cursor += shstr.Count;
            cursor = Align(cursor, 8);
            int shoff = cursor;
            int shnum = Sections.Count + 2; // null section + .shstrtab
            var data = new byte[shoff + shnum * 64];

            // ELF header.
            data[0] = 0x7F; data[1] = (byte)'E'; data[2] = (byte)'L'; data[3] = (byte)'F';
            data[4] = 2; // ELFCLASS64
            data[5] = 1; // ELFDATA2LSB
            data[6] = 1; // EV_CURRENT
            W16(data, 16, 3);   // ET_DYN
            W16(data, 18, 62);  // EM_X86_64
            W32(data, 20, 1);
            W64(data, 32, (ulong)phoff);
            W64(data, 40, (ulong)shoff);
            W16(data, 52, 64);  // e_ehsize
            W16(data, 54, 56);  // e_phentsize
            W16(data, 56, (ushort)Phdrs.Count);
            W16(data, 58, 64);  // e_shentsize
            W16(data, 60, (ushort)shnum);
            W16(data, 62, (ushort)(shnum - 1)); // e_shstrndx

            for (int i = 0; i < Phdrs.Count; i++)
            {
                int off = phoff + i * 56;
                var (type, offset, vaddr, memSize, flags) = Phdrs[i];
                W32(data, off, type);
                W32(data, off + 4, flags);
                W64(data, off + 8, offset);
                W64(data, off + 16, vaddr);
                W64(data, off + 24, vaddr);
                W64(data, off + 32, memSize);
                W64(data, off + 40, memSize);
                W64(data, off + 48, 0x1000);
            }

            var sectionMap = new Dictionary<string, ElfSymbolResolver.ElfSection>(StringComparer.Ordinal);
            var sectionIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < Sections.Count; i++)
            {
                Section section = Sections[i];
                int fileOff = fileOffsets[section];
                if (section.Type != 8)
                    section.Data.CopyTo(data, fileOff);

                int hdr = shoff + (i + 1) * 64;
                W32(data, hdr, nameOffsets[section.Name]);
                W32(data, hdr + 4, section.Type);
                W64(data, hdr + 8, section.Flags);
                W64(data, hdr + 16, section.Vaddr);
                W64(data, hdr + 24, (ulong)fileOff);
                W64(data, hdr + 32, section.Size);
                W64(data, hdr + 48, 8); // sh_addralign

                sectionMap[section.Name] = new ElfSymbolResolver.ElfSection
                {
                    Name = section.Name,
                    Type = section.Type,
                    Flags = section.Flags,
                    Vaddr = section.Vaddr,
                    FileOffset = (ulong)fileOff,
                    Size = section.Size,
                };
                sectionIndex[section.Name] = i + 1;
            }

            shstr.CopyTo(data, shstrOff);
            int shstrHdr = shoff + (shnum - 1) * 64;
            W32(data, shstrHdr, nameOffsets[".shstrtab"]);
            W32(data, shstrHdr + 4, 3); // SHT_STRTAB
            W64(data, shstrHdr + 24, (ulong)shstrOff);
            W64(data, shstrHdr + 32, (ulong)shstr.Count);
            sectionIndex[".shstrtab"] = shnum - 1;

            return new BuiltElf(data, sectionMap, shoff, sectionIndex);
        }

        private static int Align(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);
    }

    // ------------------------------------------------------------------
    // Byte-level fixture helpers
    // ------------------------------------------------------------------

    private static void W16(byte[] buf, int off, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off, 2), v);
    private static void W32(byte[] buf, int off, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off, 4), v);
    private static void WI32(byte[] buf, int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off, 4), v);
    private static void W64(byte[] buf, int off, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(off, 8), v);

    private static void Place(byte[] buf, int off, params byte[] bytes) => bytes.CopyTo(buf, off);

    private static void PlaceString(byte[] buf, int off, string text)
    {
        Encoding.ASCII.GetBytes(text).CopyTo(buf, off);
        buf[off + text.Length] = 0;
    }

    private static void ClearString(byte[] buf, int off, string text) => Array.Clear(buf, off, text.Length + 1);

    /// <summary>REX.W + LEA reg, [rip+disp32] (7 bytes) targeting <paramref name="target"/>.</summary>
    private static void LeaRip(byte[] text, int off, byte modrm, ulong target, byte rex = 0x48)
    {
        text[off] = rex; text[off + 1] = 0x8D; text[off + 2] = modrm;
        WI32(text, off + 3, (int)((long)target - (long)(TextVaddr + (ulong)off + 7)));
    }

    /// <summary>REX.W + MOV reg, [rip+disp32] (7 bytes) targeting <paramref name="target"/>.</summary>
    private static void MovRip(byte[] text, int off, byte modrm, ulong target)
    {
        text[off] = 0x48; text[off + 1] = 0x8B; text[off + 2] = modrm;
        WI32(text, off + 3, (int)((long)target - (long)(TextVaddr + (ulong)off + 7)));
    }

    private static void CallRel(byte[] text, int off, ulong target)
    {
        text[off] = 0xE8;
        WI32(text, off + 1, (int)((long)target - (long)(TextVaddr + (ulong)off + 5)));
    }

    private enum CallerKind { RdiMov, RsiLea, RcxMov, RaxLeaDeref, RaxLeaOnly, None }

    private static void AddCaller(byte[] text, int callOff, ulong global, CallerKind kind = CallerKind.RdiMov,
        int instrBack = 16, ulong? callTarget = null)
    {
        int instrOff = callOff - instrBack;
        switch (kind)
        {
            case CallerKind.RdiMov: MovRip(text, instrOff, 0x3D, global); break; // mov rdi, [rip+disp]
            case CallerKind.RsiLea: LeaRip(text, instrOff, 0x35, global); break; // lea rsi, [rip+disp]
            case CallerKind.RcxMov: MovRip(text, instrOff, 0x0D, global); break; // mov rcx, [rip+disp]
            case CallerKind.RaxLeaDeref: // lea rax, [rip+disp]; mov rdi, [rax]
                LeaRip(text, instrOff, 0x05, global);
                Place(text, instrOff + 7, 0x48, 0x8B, 0x38);
                break;
            case CallerKind.RaxLeaOnly: LeaRip(text, instrOff, 0x05, global); break; // lea rax, [rip+disp]
            case CallerKind.None: break;
        }
        CallRel(text, callOff, callTarget ?? FuncVaddr);
    }

    private static void AddCallers(byte[] text, int count, ulong global, CallerKind kind = CallerKind.RdiMov,
        int startCallOff = 0x2000, int instrBack = 16, ulong? callTarget = null)
    {
        for (int i = 0; i < count; i++)
            AddCaller(text, startCallOff + i * 0x100, global, kind, instrBack, callTarget);
    }

    /// <summary>
    /// Writes a .eh_frame_hdr table plus matching .eh_frame CIE/FDEs (augmentation
    /// "zR", FDE encoding pcrel|sdata4). Each FDE range extends to the next function
    /// (or 0x2000 for the last) unless explicit ranges are given.
    /// </summary>
    private static void WriteEhFrameHdr(SyntheticElf elf, params ulong[] funcVaddrs)
        => WriteEhFrameHdr(elf, funcVaddrs.Select((func, i) =>
            (func, i + 1 < funcVaddrs.Length && funcVaddrs[i + 1] > func
                ? funcVaddrs[i + 1] - func
                : 0x2000UL)).ToArray());

    private static void WriteEhFrameHdr(SyntheticElf elf, params (ulong Func, ulong Range)[] entries)
    {
        byte[] eh = elf.Find(".eh_frame_hdr").Data;
        Array.Clear(eh);
        eh[0] = 1;    // version
        eh[1] = 0x1B; // eh_frame_ptr_enc: pcrel|sdata4
        eh[2] = 0x03; // fde_count_enc: udata4
        eh[3] = 0x3B; // table_enc: datarel|sdata4
        WI32(eh, 4, (int)((long)EhFrameVaddr - (long)(EhVaddr + 4))); // eh_frame_ptr
        W32(eh, 8, (uint)entries.Length);

        byte[] frame = elf.Find(".eh_frame").Data;
        Array.Clear(frame);
        // CIE: length, id=0, version=1, "zR\0", code_align=1, data_align=-8 (0x78),
        // return_reg=16, aug_len=1, FDE encoding 0x1B, padding. Total 20 bytes.
        W32(frame, 0, 16);
        W32(frame, 4, 0);
        frame[8] = 1;
        frame[9] = (byte)'z'; frame[10] = (byte)'R'; frame[11] = 0;
        frame[12] = 1; frame[13] = 0x78; frame[14] = 16; frame[15] = 1; frame[16] = 0x1B;

        for (int i = 0; i < entries.Length; i++)
        {
            int fdeOff = 20 + i * 20;
            ulong fdeVaddr = EhFrameVaddr + (ulong)fdeOff;
            WI32(eh, 12 + i * 8, (int)((long)entries[i].Func - (long)EhVaddr)); // initial_loc, datarel
            WI32(eh, 16 + i * 8, (int)((long)fdeVaddr - (long)EhVaddr));       // fde_ptr, datarel

            W32(frame, fdeOff, 16);                                  // length
            W32(frame, fdeOff + 4, (uint)(fdeOff + 4));              // CIE_pointer back to CIE at 0
            WI32(frame, fdeOff + 8, (int)((long)entries[i].Func - (long)(fdeVaddr + 8))); // initial_location, pcrel
            W32(frame, fdeOff + 12, (uint)entries[i].Range);         // address_range
            frame[fdeOff + 16] = 0;                                  // augmentation length
        }
    }

    private static void WriteRela(Section rela, params (ulong Slot, uint Type, ulong Addend)[] entries)
    {
        Array.Clear(rela.Data);
        for (int i = 0; i < entries.Length; i++)
        {
            int off = i * 24;
            W64(rela.Data, off, entries[i].Slot);
            W64(rela.Data, off + 8, entries[i].Type); // r_info: sym=0, type in low bits
            W64(rela.Data, off + 16, entries[i].Addend);
        }
    }

    private static (ulong, uint, ulong)[] StandardRelaEntries() => new[]
    {
        (VtableVaddr, 8u, 0UL),                    // offset-to-top slot, addend 0
        (TypeinfoVaddr + 8, 8u, RttiNameVaddr),   // typeinfo -> name
        (VtableVaddr + 8, 8u, TypeinfoVaddr),     // vtable -> typeinfo
        (VtableVaddr + 16, 8u, MethodVaddr),      // vtable -> first method
        (DataRelRoVaddr + 0x300, 1u, RttiNameVaddr), // decoy: wrong reloc type
        (0x90000UL, 8u, RttiNameVaddr),            // decoy: slot outside .data.rel.ro
        (DataRelRoVaddr + 0x308, 8u, 0x1234UL),    // decoy: unrelated addend
    };

    /// <summary>
    /// Standard module where all three symbols resolve: TraceShape via VProf xref,
    /// GameTraceManager via 6 mov-rdi callers, CTraceFilter vtable via RTTI
    /// (raw pointers, or .rela.dyn when <paramref name="rela"/> is set).
    /// </summary>
    private static SyntheticElf CreateStandard(bool eh = true, bool rela = false, int callers = 6)
    {
        var elf = new SyntheticElf();
        elf.Phdrs.Add((1, 0, 0, 0x50000, 7));            // PT_LOAD covering everything (RWX for the fixture)
        elf.Phdrs.Add((1, 0x1000, 0x30000, 0x20000, 6)); // second PT_LOAD (RW)
        elf.Phdrs.Add((0x6474E551, 0, 0, 0x1000, 6));    // PT_GNU_STACK decoy

        Section text = elf.Add(".text", TextVaddr, 0x8000);
        Section rodata = elf.Add(".rodata", RodataVaddr, 0x1000);
        Section? ehSec = eh ? elf.Add(".eh_frame_hdr", EhVaddr, 0x1000) : null;
        if (eh) elf.Add(".eh_frame", EhFrameVaddr, 0x1000);
        Section dataRelRo = elf.Add(".data.rel.ro", DataRelRoVaddr, 0x1000);
        Section? relaSec = rela ? elf.Add(".rela.dyn", RelaVaddr, 0x1000, type: 4) : null;
        elf.Add(".data", DataVaddr, 0x1000);
        Section bss = elf.Add(".bss", BssVaddr, 0, type: 8);
        bss.SizeOverride = 0x1000;

        PlaceString(rodata.Data, 0x10, Vprof);
        PlaceString(rodata.Data, 0x40, Rtti);

        // TraceShape: int3 padding, push rbp; mov rbp, rsp; ... LEA of VProf string.
        text.Data[FuncOff - 1] = 0xCC;
        Place(text.Data, FuncOff, 0x55, 0x48, 0x89, 0xE5);
        LeaRip(text.Data, LeaOff, 0x05, VprofVaddr); // lea rax, [rip+disp]

        AddCallers(text.Data, callers, GlobalVaddr);

        // typeinfo at +0x100: [vtable-for-typeinfo][name ptr]; vtable at +0x200:
        // [offset-to-top=0][typeinfo ptr][first method in .text].
        W64(dataRelRo.Data, 0x100, DataRelRoVaddr + 0x80);
        W64(dataRelRo.Data, 0x108, RttiNameVaddr);
        W64(dataRelRo.Data, 0x200, 0);
        W64(dataRelRo.Data, 0x208, TypeinfoVaddr);
        W64(dataRelRo.Data, 0x210, MethodVaddr);

        if (ehSec != null)
            WriteEhFrameHdr(elf, TextVaddr + 0x800, FuncVaddr, TextVaddr + 0x1800);

        if (relaSec != null)
        {
            // With relocations the on-disk slots are zero; targets live in addends.
            W64(dataRelRo.Data, 0x108, 0);
            W64(dataRelRo.Data, 0x208, 0);
            W64(dataRelRo.Data, 0x210, 0);
            WriteRela(relaSec, StandardRelaEntries());
        }

        return elf;
    }

    private static ElfLoadedModule Module(BuiltElf built, IntPtr? runtimeBase = null, ElfModuleBounds? bounds = null)
    {
        IntPtr baseAddr = runtimeBase ?? DefaultBase;
        bounds ??= new ElfModuleBounds
        {
            RuntimeBase = baseAddr,
            LoadRanges = new[] { new ElfAddressRange(unchecked((ulong)DefaultBase.ToInt64()), unchecked((ulong)DefaultBase.ToInt64()) + 0x100000, 7) },
        };
        return new ElfLoadedModule(built.Data, baseAddr, bounds, built.Sections);
    }

    private static ElfResolvedSymbols Resolve(SyntheticElf elf, string vprof = Vprof, string rtti = Rtti,
        CapturingLogger? logger = null)
        => Module(elf.Build()).ResolveDynamic(vprof, rtti, logger ?? new CapturingLogger());

    private string WriteTemp(byte[] data)
    {
        string path = Path.Combine(Path.GetTempPath(), "wcs2-elf-" + Guid.NewGuid().ToString("N") + ".so");
        File.WriteAllBytes(path, data);
        _tempFiles.Add(path);
        return path;
    }

    // ------------------------------------------------------------------
    // Address ranges / bounds / resolved-symbol arithmetic
    // ------------------------------------------------------------------

    [Theory]
    [InlineData(0x1000, 0x2000, 0x1000, true)]   // start inclusive
    [InlineData(0x1000, 0x2000, 0x1FFF, true)]
    [InlineData(0x1000, 0x2000, 0x2000, false)]  // end exclusive
    [InlineData(0x1000, 0x2000, 0x0FFF, false)]
    [InlineData(0x1000, 0x1000, 0x1000, false)]  // empty range
    [InlineData(0x2000, 0x1000, 0x1800, false)]  // inverted range
    public void AddressRange_Contains_IsHalfOpen(ulong start, ulong end, ulong addr, bool expected)
        => Assert.Equal(expected, new ElfAddressRange(start, end).Contains(addr));

    [Fact]
    public void ModuleBounds_ContainsAddress_ChecksEveryRangeAndRejectsZero()
    {
        var bounds = new ElfModuleBounds
        {
            RuntimeBase = DefaultBase,
            LoadRanges = new[]
            {
                new ElfAddressRange(0x10000, 0x20000),
                new ElfAddressRange(0x30000, 0x38000),
            },
        };
        Assert.True(bounds.HasBounds);
        Assert.True(bounds.ContainsAddress((IntPtr)0x10000));
        Assert.True(bounds.ContainsAddress((IntPtr)0x37FFF));
        Assert.False(bounds.ContainsAddress((IntPtr)0x20000)); // gap between ranges
        Assert.False(bounds.ContainsAddress((IntPtr)0x38000));
        Assert.False(bounds.ContainsAddress(IntPtr.Zero));

        Assert.False(ElfModuleBounds.Empty.HasBounds);
        Assert.False(ElfModuleBounds.Empty.ContainsAddress((IntPtr)0x10000));
    }

    [Fact]
    public void ModuleBounds_ContainsAddress_HandlesHighBitAddressesAsUnsigned()
    {
        var bounds = new ElfModuleBounds
        {
            LoadRanges = new[] { new ElfAddressRange(0xFFFF_8000_0000_0000, 0xFFFF_8000_0010_0000) },
        };
        Assert.True(bounds.ContainsAddress(unchecked((IntPtr)(long)0xFFFF_8000_0008_0000)));
        Assert.False(bounds.ContainsAddress(unchecked((IntPtr)(long)0xFFFF_8000_0010_0000)));
    }

    [Fact]
    public void ResolvedSymbols_Addresses_AddBaseOnlyWhenBothPartsPresent()
    {
        var resolved = new ElfResolvedSymbols
        {
            RuntimeBase = DefaultBase,
            TraceShapeOffset = 0x11000,
            GameTraceManagerOffset = 0,
            TraceFilterVtableOffset = 0x30210,
        };
        Assert.Equal((IntPtr)(DefaultBase.ToInt64() + 0x11000), resolved.TraceShapeAddress);
        Assert.Equal(IntPtr.Zero, resolved.GameTraceManagerAddress); // offset unresolved
        Assert.Equal((IntPtr)(DefaultBase.ToInt64() + 0x30210), resolved.TraceFilterVtableAddress);

        var noBase = new ElfResolvedSymbols { RuntimeBase = IntPtr.Zero, TraceShapeOffset = 0x11000 };
        Assert.Equal(IntPtr.Zero, noBase.TraceShapeAddress);
    }

    // ------------------------------------------------------------------
    // Full dynamic resolution (happy paths)
    // ------------------------------------------------------------------

    [Fact]
    public void ResolveDynamic_RawPointers_ResolvesAllThreeSymbols()
    {
        var logger = new CapturingLogger();
        BuiltElf built = CreateStandard().Build();
        var bounds = new ElfModuleBounds { RuntimeBase = DefaultBase, LoadRanges = new[] { new ElfAddressRange(1, 2) } };
        ElfLoadedModule module = Module(built, bounds: bounds);

        ElfResolvedSymbols result = module.ResolveDynamic(Vprof, Rtti, logger);

        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(GlobalVaddr, result.GameTraceManagerOffset);
        Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
        Assert.Equal(DefaultBase, result.RuntimeBase);
        Assert.Same(bounds, result.ModuleBounds);
        Assert.Equal(DefaultBase, module.RuntimeBase);
        Assert.Same(bounds, module.Bounds);
        Assert.True(logger.Has(LogLevel.Information, "mov-rdi caller consensus"));
    }

    [Fact]
    public void ResolveDynamic_RelaRelocations_ResolvesAllThreeSymbols()
    {
        ElfResolvedSymbols result = Resolve(CreateStandard(rela: true));
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(GlobalVaddr, result.GameTraceManagerOffset);
        Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void ResolveDynamic_WithoutEhFrameHdr_FallsBackToPrologueScan()
    {
        ElfResolvedSymbols result = Resolve(CreateStandard(eh: false));
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(GlobalVaddr, result.GameTraceManagerOffset);
    }

    [Theory]
    [InlineData("", Rtti)]
    [InlineData("   ", Rtti)]
    [InlineData(Vprof, "")]
    [InlineData(Vprof, "  ")]
    public void ResolveDynamic_BlankNames_SkipOnlyThatSymbol(string vprof, string rtti)
    {
        ElfResolvedSymbols result = Resolve(CreateStandard(), vprof, rtti);
        if (string.IsNullOrWhiteSpace(vprof))
        {
            Assert.Equal(0UL, result.TraceShapeOffset);
            Assert.Equal(0UL, result.GameTraceManagerOffset); // consensus needs TraceShape
            Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
        }
        else
        {
            Assert.Equal(0UL, result.TraceFilterVtableOffset);
            Assert.Equal(FuncVaddr, result.TraceShapeOffset);
            Assert.Equal(GlobalVaddr, result.GameTraceManagerOffset);
        }
    }

    [Fact]
    public void ResolveDynamic_MissingTextSection_ResolvesNothing()
    {
        SyntheticElf elf = CreateStandard();
        elf.Remove(".text");
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void ResolveDynamic_MissingRodata_ResolvesNothing()
    {
        SyntheticElf elf = CreateStandard();
        elf.Remove(".rodata");
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void ResolveDynamic_MissingDataRelRo_OnlyVtableFails()
    {
        SyntheticElf elf = CreateStandard();
        elf.Remove(".data.rel.ro");
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(GlobalVaddr, result.GameTraceManagerOffset);
    }

    // ------------------------------------------------------------------
    // RTTI vtable resolution
    // ------------------------------------------------------------------

    [Fact]
    public void Rtti_NameMissing_ReturnsZeroAndWarns()
    {
        SyntheticElf elf = CreateStandard();
        ClearString(elf.Find(".rodata").Data, 0x40, Rtti);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "matched 0 times"));
    }

    [Fact]
    public void Rtti_NameDuplicatedAcrossRodataSections_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        Section extra = elf.Add(".rodata.str1.8", RodataVaddr + 0x1000, 0x100);
        PlaceString(extra.Data, 0, Rtti);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "matched 2 times"));
    }

    [Fact]
    public void Rtti_NameOnlyAsSuffixOfLongerString_DoesNotMatch()
    {
        SyntheticElf elf = CreateStandard();
        elf.Find(".rodata").Data[0x3F] = (byte)'X'; // "...X12CTraceFilter" is a different string
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_NoTypeinfoPointer_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        W64(elf.Find(".data.rel.ro").Data, 0x108, 0);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "0 typeinfo candidates"));
    }

    [Fact]
    public void Rtti_TwoTypeinfoCandidates_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        W64(elf.Find(".data.rel.ro").Data, 0x188, RttiNameVaddr); // second typeinfo at +0x180
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "2 typeinfo candidates"));
    }

    [Fact]
    public void Rtti_TypeinfoAtSectionStart_Resolves()
    {
        SyntheticElf elf = CreateStandard();
        byte[] drr = elf.Find(".data.rel.ro").Data;
        W64(drr, 0x108, 0);
        W64(drr, 0x208, 0);
        W64(drr, 0x000, DataRelRoVaddr + 0x80); // typeinfo at section start
        W64(drr, 0x008, RttiNameVaddr);
        W64(drr, 0x208, DataRelRoVaddr);        // vtable points at it
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_NoVtablePointsAtTypeinfo_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        W64(elf.Find(".data.rel.ro").Data, 0x208, 0);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "0 primary vtables"));
    }

    [Fact]
    public void Rtti_NonZeroOffsetToTop_IsNotPrimaryVtable_ValidSecondOneWins()
    {
        SyntheticElf elf = CreateStandard();
        byte[] drr = elf.Find(".data.rel.ro").Data;
        W64(drr, 0x200, unchecked((ulong)-16)); // secondary vtable: offset-to-top != 0
        W64(drr, 0x280, 0);
        W64(drr, 0x288, TypeinfoVaddr);
        W64(drr, 0x290, MethodVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(DataRelRoVaddr + 0x290, result.TraceFilterVtableOffset);
    }

    [Theory]
    [InlineData(0UL)]              // null first method
    [InlineData(RodataVaddr)]      // first method outside .text
    [InlineData(TextVaddr - 8)]    // just below .text
    public void Rtti_FirstMethodOutsideText_ReturnsZero(ulong firstMethod)
    {
        SyntheticElf elf = CreateStandard();
        W64(elf.Find(".data.rel.ro").Data, 0x210, firstMethod);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_TwoValidVtables_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        byte[] drr = elf.Find(".data.rel.ro").Data;
        W64(drr, 0x280, 0);
        W64(drr, 0x288, TypeinfoVaddr);
        W64(drr, 0x290, MethodVaddr);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "2 primary vtables"));
    }

    [Fact]
    public void Rtti_VtableTruncatedAtSectionEnd_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        byte[] drr = elf.Find(".data.rel.ro").Data;
        W64(drr, 0x208, 0);
        W64(drr, 0xFF8, TypeinfoVaddr); // vtable would need 24 bytes past the section end
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelaWrongRelocTypeOnly_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard(rela: true);
        WriteRela(elf.Find(".rela.dyn"),
            (TypeinfoVaddr + 8, 1u, RttiNameVaddr),   // R_X86_64_64, not RELATIVE
            (VtableVaddr + 8, 1u, TypeinfoVaddr),
            (VtableVaddr + 16, 1u, MethodVaddr));
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelaSectionWithWrongType_IsIgnored()
    {
        SyntheticElf elf = CreateStandard(rela: true);
        elf.Find(".rela.dyn").Type = 1; // SHT_PROGBITS instead of SHT_RELA
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelaSectionSmallerThanOneEntry_IsIgnored()
    {
        SyntheticElf elf = CreateStandard(rela: true);
        elf.Find(".rela.dyn").Data = new byte[16];
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelaUnalignedVtableSlot_IsRejected()
    {
        SyntheticElf elf = CreateStandard(rela: true);
        WriteRela(elf.Find(".rela.dyn"),
            (TypeinfoVaddr + 8, 8u, RttiNameVaddr),
            (VtableVaddr + 9, 8u, TypeinfoVaddr), // unaligned RTTI slot
            (VtableVaddr + 16, 8u, MethodVaddr));
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelaUnalignedTypeinfoSlot_IsRejected()
    {
        SyntheticElf elf = CreateStandard(rela: true);
        WriteRela(elf.Find(".rela.dyn"),
            (TypeinfoVaddr + 9, 8u, RttiNameVaddr), // unaligned name slot
            (VtableVaddr + 8, 8u, TypeinfoVaddr),
            (VtableVaddr + 16, 8u, MethodVaddr));
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceFilterVtableOffset);
    }

    [Fact]
    public void Rtti_RelocTypeinfoWithRawVtable_Resolves()
    {
        // Mixed layout: typeinfo name pointer only via relocation, vtable stored raw.
        SyntheticElf elf = CreateStandard(rela: true);
        byte[] drr = elf.Find(".data.rel.ro").Data;
        W64(drr, 0x208, TypeinfoVaddr);
        W64(drr, 0x210, MethodVaddr);
        WriteRela(elf.Find(".rela.dyn"), (TypeinfoVaddr + 8, 8u, RttiNameVaddr));
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
    }

    // ------------------------------------------------------------------
    // TraceShape via VProf string xref
    // ------------------------------------------------------------------

    [Fact]
    public void Xref_StringMissing_ReturnsZeroAndSkipsConsensus()
    {
        SyntheticElf elf = CreateStandard();
        ClearString(elf.Find(".rodata").Data, 0x10, Vprof);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
        Assert.Equal(VtableVaddr + 0x10, result.TraceFilterVtableOffset);
        Assert.True(logger.Has(LogLevel.Warning, "VProf string"));
    }

    [Fact]
    public void Xref_StringDuplicated_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        PlaceString(elf.Find(".rodata").Data, 0x100, Vprof);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.True(logger.Has(LogLevel.Warning, "matched 2 times"));
    }

    [Fact]
    public void Xref_StringInRodataStrSection_Resolves()
    {
        SyntheticElf elf = CreateStandard();
        ClearString(elf.Find(".rodata").Data, 0x10, Vprof);
        Section extra = elf.Add(".rodata.str1.1", RodataVaddr + 0x1000, 0x100);
        PlaceString(extra.Data, 0x20, Vprof);
        LeaRip(elf.Find(".text").Data, LeaOff, 0x05, RodataVaddr + 0x1020);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void Xref_StringInNonRodataSection_IsIgnored()
    {
        SyntheticElf elf = CreateStandard();
        ClearString(elf.Find(".rodata").Data, 0x10, Vprof);
        PlaceString(elf.Find(".data").Data, 0x20, Vprof);
        LeaRip(elf.Find(".text").Data, LeaOff, 0x05, DataVaddr + 0x20);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
    }

    [Fact]
    public void Xref_StringAtSectionStart_Resolves()
    {
        SyntheticElf elf = CreateStandard();
        byte[] rodata = elf.Find(".rodata").Data;
        ClearString(rodata, 0x10, Vprof);
        PlaceString(rodata, 0, Vprof); // absIdx == 0 counts as a boundary
        LeaRip(elf.Find(".text").Data, LeaOff, 0x05, RodataVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void Xref_SuffixOnlyString_DoesNotMatch()
    {
        SyntheticElf elf = CreateStandard();
        elf.Find(".rodata").Data[0x0F] = (byte)'X';
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
    }

    [Fact]
    public void Xref_NoLeaReference_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        LeaRip(elf.Find(".text").Data, LeaOff, 0x05, RodataVaddr + 0x800); // points elsewhere
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.True(logger.Has(LogLevel.Warning, "0 .text LEA xrefs"));
    }

    [Fact]
    public void Xref_TwoLeaReferences_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard();
        LeaRip(elf.Find(".text").Data, 0x1200, 0x05, VprofVaddr);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.True(logger.Has(LogLevel.Warning, "2 .text LEA xrefs"));
    }

    [Theory]
    [InlineData(0x4C, 0x8D, 0x05, true)]   // REX.W+R lea rax
    [InlineData(0x48, 0x8D, 0x3D, true)]   // lea rdi, [rip+disp]
    [InlineData(0x49, 0x8D, 0x05, false)]  // REX.W+B is not scanned
    [InlineData(0x48, 0x8B, 0x05, false)]  // mov instead of lea
    [InlineData(0x48, 0x8D, 0xC5, false)]  // ModRM mod=3, not RIP-relative
    public void Xref_LeaEncodingVariants(byte rex, byte opcode, byte modrm, bool resolves)
    {
        SyntheticElf elf = CreateStandard();
        byte[] text = elf.Find(".text").Data;
        LeaRip(text, LeaOff, modrm, VprofVaddr, rex);
        text[LeaOff + 1] = opcode;
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(resolves ? FuncVaddr : 0UL, result.TraceShapeOffset);
    }

    // ------------------------------------------------------------------
    // .eh_frame_hdr function-start lookup (prologue broken so only the
    // unwind table can produce a result, unless stated otherwise)
    // ------------------------------------------------------------------

    private static SyntheticElf StandardWithBrokenPrologue()
    {
        SyntheticElf elf = CreateStandard();
        elf.Find(".text").Data[FuncOff - 1] = 0x41; // remove int3 padding
        return elf;
    }

    [Fact]
    public void EhFrame_MissingUnwindSections_FallsBackToPrologueScan()
    {
        // No .eh_frame_hdr/.eh_frame at all (stripped unwind metadata): the
        // documented fallback is the prologue scan, not a guessed start.
        SyntheticElf elf = CreateStandard(eh: false);
        Assert.Equal(FuncVaddr, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_MissingUnwindSectionsAndBrokenPrologue_ResolvesNothing()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        elf.Find(".text").Data[FuncOff - 1] = 0x41; // remove int3 padding
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_IncompleteFrameSection_FdeVerificationFailsClosed()
    {
        // .eh_frame_hdr table present but .eh_frame zeroed (incomplete unwind
        // metadata): FDE verification cannot succeed, so with the prologue
        // fallback also unavailable nothing resolves instead of trusting the
        // unverified table entry.
        SyntheticElf elf = StandardWithBrokenPrologue();
        Array.Clear(elf.Find(".eh_frame").Data);
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_ValidTable_ResolvesDespiteBrokenPrologue()
    {
        ElfResolvedSymbols result = Resolve(StandardWithBrokenPrologue());
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Theory]
    [InlineData(0, 2)]    // version != 1
    [InlineData(1, 0x00)] // eh_frame_ptr_enc format != sdata4
    [InlineData(2, 0x04)] // fde_count_enc != udata4
    [InlineData(3, 0x00)] // table_enc != datarel|sdata4
    public void EhFrame_BadHeaderEncoding_ReturnsZero(int byteIndex, byte value)
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        elf.Find(".eh_frame_hdr").Data[byteIndex] = value;
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
    }

    [Theory]
    [InlineData(0u)]       // no FDEs
    [InlineData(0x1000u)]  // table larger than the section
    public void EhFrame_ImplausibleFdeCount_ReturnsZero(uint fdeCount)
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        W32(elf.Find(".eh_frame_hdr").Data, 8, fdeCount);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_SectionTooSmall_FallsBackToPrologue()
    {
        SyntheticElf elf = CreateStandard();
        elf.Find(".eh_frame_hdr").Data = new byte[8];
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset); // via prologue scan
    }

    [Fact]
    public void EhFrame_BinarySearch_PicksGreatestStartNotAfterXref()
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        Place(elf.Find(".text").Data, 0x1080, 0x55, 0x48, 0x89, 0xE5); // plausible entry
        WriteEhFrameHdr(elf,
            TextVaddr, TextVaddr + 0x800, FuncVaddr, TextVaddr + 0x1080, TextVaddr + 0x1800, TextVaddr + 0x4000);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(TextVaddr + 0x1080, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_EntryExactlyAtXref_IsAccepted()
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        WriteEhFrameHdr(elf, TextVaddr + LeaOff);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(TextVaddr + LeaOff, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_XrefBeforeFirstEntry_FallsBackToPrologue()
    {
        SyntheticElf elf = CreateStandard();
        WriteEhFrameHdr(elf, TextVaddr + 0x1800, TextVaddr + 0x2000);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_FunctionStartOutsideText_FallsBackToPrologue()
    {
        SyntheticElf elf = CreateStandard();
        WriteEhFrameHdr(elf, TextVaddr - 0x1000);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_FunctionStartTooFarBeforeXref_FallsBackToPrologue()
    {
        SyntheticElf elf = CreateStandard();
        // Only entry is .text start: 0x1100 bytes before the xref (> 4096 limit).
        WriteEhFrameHdr(elf, TextVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_XrefExactly4096AfterStart_IsAccepted()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, LeaOff, 7);
        LeaRip(text, FuncOff + 4096, 0x05, VprofVaddr);
        WriteEhFrameHdr(elf, FuncVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_Xref4097AfterStart_IsRejected()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, LeaOff, 7);
        LeaRip(text, FuncOff + 4097, 0x05, VprofVaddr);
        WriteEhFrameHdr(elf, FuncVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(0UL, result.TraceShapeOffset); // prologue is also out of fallback range
    }

    // ------------------------------------------------------------------
    // Prologue-scan fallback (no .eh_frame_hdr)
    // ------------------------------------------------------------------

    [Fact]
    public void Prologue_NopPadding_Resolves()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        elf.Find(".text").Data[FuncOff - 1] = 0x90;
        Assert.Equal(FuncVaddr, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_AtTextStart_Resolves()
    {
        SyntheticElf elf = CreateStandard(eh: false, callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff - 1, 5);
        Array.Clear(text, LeaOff, 7);
        Place(text, 0, 0x55, 0x48, 0x89, 0xE5);
        LeaRip(text, 0x100, 0x05, VprofVaddr);
        Assert.Equal(TextVaddr, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_UnalignedPushRbp_IsRejected()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff - 1, 5);
        text[FuncOff] = 0xCC;
        Place(text, FuncOff + 1, 0x55, 0x48, 0x89, 0xE5); // 16-byte alignment violated
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_WithoutPadding_IsRejected()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        elf.Find(".text").Data[FuncOff - 1] = 0x41;
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.TraceShapeOffset);
        Assert.True(logger.Has(LogLevel.Warning, "could not determine enclosing function start"));
    }

    [Fact]
    public void Prologue_FrameSetupTooFarFromEntry_IsRejected()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff + 1, 3);
        Place(text, FuncOff + 20, 0x48, 0x89, 0xE5); // beyond the 16-byte check window
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_FrameSetupAtWindowEdge_Resolves()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff + 1, 3);
        Place(text, FuncOff + 16, 0x48, 0x89, 0xE5);
        Assert.Equal(FuncVaddr, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_XrefExactly2048AfterEntry_Resolves()
    {
        SyntheticElf elf = CreateStandard(eh: false, callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, LeaOff, 7);
        LeaRip(text, FuncOff + 2048, 0x05, VprofVaddr);
        Assert.Equal(FuncVaddr, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_Xref2049AfterEntry_IsOutOfRange()
    {
        SyntheticElf elf = CreateStandard(eh: false, callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, LeaOff, 7);
        LeaRip(text, FuncOff + 2049, 0x05, VprofVaddr);
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void Prologue_NearerDecoyWithoutFrameSetup_IsSkipped()
    {
        SyntheticElf elf = CreateStandard(eh: false);
        byte[] text = elf.Find(".text").Data;
        text[0x107F] = 0xCC;
        text[0x1080] = 0x55; // aligned + padded, but no mov rbp, rsp follows
        Assert.Equal(FuncVaddr, Resolve(elf).TraceShapeOffset);
    }

    // ------------------------------------------------------------------
    // GameTraceManager caller consensus
    // ------------------------------------------------------------------

    [Fact]
    public void Consensus_ExactlyFiveRdiCallers_Resolves()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 5, GlobalVaddr);
        Assert.Equal(GlobalVaddr, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_FourRdiCallers_IsInsufficient()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 4, GlobalVaddr);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
        Assert.True(logger.Has(LogLevel.Warning, "caller consensus insufficient"));
    }

    [Fact]
    public void Consensus_NoCallers_ReturnsZero()
    {
        ElfResolvedSymbols result = Resolve(CreateStandard(callers: 0));
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
    }

    [Theory]
    [InlineData((int)CallerKind.RsiLea)]
    [InlineData((int)CallerKind.RcxMov)]
    public void Consensus_NonRdiLoads_DoNotResolve(int kindValue)
    {
        // The any-register fallback was removed: a global loaded into rsi/rcx before
        // TraceShape calls is not evidence it is the trace manager (arg0 = rdi), and
        // dereferencing a wrong-but-popular global would crash natively.
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, (CallerKind)kindValue);
        var logger = new CapturingLogger();
        ElfResolvedSymbols result = Resolve(elf, logger: logger);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
        Assert.True(logger.Has(LogLevel.Warning, "caller consensus insufficient"));
    }

    [Fact]
    public void Consensus_LeaRaxDerefCallers_Resolve()
    {
        // The shipped verified libserver.so never loads arg0 with a direct
        // mov rdi,[rip+...] at TraceShape call sites; it uses
        // lea rax,&g_pGameTraceManager ... mov rdi,[rax]. That exact idiom
        // must resolve under the same strict consensus thresholds.
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, CallerKind.RaxLeaDeref, instrBack: 32);
        Assert.Equal(GlobalVaddr, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_LeaRaxWithoutDerefIntoRdi_DoesNotResolve()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, CallerKind.RaxLeaOnly, instrBack: 32);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_LeaRaxDerefSplit_FailsConsensus()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        AddCallers(text, 6, GlobalVaddr, CallerKind.RaxLeaDeref, instrBack: 32);
        AddCallers(text, 4, BssVaddr + 0x20, CallerKind.RaxLeaDeref, startCallOff: 0x2600, instrBack: 32);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_SplitSixVsFour_FailsRatioAndRunnerUpRules()
    {
        // 6/10 = 60% is not > 60% for the rdi pick, and 6 < 2*4 for the fallback.
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        AddCallers(text, 6, GlobalVaddr);
        AddCallers(text, 4, BssVaddr + 0x20, startCallOff: 0x2600);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_SixVsThree_ResolvesDespiteRunnerUp()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        AddCallers(text, 6, GlobalVaddr);
        AddCallers(text, 3, BssVaddr + 0x20, startCallOff: 0x2600);
        Assert.Equal(GlobalVaddr, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_EvenSplitFiveVsFive_ReturnsZero()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        AddCallers(text, 5, GlobalVaddr);
        AddCallers(text, 5, BssVaddr + 0x20, startCallOff: 0x2500);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_DuplicateLoadInSameCaller_CountsOnce()
    {
        // 3 callers load A twice, 2 load B once. Without per-caller dedup A would
        // reach 6 hits and win; correctly deduped it stays at 3 and fails.
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        for (int i = 0; i < 3; i++)
        {
            int callOff = 0x2000 + i * 0x100;
            MovRip(text, callOff - 32, 0x3D, GlobalVaddr);
            AddCaller(text, callOff, GlobalVaddr);
        }
        AddCallers(text, 2, BssVaddr + 0x20, startCallOff: 0x2300);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_RdiSplitWithPopularRsiGlobal_StillFails()
    {
        // rdi loads split 6xA / 4xB (fails the strict pick) while every caller LEAs A
        // into rsi. Without the removed any-register fallback this must not resolve:
        // popularity in the wrong register is not arg0 evidence.
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        for (int i = 0; i < 10; i++)
        {
            int callOff = 0x2000 + i * 0x100;
            MovRip(text, callOff - 32, 0x3D, i < 6 ? GlobalVaddr : BssVaddr + 0x20);
            LeaRip(text, callOff - 16, 0x35, GlobalVaddr);
            CallRel(text, callOff, FuncVaddr);
        }
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Theory]
    [InlineData(BssVaddr + 0x14)]   // unaligned global
    [InlineData(RodataVaddr + 0x80)] // .rodata is not a writable global
    [InlineData(TextVaddr + 0x3000)] // .text target
    [InlineData(0x90000UL)]          // outside every section
    public void Consensus_LoadsOfNonGlobalTargets_AreIgnored(ulong target)
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, target);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_GlobalInDataSection_Resolves()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, DataVaddr + 0x30);
        Assert.Equal(DataVaddr + 0x30, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_OnlyDataSectionPresent_StillRuns()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        elf.Remove(".bss");
        AddCallers(elf.Find(".text").Data, 6, DataVaddr + 0x30);
        Assert.Equal(DataVaddr + 0x30, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_NoDataOrBssSection_IsSkipped()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        elf.Remove(".bss");
        elf.Remove(".data");
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr);
        ElfResolvedSymbols result = Resolve(elf);
        Assert.Equal(FuncVaddr, result.TraceShapeOffset);
        Assert.Equal(0UL, result.GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_LoadExactly64BytesBeforeCall_Counts()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, instrBack: 64);
        Assert.Equal(GlobalVaddr, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_LoadOutside64ByteWindow_IsIgnored()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, instrBack: 72);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_CallsToOtherFunctions_AreIgnored()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        AddCallers(elf.Find(".text").Data, 6, GlobalVaddr, callTarget: TextVaddr + 0x3000);
        Assert.Equal(0UL, Resolve(elf).GameTraceManagerOffset);
    }

    [Fact]
    public void Consensus_CallerWithoutLoad_DoesNotBlockConsensus()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        AddCallers(text, 6, GlobalVaddr);
        AddCallers(text, 3, GlobalVaddr, CallerKind.None, startCallOff: 0x2600);
        Assert.Equal(GlobalVaddr, Resolve(elf).GameTraceManagerOffset);
    }

    // ------------------------------------------------------------------
    // Unique byte-signature scanning
    // ------------------------------------------------------------------

    private static SyntheticElf CreateSignatureElf(int textSize = 0x1000)
    {
        var elf = new SyntheticElf();
        elf.Add(".text", TextVaddr, textSize);
        elf.Add(".rodata", RodataVaddr, 0x100);
        elf.Add(".data.rel.ro", DataRelRoVaddr, 0x1000);
        elf.Add(".data", DataVaddr, 0x1000);
        Section bss = elf.Add(".bss", BssVaddr, 0, type: 8);
        bss.SizeOverride = 0x1000;
        return elf;
    }

    private static readonly byte[] SignatureBytes = { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20 };

    private static SyntheticElf SignatureElfWithPatternAt(int off = 0x100, int textSize = 0x1000)
    {
        SyntheticElf elf = CreateSignatureElf(textSize);
        Place(elf.Find(".text").Data, off, SignatureBytes);
        return elf;
    }

    private static IntPtr Sig(SyntheticElf elf, string pattern, int ripOffset = 0, int instrSize = 0,
        CapturingLogger? logger = null, ElfModuleBounds? bounds = null, IntPtr? runtimeBase = null,
        string symbol = "TestSym", TraceSymbolKind kind = TraceSymbolKind.TraceShape)
        => Module(elf.Build(), runtimeBase, bounds)
            .ResolveUniqueSignature(pattern, ripOffset, instrSize, symbol, kind, logger ?? new CapturingLogger());

    private static IntPtr ExpectedAddr(ulong vaddr) => (IntPtr)(DefaultBase.ToInt64() + (long)vaddr);

    [Theory]
    [InlineData("48 89 5C 24 08")]
    [InlineData("48 89 5c 24 08")]              // lowercase hex
    [InlineData("  48\t89   5C\n24 08  ")]      // arbitrary whitespace
    [InlineData("48 ?? 5C ? 08")]               // wildcards, both spellings
    [InlineData("?? ?? 5C 24 08")]              // anchor is not the first byte
    [InlineData("48 89 5C 24 ?? ?? 48")]        // trailing wildcards
    [InlineData(@"\x48\x89\x5C\x24\x08")]      // escaped syntax
    [InlineData(@"\x48 \x89 \x5C \x24 \x08")]  // escaped syntax with spaces
    [InlineData(@"\X48\X89\X5C\X24\X08")]      // uppercase \X
    [InlineData(@"\x48\x2A\x5C\x24\x08")]      // \x2A wildcard convention
    public void Signature_UniqueMatch_ResolvesToRuntimeAddress(string pattern)
    {
        IntPtr result = Sig(SignatureElfWithPatternAt(), pattern);
        Assert.Equal(ExpectedAddr(TextVaddr + 0x100), result);
    }

    [Fact]
    public void Signature_MatchAtTextStartAndEnd_Resolves()
    {
        Assert.Equal(ExpectedAddr(TextVaddr), Sig(SignatureElfWithPatternAt(0), "48 89 5C 24 08"));
        // A TraceShape entry needs 16 readable bytes inside .text (segment contract),
        // so the last resolvable entry sits 16 bytes before the section end.
        int endOff = 0x1000 - 16;
        Assert.Equal(ExpectedAddr(TextVaddr + (ulong)endOff),
            Sig(SignatureElfWithPatternAt(endOff), "48 89 5C 24 08 57 48 83 EC 20"));
        // An entry flush with the section end is rejected by the segment contract.
        Assert.Equal(IntPtr.Zero,
            Sig(SignatureElfWithPatternAt(0x1000 - SignatureBytes.Length), "48 89 5C 24 08 57 48 83 EC 20"));
    }

    [Theory]
    [InlineData("ZZ")]
    [InlineData("4")]                    // single nibble
    [InlineData("48 8")]                 // truncated token
    [InlineData("48 GG")]
    [InlineData("0x48 89")]              // 0x prefix not supported
    [InlineData("?? ??")]                // all wildcards: no anchor
    [InlineData("?")]
    [InlineData(@"\xZZ")]
    [InlineData(@"\x4")]                // truncated escape
    [InlineData(@"\x48\x8")]
    [InlineData(@"\x48ZZ")]             // garbage after escape
    [InlineData(@"48 \x89")]            // mixed syntaxes
    [InlineData(@"\x2A\x2A")]           // all wildcards, escaped form
    public void Signature_InvalidPattern_ReturnsZeroAndWarns(string pattern)
    {
        var logger = new CapturingLogger();
        IntPtr result = Sig(SignatureElfWithPatternAt(), pattern, logger: logger, symbol: "MySym");
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "invalid byte pattern for 'MySym'"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Signature_BlankPattern_ReturnsZero(string? pattern)
    {
        Assert.Equal(IntPtr.Zero, Sig(SignatureElfWithPatternAt(), pattern!));
    }

    [Fact]
    public void Signature_NoMatch_ReturnsZeroAndWarns()
    {
        var logger = new CapturingLogger();
        IntPtr result = Sig(SignatureElfWithPatternAt(), "DE AD BE EF", logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "matched 0 locations"));
    }

    [Fact]
    public void Signature_TwoMatches_AreAmbiguousAndRejected()
    {
        SyntheticElf elf = SignatureElfWithPatternAt();
        Place(elf.Find(".text").Data, 0x400, SignatureBytes);
        var logger = new CapturingLogger();
        IntPtr result = Sig(elf, "48 89 5C 24 08", logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "ambiguous signature"));
    }

    [Fact]
    public void Signature_OverlappingMatches_AreAmbiguous()
    {
        SyntheticElf elf = CreateSignatureElf();
        Place(elf.Find(".text").Data, 0x100, 0xAA, 0xAA, 0xAA);
        Assert.Equal(IntPtr.Zero, Sig(elf, "AA AA"));
    }

    [Fact]
    public void Signature_PatternLongerThanText_ReturnsZero()
    {
        SyntheticElf elf = CreateSignatureElf(textSize: 0x10);
        Place(elf.Find(".text").Data, 0, SignatureBytes);
        Assert.Equal(IntPtr.Zero, Sig(elf, "48 89 5C 24 08 57 48 83 EC 20 90 90 90 90 90 90 90"));
    }

    [Fact]
    public void Signature_MissingTextSection_ReturnsZero()
    {
        var elf = new SyntheticElf();
        elf.Add(".rodata", RodataVaddr, 0x100);
        Assert.Equal(IntPtr.Zero, Sig(elf, "48 89"));
    }

    [Fact]
    public void Signature_ZeroRuntimeBase_ReturnsZero()
    {
        Assert.Equal(IntPtr.Zero, Sig(SignatureElfWithPatternAt(), "48 89 5C", runtimeBase: IntPtr.Zero));
    }

    [Fact]
    public void Signature_RipRelative_ResolvesTarget()
    {
        SyntheticElf elf = CreateSignatureElf();
        MovRip(elf.Find(".text").Data, 0x100, 0x05, DataVaddr + 0x20); // mov rax, [rip+disp]
        IntPtr result = Sig(elf, "48 8B 05 ?? ?? ?? ??", ripOffset: 3, instrSize: 7, kind: TraceSymbolKind.GameTraceManager);
        Assert.Equal(ExpectedAddr(DataVaddr + 0x20), result);
    }

    [Fact]
    public void Signature_RipRelativeNegativeDisplacement_ResolvesTarget()
    {
        SyntheticElf elf = CreateSignatureElf();
        MovRip(elf.Find(".text").Data, 0x400, 0x05, TextVaddr + 0x50);
        IntPtr result = Sig(elf, "48 8B 05 ?? ?? ?? ??", ripOffset: 3, instrSize: 7);
        Assert.Equal(ExpectedAddr(TextVaddr + 0x50), result);
    }

    [Fact]
    public void Signature_RipDisplacementPastTextEnd_ReturnsZero()
    {
        SyntheticElf elf = CreateSignatureElf();
        Place(elf.Find(".text").Data, 0x1000 - 3, 0x48, 0x8B, 0x05);
        var logger = new CapturingLogger();
        IntPtr result = Sig(elf, "48 8B 05", ripOffset: 3, instrSize: 7, logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "extends past .text"));
    }

    [Theory]
    [InlineData(0, 7)]    // rip offset missing but instr size given
    [InlineData(3, 0)]    // instr size missing
    [InlineData(-1, 7)]
    [InlineData(17, 21)]  // rip offset above max
    [InlineData(3, 6)]    // instr size < ripOffset + 4
    [InlineData(3, 25)]   // instr size above max
    [InlineData(1, 4)]
    public void Signature_InvalidRipBounds_ReturnZeroAndWarn(int ripOffset, int instrSize)
    {
        var logger = new CapturingLogger();
        IntPtr result = Sig(SignatureElfWithPatternAt(), "48 89 5C", ripOffset, instrSize, logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "invalid RIP-relative bounds"));
    }

    [Theory]
    [InlineData(1, 5, true)]
    [InlineData(1, 4, false)]
    [InlineData(16, 20, true)]
    [InlineData(16, 24, true)]
    [InlineData(16, 25, false)]
    [InlineData(17, 24, false)]
    [InlineData(0, 0, false)]
    [InlineData(3, 7, true)]
    public void IsValidRipBounds_Boundaries(int ripOffset, int instrSize, bool expected)
        => Assert.Equal(expected, ElfSymbolResolver.IsValidRipBounds(ripOffset, instrSize));

    [Fact]
    public void Signature_RipBoundsMinimum_Resolves()
    {
        // ripOffset=1, instrSize=5: 1 opcode byte + disp32.
        SyntheticElf elf = CreateSignatureElf();
        byte[] text = elf.Find(".text").Data;
        text[0x100] = 0x48;
        WI32(text, 0x101, (int)((long)DataVaddr - (long)(TextVaddr + 0x100 + 5)));
        IntPtr result = Sig(elf, "48", ripOffset: 1, instrSize: 5, kind: TraceSymbolKind.GameTraceManager);
        Assert.Equal(ExpectedAddr(DataVaddr), result);
    }

    [Fact]
    public void Signature_RipBoundsMaximum_Resolves()
    {
        // ripOffset=16, instrSize=24: long instruction with trailing bytes.
        SyntheticElf elf = CreateSignatureElf();
        byte[] text = elf.Find(".text").Data;
        byte[] prefix = { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x57, 0x48, 0x83, 0xEC, 0x20, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 };
        Place(text, 0x100, prefix);
        WI32(text, 0x110, (int)((long)DataVaddr - (long)(TextVaddr + 0x100 + 24)));
        IntPtr result = Sig(elf, "48 89 5C 24 08 57 48 83 EC 20", ripOffset: 16, instrSize: 24, kind: TraceSymbolKind.GameTraceManager);
        Assert.Equal(ExpectedAddr(DataVaddr), result);
    }

    [Fact]
    public void Signature_TargetOutsideModuleBounds_IsRejected()
    {
        var narrowBounds = new ElfModuleBounds
        {
            RuntimeBase = DefaultBase,
            LoadRanges = new[] { new ElfAddressRange(unchecked((ulong)DefaultBase.ToInt64()), unchecked((ulong)DefaultBase.ToInt64()) + 0x1000) },
        };
        var logger = new CapturingLogger();
        IntPtr result = Sig(SignatureElfWithPatternAt(), "48 89 5C", bounds: narrowBounds, logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "outside loaded libserver.so module bounds"));
    }

    [Fact]
    public void Signature_RipTargetOutsideModuleBounds_IsRejected()
    {
        SyntheticElf elf = CreateSignatureElf();
        MovRip(elf.Find(".text").Data, 0x100, 0x05, 0x200000); // far outside the module bounds
        var logger = new CapturingLogger();
        IntPtr result = Sig(elf, "48 8B 05 ?? ?? ?? ??", ripOffset: 3, instrSize: 7, logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "outside loaded"));
    }

    [Fact]
    public void Signature_NoBoundsKnown_FailsClosed()
    {
        // Without PT_LOAD bounds the target cannot be proven inside the mapped
        // module, so resolution refuses instead of trusting the address.
        var logger = new CapturingLogger();
        IntPtr result = Sig(SignatureElfWithPatternAt(), "48 89 5C", bounds: ElfModuleBounds.Empty, logger: logger);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(logger.Has(LogLevel.Warning, "no PT_LOAD module bounds"));
    }

    // ------------------------------------------------------------------
    // ELF64 parsing via TryLoadModule / Resolve on real files.
    // A synthetic file is never mapped into this process, so a *valid* ELF
    // fails late with "could not locate runtime base" while a corrupt one
    // fails early with "not a valid ... ELF64 binary" — that distinction is
    // what these tests assert.
    // ------------------------------------------------------------------

    private (bool Ok, CapturingLogger Logger) TryLoad(byte[] data)
    {
        var logger = new CapturingLogger();
        bool ok = ElfSymbolResolver.TryLoadModule(WriteTemp(data), logger, out ElfLoadedModule? module);
        Assert.Null(module); // synthetic binaries are never mapped into the test process
        return (ok, logger);
    }

    private void AssertParseRejected(byte[] data)
    {
        var (ok, logger) = TryLoad(data);
        Assert.False(ok);
        Assert.True(logger.Has(LogLevel.Error, "is not a valid Linux x86_64 ELF64 binary"),
            string.Join("; ", logger.Entries.Select(e => e.Message)));
    }

    private void AssertParseAccepted(byte[] data)
    {
        var (ok, logger) = TryLoad(data);
        Assert.False(ok);
        Assert.True(logger.Has(LogLevel.Error, "could not locate runtime base"),
            string.Join("; ", logger.Entries.Select(e => e.Message)));
    }

    private void AssertLoadRejectedWith(byte[] data, string messagePart)
    {
        var (ok, logger) = TryLoad(data);
        Assert.False(ok);
        Assert.True(logger.Has(LogLevel.Error, messagePart),
            string.Join("; ", logger.Entries.Select(e => e.Message)));
    }

    [Fact]
    public void TryLoad_ValidSyntheticElf_ParsesButHasNoRuntimeBase()
        => AssertParseAccepted(CreateStandard(rela: true).Build().Data);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/nonexistent/definitely-not-here.so")]
    public void TryLoad_MissingPath_ReturnsFalse(string? path)
    {
        var logger = new CapturingLogger();
        bool ok = ElfSymbolResolver.TryLoadModule(path!, logger, out ElfLoadedModule? module);
        Assert.False(ok);
        Assert.Null(module);
        Assert.True(logger.Has(LogLevel.Warning, "server binary not found"));
    }

    [Fact]
    public void TryLoad_DirectoryPath_ReturnsFalse()
    {
        var logger = new CapturingLogger();
        bool ok = ElfSymbolResolver.TryLoadModule(Path.GetTempPath(), logger, out ElfLoadedModule? module);
        Assert.False(ok);
        Assert.Null(module);
    }

    [Fact]
    public void Parse_TruncatedBelowElfHeader_IsRejected()
    {
        AssertParseRejected(new byte[10]);
        AssertParseRejected(Array.Empty<byte>());
        byte[] data = CreateStandard().Build().Data;
        AssertParseRejected(data[..63]);
    }

    [Theory]
    [InlineData(0, 0x00)]  // magic
    [InlineData(1, (byte)'X')]
    [InlineData(4, 1)]     // EI_CLASS = 32-bit
    [InlineData(5, 2)]     // EI_DATA = big-endian
    public void Parse_BadIdent_IsRejected(int offset, byte value)
    {
        byte[] data = CreateStandard().Build().Data;
        data[offset] = value;
        AssertParseRejected(data);
    }

    [Fact]
    public void Parse_NonX8664Machine_IsRejected()
    {
        byte[] data = CreateStandard().Build().Data;
        W16(data, 18, 0x28); // EM_AARCH64
        AssertParseRejected(data);
    }

    [Theory]
    [InlineData(40, 0UL)]          // e_shoff = 0: no section table
    [InlineData(40, 0xFFFF0000UL)] // e_shoff past EOF
    public void Parse_BadSectionTableOffset_IsRejected(int offset, ulong value)
    {
        byte[] data = CreateStandard().Build().Data;
        W64(data, offset, value);
        AssertParseRejected(data);
    }

    [Theory]
    [InlineData(58, (ushort)32)] // e_shentsize too small
    [InlineData(60, (ushort)0)]  // e_shnum = 0
    [InlineData(62, (ushort)99)] // e_shstrndx out of range
    public void Parse_BadSectionHeaderFields_AreRejected(int offset, ushort value)
    {
        byte[] data = CreateStandard().Build().Data;
        W16(data, offset, value);
        AssertParseRejected(data);
    }

    [Fact]
    public void Parse_ShstrtabHeaderTruncated_IsRejected()
    {
        // Point e_shoff near EOF so the shstrtab section header itself is cut off.
        BuiltElf built = CreateStandard().Build();
        byte[] data = built.Data;
        W64(data, 40, (ulong)data.Length - 32);
        AssertParseRejected(data);
    }

    [Theory]
    [InlineData(24, 0xFFFF0000UL)]       // shstrtab file offset past EOF
    [InlineData(32, ulong.MaxValue)]     // shstrtab size overflows the file
    public void Parse_ShstrtabRangeOutsideFile_IsRejected(int fieldOffset, ulong value)
    {
        BuiltElf built = CreateStandard().Build();
        byte[] data = built.Data;
        int shstrHdr = built.ShOff + built.SectionIndex[".shstrtab"] * 64;
        W64(data, shstrHdr + fieldOffset, value);
        AssertParseRejected(data);
    }

    [Theory]
    [InlineData(".text")]
    [InlineData(".rodata")]
    public void Parse_MissingRequiredSection_IsRejected(string sectionName)
    {
        SyntheticElf elf = CreateStandard();
        elf.Remove(sectionName);
        AssertParseRejected(elf.Build().Data);
    }

    [Theory]
    [InlineData(24, 0xFFFF0000UL)] // .text file offset past EOF
    [InlineData(32, 0xFFFF0000UL)] // .text size past EOF
    public void Parse_TextRangeOutsideFile_SectionDroppedAndRejected(int fieldOffset, ulong value)
    {
        BuiltElf built = CreateStandard().Build();
        byte[] data = built.Data;
        int textHdr = built.ShOff + built.SectionIndex[".text"] * 64;
        W64(data, textHdr + fieldOffset, value);
        AssertParseRejected(data);
    }

    [Fact]
    public void Parse_SectionNameIndexOutsideStrtab_SectionDropped()
    {
        BuiltElf built = CreateStandard().Build();
        byte[] data = built.Data;
        int textHdr = built.ShOff + built.SectionIndex[".text"] * 64;
        W32(data, textHdr, 0x00FFFFFF); // name index beyond .shstrtab
        AssertParseRejected(data);
    }

    [Fact]
    public void Parse_BssNoBitsWithBogusFileOffset_IsAccepted()
    {
        // SHT_NOBITS occupies no file bytes, so its sh_offset is not range-checked.
        BuiltElf built = CreateStandard().Build();
        byte[] data = built.Data;
        int bssHdr = built.ShOff + built.SectionIndex[".bss"] * 64;
        W64(data, bssHdr + 24, 0xFFFF0000UL);
        AssertParseAccepted(data);
    }

    [Theory]
    [InlineData(32, 0UL)] // e_phoff = 0: no program headers at all
    public void Parse_NoProgramHeaders_FailsClosedWithoutBounds(int offset, ulong value)
    {
        byte[] data = CreateStandard().Build().Data;
        W64(data, offset, value);
        AssertLoadRejectedWith(data, "no PT_LOAD segments");
    }

    [Theory]
    [InlineData(54, (ushort)10)] // e_phentsize too small: phdrs ignored
    [InlineData(56, (ushort)0)]  // e_phnum = 0
    public void Parse_DegenerateProgramHeaderFields_FailClosedWithoutBounds(int offset, ushort value)
    {
        byte[] data = CreateStandard().Build().Data;
        W16(data, offset, value);
        AssertLoadRejectedWith(data, "no PT_LOAD segments");
    }

    [Fact]
    public void Parse_NoLoadSegments_FailsClosedWithoutBounds()
    {
        SyntheticElf elf = CreateStandard();
        elf.Phdrs.Clear();
        elf.Phdrs.Add((2, 0, 0, 0x1000, 6)); // PT_DYNAMIC only
        AssertLoadRejectedWith(elf.Build().Data, "no PT_LOAD segments");
    }

    [Fact]
    public void Parse_LoadSegmentsWithoutOffsetZero_FailClosed()
    {
        SyntheticElf elf = CreateStandard();
        elf.Phdrs.Clear();
        elf.Phdrs.Add((1, 0x1000, 0x10000, 0, 5));       // PT_LOAD, memsz 0
        elf.Phdrs.Add((1, 0x2000, 0x20000, 0x1000, 5));  // PT_LOAD, file offset != 0
        AssertLoadRejectedWith(elf.Build().Data, "no file-offset-0 PT_LOAD");
    }

    [Fact]
    public void Parse_ExtraUnknownAndUnnamedSections_AreAccepted()
    {
        SyntheticElf elf = CreateStandard();
        elf.Add(".comment", 0, 0x40);
        elf.Add("", 0, 0x10);
        AssertParseAccepted(elf.Build().Data);
    }

    [Fact]
    public void Resolve_MissingOrUnmappedBinary_ReturnsEmptySymbols()
    {
        var logger = new CapturingLogger();
        ElfResolvedSymbols missing = ElfSymbolResolver.Resolve("/nonexistent/libserver.so", Vprof, Rtti, logger);
        Assert.Equal(IntPtr.Zero, missing.RuntimeBase);
        Assert.Equal(0UL, missing.TraceShapeOffset);
        Assert.False(missing.ModuleBounds.HasBounds);

        string path = WriteTemp(CreateStandard().Build().Data);
        ElfResolvedSymbols unmapped = ElfSymbolResolver.Resolve(path, Vprof, Rtti, logger);
        Assert.Equal(IntPtr.Zero, unmapped.RuntimeBase);
        Assert.Equal(0UL, unmapped.TraceFilterVtableOffset);
    }

    // ------------------------------------------------------------------
    // Runtime base discovery via /proc/self/maps and loading a real,
    // already-mapped ELF (the test host executable itself).
    // ------------------------------------------------------------------

    private static string? MappedExecutablePath()
    {
        if (!File.Exists("/proc/self/maps") || !File.Exists("/proc/self/exe"))
            return null;
        return new FileInfo("/proc/self/exe").ResolveLinkTarget(returnFinalTarget: true)?.FullName;
    }

    [Fact]
    public void FindModuleRuntimeBase_ExactMappedPath_ReturnsLoadBias()
    {
        string? exe = MappedExecutablePath();
        if (exe == null) return; // not on Linux

        IntPtr bias = ElfSymbolResolver.FindModuleRuntimeBase(exe);
        Assert.NotEqual(IntPtr.Zero, bias);

        // Load bias is mapStart - firstLoadVaddr, so it shifts linearly.
        IntPtr shifted = ElfSymbolResolver.FindModuleRuntimeBase(exe, firstLoadVaddr: 0x1000);
        Assert.Equal(bias.ToInt64() - 0x1000, shifted.ToInt64());
    }

    [Fact]
    public void FindModuleRuntimeBase_SuffixMatch_DoesNotFallBackToFileName()
    {
        // A same-named file in another directory must never supply the load bias for
        // this file's offsets.
        string? exe = MappedExecutablePath();
        if (exe == null) return;

        string wrongDir = Path.Combine("/nonexistent-dir-wcs2", Path.GetFileName(exe));
        Assert.Equal(IntPtr.Zero, ElfSymbolResolver.FindModuleRuntimeBase(wrongDir));
    }

    [Theory]
    [InlineData("/nonexistent/libserver-not-mapped.so")]
    [InlineData("")]
    public void FindModuleRuntimeBase_UnmappedOrInvalidPath_ReturnsZero(string path)
    {
        Assert.Equal(IntPtr.Zero, ElfSymbolResolver.FindModuleRuntimeBase(path));
    }

    [Fact]
    public void TryLoad_RealMappedExecutable_LoadsWithBounds()
    {
        string? exe = MappedExecutablePath();
        if (exe == null) return;

        var logger = new CapturingLogger();
        bool ok = ElfSymbolResolver.TryLoadModule(exe, logger, out ElfLoadedModule? module);
        Assert.True(ok, string.Join("; ", logger.Entries.Select(e => e.Message)));
        Assert.NotNull(module);
        Assert.NotEqual(IntPtr.Zero, module!.RuntimeBase);
        Assert.True(module.Bounds.HasBounds);
        // Build identification for the ABI gate: SHA-256 always, build-id when present.
        Assert.NotNull(module.Sha256);
        Assert.Equal(64, module.Sha256!.Length);
        Assert.All(module.Sha256, c => Assert.True(Uri.IsHexDigit(c)));
        Assert.All(module.Bounds.LoadRanges, r => Assert.True(r.End > r.Start));
        Assert.Equal(module.RuntimeBase, module.Bounds.RuntimeBase);

        // Dynamic resolution against the host binary finds none of the game
        // symbols but keeps the runtime base/bounds plumbing intact.
        ElfResolvedSymbols resolved = module.ResolveDynamic("no-such-vprof-string", "99NoSuchClass", logger);
        Assert.Equal(0UL, resolved.TraceShapeOffset);
        Assert.Equal(0UL, resolved.TraceFilterVtableOffset);
        Assert.Equal(module.RuntimeBase, resolved.RuntimeBase);
        Assert.Same(module.Bounds, resolved.ModuleBounds);

        // The one-shot Resolve() orchestrator takes the same success path.
        ElfResolvedSymbols viaResolve = ElfSymbolResolver.Resolve(exe, "no-such-vprof-string", "99NoSuchClass", logger);
        Assert.Equal(module.RuntimeBase, viaResolve.RuntimeBase);
        Assert.Equal(0UL, viaResolve.TraceShapeOffset);
    }

    [Fact]
    public void TryLoad_UnreadableFile_ReturnsFalseAndLogsError()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root")
            return; // root ignores file permissions, so the read cannot fail here

        string path = WriteTemp(CreateStandard().Build().Data);
        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            var logger = new CapturingLogger();
            bool ok = ElfSymbolResolver.TryLoadModule(path, logger, out ElfLoadedModule? module);
            Assert.False(ok);
            Assert.Null(module);
            Assert.True(logger.Has(LogLevel.Error, "failed reading"));
        }
        finally
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
    [Fact]
    public void ProcMaps_ParsesIdentityDeletedAndSpacesInPath()
    {
        var entries = ElfSymbolResolver.ParseProcMaps(new[]
        {
            "7f0000000000-7f0000100000 r-xp 00000000 08:01 1234567 /srv/cs2/game/bin/libserver.so",
            "7f0000100000-7f0000200000 rw-p 00100000 08:01 1234567 /srv/cs2/game/bin/libserver.so",
            "7f0000200000-7f0000300000 r--p 00000000 00:2a 999 /srv/my server/libserver.so (deleted)",
            "garbage line",
            "7f0000300000-7f0000400000 rw-p 00000000 00:00 0"
        });

        Assert.Equal(3, entries.Count);
        Assert.Equal(0x7f0000000000UL, entries[0].Start);
        Assert.Equal(8u, entries[0].DevMajor);
        Assert.Equal(1u, entries[0].DevMinor);
        Assert.Equal(1234567UL, entries[0].Inode);
        Assert.False(entries[0].Deleted);
        Assert.Equal("/srv/my server/libserver.so", entries[2].Path);
        Assert.True(entries[2].Deleted);
        Assert.Equal(999UL, entries[2].Inode);
    }

    [Fact]
    public void DiskFileIdentity_StatsRealFileAndRejectsMissing()
    {
        if (!OperatingSystem.IsLinux()) return;
        string path = WriteTemp(new byte[] { 1, 2, 3 });
        Assert.True(ElfSymbolResolver.TryGetDiskFileIdentity(path, out _, out _, out ulong inode));
        Assert.NotEqual(0UL, inode);
        Assert.False(ElfSymbolResolver.TryGetDiskFileIdentity(
            "/nonexistent/definitely-not-here.so", out _, out _, out _));
    }

    // ------------------------------------------------------------------
    // Segment contracts, pattern strength, build identity (audit M1/M2/M3)
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89 F7 41 56 48 8D 35 ? ? ? ? 49 89 CE", true)]  // shipped trace_shape
    [InlineData("48 8D 05 ? ? ? ? 4C 89 EA 4C 8B", true)]                                              // shipped game_trace_manager
    [InlineData("48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF 48 B8 41 00 18 00", true)]                       // shipped trace_filter_vtable
    [InlineData("48 89 5C 24 08", false)]                                                               // too short
    [InlineData("48 ?? ?? ?? ?? ?? ?? ?? ?? ?? ?? ??", false)]                                           // long but 1 concrete byte
    [InlineData("48 48 48 48 48 48 48 48 48 48 48 48", false)]                                          // single repeated value
    [InlineData("00 00 00 00 00 00 00 00 00 00 00 00", false)]                                          // zero fill
    [InlineData("CC CC CC CC CC CC CC 48 89 E5 41 57", false)]                                          // dominated by padding byte
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("not a pattern at all here", false)]
    public void PatternStrength_ShippedPatternsPassWeakOnesFail(string? pattern, bool expected)
    {
        Assert.Equal(expected, ElfSymbolResolver.TryValidatePatternStrength(pattern, out string reason));
        Assert.Equal(expected, reason.Length == 0);
    }

    private SyntheticElf RipSignatureElf(ulong target)
    {
        SyntheticElf elf = CreateSignatureElf();
        MovRip(elf.Find(".text").Data, 0x100, 0x05, target);
        return elf;
    }

    [Theory]
    [InlineData(DataVaddr + 0x20, true)]        // .data slot
    [InlineData(BssVaddr + 0x20, true)]         // .bss slot
    [InlineData(DataVaddr + 0x24, false)]       // unaligned slot
    [InlineData(RodataVaddr + 0x20, false)]     // read-only data is not a writable global
    [InlineData(TextVaddr + 0x400, false)]      // code is not a writable global
    [InlineData(DataRelRoVaddr + 0x20, false)]  // vtable segment is not the GTM slot
    [InlineData(DataVaddr + 0x1000 - 4, false)] // slot straddles section end
    public void Signature_GtmTarget_MustBeWritableAlignedGlobal(ulong target, bool resolves)
    {
        IntPtr result = Sig(RipSignatureElf(target), "48 8B 05 ?? ?? ?? ??",
            ripOffset: 3, instrSize: 7, kind: TraceSymbolKind.GameTraceManager);
        Assert.Equal(resolves ? ExpectedAddr(target) : IntPtr.Zero, result);
    }

    [Theory]
    [InlineData(DataRelRoVaddr + 0x40, true)]
    [InlineData(DataRelRoVaddr + 0x44, false)]       // unaligned
    [InlineData(DataVaddr + 0x40, false)]            // .data is not .data.rel.ro
    [InlineData(BssVaddr + 0x40, false)]
    [InlineData(DataRelRoVaddr + 0x1000 - 0x10, false)] // fewer than 4 vtable slots remain
    public void Signature_VtableTarget_MustBeDataRelRo(ulong target, bool resolves)
    {
        IntPtr result = Sig(RipSignatureElf(target), "48 8B 05 ?? ?? ?? ??",
            ripOffset: 3, instrSize: 7, kind: TraceSymbolKind.TraceFilterVtable);
        Assert.Equal(resolves ? ExpectedAddr(target) : IntPtr.Zero, result);
    }

    [Fact]
    public void Signature_TraceShapeRipTargetOutsideText_IsRejected()
    {
        // A drifted signature whose LEA lands in .data must not be called as code.
        IntPtr result = Sig(RipSignatureElf(DataVaddr + 0x20), "48 8B 05 ?? ?? ?? ??",
            ripOffset: 3, instrSize: 7, kind: TraceSymbolKind.TraceShape);
        Assert.Equal(IntPtr.Zero, result);
    }

    [Fact]
    public void Signature_SegmentPermissionsAreEnforced()
    {
        // Bounds range without PF_W: the GTM slot is not provably writable.
        var rxBounds = new ElfModuleBounds
        {
            RuntimeBase = DefaultBase,
            LoadRanges = new[] { new ElfAddressRange(unchecked((ulong)DefaultBase.ToInt64()),
                unchecked((ulong)DefaultBase.ToInt64()) + 0x100000, 5) }, // R+X
        };
        Assert.Equal(IntPtr.Zero, Sig(RipSignatureElf(DataVaddr + 0x20), "48 8B 05 ?? ?? ?? ??",
            ripOffset: 3, instrSize: 7, bounds: rxBounds, kind: TraceSymbolKind.GameTraceManager));

        // Bounds range without PF_X: TraceShape is not provably executable.
        var rwBounds = new ElfModuleBounds
        {
            RuntimeBase = DefaultBase,
            LoadRanges = new[] { new ElfAddressRange(unchecked((ulong)DefaultBase.ToInt64()),
                unchecked((ulong)DefaultBase.ToInt64()) + 0x100000, 6) }, // R+W
        };
        Assert.Equal(IntPtr.Zero, Sig(SignatureElfWithPatternAt(), "48 89 5C 24 08", bounds: rwBounds));
    }

    [Fact]
    public void EhFrame_FdeRangeEndingBeforeXref_IsRejected()
    {
        // Table entry looks right, but the FDE range ends before the xref: the xref
        // belongs to a different function, so this start must not be called.
        SyntheticElf elf = StandardWithBrokenPrologue();
        WriteEhFrameHdr(elf, (FuncVaddr, 0x80UL)); // xref at +0x100 is outside
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_FdeInitialLocationMismatch_IsRejected()
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        WriteEhFrameHdr(elf, (FuncVaddr, 0x2000UL));
        // Corrupt the FDE initial_location so it disagrees with the table entry.
        byte[] frame = elf.Find(".eh_frame").Data;
        WI32(frame, 20 + 8, WI32Value(frame, 20 + 8) + 0x10);
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    private static int WI32Value(byte[] buf, int off)
        => BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(off, 4));

    [Fact]
    public void EhFrame_PaddingBytesAtFunctionStart_AreRejected()
    {
        SyntheticElf elf = StandardWithBrokenPrologue();
        byte[] text = elf.Find(".text").Data;
        Place(text, FuncOff, 0xCC, 0xCC, 0xCC, 0xCC); // int3 padding, not a prologue
        WriteEhFrameHdr(elf, (FuncVaddr, 0x2000UL));
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_UnalignedStartWithPlausiblePrologue_Resolves()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff - 1, 5);
        Place(text, FuncOff + 1, 0x55, 0x48, 0x89, 0xE5); // unaligned push rbp entry
        WriteEhFrameHdr(elf, (FuncVaddr + 1, 0x2000UL));
        Assert.Equal(FuncVaddr + 1, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void EhFrame_UnalignedStartWithoutPrologue_IsRejected()
    {
        SyntheticElf elf = CreateStandard(callers: 0);
        byte[] text = elf.Find(".text").Data;
        Array.Clear(text, FuncOff - 1, 5);
        Place(text, FuncOff + 1, 0x37, 0x37, 0x37, 0x37); // not a prologue, not aligned
        WriteEhFrameHdr(elf, (FuncVaddr + 1, 0x2000UL));
        Assert.Equal(0UL, Resolve(elf).TraceShapeOffset);
    }

    [Fact]
    public void BuildIdNote_ParsesGnuBuildIdAndSkipsOtherNotes()
    {
        var note = new byte[0x60];
        // ABI-tag note first (type 1), then the build-id note (type 3).
        W32(note, 0, 4); W32(note, 4, 16); W32(note, 8, 1);
        PlaceString(note, 12, "GNU");
        int second = 12 + 4 + 16;
        W32(note, second, 4); W32(note, second + 4, 20); W32(note, second + 8, 3);
        PlaceString(note, second + 12, "GNU");
        for (int i = 0; i < 20; i++) note[second + 16 + i] = (byte)i;

        string? buildId = ElfSymbolResolver.TryReadBuildIdNote(note, 0, (ulong)note.Length);
        Assert.Equal("000102030405060708090a0b0c0d0e0f10111213", buildId);

        // Malformed sizes fail closed to null.
        Assert.Null(ElfSymbolResolver.TryReadBuildIdNote(note, 0, 8));
        Assert.Null(ElfSymbolResolver.TryReadBuildIdNote(note, 0x1000, 0x60));
        var corrupt = (byte[])note.Clone();
        W32(corrupt, second + 4, 0xFFFF); // desc size past the note end
        Assert.Null(ElfSymbolResolver.TryReadBuildIdNote(corrupt, 0, (ulong)corrupt.Length));
    }

}
