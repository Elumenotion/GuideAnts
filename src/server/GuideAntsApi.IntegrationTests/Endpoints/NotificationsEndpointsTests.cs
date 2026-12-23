using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

[TestClass]
public sealed class NotificationsEndpointsTests : BaseEndpointTest
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private static readonly Guid UserId = Guid.NewGuid();
    // Users.Email is unique and the test current-user service inserts a row for an unknown id: a custom id needs its own
    // email, or it collides with the default integration user (or, run first, makes that user's insert collide).
    private static readonly string Email = $"notifications.{UserId:N}@guideants.local";

    [ClassInitialize]
    public static Task ClassInitialize(TestContext context) => InitializeSharedFactoryAsync(context);

    [ClassCleanup]
    public static Task ClassCleanup() => DisposeSharedFactoryAsync();

    [TestInitialize]
    public override async Task BaseTestInitialize()
    {
        await base.BaseTestInitialize();
        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.NotificationItems.RemoveRange(db.NotificationItems);
        db.Notifications.RemoveRange(db.Notifications);
        db.NotificationUserStates.RemoveRange(db.NotificationUserStates);
        db.JobQueue.RemoveRange(db.JobQueue);
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SeedFailedContentVersionAsync()
    {
        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var project = new Project { Title = "np", Description = "d", Slug = $"np-{Guid.NewGuid():N}", TeamId = await EnsureTeamIdAsync(db) };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        var file = new ContentFile
        {
            FileName = "a.pdf", Path = "a.pdf", RelativePath = "a.pdf", FileSize = 1, ContentType = "application/pdf",
            ProjectId = project.Id
        };
        file.OnSaveOrUpdate();
        db.ContentFiles.Add(file);
        await db.SaveChangesAsync();
        var version = new ContentFileVersion
        {
            ContentFileId = file.Id, VersionNumber = 1, FileName = "a.pdf", Path = "a.pdf", RelativePath = "a.pdf",
            FileSize = 1, ContentType = "application/pdf"
        };
        db.ContentFileVersions.Add(version);
        await db.SaveChangesAsync();
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            OriginalContentFileVersionId = version.Id, Status = MarkdownExtractionStatus.Failed,
            StoragePath = "/x", ContentHash = "h", ErrorMessage = "boom"
        });
        await db.SaveChangesAsync();
        return version.Id;
    }

    private async Task<Guid> SeedNotificationAsync(
        NotificationCategory category, NotificationAudience audience, NotificationWorkKind kind,
        params (string subject, string? jobType)[] items)
    {
        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var now = DateTime.UtcNow;
        var n = new Notification
        {
            Category = category, Audience = audience, WorkKind = kind, Title = "t", CreatedUtc = now, LastActivityUtc = now,
            ItemCount = items.Length, LinkKind = "items"
        };
        db.Notifications.Add(n);
        await db.SaveChangesAsync();
        foreach (var (subject, jobType) in items)
        {
            db.NotificationItems.Add(new NotificationItem
            {
                NotificationId = n.Id, SubjectKey = subject, DisplayName = "a.pdf", JobType = jobType, FailedUtc = now
            });
        }
        await db.SaveChangesAsync();
        return n.Id;
    }

    private static async Task<int> CountPendingAsync(IServiceProvider sp, string jobType)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.JobQueue.CountAsync(j => j.JobType == jobType && j.Status == JobStatus.Pending);
    }

    [TestMethod]
    public async Task Get_AsReader_Returns200WithShape()
    {
        SetupAuthentication(Role.Reader, email: Email, userId: UserId);
        var response = await Client.GetAsync("/api/notifications");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.TryGetProperty("serverTimeUtc", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("unreadCount", out _).Should().BeTrue();
        doc.RootElement.TryGetProperty("notifications", out _).Should().BeTrue();
    }

    [TestMethod]
    public async Task Get_AsPending_Returns403()
    {
        SetupAuthentication(Role.Pending, email: Email, userId: UserId);
        (await Client.GetAsync("/api/notifications")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestMethod]
    public async Task OpenedAndClear_Work()
    {
        SetupAuthentication(Role.Reader, email: Email, userId: UserId);
        await SeedNotificationAsync(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            NotificationWorkKind.Extraction, ($"cfv:{Guid.NewGuid():N}", null));
        (await Client.PostAsync("/api/notifications/opened", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.PostAsync("/api/notifications/clear", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var list = await Client.GetFromJsonAsync<JsonElement>("/api/notifications");
        list.GetProperty("notifications").GetArrayLength().Should().Be(0);
    }

    [TestMethod]
    public async Task Retry_AsReader_Returns403()
    {
        SetupAuthentication(Role.Reader, email: Email, userId: UserId);
        var id = await SeedNotificationAsync(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            NotificationWorkKind.Extraction, ($"cfv:{Guid.NewGuid():N}", null));
        (await Client.PostAsync($"/api/notifications/{id}/retry", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestMethod]
    public async Task Retry_ExtractionGroup_RequeuesFailedFiles()
    {
        SetupAuthentication(Role.Contributor, email: Email, userId: UserId);
        var v1 = await SeedFailedContentVersionAsync();
        var v2 = await SeedFailedContentVersionAsync();
        var id = await SeedNotificationAsync(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            NotificationWorkKind.Extraction, (NotificationSubjects.ContentFileVersion(v1), null), (NotificationSubjects.ContentFileVersion(v2), null));

        var response = await Client.PostAsync($"/api/notifications/{id}/retry", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        body.GetProperty("requeued").GetInt32().Should().Be(2);
        body.GetProperty("skipped").GetInt32().Should().Be(0);
        (await CountPendingAsync(SharedFactory!.Services, "ExtractContentVersionMarkdown")).Should().Be(2);
    }

    [TestMethod]
    public async Task Retry_IndexingItem_SkipsWhenJobAlreadyPending()
    {
        SetupAuthentication(Role.Contributor, email: Email, userId: UserId);
        var v = Guid.NewGuid();
        var id = await SeedNotificationAsync(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            NotificationWorkKind.Indexing, (NotificationSubjects.ContentFileVersion(v), "IndexContentMarkdownShadow"));

        var first = await (await Client.PostAsync($"/api/notifications/{id}/retry", null)).Content.ReadFromJsonAsync<JsonElement>(Json);
        first.GetProperty("requeued").GetInt32().Should().Be(1);
        var second = await (await Client.PostAsync($"/api/notifications/{id}/retry", null)).Content.ReadFromJsonAsync<JsonElement>(Json);
        second.GetProperty("requeued").GetInt32().Should().Be(0);
        second.GetProperty("skipped").GetInt32().Should().Be(1);
    }

    [TestMethod]
    public async Task Retry_SystemFailure_Returns400()
    {
        SetupAuthentication(Role.Admin, email: Email, userId: UserId);
        var id = await SeedNotificationAsync(NotificationCategory.SystemFailure, NotificationAudience.Admins,
            NotificationWorkKind.EmbeddingRebuild, ("embeddings-rebuild", null));
        (await Client.PostAsync($"/api/notifications/{id}/retry", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [TestMethod]
    public async Task Retry_UnknownId_Returns404()
    {
        SetupAuthentication(Role.Contributor, email: Email, userId: UserId);
        (await Client.PostAsync($"/api/notifications/{Guid.NewGuid()}/retry", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
