using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.BackgroundJobs.Notifications;

[TestClass]
public sealed class JobOutcomeNotifierTests
{
    private TestDbContextFactory _factory = null!;
    private RecordingNotificationRecorder Recorder = null!;
    private JobOutcomeNotifier Notifier = null!;

    [TestInitialize]
    public void Init()
    {
        _factory = TestDbContextFactory.FromInMemory($"outcome-{Guid.NewGuid():N}");
        Recorder = new RecordingNotificationRecorder();
        Notifier = new JobOutcomeNotifier(_factory, Recorder, NullLogger<JobOutcomeNotifier>.Instance);
    }

    private async Task<Guid> SeedContentShadowAsync(MarkdownExtractionStatus status, bool isIndexed, string? error = null)
    {
        var v = Guid.NewGuid();
        await using var db = _factory.CreateDbContext();
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            Id = Guid.NewGuid(), OriginalContentFileVersionId = v, Status = status, IsIndexed = isIndexed,
            ErrorMessage = error, StoragePath = "/x", ContentHash = "h"
        });
        await db.SaveChangesAsync();
        return v;
    }

    private static JobOutcome Outcome(string type, object payload, string? error = null) =>
        new(Guid.NewGuid(), type, JsonSerializer.Serialize(payload), error);

    [TestMethod]
    public async Task Succeeded_IndexJobWithErrorAndNotIndexed_RecordsIndexingFailureWithJobType()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Completed, isIndexed: false, error: "Markdown shadow file missing at '/x'.");
        await Notifier.OnJobSucceededAsync(Outcome("IndexContentMarkdownShadow", new IndexContentMarkdownShadowJob(v)), default);
        Recorder.FileFailures.Should().ContainSingle(f => f.WorkKind == NotificationWorkKind.Indexing
            && f.SubjectKey == NotificationSubjects.ContentFileVersion(v) && f.JobType == "IndexContentMarkdownShadow");
    }

    [TestMethod]
    public async Task Succeeded_IndexJobWithIndexedShadow_MarksIndexingFixed()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Completed, isIndexed: true);
        await Notifier.OnJobSucceededAsync(Outcome("IndexContentMarkdownShadow", new IndexContentMarkdownShadowJob(v)), default);
        Recorder.Fixed.Should().ContainSingle(f => f.SubjectKey == NotificationSubjects.ContentFileVersion(v)
            && f.Kinds.SequenceEqual(new[] { NotificationWorkKind.Indexing }));
        Recorder.FileFailures.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Succeeded_ExtractJobShadowCompleted_MarksExtractionAndTranscriptionFixed()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Completed, isIndexed: false);
        await Notifier.OnJobSucceededAsync(Outcome("ExtractContentVersionMarkdown", new ExtractContentVersionMarkdownJob(v)), default);
        Recorder.Fixed.Should().ContainSingle(f => f.SubjectKey == NotificationSubjects.ContentFileVersion(v)
            && f.Kinds.SequenceEqual(new[] { NotificationWorkKind.Extraction, NotificationWorkKind.Transcription }));
    }

    [TestMethod]
    public async Task Succeeded_ExtractJobShadowSkipped_MarksFixedAndRecordsNoFailure()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Skipped, isIndexed: false);
        await Notifier.OnJobSucceededAsync(Outcome("ExtractContentVersionMarkdown", new ExtractContentVersionMarkdownJob(v)), default);
        Recorder.Fixed.Should().HaveCount(1);
        Recorder.FileFailures.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Succeeded_ExtractJobShadowFailed_RecordsExtractionFailure()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Failed, isIndexed: false, error: "boom");
        await Notifier.OnJobSucceededAsync(Outcome("ExtractContentVersionMarkdown", new ExtractContentVersionMarkdownJob(v)), default);
        Recorder.FileFailures.Should().ContainSingle(f => f.WorkKind == NotificationWorkKind.Extraction && f.Error == "boom"
            && f.JobType == "ExtractContentVersionMarkdown");
    }

    [TestMethod]
    public async Task Succeeded_ExtractJobDispatchedToTranscription_DoesNothing()
    {
        var v = await SeedContentShadowAsync(MarkdownExtractionStatus.Processing, isIndexed: false);
        await Notifier.OnJobSucceededAsync(Outcome("ExtractContentVersionMarkdown", new ExtractContentVersionMarkdownJob(v)), default);
        Recorder.Fixed.Should().BeEmpty();
        Recorder.FileFailures.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Succeeded_RebuildWithStarter_MarksFixedAndRecordsCompletion()
    {
        var starter = Guid.NewGuid();
        await Notifier.OnJobSucceededAsync(Outcome("RebuildEmbeddings", new RebuildEmbeddingsJob(starter)), default);
        Recorder.Fixed.Should().ContainSingle(f => f.SubjectKey == NotificationSubjects.EmbeddingsRebuild
            && f.Kinds.SequenceEqual(new[] { NotificationWorkKind.EmbeddingRebuild }));
        var c = Recorder.Completions.Should().ContainSingle().Subject;
        c.RecipientUserId.Should().Be(starter);
        c.Title.Should().Be("Embedding rebuild finished");
        c.Link!.SettingsTab.Should().Be("services");
    }

    [TestMethod]
    public async Task FailedPermanently_IndexJob_RecordsFileFailure()
    {
        var v = Guid.NewGuid();
        await Notifier.OnJobFailedPermanentlyAsync(Outcome("IndexContentMarkdownShadow", new IndexContentMarkdownShadowJob(v), "kaput"), default);
        Recorder.FileFailures.Should().ContainSingle(f => f.WorkKind == NotificationWorkKind.Indexing
            && f.SubjectKey == NotificationSubjects.ContentFileVersion(v) && f.Error == "kaput");
    }

    [TestMethod]
    public async Task FailedPermanently_Rebuild_RecordsSystemFailureWithStarter()
    {
        var starter = Guid.NewGuid();
        await Notifier.OnJobFailedPermanentlyAsync(Outcome("RebuildEmbeddings", new RebuildEmbeddingsJob(starter), "bad"), default);
        var f = Recorder.SystemFailures.Should().ContainSingle().Subject;
        f.WorkKind.Should().Be(NotificationWorkKind.EmbeddingRebuild);
        f.SubjectKey.Should().Be(NotificationSubjects.EmbeddingsRebuild);
        f.Title.Should().Be("Embedding rebuild failed");
        f.StartedByUserId.Should().Be(starter);
        f.Link!.SettingsTab.Should().Be("services");
    }

    [TestMethod]
    public async Task FailedPermanently_ScheduledJob_RecordsSystemFailureWithJobName()
    {
        var projectId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        await using (var db = _factory.CreateDbContext())
        {
            db.ProjectScheduledJobs.Add(new ProjectScheduledJob { Id = jobId, ProjectId = projectId, Name = "Nightly", RowVersion = [1] });
            await db.SaveChangesAsync();
        }
        await Notifier.OnJobFailedPermanentlyAsync(Outcome("ProjectScheduledJobExecution", new ProjectScheduledJobExecutionJob(jobId, "cron"), "err"), default);
        var f = Recorder.SystemFailures.Should().ContainSingle().Subject;
        f.Title.Should().Be("Scheduled job \"Nightly\" failed");
        f.Link!.ProjectId.Should().Be(projectId);
        f.Link.ScheduledJobId.Should().Be(jobId);
    }

    [TestMethod]
    public async Task FailedPermanently_ScheduledJobMissing_RecordsNothing()
    {
        await Notifier.OnJobFailedPermanentlyAsync(Outcome("ProjectScheduledJobExecution", new ProjectScheduledJobExecutionJob(Guid.NewGuid(), "cron"), "err"), default);
        Recorder.SystemFailures.Should().BeEmpty();
    }

    /// <summary>Versions 1..count of one content file; returns their ids in version order.</summary>
    private async Task<List<Guid>> SeedVersionsAsync(int count)
    {
        await using var db = _factory.CreateDbContext();
        var file = new ContentFile { FileName = "a.pdf", Path = "a.pdf", RelativePath = "a.pdf", FileSize = 1, ContentType = "text/plain", ProjectId = Guid.NewGuid() };
        file.GenerateDocumentId();
        db.ContentFiles.Add(file);
        var ids = new List<Guid>();
        for (var i = 1; i <= count; i++)
        {
            var v = new ContentFileVersion
            {
                Id = Guid.NewGuid(), ContentFileId = file.Id, VersionNumber = i, FileName = "a.pdf", Path = "a.pdf",
                RelativePath = "a.pdf", FileSize = 1, ContentType = "text/plain"
            };
            db.ContentFileVersions.Add(v);
            ids.Add(v.Id);
        }
        await db.SaveChangesAsync();
        return ids;
    }

    private async Task SeedShadowAsync(Guid versionId, MarkdownExtractionStatus status, bool isIndexed)
    {
        await using var db = _factory.CreateDbContext();
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            Id = Guid.NewGuid(), OriginalContentFileVersionId = versionId, Status = status, IsIndexed = isIndexed,
            StoragePath = "/x", ContentHash = "h"
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedOpenItemAsync(Guid versionId, NotificationWorkKind kind, bool fixedAlready = false)
    {
        await using var db = _factory.CreateDbContext();
        var now = DateTime.UtcNow;
        var n = new Notification
        {
            Category = NotificationCategory.FileFailure, Audience = NotificationAudience.ApprovedUsers, WorkKind = kind,
            Title = "t", CreatedUtc = now, LastActivityUtc = now, ItemCount = 1, LinkKind = NotificationLinkKinds.Items
        };
        db.Notifications.Add(n);
        db.NotificationItems.Add(new NotificationItem
        {
            NotificationId = n.Id, SubjectKey = NotificationSubjects.ContentFileVersion(versionId), DisplayName = "a.pdf",
            FailedUtc = now, FixedUtc = fixedAlready ? now : null
        });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task Succeeded_ExtractJobOnNewerVersion_MarksOlderVersionsOpenItemsFixed()
    {
        var v = await SeedVersionsAsync(3);
        await SeedOpenItemAsync(v[0], NotificationWorkKind.Extraction);
        await SeedOpenItemAsync(v[1], NotificationWorkKind.Extraction, fixedAlready: true);
        await SeedShadowAsync(v[2], MarkdownExtractionStatus.Completed, isIndexed: false);

        await Notifier.OnJobSucceededAsync(Outcome("ExtractContentVersionMarkdown", new ExtractContentVersionMarkdownJob(v[2])), default);

        Recorder.Fixed.Select(f => f.SubjectKey).Should().BeEquivalentTo(new[]
        {
            NotificationSubjects.ContentFileVersion(v[2]), NotificationSubjects.ContentFileVersion(v[0])
        });
        Recorder.Fixed.Should().OnlyContain(f => f.Kinds.SequenceEqual(new[] { NotificationWorkKind.Extraction, NotificationWorkKind.Transcription }));
    }

    [TestMethod]
    public async Task Succeeded_IndexJobOnNewerVersion_MarksOlderVersionsIndexingFixed()
    {
        var v = await SeedVersionsAsync(2);
        await SeedOpenItemAsync(v[0], NotificationWorkKind.Indexing);
        await SeedShadowAsync(v[1], MarkdownExtractionStatus.Completed, isIndexed: true);

        await Notifier.OnJobSucceededAsync(Outcome("IndexContentMarkdownShadow", new IndexContentMarkdownShadowJob(v[1])), default);

        Recorder.Fixed.Should().Contain(f => f.SubjectKey == NotificationSubjects.ContentFileVersion(v[0])
            && f.Kinds.SequenceEqual(new[] { NotificationWorkKind.Indexing }));
    }

    [TestMethod]
    public async Task Succeeded_DirectTextIndexOnNewerVersion_MarksOlderVersionsIndexingFixed()
    {
        var v = await SeedVersionsAsync(2);
        await SeedOpenItemAsync(v[0], NotificationWorkKind.Indexing);

        await Notifier.OnJobSucceededAsync(Outcome("IndexDirectTextFile", new IndexDirectTextFileJob(v[1], true)), default);

        Recorder.Fixed.Select(f => f.SubjectKey).Should().BeEquivalentTo(new[]
        {
            NotificationSubjects.ContentFileVersion(v[1]), NotificationSubjects.ContentFileVersion(v[0])
        });
        Recorder.Fixed.Should().OnlyContain(f => f.Kinds.SequenceEqual(new[] { NotificationWorkKind.Indexing }));
    }

    [TestMethod]
    public async Task Succeeded_OlderVersion_DoesNotFixNewerVersionItems()
    {
        var v = await SeedVersionsAsync(2);
        await SeedOpenItemAsync(v[1], NotificationWorkKind.Indexing);
        await SeedShadowAsync(v[0], MarkdownExtractionStatus.Completed, isIndexed: true);

        await Notifier.OnJobSucceededAsync(Outcome("IndexContentMarkdownShadow", new IndexContentMarkdownShadowJob(v[0])), default);

        Recorder.Fixed.Should().ContainSingle().Which.SubjectKey.Should().Be(NotificationSubjects.ContentFileVersion(v[0]));
    }

    [TestMethod]
    public async Task UnknownJobType_DoesNothing()
    {
        var o = new JobOutcome(Guid.NewGuid(), "SomethingElse", "{}", "x");
        await Notifier.OnJobSucceededAsync(o, default);
        await Notifier.OnJobFailedPermanentlyAsync(o, default);
        Recorder.FileFailures.Should().BeEmpty();
        Recorder.SystemFailures.Should().BeEmpty();
        Recorder.Completions.Should().BeEmpty();
        Recorder.Fixed.Should().BeEmpty();
    }
}
