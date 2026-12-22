using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Services.Notifications;

public static class NotificationVisibility
{
    /// <summary>
    /// What this user may see, checked at read time. No pattern matching on text columns, so it runs
    /// the same on SQL Server, Postgres and InMemory.
    /// </summary>
    public static IQueryable<Notification> VisibleTo(this IQueryable<Notification> source, ApplicationDbContext db,
        Guid userId, Role role, DateTime nowUtc, DateTime? clearedBeforeUtc)
    {
        if (role == Role.Pending) return source.Where(_ => false);

        var cutoff = nowUtc - NotificationRules.RetentionPeriod;
        IQueryable<Notification> q = role == Role.Admin
            ? source.Where(n => n.Audience == NotificationAudience.Admins
                                || n.Audience == NotificationAudience.ApprovedUsers
                                || (n.Audience == NotificationAudience.User && n.RecipientUserId == userId))
            : source.Where(n => n.Audience == NotificationAudience.ApprovedUsers
                                || (n.Audience == NotificationAudience.User && n.RecipientUserId == userId));

        q = q.Where(n => n.LastActivityUtc >= cutoff);
        if (clearedBeforeUtc.HasValue)
        {
            var cleared = clearedBeforeUtc.Value;
            q = q.Where(n => n.LastActivityUtc > cleared);
        }

        return q.Where(n => n.ProjectId == null || db.Projects.Any(p => p.Id == n.ProjectId && !p.Deleted));
    }

    public static bool IsRetryable(NotificationCategory category, NotificationWorkKind workKind, Role role,
        int fixedCount, int itemCount) =>
        category == NotificationCategory.FileFailure
        && workKind is NotificationWorkKind.Extraction or NotificationWorkKind.Transcription or NotificationWorkKind.Indexing
        && role is Role.Contributor or Role.Admin
        && fixedCount < itemCount;
}
