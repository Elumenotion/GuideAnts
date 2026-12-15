using System.Collections.Concurrent;
using System.Text.Json;
using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services;

public interface IStoragePathResolver
{
    string GetStorageRoot();
    string GetProjectRootPath(Guid projectId);
    string GetNotebookRootPath(Guid projectId, Guid notebookId);
    string GetContainerNotebookRootPath(Guid projectId, Guid notebookId);
    string GetContentAddressablePath(Guid projectId, string contentHash);
    string GetProjectMarkdownShadowPath(Guid projectId, string contentHash);
    string GetNotebookMarkdownShadowPath(Guid projectId, Guid notebookId, string contentHash);
    void InvalidateProject(Guid projectId);
    void InvalidateNotebook(Guid notebookId);

    /// <summary>
    /// Project-level shared working folders root: {FileStorage:Path}/projects/shared/{projectId}.
    /// Keyed by projectId (never slug) so a project-slug rename cannot strand shared bytes (plan R-A/AD2).
    /// </summary>
    string GetProjectSharedRoot(Guid projectId);

    /// <summary>
    /// One shared working folder's storage directory: {ProjectSharedRoot}/{folderKey}.
    /// Both methods take projectId explicitly — folderKey alone no longer locates the project.
    /// </summary>
    string GetSharedFolderRoot(Guid projectId, string folderKey);

    /// <summary>
    /// True when <paramref name="candidate"/> resolves under the configured FileStorage:Path root
    /// (E6 startup assertion helper: the agent and the API must share one filesystem view).
    /// </summary>
    bool IsPathUnderStorageRoot(string candidate);
}

public sealed class StoragePathResolver(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<StoragePathResolver> logger) : IStoragePathResolver
{
    private const string NotebookMetadataFolder = ".guideants";
    private const string NotebookMetadataFile = "notebook.json";

    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly ILogger<StoragePathResolver> _logger = logger;
    private readonly string _storageRoot = configuration["FileStorage:Path"]
        ?? throw new InvalidOperationException("FileStorage:Path is not configured");

    private readonly ConcurrentDictionary<Guid, string> _projectSlugCache = new();
    private readonly ConcurrentDictionary<Guid, (Guid ProjectId, string Slug)> _notebookSlugCache = new();
    private readonly ConcurrentDictionary<string, object> _notebookMetadataLocks = new(StringComparer.OrdinalIgnoreCase);

    public string GetStorageRoot() => _storageRoot;

    public const string SharedSegment = "shared";

    public string GetProjectSharedRoot(Guid projectId)
    {
        var path = Path.Combine(_storageRoot, "projects", SharedSegment, projectId.ToString());
        Directory.CreateDirectory(path);
        return path;
    }

