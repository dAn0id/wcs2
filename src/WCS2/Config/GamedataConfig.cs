using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace WCS2.Config;

/// <summary>
/// Configuration model for `gamedata.json`, controlling how native Source 2 physics trace
/// symbols are resolved on Linux (dynamic ELF64 lookup vs. static byte-pattern signatures)
/// and which libserver.so builds the hard-coded native trace ABI may be used with.
/// </summary>
public sealed class GamedataConfig
{
    /// <summary>
    /// Optional admin signature set. Keep its three signatures separate from the primary
    /// configuration so even a stale file cannot suppress automatic discovery.
    /// </summary>
    public const string OverrideFileName = "gamedata.override.json";

    [JsonIgnore]
    public LinuxSignaturesConfig? ManualFallback { get; set; }

    /// <summary>Only an explicit, enabled override may precede the primary routes.</summary>
    [JsonIgnore]
    public bool PreferManualSignatures { get; set; }

    /// <summary>True when <see cref="OverrideFileName"/> exists but failed validation.</summary>
    [JsonIgnore]
    public bool ManualOverrideInvalid { get; set; }

    /// <summary>Why the manual override was rejected, when <see cref="ManualOverrideInvalid"/>.</summary>
    [JsonIgnore]
    public string? ManualOverrideInvalidReason { get; set; }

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
    /// - "gamedata" / "manual": linux_signatures only.
    /// </summary>
    [JsonPropertyName("resolution_mode")]
    public string ResolutionMode { get; set; } = "auto";

    /// <summary>
    /// Verified-build record for the native trace ABI. A build not recorded here is
    /// not degraded by identity alone: it triggers revalidation (resolution, static
    /// compatibility checks, diagnostic probe) and gameplay traces wait for the
    /// probe to pass. Recorded builds may run gameplay traces before the probe.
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
    /// The release owns the primary configuration. Only the optional admin
    /// signature set lives in configs/. Never revive a legacy local primary file.
    /// </summary>
    internal const string BundledPath = "defaults/configs/gamedata.json";

    public static GamedataConfig LoadForModule(string moduleDirectory, ILogger logger)
    {
        string configDir = Path.Combine(moduleDirectory, "configs");
        if (File.Exists(Path.Combine(configDir, "gamedata.json")))
            logger.LogInformation("[WCS2] Ignoring legacy configs/gamedata.json. " +
                "Review any custom linux_signatures and use configs/gamedata.override.json.");
        return LoadFiles(Path.Combine(moduleDirectory, BundledPath), configDir, logger);
    }

    // Standalone config trees (source validation and fixtures) have no module layout.
    public static GamedataConfig Load(string configDir, ILogger logger)
        => LoadFiles(Path.Combine(configDir, "gamedata.json"), configDir, logger);

    private static GamedataConfig LoadFiles(string path, string configDir, ILogger logger)
    {
        GamedataConfig cfg;
        if (!File.Exists(path))
        {
            logger.LogWarning("[WCS2] gamedata.json not found at {Path}; using built-in defaults (resolution_mode=auto, shipped verified-build record).", path);
            cfg = new GamedataConfig();
        }
        else
        {
            try
            {
                string json = File.ReadAllText(path);
                cfg = JsonSerializer.Deserialize<GamedataConfig>(json, JsonOpts) ?? new GamedataConfig();
                cfg.Normalize();
                logger.LogInformation("[WCS2] Loaded {Path} (resolution_mode={Mode}).", path, cfg.ResolutionMode);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[WCS2] Failed to parse {Path}; falling back to built-in defaults (shipped verified-build record).", path);
                cfg = new GamedataConfig();
            }
        }

        LoadAdminSignatures(cfg, configDir, logger);
        return cfg;
    }

    private static void LoadAdminSignatures(GamedataConfig cfg, string configDir, ILogger logger)
    {
        string overridePath = Path.Combine(configDir, OverrideFileName);
        if (!File.Exists(overridePath))
            return;

        if (!TryParseManualOverride(overridePath, out GamedataConfig? manual, out string reason))
        {
            cfg.ManualOverrideInvalid = true;
            cfg.ManualOverrideInvalidReason = reason;
            logger.LogWarning(
                "[WCS2] Ignoring invalid admin signature file {File} ({Reason}). Primary resolution remains enabled.",
                overridePath, reason);
            return;
        }

        if (manual == null) return; // Disabled template.
        cfg.ManualFallback = manual.LinuxSignatures;
        cfg.PreferManualSignatures = manual.PreferManualSignatures;
    }

