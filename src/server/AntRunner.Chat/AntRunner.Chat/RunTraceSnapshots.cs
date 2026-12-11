using AntRunner.Chat.Abstractions;

namespace AntRunner.Chat;

/// <summary>
/// Builds the immutable trace snapshots (messages / tool calls) captured for diagnostics.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class RunTraceSnapshots
{
    internal static IReadOnlyList<ThreadRunTraceMessageSnapshot> BuildMessageSnapshots(IEnumerable<ChatMessage> messages)
    {
        var list = new List<ThreadRunTraceMessageSnapshot>();
        foreach (var message in messages)
        {
            string? toolCallsJson = null;
            if (message.ToolCalls is { Count: > 0 })
            {
                toolCallsJson = JsonSerializer.Serialize(message.ToolCalls);
            }

            list.Add(new ThreadRunTraceMessageSnapshot(
                message.Role.ToString().ToLowerInvariant(),
                message.GetText(),
                message.ToolCallId,
                message.FunctionName,
                toolCallsJson));
        }

        return list;
    }

    internal static ThreadRunTraceMessageSnapshot BuildMessageSnapshot(ChatMessage message, string? toolCallsJson = null) =>
        new(
            message.Role.ToString().ToLowerInvariant(),
            message.GetText(),
            message.ToolCallId,
            message.FunctionName,
            toolCallsJson);

    internal static IReadOnlyList<ThreadRunTraceToolCallSnapshot> BuildToolCallSnapshots(IEnumerable<ChatToolCall> toolCalls)
    {
        var list = new List<ThreadRunTraceToolCallSnapshot>();
        foreach (var toolCall in toolCalls)
        {
            if (!toolCall.IsFunction)
            {
                continue;
            }

            list.Add(new ThreadRunTraceToolCallSnapshot(
                toolCall.Id,
                toolCall.Function.Name,
                toolCall.Function.Arguments.ToString()));
        }

        return list;
    }
}
