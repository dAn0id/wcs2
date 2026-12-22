using System.Net;
using System.Text.RegularExpressions;

namespace WCS2.Hud;

internal sealed record ToastState(string Title, string Body, float End)
{
    internal static int Duration(int seconds) => seconds is 3 or 5 or 7 or 10 or 15 ? seconds : 7;
    internal static int NextDuration(int seconds) => Duration(seconds) switch
    {
        3 => 5, 5 => 7, 7 => 10, 10 => 15, _ => 3
    };

    // Strip only the server's formatting before decoding escaped names.
    internal static string Plain(string html) => WebUtility.HtmlDecode(
        Regex.Replace(html.Replace("<br>", "\n"), "</?b>|</?font[^>]*>", ""));

    internal bool Visible(float now, bool recap, bool alive) => now < End && !(recap && alive);
}
