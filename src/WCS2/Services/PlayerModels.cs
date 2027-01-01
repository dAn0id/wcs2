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

    internal const string Barbarian = "models/wcs2/barbarian/barbarian.vmdl";
    internal const string ArchonSorcerer = "models/wcs2/archon_sorcerer/archon_sorcerer.vmdl";
    // Logical race key only. No neutral Cryomancer model is shipped.
    internal const string Cryomancer = "models/wcs2/cryomancer/cryomancer.vmdl";

    // Keep out of the active Models registry until both public Workshop VPKs are confirmed.
    internal static readonly Dictionary<string, string> CryomancerAssets = new()
    {
        ["models/wcs2/cryomancer/blue_png_56a221da.vtex_c"] = "890357CAE855E94D3F6FCF408F578DA7170243788291F4B21B892C396B1EFFBF",
        ["models/wcs2/cryomancer/color_png_6e695e85.vtex_c"] = "E64037EDDE87F541A18D0516106742E1A666D12DEAF3E9710836785A605E9253",
        ["models/wcs2/cryomancer/cryomancer_ct_vmat_g_tambientocclusion_97237f2a.vtex_c"] = "806FC0C775E67257AFAB5159DD222821E5AEC6ACF7C79FF058505AA729CB0036",
        ["models/wcs2/cryomancer/cryomancer_ct.vmat_c"] = "3EB2F4D5DA604D0164C3AEF4EC45B7B22B778413A2FCB4EDDC6FD189799413DA",
        ["models/wcs2/cryomancer/cryomancer_ct.vmdl_c"] = "1837C494CFB2F4765BC5E5DAB32EBC6E4782C9344BDCF6A8A62B2044E2155264",
        ["models/wcs2/cryomancer/cryomancer_t_vmat_g_tambientocclusion_97237f2a.vtex_c"] = "806FC0C775E67257AFAB5159DD222821E5AEC6ACF7C79FF058505AA729CB0036",
        ["models/wcs2/cryomancer/cryomancer_t.vmat_c"] = "852047D4B9015253B7342209D46984F6F32A4DC5C1F60689126AD992352B3D2E",
        ["models/wcs2/cryomancer/cryomancer_t.vmdl_c"] = "FEA451D7025082CE37B5949D75E1168F7B3157BB96A2349BC1C2FD83BE2F3E03",
        ["models/wcs2/cryomancer/metal_png_86ffb532.vtex_c"] = "393F29FEF40D8B64C862CC7AC89FA95F3A0727D95AF00D9BE5FAF498BCA07F25",
        ["models/wcs2/cryomancer/normal_png_bab18df2.vtex_c"] = "04F26A8E8B6FFE01BA27FF5B61CB2B7FF0C68DAB340064E433016170C73F254C",
    };

    // Race files keep their original paths. Verify both teams and their material dependencies together.
    internal static readonly Dictionary<string, Dictionary<string, string>> Models = new()
    {
        [Barbarian] = new()
        {
            ["models/wcs2/barbarian/back.vmat_c"] = "1DFF23AE7BC885424D9805299B952C5F89B20E7609155D496AC752D87404A2F9",
            ["models/wcs2/barbarian/back_png_dc179cca.vtex_c"] = "55837DE54E1001C32B45A1A6710E64D8039857212683CC716509310C8EDE940E",
            ["models/wcs2/barbarian/back_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/back_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/barbarian.vmdl_c"] = "8D69DFF2324E6BAFE293330209C25ECE102EB7CC5050AA2CF14BF91B47215BA5",
            ["models/wcs2/barbarian/barbarian_ct.vmdl_c"] = "48EEAD40BB30C5DF164372112B21E5A0376DC1F456F043E56900542EB45EE3B4",
            ["models/wcs2/barbarian/barbarian_t.vmdl_c"] = "D6653535D8A87D2A009B9565D930FA3E6FA43F13FC8972F502047518808BE4C3",
            ["models/wcs2/barbarian/front.vmat_c"] = "C5B2653A6810CC954BBEBDDF482C14ED460457B9CC4B3376F936D98BD58844D3",
            ["models/wcs2/barbarian/front_png_6f94ad20.vtex_c"] = "70A72C433766CF8C2CBAFFC99C4CA94754E548171C9B75D5AE1EE0ED941151DB",
            ["models/wcs2/barbarian/front_team.vmat_c"] = "F79C1DDFA86C44629D164FD8122B795818E231CE641F2890070B31BF5F1BA719",
            ["models/wcs2/barbarian/front_team_ct.vmat_c"] = "5CEFAA38B267FEF0D6727E13CF7D1F2C72C324986604E858D9DA8B99975CDF48",
            ["models/wcs2/barbarian/front_team_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/front_team_ct_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/front_team_t.vmat_c"] = "9845384225016AC03EE29FB8CB9A9060EA3F928DE000DB44154BCAC8C5DF7405",
            ["models/wcs2/barbarian/front_team_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/front_team_t_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/front_team_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/front_team_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/front_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/front_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/right_png_a659a8f6.vtex_c"] = "8F411C8AE777395186BD4F8184B3E89774947EF07C8E17C7B09D1231A3052F23",
            ["models/wcs2/barbarian/right_team.vmat_c"] = "7FC9F6DC2713143B73A4C81BD7EB3D761847AB895990CEA1497EE15B60495D13",
            ["models/wcs2/barbarian/right_team_ct.vmat_c"] = "1C21DDB01E25E45FDA03B0FCDC45C708EAD86F76CE67698CCBA568AF106C394E",
            ["models/wcs2/barbarian/right_team_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/right_team_ct_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/right_team_t.vmat_c"] = "ABDF25D1A2C5AB6D0068E20E90F1366AAEC2110B6B0C74798F984E2DE794A4FC",
            ["models/wcs2/barbarian/right_team_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/right_team_t_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/barbarian/right_team_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/barbarian/right_team_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
        },
        [ArchonSorcerer] = new()
        {
            ["models/wcs2/archon_sorcerer/angle.vmat_c"] = "D29DD06CA5F57C8A7589420DF62E4AFC5BEA0692B54DE0C1FEB13907FB11C61F",
            ["models/wcs2/archon_sorcerer/angle_png_610300e8.vtex_c"] = "4BC9E8F3BD46E3DC1FDC79F83A66178A843B8EA214B08D3554DD86A0C5ECCC04",
            ["models/wcs2/archon_sorcerer/angle_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/angle_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/archon_sorcerer.vmdl_c"] = "32416B1FB366DA171F17142F59682AF856E10948170B12FBC61A0402DC60FAFE",
            ["models/wcs2/archon_sorcerer/archon_sorcerer_ct.vmdl_c"] = "3C88E9C73C1DE52E72850623BAB97A6BBFFFB473917E0C83008F837AADF78F1A",
            ["models/wcs2/archon_sorcerer/archon_sorcerer_t.vmdl_c"] = "E46F4F46E2BCBE7AF76ED37BE670407730F76C2E00B5F284DE2B00BAE2729B50",
            ["models/wcs2/archon_sorcerer/back.vmat_c"] = "BF4E45ACE4E477717A407BDDEC647F935D86B1543C048BD008B0776BD829C1A1",
            ["models/wcs2/archon_sorcerer/back_png_88bc459d.vtex_c"] = "3553E648B893EE3556EE3663FA650B2C8D63EDE869643DBB7ECF649DAC1123D2",
            ["models/wcs2/archon_sorcerer/back_team.vmat_c"] = "E84895E7C516E40BAD96C839C7A0F5E01AC02FFDE1B6BAEC30A2D433B537EAD0",
            ["models/wcs2/archon_sorcerer/back_team_ct.vmat_c"] = "7074E1B6741684E38A424C191299CA697D9EB43A47910B0BEA08237BB7B24A98",
            ["models/wcs2/archon_sorcerer/back_team_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/back_team_ct_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/back_team_t.vmat_c"] = "B79057E162DA29E3D4FC02C6522A10FD74234409E0332D27AA8AEE6AAC06729F",
            ["models/wcs2/archon_sorcerer/back_team_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/back_team_t_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/back_team_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/back_team_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/back_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/back_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/front.vmat_c"] = "E2DA9FD6AF0364EDC22B9B280E98F742B787BF0A6C49475F4B187E86EAE5C203",
            ["models/wcs2/archon_sorcerer/front_png_bb4c3bac.vtex_c"] = "6173CBDF8158C1C7D64056493390DAB667A0E34194A9B46F54E37478D397113A",
            ["models/wcs2/archon_sorcerer/front_team.vmat_c"] = "A4F80C9B7EC807B09025F5320FFDCA09818851195204B66099FF19BC9B3EC331",
            ["models/wcs2/archon_sorcerer/front_team_ct.vmat_c"] = "AC02EBAA800CD07AFBF4F25B1B20B95BBB363463D5DD1C5BD3FE6C6A4205A0FC",
            ["models/wcs2/archon_sorcerer/front_team_ct_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/front_team_ct_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/front_team_t.vmat_c"] = "E23351AAB41A4FE4F41D6C2B920563CD356A862ADFE8C6AF356F431CAE552AB0",
            ["models/wcs2/archon_sorcerer/front_team_t_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/front_team_t_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/front_team_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/front_team_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/front_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/front_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/left.vmat_c"] = "7FBE1467640B93D3C69C3AAC10728817DDAD45A35709ADEB10AF24068C61077D",
            ["models/wcs2/archon_sorcerer/left_png_95c15324.vtex_c"] = "1AF65ECA110F99EBBDC3BE4A64E936BB4E2371FE7D5739F7B571891826EFC825",
            ["models/wcs2/archon_sorcerer/left_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/left_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
            ["models/wcs2/archon_sorcerer/side.vmat_c"] = "919A22202E45AE727D55DF815263C5ED8A31BDDD483489F22D98820361F4D3A1",
            ["models/wcs2/archon_sorcerer/side_png_b3787cf9.vtex_c"] = "628239C353814FA60DE9C830D5BDFE24B5E3AA7C6342A57FE23E23AD400B3232",
            ["models/wcs2/archon_sorcerer/side_vmat_g_tmetalness_aa9f6457.vtex_c"] = "6D0ED8AB8989648E65F278F7524E83994E2AE24B57978CF18D46540822781BD8",
            ["models/wcs2/archon_sorcerer/side_vmat_g_tnormal_e207fc49.vtex_c"] = "91867142D02B9AE867C944FC0353FC2D1CE6DD4E8B20E58E825736C37591DAC8",
        },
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
        if (model == null || (model != Cryomancer && !Models.ContainsKey(model))) return null;
        var name = Path.GetFileNameWithoutExtension(model);
        var folder = model is Barbarian or ArchonSorcerer or Cryomancer ? name : "teams";
        return team switch
        {
            CsTeam.Terrorist => $"models/wcs2/{folder}/{name}_t.vmdl",
            CsTeam.CounterTerrorist => $"models/wcs2/{folder}/{name}_ct.vmdl",
            _ => null
        };
    }

    internal static string? Select(RaceDefinition? race, bool enabled, bool ready)
    {
        if (!enabled || !ready || race == null) return null;
        var model = race.PlayerModel ?? (race.Key switch
        {
            "cryomancer" => Cryomancer,
            "barbarian" => Barbarian,
            "archon_sorcerer" => ArchonSorcerer,
            "fat_guy" => FatGuy,
            "pyromancer" => Pyromancer,
            "undead_scourge" => Undead,
            "human_alliance" or "field_medic" => MetroCop,
            _ => null
        });
        if (model == Cryomancer && race.Key != "cryomancer") return null;
        return model != null && Models.ContainsKey(model) ? model : null;
    }

    internal static bool Verify(string path, string model = FatGuy)
    {
        return Models.TryGetValue(model, out var assets) && VerifyPackage(path, assets);
    }

    internal static bool VerifyPackage(string path, IReadOnlyDictionary<string, string> assets)
    {
        if (!File.Exists(path)) return false;
        using var package = new Package();
        package.Read(path);
        return VerifyEntries(assets, name =>
        {
            var entry = package.FindEntry(name);
            if (entry == null) return (false, 0L, null);
            if (entry.TotalLength > 8 * 1024 * 1024) return (true, (long)entry.TotalLength, null);
            package.ReadEntry(entry, out var data, true);
            return (true, (long)entry.TotalLength, Convert.ToHexString(SHA256.HashData(data)));
        });
    }

    // Every manifest asset must be present, within the size cap and hash-exact;
    // the first failure rejects the whole model (a partially matching package
    // would render broken materials in game).
    internal static bool VerifyEntries(IReadOnlyDictionary<string, string> assets,
        Func<string, (bool Present, long Length, string? Hash)> lookup)
    {
        foreach (var (name, hash) in assets)
        {
            var entry = lookup(name);
            if (!entry.Present || entry.Length > 8 * 1024 * 1024) return false;
            if (entry.Hash != hash) return false;
        }
        return true;
    }

    private readonly Dictionary<int, (uint Pawn, CsTeam Team, string Original, string Applied, string BaseModel)> _active = new();
    private readonly HashSet<string> _ready = new();
    private readonly HashSet<string> _requested = new();
    private readonly HashSet<string> _onDisk = new();
    private readonly Dictionary<string, string> _failures = new();
    private bool _mountRequested, _checked;
    private int _generation;
    private string? _lastWarning;
    internal bool Ready => _ready.Count > 0;
    private readonly Dictionary<int, ModelChangeWindow> _windows = new();

    internal void BeginSpawn(int slot, uint pawn, CsTeam team, float now) =>
        _windows[slot] = new ModelChangeWindow(pawn, team, now);

    internal void Forget(int slot)
    {
        _active.Remove(slot);
        _windows.Remove(slot);
    }

    internal void Reset()
    {
        _generation++;
        _active.Clear();
        _windows.Clear();
        _ready.Clear();
        _onDisk.Clear();
        _requested.Clear();
        _failures.Clear();
        _mountRequested = _checked = false;
        _lastWarning = null;
    }

    private static bool MountedByConfig() =>
        HumanRift.ServerMountRequested(ConVar<string>.Find("mm_extra_addons")?.Value);

    private static string PackagePath()
    {
        var bin = Path.GetDirectoryName(Environment.ProcessPath) ?? throw new InvalidOperationException("No CS2 path");
        return PackagePathIn(bin);
    }

    // The split "_dir.vpk" index is preferred; the single-file package is the
    // fallback when no _dir index exists on disk.
    internal static string PackagePathIn(string binDirectory)
    {
        var root = Path.Combine(binDirectory, "steamapps", "workshop", "content", "730", WorkshopMigration.Item);
        var file = Path.Combine(root, WorkshopMigration.Item + "_dir.vpk");
        return File.Exists(file) ? file : Path.Combine(root, WorkshopMigration.Item + ".vpk");
    }

    internal void Precache(Action<string> add, ILogger log) =>
        Precache(add, log, MountedByConfig, PackagePath);

    // Mount state and package location are injected for tests; production
    // reads both from the live server. Both are evaluated inside the try so
    // a failing native read also just keeps the default agents.
    internal void Precache(Action<string> add, ILogger log, Func<bool> mounted, Func<string> packagePath)
    {
        Reset();
        try
        {
            if (!mounted()) return;
            RegisterModels(packagePath(), add, log);
        }
        catch (Exception ex) { log.LogWarning(ex, "Custom model unavailable. Keeping default agents."); }
    }

    internal void RegisterModels(string file, Action<string> add, ILogger log) =>
        RegisterModels(add, log, model => Verify(file, model));

    // Only hash-verified models are precached (both team variants) and
    // requested for the engine probe; one model's failure (unreadable
    // package, precache error) never blocks the others.
    internal void RegisterModels(Action<string> add, ILogger log, Func<string, bool> verify)
    {
        _mountRequested = true;
        foreach (var model in Models.Keys)
        {
            try
            {
                if (!verify(model)) continue;
                _onDisk.Add(model);
                add(TeamModel(model, CsTeam.Terrorist)!);
                add(TeamModel(model, CsTeam.CounterTerrorist)!);
                RequestModel(model);
            }
            catch (Exception ex) { log.LogWarning(ex, "Unable to precache {Model}", model); }
        }
    }

    // Marks a verified model as precache-requested so CheckEngine probes it.
    internal void RequestModel(string model)
    {
        _mountRequested = true;
        _requested.Add(model);
    }

    // The resource manifest accepts unresolved paths. Check the spawned entity before
    // allowing either team to use this model. Remove it in the same server frame.
    private static bool Probe(string path) => ExecuteProbe(path,
        create: () => Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic_override"),
        isValid: prop => prop.IsValid,
        spawn: prop =>
        {
            // SetModel before spawn triggers CS2's EF_IN_STAGING_LIST assertion.
            using var keys = new CEntityKeyValues();
            keys.SetString("model", path);
            prop.DispatchSpawn(keys);
        },
        readState: prop =>
        {
            prop.Render = System.Drawing.Color.Transparent;
            var state = prop.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState;
            return state == null ? null : (state.ModelName, state.Model.Value);
        },
        remove: prop => prop.Remove());

    // Probe lifecycle: an uncreatable probe is an error (the caller logs it
    // as "probe error"), a prop dying during spawn simply fails the model,
    // and the probe entity is always removed again in the same frame.
    internal static bool ExecuteProbe<T>(string path, Func<T?> create, Func<T, bool> isValid,
        Action<T> spawn, Func<T, (string? Resolved, ulong Handle)?> readState, Action<T> remove)
        where T : class
    {
        var prop = create();
        if (prop == null || !isValid(prop))
            throw new InvalidOperationException("Cannot create model probe");
        try
        {
            spawn(prop);
            if (!isValid(prop)) return false;
            return readState(prop) is { } state && Matches(path, state.Resolved, state.Handle);
        }
        finally { if (isValid(prop)) remove(prop); }
    }

    internal static bool Matches(string path, string? resolved, ulong handle) =>
        handle != 0 && handle != ulong.MaxValue && string.Equals(path, resolved, StringComparison.OrdinalIgnoreCase);

    internal void CheckEngine(Func<string, bool> probe, ILogger log)
    {
        _checked = true;
        foreach (var model in _requested)
        {
            if (_ready.Contains(model) || _failures.GetValueOrDefault(model) == "runtime error") continue;
            try
            {
                bool t = probe(TeamModel(model, CsTeam.Terrorist)!);
                bool ct = probe(TeamModel(model, CsTeam.CounterTerrorist)!);
                if (t && ct)
                {
                    _ready.Add(model);
                    _failures.Remove(model);
                }
                else _failures[model] = t ? "CT" : ct ? "T" : "T+CT";
            }
            catch (Exception ex)
            {
                _failures[model] = "probe error";
                log.LogWarning(ex, "Unable to test {Model}", model);
            }
        }
    }

    // A MultiAddonManager download can finish after the map's precache window.
    // Rechecking the VPK never makes a model eligible on the current map.
    internal void CheckAfterStart(ILogger log, bool retry, bool report) =>
        CheckAfterStart(log, retry, report, MountedByConfig(), Probe,
            model => Verify(PackagePath(), model),
            marshal: action => Server.NextWorldUpdate(action),
            runAsync: action => _ = Task.Run(action));

    // Mount/probe/verify/marshal are injected for tests; production wires the
    // live ConVar, entity probe, VPK verification and world-update marshal.
    internal void CheckAfterStart(ILogger log, bool retry, bool report, bool mounted,
        Func<string, bool> probe, Func<string, bool> verify,
        Action<Action> marshal, Action<Action> runAsync)
    {
        bool previouslyMounted = _mountRequested;
        _mountRequested = mounted;
        if (!_mountRequested)
        {
            _checked = true;
            _ready.Clear();
            if (report) Warn(log);
            return;
        }
        if (!previouslyMounted) _checked = false;
        if (!_checked || retry) CheckEngine(probe, log);
        if (_onDisk.Count == Models.Count)
        {
            if (report) Warn(log);
            return;
        }
        var generation = _generation;
        var pending = Models.Keys.Except(_onDisk).ToArray();
        runAsync(() =>
        {
            var found = new List<string>();
            foreach (var model in pending)
            {
                try { if (verify(model)) found.Add(model); }
                catch (Exception ex) { log.LogDebug(ex, "Workshop package unavailable for {Model}", model); }
            }
            marshal(() =>
            {
                if (generation != _generation) return;
                _onDisk.UnionWith(found);
                if (report || found.Count > 0) Warn(log);
            });
        });
    }

    internal string Status =>
        $"ready={_ready.Count == Models.Count} models={_ready.Count}/{Models.Count} requested={_requested.Count} verifiedModels={_onDisk.Count}";

    internal string Detail => string.Join(" ", Models.Keys.Select(m =>
        Path.GetFileNameWithoutExtension(m) + "=" + (_ready.Contains(m) ? "OK" :
        _failures.TryGetValue(m, out var failure) ? "failed:" + failure : _requested.Contains(m) ? "pending" :
        _onDisk.Contains(m) ? "next-map" : "unverified")));

    internal string Advice => AdviceFor(_mountRequested, _checked, _onDisk.Count < Models.Count,
        _onDisk.Count > _requested.Count, _failures.Values.Any(f => f != "probe error"),
        _failures.ContainsValue("probe error"));

    internal static string AdviceFor(bool mounted, bool tested, bool missing, bool late, bool failed, bool probeError)
    {
        if (!tested) return "Waiting for map checks. After a plugin hot reload, change map.";
        if (!mounted) return $"Check mm_extra_addons for {WorkshopMigration.Item}.";
        if (missing) return "Workshop assets missing or outdated. Check the download before changing maps.";
        if (late) return "Models missed precache. Change map and recheck wcs_hud_status.";
        if (failed) return "CS2 could not resolve models despite verified files. Restart the CS2 server and recheck wcs_hud_status.";
        if (probeError) return "Model check unavailable. Check the server log and entity limit.";
        return "Both team variants passed the server checks.";
    }

    private void Warn(ILogger log)
    {
        if (_ready.Count == Models.Count || _lastWarning == Advice) return;
        _lastWarning = Advice;
        log.LogWarning("Custom player models {Status}. {Detail}. {Advice}", Status, Detail, Advice);
    }

    internal void Reject(string model, ILogger log)
    {
        _ready.Remove(model);
        _failures[model] = "runtime error";
        Warn(log);
    }

    internal bool NeedsUpdate => Ready || _active.Count != 0;

    internal readonly record struct ActiveModel(
        uint Pawn, CsTeam Team, string Original, string Applied, string BaseModel);

    // A missing spawn event, late load or team change also needs a settling
    // period: the first sighting (or a pawn/team mismatch) starts a fresh
    // window and reports "not settled" until the delay has passed.
    internal ModelChangeWindow? SettledWindow(int slot, uint pawn, CsTeam team, float now)
    {
        if (!_windows.TryGetValue(slot, out var window) || !window.Matches(pawn, team))
        {
            BeginSpawn(slot, pawn, team, now);
            return null;
        }
        return window.Ready(now) ? window : null;
    }

    internal void Apply(CCSPlayerController player, RaceDefinition? race, bool enabled, WcsConfig config, ILogger log)
    {
        if (!PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        ApplyResolved(player.Slot, player.PlayerPawn.Raw, player.Team, race, enabled,
            config.DefaultTAgentModel, config.DefaultCtAgentModel, Server.CurrentTime,
            readCurrent: () => pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance()?.ModelState?.ModelName,
            setModel: pawn.SetModel, log);
    }

    // Apply orchestration behind the native pawn reads: spectators never
    // start a settling window, an unsettled spawn changes nothing, only a
    // probe-verified model becomes the target, and a native failure rejects
    // the model (terminally) instead of escaping into the spawn path.
    internal void ApplyResolved(int slot, uint raw, CsTeam team, RaceDefinition? race,
        bool enabled, string defaultTModel, string defaultCtModel, float now,
        Func<string?> readCurrent, Action<string> setModel, ILogger log)
    {
        if (team is not (CsTeam.CounterTerrorist or CsTeam.Terrorist)) return;
        if (SettledWindow(slot, raw, team, now) is not { } window) return;
        var model = Select(race, enabled, Ready);
        var target = model != null && _ready.Contains(model) ? TeamModel(model, team) : null;
        try
        {
            ActiveModel? saved = _active.TryGetValue(slot, out var tracked)
                ? new ActiveModel(tracked.Pawn, tracked.Team, tracked.Original, tracked.Applied, tracked.BaseModel)
                : null;
            ApplyCore(saved, raw, team, target, model,
                defaultTModel, defaultCtModel, window, now,
                readCurrent, setModel,
                persist: active =>
                {
                    if (active is { } value)
                        _active[slot] = (value.Pawn, value.Team, value.Original, value.Applied, value.BaseModel);
                    else
                        _active.Remove(slot);
                },
                reject: baseModel => Reject(baseModel, log));
        }
        catch (Exception ex)
        {
            if (model != null) Reject(model, log);
            log.LogWarning(ex, "Failed to change player model to {Model}", target);
        }
    }

    // Model-swap decision core behind Apply. persist mirrors every tracking
    // write/removal at the same point the native path performed it, reject
    // marks a base model whose applied variant resolved to error.vmdl, and
    // readCurrent is only called once a change is actually possible.
    internal static void ApplyCore(
        ActiveModel? savedState, uint pawnRaw, CsTeam team, string? target, string? baseModel,
        string defaultTModel, string defaultCtModel, ModelChangeWindow window, float now,
        Func<string?> readCurrent, Action<string> setModel,
        Action<ActiveModel?> persist, Action<string> reject)
    {
        var tracked = savedState.HasValue;
        var saved = savedState.GetValueOrDefault();
        if (tracked && saved.Pawn != pawnRaw)
        {
            persist(null);
            tracked = false;
        }
        if (target == null) window.ClearTarget();
        if (!tracked && target == null) return;
        var current = readCurrent();
        if (string.IsNullOrEmpty(current)) return;
        bool Change(string path)
        {
            if (!window.TryChange(current, path, now)) return false;
            setModel(path);
            return true;
        }
        bool error = current.EndsWith("/error.vmdl", StringComparison.OrdinalIgnoreCase);
        // A live team switch may reuse the same pawn and keep its custom model.
        if (tracked && saved.Team != team && (string.Equals(current, saved.Applied, StringComparison.OrdinalIgnoreCase) || error))
        {
            saved = saved with
            {
                Team = team,
                Original = team == CsTeam.Terrorist ? defaultTModel : defaultCtModel
            };
            persist(saved);
        }
        if (tracked && (string.Equals(current, saved.Applied, StringComparison.OrdinalIgnoreCase) || error))
        {
            if (error) reject(saved.BaseModel);
            if (target == null || error)
            {
                Change(saved.Original);
                persist(null);
            }
            else if (!string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
            {
                if (!Change(target)) return;
                persist(new ActiveModel(saved.Pawn, saved.Team, saved.Original, target, baseModel!));
            }
            return;
        }
        if (tracked) persist(null);
        if (target == null || error || Models.ContainsKey(current) ||
            !(current.StartsWith("characters/models/", StringComparison.OrdinalIgnoreCase) ||
              current.StartsWith("agents/models/", StringComparison.OrdinalIgnoreCase))) return;
        if (!Change(target)) return;
        persist(new ActiveModel(pawnRaw, team, current, target, baseModel!));
    }
}
