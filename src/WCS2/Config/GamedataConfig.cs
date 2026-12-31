using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WCS2.Core;

namespace WCS2.Config;

/// <summary>
/// Configuration model for `gamedata.json`, controlling how native Source 2 physics trace
/// symbols are resolved on Linux (dynamic ELF64 lookup vs. static byte-pattern signatures)
/// and which libserver.so builds the hard-coded native trace ABI may be used with.
/// </summary>
public sealed class GamedataConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Resolution mode:
    /// - "auto": try dynamic ELF64 resolution first, fall back to linux_signatures.
    /// - "dynamic": dynamic ELF64 resolution only.
    /// - "gamedata": linux_signatures from gamedata.json only (admin override).
    /// </summary>
    [JsonPropertyName("resolution_mode")]
    public string ResolutionMode { get; set; } = "auto";

    /// <summary>
    /// ABI build gate: the native trace struct layouts are verified against one specific
    /// CS2 build. Symbol resolution adapts addresses to updates, but it cannot verify that
    /// the ABI layouts still match, so the tracer only runs on allowlisted builds unless
    /// the operator explicitly overrides the gate.
    /// </summary>
    [JsonPropertyName("abi_gate")]
    public AbiGateConfig AbiGate { get; set; } = new();

    [JsonPropertyName("dynamic")]
    public DynamicGamedataConfig Dynamic { get; set; } = new();

    [JsonPropertyName("linux_signatures")]
    public LinuxSignaturesConfig LinuxSignatures { get; set; } = new();

    /// <summary>
    /// Replaces every null sub-object / string / list element that malformed JSON can
    /// produce (e.g. <c>"trace_shape": null</c>) with a safe default, so downstream code
    /// never has to null-check the gamedata tree. A null signature entry becomes an empty
    /// pattern, which fails resolution safely instead of silently restoring a default
    /// pattern the operator may have meant to remove.
    /// </summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(ResolutionMode))
            ResolutionMode = "auto";

        AbiGate ??= new AbiGateConfig();
        AbiGate.Normalize();

        // Explicit JSON nulls/blanks coalesce to defaults and overlong strings
        // are truncated, so the trace engine never dereferences them (audit low).
        Dynamic ??= new DynamicGamedataConfig();
        Dynamic.TraceShapeVprofString = Clean(Dynamic.TraceShapeVprofString, "Physics/TraceShape (Server)");
        Dynamic.TraceFilterRttiName = Clean(Dynamic.TraceFilterRttiName, "12CTraceFilter");

        LinuxSignatures ??= new LinuxSignaturesConfig();
        LinuxSignatures.TraceShape = CleanEntry(LinuxSignatures.TraceShape);
        LinuxSignatures.GameTraceManager = CleanEntry(LinuxSignatures.GameTraceManager);
        LinuxSignatures.TraceFilterVtable = CleanEntry(LinuxSignatures.TraceFilterVtable);
    }

    private static string Clean(string? value, string fallback)
        => string.IsNullOrWhiteSpace(value) ? fallback
            : value.Length > 512 ? value[..512] : value;

    private static SignatureEntry CleanEntry(SignatureEntry? entry)
    {
        entry ??= new SignatureEntry();
        entry.Pattern = Clean(entry.Pattern, string.Empty);
        entry.RipOffset = Math.Clamp(entry.RipOffset, 0, 4096);
        entry.InstrSize = Math.Clamp(entry.InstrSize, 0, 4096);
        return entry;
    }

    /// <summary>
    /// Loads `gamedata.json` from the plugin config directory, falling back to built-in defaults
    /// when the file is absent or malformed. Note the built-in defaults keep the ABI gate
    /// closed (no verified builds recorded), so a missing/malformed file leaves the native
    /// tracer disabled in degraded mode rather than calling into an unverified build.
    /// </summary>
    public static GamedataConfig Load(string configDir, ILogger logger)
    {
        string path = Path.Combine(configDir, "gamedata.json");
        if (!File.Exists(path))
        {
            logger.LogWarning("[WCS2] gamedata.json not found at {Path}; using built-in defaults (resolution_mode=auto, ABI gate closed).", path);
            return new GamedataConfig();
        }

        try
        {
            string json = ConfigFileReader.ReadAllTextCapped(path, ConfigFileReader.MaxGamedataBytes);
            var cfg = JsonSerializer.Deserialize<GamedataConfig>(json, JsonOpts) ?? new GamedataConfig();
            cfg.Normalize();
            logger.LogInformation("[WCS2] Loaded gamedata.json (resolution_mode={Mode}).", cfg.ResolutionMode);
            return cfg;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[WCS2] Failed to parse {Path}; falling back to built-in defaults (ABI gate closed).", path);
            return new GamedataConfig();
        }
    }
}

