using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.Services.Notifications;

public sealed class NotificationNotRetryableException : Exception
{
    public NotificationNotRetryableException() : base("This notification can't be retried.") { }
}

public interface INotificationRetryService
{
    /// <summary>Null means not found or not visible to this user. Throws <see cref="NotificationNotRetryableException"/> when it can't be retried.</summary>
    Task<NotificationRetryResponse?> RetryAsync(Guid notificationId, Guid userId, Role role, CancellationToken ct = default);
}

public sealed class NotificationRetryService : INotificationRetryService
{
    private readonly ApplicationDbContext _db;
    private readonly IMarkdownExtractionService _extraction;
    private readonly IIndexingRequeueService _requeue;
    private readonly ILogger<NotificationRetryService> _logger;

    public NotificationRetryService(ApplicationDbContext db, IMarkdownExtractionService extraction, IIndexingRequeueService requeue,
        ILogger<NotificationRetryService> logger)
    {
        _logger = logger;
        _db = db;
        _extraction = extraction;
        _requeue = requeue;
    }

    public async Task<NotificationRetryResponse?> RetryAsync(Guid notificationId, Guid userId, Role role, CancellationToken ct = default)
    {
        var state = await _db.NotificationUserStates.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId, ct);
        var notification = await _db.Notifications.AsNoTracking()
            .VisibleTo(_db, userId, role, DateTime.UtcNow, state?.ClearedBeforeUtc)
            .FirstOrDefaultAsync(n => n.Id == notificationId, ct);
        if (notification is null) return null;

        if (!NotificationVisibility.IsRetryable(notification.Category, notification.WorkKind, role,
                notification.FixedCount, notification.ItemCount))
            throw new NotificationNotRetryableException();

        var items = await _db.NotificationItems.AsNoTracking()
            .Where(i => i.NotificationId == notificationId && i.FixedUtc == null)
            .ToListAsync(ct);

        int requeued = 0, skipped = 0;
        foreach (var item in items)
        {
            if (await RetryItemAsync(notification.WorkKind, item, ct)) requeued++; else skipped++;
        }
        return new NotificationRetryResponse(requeued, skipped);
    }

    private async Task<bool> RetryItemAsync(NotificationWorkKind kind, NotificationItem item, CancellationToken ct)
    {
        if (!NotificationSubjects.TryParseGuid(item.SubjectKey, out var prefix, out var id)) return false;
        try
        {
            if (kind == NotificationWorkKind.Indexing)
                return await _requeue.RequeueAsync(item.SubjectKey, item.JobType, ct);

            switch (prefix)
            {
                case "cfv":
                    // A superseded version is skipped: re-extracting it queues indexing that replaces the current version's chunks.
                    if (await ContentVersionHistory.IsSupersededAsync(_db, id, ct)) return false;
                    await _extraction.RetryExtractionAsync(id, ct);
                    return true;
                case "nbf": await _extraction.RetryNotebookExtractionAsync(id, ct); return true;
                case "af": await _extraction.RetryAssistantFileExtractionAsync(id, ct); return true;
                default: return false;
            }
        }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // One bad item must not hide that earlier items were already requeued.
            _logger.LogWarning(ex, "Retry of notification item {ItemId} failed", item.Id);
            return false;
        }
    }
}
