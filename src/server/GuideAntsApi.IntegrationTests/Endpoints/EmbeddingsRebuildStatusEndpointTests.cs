using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;

namespace GuideAntsApi.IntegrationTests.Endpoints;

[TestClass]
public sealed class EmbeddingsRebuildStatusEndpointTests : BaseEndpointTest
{
    [ClassInitialize]
    public static Task ClassInitialize(TestContext context) => InitializeSharedFactoryAsync(context);

    [ClassCleanup]
    public static Task ClassCleanup() => DisposeSharedFactoryAsync();

    [TestMethod]
    public async Task GetRebuildStatus_ReturnsJobStatusForAdmin()
    {
        SetupAuthentication(Role.Admin);

        var post = await Client.PostAsync("/api/settings/embeddings/rebuild", null);
        // A rebuild left over from another test is also acceptable: the 409 body carries the jobId.
        post.StatusCode.Should().BeOneOf(HttpStatusCode.Accepted, HttpStatusCode.Conflict);

        string url;
        if (post.StatusCode == HttpStatusCode.Accepted)
        {
            url = post.Headers.Location!.ToString();
        }
        else
        {
            var conflict = await post.Content.ReadFromJsonAsync<JsonElement>();
            url = $"/api/settings/embeddings/rebuild/{conflict.GetProperty("jobId").GetGuid()}";
        }

        var get = await Client.GetAsync(url);
        get.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("status").GetString().Should().BeOneOf("pending", "processing", "completed");
    }

    [TestMethod]
    public async Task GetRebuildStatus_UnknownId_Returns404()
    {
        SetupAuthentication(Role.Admin);

        var get = await Client.GetAsync($"/api/settings/embeddings/rebuild/{Guid.NewGuid()}");

        get.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task GetRebuildStatus_AsReader_Returns403()
    {
        SetupAuthentication(Role.Reader);

        var get = await Client.GetAsync($"/api/settings/embeddings/rebuild/{Guid.NewGuid()}");

        get.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
