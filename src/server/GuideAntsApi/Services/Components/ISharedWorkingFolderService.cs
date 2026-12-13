using GuideAntsApi.Models;

namespace GuideAntsApi.Services.Components;

/// <summary>
/// Shared working folders (plan §8.3). Lifecycle is folderId-keyed; content and
/// mutation operations are path-keyed (AD5/C2). No IFileLineageService dependency
/// exists on purpose — shared content never carries lineage events (R4, structural).
/// </summary>
public interface ISharedWorkingFolderService
{
    // ---- Lifecycle (folderId-keyed, AD5) ----
    Task<IReadOnlyList<SharedWorkingFolderSummaryDto>> ListAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderDetailDto> CreateAsync(
        Guid projectId,
        string name,
        Guid createdByUserId,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderDetailDto> RenameAsync(
        Guid projectId,
        Guid folderId,
        string newName,
        CancellationToken cancellationToken = default);

    Task RemoveAsync(
        Guid projectId,
        Guid folderId,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderReconcileResult> ReconcileAsync(
        Guid projectId,
        Guid folderId,
        CancellationToken cancellationToken = default);

    Task ReconcileAllAsync(CancellationToken cancellationToken = default);

    // ---- New-notebook / copy hook (§7.4) ----
    Task ApplyAllToNewNotebookAsync(
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default);

    // ---- Path-keyed content and mutation operations (§8.1) ----
    Task<SharedWorkingFolderMutationResult> UploadAsync(
        Guid projectId,
        string path,
        Stream content,
        string fileName,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderMutationResult> CreateFolderAsync(
        Guid projectId,
        string path,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderMutationResult> RenameEntryAsync(
        Guid projectId,
        string path,
        string newName,
        CancellationToken cancellationToken = default);

    Task<SharedWorkingFolderMutationResult> DeleteEntryAsync(
        Guid projectId,
        string path,
        CancellationToken cancellationToken = default);

    // ---- Read support for overlays (§8.2) ----
    Task<IReadOnlyList<SharedWorkingFolderSummaryDto>> GetActiveSharedFoldersAsync(
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SharedWorkingFolderLinkDto>> GetSharedRootsForNotebookAsync(
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default);
}
