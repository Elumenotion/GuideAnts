using FluentAssertions;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.IntegrationTests.DatabaseBehavior;

/// <summary>
/// <see cref="JobQueueService"/> tells its <see cref="IJobOutcomeObserver"/> about every success and every final
/// failure. These need a real database because the queue transitions use <c>ExecuteUpdateAsync</c>, which the EF
/// InMemory provider doesn't run. Jobs use job types unique to the test so other test hosts' processors never claim them.
/// </summary>
[TestClass]
public sealed class JobOutcomeObserverBehaviorTests
{
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private readonly List<string> _jobTypes = [];
    private readonly List<Guid> _jobIds = [];

    [TestInitialize]
    public async Task TestInitialize()
    {
        var connectionString = await TestContainerManager.Instance.GetConnectionStringAsync();
        var builder = new DbContextOptionsBuilder<ApplicationDbContext>();
        ApplicationDbContextOptions.Configure(
            builder,
            TestContainerManager.Instance.Provider,
            connectionString,
            new DbProviderTuning(60, UseVectorSearch: true, ExplicitSingleQuery: true));
        _options = builder.Options;
    }

    [TestCleanup]
    public async Task TestCleanup()
    {
        await using var db = new ApplicationDbContext(_options);
        await db.JobQueue.Where(j => _jobTypes.Contains(j.JobType) || _jobIds.Contains(j.Id)).ExecuteDeleteAsync();
    }

    [TestMethod]
    public async Task FailAsync_PermanentFailure_NotifiesObserverOnce()
    {
        var jobType = NewJobType();
        var (queue, observer) = CreateQueue();
        var id = await queue.EnqueueAsync(jobType, new { X = 1 }, maxAttempts: 1);
        var job = await queue.TryClaimAsync(jobType, 60);
        (await queue.FailAsync(job!.Id, job.ClaimToken, "boom", JobFailureClass.PermanentInvalidInput)).Should().BeTrue();
        observer.Failed.Should().ContainSingle(o => o.JobId == id && o.JobType == jobType && o.ErrorMessage == "boom");
        observer.Succeeded.Should().BeEmpty();
    }

    [TestMethod]
    public async Task FailAsync_RetryableFailureWithAttemptsLeft_DoesNotNotify()
    {
        var jobType = NewJobType();
        var (queue, observer) = CreateQueue();
        await queue.EnqueueAsync(jobType, new { X = 1 }, maxAttempts: 5);
        var job = await queue.TryClaimAsync(jobType, 60);
        (await queue.FailAsync(job!.Id, job.ClaimToken, "again", JobFailureClass.RetryableTransient)).Should().BeTrue();
        observer.Failed.Should().BeEmpty();
    }

    [TestMethod]
    public async Task CompleteAsync_NotifiesSucceededWithJobTypeAndPayload()
    {
        var jobType = NewJobType();
        var (queue, observer) = CreateQueue();
        var id = await queue.EnqueueAsync(jobType, new { X = 1 });
        var job = await queue.TryClaimAsync(jobType, 60);
        (await queue.CompleteAsync(job!.Id, job.ClaimToken)).Should().BeTrue();
        var outcome = observer.Succeeded.Should().ContainSingle().Subject;
        outcome.JobId.Should().Be(id);
        outcome.JobType.Should().Be(jobType);
        outcome.PayloadJson.Should().Contain("\"X\":1");
    }

    [TestMethod]
    public async Task RequeueExpiredAsync_AtMaxAttempts_NotifiesFailedPermanently()
    {
        // A BackgroundJobProcessor from an earlier test class can still be shutting down while
        // this class runs, and its lease cleanup calls the same type-agnostic RequeueExpiredAsync
        // against the shared test database. The terminal update is guarded by claim token and
        // status, so if that cleanup reaches this row's expired lease first, it consumes the row
        // and this queue's observer is never called. Retry with a fresh row so the assertion
        // tests the notification contract instead of winning a millisecond race; a row no call
        // ever touched (still Processing) is a real bug and fails immediately.
        for (var attempt = 1; ; attempt++)
        {
            var jobType = NewJobType();
            var (queue, observer) = CreateQueue();
            var id = await queue.EnqueueAsync(jobType, new { X = 1 }, maxAttempts: 1);
            var job = await queue.TryClaimAsync(jobType, 60);
            job!.Id.Should().Be(id);
            await using (var db = new ApplicationDbContext(_options))
            {
                var row = await db.JobQueue.SingleAsync(j => j.Id == job.Id);
                row.Attempts = row.MaxAttempts;
                row.LeaseUntil = DateTime.UtcNow.AddMinutes(-5);
                await db.SaveChangesAsync();
            }

            await queue.RequeueExpiredAsync();

            if (observer.Failed.Count > 0)
            {
                var failure = observer.Failed.Should().ContainSingle(o => o.JobId == id).Subject;
                failure.JobType.Should().Be(jobType);
                failure.ErrorMessage.Should().StartWith("Job lease expired and max attempts reached");
                return;
            }

            attempt.Should().BeLessThanOrEqualTo(5, "RequeueExpiredAsync notified the observer on every attempt");

            await using (var verify = new ApplicationDbContext(_options))
            {
                var persisted = await verify.JobQueue.AsNoTracking().SingleAsync(j => j.Id == id);
                persisted.Status.Should().Be(
                    JobStatus.Failed,
                    "a concurrent lease cleanup consumed this expired row; an untouched row means the requeue never ran");
            }
        }
    }

