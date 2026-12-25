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
    internal const string MetroCop = "models/wcs2/metro_cop/metro_cop.vmdl";
    internal const string Pyromancer = "models/wcs2/pyromancer/pyromancer.vmdl";
    internal const string Undead = "models/wcs2/undead_scourge/undead_scourge.vmdl";

    // Race files keep their original paths. Verify both teams and their material dependencies together.
    private static readonly Dictionary<string, Dictionary<string, string>> Models = new()
    {
        [FatGuy] = new()
        {
            ["models/wcs2/fat_guy/fg_palette.vmat_c"] = "D9243CE984DA94C628542D5D9ACA2287D03D403CD60FAD5A20087AA5245F9EF5",
            ["models/wcs2/fat_guy/fg_palette_tga_a03d873d.vtex_c"] = "66EA82CD2249B6CC4D1817ADB102004AC8056DB645EC7A35F764AA440448BC4A",
            ["models/wcs2/fat_guy/fg_palette_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/fat_guy/fg_palette_vmat_g_tnormal_affe109c.vtex_c"] = "91252F923D0DCA94925F4635909D4B059F203310A6CE36F45B475FB2065C4BC6",
            ["models/wcs2/teams/fat_guy_ct.vmdl_c"] = "7EC009BC9B216F74F127B93C4692B10156264633B5CF87A33EABF004D65BC212",
            ["models/wcs2/teams/fat_guy_t.vmdl_c"] = "AA2463F9E8117CAC6FD9F7573FA39097E0C8812030329116FB2764F52B2E772F",
            ["models/wcs2/teams/shorts_ct.vmat_c"] = "7ED91DB3C345B3F1158A8DFCA8FEC1D0755A4DD1ACDB29023F8F803521295852",
            ["models/wcs2/teams/shorts_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/teams/shorts_ct_vmat_g_tnormal_51b72b19.vtex_c"] = "BE876F6E82EE6041D47624A57EBAEF0D385283863C7E43757403840227FB4890",
            ["models/wcs2/teams/shorts_t.vmat_c"] = "FCCCBFA04023E61309524C890E03DCA8DC294EF7F4BE9C7E4BCEED91A30D8227",
            ["models/wcs2/teams/shorts_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/teams/shorts_t_vmat_g_tnormal_51b72b19.vtex_c"] = "BE876F6E82EE6041D47624A57EBAEF0D385283863C7E43757403840227FB4890",
            ["models/wcs2/teams/team_white_png_4a78ff9e.vtex_c"] = "6C065D6A50688DE78B492139ED090DF5B4195503B370D0B7347A0BE17FBDAE27",
            ["models/wcs2/teams/trim_ct.vmat_c"] = "4A0791D7B7DDEF7FF1820A4139F33E10092E3738D2BB17523F6285B6B464651B",
            ["models/wcs2/teams/trim_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/teams/trim_ct_vmat_g_tnormal_51b72b19.vtex_c"] = "BE876F6E82EE6041D47624A57EBAEF0D385283863C7E43757403840227FB4890",
            ["models/wcs2/teams/trim_t.vmat_c"] = "75A71ECA7AEF8A88908941C4F2E5412A5FCAB2FE3526C37AEE922E70877DD0D5",
            ["models/wcs2/teams/trim_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/teams/trim_t_vmat_g_tnormal_51b72b19.vtex_c"] = "BE876F6E82EE6041D47624A57EBAEF0D385283863C7E43757403840227FB4890",
        },
        [MetroCop] = new()
        {
            ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1.vmat_c"] = "1C40A16C4776E1023FD49622FC250FFD781A1FDA659E312D1DB58F0DFAA4FFC4",
            ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_jpg_7672147f.vtex_c"] = "379FE92BE89AB605DB3C64CC53CDF1417CAC6EE6F3D4CCCF62E579582C7CE361",
            ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_vmat_g_tambientocclusion_7ea7e761.vtex_c"] = "BBDACCE35C32852EF702B369B405C4E23EFDF27DDE9505841BCFC15192B9A324",
            ["characters/models/kolka/metro_cop/mat/metro_body_colorout_1_vmat_g_tmetalness_1081f06e.vtex_c"] = "729736B53654FF5F79D0565493A436FA5EA755C1E232367B8B450BE94A647E34",
            ["characters/models/kolka/metro_cop/mat/metro_body_normalout_1_jpg_bd6e7381.vtex_c"] = "D351AF1854FA42CA6E37E75F97C99CBA854406B65E08884F3B324274A2989FA2",
            ["models/wcs2/teams/mask_ct.vmat_c"] = "A46CB8746526B319C1DC5835ABEFD7D99692C5F0A694C6C3A6EAAF60A5C930F8",
            ["models/wcs2/teams/mask_ct_vmat_g_tambientocclusion_a2ce1828.vtex_c"] = "B523EA16058310887852C2E098843D3232B6D63905FEAF05BB388A8936B2B8F3",
            ["models/wcs2/teams/mask_n_png_27e997f8.vtex_c"] = "790CDDEDC7D12EF86CCC677C2EAA986CD558BDEC293E8CB2E14556F665C83C70",
            ["models/wcs2/teams/mask_png_c7c72078.vtex_c"] = "84D2BA195C9EFDCF90148ECC975459A8CC66E91793B18B1A9588C4D0A1A73549",
            ["models/wcs2/teams/mask_self_png_91ce1fcf.vtex_c"] = "93FDD3BC05BD93D0D01742F71789C0F743FF3ED763004E4E1AADB81FB00E55A7",
            ["models/wcs2/teams/mask_t.vmat_c"] = "5034771BDE4237A423279ECEBC65D93086E2A4BA4CB03593B3B60FB46B752AF9",
            ["models/wcs2/teams/mask_t_vmat_g_tambientocclusion_a2ce1828.vtex_c"] = "B523EA16058310887852C2E098843D3232B6D63905FEAF05BB388A8936B2B8F3",
            ["models/wcs2/teams/metro_cop_ct.vmdl_c"] = "E3EE30962DAF17E709EA78577687F60B06A58B47940E49427F82116965E1DB7E",
            ["models/wcs2/teams/metro_cop_t.vmdl_c"] = "CE365AE4D4ED44FD1E01C77F1733960503DE91D3B06D6F27DFF2420DE820ACBB",
            ["models/wcs2/teams/metro_ct.vmat_c"] = "FF4F08A18F3D3AE92F8DB8CE90A819B5A776F1025A10FAF792DC0BC056A6E151",
            ["models/wcs2/teams/metro_ct_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/metro_n_png_53dec06b.vtex_c"] = "E5ED47CAC95402560B8A057C373D0FDBA8831D2E76EAA911C867B532EE36CCB6",
            ["models/wcs2/teams/metro_png_3469b704.vtex_c"] = "8D29C857FD1F57506B54379F59E786E5DC5D0AA93D27B7719E62E7629EC5535E",
            ["models/wcs2/teams/metro_t.vmat_c"] = "B55F4AD6826D6D4C3EF319596BFD669AF35C2B1482FA16B1AA9AC8DDD00661CF",
            ["models/wcs2/teams/metro_t_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
        },
        [Pyromancer] = new()
        {
            ["characters/models/darnias/hunk/materials/body.vmat_c"] = "50534AA2FB2BDA1817E555DB683C735B3771FCBD1742033E31BC193B9DE31905",
            ["characters/models/darnias/hunk/materials/body_color_png_c603aa2.vtex_c"] = "B0EF23441D69EEE2C286C738A4A69B40AFCE482CA2CA6250EBEAED0144830509",
            ["characters/models/darnias/hunk/materials/body_normal_png_2dc00571.vtex_c"] = "43220F5BE6C78AD815164056AE41C85DD45559B672EE0E672D02936B67C571BB",
            ["characters/models/darnias/hunk/materials/body_vmat_g_tmetalness_74080be.vtex_c"] = "2F013A581A04D8399433E77652E581D32C10601A6CA24365D37353841D46D909",
            ["characters/models/darnias/hunk/materials/equipment.vmat_c"] = "3277A9AC8EB38DE82ED35DF2616755FB93E5C9D45259D63BC57DBEA600B573C7",
            ["characters/models/darnias/hunk/materials/equipment_color_png_8f2e9483.vtex_c"] = "888F674CBACC6058F6720F190E6A35F79FA4DBE8AC696AE678D9AA557A9AFDE9",
            ["characters/models/darnias/hunk/materials/equipment_normal_png_48c7c9c2.vtex_c"] = "A19743B7DA0AF71F7899708253A544E41E514D705219501618B6C6B173C5659B",
            ["characters/models/darnias/hunk/materials/equipment_vmat_g_tmetalness_c5bfa302.vtex_c"] = "C2F81AE86CF3FF90FFAD867B9BD5AC0D3FDD673347D92BF0B2D433404B50F849",
            ["characters/models/darnias/hunk/materials/helmet.vmat_c"] = "4864AEA94761F88345EADDAF9EC222918C5D59347D5032D0CA1E5355B3B5F674",
            ["characters/models/darnias/hunk/materials/helmet_color_png_308c8c1d.vtex_c"] = "5833B7C67FBD01BAA6C24AB8897EDFED15927C77547A9811621494D83337C1B5",
            ["characters/models/darnias/hunk/materials/helmet_normal_png_163578e6.vtex_c"] = "34FE041B89D4DA45B034FEDDEA6686846BC17E4A43658039453CED1175EA56EF",
            ["characters/models/darnias/hunk/materials/helmet_vmat_g_tambientocclusion_c831e411.vtex_c"] = "F24CFDA018C43792F17D60B52F1010A3F9B1A4A6EF295637601664C470B501B7",
            ["characters/models/darnias/hunk/materials/helmet_vmat_g_tmetalness_ced8e8d6.vtex_c"] = "CE7A9729F9CDA581F597890ECECB6E731460A79DC4E1235E2DD9E244D9F9AC0C",
            ["models/wcs2/teams/glass_ct.vmat_c"] = "FD1CBD8C9494CD2568CE3244BCCC52D72D42A945D36E5A0986139E71F4B519B1",
            ["models/wcs2/teams/glass_t.vmat_c"] = "2BB4EF8CA8E85EA54C21BB1B6213E5B0BCEADA3384EEE76EA27D6396542F06A5",
            ["models/wcs2/teams/pyromancer_ct.vmdl_c"] = "3BBE06E6F035FD553E2BD7C3575E1C1FD6B66795ADAC06D844DE246028DC8D23",
            ["models/wcs2/teams/pyromancer_t.vmdl_c"] = "22C3BB88B4E56F4E391DF35C2A530FEE13B0F0EE24BCC8AB4B18073CA883B1BB",
            ["models/wcs2/teams/shell_ct.vmat_c"] = "FEB16FABB3C95B3C9C028C155955134719FD5A1192EE9150043E7E0CCC9CF84E",
            ["models/wcs2/teams/shell_ct_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/shell_n_png_9310692e.vtex_c"] = "FD32E66CD4279F30FADD615A7709113D2D5A44937E2135911DACF6184C0AB686",
            ["models/wcs2/teams/shell_png_eb31dd39.vtex_c"] = "82C327588CA967A344513D4692C1BDBA013AA298915C204AD4F93256AE65DC10",
            ["models/wcs2/teams/shell_t.vmat_c"] = "32950E5EAA0E3ABBC23FCBBB46981D70CCC56691072BF392CABE44112988AC5D",
            ["models/wcs2/teams/shell_t_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/team_white_png_4a78ff9e.vtex_c"] = "6C065D6A50688DE78B492139ED090DF5B4195503B370D0B7347A0BE17FBDAE27",
            ["models/wcs2/teams/vest_ct.vmat_c"] = "663CFF6D6C7044719216CB272E2BBC345D2C8AD73523EC2F5696A7F660C6C00C",
            ["models/wcs2/teams/vest_ct_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/vest_n_png_b67dc4b4.vtex_c"] = "FEF9BC67BA7A3C089438BBDD189A2D46E51B85A5964740C40173888665F68603",
            ["models/wcs2/teams/vest_png_8a208f1f.vtex_c"] = "11D6627455871FF21321828BC92A0DC1E585A40FFE31A6CB762FFAFE7C902092",
            ["models/wcs2/teams/vest_t.vmat_c"] = "B453724C406334B4327BD852F4CBF330CA3BD9C0C5548627AD88DAA970F249C0",
            ["models/wcs2/teams/vest_t_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
        },
        [Undead] = new()
        {
            ["models/wcs2/teams/bone_ao_png_29ee9e72.vtex_c"] = "D4780A614C83DAC2FBC80EDB051809E8371BA7C6D78B3144456984CFEC9B7D1E",
            ["models/wcs2/teams/bone_ct.vmat_c"] = "BA355F0194969F292C2F6840F7BC5C63484B947B7E4749123B23E2015EE6F3E8",
            ["models/wcs2/teams/bone_ct_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/bone_n_png_eaa0c669.vtex_c"] = "C3DDF36945F6DE7D602E5CE177196C25EEF6023709539FAB06FA4C9A79F69073",
            ["models/wcs2/teams/bone_png_722eca26.vtex_c"] = "C0AF8AE8721D279F83900647C1A763668A891962D10C6685C0595CA949E934B4",
            ["models/wcs2/teams/bone_t.vmat_c"] = "3520B454316744D4FE21D0F8270924D53B0D9992AB8BBAEF3AD7658EF51E4DF1",
            ["models/wcs2/teams/bone_t_vmat_g_tmetalness_4e85288d.vtex_c"] = "335F1DDEE01AFF761A66D1A45EA573BC701910AA860CA0DEACA71E80C0DB7C9C",
            ["models/wcs2/teams/undead_scourge_ct.vmdl_c"] = "C301F567A1601D18DEAE18E4972CFBE9B34B5071A3AEC9C7725DE5C626CD1D61",
            ["models/wcs2/teams/undead_scourge_t.vmdl_c"] = "1F06DA00940B45AD56449D63E9666E8C34BD45CF8AD97B35047B0A579567BDBF",
        },
    };

    internal static string? TeamModel(string? model, CsTeam team)
    {
        if (model == null || !Models.ContainsKey(model)) return null;
        var name = Path.GetFileNameWithoutExtension(model);
        return team switch
        {
            CsTeam.Terrorist => $"models/wcs2/teams/{name}_t.vmdl",
            CsTeam.CounterTerrorist => $"models/wcs2/teams/{name}_ct.vmdl",
            _ => null
        };
    }

    internal static string? Select(RaceDefinition? race, bool enabled, bool ready)
    {
        if (!enabled || !ready || race == null) return null;
        var model = race.PlayerModel ?? (race.Key switch
        {
            "fat_guy" => FatGuy,
            "pyromancer" => Pyromancer,
            "undead_scourge" => Undead,
            "human_alliance" or "field_medic" => MetroCop,
            _ => null
        });
        return model != null && Models.ContainsKey(model) ? model : null;
    }

    internal static bool Verify(string path, string model = FatGuy)
    {
        if (!Models.TryGetValue(model, out var assets) || !File.Exists(path)) return false;
        using var package = new Package();
        package.Read(path);
        foreach (var (name, hash) in assets)
        {
            var entry = package.FindEntry(name);
            if (entry == null || entry.TotalLength > 8 * 1024 * 1024) return false;
            package.ReadEntry(entry, out var data, true);
            if (Convert.ToHexString(SHA256.HashData(data)) != hash) return false;
        }
        return true;
    }

    private readonly Dictionary<int, (uint Pawn, CsTeam Team, string Original, string Applied, string BaseModel)> _active = new();
    private readonly HashSet<string> _ready = new();
    internal bool Ready => _ready.Count > 0;
    internal bool FatReady => _ready.Contains(FatGuy);
    internal bool UndeadReady => _ready.Contains(Undead);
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
            foreach (var model in Models.Keys)
            {
                try
                {
                    if (!Verify(file, model))
                    {
                        log.LogWarning("Missing or outdated assets for {Model} at {Path}. Keeping default agents.", model, file);
                        continue;
                    }
                    add(TeamModel(model, CsTeam.Terrorist)!);
                    add(TeamModel(model, CsTeam.CounterTerrorist)!);
                    _ready.Add(model);
                }
                catch (Exception ex) { log.LogWarning(ex, "Unable to precache {Model}", model); }
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Custom model unavailable. Keeping default agents."); }
    }

    internal bool NeedsUpdate => Ready || _active.Count != 0;

    internal void Apply(CCSPlayerController player, RaceDefinition? race, bool enabled, WcsConfig config, ILogger log)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        var model = Select(race, enabled, Ready);
        var target = model != null && _ready.Contains(model) ? TeamModel(model, player.Team) : null;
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
                if (error) _ready.Remove(saved.BaseModel);
                if (target == null || error)
                {
                    pawn.SetModel(saved.Original);
                    Forget(slot);
                }
                else if (target != current)
                {
                    pawn.SetModel(target);
                    _active[slot] = (saved.Pawn, saved.Team, saved.Original, target, model!);
                }
                return;
            }
            if (tracked) Forget(slot);
            if (target == null || error || Models.ContainsKey(current) ||
                !(current.StartsWith("characters/models/", StringComparison.OrdinalIgnoreCase) ||
                  current.StartsWith("agents/models/", StringComparison.OrdinalIgnoreCase))) return;
            pawn.SetModel(target);
            _active[slot] = (player.PlayerPawn.Raw, player.Team, current, target, model!);
        }
        catch (Exception ex)
        {
            if (model != null) _ready.Remove(model);
            log.LogWarning(ex, "Failed to change player model to {Model}", target);
        }
    }
}
