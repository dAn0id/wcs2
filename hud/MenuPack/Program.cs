using System.Security.Cryptography;
using System.Text.Json;
using ValvePak;

bool menusOnly = args.Length == 4 && args[3] == "--menus-only";
bool veilOnly = args.Length == 4 && args[3] == "--veil-only";
bool hudOnly = veilOnly || (args.Length == 4 && args[3] == "--hud-only");
if (args.Length != 3 && !menusOnly && !hudOnly) throw new ArgumentException("Expected baseline _dir.vpk, compiler output, clean destination and optional --menus-only, --hud-only or --veil-only.");
var destination = args[2];
var target = Path.Combine(Directory.CreateDirectory(Path.Combine(destination, "package")).FullName, Path.GetFileName(args[0]));
if (Directory.EnumerateFiles(Path.GetDirectoryName(target)!).Any()) throw new IOException("Package directory must be empty.");

static SortedDictionary<string, byte[]> Read(string path)
{
    using var package = new Package();
    package.Read(path);
    package.Verify();
    var entries = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
    foreach (var entry in package.Entries!.Values.SelectMany(x => x))
    {
        package.ReadEntry(entry, out var bytes);
        entries.Add(entry.GetFullPath(), bytes);
    }
    return entries;
}

void Save(string file, object data) => File.WriteAllText(Path.Combine(destination, file),
    JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
void Manifest(string file, SortedDictionary<string, byte[]> data) => Save(file,
    data.Select(e => new { path = e.Key, size = e.Value.Length, sha256 = Convert.ToHexString(SHA256.HashData(e.Value)) }));

var files = Read(args[0]);
Manifest("baseline.json", files);
var original = new SortedDictionary<string, byte[]>(files, StringComparer.Ordinal);
var baseline = original.Keys.ToHashSet();
foreach (var prefix in new[] { "panorama/", "materials/wcs2/", "particles/wcs2/", "models/" })
    if (!baseline.Any(x => x.StartsWith(prefix, StringComparison.Ordinal))) throw new IOException($"Incomplete baseline {prefix}");

var contract = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "menu-contract.json")));
var additions = new List<string> { "panorama/layout/custom_game/wcs2_menus_v2.vxml_c",
    "panorama/styles/custom_game/wcs2_menus_v2.vcss_c",
    "panorama/layout/custom_game/wcs2_hud_v2.vxml_c",
    "panorama/styles/custom_game/wcs2_hud_v2.vcss_c" };
foreach (var icon in contract.RootElement.GetProperty("icons").EnumerateObject())
{
    var path = "panorama/images/custom_game/" + Path.ChangeExtension(icon.Value.GetString(), "vsvg_c");
    if (path.Contains("/wcs2_ui/")) additions.Add(path);
    else if (!baseline.Contains(path)) throw new IOException($"Missing original icon {path}");
}
if (menusOnly || hudOnly)
{
    foreach (var path in additions)
        if (!baseline.Contains(path)) throw new IOException($"Incomplete UI 2 baseline: {path}");
    additions.RemoveAll(path => !path.Contains(hudOnly ? "/wcs2_hud_v2." : "/wcs2_menus_v2."));
}
if (!menusOnly)
{
    for (int i = 0; i < 6; i++) additions.Add($"panorama/images/custom_game/wcs2_ui/mini_eclipse_slot{i}.vsvg_c");
    foreach (var name in new[] { "totem", "totem_ammo", "totem_slot0", "totem_slot1", "totem_slot2", "totem_slot3", "totem_slot4", "totem_slot5" })
        additions.Add($"panorama/images/custom_game/wcs2_ui/mini_{name}.vsvg_c");
    if (hudOnly) additions.Add("panorama/styles/custom_game/wcs2_menus_v2.vcss_c");
    foreach (var name in new[] { "cart", "heart", "mag", "runes", "shield", "vector", "veil", "eclipse", "eclipse_hp", "eclipse_armor" })
        additions.Add($"panorama/images/custom_game/wcs2_ui/mini_{name}.vsvg_c");
}
if (veilOnly) additions.RemoveAll(path => !path.Contains("/wcs2_hud_v2.") && !path.EndsWith("/mini_veil.vsvg_c") && !path.Contains("/mini_eclipse") && !path.Contains("/mini_totem"));
// The stock buy menu hides both HUD and menu roots, including the legacy layouts.
if (!menusOnly) additions.Add("panorama/styles/custom_game/wcs2_hud.vcss_c");
additions.Add("panorama/styles/custom_game/wcs2_spend.vcss_c");
foreach (var path in additions)
{
    var bytes = File.ReadAllBytes(Path.Combine(args[1], path));
    if (bytes.Length == 0) throw new IOException(path);
    if (menusOnly || hudOnly || path.EndsWith("/wcs2_hud.vcss_c") || path.EndsWith("/wcs2_spend.vcss_c")) files[path] = bytes;
    else files.Add(path, bytes);
}
using (var package = new Package())
{
    package.SetFileName(target);
    foreach (var (path, data) in files) package.AddFile(path, data, true);
    package.Write(target);
}
var check = Read(target);
Manifest("candidate.json", check);
var added = check.Keys.Except(baseline).ToArray();
var removed = baseline.Except(check.Keys).ToArray();
var changed = baseline.Where(p => check.ContainsKey(p) && !original[p].SequenceEqual(check[p])).ToArray();
Save("diff.json", new { added, changed, removed });
if (files.Count != check.Count || files.Any(e => !check[e.Key].SequenceEqual(e.Value)))
    throw new IOException("Round-trip mismatch");
Console.WriteLine($"Verified {check.Count} entries including {baseline.Count - changed.Length} unchanged original resources.");
