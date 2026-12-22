using WCS2.Services;

namespace WCS2.Menus;

internal static class UpdateMenuText
{
    internal static string Label(bool checking, UpdateCheckResult? result)
    {
        if (checking) return "WCS2 Updates (Checking...)";
        return result is { Success: true, UpdateAvailable: true } && !string.IsNullOrWhiteSpace(result.LatestVersion)
            ? $"WCS2 Updates (v{result.LatestVersion} Available!)"
            : "WCS2 Updates";
    }

    internal static string Status(bool installing, bool checking, UpdateCheckResult? result)
    {
        if (installing) return "Status: Update currently in progress...";
        if (checking) return "Status: Checking GitHub...";
        if (result == null) return "Status: Not checked yet";
        if (!result.Success || string.IsNullOrWhiteSpace(result.LatestVersion))
            return "Status: Check failed (select to view)";
        return result.UpdateAvailable
            ? $"Latest: v{result.LatestVersion} (Update Available)"
            : $"Latest: v{result.LatestVersion} (Up to Date)";
    }
}
