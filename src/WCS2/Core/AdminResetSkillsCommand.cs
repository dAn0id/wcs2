namespace WCS2.Core;

/// <summary>
/// Pure argument parser for <c>wcs_reset_skills &lt;name|steamid64&gt;</c> (WCS-75).
/// The whole argument list is the target query, so player names containing spaces
/// work without quoting (same convention as <see cref="AdminGrantCommand"/>).
/// </summary>
public static class AdminResetSkillsCommand
{
    public const string Usage = "Usage: wcs_reset_skills <name|steamid64>";

    public static bool TryParse(
        IReadOnlyList<string> args,
        out string targetQuery,
        out string error)
    {
        targetQuery = string.Empty;
        error = string.Empty;

        if (args == null || args.Count == 0)
        {
            error = Usage;
            return false;
        }

        targetQuery = string.Join(' ', args.Select(a => a ?? string.Empty)).Trim();
        if (string.IsNullOrEmpty(targetQuery))
        {
            error = Usage;
            return false;
        }

        return true;
    }
}
