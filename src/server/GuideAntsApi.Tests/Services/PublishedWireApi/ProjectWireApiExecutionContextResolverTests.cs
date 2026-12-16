using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Models;
using GuideAntsApi.Services.PublishedWireApi;
using GuideAntsApi.Options;
using GuideAntsApi.Services.SandboxWireApi;
using GuideAntsApi.Tests.BackgroundJobs;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.PublishedWireApi;

/// <summary>
/// Unit tests for the project-level wire API resolver: key required (R4),
/// model resolution (R2), on-demand notebook (R6/R7).
/// </summary>
[TestClass]
public sealed class ProjectWireApiExecutionContextResolverTests
{
    private const string ApiKey = "gak_project_test";

    [TestMethod]
    public async Task ResolveAsync_Rejects_when_no_config_exists()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-none-{Guid.NewGuid():N}");
        await using var db = new ApplicationDbContext(options);
        var (projectId, _) = await BackgroundJobTestHelpers.SeedProjectNotebookAsync(db);
        var resolver = CreateResolver(db);
        var ctx = WithKey(new DefaultHttpContext());

        var result = await resolver.ResolveAsync(ctx, projectId, "guide", CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorResult.Should().NotBeNull();
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_when_api_key_not_configured()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-nokey-{Guid.NewGuid():N}");
        var (projectId, guideId) = await SeedProjectAsync(options, apiKeyHash: null, modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = WithKey(new DefaultHttpContext());

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_wrong_api_key()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-badkey-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = WithKey(new DefaultHttpContext(), "wrong-key");

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_when_inactive()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-inactive-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null, active: false);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = WithKey(new DefaultHttpContext());

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Resolves_model_by_guide_name_and_creates_notebook_once()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-model-{Guid.NewGuid():N}");
        var (projectId, guideId) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null, guideName: "Weather Guide");
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = WithKey(new DefaultHttpContext());

        var first = await resolver.ResolveAsync(ctx, projectId, "Weather Guide", CancellationToken.None);
        first.Success.Should().BeTrue();
        first.Model.Should().NotBeNull();
        first.Model!.NotebookId.Should().NotBeNull();
        first.Context!.ProjectId.Should().Be(projectId);
        first.Context.GuideId.Should().Be(guideId);

        var notebookIdAfterFirst = first.Model.NotebookId;

        // Second resolve reuses the notebook (R6: "if they do not exist already")
        var second = await resolver.ResolveAsync(WithKey(new DefaultHttpContext()), projectId, "Weather Guide", CancellationToken.None);
        second.Success.Should().BeTrue();
        second.Model!.NotebookId.Should().Be(notebookIdAfterFirst);

