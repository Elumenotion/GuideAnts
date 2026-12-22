using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

/// <summary>
/// Management endpoints for the project-level published wire API.
/// </summary>
[TestClass]
public class ProjectPublishedApiEndpointsTests : BaseIntegrationTest

{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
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

    private async Task<Guid> CreateProjectAsync()
    {
        var resp = await Client.PostAsJsonAsync("/api/projects", new { title = $"projwire-{Guid.NewGuid():N}", description = "d" });
        resp.EnsureSuccessStatusCode();
        var project = await resp.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions);
        return project!.Id;
    }

    [TestMethod]
    public async Task GetProjectPublishedApi_Returns_null_when_not_configured()
    {
        var projectId = await CreateProjectAsync();

        var response = await Client.GetAsync($"/api/projects/{projectId}/published-api");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        // The endpoint is the spec: Results.Ok((ProjectPublishedApiDto?)null) answers 200 with an empty body.
        body.Should().BeEmpty();
    }

    [TestMethod]
    public async Task UpdateProjectPublishedApi_Creates_config_and_api_key_is_show_once()
    {
        var projectId = await CreateProjectAsync();

        var updateResp = await Client.PutAsJsonAsync($"/api/projects/{projectId}/published-api", new { active = true });
        updateResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await updateResp.Content.ReadFromJsonAsync<ProjectPublishedApiDto>();
        dto!.Active.Should().BeTrue();
        dto.HasApiKey.Should().BeFalse();

        var keyResp = await Client.PostAsync($"/api/projects/{projectId}/published-api/api-key", content: null);
        keyResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var keyResult = await keyResp.Content.ReadFromJsonAsync<ApiKeyGenerationResultDto>();
        keyResult!.ApiKey.Should().NotBeNullOrWhiteSpace();

        // The plain key is gone afterwards: only HasApiKey remains.
        var afterResp = await Client.GetAsync($"/api/projects/{projectId}/published-api");
        var after = await afterResp.Content.ReadFromJsonAsync<ProjectPublishedApiDto>();
        after!.HasApiKey.Should().BeTrue();

        // The stored value is a hash, never the plain key.
        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.ProjectPublishedApis.AsNoTracking().FirstAsync(a => a.ProjectId == projectId);
        stored.ApiKeyHash.Should().Be(PublishedGuideAuthService.HashApiKey(keyResult.ApiKey));
        stored.ApiKeyHash.Should().NotBe(keyResult.ApiKey);
    }

    [TestMethod]
    public async Task AddModel_Rejects_non_guide_and_duplicates()
    {
        var projectId = await CreateProjectAsync();
        var guideId = await GetDefaultGuideIdAsync();

        await Client.PutAsJsonAsync($"/api/projects/{projectId}/published-api", new { active = true });

        var addResp = await Client.PostAsJsonAsync($"/api/projects/{projectId}/published-api/models", new { guideId });
        addResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await addResp.Content.ReadFromJsonAsync<ProjectPublishedApiDto>();
        dto!.Models.Should().ContainSingle();
        dto.Models[0].EffectiveModelName.Should().NotBeNullOrWhiteSpace();

        // Same guide twice -> conflict
        var dupResp = await Client.PostAsJsonAsync($"/api/projects/{projectId}/published-api/models", new { guideId });
        dupResp.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Non-existent guide -> bad request
        var bogusResp = await Client.PostAsJsonAsync($"/api/projects/{projectId}/published-api/models", new { guideId = Guid.NewGuid() });
        bogusResp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public async Task UpdateProjectPublishedApi_Returns_404_for_unknown_project()
    {
        var response = await Client.PutAsJsonAsync($"/api/projects/{Guid.NewGuid()}/published-api", new { active = true });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
