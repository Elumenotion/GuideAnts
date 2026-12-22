using FluentAssertions;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.BackgroundJobs.Options;
using GuideAntsApi.BackgroundJobs.Services;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.BackgroundJobs;

[TestClass]
public sealed class RetentionCleanupSchedulerNotificationTests
{
    [TestMethod]
    public async Task EnqueueRetentionCleanup_QueueThrows_RecordsSystemFailure()
    {
        var factory = TestDbContextFactory.FromInMemory($"ret-{Guid.NewGuid():N}");
        var guideId = Guid.NewGuid();
        await using (var db = factory.CreateDbContext())
        {
            db.PublishedGuides.Add(new PublishedGuide { Id = guideId, GuideId = Guid.NewGuid(), Active = true, RetentionPeriod = 30 });
            await db.SaveChangesAsync();
        }
        var queue = new Mock<IJobQueueService>();
        queue.Setup(q => q.EnqueueAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<int>(), It.IsAny<DateTime?>(),
                It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("queue down"));
        var recorder = new RecordingNotificationRecorder();
        var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<ApplicationDbContext>>(factory)
            .AddSingleton(queue.Object)
            .AddSingleton<INotificationRecorder>(recorder)
            .BuildServiceProvider();
        var sut = new RetentionCleanupScheduler(services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(new RetentionCleanupOptions()), NullLogger<RetentionCleanupScheduler>.Instance);

        await sut.EnqueueRetentionCleanupJobsAsync(CancellationToken.None);

        var f = recorder.SystemFailures.Single();
        f.SubjectKey.Should().Be(NotificationSubjects.RetentionCleanup(guideId));
        f.Title.Should().Be("Retention cleanup couldn't be queued");
        f.Error.Should().Be("queue down");
    }
}
