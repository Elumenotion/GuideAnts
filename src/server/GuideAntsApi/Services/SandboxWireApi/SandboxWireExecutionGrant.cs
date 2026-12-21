namespace GuideAntsApi.Services.SandboxWireApi;

/// <summary>
/// Which target a sandbox wire execution reaches: a crew assistant through the
/// sandbox wire assistant endpoints, or the project's published wire API.
/// </summary>
public static class SandboxWireTargetMode
{
    public const string Assistant = "assistant";
    public const string ProjectApi = "projectApi";

    /// <summary>Legacy tokens and configs without an explicit mode target a crew assistant.</summary>
    public static string Normalize(string? mode) =>
        string.Equals(mode, ProjectApi, StringComparison.OrdinalIgnoreCase) ? ProjectApi : Assistant;
}

public sealed record SandboxWireExecutionGrant(
    Guid ExecutionId,
    Guid ProjectId,
    Guid NotebookId,
    Guid OwnerAssistantId,
    Guid TargetAssistantId,
    string TargetAssistantName,
    IReadOnlyList<string> AllowedEndpoints,
    Guid? AttributionConversationId,
    IReadOnlyList<Guid> AncestorAssistantIds,
    TimeSpan Lifetime,
    decimal? DailyLimitUsd = null,
    decimal? MonthlyLimitUsd = null,
    string TargetMode = SandboxWireTargetMode.Assistant,
    Guid TeamId = default);
