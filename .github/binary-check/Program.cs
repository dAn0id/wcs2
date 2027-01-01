using System.IO.MemoryMappedFiles;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using WCS2.Config;
using WCS2.Services;

bool propose = args.Length == 3 && args[2] == "--propose";
if ((!propose && args.Length != 2) || !OperatingSystem.IsLinux())
    throw new ArgumentException("Expected a Linux server library and gamedata.json on Linux.");

using var loggerFactory = LoggerFactory.Create(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));
var log = loggerFactory.CreateLogger("BinaryCheck");
var config = JsonSerializer.Deserialize<GamedataConfig>(File.ReadAllText(args[1]), new JsonSerializerOptions
{
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true
}) ?? throw new InvalidDataException("Missing gamedata");

// Give the production resolver a /proc/self/maps entry without executing any game code.
using var file = MemoryMappedFile.CreateFromFile(args[0], FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
using var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
if (!ElfSymbolResolver.TryLoadModule(args[0], log, out var module) || module == null)
    throw new InvalidDataException("Cannot read the server ELF image.");

config.Normalize();
var resolved = module.ResolveDynamic(config.Dynamic.TraceShapeVprofString, config.Dynamic.TraceFilterRttiName, log);
var signatures = config.LinuxSignatures;
var rows = new List<string>();
var failed = new List<string>();
var candidates = new Dictionary<string, string>();
var targets = new List<object>();
TraceFallbacks? generator = null;
bool complete = module.Bounds.ContainsAddress(resolved.TraceShapeAddress)
             && module.Bounds.ContainsAddress(resolved.GameTraceManagerAddress)
             && module.Bounds.ContainsAddress(resolved.TraceFilterVtableAddress);
Check("TraceShape", resolved.TraceShapeAddress, signatures.TraceShape, TraceSymbolKind.TraceShape);
Check("GameTraceManager", resolved.GameTraceManagerAddress, signatures.GameTraceManager, TraceSymbolKind.GameTraceManager);
Check("CTraceFilter", resolved.TraceFilterVtableAddress, signatures.TraceFilterVtable, TraceSymbolKind.TraceFilterVtable);

// Three separately reported facts, so an unknown build is never confused with a
// failed check: (1) build identity, (2) per-target resolution results above,
// (3) compatibility status. An unknown build with every target resolving and
// agreeing is "unknown-build-revalidation-required" (runtime revalidates via
// resolution + diagnostic probe; it does not degrade on identity alone and a
// signature match alone never auto-verifies the ABI). Any unresolved or
// disagreeing target is "check-failed" regardless of build identity.
// Same classification as Source2TraceEngine.EvaluateAbiGate (not linked here:
// the engine needs CounterStrikeSharp). Unknown != failed.
string? normalizedBuildId = AbiGateConfig.NormalizeHex(module.BuildId);
string? normalizedSha256 = AbiGateConfig.NormalizeHex(module.Sha256);
bool verifiedBuild =
    (normalizedBuildId != null && config.AbiGate.VerifiedBuildIds.Contains(normalizedBuildId))
    || (normalizedSha256 != null && config.AbiGate.VerifiedSha256.Contains(normalizedSha256));
string compatibilityStatus = failed.Count > 0
    ? "check-failed"
    : verifiedBuild ? "verified-build" : "unknown-build-revalidation-required";
string compatibilityDetail = compatibilityStatus switch
{
    "verified-build" => "build-id/SHA-256 recorded in abi_gate; all targets resolve dynamically and via signatures and agree",
    "unknown-build-revalidation-required" =>
        "build not recorded in abi_gate, but all targets resolve and agree; runtime revalidation " +
        "(resolution + static checks + diagnostic probe) decides, no admin action required",
    _ => "one or more targets unresolved or dynamic/signature results disagree; runtime tracing " +
         "disables early and Human Alliance teleport uses the physics dash"
};
Console.WriteLine($"Build identity: build-id={module.BuildId ?? "<none>"} sha256={module.Sha256 ?? "<unknown>"}");
Console.WriteLine($"Compatibility: {compatibilityStatus} ({compatibilityDetail})");
File.WriteAllText("result.json", JsonSerializer.Serialize(new
{
    rows,
    failed,
    candidates,
    build_identity = new { build_id = module.BuildId, sha256 = module.Sha256 },
    targets,
    compatibility = new
    {
        status = compatibilityStatus,
        verified_build = verifiedBuild,
        resolution_complete = failed.Count == 0,
        detail = compatibilityDetail
    }
}));

// The hourly workflow needs no change for this report: when run by GitHub
// Actions, append the separated report to the job summary directly.
string? stepSummary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
if (!string.IsNullOrEmpty(stepSummary))
{
    File.AppendAllText(stepSummary, string.Join('\n',
        "## libserver.so check",
        $"- Build identity: build-id `{module.BuildId ?? "<none>"}`, SHA-256 `{module.Sha256 ?? "<unknown>"}`",
        $"- Compatibility: **{compatibilityStatus}** — {compatibilityDetail}",
        "",
        "| Target | Dynamic | Signature | Match |",
        "| --- | --- | --- | --- |",
        string.Join('\n', rows),
        ""));
}

void Check(string name, IntPtr address, SignatureEntry entry, TraceSymbolKind kind)
{
    var fallback = module.ResolveUniqueSignature(entry.Pattern, entry.RipOffset, entry.InstrSize, name, kind, log);
    bool dynamicOk = module.Bounds.ContainsAddress(address);
    bool staticOk = module.Bounds.ContainsAddress(fallback);
    bool match = dynamicOk && staticOk && address == fallback;
    string status = match ? "yes" : dynamicOk && staticOk ? "different" : "unresolved";
    string row = $"| {name} | {(dynamicOk ? "OK" : "missing")} | {(staticOk ? "OK" : "missing")} | {status} |";
    Console.WriteLine(row);
    rows.Add(row);
    targets.Add(new
    {
        name,
        dynamic = dynamicOk ? "ok" : "missing",
        signature = staticOk ? "ok" : "missing",
        match = status,
        dynamic_offset = dynamicOk ? $"0x{address.ToInt64() - module.RuntimeBase.ToInt64():x}" : null,
        signature_offset = staticOk ? $"0x{fallback.ToInt64() - module.RuntimeBase.ToInt64():x}" : null
    });
    if (match) return;
    failed.Add(name);
    if (!propose || !complete) return;
    generator ??= new TraceFallbacks(args[0]);
    if (generator.Generate(module, name, address, entry) is { } pattern)
        candidates.Add(name, pattern);
}
