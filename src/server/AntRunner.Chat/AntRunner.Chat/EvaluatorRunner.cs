using System.Text;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;

namespace AntRunner.Chat;

/// <summary>
/// Builds the evaluator prompt and evaluates a completed run. Recursion control: the injected
/// engine delegate is bound to the engine entry (RunCoreAsync), never to the public facade,
/// so there is no facade → engine → runner → facade cycle. The turn counter stays loop-owned.
/// Extracted from ThreadRun (refactor plan v2, step 2).
/// </summary>
internal sealed class EvaluatorRunner
{
    private readonly Func<ChatRunOptions, Task<ChatRunOutput?>> _runEngine;

    internal EvaluatorRunner(Func<ChatRunOptions, Task<ChatRunOutput?>> runEngine)
    {
        _runEngine = runEngine;
    }

    /// <summary>
    /// Builds the conversation portion of an evaluator request without the terminal assistant
    /// response. This is structural so an empty response, or response text repeated earlier in
    /// the conversation, cannot make string replacement ambiguous.
    /// </summary>
    internal static string BuildEvaluatorDialog(ChatRunOutput runResults)
    {
        if (runResults.ConversationMessages.Count == 0 ||
            runResults.ConversationMessages[^1].MessageType != ThreadConversationMessageType.Assistant)
        {
            throw new InvalidOperationException(
                "Evaluator input requires a terminal assistant conversation message.");
        }

        var sb = new StringBuilder();
        string? lastMessageType = null;
        foreach (var message in runResults.ConversationMessages.Take(runResults.ConversationMessages.Count - 1))
        {
            var messageType = message.MessageType.ToString();
            sb.Append(lastMessageType == messageType ? "\n" : $"\n{messageType}: ");
            sb.Append(message.Message);
            sb.Append('\n');
            lastMessageType = messageType;
        }

        return sb.ToString();
    }

    internal bool TryBuildPrompt(ChatRunOutput runResults, out string instructions)
    {
        var evaluatedPrompt = BuildEvaluatorDialog(runResults)
            .Replace("User:", "MessageFromUser:")
            .Replace("Assistant:", "MessageFromLLM:");

        instructions = $"[Input conversation]\n---\n{evaluatedPrompt}\n---\n[Assistant response for evaluation]\n---\n{runResults.LastMessage}";
        return true;
    }

    internal async Task<string?> EvaluateOnceAsync(
        ChatRunOptions evaluatorOptions,
        HttpClient? httpClient,
        InvocationContext ctx,
        CancellationToken token)
    {
        return (await _runEngine(evaluatorOptions))?.LastMessage ?? string.Empty;
    }
}
