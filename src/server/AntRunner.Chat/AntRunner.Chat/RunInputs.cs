using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;

namespace AntRunner.Chat;

/// <summary>
/// Immutable per-execution inputs for a run. Built once in the ThreadRun facade for the
/// ExecuteAsync path; passed read-only to the extracted types.
/// </summary>
internal sealed record RunInputs(
    ChatRunOptions Options,
    AssistantDefinition AssistantDef,
    IChatCompletionClientFactory ClientFactory,
    IChatCompletionClient Client,
    HttpClient? HttpClient,
    InvocationContext InvocationContext,
    string? ReasoningEffort,
    IReadOnlyDictionary<string, double>? SamplingParameters,
    MessageAddedEventHandler? OnMessage,
    StreamingMessageProgressEventHandler? OnStream,
    ExternalToolCallEventHandler? OnExternalToolCall,
    bool ResumeWithoutNewUserMessage);
