using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Notifications;

public interface INotificationRetention
{
    /// <summary>Removes expired entries and items whose subject is gone. Returns entries plus items removed.</summary>
    Task<int> PruneAsync(DateTime nowUtc, CancellationToken ct = default);
}

/// <summary>
/// Retention for the notification store. Subject keys are parsed in C# and existence is checked per type with
/// id lists in batches; no pattern matching on text columns, no raw SQL, no ExecuteDelete.
/// </summary>
public sealed class NotificationRetention(ApplicationDbContext db) : INotificationRetention
{
    private const int BatchSize = 500;

    private sealed record ItemRef(Guid Id, Guid NotificationId, string SubjectKey, Guid? ProjectId);

    public async Task<int> PruneAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var removed = await RemoveExpiredAsync(nowUtc, ct);
        removed += await RemoveOrphanedItemsAsync(ct);
        return removed;
    }

    private async Task<int> RemoveExpiredAsync(DateTime nowUtc, CancellationToken ct)
    {
        var cutoff = nowUtc - NotificationRules.RetentionPeriod;
        var removed = 0;
        while (true)
        {
            var batch = await db.Notifications.Include(n => n.Items)
                .Where(n => n.LastActivityUtc < cutoff)
                .OrderBy(n => n.LastActivityUtc)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0) return removed;
            removed += batch.Count + batch.Sum(n => n.Items.Count);
            db.Notifications.RemoveRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    private async Task<int> RemoveOrphanedItemsAsync(CancellationToken ct)
    {
        var refs = (await db.NotificationItems.AsNoTracking()
                .Select(i => new { i.Id, i.NotificationId, i.SubjectKey, i.ProjectId })
                .ToListAsync(ct))
            .Select(i => new ItemRef(i.Id, i.NotificationId, i.SubjectKey, i.ProjectId))
            .ToList();
        if (refs.Count == 0) return 0;

        var existing = new Dictionary<string, HashSet<Guid>>();
        var parsed = new Dictionary<Guid, (string Prefix, Guid Id)>();
        var idsByPrefix = new Dictionary<string, List<Guid>>();
        foreach (var r in refs)
        {
            if (!NotificationSubjects.TryParseGuid(r.SubjectKey, out var prefix, out var id)) continue;
            if (prefix is not ("cfv" or "nbf" or "af" or "nb" or "scheduled-job" or "chat-turn")) continue;
            parsed[r.Id] = (prefix, id);
            if (!idsByPrefix.TryGetValue(prefix, out var list)) idsByPrefix[prefix] = list = [];
            list.Add(id);
        }
        foreach (var (prefix, ids) in idsByPrefix)
            existing[prefix] = await ExistingAsync(prefix, ids.Distinct().ToList(), ct);

        var projectIds = refs.Where(r => r.ProjectId is not null).Select(r => r.ProjectId!.Value).Distinct().ToList();
        var deletedProjects = new HashSet<Guid>();
        foreach (var chunk in projectIds.Chunk(BatchSize))
        {
            var c = chunk.ToList();
            foreach (var pid in await db.Projects.AsNoTracking().Where(p => c.Contains(p.Id) && p.Deleted).Select(p => p.Id).ToListAsync(ct))
                deletedProjects.Add(pid);
        }

        var doomed = refs.Where(r =>
            (parsed.TryGetValue(r.Id, out var p) && !existing[p.Prefix].Contains(p.Id))
            || (r.ProjectId is { } pid && deletedProjects.Contains(pid))).ToList();
        if (doomed.Count == 0) return 0;

        var doomedIds = doomed.Select(d => d.Id).ToHashSet();
        var removed = 0;
        foreach (var chunk in doomed.Select(d => d.NotificationId).Distinct().Chunk(BatchSize))
        {
            var c = chunk.ToList();
            var notifications = await db.Notifications.Include(n => n.Items).Where(n => c.Contains(n.Id)).ToListAsync(ct);
            foreach (var n in notifications)
            {
                var gone = n.Items.Where(i => doomedIds.Contains(i.Id)).ToList();
                var kept = n.Items.Where(i => !doomedIds.Contains(i.Id)).ToList();
                if (kept.Count == 0)
                {
                    removed += 1 + gone.Count;
                    db.Notifications.Remove(n);
                    continue;
                }
                removed += gone.Count;
                db.NotificationItems.RemoveRange(gone);
                n.ItemCount = kept.Count;
                n.FixedCount = kept.Count(i => i.FixedUtc != null);
                if (kept.Count == 0 || n.FixedCount < kept.Count) n.FixedUtc = null;
                else n.FixedUtc ??= kept.Max(i => i.FixedUtc);
            }
            await db.SaveChangesAsync(ct);
        }
        return removed;
    }

    private async Task<HashSet<Guid>> ExistingAsync(string prefix, List<Guid> ids, CancellationToken ct)
    {
        var found = new HashSet<Guid>();
        foreach (var chunk in ids.Chunk(BatchSize))
        {
            var c = chunk.ToList();
            List<Guid> hit = prefix switch
            {
                "cfv" => await db.ContentFileVersions.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "nbf" => await db.NotebookFiles.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "af" => await db.AssistantFiles.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "nb" => await db.Notebooks.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "scheduled-job" => await db.ProjectScheduledJobs.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                "chat-turn" => await db.NotebookConversations.AsNoTracking().Where(x => c.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct),
                _ => []
            };
            foreach (var id in hit) found.Add(id);
        }
        return found;
    }
}
