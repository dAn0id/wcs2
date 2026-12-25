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

    internal static string? Select(RaceDefinition? race, bool enabled, bool ready) =>
        enabled && ready && race != null &&
        (race.PlayerModel == FatGuy || (race.PlayerModel == null && race.Key == "fat_guy")) ? FatGuy : null;

    internal static bool Verify(string path)
    {
        if (!File.Exists(path)) return false;
        using var package = new Package();
        package.Read(path);
        foreach (var (name, hash) in Assets)
        {
            var entry = package.FindEntry(name);
            if (entry == null || entry.TotalLength > 8 * 1024 * 1024) return false;
            package.ReadEntry(entry, out var data, true);
            if (Convert.ToHexString(SHA256.HashData(data)) != hash) return false;
        }
        return true;
    }

    private readonly Dictionary<int, (uint Pawn, CsTeam Team, string Original)> _active = new();
    internal bool Ready { get; private set; }
    internal void Forget(int slot) => _active.Remove(slot);
    internal void Reset()
    {
        _active.Clear();
        Ready = false;
    }

    internal void Precache(Action<string> add, ILogger log)
    {
        Ready = false;
        try
        {
            if (!HumanRift.ServerMountRequested(ConVar<string>.Find("mm_extra_addons")?.Value)) return;
            var bin = Path.GetDirectoryName(Environment.ProcessPath);
            if (bin == null) return;
            var root = Path.Combine(bin, "steamapps", "workshop", "content", "730", WorkshopMigration.Item);
            var file = Path.Combine(root, WorkshopMigration.Item + "_dir.vpk");
            if (!File.Exists(file)) file = Path.Combine(root, WorkshopMigration.Item + ".vpk");
            if (!Verify(file))
            {
                log.LogWarning("Missing or outdated Fat Guy assets at {Path}. Keeping default agents.", file);
                return;
            }
            add(FatGuy);
            Ready = true;
        }
        catch (Exception ex) { log.LogWarning(ex, "Custom model unavailable. Keeping default agents."); }
    }

    internal bool NeedsUpdate => Ready || _active.Count != 0;

    internal void Apply(CCSPlayerController player, RaceDefinition? race, bool enabled, ILogger log)
    {
        if (!NeedsUpdate || !PlayerStateManager.TryGetAlivePawn(player, out var pawn)) return;
        try
        {
            int slot = player.Slot;
            var target = Select(race, enabled, Ready);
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
            if (tracked && (current == FatGuy || error))
            {
                if (error) Ready = false;
                if (target == null || error)
                {
                    pawn.SetModel(saved.Original);
                    Forget(slot);
                }
                return;
            }
            if (tracked) Forget(slot);
            if (target == null || error || current == FatGuy ||
                !(current.StartsWith("characters/models/", StringComparison.OrdinalIgnoreCase) ||
                  current.StartsWith("agents/models/", StringComparison.OrdinalIgnoreCase))) return;
            _active[slot] = (player.PlayerPawn.Raw, player.Team, current);
            pawn.SetModel(target);
        }
        catch (Exception ex)
        {
            Ready = false;
            log.LogWarning(ex, "Failed to change player model. Disabling custom models for this map.");
        }
    }
}
