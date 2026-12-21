using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Scheduling;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Scheduling;

[TestClass]
public sealed class ProjectScheduledJobExecutionHandlerNotificationTests
{
    [TestMethod]
    public async Task FailedRun_RecordsSystemFailureForJob()
    {
        var (handler, recorder, jobId, projectId) = await CreateAsync(succeeded: false);

        await handler.HandleAsync(new ProjectScheduledJobExecutionJob(jobId, "Schedule"), CancellationToken.None);

        var failure = recorder.SystemFailures.Should().ContainSingle().Subject;
        failure.SubjectKey.Should().Be(NotificationSubjects.ScheduledJob(jobId));
        failure.Error.Should().Be("exit 1");
        failure.Link!.ScheduledJobId.Should().Be(jobId);
        failure.Link.ProjectId.Should().Be(projectId);
        failure.Link.Kind.Should().Be(NotificationLinkKinds.ScheduledJob);
    }

    [TestMethod]
    public async Task ManualSuccessWithStarter_MarksFixedAndRecordsCompletion()
    {
        var (handler, recorder, jobId, _) = await CreateAsync(succeeded: true);
        var u = Guid.NewGuid();

        await handler.HandleAsync(new ProjectScheduledJobExecutionJob(jobId, "Manual", u), CancellationToken.None);

        var completion = recorder.Completions.Should().ContainSingle().Subject;
        completion.RecipientUserId.Should().Be(u);
        completion.SubjectKey.Should().Be(NotificationSubjects.ScheduledJob(jobId));
        recorder.Fixed.Should().Contain(f => f.SubjectKey == NotificationSubjects.ScheduledJob(jobId));
        recorder.SystemFailures.Should().BeEmpty();
    }

    [TestMethod]
    public async Task ScheduledSuccess_MarksFixedWithoutCompletion()
    {
        var (handler, recorder, jobId, _) = await CreateAsync(succeeded: true);

        await handler.HandleAsync(new ProjectScheduledJobExecutionJob(jobId, "Schedule"), CancellationToken.None);

        recorder.Completions.Should().BeEmpty();
        recorder.Fixed.Should().Contain(f => f.SubjectKey == NotificationSubjects.ScheduledJob(jobId));
    }

    private static async Task<(ProjectScheduledJobExecutionHandler, RecordingNotificationRecorder, Guid, Guid)> CreateAsync(bool succeeded)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"sched-notif-{Guid.NewGuid():N}")
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var jobId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        await using (var db = new ApplicationDbContext(options))
        {
            db.ProjectScheduledJobs.Add(new ProjectScheduledJob
            {
                Id = jobId,
                ProjectId = projectId,
                NotebookId = Guid.NewGuid(),
                Name = "Nightly",
                JobType = ProjectScheduledJobType.NewConversation,
                IsEnabled = true,
                CronExpression = "0 9 * * *",
                TimeZoneId = "UTC",
                Prompt = "hello",
                AssistantName = "assistant",
                CreatedByUserId = Guid.NewGuid(),
                RowVersion = [1, 0, 0, 0, 0, 0, 0, 0],
            });
            await db.SaveChangesAsync();
        }

        var recorder = new RecordingNotificationRecorder();
        var services = new ServiceCollection();
        services.AddSingleton<IProjectScheduledJobExecutor>(new FakeExecutor(succeeded));
        services.AddSingleton<ICronScheduleService>(new CronScheduleService());
        var provider = services.BuildServiceProvider();

        var handler = new ProjectScheduledJobExecutionHandler(
            NullLogger<ProjectScheduledJobExecutionHandler>.Instance,
            new TestDbContextFactory(options),
            provider.GetRequiredService<IServiceScopeFactory>(),
            recorder);
        return (handler, recorder, jobId, projectId);
    }

    private sealed class FakeExecutor(bool succeeded) : IProjectScheduledJobExecutor
    {
        public Task<ProjectScheduledJobExecutionResult> ExecuteAsync(ProjectScheduledJob job, CancellationToken cancellationToken)
            => Task.FromResult(new ProjectScheduledJobExecutionResult(
                succeeded, succeeded ? null : "exit 1", null, null, null, succeeded ? 0 : 1));
    }
}