    [TestMethod]
    public async Task RequeueAllProcessingAsync_InterruptedScheduledJob_NotifiesFailedPermanently()
    {
        var (queue, observer) = CreateQueue();
        var id = Guid.NewGuid();
        _jobIds.Add(id);
        await using (var db = new ApplicationDbContext(_options))
        {
            var now = DateTime.UtcNow;
            db.JobQueue.Add(new JobQueue
            {
                Id = id,
                JobType = ProjectScheduledJobExecutionJob.JobType,
                PayloadJson = "{\"X\":1}",
                Status = JobStatus.Processing,
                ClaimToken = Guid.NewGuid(),
                LeaseUntil = now.AddMinutes(5),
                AvailableAt = now,
                Created = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        await queue.RequeueAllProcessingAsync();

        var failure = observer.Failed.Should().ContainSingle(o => o.JobId == id).Subject;
        failure.ErrorMessage.Should().StartWith("Interrupted by process restart");
        failure.PayloadJson.Should().Contain("\"X\":1");
    }

    [TestMethod]
    public async Task FailAsync_ObserverThrows_StillReturnsTrue()
    {
        var jobType = NewJobType();
        var (queue, _) = CreateQueue(new RecordingJobOutcomeObserver { Throw = true });
        var id = await queue.EnqueueAsync(jobType, new { X = 1 }, maxAttempts: 1);
        var job = await queue.TryClaimAsync(jobType, 60);

        (await queue.FailAsync(job!.Id, job.ClaimToken, "boom", JobFailureClass.PermanentInvalidInput)).Should().BeTrue();

        await using var db = new ApplicationDbContext(_options);
        (await db.JobQueue.AsNoTracking().SingleAsync(j => j.Id == id)).Status.Should().Be(JobStatus.Failed);
    }

    private string NewJobType()
    {
        var jobType = $"JobOutcome.{Guid.NewGuid():N}";
        _jobTypes.Add(jobType);
        return jobType;
    }

    private (JobQueueService Queue, RecordingJobOutcomeObserver Observer) CreateQueue(RecordingJobOutcomeObserver? observer = null)
    {
        observer ??= new RecordingJobOutcomeObserver();
        var queue = new JobQueueService(
            new OptionsContextFactory(_options),
            new NoActiveJobs(),
            Microsoft.Extensions.Options.Options.Create(new JobRetryOptions()),
            NullLogger<JobQueueService>.Instance,
            observer);
        return (queue, observer);
    }

    private sealed class RecordingJobOutcomeObserver : IJobOutcomeObserver
    {
        public List<JobOutcome> Succeeded { get; } = [];
        public List<JobOutcome> Failed { get; } = [];
        public bool Throw { get; init; }

        public Task OnJobSucceededAsync(JobOutcome outcome, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("observer failure");
            Succeeded.Add(outcome);
            return Task.CompletedTask;
        }

        public Task OnJobFailedPermanentlyAsync(JobOutcome outcome, CancellationToken ct)
        {
            if (Throw) throw new InvalidOperationException("observer failure");
            Failed.Add(outcome);
            return Task.CompletedTask;
        }
    }

    private sealed class OptionsContextFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    private sealed class NoActiveJobs : IActiveJobExecutionRegistry
    {
        public void MarkActive(Guid jobId, Guid claimToken) { }
        public void Touch(Guid jobId, Guid claimToken) { }
        public void MarkInactive(Guid jobId, Guid claimToken) { }
        public HashSet<ActiveJobExecutionKey> GetActiveSince(DateTime utcCutoff) => [];
    }
}
