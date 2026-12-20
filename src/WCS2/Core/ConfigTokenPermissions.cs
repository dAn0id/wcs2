namespace WCS2.Core;

/// <summary>
/// Pure helper for WCS-99: decides whether loading <c>wcs.json</c> should warn that the
/// file holding a <c>github_token</c> is group/world-readable on Unix. The warning text
/// never contains the token value; permissions are never changed automatically.
/// </summary>
public static class ConfigTokenPermissions
{
    public static bool ShouldWarn(UnixFileMode? mode, bool hasToken)
    {
        if (!hasToken || mode == null)
            return false;
        return (mode.Value & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0;
    }

    public static string BuildWarning(string path, UnixFileMode mode)
        => $"[WCS2] WARNING: {path} contains a github_token but is group/world-readable " +
           $"(mode {FormatMode(mode)}). Restrict it to the server user, e.g. 'chmod 600 {path}'.";

    public static string FormatMode(UnixFileMode mode)
    {
        int bits = 0;
        if ((mode & UnixFileMode.UserRead) != 0) bits |= 0b100_000_000;
        if ((mode & UnixFileMode.UserWrite) != 0) bits |= 0b010_000_000;
        if ((mode & UnixFileMode.UserExecute) != 0) bits |= 0b001_000_000;
        if ((mode & UnixFileMode.GroupRead) != 0) bits |= 0b000_100_000;
        if ((mode & UnixFileMode.GroupWrite) != 0) bits |= 0b000_010_000;
        if ((mode & UnixFileMode.GroupExecute) != 0) bits |= 0b000_001_000;
        if ((mode & UnixFileMode.OtherRead) != 0) bits |= 0b000_000_100;
        if ((mode & UnixFileMode.OtherWrite) != 0) bits |= 0b000_000_010;
        if ((mode & UnixFileMode.OtherExecute) != 0) bits |= 0b000_000_001;
        return "0" + Convert.ToString(bits, 8).PadLeft(3, '0');
    }
}