    public string GetSharedFolderRoot(Guid projectId, string folderKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderKey);
        var path = Path.Combine(GetProjectSharedRoot(projectId), folderKey);
        Directory.CreateDirectory(path);
        return path;
    }

    public bool IsPathUnderStorageRoot(string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var root = Path.GetFullPath(_storageRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var full = Path.GetFullPath(candidate)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return string.Equals(full, root, StringComparison.Ordinal)
            || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public void InvalidateProject(Guid projectId) => _projectSlugCache.TryRemove(projectId, out _);

    public void InvalidateNotebook(Guid notebookId) => _notebookSlugCache.TryRemove(notebookId, out _);

    public string GetProjectRootPath(Guid projectId)
    {
        var projectSlug = GetProjectSlug(projectId);
        var path = Path.Combine(_storageRoot, projectSlug);
        Directory.CreateDirectory(path);
        return path;
    }

    public string GetNotebookRootPath(Guid projectId, Guid notebookId)
    {
        var projectRoot = GetProjectRootPath(projectId);
        var notebookSlug = GetNotebookSlug(projectId, notebookId);
        var expectedPath = Path.Combine(projectRoot, notebookSlug);

        if (Directory.Exists(expectedPath))
        {
            EnsureNotebookAssociationMetadata(expectedPath, projectId, notebookId);
            return expectedPath;
        }

        var discoveredPath = TryFindNotebookFolderByMetadata(projectRoot, projectId, notebookId);
        if (!string.IsNullOrWhiteSpace(discoveredPath))
        {
            _logger.LogInformation("Resolved notebook {NotebookId} to externally renamed folder {FolderPath}", notebookId, LogValueSanitizer.Sanitize(discoveredPath));
            return discoveredPath;
        }

        Directory.CreateDirectory(expectedPath);
        EnsureNotebookAssociationMetadata(expectedPath, projectId, notebookId);
        return expectedPath;
    }

    public string GetContainerNotebookRootPath(Guid projectId, Guid notebookId)
    {
        var projectSlug = GetProjectSlug(projectId);
        var notebookSlug = GetNotebookSlug(projectId, notebookId);
        return $"/app/ContentFiles/{projectSlug}/{notebookSlug}";
    }

    public string GetContentAddressablePath(Guid projectId, string contentHash)
    {
        var projectSlug = GetProjectSlug(projectId);
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectSlug, "content", prefix, subdir, contentHash);
    }

    public string GetProjectMarkdownShadowPath(Guid projectId, string contentHash)
    {
        var projectSlug = GetProjectSlug(projectId);
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectSlug, "content", prefix, subdir, $"{contentHash}.md");
    }

    public string GetNotebookMarkdownShadowPath(Guid projectId, Guid notebookId, string contentHash)
    {
        var projectSlug = GetProjectSlug(projectId);
        var notebookSlug = GetNotebookSlug(projectId, notebookId);
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectSlug, notebookSlug, "markdown", prefix, subdir, $"{contentHash}.md");
    }

    private string GetProjectSlug(Guid projectId)
    {
        if (_projectSlugCache.TryGetValue(projectId, out var cached))
        {
            return cached;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var project = db.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => new { p.Slug, p.Title })
            .FirstOrDefault();

        var slug = project?.Slug;
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = SlugGenerator.Generate(project?.Title ?? projectId.ToString());
        }

        _projectSlugCache[projectId] = slug;
        return slug;
    }

    private string GetNotebookSlug(Guid projectId, Guid notebookId)
    {
        if (_notebookSlugCache.TryGetValue(notebookId, out var cached))
        {
            if (cached.ProjectId == projectId)
            {
                return cached.Slug;
            }

            _notebookSlugCache.TryRemove(notebookId, out _);
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notebook = db.Notebooks
            .AsNoTracking()
            .Where(n => n.Id == notebookId)
            .Select(n => new { n.ProjectId, n.Slug, n.Title })
            .FirstOrDefault();

        var slug = notebook?.Slug;
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = SlugGenerator.Generate(notebook?.Title ?? notebookId.ToString());
        }

        var resolvedProjectId = notebook?.ProjectId ?? projectId;
        _notebookSlugCache[notebookId] = (resolvedProjectId, slug);
        return slug;
    }

    private string? TryFindNotebookFolderByMetadata(string projectRoot, Guid projectId, Guid notebookId)
    {
        if (!Directory.Exists(projectRoot))
        {
            return null;
        }

        foreach (var folder in Directory.EnumerateDirectories(projectRoot))
        {
            var metadataPath = Path.Combine(folder, NotebookMetadataFolder, NotebookMetadataFile);
            if (!File.Exists(metadataPath))
            {
                continue;
            }

            try
            {
                var metadata = JsonSerializer.Deserialize<NotebookAssociationMetadata>(File.ReadAllText(metadataPath));
                if (metadata != null && metadata.ProjectId == projectId && metadata.NotebookId == notebookId)
                {
                    return folder;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed reading notebook metadata {MetadataPath}", metadataPath);
            }
        }

        return null;
    }

    private void EnsureNotebookAssociationMetadata(string notebookRoot, Guid projectId, Guid notebookId)
    {
        var systemFolder = Path.Combine(notebookRoot, NotebookMetadataFolder);
        Directory.CreateDirectory(systemFolder);

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var attrs = File.GetAttributes(systemFolder);
                if (!attrs.HasFlag(FileAttributes.Hidden))
                {
                    File.SetAttributes(systemFolder, attrs | FileAttributes.Hidden);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to set hidden attribute for {SystemFolder}", systemFolder);
        }

        var metadataPath = Path.Combine(systemFolder, NotebookMetadataFile);
        var fileLock = _notebookMetadataLocks.GetOrAdd(metadataPath, static _ => new object());
        lock (fileLock)
        {
            if (TryReadNotebookAssociationMetadata(metadataPath, out var existingMetadata)
                && existingMetadata != null
                && existingMetadata.SchemaVersion == 1
                && existingMetadata.ProjectId == projectId
                && existingMetadata.NotebookId == notebookId)
            {
                return;
            }

            var metadata = new NotebookAssociationMetadata
            {
                SchemaVersion = 1,
                ProjectId = projectId,
                NotebookId = notebookId
            };

            var serialized = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
            WriteFileAtomically(metadataPath, serialized);
        }
    }

    private bool TryReadNotebookAssociationMetadata(string metadataPath, out NotebookAssociationMetadata? metadata)
    {
        metadata = null;
        if (!File.Exists(metadataPath))
        {
            return false;
        }

        try
        {
            metadata = JsonSerializer.Deserialize<NotebookAssociationMetadata>(File.ReadAllText(metadataPath));
            return metadata != null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed reading notebook metadata {MetadataPath}", metadataPath);
            return false;
        }
    }

    private static void WriteFileAtomically(string destinationPath, string content)
    {
        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content);
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Copy(tempPath, destinationPath, overwrite: true);
                    File.Delete(tempPath);
                }
                catch (UnauthorizedAccessException)
                {
                    File.Copy(tempPath, destinationPath, overwrite: true);
                    File.Delete(tempPath);
                }
            }
            else
            {
                File.Move(tempPath, destinationPath);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup only.
                }
            }
        }
    }

    private sealed class NotebookAssociationMetadata
    {
        public int SchemaVersion { get; set; } = 1;
        public Guid ProjectId { get; set; }
        public Guid NotebookId { get; set; }
    }
}
