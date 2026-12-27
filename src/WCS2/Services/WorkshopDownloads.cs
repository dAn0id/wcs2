using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Cvars;

namespace WCS2.Services;

internal static class WorkshopDownloads
{
    internal const string Key = "mm_addon_mount_download";
    private static readonly Regex Setting = new(
        @"^([ \t]*mm_addon_mount_download[ \t]+)(""?)(0|1|true|false)\2([ \t]*(?://.*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static (string Status, string Updated) Inspect(string text)
    {
        string? status = null;
        string updated = Regex.Replace(text, @"(?im)^[^\r\n]*\bmm_addon_mount_download\b[^\r\n]*", m =>
        {
            if (!Regex.IsMatch(m.Value.Split("//", 2)[0], @"(?i)\bmm_addon_mount_download\b")) return m.Value;
            var parts = Setting.Match(m.Value);
            if (!parts.Success || status != null)
                throw new InvalidDataException("Duplicate or ambiguous mount setting. Review multiaddonmanager.cfg.");
            status = parts.Groups[3].Value.ToLowerInvariant() is "true" or "1" ? "1" : "0";
            if (status == "1") return m.Value;
            string q = parts.Groups[2].Value;
            return parts.Groups[1].Value + q + "1" + q + parts.Groups[4].Value;
        });
        if (status != null) return (status, updated);
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        return ("missing", text + (text.Length == 0 || text.EndsWith('\n') ? "" : nl) + Key + " 1" + nl);
    }

    internal static string Configure(string game, bool fix)
    {
        string? status = null;
        var change = WorkshopMigration.StageConfig(game, text =>
        {
            var result = Inspect(text);
            status = result.Status;
            return fix ? result.Updated : text;
        });
        if (status == null) throw new FileNotFoundException("Missing cfg/multiaddonmanager/multiaddonmanager.cfg.", Path.Combine(game, "cfg", "multiaddonmanager", "multiaddonmanager.cfg"));
        if (change == null) return status;
        try
        {
            change.CheckUnchanged();
            File.Move(change.SrcFile, change.DestPath, true);
            return "1";
        }
        finally { File.Delete(change.SrcFile); }
    }

    internal static string Check(string module, bool fix)
    {
        var live = ConVar<bool>.Find(Key);
        return CheckCore(fix,
            configure: () => Configure(WorkshopMigration.GameRoot(Server.GameDirectory, module), fix),
            readLive: live == null ? null : () => live.Value,
            enableLive: () => Server.ExecuteCommand(Key + " 1"),
            print: Server.PrintToConsole);
    }

    // Decision core behind Check: the native ConVar/command/console access is
    // injected so the status wording and error mapping can be tested without
    // a running server. readLive is null when the ConVar does not exist.
    internal static string CheckCore(bool fix, Func<string> configure,
        Func<bool>? readLive, Action enableLive, Action<string> print)
    {
        try
        {
            string saved = configure();
            if (readLive == null) return $"Config {saved}, live unavailable. Check MultiAddonManager and restart CS2.";
            if (fix && !readLive())
                enableLive();
            bool enabled = readLive();
            string status = $"Config {saved}, live {(enabled ? 1 : 0)}.";
            if (fix && !enabled) return status + " Recheck live value before reloading.";
            return status + (saved == "1" && enabled ? " Reload current map to request updates." : " Run wcs_workshop fix.");
        }
        catch (InvalidDataException ex) { return ex.Message; }
        catch (FileNotFoundException ex)
        {
            print($"[WCS2] Workshop configuration not found at {ex.FileName}");
            return "Workshop config missing. Check the path in the server console.";
        }
        catch (UnauthorizedAccessException ex)
        {
            print($"[WCS2] {Key}: {ex.Message}");
            return "Access denied. Check game server permissions for multiaddonmanager.cfg.";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException)
        {
            print($"[WCS2] {Key}: {ex.Message}");
            return "Workshop config error. Check server console.";
        }
    }

    internal static bool ValidMap(string map) =>
        Regex.IsMatch(map, @"\A[A-Za-z0-9_-]+(?:/[A-Za-z0-9_-]+)*\z");

    internal static string Reload(string expected) => ReloadCore(expected,
        currentMap: () => Server.MapName,
        nextFrame: Server.NextFrame,
        execute: Server.ExecuteCommand);

    // The map is re-read inside the deferred callback: a map change between
    // scheduling and the next frame must cancel the reload instead of
    // bouncing players back to the previous map.
    internal static string ReloadCore(string expected, Func<string> currentMap,
        Action<Action> nextFrame, Action<string> execute)
    {
        if (!ValidMap(expected) || expected != currentMap())
            return "Map changed or unsupported name. Reload cancelled.";
        nextFrame(() =>
        {
            if (currentMap() == expected) execute("changelevel " + expected);
        });
        return "Reloading " + expected;
    }
}
