using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.BackgroundJobs.Notifications;

/// <summary>
/// Content-file failures are keyed per version ("cfv:{versionId}"), but only a file's highest <c>VersionNumber</c> is
/// current. An older version's failure is history: nobody can act on it, and re-running its work would re-index stale
/// content over the current version (the indexer replaces every chunk of the whole content file). Same rule as the
/// upgrade backfill's superseded-version check. Id comparisons only; no text matching in queries.
/// </summary>
public static class ContentVersionHistory
{
    /// <summary>True when a later version of the same content file exists. False for an unknown version id.</summary>
    public static Task<bool> IsSupersededAsync(ApplicationDbContext db, Guid versionId, CancellationToken ct) =>
        db.ContentFileVersions.AsNoTracking().AnyAsync(v => v.Id == versionId
            && db.ContentFileVersions.Any(o => o.ContentFileId == v.ContentFileId && o.VersionNumber > v.VersionNumber), ct);

    /// <summary>Ids of the earlier versions of the same content file as <paramref name="versionId"/>; empty when unknown.</summary>
    public static Task<List<Guid>> OlderVersionIdsAsync(ApplicationDbContext db, Guid versionId, CancellationToken ct) =>
        db.ContentFileVersions.AsNoTracking()
            .Where(o => db.ContentFileVersions.Any(v => v.Id == versionId && v.ContentFileId == o.ContentFileId && o.VersionNumber < v.VersionNumber))
            .Select(o => o.Id)
            .ToListAsync(ct);
}
