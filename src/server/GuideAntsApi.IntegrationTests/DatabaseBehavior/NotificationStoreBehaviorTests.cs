using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Database;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.IntegrationTests.DatabaseBehavior;

/// <summary>
/// The notification recorder's queries against the real database (SQL Server or Postgres): group-key lookup with the
/// window filter, the resolver's joins, the enum filter in MarkFixed and the open-entry lookup for system failures.
/// The InMemory unit tests run the same LINQ in C# and cannot show that these translate.
/// </summary>
[TestClass]
public sealed class NotificationStoreBehaviorTests
{
    // Whole seconds, UTC: Postgres keeps only microseconds.
    private static readonly DateTime T0 = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private DbContextOptions<ApplicationDbContext> _options = null!;
    private NotificationRecorder _recorder = null!;
    private readonly List<Guid> _projectIds = [];
    private readonly List<Guid> _teamIds = [];
    private readonly List<string> _subjectKeys = [];
    private readonly List<Guid> _jobIds = [];
    private readonly List<Guid> _notebookIds = [];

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
        _recorder = new NotificationRecorder(new OptionsContextFactory(_options), new NotificationSubjectResolver(),
            NullLogger<NotificationRecorder>.Instance);
        await ClearNotificationTablesAsync();
    }

    [TestCleanup]
    public async Task TestCleanup()
    {
        await ClearNotificationTablesAsync();
        await using var db = CreateContext();
        await db.JobQueue.Where(j => _jobIds.Contains(j.Id)).ExecuteDeleteAsync();
        await db.NotebookFileMarkdownShadows.Where(s => _notebookIds.Contains(s.OriginalFile.NotebookId)).ExecuteDeleteAsync();
        await db.ContentFileMarkdownShadows.Where(s => _projectIds.Contains(s.OriginalVersion.ContentFile.ProjectId)).ExecuteDeleteAsync();
        await db.NotebookFiles.Where(f => _notebookIds.Contains(f.NotebookId)).ExecuteDeleteAsync();
        await db.Notebooks.Where(n => _notebookIds.Contains(n.Id)).ExecuteDeleteAsync();
        await db.ContentFileVersions.Where(v => _projectIds.Contains(v.ContentFile.ProjectId)).ExecuteDeleteAsync();
        await db.ContentFiles.Where(f => _projectIds.Contains(f.ProjectId)).ExecuteDeleteAsync();
        await db.Projects.Where(p => _projectIds.Contains(p.Id)).ExecuteDeleteAsync();
        await db.Teams.Where(t => _teamIds.Contains(t.Id)).ExecuteDeleteAsync();
    }

    private async Task ClearNotificationTablesAsync()
    {
        await using var db = CreateContext();
        await db.NotificationItems.ExecuteDeleteAsync();
        await db.Notifications.ExecuteDeleteAsync();
        await db.NotificationUserStates.ExecuteDeleteAsync();
        await db.NotificationSystemStates.ExecuteDeleteAsync();
    }

    [TestMethod]
    public async Task RecordFileFailure_Flood_IsOneEntry()
    {
        var projectId = await SeedProjectAsync();
        var versions = new List<Guid>();
        for (var i = 0; i < 200; i++) versions.Add(await SeedVersionAsync(projectId, $"f{i}.pdf"));

        for (var i = 0; i < versions.Count; i++)
            await _recorder.RecordFileFailureAsync(Fail(versions[i], "Markdown shadow file missing."), new(AtUtc: T0.AddSeconds(i)));

        await using var db = CreateContext();
        var notifications = await NotificationsForAsync(db, versions);
        notifications.Should().ContainSingle().Which.ItemCount.Should().Be(200);
    }

    [TestMethod]
    public async Task RecordFileFailure_FixedItemFailsAgain_ReopensItem()
    {
        var v = await SeedVersionAsync(await SeedProjectAsync(), "a.pdf");
        await _recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        await _recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Indexing]);
        await _recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0.AddMinutes(1)));

        await using var db = CreateContext();
        var n = (await NotificationsForAsync(db, [v])).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(1); n.FixedCount.Should().Be(0); n.FixedUtc.Should().BeNull();
        n.Items.Single().FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task RecordFileFailure_SystemProjectFile_GoesToAdmins()
    {
        var v = await SeedVersionAsync(await SeedProjectAsync(system: true), "sys.pdf");
        await _recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));

        await using var db = CreateContext();
        (await NotificationsForAsync(db, [v])).Should().ContainSingle().Which.Audience.Should().Be(NotificationAudience.Admins);
    }

    [TestMethod]
    public async Task MarkFixed_OnlyMatchingWorkKinds()
    {
        var v = await SeedVersionAsync(await SeedProjectAsync(), "a.pdf");
        await _recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        await _recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Extraction]);

        await using var db = CreateContext();
        var n = (await NotificationsForAsync(db, [v])).Should().ContainSingle().Subject;
        n.FixedCount.Should().Be(0); n.FixedUtc.Should().BeNull(); n.Items.Single().FixedUtc.Should().BeNull();

        await _recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Indexing]);
        await using var db2 = CreateContext();
        (await NotificationsForAsync(db2, [v])).Single().FixedCount.Should().Be(1);
    }

    [TestMethod]
    public async Task RecordSystemFailure_SameSubjectAndError_UpdatesOpenEntry()
    {
        var subject = NotificationSubjects.StartupCheck($"it-{Guid.NewGuid():N}");
        _subjectKeys.Add(subject);
        var f = new SystemFailure(NotificationWorkKind.StartupCheck, subject, "Startup check failed", "boom");
        await _recorder.RecordSystemFailureAsync(f, new(AtUtc: T0));
        await _recorder.RecordSystemFailureAsync(f, new(AtUtc: T0.AddDays(3)));

        await using var db = CreateContext();
        var list = await db.Notifications.Include(n => n.Items).Where(n => n.Items.Any(i => i.SubjectKey == subject)).ToListAsync();
        list.Should().ContainSingle().Which.LastActivityUtc.Should().Be(T0.AddDays(3));
    }

    // ----- Task 9: upgrade backfill and retention -----

    private NotificationBackfill NewBackfill() =>
        new(CreateContext(), _recorder, NullLogger<NotificationBackfill>.Instance);

    private async Task<Guid> SeedNotebookFileAsync(Guid projectId)
    {
        await using var db = CreateContext();
        var nb = new Notebook { Id = Guid.NewGuid(), Title = "nb", Slug = $"nb-{Guid.NewGuid():N}", ProjectId = projectId };
        var f = new NotebookFile { NotebookId = nb.Id, RelativePath = "data/a.csv", FileSize = 1, FileHash = "h", LastModifiedUtc = T0 };
        f.GenerateDocumentId(nb.Id);
        db.Notebooks.Add(nb);
        await db.SaveChangesAsync();
        db.NotebookFiles.Add(f);
        await db.SaveChangesAsync();
        _notebookIds.Add(nb.Id);
        return f.Id;
    }

    private async Task SeedContentShadowAsync(Guid versionId, MarkdownExtractionStatus status, string? error)
    {
        await using var db = CreateContext();
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            OriginalContentFileVersionId = versionId, ContentHash = "h", StoragePath = "p", FileSize = 1,
            Status = status, ErrorMessage = error, Created = T0
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedNotebookShadowAsync(Guid fileId)
    {
        await using var db = CreateContext();
        db.NotebookFileMarkdownShadows.Add(new NotebookFileMarkdownShadow
        {
            OriginalNotebookFileId = fileId, ContentHash = "h", StoragePath = "p", FileSize = 1,
            Status = MarkdownExtractionStatus.Completed, IsIndexed = false, Created = T0
        });
        await db.SaveChangesAsync();
    }

    /// <summary>Failed or Completed only, so no running test host's job processor can claim the row.</summary>
    private async Task SeedJobAsync(string jobType, string payload, JobStatus status, DateTime updatedUtc, string? error = null)
    {
        await using var db = CreateContext();
        var job = new JobQueue { JobType = jobType, PayloadJson = payload, Status = status, UpdatedUtc = updatedUtc, Created = updatedUtc, ErrorMessage = error };
        db.JobQueue.Add(job);
        await db.SaveChangesAsync();
        _jobIds.Add(job.Id);
    }

    private async Task<List<NotificationItem>> ItemsForAsync(params string[] subjectKeys)
    {
        await using var db = CreateContext();
        return await db.NotificationItems.Include(i => i.Notification).Where(i => subjectKeys.Contains(i.SubjectKey)).ToListAsync();
    }

    [TestMethod]
    public async Task Backfill_FailedShadowsAndLatestFailedJobs_OnBothDatabases()
    {
        var projectId = await SeedProjectAsync();
        var version = await SeedVersionAsync(projectId, "bad.pdf");
        await SeedContentShadowAsync(version, MarkdownExtractionStatus.Failed, "Docling 500");
        var nbFile = await SeedNotebookFileAsync(projectId);
        await SeedNotebookShadowAsync(nbFile);
        await SeedJobAsync("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{nbFile}\"}}", JobStatus.Failed, T0.AddMinutes(1), "timeout");

        (await NewBackfill().RunOnceAsync()).Should().BeTrue();

        var cfv = NotificationSubjects.ContentFileVersion(version);
        var nbf = NotificationSubjects.NotebookFile(nbFile);
        var items = await ItemsForAsync(cfv, nbf);
        items.Select(i => i.SubjectKey).Should().BeEquivalentTo(new[] { cfv, nbf });
        items.Should().OnlyContain(i => i.Notification.FoundAtUpgrade);
        items.Single(i => i.SubjectKey == nbf).Notification.ErrorText.Should().Be("timeout");
        items.Single(i => i.SubjectKey == cfv).Notification.WorkKind.Should().Be(NotificationWorkKind.Extraction);
    }

    [TestMethod]
    public async Task Backfill_LatestJobCompletedAfterFailure_CreatesNothing()
    {
        var projectId = await SeedProjectAsync();
        var nbFile = await SeedNotebookFileAsync(projectId);
        await SeedNotebookShadowAsync(nbFile);
        var payload = $"{{\"NotebookFileId\":\"{nbFile}\"}}";
        await SeedJobAsync("IndexNotebookMarkdownShadow", payload, JobStatus.Failed, T0, "timeout");
        await SeedJobAsync("IndexNotebookMarkdownShadow", payload, JobStatus.Completed, T0.AddMinutes(5));

        await NewBackfill().RunOnceAsync();

        (await ItemsForAsync(NotificationSubjects.NotebookFile(nbFile))).Should().BeEmpty();
    }

    [TestMethod]
    public async Task Backfill_RunTwice_SecondRunDoesNothing()
    {
        var version = await SeedVersionAsync(await SeedProjectAsync(), "bad.pdf");
        await SeedContentShadowAsync(version, MarkdownExtractionStatus.Failed, "boom");
        var key = NotificationSubjects.ContentFileVersion(version);

        (await NewBackfill().RunOnceAsync()).Should().BeTrue();
        var first = await ItemsForAsync(key);
        (await NewBackfill().RunOnceAsync()).Should().BeFalse();

        (await ItemsForAsync(key)).Select(i => i.Id).Should().BeEquivalentTo(first.Select(i => i.Id));
        first.Should().ContainSingle();
    }

    private async Task<Guid> SeedNextVersionAsync(Guid versionId)
    {
        await using var db = CreateContext();
        var prev = await db.ContentFileVersions.AsNoTracking().SingleAsync(v => v.Id == versionId);
        var next = new ContentFileVersion
        {
            Id = Guid.NewGuid(), ContentFileId = prev.ContentFileId, VersionNumber = prev.VersionNumber + 1, FileName = prev.FileName,
            Path = prev.Path, RelativePath = prev.RelativePath, FileSize = 1, ContentType = "text/plain"
        };
        db.ContentFileVersions.Add(next);
        await db.SaveChangesAsync();
        return next.Id;
    }

    [TestMethod]
    public async Task Backfill_SoftDeletedProjectAndSupersededVersion_NotImported_OnBothDatabases()
    {
        var deleted = await SeedProjectAsync();
        var dv = await SeedVersionAsync(deleted, "d.pdf");
        await SeedContentShadowAsync(dv, MarkdownExtractionStatus.Failed, "boom");
        var dnb = await SeedNotebookFileAsync(deleted);
        await SeedNotebookShadowAsync(dnb);
        await SeedJobAsync("IndexNotebookMarkdownShadow", $"{{\"NotebookFileId\":\"{dnb}\"}}", JobStatus.Failed, T0, "timeout");
        await using (var db = CreateContext())
        {
            (await db.Projects.SingleAsync(p => p.Id == deleted)).Deleted = true;
            await db.SaveChangesAsync();
        }

        var live = await SeedProjectAsync();
        var v1 = await SeedVersionAsync(live, "v1.pdf");
        var v2 = await SeedNextVersionAsync(v1);
        var v3 = await SeedVersionAsync(live, "other.pdf");
        await SeedContentShadowAsync(v1, MarkdownExtractionStatus.Failed, "old version");
        await SeedContentShadowAsync(v3, MarkdownExtractionStatus.Failed, "current version");

        await NewBackfill().RunOnceAsync();

        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(dv), NotificationSubjects.NotebookFile(dnb),
            NotificationSubjects.ContentFileVersion(v1), NotificationSubjects.ContentFileVersion(v2))).Should().BeEmpty();
        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(v3))).Should().ContainSingle();
    }

    [TestMethod]
    public async Task Prune_RemovesOldEntriesAndItemsOfDeletedFiles_OnBothDatabases()
    {
        var projectId = await SeedProjectAsync();
        var oldV = await SeedVersionAsync(projectId, "old.pdf");
        var keepV = await SeedVersionAsync(projectId, "keep.pdf");
        var goneV = await SeedVersionAsync(projectId, "gone.pdf");
        await _recorder.RecordFileFailureAsync(new(NotificationWorkKind.Extraction, NotificationSubjects.ContentFileVersion(oldV), "old problem"),
            new(AtUtc: T0.AddDays(-31)));
        await _recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(keepV), "same problem"),
            new(AtUtc: T0.AddMinutes(-5)));
        await _recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(goneV), "same problem"),
            new(AtUtc: T0.AddMinutes(-4)));
        await using (var db = CreateContext())
        {
            await db.ContentFileVersions.Where(v => v.Id == goneV).ExecuteDeleteAsync();
        }

        var removed = await new NotificationRetention(CreateContext()).PruneAsync(T0);

        removed.Should().BeGreaterThan(0);
        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(oldV))).Should().BeEmpty();
        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(goneV))).Should().BeEmpty();
        var kept = (await ItemsForAsync(NotificationSubjects.ContentFileVersion(keepV))).Should().ContainSingle().Subject;
        await using var check = CreateContext();
        var n = await check.Notifications.SingleAsync(x => x.Id == kept.NotificationId);
        n.ItemCount.Should().Be(1);
        n.FixedCount.Should().Be(0);
    }

    // ----- Superseded content-file versions (failures are keyed per version; only the newest version is current) -----

    [TestMethod]
    public async Task RecordFileFailure_SupersededVersion_RecordsNothing_OnBothDatabases()
    {
        var v1 = await SeedVersionAsync(await SeedProjectAsync(), "a.pdf");
        var v2 = await SeedNextVersionAsync(v1);

        await _recorder.RecordFileFailureAsync(Fail(v1, "boom"), new(AtUtc: T0));
        await _recorder.RecordFileFailureAsync(Fail(v2, "boom"), new(AtUtc: T0));

        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(v1))).Should().BeEmpty();
        (await ItemsForAsync(NotificationSubjects.ContentFileVersion(v2))).Should().ContainSingle();
    }

    [TestMethod]
    public async Task NewerVersionSucceeds_FixesOlderVersionsOpenItems_OnBothDatabases()
    {
        var v1 = await SeedVersionAsync(await SeedProjectAsync(), "a.pdf");
        await _recorder.RecordFileFailureAsync(
            new(NotificationWorkKind.Extraction, NotificationSubjects.ContentFileVersion(v1), "Docling 500"), new(AtUtc: T0));
        var v2 = await SeedNextVersionAsync(v1);
        await SeedContentShadowAsync(v2, MarkdownExtractionStatus.Completed, null);
        var notifier = new JobOutcomeNotifier(new OptionsContextFactory(_options), _recorder, NullLogger<JobOutcomeNotifier>.Instance);

        await notifier.OnJobSucceededAsync(new JobOutcome(Guid.NewGuid(), "ExtractContentVersionMarkdown",
            JsonSerializer.Serialize(new ExtractContentVersionMarkdownJob(v2)), null), default);

        var item = (await ItemsForAsync(NotificationSubjects.ContentFileVersion(v1))).Should().ContainSingle().Subject;
        item.FixedUtc.Should().NotBeNull();
        item.Notification.FixedCount.Should().Be(1);
        item.Notification.FixedUtc.Should().NotBeNull();
    }

    [TestMethod]
    public async Task Retry_SupersededVersionItems_AreSkippedAndNeverQueued_OnBothDatabases()
    {
        var v1 = await SeedVersionAsync(await SeedProjectAsync(), "a.pdf");
        var v2 = await SeedNextVersionAsync(v1);
        var indexing = await SeedEntryAsync(NotificationWorkKind.Indexing, "IndexContentMarkdownShadow", v1, v2);
        var extraction = await SeedEntryAsync(NotificationWorkKind.Extraction, null, v1, v2);

        var jobs = new Mock<IJobQueueService>();
        var extractor = new Mock<IMarkdownExtractionService>();
        extractor.Setup(e => e.RetryExtractionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ContentFileMarkdownShadow());
        await using var db = CreateContext();
        var retry = new NotificationRetryService(db, extractor.Object, new IndexingRequeueService(db, jobs.Object),
            NullLogger<NotificationRetryService>.Instance);

        var indexed = await retry.RetryAsync(indexing, Guid.NewGuid(), Role.Contributor);
        var extracted = await retry.RetryAsync(extraction, Guid.NewGuid(), Role.Contributor);

        indexed!.Requeued.Should().Be(1);
        indexed.Skipped.Should().Be(1);
        extracted!.Requeued.Should().Be(1);
        extracted.Skipped.Should().Be(1);
        jobs.Verify(j => j.EnqueueAsync("IndexContentMarkdownShadow",
            It.Is<object>(p => ((IndexContentMarkdownShadowJob)p).ContentFileVersionId == v2),
            It.IsAny<int>(), It.IsAny<DateTime?>(), It.IsAny<Guid?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()), Times.Once);
        jobs.VerifyNoOtherCalls();
        extractor.Verify(e => e.RetryExtractionAsync(v1, It.IsAny<CancellationToken>()), Times.Never);
        extractor.Verify(e => e.RetryExtractionAsync(v2, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>A file-failure entry for the approved-users list with one item per content version, active now.</summary>
    private async Task<Guid> SeedEntryAsync(NotificationWorkKind kind, string? jobType, params Guid[] versionIds)
    {
        await using var db = CreateContext();
        var now = DateTime.UtcNow;
        var n = new Notification
        {
            Category = NotificationCategory.FileFailure, Audience = NotificationAudience.ApprovedUsers, WorkKind = kind, Title = "t",
            GroupKey = $"it-{Guid.NewGuid():N}", CreatedUtc = now, LastActivityUtc = now, ItemCount = versionIds.Length,
            LinkKind = NotificationLinkKinds.Items
        };
        db.Notifications.Add(n);
        await db.SaveChangesAsync();
        foreach (var id in versionIds)
            db.NotificationItems.Add(new NotificationItem
            {
                NotificationId = n.Id, SubjectKey = NotificationSubjects.ContentFileVersion(id), DisplayName = "a.pdf", JobType = jobType, FailedUtc = now
            });
        await db.SaveChangesAsync();
        return n.Id;
    }

    // ----- List: an entry with more items than the per-entry cap -----

    [TestMethod]
    public async Task List_EntryOverItemCap_ReturnsCappedItemsOpenFirst_OnBothDatabases()
    {
        // Whole seconds (Postgres keeps microseconds); recent, so the 30-day visibility rule keeps it.
        var t = DateTime.UtcNow;
        var now = new DateTime(t.Ticks - t.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        Guid id;
        await using (var db = CreateContext())
        {
            var n = new Notification
            {
                Category = NotificationCategory.FileFailure, Audience = NotificationAudience.ApprovedUsers, WorkKind = NotificationWorkKind.Indexing,
                Title = "150 files couldn't be indexed for search", GroupKey = $"it-{Guid.NewGuid():N}", CreatedUtc = now, LastActivityUtc = now,
                ItemCount = 150, FixedCount = 90, LinkKind = NotificationLinkKinds.Items
            };
            db.Notifications.Add(n);
            await db.SaveChangesAsync();
            id = n.Id;
            // 60 open items, older; 90 fixed items, newer: ordering by time alone would put fixed ones first.
            for (var i = 0; i < 150; i++)
            {
                var isFixed = i >= 60;
                db.NotificationItems.Add(new NotificationItem
                {
                    NotificationId = id, SubjectKey = $"cfv:{Guid.NewGuid():N}", DisplayName = $"f{i}.pdf",
                    FailedUtc = now.AddSeconds(-300 + i), FixedUtc = isFixed ? now : null
                });
            }
            await db.SaveChangesAsync();
        }

        await using var read = CreateContext();
        var list = await new NotificationQueryService(read).ListAsync(Guid.NewGuid(), Role.Reader);

        var dto = list.Notifications.Should().ContainSingle(x => x.Id == id).Subject;
        dto.ItemCount.Should().Be(150);
        dto.Items.Should().HaveCount(NotificationRules.MaxItemsPerEntryInList);
        dto.Items.Take(60).Should().OnlyContain(i => i.FixedUtc == null);
        dto.Items.Skip(60).Should().OnlyContain(i => i.FixedUtc != null);
        dto.Items.Take(60).Select(i => i.FailedUtc).Should().BeInDescendingOrder();
    }

    // ----- Backfill: two first runs race on the single system-state row -----

    /// <summary>Inserts the winner's row through another context just before this context's first SaveChanges.</summary>
    private sealed class RacingContext(DbContextOptions<ApplicationDbContext> options, Action<ApplicationDbContext> winner)
        : ApplicationDbContext(options)
    {
        private readonly DbContextOptions<ApplicationDbContext> _options = options;
        private bool _raced;
        public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (!_raced)
            {
                _raced = true;
                await using var other = new ApplicationDbContext(_options);
                winner(other);
                await other.SaveChangesAsync(cancellationToken);
            }
            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    [TestMethod]
    public async Task Backfill_SystemStateFirstInsertRace_LoserReturnsFalseWithoutThrowing_OnBothDatabases()
    {
        await using var db = new RacingContext(_options, o =>
            o.NotificationSystemStates.Add(new NotificationSystemState { Id = 1, BackfillCompletedUtc = T0 }));

        var ran = await new NotificationBackfill(db, _recorder, NullLogger<NotificationBackfill>.Instance).RunOnceAsync();

        ran.Should().BeFalse();
        await using var check = CreateContext();
        (await check.NotificationSystemStates.SingleAsync(s => s.Id == 1)).BackfillCompletedUtc.Should().Be(T0);
    }

    private static FileFailure Fail(Guid versionId, string error) =>
        new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(versionId), error);

    private static async Task<List<Notification>> NotificationsForAsync(ApplicationDbContext db, IReadOnlyCollection<Guid> versionIds)
    {
        var keys = versionIds.Select(NotificationSubjects.ContentFileVersion).ToList();
        return await db.Notifications.Include(n => n.Items)
            .Where(n => n.Items.Any(i => keys.Contains(i.SubjectKey)))
            .ToListAsync();
    }

    private ApplicationDbContext CreateContext() => new(_options);

    private async Task<Guid> SeedProjectAsync(bool system = false)
    {
        await using var db = CreateContext();
        var id = Guid.NewGuid();
        var teamId = await EnsureTeamAsync(db);
        db.Projects.Add(new Project { Id = id, Title = "Notification test project", Slug = $"notif-{id:N}", TeamId = teamId, IsSystemProject = system });
        await db.SaveChangesAsync();
        _projectIds.Add(id);
        return id;
    }

    /// <summary>A team for the project rows; cleanup deletes it by id.</summary>
    private async Task<Guid> EnsureTeamAsync(ApplicationDbContext db)
    {
        var team = new GuideAntsApi.DataModel.Models.Team { Name = $"notif-team-{Guid.NewGuid():N}" };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        _teamIds.Add(team.Id);
        return team.Id;
    }

    private async Task<Guid> SeedVersionAsync(Guid projectId, string fileName)
    {
        await using var db = CreateContext();
        var file = new ContentFile { FileName = fileName, Path = fileName, RelativePath = fileName, FileSize = 1, ContentType = "text/plain", ProjectId = projectId };
        file.GenerateDocumentId();
        var version = new ContentFileVersion
        {
            Id = Guid.NewGuid(), ContentFileId = file.Id, VersionNumber = 1, FileName = fileName, Path = fileName,
            RelativePath = fileName, FileSize = 1, ContentType = "text/plain"
        };
        db.ContentFiles.Add(file);
        await db.SaveChangesAsync();
        db.ContentFileVersions.Add(version);
        await db.SaveChangesAsync();
        return version.Id;
    }

    private sealed class OptionsContextFactory(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
