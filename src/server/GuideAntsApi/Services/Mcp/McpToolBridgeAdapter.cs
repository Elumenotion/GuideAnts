using System.Text.Json;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Functions;

namespace GuideAntsApi.Services.Mcp;

/// <summary>
/// Instance-facing IMcpToolBridge over the public static McpToolExecutionBridge.
/// Required because McpToolExecutionBridge is a public static class and cannot host
/// instance methods or be registered as an instance (refactor plan v2, §4.10).
/// The IMcpToolExecutor DI resolution inside the bridge's statics is not touched.
/// </summary>
public sealed class McpToolBridgeAdapter : IMcpToolBridge
{
    public Task<string> ExecuteMcpApiTool(
        string assistantName,
        string operationId,
        string mcpServerUrl,
        string toolPath,
        JsonElement methodSchema,
        Dictionary<string, object>? arguments,
        InvocationContext? context,
        CancellationToken cancellationToken) =>
        McpToolExecutionBridge.ExecuteMcpApiTool(
            assistantName, operationId, mcpServerUrl, toolPath, methodSchema,
            arguments, context, cancellationToken);

    public Task<string> ExecuteMcpSandboxTool(
        string assistantName,
        string operationId,
        string mcpServerUrl,
        string toolPath,
        JsonElement methodSchema,
        Dictionary<string, object>? arguments,
        InvocationContext? context,
        CancellationToken cancellationToken) =>
        McpToolExecutionBridge.ExecuteMcpSandboxTool(
            assistantName, operationId, mcpServerUrl, toolPath, methodSchema,
            arguments, context, cancellationToken);
}
