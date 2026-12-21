using GuideAntsApi.Models.Guides;

namespace GuideAntsApi.Services.Guides;

/// <summary>
/// Guide/assistant management. Every method takes <paramref name="teamId"/> first:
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
}
