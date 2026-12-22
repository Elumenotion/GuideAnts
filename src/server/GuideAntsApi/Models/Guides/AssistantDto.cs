namespace GuideAntsApi.Models.Guides;

// Summary view for assistant list
public record AssistantDto(
    Guid Id,
    string Name,
    string Description,
    string? AvatarUrl,
    string? ModelId,
    string? ModelName,
    int ToolCount,
    List<string> CrewNames,
    DateTime Created,
    DateTime? Updated
) {
    /// <summary>
    /// Owning scope tag: null = global assistant, otherwise the owning team.
    /// Set only by scope-aware list endpoints (merged lists); positional
    /// constructor callers leave it null exactly as before.
    /// </summary>
    public Guid? OwnerTeamId { get; init; }
};

// Full assistant details including all relations
public record AssistantDetailsDto(
    AssistantDto Assistant,
    string? Instructions,
    float? Temperature,
    double? TopP,
    string? ReasoningEffort,
    List<ToolAssignmentDto> Tools,
    List<ContextOptionDto> ContextOptions,
    List<CustomToolDto> CustomTools,
    List<FileDto> Files,
    List<ConversationStarterDto> ConversationStarters
) {
    public List<EnvironmentVariableDto>? EnvironmentVariables { get; init; }
    public List<EnvironmentVariableDto>? DefaultEnvironmentVariables { get; init; }
    public List<AssistantSkillDto>? Skills { get; init; }
    public int? MaxToolCallsPerTurn { get; init; }
}

// Create assistant request
public record CreateAssistantDto(
    string Name,
    string Description,
    string? Instructions,
    string? ModelId,
    float? Temperature,
    double? TopP,
    string? ReasoningEffort,
    string? SamplingParametersJson,
    byte[]? AvatarImageBytes,
    string? AvatarContentType,
    List<Guid>? ToolIds,
    List<CustomToolDto>? CustomTools,
    List<ContextOptionDto>? ContextOptions,
    List<FileUploadDto>? Files,
    List<string>? ConversationStarters
) {
    public Guid? ProjectId { get; init; }
    public List<EnvironmentVariableDto>? EnvironmentVariables { get; init; }
    public List<EnvironmentVariableDto>? DefaultEnvironmentVariables { get; init; }
    public List<AssistantSkillSaveDto>? Skills { get; init; }
    public int? MaxToolCallsPerTurn { get; init; }
}

// Update assistant request
public record UpdateAssistantDto(
    string Name,
    string Description,
    string? Instructions,
    string? ModelId,
    float? Temperature,
    double? TopP,
    string? ReasoningEffort,
    string? SamplingParametersJson,
    byte[]? AvatarImageBytes,
    string? AvatarContentType,
    List<Guid>? ToolIds,
    List<CustomToolDto>? CustomTools,
    List<ContextOptionDto>? ContextOptions,
    List<Guid>? FileIdsToKeep,  // IDs of existing files to keep (omitted files are deleted)
    List<FileUploadDto>? FilesToAdd,  // New files to upload
    List<string>? ConversationStarters
) {
    public Guid? ProjectId { get; init; }
    public List<EnvironmentVariableDto>? EnvironmentVariables { get; init; }
    public List<EnvironmentVariableDto>? DefaultEnvironmentVariables { get; init; }
    public List<AssistantSkillSaveDto>? Skills { get; init; }
    public int? MaxToolCallsPerTurn { get; init; }
}

/// <summary>Project guide-surface list entry for assistants; see ProjectGuideDto.</summary>
public record ProjectAssistantDto(
    Guid Id,
    string Name,
    string Description,
    string? AvatarUrl,
    string? ModelId,
    string? ModelName,
    int ToolCount,
    List<string> CrewNames,
    DateTime Created,
    DateTime? Updated,
    Guid? OwnerTeamId);
