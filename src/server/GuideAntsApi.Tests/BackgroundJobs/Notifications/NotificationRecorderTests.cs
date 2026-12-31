using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.BackgroundJobs.Notifications;

[TestClass]
public sealed class NotificationRecorderTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private TestDbContextFactory _factory = null!;
    private NotificationRecorder Recorder = null!;

    [TestInitialize]
    public void Init()
    {
        _factory = TestDbContextFactory.FromInMemory($"notif-{Guid.NewGuid():N}");
        Recorder = new NotificationRecorder(_factory, new NotificationSubjectResolver(), NullLogger<NotificationRecorder>.Instance);
    }

    private ApplicationDbContext Db() => _factory.CreateDbContext();

    private async Task<Guid> SeedProjectAsync(bool system = false, bool deleted = false)
    {
        await using var db = Db();
        var id = Guid.NewGuid();
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = id, Title = "p", Slug = $"p-{id:N}", IsSystemProject = system, Deleted = deleted  });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Guid> SeedContentVersionAsync(Guid? projectId = null, string fileName = "doc.pdf")
    {
        var pid = projectId ?? await SeedProjectAsync();
        await using var db = Db();
        var file = new ContentFile { FileName = fileName, Path = fileName, RelativePath = fileName, FileSize = 1, ContentType = "text/plain", ProjectId = pid };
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

    /// <summary>Adds version (n+1) to the same content file as <paramref name="versionId"/>.</summary>
    private async Task<Guid> SeedNextVersionAsync(Guid versionId)
    {
        await using var db = Db();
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

    private async Task<Guid> SeedAssistantFileAsync(AssistantKind kind)
    {
        await using var db = Db();
        var assistant = new Assistant { Id = Guid.NewGuid(), Kind = kind };
        var file = new AssistantFile { Id = Guid.NewGuid(), AssistantId = assistant.Id, RelativePath = "kb/guide.md" };
        db.Assistants.Add(assistant);
        db.AssistantFiles.Add(file);
        await db.SaveChangesAsync();
        return file.Id;
    }

    private static FileFailure Fail(Guid versionId, string error, NotificationWorkKind kind = NotificationWorkKind.Indexing) =>
        new(kind, NotificationSubjects.ContentFileVersion(versionId), error);

    [TestMethod]
    public async Task RecordFileFailure_SameKindAndNormalizedErrorWithinWindow_JoinsOneGroup()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(a), "Markdown shadow file missing at '/x/1.md'."), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(b), "Markdown shadow file missing at '/y/2.md'."), new(AtUtc: T0.AddMinutes(5)));
        var n = (await Db().Notifications.Include(x => x.Items).ToListAsync()).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(2); n.Audience.Should().Be(NotificationAudience.ApprovedUsers);
        n.Title.Should().Be("2 files couldn't be indexed for search"); n.LastActivityUtc.Should().Be(T0.AddMinutes(5));
    }

    [TestMethod]
    public async Task RecordFileFailure_AfterWindow_StartsNewGroup()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0.AddMinutes(11)));
        (await Db().Notifications.CountAsync()).Should().Be(2);
    }

    [TestMethod]
    public async Task RecordFileFailure_IgnoreGroupWindow_JoinsOldGroup()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0.AddHours(3), IgnoreGroupWindow: true));
        (await Db().Notifications.CountAsync()).Should().Be(1);
    }

    [TestMethod]
    public async Task RecordFileFailure_DifferentError_StartsNewGroup()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "401 Unauthorized"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(b, "500 Internal Server Error"), new(AtUtc: T0));
        (await Db().Notifications.CountAsync()).Should().Be(2);
    }

    [TestMethod]
    public async Task RecordFileFailure_SystemProjectFile_GoesToAdminsAndNeverSharesWithOrdinaryFiles()
    {
        var sys = await SeedContentVersionAsync(await SeedProjectAsync(system: true));
        var ord = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(sys, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(ord, "boom"), new(AtUtc: T0));
        var list = await Db().Notifications.ToListAsync();
        list.Should().HaveCount(2);
        list.Select(x => x.Audience).Should().BeEquivalentTo(new[] { NotificationAudience.Admins, NotificationAudience.ApprovedUsers });
    }

    [TestMethod]
    [DataRow(AssistantKind.Assistant, "assistantFile")]
    [DataRow(AssistantKind.Guide, "guideFile")]
    public async Task RecordFileFailure_AssistantFile_GoesToAdmins(AssistantKind kind, string linkKind)
    {
        var id = await SeedAssistantFileAsync(kind);
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.AssistantFile(id), "boom"), new(AtUtc: T0));
        var n = (await Db().Notifications.Include(x => x.Items).ToListAsync()).Should().ContainSingle().Subject;
        n.Audience.Should().Be(NotificationAudience.Admins);
        n.Items.Single().LinkKind.Should().Be(linkKind);
        n.Items.Single().DisplayName.Should().Be("guide.md");
    }

    [TestMethod]
    public async Task RecordFileFailure_SoftDeletedProject_RecordsNothing()
    {
        var v = await SeedContentVersionAsync(await SeedProjectAsync(deleted: true));
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        (await Db().Notifications.CountAsync()).Should().Be(0);
    }

    [TestMethod]
    public async Task RecordFileFailure_SameFileTwice_UpdatesItemNotCount()
    {
        var v = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0.AddMinutes(2)));
        var n = (await Db().Notifications.Include(x => x.Items).ToListAsync()).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(1);
        n.Items.Single().FailedUtc.Should().Be(T0.AddMinutes(2));
        n.Title.Should().Be("doc.pdf couldn't be indexed for search");
    }

    [TestMethod]
    public async Task MarkFixed_AllItems_SetsFixedUtcWithoutBumpingLastActivity()
    {
        var v = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        var before = DateTime.UtcNow;
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Indexing]);
        var n = await Db().Notifications.SingleAsync();
        n.FixedCount.Should().Be(n.ItemCount);
        n.FixedUtc.Should().NotBeNull().And.BeOnOrAfter(before);
        n.LastActivityUtc.Should().Be(T0);
    }

    [TestMethod]
    public async Task MarkFixed_SomeItems_ReportsPartialCount()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(a), [NotificationWorkKind.Indexing]);
        var n = await Db().Notifications.SingleAsync();
        n.FixedCount.Should().Be(1); n.ItemCount.Should().Be(2); n.FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task MarkFixed_OnlyMatchingWorkKinds()
    {
        var v = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Extraction]);
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.FixedCount.Should().Be(0); n.FixedUtc.Should().BeNull(); n.Items.Single().FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task RecordFileFailure_FixedItemFailsAgain_ReopensItem()
    {
        var v = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(v), [NotificationWorkKind.Indexing]);
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0.AddMinutes(1)));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.ItemCount.Should().Be(1); n.FixedCount.Should().Be(0); n.FixedUtc.Should().BeNull();
        n.Items.Single().FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task RecordFileFailure_FloodOf500_IsOneEntry()
    {
        var pid = await SeedProjectAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 500; i++) ids.Add(await SeedContentVersionAsync(pid, $"f{i}.pdf"));
        for (var i = 0; i < 500; i++)
            await Recorder.RecordFileFailureAsync(Fail(ids[i], "boom"), new(AtUtc: T0.AddSeconds(i)));
        var n = await Db().Notifications.SingleAsync();
        n.ItemCount.Should().Be(500);
        n.Title.Should().Be("500 files couldn't be indexed for search");
    }

    [TestMethod]
    public async Task RecordSystemFailure_SameSubjectAndError_UpdatesOpenEntry()
    {
        var (u1, u2) = (Guid.NewGuid(), Guid.NewGuid());
        var f = new SystemFailure(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", "boom", u1);
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0));
        await Recorder.RecordSystemFailureAsync(f with { StartedByUserId = u2 }, new(AtUtc: T0.AddDays(3)));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.LastActivityUtc.Should().Be(T0.AddDays(3)); n.StartedByUserId.Should().Be(u2);
        n.Audience.Should().Be(NotificationAudience.Admins); n.Items.Should().ContainSingle();
    }

    [TestMethod]
    public async Task RecordSystemFailure_AfterFixed_StartsNewEntry()
    {
        var f = new SystemFailure(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", "boom");
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.EmbeddingsRebuild, [NotificationWorkKind.EmbeddingRebuild]);
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0.AddMinutes(1)));
        (await Db().Notifications.CountAsync()).Should().Be(2);
    }

    [TestMethod]
    public async Task RecordCompletion_CreatesUserEntryForRecipient()
    {
        var u = Guid.NewGuid();
        await Recorder.RecordCompletionAsync(new(NotificationWorkKind.LocalModelOperation, NotificationSubjects.LocalModel("m"), "Model ready", u), new(AtUtc: T0));
        var n = await Db().Notifications.SingleAsync();
        n.Audience.Should().Be(NotificationAudience.User); n.RecipientUserId.Should().Be(u);
        n.ItemCount.Should().Be(1); n.Category.Should().Be(NotificationCategory.Completion);
    }

    [TestMethod]
    public async Task RecordChatTurnCompletion_CreatesUserEntryWithConversationLink()
    {
        var u = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        await Recorder.RecordCompletionAsync(new(
            NotificationWorkKind.ChatTurn,
            NotificationSubjects.ChatTurn(conversationId),
            "Guide replied in \"My notes\"",
            u,
            new NotificationLink(
                NotificationLinkKinds.Conversation,
                ProjectId: Guid.NewGuid(),
                NotebookId: Guid.NewGuid(),
                ConversationId: conversationId)), new(AtUtc: T0));

        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.Category.Should().Be(NotificationCategory.Completion);
        n.Audience.Should().Be(NotificationAudience.User);
        n.RecipientUserId.Should().Be(u);
        n.WorkKind.Should().Be(NotificationWorkKind.ChatTurn);
        n.LinkKind.Should().Be(NotificationLinkKinds.Conversation);
        n.ConversationId.Should().Be(conversationId);
        n.ItemCount.Should().Be(1);
        var item = n.Items.Single();
        item.SubjectKey.Should().Be(NotificationSubjects.ChatTurn(conversationId));
        item.ConversationId.Should().Be(conversationId);
    }

    [TestMethod]
    public async Task Recorder_DatabaseThrows_DoesNotThrow()
    {
        var recorder = new NotificationRecorder(new ThrowingFactory(), new NotificationSubjectResolver(), NullLogger<NotificationRecorder>.Instance);
        var v = Guid.NewGuid();
        var act = async () =>
        {
            await recorder.RecordFileFailureAsync(Fail(v, "x"));
            await recorder.RecordSystemFailureAsync(new(NotificationWorkKind.StartupCheck, "startup:x", "t", "e"));
            await recorder.RecordCompletionAsync(new(NotificationWorkKind.LocalModelOperation, "local-model:m", "t", Guid.NewGuid()));
            await recorder.MarkFixedAsync("startup:x", [NotificationWorkKind.StartupCheck]);
        };
        await act.Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task RecordFileFailure_NewItemJoinsFullyFixedGroup_ClearsFixedUtc()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(a), [NotificationWorkKind.Indexing]);
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0.AddMinutes(1)));
        var n = await Db().Notifications.SingleAsync();
        n.ItemCount.Should().Be(2); n.FixedCount.Should().Be(1); n.FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task MarkFixed_SkipsCompletionEntries()
    {
        var subject = NotificationSubjects.LocalModel("m");
        await Recorder.RecordCompletionAsync(new(NotificationWorkKind.LocalModelOperation, subject, "Model ready", Guid.NewGuid()), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(subject, [NotificationWorkKind.LocalModelOperation]);
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.FixedCount.Should().Be(0); n.FixedUtc.Should().BeNull(); n.Items.Single().FixedUtc.Should().BeNull();
    }

    [TestMethod]
    public async Task Recorder_CancelledToken_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var v = await SeedContentVersionAsync();
        await ((Func<Task>)(() => Recorder.RecordFileFailureAsync(Fail(v, "x"), null, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => Recorder.RecordSystemFailureAsync(new(NotificationWorkKind.StartupCheck, "startup:x", "t", "e"), null, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => Recorder.RecordCompletionAsync(new(NotificationWorkKind.LocalModelOperation, "local-model:m", "t", Guid.NewGuid()), null, cts.Token))).Should().ThrowAsync<OperationCanceledException>();
        await ((Func<Task>)(() => Recorder.MarkFixedAsync("startup:x", [NotificationWorkKind.StartupCheck], cts.Token))).Should().ThrowAsync<OperationCanceledException>();
    }

    [TestMethod]
    public async Task RecordFileFailure_SupersededContentVersion_RecordsNothing()
    {
        var v1 = await SeedContentVersionAsync();
        var v2 = await SeedNextVersionAsync(v1);
        await Recorder.RecordFileFailureAsync(Fail(v1, "boom"), new(AtUtc: T0));
        (await Db().Notifications.CountAsync()).Should().Be(0);

        await Recorder.RecordFileFailureAsync(Fail(v2, "boom"), new(AtUtc: T0));
        (await Db().NotificationItems.SingleAsync()).SubjectKey.Should().Be(NotificationSubjects.ContentFileVersion(v2));
    }

    [TestMethod]
    public async Task RecordFileFailure_FailedAtUtc_SetsItemTimeAndLeavesEntryAtActivityTime()
    {
        var v = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(v, "boom"), new(AtUtc: T0, FailedAtUtc: T0.AddDays(-45)));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.CreatedUtc.Should().Be(T0);
        n.LastActivityUtc.Should().Be(T0);
        n.Items.Single().FailedUtc.Should().Be(T0.AddDays(-45));
    }

    [TestMethod]
    public async Task RecordFileFailure_EarlierTimeJoiningLiveEntry_NeverMovesTimesBackwards()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0.AddHours(1)));
        // An import of an older failure joins the live entry (no window): neither the entry nor the existing item go back in time.
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0, IgnoreGroupWindow: true));
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0, IgnoreGroupWindow: true));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.LastActivityUtc.Should().Be(T0.AddHours(1));
        n.Items.Single(i => i.SubjectKey == NotificationSubjects.ContentFileVersion(a)).FailedUtc.Should().Be(T0.AddHours(1));
        n.Items.Single(i => i.SubjectKey == NotificationSubjects.ContentFileVersion(b)).FailedUtc.Should().Be(T0);
    }

    [TestMethod]
    public async Task RecordFileFailure_AfterWindow_SubjectStillOpenInOlderGroup_JoinsThatGroup()
    {
        var (a, b) = (await SeedContentVersionAsync(), await SeedContentVersionAsync());
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.RecordFileFailureAsync(Fail(b, "boom"), new(AtUtc: T0.AddMinutes(1)));
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0.AddMinutes(30)));
        var n = (await Db().Notifications.Include(x => x.Items).ToListAsync()).Should().ContainSingle().Subject;
        n.ItemCount.Should().Be(2);
        n.LastActivityUtc.Should().Be(T0.AddMinutes(30));
        n.Items.Single(i => i.SubjectKey == NotificationSubjects.ContentFileVersion(a)).FailedUtc.Should().Be(T0.AddMinutes(30));
    }

    [TestMethod]
    public async Task RecordFileFailure_AfterWindow_SubjectFixedInOlderGroup_StartsNewGroup()
    {
        var a = await SeedContentVersionAsync();
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(a), [NotificationWorkKind.Indexing]);
        await Recorder.RecordFileFailureAsync(Fail(a, "boom"), new(AtUtc: T0.AddMinutes(30)));
        (await Db().Notifications.CountAsync()).Should().Be(2);
    }

    [TestMethod]
    public async Task RecordSystemFailure_JoinWithoutStarter_ClearsStaleStarter()
    {
        var f = new SystemFailure(NotificationWorkKind.ScheduledJob, NotificationSubjects.ScheduledJob(Guid.NewGuid()), "Scheduled job failed", "boom", Guid.NewGuid());
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0));
        // The next failure comes from the cron schedule: nobody started it, so nobody should get a pop-up for it.
        await Recorder.RecordSystemFailureAsync(f with { StartedByUserId = null }, new(AtUtc: T0.AddHours(1)));
        (await Db().Notifications.SingleAsync()).StartedByUserId.Should().BeNull();
    }

    [TestMethod]
    public async Task RecordSystemFailure_EarlierTimeJoiningOpenEntry_NeverMovesTimesBackwards()
    {
        var f = new SystemFailure(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", "boom");
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0.AddDays(3)));
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0, IgnoreGroupWindow: true));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.LastActivityUtc.Should().Be(T0.AddDays(3));
        n.Items.Single().FailedUtc.Should().Be(T0.AddDays(3));
    }

    [TestMethod]
    public async Task RecordSystemFailure_FailedAtUtc_SetsItemTimeAndLeavesEntryAtActivityTime()
    {
        var f = new SystemFailure(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", "boom");
        await Recorder.RecordSystemFailureAsync(f, new(AtUtc: T0, FailedAtUtc: T0.AddDays(-45)));
        var n = await Db().Notifications.Include(x => x.Items).SingleAsync();
        n.CreatedUtc.Should().Be(T0);
        n.LastActivityUtc.Should().Be(T0);
        n.Items.Single().FailedUtc.Should().Be(T0.AddDays(-45));
    }

    private sealed class ThrowingFactory : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => throw new InvalidOperationException("db down");
        public Task<ApplicationDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("db down");
    }
}
