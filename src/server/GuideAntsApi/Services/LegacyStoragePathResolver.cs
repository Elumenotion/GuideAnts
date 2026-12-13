namespace GuideAntsApi.Services;

/// <summary>
/// Backward-compatible resolver used by unit tests and legacy call sites.
/// Keeps GUID-based paths and does not perform slug/metadata lookups.
/// </summary>
public sealed class LegacyStoragePathResolver(string storageRoot) : IStoragePathResolver
{
    private readonly string _storageRoot = storageRoot;

    public string GetStorageRoot() => _storageRoot;
    public void InvalidateProject(Guid projectId) { }
    public void InvalidateNotebook(Guid notebookId) { }

    public string GetProjectRootPath(Guid projectId) => Path.Combine(_storageRoot, projectId.ToString());

    public string GetNotebookRootPath(Guid projectId, Guid notebookId) =>
        Path.Combine(_storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());

    public string GetContainerNotebookRootPath(Guid projectId, Guid notebookId) =>
        $"/app/ContentFiles/{projectId}/notebooks/{notebookId}";

    public string GetContentAddressablePath(Guid projectId, string contentHash)
    {
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectId.ToString(), "content", prefix, subdir, contentHash);
    }

    public string GetProjectMarkdownShadowPath(Guid projectId, string contentHash)
    {
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectId.ToString(), "content", prefix, subdir, $"{contentHash}.md");
    }

    public string GetNotebookMarkdownShadowPath(Guid projectId, Guid notebookId, string contentHash)
    {
        var prefix = contentHash[..2];
        var subdir = contentHash[2..4];
        return Path.Combine(_storageRoot, "projects", projectId.ToString(), "notebooks", notebookId.ToString(), "markdown", prefix, subdir, $"{contentHash}.md");
    }

    public string GetProjectSharedRoot(Guid projectId)
    {
        var path = Path.Combine(_storageRoot, "projects", "shared", projectId.ToString());
        Directory.CreateDirectory(path);
        return path;
    }

    public string GetSharedFolderRoot(Guid projectId, string folderKey)
    {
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
}
