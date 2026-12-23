using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Notifications;

/// <summary>Shared InMemory seeding for the backfill and retention tests.</summary>
public abstract class NotificationMaintenanceTestBase
{
    protected IDbContextFactory<ApplicationDbContext> Factory = null!;
    protected NotificationRecorder Recorder = null!;

    [TestInitialize]
    public void BaseInit()
    {
        Factory = TestDbContextFactory.FromInMemory($"notif-maint-{Guid.NewGuid():N}");
        Recorder = new NotificationRecorder(Factory, new NotificationSubjectResolver(), NullLogger<NotificationRecorder>.Instance);
    }

    protected ApplicationDbContext Db() => Factory.CreateDbContext();

    protected async Task<Guid> SeedProjectAsync(bool deleted = false)
    {
        await using var db = Db();
        var id = Guid.NewGuid();
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = id, Title = "p", Slug = $"p-{id:N}", Deleted = deleted  });
        await db.SaveChangesAsync();
        return id;
    }

    protected async Task<Guid> SeedVersionAsync(Guid? projectId = null, string fileName = "doc.pdf")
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
    protected async Task<Guid> SeedNextVersionAsync(Guid versionId)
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

    protected async Task<Guid> SeedNotebookFileAsync(Guid? projectId = null)
    {
        var pid = projectId ?? await SeedProjectAsync();
        await using var db = Db();
        var nb = new Notebook { Id = Guid.NewGuid(), Title = "nb", Slug = $"nb-{Guid.NewGuid():N}", ProjectId = pid };
        var f = new NotebookFile { NotebookId = nb.Id, RelativePath = "data/a.csv", FileSize = 1, FileHash = "h", LastModifiedUtc = DateTime.UtcNow };
        f.GenerateDocumentId(nb.Id);
        db.Notebooks.Add(nb);
        await db.SaveChangesAsync();
        db.NotebookFiles.Add(f);
        await db.SaveChangesAsync();
        return f.Id;
    }

    protected async Task SeedContentShadowAsync(Guid versionId, MarkdownExtractionStatus status, string? error = null,
        bool indexed = false, DateTime? created = null)
    {
        await using var db = Db();
        db.ContentFileMarkdownShadows.Add(new ContentFileMarkdownShadow
        {
            OriginalContentFileVersionId = versionId, ContentHash = "h", StoragePath = "p", FileSize = 1,
            Status = status, ErrorMessage = error, IsIndexed = indexed, Created = created ?? DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    protected async Task SeedNotebookShadowAsync(Guid fileId, MarkdownExtractionStatus status, string? error = null, bool indexed = false)
    {
        await using var db = Db();
        db.NotebookFileMarkdownShadows.Add(new NotebookFileMarkdownShadow
        {
            OriginalNotebookFileId = fileId, ContentHash = "h", StoragePath = "p", FileSize = 1,
            Status = status, ErrorMessage = error, IsIndexed = indexed
        });
        await db.SaveChangesAsync();
    }

    protected async Task SeedJobAsync(string jobType, string payloadJson, JobStatus status, DateTime updatedUtc, string? error = null,
        DateTime? created = null)
    {
        await using var db = Db();
        db.JobQueue.Add(new JobQueue
        {
            JobType = jobType, PayloadJson = payloadJson, Status = status, UpdatedUtc = updatedUtc,
            Created = created ?? updatedUtc, ErrorMessage = error, RowVersion = [1]
        });
        await db.SaveChangesAsync();
    }
}
