using FluentAssertions;
using GuideAntsApi.Services;
using Microsoft.Extensions.Configuration;

namespace GuideAntsApi.Tests.Services;

[TestClass]
public sealed class NotebookDockerScriptServiceTests
{
    [TestMethod]
    public void BuildEndpointUri_PreservesSandboxPrefix()
    {
        var uri = NotebookDockerScriptService.BuildEndpointUri("http://localhost:8110/sandbox", "execute");

        uri.ToString().Should().Be("http://localhost:8110/sandbox/execute");
    }

    [TestMethod]
    public void BuildEndpointUri_RejectsInvalidScheme()
    {
        Action act = () => NotebookDockerScriptService.BuildEndpointUri("ftp://localhost/sandbox", "execute");

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("*must use http or https*");
    }

    [TestMethod]
    public void ResolveScriptExecutionBaseUrl_UsesConfiguredContainerUrl()
    {
        var resolved = NotebookDockerScriptService.ResolveScriptExecutionBaseUrl(
            containerName: "guideants-ai",
            configuredContainerUrl: " http://guideants-ai:80/sandbox ",
            envSuffix: null);

        resolved.Should().Be("http://guideants-ai:80/sandbox");
    }

    [TestMethod]
    public void ResolveScriptExecutionBaseUrl_ThrowsWhenConfiguredContainerUrlMissing()
    {
        Action act = () => NotebookDockerScriptService.ResolveScriptExecutionBaseUrl(
            containerName: "guideants-ai",
            configuredContainerUrl: null,
            envSuffix: null);

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("*ServiceRouting:Containers:guideants-ai:BaseUrl is required*");
    }

    [TestMethod]
    public void ApplyAgentAuthHeader_ThrowsWhenTokenMissing()
    {
        using var client = new HttpClient();

        Action act = () => NotebookDockerScriptService.ApplyAgentAuthHeader(client, token: null);

        act.Should()
            .Throw<InvalidOperationException>()
            .WithMessage("*ScriptExecution:AgentToken is required*");
    }

    [TestMethod]
    public void ApplyAgentAuthHeader_AddsExpectedHeader()
    {
        using var client = new HttpClient();

        NotebookDockerScriptService.ApplyAgentAuthHeader(client, " shared-token ");

        client.DefaultRequestHeaders.Contains("X-Script-Agent-Token").Should().BeTrue();
        client.DefaultRequestHeaders.GetValues("X-Script-Agent-Token").Should().ContainSingle().Which.Should().Be("shared-token");
    }

    [TestMethod]
    public void BuildScriptAgentTransportFailureMessage_IncludesDockerInspectHint()
    {
        var message = NotebookDockerScriptService.BuildScriptAgentTransportFailureMessage(
            "http://guideants-ai:80/sandbox",
            new HttpRequestException("connection refused"));

        message.Should().Contain("connection refused");
        message.Should().Contain("http://guideants-ai:80/sandbox");
        message.Should().Contain("docker inspect guideants-ai");
    }

    [TestMethod]
    public void ResolveSandboxWireLifetimeMinutes_UsesConfiguredValue()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SandboxWireApi:DefaultLifetimeMinutes"] = "90",
            })
            .Build();

        var lifetime = NotebookDockerScriptService.ResolveSandboxWireLifetimeMinutes(configuration);

        lifetime.Should().Be(TimeSpan.FromMinutes(90));
    }

    [TestMethod]
    public void ResolveSandboxWireLifetimeMinutes_FallsBackTo35WhenUnset()
    {
        var configuration = new ConfigurationBuilder().Build();

        var lifetime = NotebookDockerScriptService.ResolveSandboxWireLifetimeMinutes(configuration);

        lifetime.Should().Be(TimeSpan.FromMinutes(35));
    }

    [TestMethod]
    public void ResolveSandboxWireLifetimeMinutes_FallsBackTo35WhenInvalid()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SandboxWireApi:DefaultLifetimeMinutes"] = "not-a-number",
            })
            .Build();

        var lifetime = NotebookDockerScriptService.ResolveSandboxWireLifetimeMinutes(configuration);

        lifetime.Should().Be(TimeSpan.FromMinutes(35));
    }

    [TestMethod]
    public void ResolveSandboxWireLifetimeMinutes_FallsBackTo35WhenNonPositive()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SandboxWireApi:DefaultLifetimeMinutes"] = "0",
            })
            .Build();

        var lifetime = NotebookDockerScriptService.ResolveSandboxWireLifetimeMinutes(configuration);

        lifetime.Should().Be(TimeSpan.FromMinutes(35));
    }
}
