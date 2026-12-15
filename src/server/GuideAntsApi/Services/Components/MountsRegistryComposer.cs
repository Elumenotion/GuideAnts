using System.Collections.Concurrent;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.Services.Components;

/// <summary>
/// Single writer for <c>.guideants/mounts.json</c> (plan AD3/B4).
/// Composes host-folder-mount links (Status=Linked, mount not Removed) and
/// shared-working-folder links (Status=Linked, folder Active) into the schema-v1
/// registry the script agent and the sync enumerator already read unchanged.
///
/// Two failure modes are fixed here versus the old per-service writer:
///  1. Notebooks whose root directory is absent are skipped — a reconcile after a
///     notebook/project deletion must not resurrect a <c>.guideants/</c> tree under a
///     dead directory (NotebookMountsRegistryWriter.WriteRegistry calls
///     Directory.CreateDirectory unconditionally).
///  2. "Recompute + write the registry for notebook N" is serialized per notebook
///     with the single-flight pattern already in HostMountListingCache, so a
///     concurrent new-notebook hook and a reconcile cannot each write a union
///     missing the other's uncommitted rows.
/// </summary>
public sealed class MountsRegistryComposer(
    IStoragePathResolver pathResolver,
    NotebookMountsRegistryWriter? registryWriter = null,
    ILogger<MountsRegistryComposer>? logger = null)
{
    private readonly IStoragePathResolver _pathResolver = pathResolver;
    private readonly NotebookMountsRegistryWriter _registryWriter = registryWriter ?? new NotebookMountsRegistryWriter();
    private readonly ILogger<MountsRegistryComposer>? _logger = logger;

    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> PerNotebookGates = new();

    /// <summary>
    /// Composes and writes the registry for one notebook. Returns false when the
    /// notebook root is absent (skipped by design, B4) or the notebook row is gone.
    /// </summary>
    public async Task<bool> ComposeAndWriteAsync(
        ApplicationDbContext db,
        Guid notebookId,
        CancellationToken cancellationToken = default)
    {
        var gate = PerNotebookGates.GetOrAdd(notebookId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await ComposeAndWriteCoreAsync(db, notebookId, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Composes and writes the registry for each notebook, skipping absent roots.</summary>
    public async Task ComposeAndWriteManyAsync(
        ApplicationDbContext db,
        IReadOnlyCollection<Guid> notebookIds,
        CancellationToken cancellationToken = default)
    {
        foreach (var notebookId in notebookIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ComposeAndWriteAsync(db, notebookId, cancellationToken);
        }
    }

    private async Task<bool> ComposeAndWriteCoreAsync(
        ApplicationDbContext db,
        Guid notebookId,
        CancellationToken cancellationToken)
    {
        var notebook = await db.Notebooks.AsNoTracking()
            .Where(n => n.Id == notebookId)
            .Select(n => new { n.ProjectId })
            .FirstOrDefaultAsync(cancellationToken);
        if (notebook == null)
        {
            throw new KeyNotFoundException($"Notebook {notebookId} was not found.");
        }

        // B4: never resurrect a registry under a dead notebook root. The root path is
        // probed without creating it (GetNotebookRootPath would create the directory).
        var notebookRoot = TryGetExistingNotebookRoot(notebook.ProjectId, notebookId);
        if (notebookRoot == null)
        {
            _logger?.LogInformation(
                "Skipping mounts registry composition for notebook {NotebookId}: root directory is absent.",
                notebookId);
            return false;
        }

        var entries = await ComposeEntriesAsync(db, notebookId, cancellationToken);

        _registryWriter.WriteRegistry(
            notebookRoot,
            new NotebookMountsRegistry
            {
                SchemaVersion = NotebookMountsRegistry.CurrentSchemaVersion,
                Mounts = entries
            });
        return true;
    }

    private string? TryGetExistingNotebookRoot(Guid projectId, Guid notebookId)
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

    private static async Task<List<NotebookMountsRegistryEntry>> ComposeEntriesAsync(
        ApplicationDbContext db,
        Guid notebookId,
        CancellationToken cancellationToken)
    {
        var hostMountEntries = await db.HostFolderMountLinks
            .AsNoTracking()
            .Where(l => l.NotebookId == notebookId && l.Status == HostFolderMountLinkStatus.Linked)
            .Join(
                db.HostFolderMounts.AsNoTracking(),
                link => link.HostFolderMountId,
                mount => mount.Id,
                (link, mount) => new
                {
                    mount.Id,
                    mount.LeafName,
                    mount.Status,
                    mount.ContainerSourcePath,
                    link.LinkRelativePath
                })
            .Where(row => row.Status != HostFolderMountStatus.Removed)
            .ToListAsync(cancellationToken);

        var sharedEntries = await db.SharedWorkingFolderLinks
            .AsNoTracking()
            .Where(l => l.NotebookId == notebookId && l.Status == SharedWorkingFolderLinkStatus.Linked)
            .Join(
                db.SharedWorkingFolders.AsNoTracking(),
                link => link.SharedWorkingFolderId,
                folder => folder.Id,
                (link, folder) => new
                {
                    folder.Id,
                    folder.Name,
                    folder.Status,
                    link.LinkRelativePath,
                    link.LinkPhysicalPath
                })
            .Where(row => row.Status == SharedWorkingFolderStatus.Active)
            .ToListAsync(cancellationToken);

        var entries = new List<NotebookMountsRegistryEntry>();
        entries.AddRange(hostMountEntries.Select(row => new NotebookMountsRegistryEntry
        {
            MountId = row.Id,
            LeafName = row.LeafName,
            LinkRelativePath = row.LinkRelativePath,
            ContainerSourcePath = row.ContainerSourcePath,
            Writable = true
        }));
        entries.AddRange(sharedEntries.Select(row => new NotebookMountsRegistryEntry
        {
            MountId = row.Id,
            LeafName = row.Name,
            LinkRelativePath = row.LinkRelativePath,
            ContainerSourcePath = row.LinkPhysicalPath,
            Writable = true
        }));

        return entries
            .OrderBy(entry => entry.LeafName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
