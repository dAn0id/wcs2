using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;
using WCS2.Config;

namespace WCS2.Services;

internal static class HumanRift
{
    internal const string DepartureGlow = "particles/ui/ui_electric_exp_glow.vpcf";
    internal const string Depart = "particles/wcs2/rift_depart.vpcf";
    internal const string Arrive = "particles/wcs2/rift_arrive.vpcf";
    internal const string Sparks = "particles/wcs2/rift_sparks.vpcf";
    internal const string Sound = "Player.GhostKnifeSwish";
    internal static readonly string[] Resources = [Sparks, Depart, Arrive];

    // Existing servers retain the original race JSON when updating.
    internal static bool Selected(SkillActionConfig action, string race, string? skill) =>
        action.GetString("mode", "safe").Equals("safe", StringComparison.OrdinalIgnoreCase) &&
        action.GetString("effect_preset", race == "human_alliance" && skill == "teleport" ? "human_rift" : "")
            .Equals("human_rift", StringComparison.OrdinalIgnoreCase);

    internal static bool HasFiles(string root) =>
        Resources.All(path => File.Exists(Path.Combine(root, path + "_c")));

    // A client-only mount cannot supply server precache resources. The operator
    // must verify the installed Workshop revision before switching to a full mount.
    internal static bool ServerMountRequested(string? ids) =>
        ids?.Split(',', StringSplitOptions.TrimEntries).Contains(WorkshopMigration.Item) == true;

    internal static bool AssetsAvailable()
    {
        string game = Server.GameDirectory;
        if (HasFiles(game)) return true;
        if (ServerMountRequested(ConVar<string>.Find("mm_extra_addons")?.Value)) return true;
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "-addon");
        return index >= 0 && index + 1 < args.Length && args[index + 1] == "wcs2_preview" &&
            HasFiles(Path.Combine(game, "..", "csgo_addons", "wcs2_preview"));
    }
}
