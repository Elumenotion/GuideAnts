using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.BackgroundJobs.Notifications;

public interface INotificationRecorder
{
    Task RecordFileFailureAsync(FileFailure failure, RecordOptions? options = null, CancellationToken ct = default);
    Task RecordSystemFailureAsync(SystemFailure failure, RecordOptions? options = null, CancellationToken ct = default);
    Task RecordCompletionAsync(Completion completion, RecordOptions? options = null, CancellationToken ct = default);
    Task MarkFixedAsync(string subjectKey, IReadOnlyCollection<NotificationWorkKind> workKinds, CancellationToken ct = default);
}

/// <summary>
/// Writes notification history. Never throws (except cancellation): notification code must not break the work it watches.
/// Uses tracked entities and SaveChanges only, so it runs the same on SQL Server, Postgres and InMemory.
/// </summary>
public sealed class NotificationRecorder(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    INotificationSubjectResolver resolver,
    ILogger<NotificationRecorder> logger) : INotificationRecorder
{
    private static readonly SemaphoreSlim WriteGate = new(1, 1);

    public async Task RecordFileFailureAsync(FileFailure failure, RecordOptions? options = null, CancellationToken ct = default)
    {
        try
        {
            await WriteGate.WaitAsync(ct);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var now = options?.AtUtc ?? DateTime.UtcNow;
                var failedAt = options?.FailedAtUtc ?? now;

                var subject = await resolver.ResolveFileSubjectAsync(db, failure.SubjectKey, ct);
                if (subject is null) return;

                var key = NotificationGroupKey.Compute(NotificationCategory.FileFailure, subject.Audience,
                    failure.WorkKind, null, NotificationErrorNormalizer.Normalize(failure.Error));
                var subjectKey = Truncate(failure.SubjectKey, 200)!;

                // A file still open in an entry with the same key goes back to that entry, however old, so it is never
                // listed twice (e.g. "Retry all" on an old entry, then the same failure again).
                var notification = await db.NotificationItems
                    .Where(i => i.SubjectKey == subjectKey && i.FixedUtc == null && i.Notification.GroupKey == key)
                    .OrderByDescending(i => i.Notification.LastActivityUtc)
                    .Select(i => i.Notification)
                    .FirstOrDefaultAsync(ct);

                if (notification is null)
                {
                    var query = db.Notifications.Where(n => n.GroupKey == key);
                    if (options?.IgnoreGroupWindow != true)
                    {
                        var cutoff = now - NotificationRules.GroupWindow;
                        query = query.Where(n => n.LastActivityUtc >= cutoff);
                    }
                    notification = await query.OrderByDescending(n => n.LastActivityUtc).FirstOrDefaultAsync(ct);
                }

                if (notification is null)
                {
                    notification = new Notification
                    {
                        Category = NotificationCategory.FileFailure,
                        Audience = subject.Audience,
                        WorkKind = failure.WorkKind,
                        GroupKey = key,
                        CreatedUtc = now,
                        LastActivityUtc = now,
                        LinkKind = NotificationLinkKinds.Items,
                        ErrorText = Truncate(failure.Error, 4000),
                        FoundAtUpgrade = options?.FoundAtUpgrade ?? false,
                        Title = string.Empty
                    };
                    db.Notifications.Add(notification);
                }

                var notificationId = notification.Id;
                var existing = await db.NotificationItems
                    .Where(i => i.NotificationId == notificationId && i.SubjectKey == subjectKey)
                    .FirstOrDefaultAsync(ct);

                string firstName = subject.DisplayName;
                if (existing is not null)
                {
                    // Times never move backwards: an import of an older failure can join a live entry.
                    if (failedAt > existing.FailedUtc) existing.FailedUtc = failedAt;
                    if (existing.FixedUtc is not null)
                    {
                        existing.FixedUtc = null;
                        if (notification.FixedCount > 0) notification.FixedCount--;
                        notification.FixedUtc = null;
                    }
                    firstName = existing.DisplayName;
                }
                else
                {
                    // Added explicitly: an item with a preset key reached through a tracked parent's collection is treated as Modified.
                    db.NotificationItems.Add(new NotificationItem
                    {
                        NotificationId = notification.Id,
                        SubjectKey = subjectKey,
                        DisplayName = Truncate(subject.DisplayName, 512)!,
                        JobType = Truncate(failure.JobType, 64),
                        LinkKind = subject.LinkKind,
                        ProjectId = subject.ProjectId,
                        NotebookId = subject.NotebookId,
                        FileId = subject.FileId,
                        AssistantId = subject.AssistantId,
                        RelativePath = Truncate(subject.RelativePath, 1024),
                        FailedUtc = failedAt
                    });
                    notification.ItemCount++;
                    // A new open item means the entry is no longer fully fixed.
                    notification.FixedUtc = null;
                }

                if (now > notification.LastActivityUtc) notification.LastActivityUtc = now;
                notification.Title = Truncate(
                    NotificationTitles.ForFileFailure(failure.WorkKind, notification.ItemCount, firstName), 256)!;
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                WriteGate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to record file-failure notification for {SubjectKey}", failure.SubjectKey);
        }
    }

    public async Task RecordSystemFailureAsync(SystemFailure failure, RecordOptions? options = null, CancellationToken ct = default)
    {
        try
        {
            await WriteGate.WaitAsync(ct);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var now = options?.AtUtc ?? DateTime.UtcNow;
                var failedAt = options?.FailedAtUtc ?? now;

                var key = NotificationGroupKey.Compute(NotificationCategory.SystemFailure, NotificationAudience.Admins,
                    failure.WorkKind, failure.SubjectKey, NotificationErrorNormalizer.Normalize(failure.Error));

                var open = await db.Notifications
                    .Where(n => n.GroupKey == key && n.FixedUtc == null)
                    .OrderByDescending(n => n.LastActivityUtc)
                    .FirstOrDefaultAsync(ct);

                if (open is not null)
                {
                    var openId = open.Id;
                    var item = await db.NotificationItems.Where(i => i.NotificationId == openId).FirstOrDefaultAsync(ct);
                    // Times never move backwards, and an older failure (the upgrade import) doesn't overwrite the latest one.
                    if (item is not null && failedAt > item.FailedUtc) item.FailedUtc = failedAt;
                    if (now >= open.LastActivityUtc)
                    {
                        open.LastActivityUtc = now;
                        open.ErrorText = Truncate(failure.Error, 4000);
                        // The latest failure decides whose work it was: a later unattended (cron) run has no starter,
                        // so the earlier starter must not get an error pop-up for it.
                        open.StartedByUserId = failure.StartedByUserId;
                    }
                    await db.SaveChangesAsync(ct);
                    return;
                }

                var link = failure.Link;
                var notification = new Notification
                {
                    Category = NotificationCategory.SystemFailure,
                    Audience = NotificationAudience.Admins,
                    StartedByUserId = failure.StartedByUserId,
                    WorkKind = failure.WorkKind,
                    Title = Truncate(failure.Title, 256)!,
                    ErrorText = Truncate(failure.Error, 4000),
                    GroupKey = key,
                    CreatedUtc = now,
                    LastActivityUtc = now,
                    ItemCount = 1,
                    FoundAtUpgrade = options?.FoundAtUpgrade ?? false,
                    LinkKind = link?.Kind ?? NotificationLinkKinds.None,
                    ProjectId = link?.ProjectId,
                    NotebookId = link?.NotebookId,
                    AssistantId = link?.AssistantId,
                    ScheduledJobId = link?.ScheduledJobId,
                    SettingsTab = link?.SettingsTab
                };
                notification.Items.Add(NewItem(failure.SubjectKey, failure.Title, link, failedAt));
                db.Notifications.Add(notification);
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                WriteGate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to record system-failure notification for {SubjectKey}", failure.SubjectKey);
        }
    }

    public async Task RecordCompletionAsync(Completion completion, RecordOptions? options = null, CancellationToken ct = default)
    {
        try
        {
            await WriteGate.WaitAsync(ct);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var now = options?.AtUtc ?? DateTime.UtcNow;
                var link = completion.Link;
                var notification = new Notification
                {
                    Category = NotificationCategory.Completion,
                    Audience = NotificationAudience.User,
                    RecipientUserId = completion.RecipientUserId,
                    WorkKind = completion.WorkKind,
                    Title = Truncate(completion.Title, 256)!,
                    CreatedUtc = now,
                    LastActivityUtc = now,
                    ItemCount = 1,
                    LinkKind = link?.Kind ?? NotificationLinkKinds.None,
                    ProjectId = link?.ProjectId,
                    NotebookId = link?.NotebookId,
                    AssistantId = link?.AssistantId,
                    ScheduledJobId = link?.ScheduledJobId,
                    SettingsTab = link?.SettingsTab,
                    ConversationId = link?.ConversationId
                };
                notification.Items.Add(NewItem(completion.SubjectKey, completion.Title, link, now));
                db.Notifications.Add(notification);
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                WriteGate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to record completion notification for {SubjectKey}", completion.SubjectKey);
        }
    }

    public async Task MarkFixedAsync(string subjectKey, IReadOnlyCollection<NotificationWorkKind> workKinds, CancellationToken ct = default)
    {
        try
        {
            await WriteGate.WaitAsync(ct);
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var now = DateTime.UtcNow;
                var kinds = workKinds.ToList();
                var key = Truncate(subjectKey, 200)!;

                var items = await db.NotificationItems
                    .Include(i => i.Notification)
                    .Where(i => i.SubjectKey == key
                                && i.FixedUtc == null
                                && kinds.Contains(i.Notification.WorkKind)
                                && i.Notification.Category != NotificationCategory.Completion)
                    .ToListAsync(ct);
                if (items.Count == 0) return;

                foreach (var item in items)
                {
                    item.FixedUtc = now;
                    var n = item.Notification;
                    n.FixedCount++;
                    if (n.FixedCount >= n.ItemCount) n.FixedUtc = now;
                    // LastActivityUtc is deliberately left alone: fixing is not new activity.
                }
                await db.SaveChangesAsync(ct);
            }
            finally
            {
                WriteGate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to mark notifications fixed for {SubjectKey}", subjectKey);
        }
    }

    private static NotificationItem NewItem(string subjectKey, string displayName, NotificationLink? link, DateTime now) => new()
    {
        SubjectKey = Truncate(subjectKey, 200)!,
        DisplayName = Truncate(displayName, 512)!,
        LinkKind = link?.Kind ?? NotificationLinkKinds.None,
        ProjectId = link?.ProjectId,
        NotebookId = link?.NotebookId,
        AssistantId = link?.AssistantId,
        ConversationId = link?.ConversationId,
        FailedUtc = now
    };

    private static string? Truncate(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
