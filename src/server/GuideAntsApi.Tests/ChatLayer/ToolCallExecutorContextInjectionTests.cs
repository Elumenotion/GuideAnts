using System.Collections;
using System.Reflection;
using System.Text.Json;
using AntRunner.Chat;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.Functions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Context injection in TryPrepareBuilder. AntRunner.Chat.Agent methods (Agent.Invoke and
/// Agent.InvokeSubAgent, D-7 declaring-type rule) get a nested context with
/// TriggeringToolCallId set and RunId null; other context tools get an isolated context with
/// RunId null; SearchAssistantFiles/skills tools additionally get assistantDefinition;
/// non-context tools get neither key.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ToolCallExecutorContextInjectionTests
{
    private static readonly JsonElement EmptyParams = JsonSerializer.SerializeToElement(new { });

    [TestInitialize]
    public void SetUp()
    {
        AssistantUtility.ClearAllCache();
        ToolContractRegistry.RefreshContracts();
    }

    [TestCleanup]
    public void TearDown() => AssistantUtility.ClearAllCache();

    private static ToolCallExecutor CreateExecutor(InvocationContext ctx, AssistantDefinition def)
    {
        StaticToolBridgeResolver.ResetForTests();
        var scope = new ToolCallScope(
            AssistantDef: def,
            Messages: [],
            MessageAdded: null,
            Context: ctx,
            ExternalAuthTokens: null,
            OAuthUserAccessToken: null,
            HttpClient: null);
        return new ToolCallExecutor(scope, StaticToolBridgeResolver.Instance);
    }

    private static ToolCaller Caller(string baseUrlScheme, string path) =>
        new($"{baseUrlScheme}://localhost", path, "post", "op",
            JsonSerializer.SerializeToElement(new { }), "application/json", [], []);

    [TestMethod]
    public void TryPrepareBuilder_AgentInvoke_NestedContextWithTriggeringToolCallId()
    {
        var ctx = new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()) { RunId = "outer-run" };
        var executor = CreateExecutor(ctx, new AssistantDefinition { Name = "exec-a" });

        var ok = executor.TryPrepareBuilder(
            Caller("tool", "AntRunner.Chat.Agent.Invoke"), EmptyParams, "call-42", "Invoke", out var builder);

        ok.Should().BeTrue();
        var injected = (InvocationContext)builder.Params!["context"];
        injected.TriggeringToolCallId.Should().Be("call-42");
        injected.RunId.Should().BeNull();
        injected.ProjectId.Should().Be(ctx.ProjectId);
        builder.Params!.Should().NotContainKey("assistantDefinition");
    }

    [TestMethod]
    public void TryPrepareBuilder_InvokeSubAgent_NestedContextWithTriggeringToolCallId()
    {
        // D-7: the special case keys on the declaring type (AntRunner.Chat.Agent), so
        // InvokeSubAgent gets the same TriggeringToolCallId-injecting context as Agent.Invoke.
        var ctx = new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()) { RunId = "outer-run" };
        var executor = CreateExecutor(ctx, new AssistantDefinition { Name = "exec-sub" });

        var ok = executor.TryPrepareBuilder(
            Caller("tool", "AntRunner.Chat.Agent.InvokeSubAgent"), EmptyParams, "call-sub-1", "InvokeSubAgent", out var builder);

        ok.Should().BeTrue();
        var injected = (InvocationContext)builder.Params!["context"];
        injected.TriggeringToolCallId.Should().Be("call-sub-1");
        injected.RunId.Should().BeNull();
        injected.ProjectId.Should().Be(ctx.ProjectId);
        builder.Params!.Should().NotContainKey("assistantDefinition");
    }

    [TestMethod]
    public void TryPrepareBuilder_ContextTool_IsolatedContextWithNullRunId()
    {
        var ctx = new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()) { RunId = "outer-run" };
        var executor = CreateExecutor(ctx, new AssistantDefinition { Name = "exec-b" });

        // skills_list carries [RequiresNotebookContext]; path is the registered method FQN.
        var ok = executor.TryPrepareBuilder(
            Caller("tool", "GuideAntsApi.Services.SkillTools.ListSkills"), EmptyParams, "call-7", "skills_list", out var builder);

        ok.Should().BeTrue();
        var injected = (InvocationContext)builder.Params!["context"];
        injected.RunId.Should().BeNull("each tool call gets an isolated context copy");
        injected.TriggeringToolCallId.Should().BeNull("only Agent.Invoke sets the triggering id");
        builder.Params!.Should().ContainKey("assistantDefinition",
            "skills_list receives the assistant definition alongside the context");
    }

    [TestMethod]
    public void TryPrepareBuilder_NonContextTool_ReceivesNeitherKey()
    {
        var ctx = new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var executor = CreateExecutor(ctx, new AssistantDefinition { Name = "exec-c" });

        var ok = executor.TryPrepareBuilder(
            Caller("https", "/unregistered/path"), EmptyParams, "call-9", "UnrelatedTool", out var builder);

        ok.Should().BeTrue();
        builder.Params.Should().NotBeNull();
        builder.Params!.Should().NotContainKeys("context", "assistantDefinition");
    }

    [TestMethod]
    public void TryPrepareBuilder_ClientHandledTool_ReturnsFalse()
    {
        var ctx = new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var executor = CreateExecutor(ctx, new AssistantDefinition { Name = "exec-d" });

        var ok = executor.TryPrepareBuilder(
            Caller("client", "/anything"), EmptyParams, "call-1", "ClientTool", out _);

        ok.Should().BeFalse("client-handled tools are skipped in the server execution path");
    }
}

