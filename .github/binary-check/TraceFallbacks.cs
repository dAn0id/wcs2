using ELFSharp.ELF;
using Iced.Intel;
using Microsoft.Extensions.Logging.Abstractions;
using WCS2.Config;
using WCS2.Services;

// Offline only. Keep the existing gamedata format and reject unfamiliar addressing modes.
internal sealed class TraceFallbacks
{
    private readonly byte[] text;
    private readonly ulong start;

    public TraceFallbacks(string path)
    {
        using var elf = ELFReader.Load<ulong>(path);
        var section = elf.GetSection(".text");
        text = section.GetContents();
        start = section.LoadAddress;
    }

    public string? Generate(ElfLoadedModule module, string name, IntPtr target, SignatureEntry entry)
    {
        if (!module.Bounds.ContainsAddress(target)) return null;
        ulong address = checked((ulong)(target.ToInt64() - module.RuntimeBase.ToInt64()));
        bool direct = name == "TraceShape";
        if (direct ? (entry.RipOffset, entry.InstrSize) != (0, 0)
                   : (entry.RipOffset, entry.InstrSize) != (3, 7)) return null;

        var offsets = new List<int>();
        if (direct)
        {
            if (address < start || address - start >= (ulong)text.Length) return null;
            offsets.Add((int)(address - start));
        }
        else
        {
            // The two data symbols require a reference in .text, not the data bytes.
            var decoder = Decoder.Create(64, text, start);
            while (decoder.IP < start + (ulong)text.Length && offsets.Count < 32)
            {
                decoder.Decode(out var ins);
                if (ins.Mnemonic == Mnemonic.Lea && ins.Length == entry.InstrSize &&
                    ins.IsIPRelativeMemoryOperand && ins.IPRelativeMemoryAddress == address &&
                    decoder.GetConstantOffsets(ins).DisplacementOffset == entry.RipOffset)
                    offsets.Add((int)(ins.IP - start));
            }
        }

        // Try complete instruction sequences in a deterministic order. The production
        // resolver rejects duplicate matches and validates the final target.
        foreach (int offset in offsets)
        {
            var decoder = Decoder.Create(64, new ByteArrayCodeReader(text, offset, text.Length - offset), start + (ulong)offset);
            var tokens = new List<string>();
            int fixedBytes = 0;
            while (tokens.Count < 48)
            {
                decoder.Decode(out var ins);
                if (ins.IsInvalid || tokens.Count + ins.Length > 48 || ins.Mnemonic == Mnemonic.Int3) break;
                var c = decoder.GetConstantOffsets(ins);
                for (int i = 0; i < ins.Length; i++)
                {
                    bool variable = (i >= c.DisplacementOffset && i < c.DisplacementOffset + c.DisplacementSize)
                                 || (i >= c.ImmediateOffset && i < c.ImmediateOffset + c.ImmediateSize)
                                 || (i >= c.ImmediateOffset2 && i < c.ImmediateOffset2 + c.ImmediateSize2);
                    if (!variable) fixedBytes++;
                    tokens.Add(variable ? "?" : text[offset + tokens.Count].ToString("X2"));
                }
                if (fixedBytes >= 12)
                {
                    string pattern = string.Join(" ", tokens);
                    TraceSymbolKind kind = name switch
                    {
                        "TraceShape" => TraceSymbolKind.TraceShape,
                        "GameTraceManager" => TraceSymbolKind.GameTraceManager,
                        _ => TraceSymbolKind.TraceFilterVtable
                    };
                    if (module.ResolveUniqueSignature(pattern, entry.RipOffset, entry.InstrSize, name, kind,
                            NullLogger.Instance) == target) return pattern;
                }
                if (ins.FlowControl != FlowControl.Next) break;
            }
        }
        return null;
    }
}
