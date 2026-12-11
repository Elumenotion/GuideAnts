using System.Text.Json;
using AntRunner.Chat;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.Functions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Refactor plan v2, 6.2(4): the fault-contract table becomes testable for the first time.
/// ResetForTests is the seam added with the split so the uninitialized contract is exercisable.
/// </summary>
[TestClass]
[DoNotParallelize] // Initialize/ResetForTests mutate process-wide bridge statics
public sealed class StaticToolBridgeResolverTests
{
    private static readonly InvocationContext Ctx =
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

    [TestInitialize]
    public void SetUp() => StaticToolBridgeResolver.ResetForTests();

    [TestCleanup]
    public void TearDown() => StaticToolBridgeResolver.ResetForTests();

    // ---- Uninitialized contracts (plan 4.9 constants, exact strings) ----

    [TestMethod]
    public async Task Sandbox_Uninitialized_ReturnsExactNotConfiguredString()
    {
        var result = await StaticToolBridgeResolver.Instance.ExecuteSandboxToolAsync(
            "tool", "fn", [], "init.py", "assistant", Ctx, CancellationToken.None);

        result.StandardError.Should().Be(
            "ERROR: SandboxToolService not found. Ensure GuideAntsApi is properly referenced.");
    }

    [TestMethod]
    public async Task McpApi_Uninitialized_ReturnsExactNotConfiguredString()
    {
        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpApiToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), null, Ctx, CancellationToken.None);

        result.Should().Be(
            "ERROR: McpToolExecutionBridge not found. Ensure GuideAntsApi is properly referenced.");
    }

    [TestMethod]
    public async Task McpSandbox_Uninitialized_ReturnsExactNotConfiguredString()
    {
        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpSandboxToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), null, Ctx, CancellationToken.None);

        result.Should().Be(
            "ERROR: McpToolExecutionBridge not found. Ensure GuideAntsApi is properly referenced.");
    }

    // ---- Initialized: arguments forwarded verbatim (spy bridge) ----

    [TestMethod]
    public async Task McpApi_Initialized_ForwardsArgumentsVerbatim()
    {
        var spy = new SpyMcpBridge();
        StaticToolBridgeResolver.Initialize(new SpySandboxBridge(), spy);
        var schema = JsonSerializer.SerializeToElement(new { type = "object" });
        var parameters = new Dictionary<string, object> { ["q"] = "hello" };

        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpApiToolAsync(
            "assistant", "op-1", "https://mcp.example.com", "/tools/run",
            schema, parameters, Ctx, CancellationToken.None);

        result.Should().Be("mcp-api-result");
        spy.LastCall.Should().NotBeNull();
        spy.LastCall!.Value.assistantName.Should().Be("assistant");
        spy.LastCall.Value.operationId.Should().Be("op-1");
        spy.LastCall.Value.mcpServerUrl.Should().Be("https://mcp.example.com");
        spy.LastCall.Value.toolPath.Should().Be("/tools/run");
        spy.LastCall.Value.parameters!["q"].Should().Be("hello");
    }

    [TestMethod]
    public async Task McpApi_StripsInjectedContextBeforeForwarding()
    {
        var spy = new SpyMcpBridge();
        StaticToolBridgeResolver.Initialize(new SpySandboxBridge(), spy);
        var parameters = new Dictionary<string, object>
        {
            ["q"] = "hello",
            ["context"] = Ctx,
            ["assistantDefinition"] = "should-not-travel",
        };

        await StaticToolBridgeResolver.Instance.ExecuteMcpApiToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), parameters, Ctx, CancellationToken.None);

        spy.LastCall!.Value.parameters!.Keys.Should().ContainSingle().Which.Should().Be("q");
    }

    // ---- Review finding 3 regression guard: MCP never throws, including on cancellation ----

    [TestMethod]
    public async Task McpApi_CancelledToken_ReturnsErrorString_DoesNotThrow()
    {
        var spy = new SpyMcpBridge { ThrowOnCall = new OperationCanceledException("cancelled") };
        StaticToolBridgeResolver.Initialize(new SpySandboxBridge(), spy);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpApiToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), null, Ctx, cts.Token);

        result.Should().Be("ERROR: Failed to invoke MCP tool: cancelled",
            "review finding 3: MCP arms swallow cancellation; if this propagated, the dead " +
            "cancel arms in ToolCallExecutor would emit different tool-result text");
    }

    [TestMethod]
    public async Task McpSandbox_HardFault_ReturnsErrorString_DoesNotThrow()
    {
        var spy = new SpyMcpBridge { ThrowOnCall = new InvalidOperationException("boom") };
        StaticToolBridgeResolver.Initialize(new SpySandboxBridge(), spy);

        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpSandboxToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), null, Ctx, CancellationToken.None);

        result.Should().Be("ERROR: Failed to invoke MCP sandbox tool: boom");
    }

    [TestMethod]
    public async Task McpApi_InnerExceptionMessage_WinsOverOuter()
    {
        var spy = new SpyMcpBridge { ThrowOnCall = new Exception("outer", new IOException("inner")) };
        StaticToolBridgeResolver.Initialize(new SpySandboxBridge(), spy);

        var result = await StaticToolBridgeResolver.Instance.ExecuteMcpApiToolAsync(
            "assistant", "op", "https://mcp.example.com", "/path",
            default(JsonElement), null, Ctx, CancellationToken.None);

        result.Should().Be("ERROR: Failed to invoke MCP tool: inner");
    }

    // ---- Sandbox fault contract (differs from MCP by design) ----

    [TestMethod]
    public async Task Sandbox_CancelledToken_RethrowsOperationCanceled()
    {
        var spy = new SpySandboxBridge { ThrowOnCall = new OperationCanceledException("cancelled") };
        StaticToolBridgeResolver.Initialize(spy, new SpyMcpBridge());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => StaticToolBridgeResolver.Instance.ExecuteSandboxToolAsync(
            "tool", "fn", [], "init.py", "assistant", Ctx, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>(
            "the sandbox path rethrows cancellation; only the MCP path swallows it");
    }

    [TestMethod]
    public async Task Sandbox_NonCancelFault_BecomesStandardErrorString()
    {
        var spy = new SpySandboxBridge { ThrowOnCall = new InvalidOperationException("boom") };
        StaticToolBridgeResolver.Initialize(spy, new SpyMcpBridge());

        var result = await StaticToolBridgeResolver.Instance.ExecuteSandboxToolAsync(
            "tool", "fn", [], "init.py", "assistant", Ctx, CancellationToken.None);

        result.StandardError.Should().Be("ERROR: Failed to invoke sandbox tool: boom");
    }

    // ---- Spies ----

    private readonly record struct SpyCall(
        string assistantName, string operationId, string mcpServerUrl, string toolPath,
        Dictionary<string, object>? parameters);

    private sealed class SpyMcpBridge : IMcpToolBridge
    {
        public Exception? ThrowOnCall { get; init; }
        public SpyCall? LastCall { get; private set; }

        public Task<string> ExecuteMcpApiTool(
            string assistantName, string operationId, string mcpServerUrl, string toolPath,
            JsonElement methodSchema, Dictionary<string, object>? arguments,
            InvocationContext? context, CancellationToken cancellationToken)
        {
            LastCall = new SpyCall(assistantName, operationId, mcpServerUrl, toolPath, arguments);
            if (ThrowOnCall != null) throw ThrowOnCall;
            return Task.FromResult("mcp-api-result");
        }

        public Task<string> ExecuteMcpSandboxTool(
            string assistantName, string operationId, string mcpServerUrl, string toolPath,
            JsonElement methodSchema, Dictionary<string, object>? arguments,
            InvocationContext? context, CancellationToken cancellationToken)
        {
            LastCall = new SpyCall(assistantName, operationId, mcpServerUrl, toolPath, arguments);
            if (ThrowOnCall != null) throw ThrowOnCall;
            return Task.FromResult("mcp-sandbox-result");
        }
    }

    private sealed class SpySandboxBridge : ISandboxToolBridge
    {
        public Exception? ThrowOnCall { get; init; }

        public Task<ScriptExecutionResult> ExecuteSandboxTool(
            string toolName, string functionName, Dictionary<string, object> parameters,
            string initializationScriptFilename, string assistantName,
            InvocationContext? context, CancellationToken cancellationToken)
        {
            if (ThrowOnCall != null) throw ThrowOnCall;
            return Task.FromResult(new ScriptExecutionResult
            {
                StandardOutput = "sandbox-ok",
                StandardError = string.Empty,
            });
        }
    }
}
