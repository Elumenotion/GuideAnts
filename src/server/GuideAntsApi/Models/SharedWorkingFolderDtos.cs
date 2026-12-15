using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Models;

/// <summary>
/// Shared working folder DTOs (plan §8.1). No server paths or FolderKey ever appear here (R13).
/// </summary>
public sealed record SharedWorkingFolderSummaryDto(
    Guid FolderId,
    string Name,
    SharedWorkingFolderStatus Status,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ErrorMessage,
    // Link health across the project's notebooks, folded into one value so the
    // client badge mapper (E2) can derive 'Shared' vs 'Link error' without a
    // second detail round-trip. Null when the folder has no non-Unlinked links.
    SharedWorkingFolderLinkStatus? LinkHealth = null);

public sealed record SharedWorkingFolderDetailDto(
    Guid FolderId,
    string Name,
    SharedWorkingFolderStatus Status,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ErrorMessage,
    IReadOnlyList<SharedWorkingFolderLinkDto> Links);

public sealed record SharedWorkingFolderLinkDto(
    Guid NotebookId,
    string LinkRelativePath,
    SharedWorkingFolderLinkStatus Status,
    DateTime? LastLinkedUtc,
    DateTime? LastCheckedUtc,
    string? ErrorMessage);

public sealed record CreateSharedWorkingFolderRequest(string Name);

public sealed record RenameSharedWorkingFolderRequest(string NewName);

public sealed record SharedWorkingFolderReconcileNotebookResult(
    Guid NotebookId,
    SharedWorkingFolderLinkStatus Status,
    string? ErrorMessage);

public sealed record SharedWorkingFolderReconcileResult(
    Guid FolderId,
    int LinkedCount,
    int TotalCount,
    IReadOnlyList<SharedWorkingFolderReconcileNotebookResult> PerNotebook);

public sealed record SharedWorkingFolderMutationResult(bool Success, string? Error);

public sealed class CreateSharedWorkingFolderFolderRequest
{
    /// <summary>Leaf-relative path (posix separators) of the folder to create inside the named shared root.</summary>
    public string Path { get; set; } = string.Empty;
}

public sealed class RenameSharedWorkingFolderEntryRequest
{
    public string Path { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
}

public sealed class DeleteSharedWorkingFolderEntryRequest
{
    public string Path { get; set; } = string.Empty;
}
