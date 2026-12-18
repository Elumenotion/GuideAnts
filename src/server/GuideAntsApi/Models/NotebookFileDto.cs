namespace GuideAntsApi.Models;

public record NotebookFileDto(
    Guid Id,
    string FileName,
    string RelativePath,
    long FileSize,
    DateTime LastModifiedUtc,
    string FileHash,
    Guid? OriginContentFileVersionId,
    bool Index,
    bool IsIndexed,
    bool IsLinked = false,
    bool IsShared = false,
    Guid? SharedFolderId = null
);

public record NotebookFolderTreeDto(
    string Name,
    string RelativePath,
    List<NotebookFolderTreeDto> SubFolders,
    List<NotebookFileDto> Files,
    bool IsShared = false,
    Guid? SharedFolderId = null
);

public record HostMountListingFolderDto(
    string Name,
    string RelativePath);

public record HostMountListingFileDto(
    Guid Id,
    string FileName,
    string RelativePath,
    long FileSize,
    DateTime LastModifiedUtc,
    string FileHash,
    bool IsLinked = true);

public record HostMountListingDto(
    string Path,
    List<HostMountListingFolderDto> Folders,
    List<HostMountListingFileDto> Files,
    bool Truncated);

public record RenameItemDto(string SourcePath, string NewName);
public record MoveItemDto(string SourcePath, string? DestinationPath);
public record CopyItemDto(string SourcePath, string? DestinationPath);

public record ClipboardItemDto(string SourcePath, string Domain, string? DestinationPath);
public record NotebookCreateFolderDto(string Path);
