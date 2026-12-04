using System.Net;
using System.Text.RegularExpressions;

namespace ReportIntelligence.Teams;

public static partial class TeamsText
{
    public static string Safe(string? value, int limit)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = value[..Math.Min(24_000, value.Length)];
        text = WebUtility.HtmlDecode(Tags().Replace(text, " "));
        text = Email().Replace(text, "[email masked]");
        text = Secret().Replace(text, "[credential masked]");
        text = Space().Replace(text, " ").Trim();
        return text[..Math.Min(limit, text.Length)];
    }

    public static string? SourceUrl(string? value) =>
        value is { Length: <= 750 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == "https" && uri.UserInfo.Length == 0
        && (uri.Host.Equals("teams.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("teams.cloud.microsoft", StringComparison.OrdinalIgnoreCase))
            ? uri.AbsoluteUri : null;

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex Tags();
    [GeneratedRegex(@"[\w.%+\-]+@[\w.\-]+\.[A-Za-z]{2,}", RegexOptions.NonBacktracking)]
    private static partial Regex Email();
    [GeneratedRegex(@"(?i)(bearer\s+[A-Za-z0-9._\-+/=]{10,}|(?:password|secret|client_secret|api[_ -]?key)\s*[:=]\s*[^\s,;]+)", RegexOptions.NonBacktracking)]
    private static partial Regex Secret();
    [GeneratedRegex(@"[\s\p{C}]+", RegexOptions.NonBacktracking)]
    private static partial Regex Space();
}