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

    internal const string Pyromancer = "models/wcs2/pyromancer/pyromancer.vmdl";
    private static readonly Dictionary<string, string> PyroAssets = new()
    {
        ["models/wcs2/pyromancer/pyromancer.vmdl_c"] = "C3FEB4FCCCD3CC4E5305E4E079EE3144EDA36A4E87FE39362DAAD6096BED714E",
        ["characters/models/darnias/hunk/materials/body.vmat_c"] = "50534AA2FB2BDA1817E555DB683C735B3771FCBD1742033E31BC193B9DE31905",
        ["characters/models/darnias/hunk/materials/body_color_png_c603aa2.vtex_c"] = "B0EF23441D69EEE2C286C738A4A69B40AFCE482CA2CA6250EBEAED0144830509",
        ["characters/models/darnias/hunk/materials/body_normal_png_2dc00571.vtex_c"] = "43220F5BE6C78AD815164056AE41C85DD45559B672EE0E672D02936B67C571BB",
        ["characters/models/darnias/hunk/materials/body_vmat_g_tmetalness_74080be.vtex_c"] = "2F013A581A04D8399433E77652E581D32C10601A6CA24365D37353841D46D909",
        ["characters/models/darnias/hunk/materials/equipment.vmat_c"] = "3277A9AC8EB38DE82ED35DF2616755FB93E5C9D45259D63BC57DBEA600B573C7",
        ["characters/models/darnias/hunk/materials/equipment_color_png_8f2e9483.vtex_c"] = "888F674CBACC6058F6720F190E6A35F79FA4DBE8AC696AE678D9AA557A9AFDE9",
        ["characters/models/darnias/hunk/materials/equipment_normal_png_48c7c9c2.vtex_c"] = "A19743B7DA0AF71F7899708253A544E41E514D705219501618B6C6B173C5659B",
        ["characters/models/darnias/hunk/materials/equipment_vmat_g_tmetalness_c5bfa302.vtex_c"] = "C2F81AE86CF3FF90FFAD867B9BD5AC0D3FDD673347D92BF0B2D433404B50F849",
        ["characters/models/darnias/hunk/materials/glass.vmat_c"] = "33B2FEEDF9E541FF6DF23E0CB797D9FEA6109474DF1349007D98EAA919BF4720",
        ["characters/models/darnias/hunk/materials/helmet.vmat_c"] = "4864AEA94761F88345EADDAF9EC222918C5D59347D5032D0CA1E5355B3B5F674",
        ["characters/models/darnias/hunk/materials/helmet_color_png_308c8c1d.vtex_c"] = "5833B7C67FBD01BAA6C24AB8897EDFED15927C77547A9811621494D83337C1B5",
        ["characters/models/darnias/hunk/materials/helmet_normal_png_163578e6.vtex_c"] = "34FE041B89D4DA45B034FEDDEA6686846BC17E4A43658039453CED1175EA56EF",
        ["characters/models/darnias/hunk/materials/helmet_vmat_g_tambientocclusion_c831e411.vtex_c"] = "F24CFDA018C43792F17D60B52F1010A3F9B1A4A6EF295637601664C470B501B7",
        ["characters/models/darnias/hunk/materials/helmet_vmat_g_tmetalness_ced8e8d6.vtex_c"] = "CE7A9729F9CDA581F597890ECECB6E731460A79DC4E1235E2DD9E244D9F9AC0C",
        ["characters/models/darnias/hunk/materials/vest.vmat_c"] = "2F9AE70F8DC1169784FE0B9FE09178210B8282C30F547A4E17A8D6B2D809D711",
        ["characters/models/darnias/hunk/materials/vest_color_png_1c07b198.vtex_c"] = "953902130A52CB406BBF68D719B4AA2AC2EC1E2AA19F2AF29B6839E86A4F0FBF",
        ["characters/models/darnias/hunk/materials/vest_normal_png_86c4101b.vtex_c"] = "20C94FB852FAB1CD7D3146812479A754A67A2BD86A837F62D56BADE0AF3A7C8E",
        ["characters/models/darnias/hunk/materials/vest_vmat_g_tmetalness_aadf9db5.vtex_c"] = "929D9907AE17AE6B7DFA38F0D1DF184BA908915B8EFBF535CC7CE281FAD1D138",
    };

    internal static string? Select(RaceDefinition? race, bool enabled, bool ready)
    {
        if (!enabled || !ready || race == null) return null;
        var model = race.PlayerModel ?? (race.Key switch
        {
            "fat_guy" => FatGuy,
            "pyromancer" => Pyromancer,
            "human_alliance" or "field_medic" => MetroCop,
            _ => null
        });
        return model is FatGuy or MetroCop or Pyromancer ? model : null;
    }

    internal static bool Verify(string path, string model = FatGuy)
    {
        if (model is not (FatGuy or MetroCop or Pyromancer) || !File.Exists(path)) return false;
        using var package = new Package();
        package.Read(path);
        foreach (var (name, hash) in model == Pyromancer ? PyroAssets : model == MetroCop ? MetroAssets : Assets)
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
    internal bool PyroReady => _ready.Contains(Pyromancer);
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
            foreach (var model in new[] { FatGuy, MetroCop, Pyromancer })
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

    internal void Apply(CCSPlayerController player, RaceDefinition? race, bool enabled, WcsConfig config, PlayerStateManager state, ILogger log)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        var target = Select(race, enabled, Ready);
        if (target != null && !_ready.Contains(target)) target = null;
        try
        {
            int slot = player.Slot;
            var tracked = _active.TryGetValue(slot, out var saved);
            if (tracked && saved.Pawn != player.PlayerPawn.Raw)
            {
                Forget(slot);
                tracked = false;
            }
            if (!tracked && target == null) return;
            if (player.Team is not (CsTeam.CounterTerrorist or CsTeam.Terrorist)) return;
            var current = pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState.ModelName;
            if (string.IsNullOrEmpty(current)) return;
            bool error = current.EndsWith("/error.vmdl", StringComparison.OrdinalIgnoreCase);
            // A live team switch may reuse the same pawn and keep its custom model.
            if (tracked && saved.Team != player.Team && (current == saved.Applied || error))
            {
                saved.Team = player.Team;
                saved.Original = player.Team == CsTeam.Terrorist
                    ? config.DefaultTAgentModel
                    : config.DefaultCtAgentModel;
                _active[slot] = saved;
            }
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
            if (target == null || error || current is FatGuy or MetroCop or Pyromancer ||
                !(current.StartsWith("characters/models/", StringComparison.OrdinalIgnoreCase) ||
                  current.StartsWith("agents/models/", StringComparison.OrdinalIgnoreCase))) return;
            pawn.SetModel(target);
            _active[slot] = (player.PlayerPawn.Raw, player.Team, current, target);
        }
        catch (Exception ex)
        {
            if (target != null) _ready.Remove(target);
            log.LogWarning(ex, "Failed to change player model to {Model}", target);
        }
        finally
        {
            state.SetModelTeam(player, pawn, _active.ContainsKey(player.Slot) ? player.Team : CsTeam.None);
        }
    }
}
