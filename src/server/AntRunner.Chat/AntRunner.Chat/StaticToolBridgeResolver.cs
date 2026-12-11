using System.Text.Json;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Functions;
using ScriptExecutionResult = AntRunner.ToolCalling.Functions.ScriptExecutionResult;

namespace AntRunner.Chat;

/// <summary>
/// Resolves tool-execution calls to the host application's bridges (sandbox + MCP), replacing
/// the Type.GetType/GetMethod/TargetInvocationException reflection that lived in ThreadRun
/// (refactor plan v2, §4.9/§4.22). All reflection is deleted; wiring happens once at the
/// GuideAntsApi composition root via <see cref="Initialize"/>.
///
/// Per-path fault/cancel contracts (review finding 3 — these are NOT identical):
/// - Sandbox: rethrow OperationCanceledException when the token is cancelled; all other faults
///   become a ScriptExecutionResult with StandardError = "ERROR: Failed to invoke sandbox tool: …".
/// - MCP, both arms: a single catch-all returning "ERROR: Failed to invoke MCP tool: …" /
///   "ERROR: Failed to invoke MCP sandbox tool: …". Never throws — including on cancellation.
///   The ToolCallExecutor's dead cancel arms depend on this: if MCP propagated cancellation,
///   those arms would wake up and emit different tool-result text (a behavior change).
/// </summary>
public sealed class StaticToolBridgeResolver : IToolBridgeResolver
{
    public const string SandboxNotConfigured = "ERROR: SandboxToolService not found. Ensure GuideAntsApi is properly referenced.";
    public const string McpNotConfigured = "ERROR: McpToolExecutionBridge not found. Ensure GuideAntsApi is properly referenced.";

    public static StaticToolBridgeResolver Instance { get; } = new();

    private static ISandboxToolBridge? _sandbox;
    private static IMcpToolBridge? _mcp;

    public static void Initialize(ISandboxToolBridge sandbox, IMcpToolBridge mcp)
    {
        _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
        _mcp = mcp ?? throw new ArgumentNullException(nameof(mcp));
    }

    /// <summary>Test seam: clears both bridges so the uninitialized contract can be exercised.</summary>
    public static void ResetForTests()
    {
        _sandbox = null;
        _mcp = null;
    }

    public async Task<ScriptExecutionResult> ExecuteSandboxToolAsync(
        string toolName,
        string functionName,
        Dictionary<string, object> parameters,
        string initializationScriptFilename,
        string assistantName,
        InvocationContext context,
        CancellationToken cancellationToken)
    {
        // Remove the injected context from parameters before passing to sandbox
        // (the sandbox service will use it internally, not pass to Python)
        var paramsForPython = new Dictionary<string, object>(parameters);
        paramsForPython.Remove("context");
        paramsForPython.Remove("assistantDefinition");

        var sandbox = _sandbox;
        if (sandbox == null)
        {
            return new ScriptExecutionResult
            {
                StandardOutput = string.Empty,
                StandardError = SandboxNotConfigured
            };
        }

        try
        {
            return await sandbox.ExecuteSandboxTool(
                toolName, functionName, paramsForPython, initializationScriptFilename,
                assistantName, context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            return new ScriptExecutionResult
            {
                StandardOutput = string.Empty,
                StandardError = $"ERROR: Failed to invoke sandbox tool: {ex.InnerException?.Message ?? ex.Message}"
            };
        }
    }

    public async Task<string> ExecuteMcpApiToolAsync(
        string assistantName,
        string operationId,
        string mcpServerUrl,
        string toolPath,
        JsonElement methodSchema,
        Dictionary<string, object>? parameters,
        InvocationContext context,
        CancellationToken cancellationToken)
    {
        var paramsForMcp = parameters is null
            ? null
            : new Dictionary<string, object>(parameters);
        paramsForMcp?.Remove("context");
        paramsForMcp?.Remove("assistantDefinition");

        var mcp = _mcp;
        if (mcp == null)
        {
            return McpNotConfigured;
        }

        try
        {
            return await mcp.ExecuteMcpApiTool(
                assistantName, operationId, mcpServerUrl, toolPath, methodSchema,
                paramsForMcp, context, cancellationToken);
        }
        catch (Exception ex)
        {
            // Contract: MCP never throws — including on cancellation (review finding 3).
            return $"ERROR: Failed to invoke MCP tool: {ex.InnerException?.Message ?? ex.Message}";
        }
    }

    public async Task<string> ExecuteMcpSandboxToolAsync(
        string assistantName,
        string operationId,
        string mcpServerUrl,
        string toolPath,
        JsonElement methodSchema,
        Dictionary<string, object>? parameters,
        InvocationContext context,
        CancellationToken cancellationToken)
    {
        var paramsForMcp = parameters is null
            ? null
            : new Dictionary<string, object>(parameters);
        paramsForMcp?.Remove("context");
        paramsForMcp?.Remove("assistantDefinition");

        var mcp = _mcp;
        if (mcp == null)
        {
            return McpNotConfigured;
        }

        try
        {
            return await mcp.ExecuteMcpSandboxTool(
                assistantName, operationId, mcpServerUrl, toolPath, methodSchema,
                paramsForMcp, context, cancellationToken);
        }
        catch (Exception ex)
        {
            // Contract: MCP never throws — including on cancellation (review finding 3).
            return $"ERROR: Failed to invoke MCP sandbox tool: {ex.InnerException?.Message ?? ex.Message}";
        }
    }
}
