using System.Text.RegularExpressions;

namespace GuideAntsApi.BackgroundJobs.Notifications;

/// <summary>Collapses volatile parts of an error message so equal failures group together.</summary>
public static class NotificationErrorNormalizer
{
    private const int MaxLength = 500;

    private static readonly Regex Quoted = new(@"'[^']*'|""[^""]*""", RegexOptions.Compiled);
    private static readonly Regex GuidRx = new(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b", RegexOptions.Compiled);
    private static readonly Regex Iso = new(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})?", RegexOptions.Compiled);
    private static readonly Regex WinPath = new(@"\b[A-Za-z]:\\[^\s'""]*", RegexOptions.Compiled);
    private static readonly Regex UnixPath = new(@"(?<![\w<])/[^\s'""/]+(?:/[^\s'""/]*)*", RegexOptions.Compiled);
    private static readonly Regex Ws = new(@"\s+", RegexOptions.Compiled);

    public static string Normalize(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "Unknown error";
        var s = Quoted.Replace(error, "'<value>'");
        s = GuidRx.Replace(s, "<id>");
        s = Iso.Replace(s, "<time>");
        s = WinPath.Replace(s, "<path>");
        s = UnixPath.Replace(s, "<path>");
        s = Ws.Replace(s, " ").Trim();
        return s.Length > MaxLength ? s[..MaxLength] : s;
    }
}
