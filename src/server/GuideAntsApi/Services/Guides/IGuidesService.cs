using GuideAntsApi.Models;
using GuideAntsApi.Models.Guides;

namespace GuideAntsApi.Services.Guides;

/// <summary>
/// Guide/assistant management. Every method takes <c>teamId</c> first:
/// null is the existing global path (global Admin only); a team id is the
/// team-private path (team Owner only). All methods are guarded by
/// EnsureGuideManageAccessAsync; non-members and cross-team rows surface as
/// null/false (404) or NotFoundException, never as a leak.
/// </summary>
public interface IGuidesService
{
    // Guides (TeamAssistant where Kind=Guide)
    Task<IEnumerable<GuideDto>> GetGuidesAsync(Guid? teamId = null, Guid? projectId = null);
    /// <summary>
    /// Project guide surface (FR-11): global guides plus the guides of the
    /// project's team, each tagged with OwnerTeamId. No management gate —
    /// callers enforce project access; the hidden-guide catalog filter is
    /// applied via projectId. projectId never implies global scope.
    /// </summary>
    Task<IEnumerable<ProjectGuideDto>> GetProjectGuidesAsync(Guid projectId, Guid? teamId);
    Task<IEnumerable<ProjectAssistantDto>> GetProjectAssistantsAsync(Guid projectId, Guid? teamId);
    Task<GuideDetailsDto?> GetGuideAsync(Guid? teamId, Guid guideId, Guid? projectId = null);
    Task<GuideDto> CreateGuideAsync(Guid? teamId, CreateGuideDto dto);
    Task<GuideDto> UpdateGuideAsync(Guid? teamId, Guid guideId, UpdateGuideDto dto);
    Task<bool> DeleteGuideAsync(Guid? teamId, Guid guideId);
    Task<GuideDto> DuplicateGuideAsync(Guid? teamId, Guid guideId);
    Task<byte[]?> GetGuideAvatarBytesAsync(Guid? teamId, Guid guideId);

    // Assistants (TeamAssistant where Kind=Assistant)
    Task<IEnumerable<AssistantDto>> GetAssistantsAsync(Guid? teamId = null);

    // Merged lists (R2): global (OwnerTeamId null) UNION team-owned, each row tagged OwnerTeamId.
    /// <summary>
    /// Merged guide list for the team surface: every global guide plus the team's own guides,
    /// each row tagged with OwnerTeamId so the client can distinguish them. Owner gate only
    /// (EnsureGuideManageAccessAsync); non-owners get 404 via NotFoundException.
    /// </summary>
    Task<IEnumerable<GuideDto>> GetMergedGuidesAsync(Guid teamId, Guid? projectId = null);

    /// <summary>
    /// Merged assistant list for the team surface: every global assistant plus the team's own
    /// assistants, each row tagged with OwnerTeamId. Owner gate only; non-owners get 404.
    /// </summary>
    Task<IEnumerable<AssistantDto>> GetMergedAssistantsAsync(Guid teamId);
    Task<AssistantDetailsDto?> GetAssistantAsync(Guid? teamId, Guid assistantId, Guid? projectId = null);
    Task<AssistantDto> CreateAssistantAsync(Guid? teamId, CreateAssistantDto dto);
    Task<AssistantDto> UpdateAssistantAsync(Guid? teamId, Guid assistantId, UpdateAssistantDto dto);
    Task<bool> DeleteAssistantAsync(Guid? teamId, Guid assistantId);
    Task<AssistantDto> DuplicateAssistantAsync(Guid? teamId, Guid assistantId);
    Task<byte[]?> GetAssistantAvatarBytesAsync(Guid? teamId, Guid assistantId);

    // OpenAPI Operations
    Task<OpenApiOperationDto?> GetOperationAsync(Guid? teamId, Guid operationId);
    Task<OpenApiOperationDto> UpdateOperationAsync(Guid? teamId, Guid operationId, UpdateOperationDto dto);
    Task<ToolDefinitionPreviewResultDto> PreviewToolDefinitionAsync(Guid? teamId, PreviewToolDefinitionDto dto);

    // Validation
    Task<GuideRuntimeValidationDto> ValidateRuntimeCompatibilityAsync(Guid? teamId, GuideRuntimeValidationRequest request);

    // Copy-on-edit (R3): the first SAVE of a global row from a team context creates a
    // team-owned copy with the same name; the global row is never written. One-way.
    /// <summary>
    /// Copies a global guide into the team (same name; collision -> InvalidOperationException
    /// "already exists in this scope" which surfaces as 409). Crew members are remapped:
    /// global crew copied recursively, team-owned crew reused, foreign-team crew skipped.
    /// </summary>
    Task<GuideDto> CopyGlobalGuideToTeamAsync(Guid teamId, Guid guideId);

    /// <summary>
    /// Copies a global assistant into the team (same name; collision -> 409 semantics).
    /// </summary>
    Task<AssistantDto> CopyGlobalAssistantToTeamAsync(Guid teamId, Guid assistantId);

    // Environment scopes (R4): one editor, team value or project override.
    /// <summary>
    /// Current environment variables for the guide at the requested scope:
    /// projectId null -> the team row; projectId set -> the project row.
    /// Team-Owner gate for team scope; project scope validates the project exists.
    /// </summary>
    Task<List<EnvironmentVariableDto>> GetGuideEnvironmentAsync(Guid teamId, Guid guideId, Guid? projectId);

    /// <summary>
    /// Writes the environment at the requested scope. projectId null -> team row
    /// (team-Owner gate). projectId set -> project row (exactly the project's own
    /// access - no team-Owner double gate). Definition saves never touch this.
    /// </summary>
    Task SaveGuideEnvironmentAsync(Guid teamId, Guid guideId, Guid? projectId, IReadOnlyCollection<EnvironmentVariableDto>? variables);

    /// <summary>Current environment variables for the assistant at the requested scope.</summary>
    Task<List<EnvironmentVariableDto>> GetAssistantEnvironmentAsync(Guid teamId, Guid assistantId, Guid? projectId);

    /// <summary>Writes the environment for the assistant at the requested scope.</summary>
    Task SaveAssistantEnvironmentAsync(Guid teamId, Guid assistantId, Guid? projectId, IReadOnlyCollection<EnvironmentVariableDto>? variables);
}
