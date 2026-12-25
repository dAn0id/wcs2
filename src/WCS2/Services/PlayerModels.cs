using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using ValvePak;
using WCS2.Config;
using WCS2.Core;

namespace WCS2.Services;

internal sealed class PlayerModels
{
    internal const string FatGuy = "models/wcs2/fat_guy/fat_guy.vmdl";
    // Pin the model and its material dependencies, independently of unrelated Workshop updates.
    private static readonly Dictionary<string, string> Assets = new()
    {
        ["models/wcs2/fat_guy/fat_guy.vmdl_c"] = "78854FA7762C540E2F5C5D36A497CA522557684C88F9ED65C656BE70915D2E23",
        ["models/wcs2/fat_guy/fg_palette.vmat_c"] = "D9243CE984DA94C628542D5D9ACA2287D03D403CD60FAD5A20087AA5245F9EF5",
        ["models/wcs2/fat_guy/fg_palette_tga_a03d873d.vtex_c"] = "66EA82CD2249B6CC4D1817ADB102004AC8056DB645EC7A35F764AA440448BC4A",
        ["models/wcs2/fat_guy/fg_palette_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
        ["models/wcs2/fat_guy/fg_palette_vmat_g_tnormal_affe109c.vtex_c"] = "91252F923D0DCA94925F4635909D4B059F203310A6CE36F45B475FB2065C4BC6",
    };

    internal const string MetroCop = "models/wcs2/metro_cop/metro_cop.vmdl";
    private static readonly Dictionary<string, string> MetroAssets = new()
    {
        ["models/wcs2/metro_cop/metro_cop.vmdl_c"] = "ECE3038821345A0B40DED9FB5D039AC84A54032C43477874965F4E767FCB9673",
        ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1.vmat_c"] = "1C40A16C4776E1023FD49622FC250FFD781A1FDA659E312D1DB58F0DFAA4FFC4",
        ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_jpg_7672147f.vtex_c"] = "379FE92BE89AB605DB3C64CC53CDF1417CAC6EE6F3D4CCCF62E579582C7CE361",
        ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_vmat_g_tambientocclusion_7ea7e761.vtex_c"] = "BBDACCE35C32852EF702B369B405C4E23EFDF27DDE9505841BCFC15192B9A324",
        ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_vmat_g_tmetalness_1081f06e.vtex_c"] = "729736B53654FF5F79D0565493A436FA5EA755C1E232367B8B450BE94A647E34",
        ["characters/models/kolka/metro_cop/mat/metro_body_normalout_1_jpg_bd6e7381.vtex_c"] = "D351AF1854FA42CA6E37E75F97C99CBA854406B65E08884F3B324274A2989FA2",
        ["characters/models/kolka/metro_cop/mat/metro_head_colorout_1.vmat_c"] = "5757E59873BC5895E6081B3207454AE61BA4852ED9EEFF6D71A383D4B21A1F8F",
        ["characters/models/kolka/metro_cop/mat/metro_head_colorout_1_jpg_7ce91da9.vtex_c"] = "83327296B5A9DA2CBE9D2015FC14A1B942B155FA7D45AAA6CAE3214B5F61CDFB",
        ["characters/models/kolka/metro_cop/mat/metro_head_colorout_1_self_jpg_953c5aa3.vtex_c"] = "DA24AF5C580C4805ABA5271B6D7ACE8143A9EC7E2C3193EEAB5E7A714E0D03FB",
        ["characters/models/kolka/metro_cop/mat/metro_head_colorout_1_vmat_g_tambientocclusion_7ea7e761.vtex_c"] = "BBDACCE35C32852EF702B369B405C4E23EFDF27DDE9505841BCFC15192B9A324",
        ["characters/models/kolka/metro_cop/mat/metro_head_normalout_1_jpg_b2666ed7.vtex_c"] = "1D9452330328170FE293A7A054BCCD6ED8AF0069D776B17555028A4515CA2C53",
    };

    internal static string? Select(RaceDefinition? race, bool enabled, bool ready)
    {
        if (!enabled || !ready || race == null) return null;
        var model = race.PlayerModel ?? (race.Key switch
        {
            "fat_guy" => FatGuy,
            "human_alliance" or "field_medic" => MetroCop,
            _ => null
        });
        return model is FatGuy or MetroCop ? model : null;
    }

    internal static bool Verify(string path, string model = FatGuy)
    {
        if (model is not (FatGuy or MetroCop) || !File.Exists(path)) return false;
        using var package = new Package();
        package.Read(path);
        foreach (var (name, hash) in model == MetroCop ? MetroAssets : Assets)
        {
            var entry = package.FindEntry(name);
            if (entry == null || entry.TotalLength > 8 * 1024 * 1024) return false;
            package.ReadEntry(entry, out var data, true);
            if (Convert.ToHexString(SHA256.HashData(data)) != hash) return false;
        }
        return true;
    }

    private readonly Dictionary<int, (uint Pawn, CsTeam Team, string Original, string Applied)> _active = new();
    private readonly HashSet<string> _ready = new();
    internal bool Ready => _ready.Count > 0;
    internal bool FatReady => _ready.Contains(FatGuy);
    internal bool MetroReady => _ready.Contains(MetroCop);
    internal void Forget(int slot) => _active.Remove(slot);
    internal void Reset()
    {
        _active.Clear();
        _ready.Clear();
    }

    internal void Precache(Action<string> add, ILogger log)
    {
        _ready.Clear();
        try
        {
            if (!HumanRift.ServerMountRequested(ConVar<string>.Find("mm_extra_addons")?.Value)) return;
            var bin = Path.GetDirectoryName(Environment.ProcessPath);
            if (bin == null) return;
            var root = Path.Combine(bin, "steamapps", "workshop", "content", "730", WorkshopMigration.Item);
            var file = Path.Combine(root, WorkshopMigration.Item + "_dir.vpk");
            if (!File.Exists(file)) file = Path.Combine(root, WorkshopMigration.Item + ".vpk");
            foreach (var model in new[] { FatGuy, MetroCop })
            {
                try
                {
                    if (!Verify(file, model))
                    {
                        log.LogWarning("Missing or outdated assets for {Model} at {Path}. Keeping default agents.", model, file);
                        continue;
                    }
                    add(model);
                    _ready.Add(model);
                }
                catch (Exception ex) { log.LogWarning(ex, "Unable to precache {Model}", model); }
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Custom model unavailable. Keeping default agents."); }
    }

    internal bool NeedsUpdate => Ready || _active.Count != 0;

    internal void Apply(CCSPlayerController player, RaceDefinition? race, bool enabled, ILogger log)
    {
        if (!NeedsUpdate || !PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        var target = Select(race, enabled, Ready);
        if (target != null && !_ready.Contains(target)) target = null;
        try
        {
            int slot = player.Slot;
            var tracked = _active.TryGetValue(slot, out var saved);
            if (tracked && (saved.Pawn != player.PlayerPawn.Raw || saved.Team != player.Team))
            {
                Forget(slot);
                tracked = false;
            }
            if (!tracked && target == null) return;
            if (player.Team is not (CsTeam.CounterTerrorist or CsTeam.Terrorist)) return;
            var current = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName;
            if (string.IsNullOrEmpty(current)) return;
            bool error = current.EndsWith("/error.vmdl", StringComparison.OrdinalIgnoreCase);
            if (tracked && (current == saved.Applied || error))
            {
                if (error) _ready.Remove(saved.Applied);
                if (target == null || error)
                {
                    pawn.SetModel(saved.Original);
                    Forget(slot);
                }
                else if (target != current)
                {
                    pawn.SetModel(target);
                    _active[slot] = (saved.Pawn, saved.Team, saved.Original, target);
                }
                return;
            }
            if (tracked) Forget(slot);
            if (target == null || error || current is FatGuy or MetroCop ||
                !(current.StartsWith("characters/models/", StringComparison.OrdinalIgnoreCase) ||
                  current.StartsWith("agents/models/", StringComparison.OrdinalIgnoreCase))) return;
            _active[slot] = (player.PlayerPawn.Raw, player.Team, current, target);
            pawn.SetModel(target);
        }
        catch (Exception ex)
        {
            if (target != null) _ready.Remove(target);
            log.LogWarning(ex, "Failed to change player model to {Model}", target);
        }
    }
}
