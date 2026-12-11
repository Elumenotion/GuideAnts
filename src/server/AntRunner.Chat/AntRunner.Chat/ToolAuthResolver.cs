using AntRunner.ToolCalling.Functions;

namespace AntRunner.Chat;

/// <summary>
/// Resolves the OAuth access token to use for a tool call and the URI helpers behind it.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class ToolAuthResolver
{
    internal static string? ResolveOAuthAccessTokenForTool(
        ToolCaller builder,
        IReadOnlyDictionary<string, string>? externalAuthTokens,
        string? defaultToken)
    {
        if (!builder.OAuth || externalAuthTokens == null || externalAuthTokens.Count == 0)
        {
            return defaultToken;
        }

        foreach (var authority in GetAuthorityCandidates(builder.BaseUrl))
        {
            foreach (var kv in externalAuthTokens)
            {
                if (string.Equals(kv.Key, authority, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Value;
                }
            }
        }

        return defaultToken;
    }

    internal static IEnumerable<string> GetAuthorityCandidates(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            yield break;
        }

        if (!TryParseAbsoluteUri(baseUrl, out var uri))
        {
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(uri.Authority))
        {
            yield return uri.Authority;
        }

        if (!string.IsNullOrWhiteSpace(uri.Host))
        {
            yield return uri.Host;
        }
    }

    internal static bool TryParseAbsoluteUri(string raw, out Uri uri)
    {
        if (Uri.TryCreate(raw, UriKind.Absolute, out uri!))
        {
            return true;
        }

        if (!raw.Contains("://", StringComparison.Ordinal)
            && Uri.TryCreate($"https://{raw}", UriKind.Absolute, out uri!))
        {
            return true;
        }

        uri = null!;
        return false;
    }
}