    /// <summary>
    /// A disabled file succeeds with a null result. Legacy files without switches
    /// retain enabled fallback behavior. All three signatures must be present
    /// explicitly (no silent mixing with shipped patterns), every pattern must parse and
    /// pass the same minimum-strength check as gamedata patterns, and RIP bounds must be
    /// sane. <c>resolution_mode</c> is optional, defaults to "manual", and may only be
    /// "manual"/"gamedata": "auto"/"dynamic" conflict with the override's purpose
    /// (dynamic resolution would bypass the admin patterns entirely) and are rejected.
    /// Direct numeric addresses (<c>address</c>/<c>offset</c> keys, <c>0x…</c> patterns)
    /// are rejected: patterns + RIP metadata only.
    /// </summary>
    internal static bool TryParseManualOverride(string overridePath, out GamedataConfig? manual, out string reason)
    {
        manual = null;
        reason = string.Empty;
        string json;
        try
        {
            json = File.ReadAllText(overridePath);
        }
        catch (Exception ex)
        {
            reason = $"cannot read file: {ex.Message}";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "root element is not a JSON object";
                return false;
            }
            // Legacy files contain just linux_signatures. New installations ship
            // enabled=false so commented examples cannot activate by accident.
            bool preferManual = false;
            if (TryGetPropertyIgnoreCase(root, "mode", out var modeProperty))
            {
                string? priority = modeProperty.ValueKind == JsonValueKind.String
                    ? modeProperty.GetString()?.Trim().ToLowerInvariant() : null;
                if (priority is not ("fallback" or "override"))
                {
                    reason = "mode must be fallback or override";
                    return false;
                }
                preferManual = priority == "override";
            }
            if (TryGetPropertyIgnoreCase(root, "enabled", out var enabled))
            {
                if (enabled.ValueKind == JsonValueKind.False) return true;
                if (enabled.ValueKind != JsonValueKind.True)
                {
                    reason = "enabled must be a boolean";
                    return false;
                }
            }
            else if (preferManual)
            {
                reason = "override mode requires explicit enabled=true";
                return false;
            }

            if (!TryGetPropertyIgnoreCase(root, "linux_signatures", out JsonElement sigs)
                || sigs.ValueKind != JsonValueKind.Object)
            {
                reason = "missing linux_signatures object";
                return false;
            }
            foreach (string name in new[] { "trace_shape", "game_trace_manager", "trace_filter_vtable" })
            {
                if (!TryGetPropertyIgnoreCase(sigs, name, out JsonElement entry)
                    || entry.ValueKind != JsonValueKind.Object
                    || !TryGetPropertyIgnoreCase(entry, "pattern", out JsonElement pattern)
                    || pattern.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(pattern.GetString()))
                {
                    reason = $"linux_signatures.{name}.pattern is missing or empty";
                    return false;
                }
                if (TryGetPropertyIgnoreCase(entry, "address", out _)
                    || TryGetPropertyIgnoreCase(entry, "offset", out _)
                    || pattern.GetString()!.TrimStart().StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    reason = $"linux_signatures.{name}: direct numeric addresses are not accepted in " +
                             $"{OverrideFileName}; use a byte pattern plus rip_offset/instr_size metadata";
                    return false;
                }
            }

            string mode = "manual";
            if (TryGetPropertyIgnoreCase(root, "resolution_mode", out JsonElement modeElement)
                && modeElement.ValueKind != JsonValueKind.Null)
            {
                mode = (modeElement.ValueKind == JsonValueKind.String ? modeElement.GetString() : null)
                       ?.Trim().ToLowerInvariant() ?? string.Empty;
                if (mode is "auto" or "dynamic")
                {
                    reason = $"conflicting resolution_mode '{mode}' in {OverrideFileName}: a manual override is " +
                             "signatures-only, dynamic/auto resolution would bypass the admin patterns; " +
                             "remove resolution_mode or set it to \"manual\"";
                    return false;
                }
                if (mode is not ("gamedata" or "manual"))
                {
                    reason = $"invalid resolution_mode '{mode}' (expected manual or gamedata in {OverrideFileName})";
                    return false;
                }
            }

            manual = JsonSerializer.Deserialize<GamedataConfig>(json, JsonOpts) ?? new GamedataConfig();
            manual.Normalize();
            manual.ResolutionMode = mode;
            manual.PreferManualSignatures = preferManual;

            foreach ((string name, SignatureEntry entry) in new (string, SignatureEntry)[]
            {
                ("trace_shape", manual.LinuxSignatures.TraceShape),
                ("game_trace_manager", manual.LinuxSignatures.GameTraceManager),
                ("trace_filter_vtable", manual.LinuxSignatures.TraceFilterVtable)
            })
            {
                if (!Services.ElfSymbolResolver.TryValidatePatternStrength(entry.Pattern, out string patternReason))
                {
                    reason = $"linux_signatures.{name}: {patternReason}";
                    manual = null;
                    return false;
                }
                bool ripRelative = entry.RipOffset != 0 || entry.InstrSize != 0;
                if (ripRelative && !Services.ElfSymbolResolver.IsValidRipBounds(entry.RipOffset, entry.InstrSize))
                {
                    reason = $"linux_signatures.{name}: invalid rip_offset/instr_size ({entry.RipOffset}/{entry.InstrSize})";
                    manual = null;
                    return false;
                }
            }
            return true;
        }
        catch (JsonException ex)
        {
            reason = $"invalid JSON: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

/// <summary>
/// Record of libserver.so builds whose native trace ABI (struct layouts, filter/trace
/// field offsets) has been verified. A build is identified by its ELF GNU build-id
/// (preferred, survives file copies) or by the SHA-256 of the file. A build matching
/// neither list is unknown, not blocked: it triggers revalidation (resolution, static
/// compatibility checks, diagnostic probe) and gameplay traces wait for the probe to
/// pass, so a CS2 update that keeps the signatures/dynamic targets and ABI intact
/// keeps normal teleport working without admin intervention. Finding the expected
/// addresses alone does not establish ABI compatibility — the probe and the checks
/// documented in MANUAL.md are what establish confidence.
/// </summary>
public sealed class AbiGateConfig
{
    /// <summary>
    /// GNU build-id of the libserver.so build shipped as verified for the native trace
    /// ABI: Steam build 27459479, manifest 1437290436937770657 (2026-12-15), validated
    /// by resolving all trace targets (dynamic + signatures) against that exact binary.
    /// A signature match alone never establishes ABI compatibility — only builds whose
    /// trace ABI was actually verified belong on this list.
    /// </summary>
    public const string ShippedVerifiedBuildId = "2717dd30c603c052982756cd4e957368a78afe02";

    /// <summary>SHA-256 of the same shipped-verified libserver.so file.</summary>
    public const string ShippedVerifiedSha256 = "dd8056de261ea692f7b7b9fff26a0591ee13db3cd126fc851321dfd86ad29942";

    /// <summary>
    /// Operator override: run gameplay traces on any libserver.so build before the
    /// revalidation probe has passed. Accepts the crash risk of an ABI drift after a
    /// CS2 update; it is never the default and is not needed for normal updates.
    /// </summary>
    [JsonPropertyName("allow_unverified_build")]
    public bool AllowUnverifiedBuild { get; set; }

    /// <summary>
    /// ELF GNU build-ids (hex, as printed in the server log) verified for the trace ABI.
    /// Defaults to the shipped verified build, so a gamedata.json that predates this
    /// record (no abi_gate section) treats exactly that build as verified and every
    /// other build as unknown/revalidate. An explicit list replaces this default.
    /// </summary>
    [JsonPropertyName("verified_build_ids")]
    public List<string> VerifiedBuildIds { get; set; } = new() { ShippedVerifiedBuildId };

    /// <summary>SHA-256 hashes (hex) of libserver.so files verified for the trace ABI.</summary>
    [JsonPropertyName("verified_sha256")]
    public List<string> VerifiedSha256 { get; set; } = new() { ShippedVerifiedSha256 };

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
