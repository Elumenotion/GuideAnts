using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.Services.Components;

/// <summary>
/// Shared working folders (plan §7, §8.3).
///
/// Structural guarantees enforced here:
///  - No IFileLineageService dependency exists on this service at all (R4).
///  - No ContentFile/NotebookFile/shadow/DocumentChunk rows are ever written for
///    content inside a share (R3/R-E): every content operation is a filesystem
///    operation under {FileStorage:Path}/projects/shared/{projectId}/{folderKey}.
///  - The server-internal directory path and FolderKey are never returned in DTOs (R13).
///  - Registry rewrites go through MountsRegistryComposer (single writer, skip-absent
///    roots, per-notebook single-flight — AD3/B4).
/// </summary>
public sealed class SharedWorkingFolderService : ISharedWorkingFolderService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IStoragePathResolver _pathResolver;
    private readonly HostFolderMountLeafValidator _leafValidator = new();
    private readonly MountsRegistryComposer _registryComposer;
    private readonly ILogger<SharedWorkingFolderService> _logger;

    public SharedWorkingFolderService(
        IServiceScopeFactory scopeFactory,
        IStoragePathResolver pathResolver,
        ILogger<SharedWorkingFolderService> logger)
    {
        _scopeFactory = scopeFactory;
        _pathResolver = pathResolver;
        _logger = logger;
        _registryComposer = new MountsRegistryComposer(pathResolver);
    }

    // ------------------------------------------------------------
    // Lifecycle (folderId-keyed, AD5)
    // ------------------------------------------------------------

    public async Task<IReadOnlyList<SharedWorkingFolderSummaryDto>> ListAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folders = await db.SharedWorkingFolders
            .AsNoTracking()
            .Include(f => f.Links)
            .Where(f => f.ProjectId == projectId && f.Status != SharedWorkingFolderStatus.Removed)
            .ToListAsync(cancellationToken);

        // Order client-side: a StringComparer argument in OrderBy is not translatable
        // on the SQL Server / Postgres providers (the query throws -> HTTP 500).
        return folders
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToSummaryDto)
            .ToList();
    }

    public async Task<SharedWorkingFolderDetailDto> CreateAsync(
        Guid projectId,
        string name,
        Guid createdByUserId,
        CancellationToken cancellationToken = default)
    {
        var trimmed = (name ?? string.Empty).Trim();

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var projectExists = await db.Projects.AsNoTracking()
            .AnyAsync(p => p.Id == projectId, cancellationToken);
        if (!projectExists)
        {
            throw new KeyNotFoundException($"Project {projectId} was not found.");
        }

        var projectNotebookIds = await db.Notebooks.AsNoTracking()
            .Where(n => n.ProjectId == projectId)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);

        var validation = await _leafValidator.ValidateCollisionsAsync(
            db,
            _pathResolver,
            projectId,
            projectNotebookIds,
            trimmed,
            excludeMountId: null,
            excludeSharedFolderId: null,
            cancellationToken);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(validation.ErrorMessage ?? "Shared working folder name validation failed.");
        }

        var folderId = Guid.NewGuid();
        var folderKey = BuildFolderKey(trimmed, folderId);

        // Duplicate name per active folder (R1: unique per active folder in the project).
        var nameTaken = await db.SharedWorkingFolders.AsNoTracking()
            .AnyAsync(f => f.ProjectId == projectId
                        && f.Status != SharedWorkingFolderStatus.Removed
                        && f.Name.ToLower() == trimmed.ToLowerInvariant(),
                cancellationToken);
        if (nameTaken)
        {
            throw new InvalidOperationException($"A shared working folder named '{trimmed}' already exists in this project.");
        }

        var now = DateTime.UtcNow;
        var folder = new SharedWorkingFolder
        {
            Id = folderId,
            ProjectId = projectId,
            Name = trimmed,
            FolderKey = folderKey,
            Status = SharedWorkingFolderStatus.Active,
            CreatedByUserId = createdByUserId,
            CreatedUtc = now,
            UpdatedUtc = now
        };
        db.SharedWorkingFolders.Add(folder);
        await db.SaveChangesAsync(cancellationToken);

        // Materialize the real directory first; links point at it.
        _pathResolver.GetSharedFolderRoot(projectId, folderKey);

        await CreateOrUpdateLinksAsync(db, folder, projectNotebookIds, cancellationToken);

        return await LoadDetailAsync(db, folderId, cancellationToken);
    }

    public async Task<SharedWorkingFolderDetailDto> RenameAsync(
        Guid projectId,
        Guid folderId,
        string newName,
        CancellationToken cancellationToken = default)
    {
        var trimmed = (newName ?? string.Empty).Trim();

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folder = await db.SharedWorkingFolders
            .Include(f => f.Links)
            .FirstOrDefaultAsync(f => f.Id == folderId && f.ProjectId == projectId, cancellationToken);
        if (folder == null || folder.Status == SharedWorkingFolderStatus.Removed)
        {
            throw new KeyNotFoundException($"Shared working folder {folderId} was not found in project {projectId}.");
        }

        if (string.Equals(folder.Name, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return await LoadDetailAsync(db, folderId, cancellationToken);
        }

        var projectNotebookIds = await db.Notebooks.AsNoTracking()
            .Where(n => n.ProjectId == projectId)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);

        // Pre-flight: validate all target notebooks BEFORE any mutation (D4).
        // excludeSharedFolderId so the rename does not collide with its own link (E4).
        var validation = await _leafValidator.ValidateCollisionsAsync(
            db,
            _pathResolver,
            projectId,
            projectNotebookIds,
            trimmed,
            excludeMountId: null,
            excludeSharedFolderId: folderId,
            cancellationToken);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(validation.ErrorMessage ?? "Shared working folder name validation failed.");
        }

        var nameTaken = await db.SharedWorkingFolders.AsNoTracking()
            .AnyAsync(f => f.ProjectId == projectId
                        && f.Status != SharedWorkingFolderStatus.Removed
                        && f.Id != folderId
                        && f.Name.ToLower() == trimmed.ToLowerInvariant(),
                cancellationToken);
        if (nameTaken)
        {
            throw new InvalidOperationException($"A shared working folder named '{trimmed}' already exists in this project.");
        }

        var oldName = folder.Name;
        var applied = new List<(SharedWorkingFolderLink Link, string OldLinkPath)>();

        try
        {
            // Apply per notebook: unlink old symlink, create new (R11).
            foreach (var link in folder.Links.Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked))
            {
                var notebookRoot = GetNotebookRootOrNull(folder.ProjectId, link.NotebookId);
                if (notebookRoot == null)
                {
                    continue;
                }

                var oldLinkPath = Path.Combine(notebookRoot, oldName);
                var newLinkPath = Path.Combine(notebookRoot, trimmed);

                RemoveSymlinkIfPresent(oldLinkPath);
                EnsureSymlinkPointsAt(newLinkPath, _pathResolver.GetSharedFolderRoot(folder.ProjectId, folder.FolderKey));

                link.LinkRelativePath = trimmed;
                link.LinkPhysicalPath = newLinkPath;
                link.Status = SharedWorkingFolderLinkStatus.Linked;
                link.LastLinkedUtc = DateTime.UtcNow;
                link.ErrorMessage = null;
                applied.Add((link, oldLinkPath));
            }

            folder.Name = trimmed;
            folder.UpdatedUtc = DateTime.UtcNow;
            folder.ErrorMessage = null;
            await db.SaveChangesAsync(cancellationToken);

            // Registries to the post-rename state.
            await RewriteRegistriesAsync(db, folder.Links.Select(l => l.NotebookId).Distinct().ToList(), cancellationToken);

            // Cache invalidation: the leaf name changed, so every shallow/level key
            // under the old leaf is stale (B2/D4).
            InvalidateSharedCaches(folder.Id, oldName);
            InvalidateSharedCaches(folder.Id, trimmed);

            return await LoadDetailAsync(db, folderId, cancellationToken);
        }
        catch (Exception)
        {
            // Compensate every applied step (D4): symlinks back to the old leaf.
            foreach (var (link, oldLinkPath) in applied)
            {
                try
                {
                    var notebookRoot = Path.GetDirectoryName(link.LinkPhysicalPath);
                    if (!string.IsNullOrEmpty(notebookRoot))
                    {
                        RemoveSymlinkIfPresent(link.LinkPhysicalPath);
                        EnsureSymlinkPointsAt(oldLinkPath, _pathResolver.GetSharedFolderRoot(folder.ProjectId, folder.FolderKey));
                    }

                    link.LinkRelativePath = oldName;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Compensation failed while renaming shared working folder {FolderId} in notebook {NotebookId}",
                        folderId, link.NotebookId);
                }
            }

            // Restore DB rows to the pre-rename state and rewrite registries.
            folder.Name = oldName;
            folder.UpdatedUtc = DateTime.UtcNow;
            foreach (var (link, _) in applied)
            {
                var notebookRoot = GetNotebookRootOrNull(folder.ProjectId, link.NotebookId);
                if (notebookRoot != null)
                {
                    link.LinkPhysicalPath = Path.Combine(notebookRoot, oldName);
                }
            }

            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                await RewriteRegistriesAsync(db, folder.Links.Select(l => l.NotebookId).Distinct().ToList(), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Compensation persistence failed for shared working folder {FolderId}", folderId);
            }

            InvalidateSharedCaches(folder.Id, oldName);
            InvalidateSharedCaches(folder.Id, trimmed);

            throw;
        }
    }

    public async Task RemoveAsync(
        Guid projectId,
        Guid folderId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folder = await db.SharedWorkingFolders
            .Include(f => f.Links)
            .FirstOrDefaultAsync(f => f.Id == folderId && f.ProjectId == projectId, cancellationToken);
        if (folder == null || folder.Status == SharedWorkingFolderStatus.Removed)
        {
            throw new KeyNotFoundException($"Shared working folder {folderId} was not found in project {projectId}.");
        }

        // Unlink every symlink (R11).
        foreach (var link in folder.Links)
        {
            try
            {
                RemoveSymlinkIfPresent(link.LinkPhysicalPath);
                link.Status = SharedWorkingFolderLinkStatus.Unlinked;
                link.LastCheckedUtc = DateTime.UtcNow;
                link.ErrorMessage = null;
            }
            catch (Exception ex)
            {
                link.Status = SharedWorkingFolderLinkStatus.LinkError;
                link.ErrorMessage = ex.Message;
                link.LastCheckedUtc = DateTime.UtcNow;
                _logger.LogWarning(ex,
                    "Failed to unlink shared working folder link {LinkId} in notebook {NotebookId}",
                    link.Id, link.NotebookId);
            }
        }

        // Delete deletes (D1): remove the contents directory and everything in it.
        try
        {
            var contentsRoot = _pathResolver.GetSharedFolderRoot(folder.ProjectId, folder.FolderKey);
            if (Directory.Exists(contentsRoot))
            {
                Directory.Delete(contentsRoot, recursive: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to delete shared working folder contents for {FolderId}", folderId);
            throw;
        }

        folder.Status = SharedWorkingFolderStatus.Removed;
        folder.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);

        await RewriteRegistriesAsync(db, folder.Links.Select(l => l.NotebookId).Distinct().ToList(), cancellationToken);
        InvalidateSharedCaches(folder.Id, folder.Name);
    }

    public async Task<SharedWorkingFolderReconcileResult> ReconcileAsync(
        Guid projectId,
        Guid folderId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folder = await db.SharedWorkingFolders
            .Include(f => f.Links)
            .FirstOrDefaultAsync(f => f.Id == folderId && f.ProjectId == projectId, cancellationToken);
        if (folder == null || folder.Status == SharedWorkingFolderStatus.Removed)
        {
            throw new KeyNotFoundException($"Shared working folder {folderId} was not found in project {projectId}.");
        }

        var projectNotebookIds = await db.Notebooks.AsNoTracking()
            .Where(n => n.ProjectId == projectId)
            .Select(n => n.Id)
            .ToListAsync(cancellationToken);

        await ReconcileFolderAsync(db, folder, projectNotebookIds, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await RewriteRegistriesAsync(db, folder.Links.Select(l => l.NotebookId).Distinct().ToList(), cancellationToken);
        InvalidateSharedCaches(folder.Id, folder.Name);

        return BuildReconcileResult(folder);
    }

    public async Task ReconcileAllAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folders = await db.SharedWorkingFolders
            .Include(f => f.Links)
            .Where(f => f.Status == SharedWorkingFolderStatus.Active)
            .ToListAsync(cancellationToken);

        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var projectNotebookIds = await db.Notebooks.AsNoTracking()
                .Where(n => n.ProjectId == folder.ProjectId)
                .Select(n => n.Id)
                .ToListAsync(cancellationToken);

            await ReconcileFolderAsync(db, folder, projectNotebookIds, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            var affected = folder.Links.Select(l => l.NotebookId).Distinct().ToList();
            await RewriteRegistriesAsync(db, affected, cancellationToken);
            InvalidateSharedCaches(folder.Id, folder.Name);
        }
    }

    // ------------------------------------------------------------
    // New-notebook / copy hook (§7.4)
    // ------------------------------------------------------------

    public async Task ApplyAllToNewNotebookAsync(
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var notebookExists = await db.Notebooks.AsNoTracking()
            .AnyAsync(n => n.Id == notebookId && n.ProjectId == projectId, cancellationToken);
        if (!notebookExists)
        {
            throw new KeyNotFoundException($"Notebook {notebookId} was not found in project {projectId}.");
        }

        var folders = await db.SharedWorkingFolders
            .Include(f => f.Links)
            .Where(f => f.ProjectId == projectId && f.Status == SharedWorkingFolderStatus.Active)
            .ToListAsync(cancellationToken);

        if (folders.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var added = false;
        foreach (var folder in folders)
        {
            if (folder.Links.Any(l => l.NotebookId == notebookId
                    && l.Status != SharedWorkingFolderLinkStatus.Unlinked))
            {
                continue;
            }

            var newLink = new SharedWorkingFolderLink
            {
                SharedWorkingFolderId = folder.Id,
                NotebookId = notebookId,
                LinkRelativePath = folder.Name,
                LinkPhysicalPath = string.Empty,
                Status = SharedWorkingFolderLinkStatus.PendingLink,
                LastCheckedUtc = now
            };
            db.SharedWorkingFolderLinks.Add(newLink);
            folder.Links.Add(newLink);
            added = true;
        }

        if (!added)
        {
            return;
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var folder in folders)
        {
            await LinkFolderInNotebookAsync(db, folder, notebookId, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await RewriteRegistriesAsync(db, [notebookId], cancellationToken);
        InvalidateSharedCaches(folders.Select(f => f.Id), null);
    }

    // ------------------------------------------------------------
    // Path-keyed content and mutation operations (§8.1, AD5)
    // ------------------------------------------------------------

    public async Task<SharedWorkingFolderMutationResult> UploadAsync(
        Guid projectId,
        string path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var resolved = await TryResolveSharedPhysicalPathAsync(db, projectId, path);
        if (resolved == null || resolved.Value.Error != null)
        {
            return Fail(resolved?.Error ?? "Path could not be resolved.");
        }

        var targetDirectory = Path.GetDirectoryName(resolved.Value.PhysicalPath!)!;
        Directory.CreateDirectory(targetDirectory);

        await using var fs = new FileStream(resolved.Value.PhysicalPath!, FileMode.Create, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(fs, cancellationToken);

        InvalidateAfterSharedMutation(projectId, path);
        return Ok();
    }

    public async Task<SharedWorkingFolderMutationResult> CreateFolderAsync(
        Guid projectId,
        string path,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var resolved = await TryResolveSharedPhysicalPathAsync(db, projectId, path);
        if (resolved == null || resolved.Value.Error != null)
        {
            return Fail(resolved?.Error ?? "Path could not be resolved.");
        }

        if (File.Exists(resolved.Value.PhysicalPath!))
        {
            return Fail("A file already exists at this path.");
        }

        Directory.CreateDirectory(resolved.Value.PhysicalPath!);
        InvalidateAfterSharedMutation(projectId, path);
        return Ok();
    }

    public async Task<SharedWorkingFolderMutationResult> RenameEntryAsync(
        Guid projectId,
        string path,
        string newName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            return Fail("New name must not be empty.");
        }

        var safeName = newName.Trim();
        if (safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || safeName.Contains('/')
            || safeName.Contains('\\')
            || safeName is "." or "..")
        {
            return Fail("Invalid new name.");
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var resolved = await TryResolveSharedPhysicalPathAsync(db, projectId, path);
        if (resolved == null || resolved.Value.Error != null)
        {
            return Fail(resolved?.Error ?? "Path could not be resolved.");
        }

        var sourceDirectory = Path.GetDirectoryName(resolved.Value.PhysicalPath!);
        if (string.IsNullOrEmpty(sourceDirectory))
        {
            return Fail("Invalid source path.");
        }

        var newPhysicalPath = Path.GetFullPath(Path.Combine(sourceDirectory, safeName));

        // Containment: the new path must stay under the shared root.
        var folderRoot = resolved.Value.FolderRoot;
        if (folderRoot == null || !IsUnder(newPhysicalPath, folderRoot!))
        {
            return Fail("Path escapes the shared folder root.");
        }

        if (newPhysicalPath == resolved.Value.PhysicalPath!)
        {
            return Ok();
        }

        if (File.Exists(newPhysicalPath) || Directory.Exists(newPhysicalPath))
        {
            return Fail("An entry with that name already exists.");
        }

        if (File.Exists(resolved.Value.PhysicalPath!))
        {
            File.Move(resolved.Value.PhysicalPath!, newPhysicalPath);
        }
        else if (Directory.Exists(resolved.Value.PhysicalPath!))
        {
            Directory.Move(resolved.Value.PhysicalPath!, newPhysicalPath);
        }
        else
        {
            return Fail("Source entry not found.");
        }

        InvalidateAfterSharedMutation(projectId, path);
        return Ok();
    }

    public async Task<SharedWorkingFolderMutationResult> DeleteEntryAsync(
        Guid projectId,
        string path,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var resolved = await TryResolveSharedPhysicalPathAsync(db, projectId, path);
        if (resolved == null || resolved.Value.Error != null)
        {
            return Fail(resolved?.Error ?? "Path could not be resolved.");
        }

        if (File.Exists(resolved.Value.PhysicalPath!))
        {
            File.Delete(resolved.Value.PhysicalPath!);
        }
        else if (Directory.Exists(resolved.Value.PhysicalPath!))
        {
            Directory.Delete(resolved.Value.PhysicalPath!, recursive: true);
        }
        else
        {
            return Fail("Entry not found.");
        }

        InvalidateAfterSharedMutation(projectId, path);
        return Ok();
    }

    // ------------------------------------------------------------
    // Read support for overlays (§8.2)
    // ------------------------------------------------------------

    public async Task<IReadOnlyList<SharedWorkingFolderSummaryDto>> GetActiveSharedFoldersAsync(
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var folders = await db.SharedWorkingFolders
            .AsNoTracking()
            .Include(f => f.Links)
            .Where(f => f.ProjectId == projectId && f.Status == SharedWorkingFolderStatus.Active)
            .ToListAsync(cancellationToken);

        // Order client-side (same reason as ListAsync: non-translatable comparer).
        return folders
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(ToSummaryDto)
            .ToList();
    }

    public async Task<IReadOnlyList<SharedWorkingFolderLinkDto>> GetSharedRootsForNotebookAsync(
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await LoadLinkRowsAsync(db, projectId, notebookId, cancellationToken);
    }

    // ------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------

    private static string BuildFolderKey(string name, Guid folderId)
    {
        var slug = SlugGenerator.Generate(name);
        if (slug.Length > 100)
        {
            slug = slug[..100];
        }

        return $"{slug}-{folderId.ToString("N")[..8]}";
    }

    private async Task CreateOrUpdateLinksAsync(
        ApplicationDbContext db,
        SharedWorkingFolder folder,
        IReadOnlyList<Guid> notebookIds,
        CancellationToken cancellationToken)
    {
        foreach (var notebookId in notebookIds)
        {
            await LinkFolderInNotebookAsync(db, folder, notebookId, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        await RewriteRegistriesAsync(db, notebookIds, cancellationToken);
        InvalidateSharedCaches(folder.Id, folder.Name);
    }

    private async Task LinkFolderInNotebookAsync(
        ApplicationDbContext db,
        SharedWorkingFolder folder,
        Guid notebookId,
        CancellationToken cancellationToken)
    {
        var notebookRoot = GetNotebookRootOrNull(folder.ProjectId, notebookId);
        if (notebookRoot == null)
        {
            // B4: notebook root absent — the link stays PendingLink; reconcile heals it.
            return;
        }

        var link = folder.Links.FirstOrDefault(l => l.NotebookId == notebookId
            && l.Status != SharedWorkingFolderLinkStatus.Unlinked);
        if (link == null)
        {
            link = new SharedWorkingFolderLink
            {
                SharedWorkingFolderId = folder.Id,
                NotebookId = notebookId,
                Status = SharedWorkingFolderLinkStatus.PendingLink
            };
            db.SharedWorkingFolderLinks.Add(link);
            folder.Links.Add(link);
        }

        var contentsRoot = _pathResolver.GetSharedFolderRoot(folder.ProjectId, folder.FolderKey);
        var linkPath = Path.Combine(notebookRoot, folder.Name);

        try
        {
            if (PathExists(linkPath))
            {
                if (!IsDirectorySymlinkPointingAt(linkPath, contentsRoot))
                {
                    throw new InvalidOperationException(
                        $"Cannot create shared folder link because '{folder.Name}' already exists in the notebook root.");
                }
            }
            else
            {
                CreateDirectoryLink(linkPath, contentsRoot);
            }

            link.LinkRelativePath = folder.Name;
            link.LinkPhysicalPath = linkPath;
            link.Status = SharedWorkingFolderLinkStatus.Linked;
            link.LastLinkedUtc = DateTime.UtcNow;
            link.LastCheckedUtc = DateTime.UtcNow;
            link.ErrorMessage = null;
        }
        catch (Exception ex)
        {
            link.Status = SharedWorkingFolderLinkStatus.LinkError;
            link.ErrorMessage = ex.Message;
            link.LastCheckedUtc = DateTime.UtcNow;
            _logger.LogWarning(ex,
                "Failed to link shared working folder {FolderId} in notebook {NotebookId}",
                folder.Id, notebookId);
        }
    }

    private async Task ReconcileFolderAsync(
        ApplicationDbContext db,
        SharedWorkingFolder folder,
        IReadOnlyList<Guid> projectNotebookIds,
        CancellationToken cancellationToken)
    {
        var contentsRoot = _pathResolver.GetSharedFolderRoot(folder.ProjectId, folder.FolderKey);
        var contentsExist = Directory.Exists(contentsRoot);

        // Heal missing links for every notebook of the project (present AND future
        // notebooks are covered at creation; reconcile covers drift).
        var knownNotebookIds = folder.Links
            .Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked)
            .Select(l => l.NotebookId)
            .ToHashSet();

        foreach (var notebookId in projectNotebookIds)
        {
            if (!knownNotebookIds.Contains(notebookId))
            {
                folder.Links.Add(new SharedWorkingFolderLink
                {
                    SharedWorkingFolderId = folder.Id,
                    NotebookId = notebookId,
                    LinkRelativePath = folder.Name,
                    LinkPhysicalPath = string.Empty,
                    Status = SharedWorkingFolderLinkStatus.PendingLink
                });
            }
        }

        foreach (var link in folder.Links.Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked))
        {
            var notebookRoot = GetNotebookRootOrNull(folder.ProjectId, link.NotebookId);
            if (notebookRoot == null)
            {
                // B4: skip notebooks whose root is absent — never delete or create user data.
                link.Status = SharedWorkingFolderLinkStatus.LinkError;
                link.ErrorMessage = "Notebook root directory is absent.";
                link.LastCheckedUtc = DateTime.UtcNow;
                continue;
            }

            if (!contentsExist)
            {
                link.Status = SharedWorkingFolderLinkStatus.LinkError;
                link.ErrorMessage = "Shared folder contents directory is missing.";
                link.LastCheckedUtc = DateTime.UtcNow;
                continue;
            }

            var linkPath = Path.Combine(notebookRoot, folder.Name);

            // Stray real directory occupying the leaf: report only, never delete (G8).
            if (PathExists(linkPath) && !IsReparsePoint(linkPath))
            {
                link.Status = SharedWorkingFolderLinkStatus.LinkError;
                link.ErrorMessage = $"A real directory or file named '{folder.Name}' occupies the link location; it was not deleted.";
                link.LastCheckedUtc = DateTime.UtcNow;
                continue;
            }

            try
            {
                if (PathExists(linkPath))
                {
                    if (!IsDirectorySymlinkPointingAt(linkPath, contentsRoot))
                    {
                        RemoveSymlinkIfPresent(linkPath);
                        CreateDirectoryLink(linkPath, contentsRoot);
                    }
                }
                else
                {
                    CreateDirectoryLink(linkPath, contentsRoot);
                }

                link.LinkRelativePath = folder.Name;
                link.LinkPhysicalPath = linkPath;
                link.Status = SharedWorkingFolderLinkStatus.Linked;
                link.LastLinkedUtc = DateTime.UtcNow;
                link.LastCheckedUtc = DateTime.UtcNow;
                link.ErrorMessage = null;
            }
            catch (Exception ex)
            {
                link.Status = SharedWorkingFolderLinkStatus.LinkError;
                link.ErrorMessage = ex.Message;
                link.LastCheckedUtc = DateTime.UtcNow;
            }
        }

        folder.UpdatedUtc = DateTime.UtcNow;
    }

    private async Task RewriteRegistriesAsync(
        ApplicationDbContext db,
        IReadOnlyCollection<Guid> notebookIds,
        CancellationToken cancellationToken)
    {
        foreach (var notebookId in notebookIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _registryComposer.ComposeAndWriteAsync(db, notebookId, cancellationToken);
        }
    }

    private async Task<(string? PhysicalPath, string? FolderRoot, string? Error)?> TryResolveSharedPhysicalPathAsync(
        ApplicationDbContext db,
        Guid projectId,
        string relativePath)
    {

        var normalized = (relativePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return (null, null, "Path must name an entry inside a shared folder.");
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2)
        {
            return (null, null, "Path must be '<shared-folder>/<entry>'; the shared folder root itself cannot be addressed.");
        }

        var leafName = segments[0];

        var folder = await db.SharedWorkingFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.ProjectId == projectId
                && f.Status == SharedWorkingFolderStatus.Active
                && f.Name.ToLower() == leafName.ToLowerInvariant());
        if (folder == null)
        {
            return (null, null, $"No active shared working folder named '{leafName}' in this project.");
        }

        var folderRoot = Path.GetFullPath(_pathResolver.GetSharedFolderRoot(projectId, folder.FolderKey))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var rest = string.Join(Path.DirectorySeparatorChar.ToString(), segments[1..]);
        var candidate = Path.GetFullPath(Path.Combine(folderRoot, rest))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Containment (R8): the candidate must stay inside the shared root.
        if (!IsUnder(candidate, folderRoot))
        {
            return (null, null, "Path escapes the shared folder root.");
        }

        return (candidate, folderRoot, null);
    }

    private string? GetNotebookRootOrNull(Guid projectId, Guid notebookId)
    {
        try
        {
            var candidate = _pathResolver.GetNotebookRootPath(projectId, notebookId);
            return Directory.Exists(candidate) ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        if (string.Equals(path, root, StringComparison.Ordinal))
        {
            return true;
        }

        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool PathExists(string path)
    {
        if (Directory.Exists(path) || File.Exists(path))
        {
            return true;
        }

        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsDirectorySymlinkPointingAt(string linkPath, string expectedTarget)
    {
        if (!PathExists(linkPath) || !IsReparsePoint(linkPath))
        {
            return false;
        }

        var linkTarget = Directory.ResolveLinkTarget(linkPath, returnFinalTarget: false)
            ?? File.ResolveLinkTarget(linkPath, returnFinalTarget: false);
        if (linkTarget == null)
        {
            return false;
        }

        var actualTarget = linkTarget.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normalizedExpected = expectedTarget.TrimEnd('/', '\\');
        return string.Equals(actualTarget, normalizedExpected, StringComparison.Ordinal);
    }

    private static void RemoveSymlinkIfPresent(string linkPath)
    {
        if (string.IsNullOrWhiteSpace(linkPath) || !PathExists(linkPath))
        {
            return;
        }

        var attributes = File.GetAttributes(linkPath);
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            // Never delete user data: a stray real directory is reported, not removed (G8).
            return;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
        {
            Directory.Delete(linkPath);
        }
        else
        {
            File.Delete(linkPath);
        }
    }

    private static void EnsureSymlinkPointsAt(string linkPath, string target)
    {
        if (PathExists(linkPath))
        {
            if (IsReparsePoint(linkPath))
            {
                Directory.Delete(linkPath);
            }
            else
            {
                throw new InvalidOperationException(
                    $"Cannot create the shared folder link because '{Path.GetFileName(linkPath)}' already exists and is not a symlink.");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        CreateDirectoryLink(linkPath, target);
    }

    /// <summary>
    /// Creates a directory symlink on every platform. Windows requires Developer Mode
    /// (or elevation) for CreateSymbolicLink; there is no silent fallback, so a missing
    /// privilege surfaces as a clear LinkError instead of a missing link.
    /// </summary>
    private static void CreateDirectoryLink(string linkPath, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(linkPath, target);
        }
        catch (UnauthorizedAccessException)
        {
            throw new UnauthorizedAccessException(
                $"Cannot create the shared folder link '{linkPath}': Windows requires "
                + "Developer Mode or elevation to create symlinks (SeCreateSymbolicLinkPrivilege). "
                + "Enable Developer Mode and re-link the folder.");
        }
    }

    private static void InvalidateSharedCaches(Guid folderId, string? leafName)
    {
        // folderId is the mount key on both the project and notebook sides (AD5/B2).
        var mountKey = folderId.ToString("N");
        HostMountListingCache.InvalidateMount(mountKey);
    }

    private static void InvalidateSharedCaches(IEnumerable<Guid> folderIds, string? leafName)
    {
        foreach (var folderId in folderIds)
        {
            InvalidateSharedCaches(folderId, leafName);
        }
    }

    private void InvalidateAfterSharedMutation(Guid projectId, string relativePath)
    {
        // Every shared mutation invalidates the affected leaf's cache keys so
        // notebook B sees notebook A's write on the next listing (B2/R2).
        // The leaf name is the first path segment; the mount key is the folder id,
        // resolved best-effort without another DB round-trip when unknown.
        var normalized = (relativePath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return;
        }

        // Invalidate every active shared folder's keys for this project: the leaf is
        // cheap to invalidate broadly and correctness (no staleness) outranks the
        // avoided invalidations here (B2 is a correctness requirement).
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var folderIds = db.SharedWorkingFolders
                .AsNoTracking()
                .Where(f => f.ProjectId == projectId && f.Status == SharedWorkingFolderStatus.Active)
                .Select(f => f.Id)
                .ToList();

            foreach (var folderId in folderIds)
            {
                InvalidateSharedCaches(folderId, segments[0]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex,
                "Failed to invalidate listing caches after a shared working folder mutation in project {ProjectId}",
                projectId);
        }
    }

    private static SharedWorkingFolderSummaryDto ToSummaryDto(SharedWorkingFolder folder)
    {
        // Fold the per-notebook link health into one value (E1/E2): the client
        // badge mapper derives 'Shared' vs 'Link error' from this, so an
        // Active folder whose links are all Linked must never render as an
        // error. Any non-Linked active link makes the folder LinkError.
        var activeLinks = folder.Links
            .Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked)
            .ToList();
        SharedWorkingFolderLinkStatus? linkHealth = null;
        if (activeLinks.Count > 0)
        {
            linkHealth = activeLinks.All(l => l.Status == SharedWorkingFolderLinkStatus.Linked)
                ? SharedWorkingFolderLinkStatus.Linked
                : SharedWorkingFolderLinkStatus.LinkError;
        }

        return new SharedWorkingFolderSummaryDto(
            folder.Id,
            folder.Name,
            folder.Status,
            folder.CreatedUtc,
            folder.UpdatedUtc,
            folder.ErrorMessage,
            linkHealth);
    }

    private static SharedWorkingFolderReconcileResult BuildReconcileResult(SharedWorkingFolder folder)
    {
        var active = folder.Links.Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked).ToList();
        return new SharedWorkingFolderReconcileResult(
            folder.Id,
            active.Count(l => l.Status == SharedWorkingFolderLinkStatus.Linked),
            active.Count,
            active.Select(l => new SharedWorkingFolderReconcileNotebookResult(
                l.NotebookId,
                l.Status,
                l.ErrorMessage)).ToList());
    }

    private async Task<SharedWorkingFolderDetailDto> LoadDetailAsync(
        ApplicationDbContext db,
        Guid folderId,
        CancellationToken cancellationToken)
    {
        var folder = await db.SharedWorkingFolders
            .AsNoTracking()
            .Include(f => f.Links)
            .FirstAsync(f => f.Id == folderId, cancellationToken);

        return new SharedWorkingFolderDetailDto(
            folder.Id,
            folder.Name,
            folder.Status,
            folder.CreatedUtc,
            folder.UpdatedUtc,
            folder.ErrorMessage,
            folder.Links
                .Where(l => l.Status != SharedWorkingFolderLinkStatus.Unlinked)
                .OrderBy(l => l.LinkRelativePath, StringComparer.OrdinalIgnoreCase)
                .Select(l => new SharedWorkingFolderLinkDto(
                    l.NotebookId,
                    l.LinkRelativePath,
                    l.Status,
                    l.LastLinkedUtc,
                    l.LastCheckedUtc,
                    l.ErrorMessage))
                .ToList());
    }

    private static async Task<IReadOnlyList<SharedWorkingFolderLinkDto>> LoadLinkRowsAsync(
        ApplicationDbContext db,
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken)
    {
        var rows = await db.SharedWorkingFolderLinks
            .AsNoTracking()
            .Where(l => l.NotebookId == notebookId
                        && l.Status != SharedWorkingFolderLinkStatus.Unlinked)
            .Join(
                db.SharedWorkingFolders.AsNoTracking(),
                link => link.SharedWorkingFolderId,
                folder => folder.Id,
                (link, folder) => new { link, folder })
            .Where(row => row.folder.ProjectId == projectId
                          && row.folder.Status == SharedWorkingFolderStatus.Active)
            .Select(row => new SharedWorkingFolderLinkDto(
                row.link.NotebookId,
                row.link.LinkRelativePath,
                row.link.Status,
                row.link.LastLinkedUtc,
                row.link.LastCheckedUtc,
                row.link.ErrorMessage))
            .ToListAsync(cancellationToken);

        return rows;
    }

    private static SharedWorkingFolderMutationResult Ok() => new(true, null);

    private static SharedWorkingFolderMutationResult Fail(string error) => new(false, error);
}
