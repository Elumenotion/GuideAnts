using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using AntRunner.Chat;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DataModelChatRole = GuideAntsApi.DataModel.Models.ChatRole;

namespace GuideAntsApi.IntegrationTests.Services.Conversations;

/// <summary>
/// End-to-end coverage for the InvokeSubAgent tool (subagent-tool-plan):
/// a guide with the tool enabled advertises it at top level; the spawned child records one
/// AgentInvocation (depth 0 per the existing Agent.Invoke convention) with the triggering
/// tool-call id set; the child's advertised tools exclude InvokeSubAgent; the parent
/// receives the child's last message.
/// </summary>
[TestClass]
public sealed class SubAgentInvocationIntegrationTests : BaseEndpointTest
{
    private const string GuideName = "Template Guide";
    private const string SubAgentToolType = "InvokeSubAgent";

    [ClassInitialize]
    public static Task ClassInitialize(TestContext context) => InitializeSharedFactoryAsync(context);

    [ClassCleanup]
    public static Task ClassCleanup() => DisposeSharedFactoryAsync();

    [TestInitialize]
    public override async Task BaseTestInitialize()
    {
        await base.BaseTestInitialize();
        FakeChatCompletionBehavior.Instance.Reset();
        SetupAuthentication();
    }

    [TestMethod]
    public async Task SendMessageStream_GuideWithSubAgentTool_ChildInvocationIsOneLevelDeepAndRecorded()
    {
        Guid projectId;
        Guid notebookId;
        Guid conversationId;
        using (var scope = SharedFactory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (projectId, notebookId) = await ConversationStreamTestHelpers.SeedProjectNotebookAsync(db, "SubAgent");
            conversationId = await ConversationStreamTestHelpers.SeedConversationAsync(db, notebookId, "Subagent spawn");
            await EnsureGuideToolAsync(db, GuideName, SubAgentToolType);
        }

        var behavior = FakeChatCompletionBehavior.Instance;
        behavior.Scenario = FakeChatScenario.SubAgentToolThenReply;
        behavior.ToolFunctionName = "InvokeSubAgent";
        behavior.ToolCallId = "call_subagent_1";
        behavior.ToolArgumentsJson = """{"instructions":"Do the delegated subtask."}""";
        behavior.FinalAssistantText = "Subagent finished its work.";

        var events = await ConversationStreamTestHelpers.SendMessageStreamAsync(
            Client,
            projectId,
            notebookId,
            conversationId,
            new { instructions = "Spawn a subagent for the subtask.", assistantName = GuideName });

        events.Should().Contain(e => e.EventType == "complete", "the turn must complete end to end");

        using var verifyScope = SharedFactory!.Services.CreateScope();
        var db2 = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // FR-4: exactly one child AgentInvocation, triggering tool-call id recorded.
        var invocations = await db2.AgentInvocations
            .AsNoTracking()
            .Where(i => i.ParentConversationId == conversationId)
            .ToListAsync();
        invocations.Should().ContainSingle();
        var invocation = invocations[0];
        // Agent.Invoke records the child invocation at the PARENT context depth (Agent.cs:185:
        // depth: context.InvocationDepth), so a top-level spawn is recorded at depth 0. The
        // existing convention is unchanged; "one level deep" is enforced by the definition
        // variant, not by this column.
        invocation.Depth.Should().Be(0, "Agent.Invoke records the child at the parent context depth (existing convention)");
        invocation.TriggeringToolCallId.Should().Be("call_subagent_1", "the executor-injected context carries the triggering tool-call id (D-7)");
        invocation.Status.Should().Be("completed");
        invocation.AssistantName.Should().Be(GuideName, "the subagent is the owning guide itself (FR-3)");

        // The parent's tool message carries the child's last message.
        var toolMessages = await db2.NotebookConversationMessages
            .AsNoTracking()
            .Where(m => m.NotebookConversationId == conversationId && m.Role == DataModelChatRole.Tool)
            .ToListAsync();
        toolMessages.Should().Contain(m =>
            m.FunctionName == "InvokeSubAgent" &&
            m.Content != null &&
            m.Content.Contains("Subagent finished its work.", StringComparison.Ordinal));

        // FR-5 / reader's test (b): the child run's advertised tools exclude InvokeSubAgent.
        // Captured request 0 = parent top-level run; request 1 = the child invocation run.
        var captured = behavior.CapturedToolNames;
        captured.Count.Should().BeGreaterThanOrEqualTo(2, "the parent run and the child run each issued a completion request");
        captured[0].Should().Contain("InvokeSubAgent", "the top-level guide definition advertises the tool");
        captured[1].Should().NotContain("InvokeSubAgent", "the invocation variant omits the tool, so recursion is impossible by construction");
    }

    [TestMethod]
    public async Task SendMessageStream_GuideWithoutSubAgentTool_NeverAdvertisesInvokeSubAgent()
    {
        Guid projectId;
        Guid notebookId;
        Guid conversationId;
        using (var scope = SharedFactory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (projectId, notebookId) = await ConversationStreamTestHelpers.SeedProjectNotebookAsync(db, "NoSubAgent");
            conversationId = await ConversationStreamTestHelpers.SeedConversationAsync(db, notebookId, "No subagent tool");
            await EnsureGuideToolRemovedAsync(db, GuideName, SubAgentToolType);
        }

        var events = await ConversationStreamTestHelpers.SendMessageStreamAsync(
            Client,
            projectId,
            notebookId,
            conversationId,
            new { instructions = "Just reply.", assistantName = GuideName });

        events.Should().Contain(e => e.EventType == "complete");

        var captured = FakeChatCompletionBehavior.Instance.CapturedToolNames;
        captured.Should().NotBeEmpty();
        captured.All(names => !names.Contains("InvokeSubAgent"))
            .Should().BeTrue("a guide without the assignment never sees the tool (FR-1, reader's test (c))");
    }

    private static async Task EnsureGuideToolAsync(ApplicationDbContext db, string guideName, string toolType)
    {
        var guide = await db.Assistants
            .Where(a => a.Name == guideName && a.Kind == AssistantKind.Guide && a.IsActive)
            .FirstAsync();

        var tool = await db.Tools.FirstOrDefaultAsync(t => t.ToolType == toolType);
        tool.Should().NotBeNull("the catalog seed row must exist after migrations");

        if (!await db.AssistantTools.AnyAsync(at => at.AssistantId == guide.Id && at.ToolId == tool!.Id))
        {
            db.AssistantTools.Add(new AssistantTool
            {
                AssistantId = guide.Id,
                ToolId = tool.Id,
                Created = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();
        AssistantUtility.ClearCache(guideName);
        ThreadRun.ClearRequestBuilderCache(guideName);
    }

    private static async Task EnsureGuideToolRemovedAsync(ApplicationDbContext db, string guideName, string toolType)
    {
        var guide = await db.Assistants
            .Where(a => a.Name == guideName && a.Kind == AssistantKind.Guide && a.IsActive)
            .FirstAsync();

        await (from at in db.AssistantTools
               join t in db.Tools on at.ToolId equals t.Id
               where at.AssistantId == guide.Id && t.ToolType == toolType
               select at).ExecuteDeleteAsync();

        await db.SaveChangesAsync();
        AssistantUtility.ClearCache(guideName);
        ThreadRun.ClearRequestBuilderCache(guideName);
    }
}