/// <summary>
/// Allowlist of libserver.so builds whose native trace ABI (struct layouts, filter/trace
/// field offsets) has been verified. A build is identified by its ELF GNU build-id
/// (preferred, survives file copies) or by the SHA-256 of the file. With neither list
/// matching and <see cref="AllowUnverifiedBuild"/> unset, the native tracer stays
/// disabled (degraded mode: line-of-sight checks fail open exactly as they do with
/// <c>use_native_trace=false</c>) instead of making an unverified native call that
/// could corrupt the stack after a CS2 update.
/// </summary>
public sealed class AbiGateConfig
{
    /// <summary>
    /// Operator override: run the native tracer on any libserver.so build, verified or
    /// not. This restores the pre-gate behaviour and accepts the crash risk of an ABI
    /// drift after a CS2 update; it is never the default.
    /// </summary>
    [JsonPropertyName("allow_unverified_build")]
    public bool AllowUnverifiedBuild { get; set; }

    /// <summary>ELF GNU build-ids (hex, as printed in the server log) verified for the trace ABI.</summary>
    [JsonPropertyName("verified_build_ids")]
    public List<string> VerifiedBuildIds { get; set; } = new();

    /// <summary>SHA-256 hashes (hex) of libserver.so files verified for the trace ABI.</summary>
    [JsonPropertyName("verified_sha256")]
    public List<string> VerifiedSha256 { get; set; } = new();

    public void Normalize()
    {
        VerifiedBuildIds = NormalizeHexList(VerifiedBuildIds);
        VerifiedSha256 = NormalizeHexList(VerifiedSha256);
    }

    private static List<string> NormalizeHexList(List<string>? values)
    {
        var result = new List<string>();
        if (values == null) return result;
        foreach (string? value in values)
        {
            string? normalized = NormalizeHex(value);
            if (normalized != null && !result.Contains(normalized))
                result.Add(normalized);
        }
        return result;
    }

    /// <summary>
    /// Canonicalizes a hex identifier from config or from the ELF file: trims, strips an
    /// optional <c>0x</c> prefix and <c>:</c>/<c>-</c>/space separators, lowercases.
    /// Returns null for null/blank/non-hex input.
    /// </summary>
    public static string? NormalizeHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string text = value.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            text = text[2..];
        Span<char> buffer = stackalloc char[text.Length];
        int length = 0;
        foreach (char c in text)
        {
            if (c is ':' or '-' or ' ' or '\t') continue;
            if (!Uri.IsHexDigit(c)) return null;
            buffer[length++] = char.ToLowerInvariant(c);
        }
        return length == 0 ? null : new string(buffer[..length]);
    }
}

/// <summary>
/// String and RTTI anchors used by the dynamic ELF64 scanner to locate trace functions and vtables
/// without relying on fragile opcode byte patterns across CS2 updates.
/// </summary>
public sealed class DynamicGamedataConfig
{
    [JsonPropertyName("trace_shape_vprof_string")]
    public string TraceShapeVprofString { get; set; } = "Physics/TraceShape (Server)";

    [JsonPropertyName("trace_filter_rtti_name")]
    public string TraceFilterRttiName { get; set; } = "12CTraceFilter";
}

/// <summary>
/// Fallback Linux x86-64 byte signatures for Source 2 physics tracing symbols.
/// Entries targeting global pointers specify RIP-relative displacement offsets.
/// </summary>
public sealed class LinuxSignaturesConfig
{
    [JsonPropertyName("trace_shape")]
    public SignatureEntry TraceShape { get; set; } = new()
    {
        Pattern = "55 48 8D 05 ? ? ? ? 48 89 E5 41 57 49 89 F7 41 56 48 8D 35 ? ? ? ? 49 89 CE"
    };

    [JsonPropertyName("game_trace_manager")]
    public SignatureEntry GameTraceManager { get; set; } = new()
    {
        Pattern = "48 8D 05 ? ? ? ? 4C 89 EA 4C 8B",
        RipOffset = 3,
        InstrSize = 7
    };

    [JsonPropertyName("trace_filter_vtable")]
    public SignatureEntry TraceFilterVtable { get; set; } = new()
    {
        Pattern = "48 8D 05 ? ? ? ? 48 89 85 D0 FE FF FF 48 B8 41 00 18 00",
        RipOffset = 3,
        InstrSize = 7
    };
}

/// <summary>
/// Single IDA-style hex byte signature with optional RIP-relative dereference metadata
/// (resolved address = match + InstrSize + *(int32*)(match + RipOffset)).
/// </summary>
public sealed class SignatureEntry
{
    [JsonPropertyName("pattern")]
    public string Pattern { get; set; } = string.Empty;

    [JsonPropertyName("rip_offset")]
    public int RipOffset { get; set; } = 0;

    [JsonPropertyName("instr_size")]
    public int InstrSize { get; set; } = 0;
}
