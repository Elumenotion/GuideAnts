using System.Text.Json;
using AntRunner.Chat;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using FluentAssertions;

namespace GuideAntsApi.Tests.ChatLayer;

/// <summary>
/// Refactor plan v2, 6.2(7): SeedMessages across the three shapes (agent invocation /
/// existing history / fresh), asserting system-prompt ordering, the knowledge-hint variants,
/// and the tracedMessageAdded seeding calls.
/// </summary>
[TestClass]
public sealed class ChatRunRequestSeederTests
{
    private static RunInputs BuildInputs(AssistantDefinition def, string instructions, bool resume = false) =>
        new(
            Options: new ChatRunOptions { AssistantName = def.Name!, Instructions = instructions },
            AssistantDef: def,
            ClientFactory: null!,
            Client: null!,
            HttpClient: null,
            InvocationContext: new InvocationContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
            ReasoningEffort: null,
            SamplingParameters: null,
            OnMessage: null,
            OnStream: null,
            OnExternalToolCall: null,
            ResumeWithoutNewUserMessage: resume);

    private static AssistantDefinition Def(string name, bool withKnowledge, string? instructions = "sys-prompt") =>
        new()
        {
            Name = name,
            Instructions = instructions,
            Tools = withKnowledge ? [ToolDefinition.DefineFileSearch()] : [],
        };

    [TestMethod]
    public void SeedMessages_AgentInvocation_SystemThenHintThenContextOptionsThenUser()
    {
        var events = new List<string>();
        MessageAddedEventHandler traced = (_, e) => events.Add($"{e.Role}:{e.Message}");

        var messages = ChatRunRequestSeeder.SeedMessages(
            BuildInputs(Def("agent-a", withKnowledge: true), "do the thing"),
            previous: [new ChatMessage(ChatRole.User, "attachment content")],
            isAgentInvocation: true,
            contextMessage: "context-options-line",
            tracedMessageAdded: traced);

        messages.Select(m => m.Role).Should().ContainInOrder(
            [ChatRole.System, ChatRole.System, ChatRole.System, ChatRole.User, ChatRole.User]);
        messages[0].GetText().Should().Be("sys-prompt");
        messages[1].GetText().Should().Contain("SearchAssistantFiles");
        messages[2].GetText().Should().Be("context-options-line");
        messages[3].GetText().Should().Be("attachment content");
        messages[4].GetText().Should().Be("do the thing");
        events.Should().NotBeEmpty("the agent shape reports its seeded turns");
    }

    [TestMethod]
    public void SeedMessages_ExistingHistory_AppendsUserTurnUnlessResumeWithoutNewUserMessage()
    {
        var withHistory = BuildInputs(Def("hist-a", withKnowledge: false), "follow-up");

        var appended = ChatRunRequestSeeder.SeedMessages(
            withHistory,
            previous: [new ChatMessage(ChatRole.User, "earlier question")],
            isAgentInvocation: false,
            contextMessage: null,
            tracedMessageAdded: null);

        appended.Should().HaveCount(2);
        appended[1].Role.Should().Be(ChatRole.User);
        appended[1].GetText().Should().Be("follow-up");

        var resumed = ChatRunRequestSeeder.SeedMessages(
            withHistory with { ResumeWithoutNewUserMessage = true },
            previous: [new ChatMessage(ChatRole.User, "earlier question")],
            isAgentInvocation: false,
            contextMessage: null,
            tracedMessageAdded: null);

        resumed.Should().HaveCount(1, "resume must not replay a user turn");
    }

    [TestMethod]
    public void SeedMessages_Fresh_FallsBackToHelpfulAssistantAndAddsKnowledgeHintVariant()
    {
        var noInstructions = BuildInputs(Def("fresh-a", withKnowledge: true, instructions: null), "first question");

        var messages = ChatRunRequestSeeder.SeedMessages(
            noInstructions, previous: null, isAgentInvocation: false, contextMessage: null, tracedMessageAdded: null);

        messages[0].Role.Should().Be(ChatRole.System);
        messages[0].GetText().Should().Be("You are a helpful assistant");
        messages[1].GetText().Should().Contain("reference guidance",
            "the fresh shape uses the reference-guidance hint wording");
        messages[^1].Role.Should().Be(ChatRole.User);
        messages[^1].GetText().Should().Be("first question");
    }

    [TestMethod]
    public void SeedMessages_AgentInvocation_SkipsEmptySystemAndContextBlocks()
    {
        var messages = ChatRunRequestSeeder.SeedMessages(
            BuildInputs(Def("agent-b", withKnowledge: false, instructions: null), "only the ask"),
            previous: null,
            isAgentInvocation: true,
            contextMessage: null,
            tracedMessageAdded: null);

        messages.Should().ContainSingle().Which.Role.Should().Be(ChatRole.User,
            "an agent invocation without instructions, knowledge tools, or context options carries only the user turn");
    }
}
