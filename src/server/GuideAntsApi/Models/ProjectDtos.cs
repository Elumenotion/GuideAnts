using System.ComponentModel.DataAnnotations;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Models;

public record CreateProjectDto(
    [Required] string Title,
    string? Description,
    Guid? TeamId = null
);

public record UpdateProjectDto(
    [Required] string Title,
    string? Description
);

public record ProjectDto(
    Guid Id,
    string Title,
    string Description,
    DateTime Created,
    Guid? HomePageContentFileId,
    bool CanCreateContent,
    Guid? TeamId = null,
    string? TeamName = null,
    ProjectRole? UserRole = null,
    IReadOnlyDictionary<Guid, ProjectRole>? UserRoles = null,
    IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? Members = null
);

public record ProjectDetailsDto(
    Guid Id,
    string Title,
    string Description,
    DateTime Created,
    Guid? HomePageContentFileId,
    IEnumerable<NotebookDto> Notebooks,
    IEnumerable<ContentFileDto> ContentFiles,
    IEnumerable<LinkDto> Links,
    IEnumerable<SemiStructuredProjectDataDto> SemiStructuredDatas,
    bool CanCreateContent,
    Guid? TeamId = null,
    string? TeamName = null,
    ProjectRole? UserRole = null,
    IReadOnlyDictionary<Guid, ProjectRole>? UserRoles = null,
    IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? Members = null
);

/// <summary>
/// Read-only member directory entry for the project sidebar's Project
/// Members section. Populated only for callers with project access.
/// (Named distinctly from the staffing service's ProjectMemberDto.)
/// </summary>
public record ProjectMemberDirectoryDto(
    Guid UserId,
    string Name,
    string Email,
    ProjectRole Role
);

public record NotebookDto(
    Guid Id,
    string Title,
    string? Description,
    Guid GuideId, // Either GuideId or resolved from NotebookTemplateId
    Guid? HomePageFileId,
    DateTime LastActivity
);

public record ContentFileDto(
    Guid Id,
    string FileName,
    string Path
);

public record LinkDto(
    Guid Id,
    string Url
);

public record SemiStructuredProjectDataDto(
    Guid Id,
    string Placeholder
);

public record CopyNotebookDto(string Title, Guid SourceNotebookId, Guid? SourceConversationMessageId); 