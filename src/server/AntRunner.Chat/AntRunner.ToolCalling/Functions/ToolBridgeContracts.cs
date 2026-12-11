using System.Text.Json;
using System.Threading;
using ScriptExecutionResult = AntRunner.ToolCalling.Functions.ScriptExecutionResult;

namespace AntRunner.ToolCalling.Functions;

/// <summary>
/// The bridge surface AntRunner.Chat's tool-execution path requires from the host application
/// (GuideAntsApi). Replaces the reflection-based Type.GetType bridges that previously lived in
/// ThreadRun (refactor plan v2, step 4; review finding 3: the sandbox and MCP fault contracts
/// are NOT identical and each path keeps its own).
/// </summary>
public interface IToolBridgeResolver
{
    Task<ScriptExecutionResult> ExecuteSandboxToolAsync(string toolName, string functionName,
        Dictionary<string, object> parameters, string initializationScriptFilename, string assistantName,
        InvocationContext context, CancellationToken cancellationToken);

    Task<string> ExecuteMcpApiToolAsync(string assistantName, string operationId, string mcpServerUrl,
        string toolPath, JsonElement methodSchema, Dictionary<string, object>? parameters,
        InvocationContext context, CancellationToken cancellationToken);

    Task<string> ExecuteMcpSandboxToolAsync(string assistantName, string operationId, string mcpServerUrl,
        string toolPath, JsonElement methodSchema, Dictionary<string, object>? parameters,
        InvocationContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Instance-facing sandbox bridge, implemented by the GuideAntsApi composition root over
/// SandboxToolService.ExecuteSandboxTool.
/// </summary>
public interface ISandboxToolBridge
{
    Task<ScriptExecutionResult> ExecuteSandboxTool(string toolName, string functionName,
        Dictionary<string, object> parameters, string initializationScriptFilename, string assistantName,
        InvocationContext? context, CancellationToken cancellationToken);
}

/// <summary>
/// Instance-facing MCP bridge, implemented by the GuideAntsApi composition root over
/// McpToolExecutionBridge statics.
/// </summary>
public interface IMcpToolBridge
{
    Task<string> ExecuteMcpApiTool(string assistantName, string operationId, string mcpServerUrl,
        string toolPath, JsonElement methodSchema, Dictionary<string, object>? arguments,
        InvocationContext? context, CancellationToken cancellationToken);

    Task<string> ExecuteMcpSandboxTool(string assistantName, string operationId, string mcpServerUrl,
        string toolPath, JsonElement methodSchema, Dictionary<string, object>? arguments,
        InvocationContext? context, CancellationToken cancellationToken);
}
