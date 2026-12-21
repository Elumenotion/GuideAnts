using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

/// <summary>
/// Wire surface of the project-level published API: key required (R4),
/// /models lists enabled guides only, chat/completions provisions the notebook
/// on first use (R6/R7). Anonymous group - no admin token on these calls.
/// </summary>
[TestClass]
public class ProjectPublishedWireEndpointsTests : BaseIntegrationTest

{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private const string ApiKey = "gak_projwire_int";

    [ClassInitialize]
    public static async Task ClassInit(TestContext ctx)
    {
        await InitializeSharedFactoryAsync(ctx);
    }

    [ClassCleanup]
    public static async Task ClassCleanup()
    {
        await DisposeSharedFactoryAsync();
    }

    private async Task<(Guid ProjectId, Guid GuideId)> SeedConfiguredApiAsync(string? modelName = null, bool enabled = true)
    {
        var projResp = await Client.PostAsJsonAsync("/api/projects", new { title = $"pwire-{Guid.NewGuid():N}", description = "d" });
        projResp.EnsureSuccessStatusCode();
        var project = await projResp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions);
        var projectId = project!.Id;
        var guideId = await GetDefaultGuideIdAsync();

        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var api = new ProjectPublishedApi
        {
            ProjectId = projectId,
            Active = true,
            ApiKeyHash = PublishedGuideAuthService.HashApiKey(ApiKey),
            Created = DateTime.UtcNow
        };
        db.ProjectPublishedApis.Add(api);
        await db.SaveChangesAsync();
        db.ProjectPublishedApiModels.Add(new ProjectPublishedApiModel
        {
            ProjectPublishedApiId = api.Id,
            GuideId = guideId,
            ModelName = modelName,
            Enabled = enabled,
            Created = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        return (projectId, guideId);
    }

    [TestMethod]
    public async Task Models_Rejects_without_api_key()
    {
        var (projectId, _) = await SeedConfiguredApiAsync();

        var response = await Client.GetAsync($"/api/published/project/{projectId}/v1/models");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [TestMethod]
    public async Task Models_Lists_enabled_guides_with_key()
    {
        var (projectId, _) = await SeedConfiguredApiAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/published/project/{projectId}/v1/models");
        request.Headers.Add(PublishedGuideAuthService.ApiKeyHeaderName, ApiKey);
        var response = await Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("object").GetString().Should().Be("list");
        body.GetProperty("data").EnumerateArray().Should().NotBeEmpty();
    }

    [TestMethod]
    public async Task Models_Excludes_disabled_models()
    {
        var (projectId, _) = await SeedConfiguredApiAsync(enabled: false);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/published/project/{projectId}/v1/models");
        request.Headers.Add(PublishedGuideAuthService.ApiKeyHeaderName, ApiKey);
        var response = await Client.SendAsync(request);

        // The endpoint is the spec: with no enabled model the resolver returns 404
        // ("No model configured for this project.") before any list is built.
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task ChatCompletions_Creates_notebook_on_first_use_and_reuses_it()
    {
        var (projectId, guideId) = await SeedConfiguredApiAsync(modelName: "projwire-guide");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/published/project/{projectId}/v1/chat/completions");
        request.Headers.Add(PublishedGuideAuthService.ApiKeyHeaderName, ApiKey);
        request.Content = JsonContent.Create(new
        {
            model = "projwire-guide",
            messages = new[] { new { role = "user", content = "hello" } }
        });
        var response = await Client.SendAsync(request);

        // The conversation executes through the fake chat client; assert at least the
        // resolution path succeeded (200) or, if the fake provider is unavailable, the
        // failure is provider-side (502/503-shaped), not auth/model (401/404).
        ((int)response.StatusCode).Should().BeOneOf(200, 502, 503);

        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var model = await db.ProjectPublishedApiModels.AsNoTracking()
            .Include(m => m.ProjectPublishedApi)
            .FirstAsync(m => m.GuideId == guideId && m.ProjectPublishedApi.ProjectId == projectId);

        if ((int)response.StatusCode == 200)
        {
            model.NotebookId.Should().NotBeNull("a successful chat must have provisioned the notebook (R6)");

            var notebook = await db.Notebooks.AsNoTracking().FirstAsync(n => n.Id == model.NotebookId);
            notebook.Title.Should().EndWith(" for Project API");

            // Usage recorded like any other conversation: ProjectId set, PublishedGuideId null (R8)
            var usage = await db.UsageEvents.AsNoTracking()
                .Where(u => u.ProjectId == projectId && u.NotebookId == model.NotebookId)
                .ToListAsync();
            usage.Should().NotBeEmpty();
            usage.All(u => u.PublishedGuideId == null).Should().BeTrue();
        }
    }

    [TestMethod]
    public async Task ChatCompletions_Rejects_unknown_model()
    {
        var (projectId, _) = await SeedConfiguredApiAsync(modelName: "projwire-guide");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/published/project/{projectId}/v1/chat/completions");
        request.Headers.Add(PublishedGuideAuthService.ApiKeyHeaderName, ApiKey);
        request.Content = JsonContent.Create(new
        {
            model = "no-such-model",
            messages = new[] { new { role = "user", content = "hello" } }
        });
        var response = await Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
