using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Notifications;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.Notifications;

[TestClass]
public sealed class NotificationQueryServiceTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private DbContextOptions<ApplicationDbContext> _options = null!;

    [TestInitialize]
    public void Init() =>
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

    private NotificationQueryService NewService(ApplicationDbContext db) => new(db);

    private static Notification Note(
        NotificationCategory category, NotificationAudience audience, Guid? recipient = null,
        DateTime? lastActivity = null, NotificationWorkKind kind = NotificationWorkKind.Extraction,
        int itemCount = 1, int fixedCount = 0, Guid? projectId = null)
    {
        var at = lastActivity ?? DateTime.UtcNow;
        return new Notification
        {
            Category = category, Audience = audience, RecipientUserId = recipient, WorkKind = kind,
            Title = "t", CreatedUtc = at, LastActivityUtc = at, ItemCount = itemCount, FixedCount = fixedCount,
            ProjectId = projectId, LinkKind = "none"
        };
    }

    private async Task SeedAsync(params Notification[] notes)
    {
        await using var db = new ApplicationDbContext(_options);
        db.Notifications.AddRange(notes);
        await db.SaveChangesAsync();
    }

    private async Task<NotificationListResponse> ListAsync(Role role)
    {
        await using var db = new ApplicationDbContext(_options);
        return await NewService(db).ListAsync(Me, role);
    }

    [TestMethod]
    public async Task List_AsReader_SeesFileFailuresAndOwnCompletionsButNotSystemFailures()
    {
        await SeedAsync(
            Note(NotificationCategory.SystemFailure, NotificationAudience.Admins),
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers),
            Note(NotificationCategory.Completion, NotificationAudience.User, recipient: Me),
            Note(NotificationCategory.Completion, NotificationAudience.User, recipient: Guid.NewGuid()));
        var r = await ListAsync(Role.Reader);
        r.Notifications.Select(n => n.Category).Should().BeEquivalentTo(new[] { "fileFailure", "completion" });
    }

    [TestMethod]
    public async Task List_AsAdmin_SeesSystemFailures()
    {
        await SeedAsync(
            Note(NotificationCategory.SystemFailure, NotificationAudience.Admins),
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers),
            Note(NotificationCategory.Completion, NotificationAudience.User, recipient: Me),
            Note(NotificationCategory.Completion, NotificationAudience.User, recipient: Guid.NewGuid()));
        var r = await ListAsync(Role.Admin);
        r.Notifications.Should().HaveCount(3);
    }

    [TestMethod]
    public async Task List_AsPending_SeesNothing()
    {
        await SeedAsync(Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers));
        (await ListAsync(Role.Pending)).Notifications.Should().BeEmpty();
    }

    [TestMethod]
    public async Task List_RoleCheckedAtReadTime()
    {
        await SeedAsync(Note(NotificationCategory.SystemFailure, NotificationAudience.Admins));
        (await ListAsync(Role.Admin)).Notifications.Should().HaveCount(1);
        (await ListAsync(Role.Contributor)).Notifications.Should().BeEmpty();
    }

    [TestMethod]
    public async Task List_OlderThan30Days_Hidden()
    {
        await SeedAsync(
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, lastActivity: DateTime.UtcNow.AddDays(-31)),
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers));
        (await ListAsync(Role.Reader)).Notifications.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task ClearAll_HidesExistingButShowsLater()
    {
        await SeedAsync(Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers));
        await using (var db = new ApplicationDbContext(_options))
            await NewService(db).ClearAllAsync(Me);
        (await ListAsync(Role.Reader)).Notifications.Should().BeEmpty();

        await SeedAsync(Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            lastActivity: DateTime.UtcNow.AddSeconds(1)));
        (await ListAsync(Role.Reader)).Notifications.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task UnreadCount_CountsActivityAfterLastOpened()
    {
        await SeedAsync(
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers),
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers));
        (await ListAsync(Role.Reader)).UnreadCount.Should().Be(2);

        DateTime opened;
        await using (var db = new ApplicationDbContext(_options))
            opened = await NewService(db).MarkOpenedAsync(Me);
        var after = await ListAsync(Role.Reader);
        after.UnreadCount.Should().Be(0);
        after.LastOpenedUtc.Should().Be(opened);

        await SeedAsync(Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers,
            lastActivity: DateTime.UtcNow.AddSeconds(2)));
        (await ListAsync(Role.Reader)).UnreadCount.Should().Be(1);
    }

    [TestMethod]
    public async Task List_CapsItemsPerEntryAt100()
    {
        var n = Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, itemCount: 150, fixedCount: 50);
        await SeedAsync(n);
        await using (var db = new ApplicationDbContext(_options))
        {
            for (var i = 0; i < 150; i++)
            {
                db.NotificationItems.Add(new NotificationItem
                {
                    NotificationId = n.Id, SubjectKey = $"cfv:{Guid.NewGuid():N}", DisplayName = $"f{i}",
                    FailedUtc = DateTime.UtcNow.AddMinutes(-i),
                    FixedUtc = i < 50 ? DateTime.UtcNow : null
                });
            }
            await db.SaveChangesAsync();
        }
        var dto = (await ListAsync(Role.Reader)).Notifications.Single();
        dto.Items.Should().HaveCount(100);
        dto.ItemCount.Should().Be(150);
        dto.Items.Should().OnlyContain(i => i.FixedUtc == null);
    }

    [TestMethod]
    public async Task List_NotificationInSoftDeletedProject_Hidden()
    {
        var project = new Project { TeamId = Guid.NewGuid(),  Title = "p", Description = "d", Deleted = true  };
        await using (var db = new ApplicationDbContext(_options))
        {
            db.Projects.Add(project);
            await db.SaveChangesAsync();
        }
        await SeedAsync(
            Note(NotificationCategory.SystemFailure, NotificationAudience.Admins, kind: NotificationWorkKind.ScheduledJob, projectId: project.Id),
            Note(NotificationCategory.SystemFailure, NotificationAudience.Admins));
        (await ListAsync(Role.Admin)).Notifications.Should().HaveCount(1);
    }

    [TestMethod]
    public async Task CanRetry_FalseForReaderAndForFullyFixed()
    {
        await SeedAsync(
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, itemCount: 2, fixedCount: 0),
            Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, itemCount: 2, fixedCount: 2));
        (await ListAsync(Role.Reader)).Notifications.Should().OnlyContain(n => !n.CanRetry);
        var contributor = (await ListAsync(Role.Contributor)).Notifications;
        contributor.Count(n => n.CanRetry).Should().Be(1);
    }

    [TestMethod]
    public async Task Dto_LinkNullForItemsKind_AndIsMineFlag()
    {
        var n = Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers);
        n.LinkKind = "items";
        n.StartedByUserId = Me;
        await SeedAsync(n);
        var dto = (await ListAsync(Role.Reader)).Notifications.Single();
        dto.Link.Should().BeNull();
        dto.IsMine.Should().BeTrue();
        dto.WorkKind.Should().Be("extraction");
    }

    [TestMethod]
    public async Task Dto_CarriesConversationId_ForChatTurnCompletion()
    {
        var conversationId = Guid.NewGuid();
        var n = Note(NotificationCategory.Completion, NotificationAudience.User, recipient: Me,
            kind: NotificationWorkKind.ChatTurn);
        n.LinkKind = "conversation";
        n.ConversationId = conversationId;
        await SeedAsync(n);
        var dto = (await ListAsync(Role.Reader)).Notifications.Single();
        dto.Link.Should().NotBeNull();
        dto.Link!.Kind.Should().Be("conversation");
        dto.Link.ConversationId.Should().Be(conversationId);
        dto.CanRetry.Should().BeFalse();
    }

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
            try
            {
                return await base.SaveChangesAsync(cancellationToken);
            }
            catch (ArgumentException ex)
            {
                // InMemory reports a duplicate key as ArgumentException; relational providers throw DbUpdateException.
                throw new DbUpdateException("duplicate key", ex);
            }
        }
    }

    [TestMethod]
    public async Task MarkOpened_FirstInsertRace_ReloadsAndUpdatesOnlyItsColumn()
    {
        var cleared = DateTime.UtcNow.AddDays(-1);
        await using (var db = new RacingContext(_options, o =>
            o.NotificationUserStates.Add(new NotificationUserState { UserId = Me, ClearedBeforeUtc = cleared })))
        {
            var opened = await NewService(db).MarkOpenedAsync(Me);
            await using var check = new ApplicationDbContext(_options);
            var row = await check.NotificationUserStates.SingleAsync(s => s.UserId == Me);
            row.LastOpenedUtc.Should().Be(opened);
            row.ClearedBeforeUtc.Should().Be(cleared);
        }
    }

    [TestMethod]
    public async Task ClearAll_FirstInsertRace_ReloadsAndUpdatesOnlyItsColumn()
    {
        var opened = DateTime.UtcNow.AddDays(-1);
        await using var db = new RacingContext(_options, o =>
            o.NotificationUserStates.Add(new NotificationUserState { UserId = Me, LastOpenedUtc = opened }));
        await NewService(db).ClearAllAsync(Me);
        await using var check = new ApplicationDbContext(_options);
        var row = await check.NotificationUserStates.SingleAsync(s => s.UserId == Me);
        row.ClearedBeforeUtc.Should().NotBeNull();
        row.LastOpenedUtc.Should().Be(opened);
    }

    [TestMethod]
    public async Task List_ManySmallGroups_EachGetsOwnItems()
    {
        var notes = Enumerable.Range(0, 5)
            .Select(i => Note(NotificationCategory.FileFailure, NotificationAudience.ApprovedUsers, itemCount: 2,
                lastActivity: DateTime.UtcNow.AddMinutes(-i))).ToArray();
        await SeedAsync(notes);
        await using (var db = new ApplicationDbContext(_options))
        {
            foreach (var n in notes)
                for (var k = 0; k < 2; k++)
                    db.NotificationItems.Add(new NotificationItem
                    {
                        NotificationId = n.Id, SubjectKey = $"cfv:{Guid.NewGuid():N}", DisplayName = "f",
                        FailedUtc = DateTime.UtcNow.AddMinutes(-k), FixedUtc = k == 0 ? DateTime.UtcNow : null
                    });
            await db.SaveChangesAsync();
        }
        var list = (await ListAsync(Role.Reader)).Notifications;
        list.Should().OnlyContain(n => n.Items.Count == 2);
        list.Should().OnlyContain(n => n.Items[0].FixedUtc == null && n.Items[1].FixedUtc != null);
    }
}
