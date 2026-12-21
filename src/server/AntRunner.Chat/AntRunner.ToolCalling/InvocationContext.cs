using GuideAntsApi.DataModel;

namespace AntRunner.ToolCalling;

public sealed record InvocationContext(
    Guid ProjectId,
    Guid NotebookId,
    Guid ConversationId,
    string? OAuthUserAccessToken = null,
    IReadOnlyDictionary<string, string>? ExternalAuthTokens = null)
{
    /// <summary>
    /// Unique 10-character nano-id assigned for each published-notebook invocation.
    /// For private notebooks it may be null.
    /// </summary>
    public string? RunId { get; set; }

    /// <summary>
    /// The current turn index in the parent conversation.
    /// Set when invocations are triggered from ConversationService.
    /// </summary>
    public int TurnIndex { get; set; }

    /// <summary>
    /// Execution generation that is allowed to publish side effects for the parent turn.
    /// Tool implementations can use this to reject late results after hard Stop fencing.
    /// </summary>
    public Guid? ExecutionId { get; set; }

    /// <summary>
    /// The AgentInvocation ID if running within an agent invocation context.
    /// Null for top-level conversation runs. Set for Agent.Invoke calls.
    /// </summary>
    public Guid? CurrentInvocationId { get; set; }

    /// <summary>
    /// The notebook conversation message used to attribute top-level tool/service usage.
    /// Null for usage recorded inside agent invocations.
    /// </summary>
    public Guid? NotebookConversationMessageId { get; set; }

    /// <summary>
    /// Returns the conversation message attribution only when this context is not
    /// already attributed to an agent invocation.
    /// </summary>
    public Guid? NotebookConversationMessageIdForUsage =>
        CurrentInvocationId.HasValue ? null : NotebookConversationMessageId;

    /// <summary>
    /// Depth in the invocation hierarchy. 0 = called from main conversation.
    /// </summary>
    public int InvocationDepth { get; set; } = 0;

    /// <summary>
    /// The tool call ID that triggered this invocation (for correlation).
    /// </summary>
    public string? TriggeringToolCallId { get; set; }

    /// <summary>
    /// The assistant/guide that is executing this context.
    /// Used for usage attribution.
    /// </summary>
    public Guid? AssistantId { get; set; }

    /// <summary>
    /// Team that owns the project this run belongs to (resolved from the
    /// project's TeamId). Required on project paths: ChatRunner/ThreadRun fail
    /// closed when a project-path run has no team. Null / Guid.Empty resolves
    /// global only.
    /// </summary>
    public Guid? TeamId { get; set; }

    /// <summary>
    /// Optional per-run sandbox wire overrides (e.g. scheduled job target assistant and limits).
    /// </summary>
    public SandboxWireProvisionOverrides? SandboxWireOverrides { get; set; }

    /// <summary>
    /// Optional live activity sink used by the parent conversation stream to expose
    /// current tool/invocation progress without changing persisted messages or usage.
    /// </summary>
    public Action<ToolActivityUpdate>? ToolActivitySink { get; set; }

    /// <summary>
    /// Per-turn tool call budget and escalation phase for this ThreadRun scope.
    /// Inherited by nested Agent.Invoke and evaluator reopen (not reset).
    /// </summary>
    public ToolLimitState? ToolLimitState { get; set; }

    public bool IsPublished { get; init; } = CheckIsPublished(NotebookId);

    private static bool CheckIsPublished(Guid notebookId)
    {
        try
        {
            using var context = ApplicationDbContext.Factory();
            return context.PublishedGuides
                .Any(pg => pg.NotebookId == notebookId && pg.Active);
        }
        catch
        {
            return false;
        }
    }
}

public sealed record SandboxWireProvisionOverrides(
    Guid? TargetAssistantId,
    decimal? DailyLimitUsd,
    decimal? MonthlyLimitUsd,
    bool ForceEnabled);

public sealed record ToolActivityUpdate(
    string Name,
    string Status,
    string? ToolCallId,
    Guid? InvocationId,
    int InvocationDepth,
    string Source,
    DateTime Timestamp);
