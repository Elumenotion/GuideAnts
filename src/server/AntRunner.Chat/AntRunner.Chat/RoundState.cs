using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;

namespace AntRunner.Chat;

/// <summary>
/// Loop control + accumulation. Private to the round loop in ThreadRun. NOT shared with
/// the extracted types: they take explicit parameters instead (refactor plan v2, §3).
/// </summary>
internal sealed class RoundState
{
    internal int RoundIndex;
    internal bool ContinueChat;
    internal bool Tier3ForceCompleted;
    internal int EvaluatorTurnCounter;
    internal ChatChoice? Choice;
    internal ChatRunOutput? RunResults;
    internal UsageResponse? AccumulatedUsage;
    internal readonly HashSet<string> AccumulatedNewFiles = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> AccumulatedModifiedFiles = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The narrow scope shared by BOTH public entry paths (ExecuteAsync and DoToolCalls).
/// The only object the facade constructs. DoToolCalls consumes none of the round state.
/// </summary>
internal sealed record ToolCallScope(
    AssistantDefinition AssistantDef,
    List<ChatMessage> Messages,
    MessageAddedEventHandler? MessageAdded,
    InvocationContext Context,
    IReadOnlyDictionary<string, string>? ExternalAuthTokens,
    string? OAuthUserAccessToken,
    HttpClient? HttpClient);
