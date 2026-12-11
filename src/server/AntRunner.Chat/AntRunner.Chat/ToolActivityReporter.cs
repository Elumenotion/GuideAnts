using AntRunner.ToolCalling;

namespace AntRunner.Chat;

/// <summary>
/// Reports tool activity to the parent conversation stream. Swallow-everything semantics:
/// activity metadata must never affect tool execution.
/// Extracted from ThreadRun (refactor plan v2, step 1).
/// </summary>
internal static class ToolActivityReporter
{
    internal static void TryReport(InvocationContext? context, string toolName, string toolCallId)
    {
        try
        {
            context?.ToolActivitySink?.Invoke(new ToolActivityUpdate(
                NormalizeToolActivityName(toolName),
                "running",
                toolCallId,
                context.CurrentInvocationId,
                context.InvocationDepth,
                "tool_call",
                DateTime.UtcNow));
        }
        catch
        {
            // Activity metadata must not affect tool execution.
        }
    }

    private static string NormalizeToolActivityName(string toolName)
    {
        return string.Equals(toolName, "GetContentFromUrl", StringComparison.OrdinalIgnoreCase)
            ? "ReadWeb"
            : toolName;
    }
}
