using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Coordinates the per-turn tool-call limit: evaluates batch sizes against the budget,
/// injects the limit tool results / system nudge, and handles tier-3 force-complete
/// (including the tier-4 summarize attempt).
/// Extracted from ThreadRun (refactor plan v2, step 2). HandleLimitHitAsync RETURNS the
/// next state and outcomes instead of writing loop state: the loop keeps ownership of
/// ContinueChat and Tier3ForceCompleted. ToolLimitState message wording is frozen
/// (NoiseFilter derives its scaffolding markers from it).
/// </summary>
internal sealed class ToolLimitCoordinator
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    private readonly IChatCompletionClient _api;
    private readonly ChatRunOptions _options;

    internal ToolLimitCoordinator(IChatCompletionClient api, ChatRunOptions options)
    {
        _api = api;
        _options = options;
    }

    /// <summary>
    /// True when the exception chain contains a fatal chat-run exception (nested inference
    /// timeout must terminate the parent conversation).
    /// </summary>
    internal static bool IsFatalChatRunException(Exception exception)
    {
        if (exception is IChatRunFatalException)
        {
            return true;
        }

        if (exception is AggregateException aggregate
            && aggregate.InnerExceptions.Any(IsFatalChatRunException))
        {
            return true;
        }

        return exception.InnerException != null
            && IsFatalChatRunException(exception.InnerException);
    }

    internal static Task InjectLimitToolResultsAsync(
        IReadOnlyList<ChatToolCall> toolCalls,
        List<ChatMessage> messages,
        ToolLimitState limitState,
        int pendingCalls,
        MessageAddedEventHandler? messageAdded)
    {
        var limitMessage = limitState.BuildLimitToolResultMessage(pendingCalls);
        foreach (var toolCall in toolCalls)
        {
            if (!toolCall.IsFunction)
            {
                continue;
            }

            messages.Add(new ChatMessage(toolCall.Id, toolCall.Function.Name, [new ChatContent(limitMessage)]));
            messageAdded?.Invoke(null, new MessageAddedEventArgs(
                messages.Last().Role.ToString(),
                messages.Last().GetText(),
                toolCall.Id,
                toolCall.Function.Name,
                toolCall.Function.Arguments.ToString()));
        }

        return Task.CompletedTask;
    }

    internal static void EnsureLimitReachedSystemNudge(
        List<ChatMessage> messages,
        ToolLimitState limitState,
        MessageAddedEventHandler? messageAdded)
    {
        var nudge = limitState.BuildSystemNudgeMessage(ToolLimitHitKind.ToolCalls);

        if (messages.Any(m =>
                m.Role == ChatRole.System &&
                m.GetText().Contains("was reached for this turn", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        messages.Add(new ChatMessage(ChatRole.System, nudge));
        messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.System.ToString(), nudge));
    }

    internal static void EnsureRuntimeToolLimitOverrideMessage(
        List<ChatMessage> messages,
        ToolLimitState limitState,
        MessageAddedEventHandler? messageAdded)
    {
        var overrideText = limitState.BuildRuntimeOverrideSystemMessage();

        if (messages.Any(m =>
                m.Role == ChatRole.System &&
                m.GetText().Contains(ToolLimitState.RuntimeOverrideMarker, StringComparison.Ordinal)))
        {
            return;
        }

        messages.Add(new ChatMessage(ChatRole.System, overrideText));
        messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.System.ToString(), overrideText));
    }

    internal static void ForceCompleteOnToolLimit(
        List<ChatMessage> messages,
        MessageAddedEventHandler? messageAdded)
    {
        var forceMessage = ToolLimitState.BuildForceCompleteAssistantMessage(ToolLimitHitKind.ToolCalls);
        messages.Add(new ChatMessage(ChatRole.Assistant, forceMessage));
        messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.Assistant.ToString(), forceMessage));
    }

    internal static List<ChatMessage> BuildCompactedHistoryForLimitSummary(IReadOnlyList<ChatMessage> messages)
    {
        var compacted = new List<ChatMessage>();
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Tool)
            {
                continue;
            }

            if (message.Role == ChatRole.Assistant && message.ToolCalls is { Count: > 0 })
            {
                continue;
            }

            compacted.Add(message);
        }

        return compacted;
    }

    private async Task<string?> TryTier4SummarizeAsync(
        List<ChatMessage> messages,
        string? reasoningEffort,
        IReadOnlyDictionary<string, double>? samplingParameters,
        CancellationToken token)
    {
        var compacted = BuildCompactedHistoryForLimitSummary(messages);
        compacted.Add(new ChatMessage(
            ChatRole.User,
            "Summarize what you gathered for the user in a concise response. Do not request additional tools."));

        var request = new ChatCompletionRequest(
            compacted,
            tools: null,
            model: _options.DeploymentId,
            reasoningEffort: reasoningEffort,
            samplingParameters: samplingParameters);

        try
        {
            var response = await _api.GetCompletionAsync(request, token);
            var text = response.FirstChoice?.Message.GetText();
            return string.IsNullOrWhiteSpace(text) ? null : ChatRunResultFactory.NormalizeAssistantText(text);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Handles a limit hit on a batch: injects limit tool results, then escalates per phase.
    /// Returns the resulting state and what the loop should do (force-complete or terminate).
    /// The caller owns ctx.ToolLimitState assignment.
    /// </summary>
    internal async Task<(ToolLimitState NextState, bool ForceCompleted, bool Summarized)> HandleLimitHitAsync(
        ToolLimitState limitState,
        IReadOnlyList<ChatToolCall> toolCalls,
        List<ChatMessage> messages,
        int batchToolCount,
        bool escalateToTier3,
        string? reasoningEffort,
        IReadOnlyDictionary<string, double>? samplingParameters,
        MessageAddedEventHandler? messageAdded,
        CancellationToken token)
    {
        await InjectLimitToolResultsAsync(toolCalls, messages, limitState, batchToolCount, messageAdded);

        if (limitState.Phase == LimitEscalationPhase.None)
        {
            var next = limitState.AddToolCalls(batchToolCount) with
            {
                Phase = LimitEscalationPhase.SoftBlocked,
                LastHitKind = ToolLimitHitKind.ToolCalls
            };
            EnsureLimitReachedSystemNudge(messages, limitState, messageAdded);
            return (next, ForceCompleted: false, Summarized: false);
        }
        else if (escalateToTier3)
        {
            var summarized = await TryTier4SummarizeAsync(
                messages,
                reasoningEffort,
                samplingParameters,
                token);
            if (!string.IsNullOrWhiteSpace(summarized))
            {
                messages.Add(new ChatMessage(ChatRole.Assistant, summarized));
                messageAdded?.Invoke(null, new MessageAddedEventArgs(
                    ChatRole.Assistant.ToString(),
                    summarized));
            }
            else
            {
                ForceCompleteOnToolLimit(messages, messageAdded);
            }

            var forced = limitState.AddToolCalls(batchToolCount) with
            {
                Phase = LimitEscalationPhase.ForceCompleted,
                LastHitKind = ToolLimitHitKind.ToolCalls
            };
            return (forced, ForceCompleted: true, Summarized: !string.IsNullOrWhiteSpace(summarized));
        }
        else
        {
            return (limitState.AddToolCalls(batchToolCount), ForceCompleted: false, Summarized: false);
        }
    }
}
