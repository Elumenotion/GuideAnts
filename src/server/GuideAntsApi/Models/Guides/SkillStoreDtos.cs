namespace GuideAntsApi.Models.Guides;

/// <summary>Catalog list row.</summary>
public record SkillCatalogEntryDto(
    Guid Id,
    string Name,
    string Description,
    int CurrentVersion,
    int FileCount,
    DateTime Updated);

public record SkillCatalogFileDto(
    string RelativePath,
    string? ContentType,
    int SizeBytes);

public record SkillCatalogDetailDto(
    Guid Id,
    string Name,
    string Description,
    int CurrentVersion,
    string ContentHash,
    List<string> RequiresToolsets,
    List<string> RequiresTools,
    List<string> FallbackForToolsets,
    List<string> FallbackForTools,
    List<string> Platforms,
    List<SkillCatalogFileDto> Files,
    List<int> Versions,
    DateTime Updated);

public record SkillPublishRequest(Guid AssistantId, string SkillName);

public record SkillPublishResultDto(Guid SkillId, string Name, int Version, bool CreatedNewSkill);

public record SkillInstallRequest(string SkillName, int? Version, bool Overwrite);

public record SkillUpdateFromStoreRequest(int? Version);

public record SkillCatalogPackageFileDto(
    string RelativePath,
    string? ContentType,
    string ContentBase64);

/// <summary>Whole snapshot in one response so the builder can stage an install without
/// one request per file.</summary>
public record SkillCatalogPackageDto(
    string Name,
    int Version,
    List<SkillCatalogPackageFileDto> Files);

/// <summary>One guide updated by a push from the global surface. <c>FromVersion</c> is the pin
/// the guide held before the push (null when the copy was local / forked).
/// <c>Error</c> is set only when this guide's update failed; other guides are unaffected.</summary>
public record SkillPushGuideResultDto(
    Guid AssistantId,
    string GuideName,
    int? FromVersion,
    int ToVersion,
    bool OverwroteLocalEdits,
    string? Error = null);

/// <summary>
/// Result of pushing a catalog skill to the guides that already have it.
/// <c>SkippedGuidesWithoutSkill</c> counts the guides that do not have the skill: they are left
/// alone and nothing is installed into them.
/// </summary>
public record SkillPushToGuidesResultDto(
    string Name,
    int Version,
    List<SkillPushGuideResultDto> Updated,
    int SkippedGuidesWithoutSkill);

/// <summary>One notebook whose materialized skill payload was refreshed.</summary>
public record SkillPushNotebookResultDto(
    Guid NotebookId,
    string Title,
    int FilesWritten,
    int FilesRemoved);

/// <summary>Result of pushing a skill's scripts/assets into the notebooks that use it.</summary>
public record SkillPushToNotebooksResultDto(
    string Name,
    List<SkillPushNotebookResultDto> Notebooks);

/// <summary>Combined push: guides first, then the notebooks of those guides.</summary>
public record SkillPushEverywhereResultDto(
    SkillPushToGuidesResultDto Guides,
    SkillPushToNotebooksResultDto Notebooks);

/// <summary>
/// Result of re-materializing a guide's own Notebook Files (FolderKind "CodeInterpreter") into the
/// notebooks bound to it. Same per-notebook shape as the skill push result.
/// </summary>
public record NotebookFilesSyncResultDto(
    string Name,
    List<NotebookFilesSyncNotebookDto> Notebooks);

public record NotebookFilesSyncNotebookDto(
    Guid NotebookId,
    string Title,
    int FilesWritten,
    int FilesRemoved);
