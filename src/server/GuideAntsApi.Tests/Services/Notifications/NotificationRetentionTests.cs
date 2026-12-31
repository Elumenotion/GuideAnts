using FluentAssertions;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class NotificationRetentionTests : NotificationMaintenanceTestBase
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private NotificationRetention Retention() => new(Factory.CreateDbContext());

    [TestMethod]
    public async Task Prune_RemovesEntriesOlderThan30Days()
    {
        var oldV = await SeedVersionAsync();
        var newV = await SeedVersionAsync();
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(oldV), "old error"),
            new(AtUtc: Now.AddDays(-31)));
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(newV), "new error"),
            new(AtUtc: Now.AddDays(-1)));

        var removed = await Retention().PruneAsync(Now);

        removed.Should().BeGreaterThan(0);
        await using var db = Db();
        var left = await db.Notifications.Include(n => n.Items).ToListAsync();
        left.Should().ContainSingle().Which.Items.Single().SubjectKey.Should().Be(NotificationSubjects.ContentFileVersion(newV));
        (await db.NotificationItems.CountAsync()).Should().Be(1);
    }

    [TestMethod]
    public async Task Prune_RemovesItemsOfDeletedFiles_RecomputesCounts_AndDropsEmptyEntries()
    {
        var a = await SeedVersionAsync();
        var b = await SeedVersionAsync();
        var c = await SeedVersionAsync();
        var lone = await SeedVersionAsync();
        foreach (var (v, i) in new[] { a, b, c }.Select((v, i) => (v, i)))
            await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(v), "same error"),
                new(AtUtc: Now.AddMinutes(-30 + i)));
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Extraction, NotificationSubjects.ContentFileVersion(lone), "other error"),
            new(AtUtc: Now.AddMinutes(-20)));
        await Recorder.MarkFixedAsync(NotificationSubjects.ContentFileVersion(b), [NotificationWorkKind.Indexing]);

        await using (var db = Db())
        {
            // Delete file c's version and the lone one.
            db.ContentFileVersions.RemoveRange(db.ContentFileVersions.Where(x => x.Id == c || x.Id == lone));
            await db.SaveChangesAsync();
        }

        await Retention().PruneAsync(Now);

        await using var check = Db();
        var all = await check.Notifications.Include(n => n.Items).ToListAsync();
        var grouped = all.Should().ContainSingle().Subject;
        grouped.ItemCount.Should().Be(2);
        grouped.FixedCount.Should().Be(1);
        grouped.Items.Should().HaveCount(2);
    }

    [TestMethod]
    public async Task Prune_RemovesChatTurnCompletionsOfDeletedConversations()
    {
        var pid = await SeedProjectAsync();
        Guid notebookId;
        await using (var db = Db())
        {
            var nb = new Notebook { Id = Guid.NewGuid(), Title = "nb", Slug = $"nb-{Guid.NewGuid():N}", ProjectId = pid };
            db.Notebooks.Add(nb);
            notebookId = nb.Id;
            await db.SaveChangesAsync();
        }

        async Task<Guid> SeedTurnAsync()
        {
            var conversationId = Guid.NewGuid();
            await Recorder.RecordCompletionAsync(new(
                NotificationWorkKind.ChatTurn,
                NotificationSubjects.ChatTurn(conversationId),
                "Guide replied in \"nb\"",
                Guid.NewGuid(),
                new NotificationLink(NotificationLinkKinds.Conversation, ProjectId: pid, NotebookId: notebookId, ConversationId: conversationId)),
                new(AtUtc: Now));
            return conversationId;
        }

        var gone = await SeedTurnAsync();
        var keptConversation = await SeedTurnAsync();

        // Delete only the first conversation.
        await using (var db = Db())
        {
            db.NotebookConversations.Add(new NotebookConversation { Id = gone, NotebookId = notebookId, Title = "chat", Created = Now });
            await db.SaveChangesAsync();
            db.NotebookConversations.Remove(db.NotebookConversations.Single(c => c.Id == gone));
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            db.NotebookConversations.Add(new NotebookConversation { Id = keptConversation, NotebookId = notebookId, Title = "chat", Created = Now });
            await db.SaveChangesAsync();
        }

        await Retention().PruneAsync(Now);

        await using var check = Db();
        var left = await check.Notifications.Include(n => n.Items).ToListAsync();
        var entry = left.Should().ContainSingle().Subject;
        entry.Items.Single().SubjectKey.Should().Be(NotificationSubjects.ChatTurn(keptConversation));
    }

    [TestMethod]
    public async Task Prune_RemovesItemsOfDeletedProjects()
    {
        var pid = await SeedProjectAsync();
        var v = await SeedVersionAsync(pid);
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(v), "x"), new(AtUtc: Now.AddHours(-1)));
        await using (var db = Db())
        {
            (await db.Projects.SingleAsync(p => p.Id == pid)).Deleted = true;
            await db.SaveChangesAsync();
        }

        await Retention().PruneAsync(Now);

        await using var check = Db();
        (await check.Notifications.CountAsync()).Should().Be(0);
    }

    [TestMethod]
    public async Task Prune_LeavesUnparseableAndExistingSubjectsAlone()
    {
        var v = await SeedVersionAsync();
        await Recorder.RecordFileFailureAsync(new(NotificationWorkKind.Indexing, NotificationSubjects.ContentFileVersion(v), "x"), new(AtUtc: Now.AddHours(-1)));
        await Recorder.RecordSystemFailureAsync(new(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", "bad"),
            new(AtUtc: Now.AddHours(-1)));

        var removed = await Retention().PruneAsync(Now);

        removed.Should().Be(0);
        await using var db = Db();
        (await db.Notifications.CountAsync()).Should().Be(2);
    }
}
