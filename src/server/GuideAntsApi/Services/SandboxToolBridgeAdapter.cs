using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Functions;
using ScriptExecutionResult = AntRunner.ToolCalling.Functions.ScriptExecutionResult;

namespace GuideAntsApi.Services;

/// <summary>
/// Instance-facing ISandboxToolBridge over the public static SandboxToolService.ExecuteSandboxTool.
/// Chosen over implementing the interface on SandboxToolService itself so neither bridge
/// class's declaration changes (refactor plan v2, §4.11): symmetric adapters, smaller diff.
/// </summary>
public sealed class SandboxToolBridgeAdapter : ISandboxToolBridge
{
    public Task<ScriptExecutionResult> ExecuteSandboxTool(
        string toolName,
        string functionName,
        Dictionary<string, object> parameters,
        string initializationScriptFilename,
        string assistantName,
        InvocationContext? context,
        CancellationToken cancellationToken) =>
        SandboxToolService.ExecuteSandboxTool(
            toolName, functionName, parameters, initializationScriptFilename,
            assistantName, context, cancellationToken);
}
