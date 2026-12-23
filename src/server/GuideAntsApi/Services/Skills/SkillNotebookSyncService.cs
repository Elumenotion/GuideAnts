using System.Security.Cryptography;
using AntRunner.ToolCalling.AssistantDefinitions;
using CliWrap;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Skills;

/// <summary>
/// Standalone re-materializer for one skill's scripts/assets payload inside existing notebooks.
/// The notebook-creation path (<c>NotebookService.CopyGuideFilesToNotebookAsync</c>) is untouched:
/// this service reuses <see cref="SkillNotebookMaterializer"/> as the single source for the
/// <c>Resources/Skills/&lt;name&gt;/...</c> mapping, the <c>Output/</c> projection and the symlink
/// target, and writes the same <see cref="NotebookFile"/> rows the creation path writes.
/// </summary>
public sealed class SkillNotebookSyncService(
    ApplicationDbContext context,
    IStoragePathResolver pathResolver,
    ILogger<SkillNotebookSyncService> logger) : ISkillNotebookSyncService
{
    private const string SkillFolderKind = "Skill";

    private readonly ApplicationDbContext _context = context;
    private readonly IStoragePathResolver _pathResolver = pathResolver;
    private readonly ILogger<SkillNotebookSyncService> _logger = logger;

    public async Task<SkillPushToNotebooksResultDto> PushSkillToNotebooksAsync(
        string skillName,
        Guid? teamId = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillName))
        {
            throw new ArgumentException("Skill name is required.", nameof(skillName));
        }

        // Same membership rule as SkillInstallService.PushToGuidesAsync: the guides that have the
        // skill, in any state. Notebooks of every other guide are outside the set.
        var guideQuery = _context.AssistantSkillMetas
            .Where(m => m.SkillName == skillName)
            .Select(m => m.AssistantId);
        if (teamId != null)
        {
            // Team-scoped push: only guides owned by the team.
            guideQuery = _context.AssistantSkillMetas
                .Where(m => m.SkillName == skillName
                            && _context.Assistants.Any(a => a.Id == m.AssistantId && a.OwnerTeamId == teamId))
                .Select(m => m.AssistantId);
        }
        var guideIds = await guideQuery
            .Distinct()
            .ToListAsync(cancellationToken);

        return await PushAsync(skillName, guideIds, cancellationToken);
    }

    public async Task<SkillPushToNotebooksResultDto> PushSkillToNotebooksForGuideAsync(
        Guid guideId,
        string skillName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillName))
        {
            throw new ArgumentException("Skill name is required.", nameof(skillName));
        }

        // Guide-side push (R6) is independent of the catalog: it publishes what this guide holds.
        var guideExists = await _context.Assistants.AnyAsync(
            a => a.Id == guideId && a.Kind == AssistantKind.Guide, cancellationToken);
        if (!guideExists)
        {
            throw new InvalidOperationException($"Guide '{guideId}' was not found.");
        }

        return await PushAsync(skillName, [guideId], cancellationToken);
    }

    private async Task<SkillPushToNotebooksResultDto> PushAsync(
        string skillName,
        List<Guid> guideIds,
        CancellationToken cancellationToken)
    {
        var results = new List<SkillPushNotebookResultDto>();
        if (guideIds.Count == 0)
        {
            return new SkillPushToNotebooksResultDto(skillName, results);
        }

        // Payload rows of every holder guide, keyed by guide. SKILL.md and references/ are
        // live-read at call time, so they are deliberately not materialized here.
        var skillFiles = await _context.AssistantFiles
            .Where(f => guideIds.Contains(f.AssistantId) && f.FolderKind == SkillFolderKind)
            .ToListAsync(cancellationToken);

        var payloadByGuide = skillFiles
            .Where(f => IsTargetSkill(f.RelativePath, skillName)
                        && SkillNotebookMaterializer.IsMaterializablePayloadPath(f.RelativePath))
            .GroupBy(f => f.AssistantId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var notebooks = await _context.Notebooks
            .Where(n => n.GuideId != null && guideIds.Contains(n.GuideId.Value))
            .OrderBy(n => n.Title)
            .ToListAsync(cancellationToken);

        foreach (var notebook in notebooks)
        {
            var guidePayload = payloadByGuide.TryGetValue(
                notebook.GuideId!.Value, out var rows)
                ? rows
                : [];
            try
            {
                var (written, removed) = await MaterializeAsync(
                    notebook, guidePayload, skillName, cancellationToken);
                results.Add(new SkillPushNotebookResultDto(
                    notebook.Id, notebook.Title, written, removed));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One unreadable notebook root must not stop the other notebooks.
                _logger.LogError(ex,
                    "Skill push for {Skill} failed for notebook {NotebookId}",
                    skillName, notebook.Id);
                results.Add(new SkillPushNotebookResultDto(
                    notebook.Id, notebook.Title, 0, 0));
            }
        }

        return new SkillPushToNotebooksResultDto(skillName, results);
    }

    private async Task<(int Written, int Removed)> MaterializeAsync(
        Notebook notebook,
        List<AssistantFile> guidePayload,
        string skillName,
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

        foreach (var file in guidePayload.OrderBy(
                     f => f.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            if (file.ContentBytes is not { Length: > 0 })
            {
                continue;
            }

            var resourceRelPath = SkillNotebookMaterializer
                .ToNotebookResourcePath(file.RelativePath, crewSafeName: null)
                .Replace('\\', '/');
            appliedPaths.Add(resourceRelPath);

            var resourcePhysicalPath = ResolveInside(notebookRoot, resourceRelPath);
            var parent = Path.GetDirectoryName(resourcePhysicalPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllBytesAsync(
                resourcePhysicalPath, file.ContentBytes, cancellationToken);

            var outputRelPath = SkillNotebookMaterializer
                .ToOutputProjectionPath(resourceRelPath)
                .Replace('\\', '/');
            var outputPhysicalPath = ResolveInside(notebookRoot, outputRelPath);
            var outputParent = Path.GetDirectoryName(outputPhysicalPath);
            if (!string.IsNullOrEmpty(outputParent))
            {
                Directory.CreateDirectory(outputParent);
            }

            await CreateSymlinkAsync(
                outputPhysicalPath,
                SkillNotebookMaterializer.SymlinkTargetFromOutputFile(
                    outputRelPath, resourceRelPath));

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
            }
            else
            {
                row.FileSize = info.Length;
                row.LastModifiedUtc = info.LastWriteTimeUtc;
                row.FileHash = hash;
            }

            written++;
        }

        var removed = RemoveStaleAsync(
            notebook, notebookRoot, existingRows, appliedPaths, skillName);

        await _context.SaveChangesAsync(cancellationToken);
        return (written, removed);
    }

    /// <summary>Deletes payload files under this skill's resource folder that the guide no longer
    /// has (renamed or deleted scripts), together with their Output projection and rows.</summary>
    private int RemoveStaleAsync(
        Notebook notebook,
        string notebookRoot,
        List<NotebookFile> existingRows,
        HashSet<string> appliedPaths,
        string skillName)
    {
        var prefix = $"Resources/Skills/{skillName}/";
        var stale = existingRows
            .Where(f => f.RelativePath.Replace('\\', '/').StartsWith(prefix,
                StringComparison.OrdinalIgnoreCase))
            .Where(f => !appliedPaths.Contains(f.RelativePath.Replace('\\', '/')))
            .ToList();

        foreach (var row in stale)
        {
            var normalized = row.RelativePath.Replace('\\', '/');
            TryDelete(ResolveInside(notebookRoot, normalized));

            var outputRelPath = SkillNotebookMaterializer
                .ToOutputProjectionPath(normalized)
                .Replace('\\', '/');
            TryDelete(ResolveInside(notebookRoot, outputRelPath));

            _context.NotebookFiles.Remove(row);
        }

        if (stale.Count > 0)
        {
            _logger.LogInformation(
                "Skill push removed {Count} stale file(s) for {Skill} from notebook {NotebookId}",
                stale.Count, skillName, notebook.Id);
        }

        return stale.Count;
    }

    private static bool IsTargetSkill(string relativePath, string skillName) =>
        string.Equals(
            SkillPathSafety.SkillFolderKey(relativePath)?
                .Split('/')[1],
            skillName,
            StringComparison.OrdinalIgnoreCase);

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
            _logger.LogWarning(ex, "Could not delete {Path} during skill push", path);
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
                if (LinkExists(symlinkPath))
                {
                    TryDeleteExistingLink(symlinkPath);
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
                if (LinkExists(symlinkPath))
                {
                    TryDeleteExistingLink(symlinkPath);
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
                        + "(SeCreateSymbolicLinkPrivilege). Enable Developer Mode and re-push the skill.",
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

    private static bool LinkExists(string path)
    {
        try
        {
            File.GetAttributes(path);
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
    }

    private void TryDeleteExistingLink(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete existing link {Path}", path);
        }
    }
}
