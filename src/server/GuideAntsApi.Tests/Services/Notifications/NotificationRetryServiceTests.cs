using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class NotificationRetryServiceTests
{
    [TestMethod]
    public async Task Retry_ItemThrowsUnexpectedException_CountsSkippedAndKeepsGoing()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var me = Guid.NewGuid();
        var good = Guid.NewGuid();
        var bad = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using var db = new ApplicationDbContext(options);
        var n = new Notification
        {
            Category = NotificationCategory.FileFailure, Audience = NotificationAudience.ApprovedUsers,
            WorkKind = NotificationWorkKind.Extraction, Title = "t", CreatedUtc = now, LastActivityUtc = now, ItemCount = 2
        };
        db.Notifications.Add(n);
        foreach (var id in new[] { bad, good })
            db.NotificationItems.Add(new NotificationItem
            {
                NotificationId = n.Id, SubjectKey = NotificationSubjects.ContentFileVersion(id), DisplayName = "f", FailedUtc = now
            });
        await db.SaveChangesAsync();

        var extraction = new Mock<IMarkdownExtractionService>();
        extraction.Setup(e => e.RetryExtractionAsync(bad, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException("disk"));
        extraction.Setup(e => e.RetryExtractionAsync(good, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ContentFileMarkdownShadow());
        var svc = new NotificationRetryService(db, extraction.Object, Mock.Of<IIndexingRequeueService>(),
            NullLogger<NotificationRetryService>.Instance);

        var r = await svc.RetryAsync(n.Id, me, Role.Contributor);

        r.Should().NotBeNull();
        r!.Requeued.Should().Be(1);
        r.Skipped.Should().Be(1);
    }

    /// <summary>One content file with versions 1 and 2; returns (v1, v2).</summary>
    private static async Task<(Guid Old, Guid Latest)> SeedTwoVersionsAsync(ApplicationDbContext db)
    {
        var file = new ContentFile { FileName = "a.pdf", Path = "a.pdf", RelativePath = "a.pdf", FileSize = 1, ContentType = "text/plain", ProjectId = Guid.NewGuid() };
        file.GenerateDocumentId();
        db.ContentFiles.Add(file);
        var ids = new Guid[2];
        for (var i = 0; i < 2; i++)
        {
            ids[i] = Guid.NewGuid();
            db.ContentFileVersions.Add(new ContentFileVersion
            {
                Id = ids[i], ContentFileId = file.Id, VersionNumber = i + 1, FileName = "a.pdf", Path = "a.pdf",
                RelativePath = "a.pdf", FileSize = 1, ContentType = "text/plain"
            });
        }
        await db.SaveChangesAsync();
        return (ids[0], ids[1]);
    }

    private static async Task<Guid> SeedEntryAsync(ApplicationDbContext db, NotificationWorkKind kind, params (Guid VersionId, string? JobType)[] items)
    {
        var now = DateTime.UtcNow;
        var n = new Notification
        {
            Category = NotificationCategory.FileFailure, Audience = NotificationAudience.ApprovedUsers,
            WorkKind = kind, Title = "t", CreatedUtc = now, LastActivityUtc = now, ItemCount = items.Length
        };
        db.Notifications.Add(n);
        foreach (var (id, jobType) in items)
            db.NotificationItems.Add(new NotificationItem
            {
                NotificationId = n.Id, SubjectKey = NotificationSubjects.ContentFileVersion(id), DisplayName = "a.pdf", JobType = jobType, FailedUtc = now
            });
        await db.SaveChangesAsync();
        return n.Id;
    }

    private static ApplicationDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [TestMethod]
    public async Task Retry_ExtractionItemForSupersededVersion_IsSkippedAndNotReExtracted()
    {
        await using var db = NewDb();
        var (old, latest) = await SeedTwoVersionsAsync(db);
        var id = await SeedEntryAsync(db, NotificationWorkKind.Extraction, (old, null), (latest, null));
        var extraction = new Mock<IMarkdownExtractionService>();
        extraction.Setup(e => e.RetryExtractionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ContentFileMarkdownShadow());
        var svc = new NotificationRetryService(db, extraction.Object, Mock.Of<IIndexingRequeueService>(), NullLogger<NotificationRetryService>.Instance);

        var r = await svc.RetryAsync(id, Guid.NewGuid(), Role.Contributor);

        r!.Requeued.Should().Be(1);
        r.Skipped.Should().Be(1);
        extraction.Verify(e => e.RetryExtractionAsync(old, It.IsAny<CancellationToken>()), Times.Never);
        extraction.Verify(e => e.RetryExtractionAsync(latest, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Retry_IndexingItemForSupersededVersion_IsSkippedAndNothingIsQueued()
    {
        await using var db = NewDb();
        var (old, latest) = await SeedTwoVersionsAsync(db);
        var id = await SeedEntryAsync(db, NotificationWorkKind.Indexing, (old, "IndexContentMarkdownShadow"), (latest, "IndexContentMarkdownShadow"));
        var jobs = new Mock<GuideAntsApi.BackgroundJobs.IJobQueueService>();
        var svc = new NotificationRetryService(db, Mock.Of<IMarkdownExtractionService>(), new IndexingRequeueService(db, jobs.Object),
            NullLogger<NotificationRetryService>.Instance);

        var r = await svc.RetryAsync(id, Guid.NewGuid(), Role.Contributor);

        r!.Requeued.Should().Be(1);
        r.Skipped.Should().Be(1);
        // Re-indexing the old version would replace the file's chunks with stale content.
        jobs.Verify(j => j.EnqueueAsync("IndexContentMarkdownShadow",
            It.Is<object>(p => ((GuideAntsApi.BackgroundJobs.Jobs.IndexContentMarkdownShadowJob)p).ContentFileVersionId == old),
            It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Never);
        jobs.Verify(j => j.EnqueueAsync("IndexContentMarkdownShadow",
            It.Is<object>(p => ((GuideAntsApi.BackgroundJobs.Jobs.IndexContentMarkdownShadowJob)p).ContentFileVersionId == latest),
            It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task Requeue_SupersededContentVersion_ReturnsFalse()
    {
        await using var db = NewDb();
        var (old, _) = await SeedTwoVersionsAsync(db);
        var jobs = new Mock<GuideAntsApi.BackgroundJobs.IJobQueueService>();

        (await new IndexingRequeueService(db, jobs.Object).RequeueAsync(NotificationSubjects.ContentFileVersion(old), null)).Should().BeFalse();
        jobs.VerifyNoOtherCalls();
    }
}
