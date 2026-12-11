using System.Text;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Builds and terminalizes <see cref="ChatRunOutput"/> results for a run.
/// Extracted from ThreadRun (refactor plan v2, step 1). All logging uses the
/// ThreadRun diagnostics category (see constraint 1 of the plan).
/// </summary>
internal static class ChatRunResultFactory
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    /// <summary>
    /// Normalizes assistant-generated text emitted by the LLM stream.
    /// Currently replaces Unicode em-dash (\u2014) with ASCII hyphen-minus ('-').
    /// Applied only to assistant text at the LLM boundary (streaming deltas and final assistant message).
    /// </summary>
    internal static string NormalizeAssistantText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        return text.Replace("\u2014", "\u2013");
    }

    /// <summary>
    /// Formats new and modified file paths as a console-style code block for improved LLM attention.
    /// </summary>
    internal static string FormatFileChangesConsole(List<string> newFiles, List<string> modifiedFiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("```console");
        if (newFiles.Count > 0)
        {
            sb.AppendLine("# New Files");
            foreach (var p in newFiles)
            {
                sb.AppendLine(p);
            }
        }
        if (modifiedFiles.Count > 0)
        {
            if (newFiles.Count > 0) sb.AppendLine();
            sb.AppendLine("# Modified Files");
            foreach (var p in modifiedFiles)
            {
                sb.AppendLine(p);
            }
        }
        sb.Append("```");
        return sb.ToString();
    }

    internal static void ApplyAccumulatedFileChanges(
        ChatRunOutput? runResults,
        IReadOnlyCollection<string> accumulatedNewFiles,
        IReadOnlyCollection<string> accumulatedModifiedFiles)
    {
        if (runResults == null)
        {
            return;
        }

        if (accumulatedNewFiles.Count > 0)
        {
            runResults.NewFiles = [.. accumulatedNewFiles];
        }

        if (accumulatedModifiedFiles.Count > 0)
        {
            runResults.ModifiedFiles = [.. accumulatedModifiedFiles];
        }
    }

    internal static ChatRunOutput? BuildRunResults(List<ChatMessage> messages, ChatCompletionResponse response)
    {
        ChatRunOutput? runResults = new() { Messages = messages };

        var last = messages.Last();
        var lastText = last.GetText();
        if (last.Role == ChatRole.Assistant)
        {
            lastText = NormalizeAssistantText(lastText);
        }
        runResults.LastMessage = lastText;

        var choice = response.FirstChoice;
        runResults.Status = choice?.FinishReason ?? "unknown";

        foreach (var message in messages)
        {
            if (message.Role == ChatRole.System || message.Role == ChatRole.Developer) continue;

            string messageText = message.GetText();

            if (message.Role == ChatRole.User)
            {
                runResults.ConversationMessages.Add(new() { Message = messageText, MessageType = ThreadConversationMessageType.User });
            }
            else if (message.Role == ChatRole.Assistant)
            {
                var normalizedAssistant = NormalizeAssistantText(messageText);
                runResults.ConversationMessages.Add(new() { Message = normalizedAssistant, MessageType = ThreadConversationMessageType.Assistant });
            }
            else if (message.Role == ChatRole.Tool)
            {
                runResults.ConversationMessages.Add(new() { Message = messageText, MessageType = ThreadConversationMessageType.Tool });
            }
        }

        if (response.Usage != null)
        {
            runResults.Usage = new()
            {
                CompletionTokens = response.Usage.CompletionTokens,
                PromptTokens = response.Usage.PromptTokens ?? 0,
                CachedPromptTokens = response.Usage.PromptTokensDetails?.CachedTokens ?? 0,
                TotalTokens = response.Usage.TotalTokens ?? 0
            };
        }

        return runResults;
    }

    internal static void IncorporateCancelledStreamResponse(
        List<ChatMessage> messages,
        ref UsageResponse? accumulatedUsage,
        ChatCompletionResponse partialResponse)
    {
        var partialMessage = partialResponse.FirstChoice?.Message;
        if (partialMessage != null && !ReferenceEquals(messages.LastOrDefault(), partialMessage))
        {
            messages.Add(partialMessage);
        }

        if (partialResponse.Usage != null)
        {
            accumulatedUsage = RoundUsageAccumulator.MergeRoundUsage(accumulatedUsage, partialResponse.Usage, roundPromptChars: 0); // request messages for the partial round are not in scope
        }
    }

    internal static ChatRunCancelledException CreateCancelledException(
        List<ChatMessage> messages,
        ChatRunOutput? runResults,
        UsageResponse? accumulatedUsage,
        HashSet<string> accumulatedNewFiles,
        HashSet<string> accumulatedModifiedFiles)
    {
        return new ChatRunCancelledException(
            CreateTerminatedException(
                messages,
                runResults,
                accumulatedUsage,
                accumulatedNewFiles,
                accumulatedModifiedFiles,
                "cancelled"));
    }

    internal static ChatRunOutput CreateTerminatedException(
        List<ChatMessage> messages,
        ChatRunOutput? runResults,
        UsageResponse? accumulatedUsage,
        HashSet<string> accumulatedNewFiles,
        HashSet<string> accumulatedModifiedFiles,
        string status)
    {
        var lastAssistantText = messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.GetText() ?? string.Empty;
        var partial = runResults ?? new ChatRunOutput
        {
            Messages = messages,
            LastMessage = lastAssistantText
        };
        partial.Messages = messages;
        partial.Status = status;
        if (!string.IsNullOrEmpty(lastAssistantText))
        {
            partial.LastMessage = lastAssistantText;
        }

        if (accumulatedUsage != null)
        {
            partial.Usage = accumulatedUsage;
        }

        ApplyAccumulatedFileChanges(partial, accumulatedNewFiles, accumulatedModifiedFiles);
        return partial;
    }
}
