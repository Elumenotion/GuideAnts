using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class NotificationBackfillTests : NotificationMaintenanceTestBase
{
    private NotificationBackfill Backfill() => new(Factory.CreateDbContext(), Recorder, NullLogger<NotificationBackfill>.Instance);

    private async Task<List<Notification>> AllAsync()
    {
        await using var db = Db();
        return await db.Notifications.Include(n => n.Items).ToListAsync();
    }

    [TestMethod]
    public async Task Backfill_FailedContentShadow_CreatesGroupedFileFailureMarkedFoundAtUpgrade()
    {
        var a = await SeedVersionAsync();
        var b = await SeedVersionAsync();
        await SeedContentShadowAsync(a, MarkdownExtractionStatus.Failed, "Docling 500");
        await SeedContentShadowAsync(b, MarkdownExtractionStatus.Failed, "Docling 500", created: DateTime.UtcNow.AddDays(-3));

        (await Backfill().RunOnceAsync()).Should().BeTrue();

        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(2);
        n.FoundAtUpgrade.Should().BeTrue();
        n.WorkKind.Should().Be(NotificationWorkKind.Extraction);
    }

    [TestMethod]
    public async Task Backfill_CompletedNotIndexedWithError_CreatesIndexingFailure()
    {
        var v = await SeedVersionAsync();
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Completed, "embed failed", indexed: false);
        await Backfill().RunOnceAsync();
        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.WorkKind.Should().Be(NotificationWorkKind.Indexing);
        n.Items.Single().SubjectKey.Should().Be(NotificationSubjects.ContentFileVersion(v));
        n.Items.Single().JobType.Should().Be("IndexContentMarkdownShadow");
    }

    [TestMethod]
    public async Task Backfill_SkippedShadow_CreatesNothing()
    {
        var v = await SeedVersionAsync();
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Skipped, "unsupported");
        await Backfill().RunOnceAsync();
        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_LatestJobFailedNoShadowError_UsesJobError()
    {
        var f = await SeedNotebookFileAsync();
        await SeedNotebookShadowAsync(f, MarkdownExtractionStatus.Completed, error: null, indexed: false);
        await SeedJobAsync("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{f}\"}}", JobStatus.Failed,
            DateTime.UtcNow.AddMinutes(-5), "timeout");

        await Backfill().RunOnceAsync();

        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.ErrorText.Should().Be("timeout");
        n.Items.Single().SubjectKey.Should().Be(NotificationSubjects.NotebookFile(f));
    }

    [TestMethod]
    public async Task Backfill_LatestJobCompletedAfterFailure_CreatesNothing()
    {
        var f = await SeedNotebookFileAsync();
        await SeedNotebookShadowAsync(f, MarkdownExtractionStatus.Completed, error: null, indexed: false);
        var payload = $"{{\"NotebookFileId\":\"{f}\"}}";
        await SeedJobAsync("IndexNotebookMarkdownShadow", payload, JobStatus.Failed, DateTime.UtcNow.AddMinutes(-10), "timeout");
        await SeedJobAsync("IndexNotebookMarkdownShadow", payload, JobStatus.Completed, DateTime.UtcNow.AddMinutes(-5));

        await Backfill().RunOnceAsync();

        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_FailedJobWhoseShadowIsNowIndexed_CreatesNothing()
    {
        var f = await SeedNotebookFileAsync();
        await SeedNotebookShadowAsync(f, MarkdownExtractionStatus.Completed, error: null, indexed: true);
        await SeedJobAsync("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{f}\"}}", JobStatus.Failed, DateTime.UtcNow.AddMinutes(-5), "x");
        await Backfill().RunOnceAsync();
        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_RebuildLatestFailed_CreatesSystemFailure()
    {
        await SeedJobAsync("RebuildEmbeddings", "{}", JobStatus.Completed, DateTime.UtcNow.AddHours(-3));
        await SeedJobAsync("RebuildEmbeddings", "{}", JobStatus.Failed, DateTime.UtcNow.AddHours(-1), "bad key");

        await Backfill().RunOnceAsync();

        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.WorkKind.Should().Be(NotificationWorkKind.EmbeddingRebuild);
        n.Audience.Should().Be(NotificationAudience.Admins);
        n.Title.Should().Be("Embedding rebuild failed");
        n.LinkKind.Should().Be(NotificationLinkKinds.Settings);
        n.SettingsTab.Should().Be(NotificationSettingsTabs.Services);
    }

    [TestMethod]
    public async Task Backfill_RebuildLatestCompleted_CreatesNothing()
    {
        await SeedJobAsync("RebuildEmbeddings", "{}", JobStatus.Failed, DateTime.UtcNow.AddHours(-3), "old");
        await SeedJobAsync("RebuildEmbeddings", "{}", JobStatus.Completed, DateTime.UtcNow.AddHours(-1));
        await Backfill().RunOnceAsync();
        (await AllAsync()).Should().BeEmpty();
    }

    private async Task<ProjectScheduledJob> SeedScheduledJobAsync(bool projectDeleted = false)
    {
        var pid = await SeedProjectAsync(projectDeleted);
        await using var db = Db();
        var job = new ProjectScheduledJob
        {
            ProjectId = pid, Name = "Nightly", JobType = default, NotebookId = Guid.NewGuid(), CronExpression = "0 0 * * *",
            CreatedByUserId = Guid.NewGuid(), LastRunStatus = ProjectScheduledJobLastRunStatus.Failed, RowVersion = [1]
        };
        db.ProjectScheduledJobs.Add(job);
        db.ProjectScheduledJobRuns.Add(new ProjectScheduledJobRun
        {
            ScheduledJobId = job.Id, TriggeredBy = default, StartedUtc = DateTime.UtcNow.AddHours(-1),
            Status = ProjectScheduledJobRunStatus.Failed, ErrorMessage = "script exited 2"
        });
        await db.SaveChangesAsync();
        return job;
    }

    [TestMethod]
    public async Task Backfill_ScheduledJobLastRunFailed_CreatesSystemFailure()
    {
        var job = await SeedScheduledJobAsync();
        await Backfill().RunOnceAsync();
        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.WorkKind.Should().Be(NotificationWorkKind.ScheduledJob);
        n.ScheduledJobId.Should().Be(job.Id);
        n.ErrorText.Should().Be("script exited 2");
        n.Items.Single().SubjectKey.Should().Be(NotificationSubjects.ScheduledJob(job.Id));
    }

    [TestMethod]
    public async Task Backfill_SoftDeletedProject_Skipped()
    {
        var v = await SeedVersionAsync(await SeedProjectAsync(deleted: true));
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Failed, "x");
        await SeedScheduledJobAsync(projectDeleted: true);
        await Backfill().RunOnceAsync();
        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_FailedLocalModelOperation_NotBroughtIn()
    {
        await SeedJobAsync("LocalModelOperation", "{}", JobStatus.Failed, DateTime.UtcNow.AddHours(-1), "boom");
        await Backfill().RunOnceAsync();
        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_RunTwice_SecondRunDoesNothing()
    {
        var v = await SeedVersionAsync();
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Failed, "x");
        (await Backfill().RunOnceAsync()).Should().BeTrue();
        var before = (await AllAsync()).Count;

        (await Backfill().RunOnceAsync()).Should().BeFalse();

        (await AllAsync()).Count.Should().Be(before);
        await using var db = Db();
        (await db.NotificationSystemStates.SingleAsync(s => s.Id == 1)).BackfillCompletedUtc.Should().NotBeNull();
    }

    [TestMethod]
    public async Task Backfill_FailedFilesInSoftDeletedProject_NotImported()
    {
        var pid = await SeedProjectAsync(deleted: true);
        var v = await SeedVersionAsync(pid);
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Failed, "shadow error");
        var nbShadowFile = await SeedNotebookFileAsync(pid);
        await SeedNotebookShadowAsync(nbShadowFile, MarkdownExtractionStatus.Failed, "nb shadow error");
        var jobOnly = await SeedNotebookFileAsync(pid);
        await SeedNotebookShadowAsync(jobOnly, MarkdownExtractionStatus.Completed, null, indexed: false);
        await SeedJobAsync("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{jobOnly}\"}}", JobStatus.Failed, DateTime.UtcNow.AddMinutes(-5), "timeout");
        var jobOnlyContent = await SeedVersionAsync(pid);
        await SeedJobAsync("IndexContentMarkdownShadow", $"{{\"ContentFileVersionId\":\"{jobOnlyContent}\"}}", JobStatus.Failed, DateTime.UtcNow.AddMinutes(-5), "timeout");

        await Backfill().RunOnceAsync();

        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_FailedShadowOnSupersededVersion_NotImported()
    {
        var v1 = await SeedVersionAsync();
        await SeedNextVersionAsync(v1);
        await SeedContentShadowAsync(v1, MarkdownExtractionStatus.Failed, "old version failed");
        await SeedJobAsync("IndexContentMarkdownShadow", $"{{\"ContentFileVersionId\":\"{v1}\"}}", JobStatus.Failed, DateTime.UtcNow.AddMinutes(-5), "x");

        await Backfill().RunOnceAsync();

        (await AllAsync()).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_FailureOlderThanRetention_IsVisibleAndSurvivesPrune_ItemKeepsOriginalTime()
    {
        var failedAt = DateTime.UtcNow.AddDays(-45);
        var v = await SeedVersionAsync();
        await SeedContentShadowAsync(v, MarkdownExtractionStatus.Failed, "Docling 500", created: failedAt);
        await SeedJobAsync("RebuildEmbeddings", "{}", JobStatus.Failed, failedAt, "bad key");
        var before = DateTime.UtcNow;

        await Backfill().RunOnceAsync();

        var now = DateTime.UtcNow;
        await using (var db = Db())
        {
            // Still broken today, so it's news today: the entry is dated by the import, the item by the original failure.
            var visible = await db.Notifications.Include(n => n.Items).VisibleTo(db, Guid.NewGuid(), Role.Admin, now, null).ToListAsync();
            visible.Should().HaveCount(2);
            visible.Should().OnlyContain(n => n.CreatedUtc >= before && n.LastActivityUtc >= before && n.FoundAtUpgrade);
            visible.SelectMany(n => n.Items).Should().OnlyContain(i => i.FailedUtc == failedAt);
        }

        await new NotificationRetention(Db()).PruneAsync(now);
        (await AllAsync()).Should().HaveCount(2);
    }

    [TestMethod]
    public async Task Backfill_JoiningLiveEntry_DoesNotMoveItsActivityBackwards()
    {
        var live = await SeedVersionAsync();
        var old = await SeedVersionAsync();
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(live), "embed failed"));
        var liveActivity = (await AllAsync()).Single().LastActivityUtc;
        await SeedContentShadowAsync(old, MarkdownExtractionStatus.Completed, "embed failed", indexed: false, created: DateTime.UtcNow.AddDays(-45));

        await Backfill().RunOnceAsync();

        var n = (await AllAsync()).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(2);
        n.LastActivityUtc.Should().BeOnOrAfter(liveActivity);
    }

    [TestMethod]
    public async Task Backfill_FailedShadowOnLatestVersion_IsImported()
    {
        var v1 = await SeedVersionAsync();
        var v2 = await SeedNextVersionAsync(v1);
        await SeedContentShadowAsync(v1, MarkdownExtractionStatus.Failed, "old version failed");
        await SeedContentShadowAsync(v2, MarkdownExtractionStatus.Failed, "new version failed");

        await Backfill().RunOnceAsync();

        var items = (await AllAsync()).SelectMany(n => n.Items).ToList();
        items.Should().ContainSingle().Which.SubjectKey.Should().Be(NotificationSubjects.ContentFileVersion(v2));
    }
}
