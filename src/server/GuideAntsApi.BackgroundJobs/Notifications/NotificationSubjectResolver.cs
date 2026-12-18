using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.BackgroundJobs.Notifications;

public interface INotificationSubjectResolver
{
    /// <summary>
    /// Null means don't notify: the subject is missing, its project is soft-deleted, or (content files) it is a version
    /// that a later version of the same file supersedes.
    /// </summary>
    Task<ResolvedSubject?> ResolveFileSubjectAsync(ApplicationDbContext db, string subjectKey, CancellationToken ct);
}

public sealed class NotificationSubjectResolver : INotificationSubjectResolver
{
    public async Task<ResolvedSubject?> ResolveFileSubjectAsync(ApplicationDbContext db, string subjectKey, CancellationToken ct)
    {
        // The key is parsed in C#; no pattern matching on the key inside a query.
        if (!NotificationSubjects.TryParseGuid(subjectKey, out var prefix, out var id)) return null;

        switch (prefix)
        {
            case "cfv":
            {
                var row = await db.ContentFileVersions.AsNoTracking()
                    .Where(v => v.Id == id)
                    .Select(v => new
                    {
                        v.ContentFile.FileName,
                        v.ContentFileId,
                        v.ContentFile.ProjectId,
                        v.ContentFile.Project.Deleted,
                        v.ContentFile.Project.IsSystemProject
                    })
                    .FirstOrDefaultAsync(ct);
                if (row is null || row.Deleted) return null;
                // A failure of a superseded version is not the file's current state.
                if (await ContentVersionHistory.IsSupersededAsync(db, id, ct)) return null;
                return new ResolvedSubject(row.FileName, AudienceFor(row.IsSystemProject), NotificationLinkKinds.ContentFile,
                    row.ProjectId, null, row.ContentFileId, null, null);
            }
            case "nbf":
            {
                var row = await db.NotebookFiles.AsNoTracking()
                    .Where(f => f.Id == id)
                    .Select(f => new
                    {
                        f.Id,
                        f.RelativePath,
                        f.NotebookId,
                        f.Notebook.ProjectId,
                        f.Notebook.Project.Deleted,
                        f.Notebook.Project.IsSystemProject
                    })
                    .FirstOrDefaultAsync(ct);
                if (row is null || row.Deleted) return null;
                return new ResolvedSubject(Path.GetFileName(row.RelativePath), AudienceFor(row.IsSystemProject),
                    NotificationLinkKinds.NotebookFile, row.ProjectId, row.NotebookId, row.Id, null, row.RelativePath);
            }
            case "af":
            {
                var row = await db.AssistantFiles.AsNoTracking()
                    .Where(f => f.Id == id)
                    .Select(f => new { f.RelativePath, f.AssistantId, f.Assistant.Kind })
                    .FirstOrDefaultAsync(ct);
                if (row is null) return null;
                var linkKind = row.Kind == AssistantKind.Guide ? NotificationLinkKinds.GuideFile : NotificationLinkKinds.AssistantFile;
                return new ResolvedSubject(Path.GetFileName(row.RelativePath), NotificationAudience.Admins, linkKind,
                    null, null, null, row.AssistantId, row.RelativePath);
            }
            case "nb":
            {
                var row = await db.Notebooks.AsNoTracking()
                    .Where(n => n.Id == id)
                    .Select(n => new { n.Id, n.Title, n.ProjectId, n.Project.Deleted, n.Project.IsSystemProject })
                    .FirstOrDefaultAsync(ct);
                if (row is null || row.Deleted) return null;
                return new ResolvedSubject(row.Title, AudienceFor(row.IsSystemProject), NotificationLinkKinds.Notebook,
                    row.ProjectId, row.Id, null, null, null);
            }
            default:
                return null;
        }
    }

    private static NotificationAudience AudienceFor(bool isSystemProject) =>
        isSystemProject ? NotificationAudience.Admins : NotificationAudience.ApprovedUsers;
}
