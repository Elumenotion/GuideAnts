using System.Security.Cryptography;
using CliWrap;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Components.Sync;

/// <summary>
/// Post-save re-materializer for one assistant's own Notebook Files. Writes each file to the
/// namespace that the notebook-creation path (<c>NotebookService.CopyGuideFilesToNotebookAsync</c>)
/// uses for this entity, replaces the <c>Output/</c> symlink projection and upserts the
/// <see cref="NotebookFile"/> row, then removes any file in that namespace the entity no longer
/// holds. A guide owns top-level <c>Resources/&lt;name&gt;</c>; a crew member owns
/// <c>Resources/crew-&lt;name&gt;/&lt;name&gt;</c>. The other entity's namespace is never written and
/// never deleted, so syncing one entity never traverses to the others.
/// </summary>
public sealed class AssistantNotebookFilesSyncService(
    ApplicationDbContext context,
    IStoragePathResolver pathResolver,
    ILogger<AssistantNotebookFilesSyncService> logger) : IAssistantNotebookFilesSyncService
{
    private const string CodeInterpreterFolderKind = "CodeInterpreter";

    private readonly ApplicationDbContext _context = context;
    private readonly IStoragePathResolver _pathResolver = pathResolver;
    private readonly ILogger<AssistantNotebookFilesSyncService> _logger = logger;

    public async Task<NotebookFilesSyncResultDto> SyncNotebookFilesAsync(
        Guid assistantId,
        CancellationToken cancellationToken = default)
    {
        var assistant = await _context.Assistants
            .FirstOrDefaultAsync(a => a.Id == assistantId, cancellationToken);
        if (assistant is null)
        {
            throw new InvalidOperationException($"Assistant '{assistantId}' was not found.");
        }

        var isGuide = assistant.Kind == AssistantKind.Guide;
        var crewSafeName = isGuide ? null : ToSafeCrewName(assistant.Name);

        var notebooks = await _context.Notebooks
            .Where(n => n.GuideId != null
                        && (isGuide
                            ? n.GuideId == assistantId
                            : _context.GuideMembers.Any(
                                gm => gm.AssistantId == assistantId && gm.GuideId == n.GuideId)))
            .OrderBy(n => n.Title)
            .ToListAsync(cancellationToken);
        if (notebooks.Count == 0)
        {
            return new NotebookFilesSyncResultDto(NameOf(isGuide), []);
        }

        // Only this assistant's own rows: other assistants' files are never read here.
        var ownFiles = await _context.AssistantFiles
            .Where(f => f.AssistantId == assistantId && f.FolderKind == CodeInterpreterFolderKind)
            .ToListAsync(cancellationToken);

        var results = new List<NotebookFilesSyncNotebookDto>();
        foreach (var notebook in notebooks)
        {
            try
            {
                var (written, removed) = await MaterializeAsync(
                    notebook, ownFiles, crewSafeName, cancellationToken);
                results.Add(new NotebookFilesSyncNotebookDto(
                    notebook.Id, notebook.Title, written, removed));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One unreadable notebook root must not stop the other notebooks.
                _logger.LogError(ex,
                    "Notebook Files sync for assistant {AssistantId} failed for notebook {NotebookId}",
                    assistantId, notebook.Id);
                results.Add(new NotebookFilesSyncNotebookDto(
                    notebook.Id, notebook.Title, 0, 0));
            }
        }

        return new NotebookFilesSyncResultDto(NameOf(isGuide), results);
    }

    private static string NameOf(bool isGuide) =>
        isGuide ? "Guide Notebook Files" : "Assistant Notebook Files";

    /// <summary>Same folder-name sanitization the creation path applies to crew folders.</summary>
    private static string ToSafeCrewName(string name) => name
        .Replace(" ", "-")
        .Replace("/", "-")
        .Replace("\\", "-");

    private async Task<(int Written, int Removed)> MaterializeAsync(
        Notebook notebook,
        List<AssistantFile> ownFiles,
        string? crewSafeName,
        CancellationToken cancellationToken)
    {
        var notebookRoot = _pathResolver.GetNotebookRootPath(
            notebook.ProjectId, notebook.Id);
        var outputDir = Path.Combine(notebookRoot, "Output");
        Directory.CreateDirectory(outputDir);

        var existingRows = await _context.NotebookFiles
            .Where(f => f.NotebookId == notebook.Id)
            .ToListAsync(cancellationToken);

        var appliedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var written = 0;

        // Zero files for this entity: write nothing, and do not sweep. Sweeping on an entity that
        // never configured Notebook Files would clear files the notebooks got from elsewhere in
        // this namespace, which is not what "publish my files" means.
        var sweepStale = ownFiles.Any(f => f.ContentBytes is { Length: > 0 });

        // Deterministic order; a duplicate basename within the entity resolves to the later row.
        foreach (var file in ownFiles
                     .OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var content = file.ContentBytes;
            if (content is not { Length: > 0 })
            {
                continue;
            }

            var baseName = Path.GetFileName(file.RelativePath);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                continue;
            }

            // A subpath in the assistant's RelativePath flattens to the file name, exactly like
            // the creation path.
            var resourceRelPath = (crewSafeName is null
                    ? $"Resources/{baseName}"
                    : $"Resources/crew-{crewSafeName}/{baseName}")
                .Replace('\\', '/');
            appliedPaths.Add(resourceRelPath);

            var resourcePhysicalPath = ResolveInside(notebookRoot, resourceRelPath);
            var resourceParent = Path.GetDirectoryName(resourcePhysicalPath);
            if (!string.IsNullOrEmpty(resourceParent))
            {
                Directory.CreateDirectory(resourceParent);
            }

            await File.WriteAllBytesAsync(
                resourcePhysicalPath, content, cancellationToken);

            // The Output/ projection slot is shared and owned by the guide namespace first (the
            // creation path registers guide names before crew names), so a crew sync only takes it
            // when the guide namespace does not hold that file name.
            if (OwnsOutputSlot(resourceRelPath, baseName, existingRows))
            {
                await CreateSymlinkAsync(
                    Path.Combine(outputDir, baseName),
                    $"../{resourceRelPath}");
            }

            var info = new FileInfo(resourcePhysicalPath);
            var hash = ComputeSha256(resourcePhysicalPath);

            var row = existingRows.FirstOrDefault(f => string.Equals(
                f.RelativePath.Replace('\\', '/'), resourceRelPath,
                StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                var added = new NotebookFile
                {
                    NotebookId = notebook.Id,
                    RelativePath = resourceRelPath,
                    FileSize = info.Length,
                    LastModifiedUtc = info.LastWriteTimeUtc,
                    FileHash = hash,
                    OriginContentFileVersionId = null,
                    Created = DateTime.UtcNow,
                };
                added.GenerateDocumentId(notebook.Id);
                _context.NotebookFiles.Add(added);
                existingRows.Add(added);
            }
            else
            {
                row.FileSize = info.Length;
                row.LastModifiedUtc = info.LastWriteTimeUtc;
                row.FileHash = hash;
            }

            written++;
        }

        var removed = sweepStale
            ? RemoveStaleAsync(notebook, notebookRoot, existingRows, appliedPaths, crewSafeName)
            : 0;

        await _context.SaveChangesAsync(cancellationToken);
        return (written, removed);
    }

    /// <summary>True when the file being written may claim <c>Output/&lt;baseName&gt;</c>: a guide
    /// file always owns it; a crew file only when the guide namespace has no row for that name.</summary>
    private static bool OwnsOutputSlot(
        string resourceRelPath, string baseName, List<NotebookFile> existingRows)
    {
        var isCrewPath = resourceRelPath.StartsWith(
            "Resources/crew-", StringComparison.OrdinalIgnoreCase);
        if (!isCrewPath)
        {
            return true;
        }

        var guideOwned = existingRows.Any(f => string.Equals(
            f.RelativePath.Replace('\\', '/'), $"Resources/{baseName}",
            StringComparison.OrdinalIgnoreCase));
        return !guideOwned;
    }

    /// <summary>Removes files in this entity's own namespace that it no longer holds, together with
    /// their <c>Output/</c> projection and row. A guide sweep sees top-level <c>Resources/&lt;name&gt;</c>
    /// rows only; a crew sweep sees <c>Resources/crew-&lt;name&gt;/&lt;file&gt;</c> rows only.</summary>
    private int RemoveStaleAsync(
        Notebook notebook,
        string notebookRoot,
        List<NotebookFile> existingRows,
        HashSet<string> appliedPaths,
        string? crewSafeName)
    {
        var stale = existingRows
            .Where(f =>
            {
                var normalized = f.RelativePath.Replace('\\', '/');
                if (crewSafeName is null)
                {
                    if (!normalized.StartsWith("Resources/", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    var after = normalized["Resources/".Length..];
                    return !after.Contains('/') && !appliedPaths.Contains(normalized);
                }

                var prefix = $"Resources/crew-{crewSafeName}/";
                if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
                return !appliedPaths.Contains(normalized);
            })
            .ToList();

        foreach (var row in stale)
        {
            var normalized = row.RelativePath.Replace('\\', '/');
            TryDelete(ResolveInside(notebookRoot, normalized));

            var baseName = Path.GetFileName(normalized);
            if (OwnsOutputSlot(normalized, baseName, existingRows))
            {
                TryDelete(ResolveInside(notebookRoot, $"Output/{baseName}"));
            }
            _context.NotebookFiles.Remove(row);
        }

        if (stale.Count > 0)
        {
            _logger.LogInformation(
                "Notebook Files sync removed {Count} stale file(s) from notebook {NotebookId}",
                stale.Count, notebook.Id);
        }

        return stale.Count;
    }

    private static string ResolveInside(string notebookRoot, string relativePath)
    {
        var combined = Path.GetFullPath(Path.Combine(
            notebookRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var root = Path.GetFullPath(notebookRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!combined.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
        {
            throw new InvalidOperationException(
                $"Resolved path '{relativePath}' escapes the notebook root.");
        }

        return combined;
    }

    /// <summary>Windows and macOS filesystems are case-insensitive; Linux is not.</summary>
    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path) || new FileInfo(path).Attributes
                    .HasFlag(FileAttributes.ReparsePoint))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete {Path} during notebook files sync", path);
        }
    }

    private static string ComputeSha256(string filePath)
    {
        using var sha = SHA256.Create();
        using var stream = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(sha.ComputeHash(stream));
    }

    private async Task CreateSymlinkAsync(string symlinkPath, string targetRelative)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                if (File.Exists(symlinkPath) || Directory.Exists(symlinkPath))
                {
                    try { File.Delete(symlinkPath); } catch { /* best-effort, replaced below */ }
                }

                var result = await Cli.Wrap("ln")
                    .WithArguments(["-sf", targetRelative, symlinkPath])
                    .WithValidation(CommandResultValidation.None)
                    .ExecuteAsync();

                if (result.ExitCode != 0)
                {
                    _logger.LogWarning(
                        "Symlink creation failed for {Symlink} -> {Target} (exit {Code})",
                        symlinkPath, targetRelative, result.ExitCode);
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                if (File.Exists(symlinkPath) || Directory.Exists(symlinkPath))
                {
                    try { File.Delete(symlinkPath); } catch { /* best-effort, replaced below */ }
                }

                try
                {
                    var linkParent = Path.GetDirectoryName(symlinkPath);
                    if (!string.IsNullOrEmpty(linkParent))
                    {
                        Directory.CreateDirectory(linkParent);
                    }

                    // Relative target, resolved from the link's own directory by Windows:
                    // keeps the link portable across host and container mounts (Linux parity).
                    var relativeTarget = targetRelative.Replace('\'', '\\');
                    File.CreateSymbolicLink(symlinkPath, relativeTarget);
                }
                catch (UnauthorizedAccessException)
                {
                    _logger.LogWarning(
                        "Symlink creation failed for {Symlink} -> {Target}: "
                        + "Windows requires Developer Mode or elevation to create symlinks "
                        + "(SeCreateSymbolicLinkPrivilege). Enable Developer Mode and re-sync.",
                        symlinkPath, targetRelative);
                }
            }
            else
            {
                _logger.LogWarning(
                    "Symlink creation skipped (unsupported platform) for {Symlink}", symlinkPath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating symlink {Symlink} -> {Target}",
                symlinkPath, targetRelative);
        }
    }
}
