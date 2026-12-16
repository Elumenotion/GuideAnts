using FluentAssertions;
using GuideAntsApi.Options;
using GuideAntsApi.Services.SandboxWireApi;

namespace GuideAntsApi.Tests.Services.SandboxWireApi;

[TestClass]
public sealed class SandboxWireJwtServiceTests
{
    private static SandboxWireJwtService CreateSut() =>
        new(Microsoft.Extensions.Options.Options.Create(new SandboxWireApiOptions
        {
            SigningKey = "0123456789abcdef0123456789abcdef",
            Issuer = "GuideAnts.Tests",
            Audience = "GuideAnts.SandboxWire",
            InternalBaseUrl = "http://localhost/api/internal/sandbox/openai/v1",
            DefaultLifetimeMinutes = 30,
        }));

    [TestMethod]
    public void Mint_and_validate_round_trips_limit_claims()
    {
        var sut = CreateSut();
        var grant = new SandboxWireExecutionGrant(
            ExecutionId: Guid.NewGuid(),
            ProjectId: Guid.NewGuid(),
            NotebookId: Guid.NewGuid(),
            OwnerAssistantId: Guid.NewGuid(),
            TargetAssistantId: Guid.NewGuid(),
            TargetAssistantName: "target",
            AllowedEndpoints: ["chat.completions"],
            AttributionConversationId: null,
            AncestorAssistantIds: [],
            Lifetime: TimeSpan.FromMinutes(10),
            DailyLimitUsd: 12.5m,
            MonthlyLimitUsd: 99m);

        var issued = sut.Mint(grant);
        var valid = sut.TryValidate(issued.Token, out var parsed, out var failureReason);

        valid.Should().BeTrue(failureReason);
        parsed.Should().NotBeNull();
        parsed!.DailyLimitUsd.Should().Be(12.5m);
        parsed.MonthlyLimitUsd.Should().Be(99m);
    }

    [TestMethod]
    public void ResolveAllowedEndpoints_respects_disabled_flags()
    {
        var endpoints = SandboxWireEnvironmentProvisioner.ResolveAllowedEndpoints(new GuideAntsApi.Models.Guides.SandboxWireApiConfigDto
        {
            EndpointFlags = new GuideAntsApi.Models.Guides.PublishedWireApiEndpointFlagsDto
            {
                Models = true,
                ChatCompletions = false,
                Responses = false,
                Messages = false,
                Embeddings = false,
                ImageGenerations = false,
                AudioTranscriptions = false,
                AudioSpeech = false,
            },
        });

        endpoints.Should().Equal("models");
    }

    [TestMethod]
    public void Mint_and_validate_round_trips_project_api_mode()
    {
        var sut = CreateSut();
        var owner = Guid.NewGuid();
        var projectId = Guid.NewGuid();

        var issued = sut.Mint(new SandboxWireExecutionGrant(
            ExecutionId: Guid.NewGuid(),
            ProjectId: projectId,
            NotebookId: Guid.NewGuid(),
            OwnerAssistantId: owner,
            TargetAssistantId: Guid.Empty,
            TargetAssistantName: string.Empty,
            AllowedEndpoints: ["chat.completions"],
            AttributionConversationId: null,
            AncestorAssistantIds: [],
            Lifetime: TimeSpan.FromMinutes(35),
            TargetMode: SandboxWireTargetMode.ProjectApi));

        sut.TryValidate(issued.Token, out var grant, out _).Should().BeTrue();
        grant!.TargetMode.Should().Be(SandboxWireTargetMode.ProjectApi);
        grant.TargetAssistantId.Should().Be(Guid.Empty);
        grant.ProjectId.Should().Be(projectId);
    }

    [TestMethod]
    public void Mint_rejects_empty_target_in_assistant_mode()
    {
        var sut = CreateSut();

        Action act = () => sut.Mint(new SandboxWireExecutionGrant(
            ExecutionId: Guid.NewGuid(),
            ProjectId: Guid.NewGuid(),
            NotebookId: Guid.NewGuid(),
            OwnerAssistantId: Guid.NewGuid(),
            TargetAssistantId: Guid.Empty,
            TargetAssistantName: string.Empty,
            AllowedEndpoints: ["chat.completions"],
            AttributionConversationId: null,
            AncestorAssistantIds: [],
            Lifetime: TimeSpan.FromMinutes(35)));

        act.Should().Throw<InvalidOperationException>().WithMessage("*target assistant is required*");
    }

    [TestMethod]
    public void Mint_rejects_non_empty_target_in_project_mode()
    {
        var sut = CreateSut();

        Action act = () => sut.Mint(new SandboxWireExecutionGrant(
            ExecutionId: Guid.NewGuid(),
            ProjectId: Guid.NewGuid(),
            NotebookId: Guid.NewGuid(),
            OwnerAssistantId: Guid.NewGuid(),
            TargetAssistantId: Guid.NewGuid(),
            TargetAssistantName: "Target",
            AllowedEndpoints: ["chat.completions"],
            AttributionConversationId: null,
            AncestorAssistantIds: [],
            Lifetime: TimeSpan.FromMinutes(35),
            TargetMode: SandboxWireTargetMode.ProjectApi));

        act.Should().Throw<InvalidOperationException>().WithMessage("*must be empty in project API mode*");
    }
}