        // R7: the notebook is titled "{Guide.Name} for Project API"
        await using var verifyDb = new ApplicationDbContext(options);
        var notebook = await verifyDb.Notebooks.AsNoTracking().FirstAsync(n => n.Id == notebookIdAfterFirst);
        notebook.Title.Should().Be("Weather Guide for Project API");
        notebook.GuideId.Should().Be(guideId);
    }

    [TestMethod]
    public async Task ResolveAsync_Prefers_ModelName_over_guide_name()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-alias-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: "weather-v2", guideName: "Weather Guide");
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);

        var byAlias = await resolver.ResolveAsync(WithKey(new DefaultHttpContext()), projectId, "weather-v2", CancellationToken.None);
        byAlias.Success.Should().BeTrue();

        var byGuideName = await resolver.ResolveAsync(WithKey(new DefaultHttpContext()), projectId, "Weather Guide", CancellationToken.None);
        byGuideName.Success.Should().BeFalse(); // override replaces the name
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_unknown_model()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-unknown-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);

        var result = await resolver.ResolveAsync(WithKey(new DefaultHttpContext()), projectId, "no-such-model", CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_disabled_model()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-disabled-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null, enabled: false);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);

        var result = await resolver.ResolveAsync(WithKey(new DefaultHttpContext()), projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Accepts_sandbox_wire_jwt_without_api_key()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-jwt-{Guid.NewGuid():N}");
        var (projectId, guideId) = await SeedProjectAsync(options, apiKeyHash: null, modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.Authorization = $"Bearer {MintWireToken(projectId, guideId, Guid.NewGuid())}";

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Context!.ProjectId.Should().Be(projectId);
        result.Context.AuthMode.Should().Be(PublishedApiAuthMode.AppIdentity);
        result.Context.ExternalUserIdentity.Should().StartWith("sandbox:");
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_sandbox_wire_jwt_for_other_project()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-jwt-xproject-{Guid.NewGuid():N}");
        var (projectId, guideId) = await SeedProjectAsync(options, apiKeyHash: null, modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.Authorization = $"Bearer {MintWireToken(Guid.NewGuid(), guideId, Guid.NewGuid())}";

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_Rejects_invalid_sandbox_wire_jwt_when_no_valid_api_key()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-jwt-bad-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.Authorization = "Bearer not-a-jwt";

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task ResolveAsync_FallsBack_to_api_key_when_bearer_is_not_a_wire_jwt()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"projwire-fallback-{Guid.NewGuid():N}");
        var (projectId, _) = await SeedProjectAsync(options, apiKeyHash: PublishedGuideAuthService.HashApiKey(ApiKey), modelName: null);
        await using var db = new ApplicationDbContext(options);
        var resolver = CreateResolver(db);
        // OpenAI SDK sends the API key as a bearer token; an unparseable bearer
        // must not mask a valid x-guideants-apikey header.
        var ctx = WithKey(new DefaultHttpContext());
        ctx.Request.Headers.Authorization = "Bearer gak_project_test";

        var result = await resolver.ResolveAsync(ctx, projectId, null, CancellationToken.None);

        result.Success.Should().BeTrue();
        result.Context!.AuthMode.Should().Be(PublishedApiAuthMode.ApiKey);
    }

    private static ProjectWireApiExecutionContextResolver CreateResolver(ApplicationDbContext db) =>
        new(db, new FakeNotebookService(db), CreateJwtService(), NullLogger<ProjectWireApiExecutionContextResolver>.Instance);

    private const string WireSigningKey = "guideants-unit-tests-sandbox-wire-signing-key-2026";

    private static SandboxWireJwtService CreateJwtService() =>
        new(Microsoft.Extensions.Options.Options.Create(new SandboxWireApiOptions
        {
            Issuer = "GuideAnts.Test",
            Audience = SandboxWireApiOptions.DefaultAudience,
            SigningKey = WireSigningKey,
            InternalBaseUrl = "http://localhost/api/internal/sandbox/openai/v1",
            DefaultLifetimeMinutes = 35,
        }));

    private static string MintWireToken(Guid projectId, Guid ownerAssistantId, Guid targetAssistantId)
    {
        var jwtService = CreateJwtService();
        var issued = jwtService.Mint(new SandboxWireExecutionGrant(
            ExecutionId: Guid.NewGuid(),
            ProjectId: projectId,
            NotebookId: Guid.NewGuid(),
            OwnerAssistantId: ownerAssistantId,
            TargetAssistantId: targetAssistantId,
            TargetAssistantName: "Wire Target",
            AllowedEndpoints: ["chat.completions"],
            AttributionConversationId: null,
            AncestorAssistantIds: [],
            Lifetime: TimeSpan.FromMinutes(35),
            DailyLimitUsd: null,
            MonthlyLimitUsd: null));
        return issued.Token;
    }

    private static DefaultHttpContext WithKey(DefaultHttpContext ctx, string key = ApiKey)
    {
        ctx.Request.Headers[PublishedGuideAuthService.ApiKeyHeaderName] = key;
        return ctx;
    }

    private static async Task<(Guid ProjectId, Guid GuideId)> SeedProjectAsync(
        Microsoft.EntityFrameworkCore.DbContextOptions<ApplicationDbContext> options,
        string? apiKeyHash,
        string? modelName,
        bool active = true,
        bool enabled = true,
        string guideName = "Test Guide")
    {
        await using var context = new ApplicationDbContext(options);
        var (projectId, _) = await BackgroundJobTestHelpers.SeedProjectNotebookAsync(context);

        var guide = new Assistant
        {
            Id = Guid.NewGuid(),
            Name = guideName,
            Kind = AssistantKind.Guide,
            IsActive = true,
            Created = DateTime.UtcNow
        };
        context.Assistants.Add(guide);

        var api = new ProjectPublishedApi
        {
            ProjectId = projectId,
            Active = active,
            ApiKeyHash = apiKeyHash,
            Created = DateTime.UtcNow
        };
        context.ProjectPublishedApis.Add(api);
        await context.SaveChangesAsync();

        context.ProjectPublishedApiModels.Add(new ProjectPublishedApiModel
        {
            ProjectPublishedApiId = api.Id,
            GuideId = guide.Id,
            ModelName = modelName,
            Enabled = enabled,
            Created = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        return (projectId, guide.Id);
    }

    /// <summary>
    /// Minimal INotebookService stand-in: creates the notebook row directly in the
    /// shared test DbContext, matching the real service's CreateAsync contract
    /// (title "{Guide.Name} for Project API", GuideId set, unique slug).
    /// </summary>
    private sealed class FakeNotebookService : global::GuideAntsApi.Services.Components.INotebookService
    {
        private readonly ApplicationDbContext _db;

        public FakeNotebookService(ApplicationDbContext db) => _db = db;

        public Task<global::GuideAntsApi.Models.NotebookDto> CreateAsync(Guid projectId, object createDto)
        {
            if (createDto is not global::GuideAntsApi.Endpoints.CreateNotebookDto dto)
            {
                throw new ArgumentException("Expected CreateNotebookDto", nameof(createDto));
            }

            var notebook = new Notebook
            {
                ProjectId = projectId,
                Title = dto.Title,
                Slug = $"{dto.Title.Replace(' ', '-').ToLowerInvariant()}-{Guid.NewGuid().ToString("N")[..8]}",
                Description = dto.Description,
                GuideId = dto.GuideId ?? throw new ArgumentException("GuideId is required"),
                Created = DateTime.UtcNow
            };
            _db.Notebooks.Add(notebook);
            _db.SaveChanges();
            var guideId = dto.GuideId ?? Guid.Empty;
            return Task.FromResult(new global::GuideAntsApi.Models.NotebookDto(notebook.Id, notebook.Title, notebook.Description, guideId, null, notebook.Created));
        }

        public Task<global::GuideAntsApi.Models.NotebookDto?> UpdateAsync(Guid projectId, Guid componentId, object updateDto) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAsync(Guid projectId, Guid componentId) =>
            throw new NotSupportedException();

        public Task<global::GuideAntsApi.Models.NotebookDto?> GetAsync(Guid projectId, Guid componentId) =>
            throw new NotSupportedException();

        public Task<IEnumerable<global::GuideAntsApi.Models.NotebookDto>> GetAllForProjectAsync(Guid projectId) =>
            throw new NotSupportedException();

        public Task<global::GuideAntsApi.Models.CreateNotebookFromFileResultDto> CreateNotebookFromFileAsync(Guid projectId, global::GuideAntsApi.Models.CreateNotebookFromFileDto dto) =>
            throw new NotSupportedException();

        public Task<bool> SetHomePageFileAsync(Guid projectId, Guid notebookId, Guid fileId) =>
            throw new NotSupportedException();

        public Task<bool> ClearHomePageAsync(Guid projectId, Guid notebookId) =>
            throw new NotSupportedException();
    }
}
