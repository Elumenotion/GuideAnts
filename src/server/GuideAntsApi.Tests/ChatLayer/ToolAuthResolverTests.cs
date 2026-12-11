using System.Text.Json;
using AntRunner.Chat;
using AntRunner.ToolCalling.Functions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Refactor plan v2, 6.2(1): ToolAuthResolver.ResolveOAuthAccessTokenForTool was untested
/// before the split. Authority match wins; host-only fallback; empty/absent token map returns
/// the default; a non-OAuth builder ignores the map entirely.
/// </summary>
[TestClass]
public sealed class ToolAuthResolverTests
{
    private static ToolCaller Builder(string baseUrl, bool oAuth) =>
        new(baseUrl, "/things", "post", "CreateThing",
            default(JsonElement), "application/json", [], [], oAuth);

    [TestMethod]
    public void ResolveOAuth_AuthorityMatch_Wins()
    {
        var tokens = new Dictionary<string, string>
        {
            ["api.example.com:8443"] = "Bearer authority-token",
            ["api.example.com"] = "Bearer host-token",
        };

        var result = ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com:8443/v1", oAuth: true), tokens, "Bearer default-token");

        result.Should().Be("Bearer authority-token",
            "the authority candidate is checked before the host-only fallback");
    }

    [TestMethod]
    public void ResolveOAuth_HostOnlyFallback_WhenMapHasHostNotAuthority()
    {
        var tokens = new Dictionary<string, string> { ["api.example.com"] = "Bearer host-token" };

        var result = ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com:8443/v1", oAuth: true), tokens, "Bearer default-token");

        result.Should().Be("Bearer host-token");
    }

    [TestMethod]
    public void ResolveOAuth_EmptyOrNullTokenMap_ReturnsDefault()
    {
        ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com/v1", oAuth: true), null, "Bearer default-token")
            .Should().Be("Bearer default-token");

        ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com/v1", oAuth: true),
            new Dictionary<string, string>(), "Bearer default-token")
            .Should().Be("Bearer default-token");
    }

    [TestMethod]
    public void ResolveOAuth_NonOAuthBuilder_IgnoresTokenMap()
    {
        var tokens = new Dictionary<string, string> { ["api.example.com"] = "Bearer host-token" };

        var result = ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com/v1", oAuth: false), tokens, "Bearer default-token");

        result.Should().Be("Bearer default-token",
            "a non-OAuth builder must never receive an external OAuth token");
    }

    [TestMethod]
    public void ResolveOAuth_NoCandidateMatch_ReturnsDefault()
    {
        var tokens = new Dictionary<string, string> { ["other.example.com"] = "Bearer other" };

        var result = ToolAuthResolver.ResolveOAuthAccessTokenForTool(
            Builder("https://api.example.com/v1", oAuth: true), tokens, "Bearer default-token");

        result.Should().Be("Bearer default-token");
    }
}
