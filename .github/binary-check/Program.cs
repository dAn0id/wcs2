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

var resolved = module.ResolveDynamic(config.Dynamic.TraceShapeVprofString, config.Dynamic.TraceFilterRttiName, log);
var signatures = config.LinuxSignatures;
var rows = new List<string>();
var failed = new List<string>();
var candidates = new Dictionary<string, string>();
TraceFallbacks? generator = null;
bool complete = module.Bounds.ContainsAddress(resolved.TraceShapeAddress)
             && module.Bounds.ContainsAddress(resolved.GameTraceManagerAddress)
             && module.Bounds.ContainsAddress(resolved.TraceFilterVtableAddress);
Check("TraceShape", resolved.TraceShapeAddress, signatures.TraceShape, TraceSymbolKind.TraceShape);
Check("GameTraceManager", resolved.GameTraceManagerAddress, signatures.GameTraceManager, TraceSymbolKind.GameTraceManager);
Check("CTraceFilter", resolved.TraceFilterVtableAddress, signatures.TraceFilterVtable, TraceSymbolKind.TraceFilterVtable);
File.WriteAllText("result.json", JsonSerializer.Serialize(new { rows, failed, candidates }));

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
    if (match) return;
    failed.Add(name);
    if (!propose || !complete) return;
    generator ??= new TraceFallbacks(args[0]);
    if (generator.Generate(module, name, address, entry) is { } pattern)
        candidates.Add(name, pattern);
}
