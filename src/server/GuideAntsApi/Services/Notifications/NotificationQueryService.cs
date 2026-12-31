using System.Text.Json;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Notifications;

public interface INotificationQueryService
{
    Task<NotificationListResponse> ListAsync(Guid userId, Role role, CancellationToken ct = default);
    Task<DateTime> MarkOpenedAsync(Guid userId, CancellationToken ct = default);
    Task ClearAllAsync(Guid userId, CancellationToken ct = default);
}

public sealed class NotificationQueryService : INotificationQueryService
{
    private readonly ApplicationDbContext _db;

    public NotificationQueryService(ApplicationDbContext db) => _db = db;

    public async Task<NotificationListResponse> ListAsync(Guid userId, Role role, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var state = await _db.NotificationUserStates.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId, ct);

        var visible = _db.Notifications.AsNoTracking()
            .VisibleTo(_db, userId, role, now, state?.ClearedBeforeUtc);

        var lastOpened = state?.LastOpenedUtc;
        var unread = lastOpened.HasValue
            ? await visible.CountAsync(n => n.LastActivityUtc > lastOpened.Value, ct)
            : await visible.CountAsync(ct);

        var rows = await visible
            .OrderByDescending(n => n.LastActivityUtc)
            .Take(NotificationRules.MaxEntriesInList)
            .ToListAsync(ct);

        // One query for every small group; only groups bigger than the per-entry cap need their own capped query.
        var cap = NotificationRules.MaxItemsPerEntryInList;
        var smallIds = rows.Where(n => n.ItemCount <= cap).Select(n => n.Id).ToList();
        var itemsByNotification = new Dictionary<Guid, List<NotificationItem>>();
        if (smallIds.Count > 0)
        {
            var small = await _db.NotificationItems.AsNoTracking()
                .Where(i => smallIds.Contains(i.NotificationId))
                .ToListAsync(ct);
            foreach (var g in small.GroupBy(i => i.NotificationId)) itemsByNotification[g.Key] = g.ToList();
        }
        foreach (var n in rows.Where(n => n.ItemCount > cap))
        {
            itemsByNotification[n.Id] = await _db.NotificationItems.AsNoTracking()
                .Where(i => i.NotificationId == n.Id)
                .OrderBy(i => i.FixedUtc != null)
                .ThenByDescending(i => i.FailedUtc)
                .Take(cap)
                .ToListAsync(ct);
        }

        var dtos = rows
            .Select(n => ToDto(n, itemsByNotification.TryGetValue(n.Id, out var its) ? its : [], userId, role))
            .ToList();

        return new NotificationListResponse(now, lastOpened, unread, dtos);
    }

    public async Task<DateTime> MarkOpenedAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await UpsertStateAsync(userId, s => s.LastOpenedUtc = now, ct);
        return now;
    }

    public Task ClearAllAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return UpsertStateAsync(userId, s => s.ClearedBeforeUtc = now, ct);
    }

    /// <summary>
    /// Sets one column on the user's state row. When two first calls race, the loser's insert hits the primary key;
    /// it then reloads the winner's row and applies its own column to it.
    /// </summary>
    private async Task UpsertStateAsync(Guid userId, Action<NotificationUserState> apply, CancellationToken ct)
    {
        var state = await _db.NotificationUserStates.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (state is not null)
        {
            apply(state);
            await _db.SaveChangesAsync(ct);
            return;
        }

        var created = new NotificationUserState { UserId = userId };
        apply(created);
        _db.NotificationUserStates.Add(created);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.Entry(created).State = EntityState.Detached;
            var existing = await _db.NotificationUserStates.FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (existing is null) throw;
            apply(existing);
            await _db.SaveChangesAsync(ct);
        }
    }

    internal static NotificationDto ToDto(Notification n, IReadOnlyList<NotificationItem> items, Guid userId, Role role)
    {
        var link = HasLink(n.LinkKind)
            ? new NotificationLinkDto(n.LinkKind, n.ProjectId, n.NotebookId, null, n.AssistantId, n.ScheduledJobId, null, n.SettingsTab, n.ConversationId)
            : null;

        var itemDtos = items
            .OrderBy(i => i.FixedUtc != null)
            .ThenByDescending(i => i.FailedUtc)
            .Take(NotificationRules.MaxItemsPerEntryInList)
            .Select(i => new NotificationItemDto(i.Id, i.DisplayName, i.FailedUtc, i.FixedUtc,
                HasLink(i.LinkKind)
                    ? new NotificationLinkDto(i.LinkKind, i.ProjectId, i.NotebookId, i.FileId, i.AssistantId, null, i.RelativePath, null, i.ConversationId)
                    : null))
            .ToList();

        return new NotificationDto(n.Id, Camel(n.Category), Camel(n.WorkKind), n.Title, n.ErrorText,
            n.CreatedUtc, n.LastActivityUtc, n.ItemCount, n.FixedCount, n.FixedUtc,
            n.StartedByUserId == userId || n.RecipientUserId == userId, n.FoundAtUpgrade,
            NotificationVisibility.IsRetryable(n.Category, n.WorkKind, role, n.FixedCount, n.ItemCount),
            link, itemDtos);
    }

    private static bool HasLink(string kind) =>
        kind != NotificationLinkKinds.Items && kind != NotificationLinkKinds.None && !string.IsNullOrEmpty(kind);

    private static string Camel<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}
