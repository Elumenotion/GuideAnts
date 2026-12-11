using System.Text.Json.Nodes;
using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.Functions;
using GuideAnts.Logging;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Advertises tools to the model for one run: the assistant's persisted function tools,
/// run-scoped registry-discovered tools, client-handled tools, the skills discovery block,
/// and the conversation_recall tool.
/// Extracted from ThreadRun (refactor plan v2, step 2). The constructor takes the three
/// collections it writes plus the collector - it does not receive the run.
/// </summary>
internal sealed class ChatRunToolAdvertiser
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    private readonly List<ChatToolDefinition> _tools = [];
    private readonly HashSet<string> _registeredToolNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ThreadRunTraceToolDefinitionSnapshot> _traceTools = [];
    private readonly IThreadRunTraceCollector? _traceCollector;

    /// <summary>The advertised tool definitions (wire shape), in advertisement order.</summary>
    internal List<ChatToolDefinition> Tools => _tools;

    /// <summary>The advertised tool trace snapshots, in advertisement order.</summary>
    internal List<ThreadRunTraceToolDefinitionSnapshot> TraceTools => _traceTools;

    internal ChatRunToolAdvertiser(IThreadRunTraceCollector? traceCollector)
    {
        _traceCollector = traceCollector;
    }

    internal static string ResolveToolTraceSource(string toolName) =>
        toolName is "skills_list" or "skills_read" ? "skills" : "guide";

    internal void AdvertiseAssistantTools(AssistantDefinition assistantDef)
    {
        if (assistantDef.Tools != null)
        {
            foreach (var toolDef in assistantDef.Tools.Where(t => t.Type == "function"))
            {
                if (toolDef.Function?.AsObject != null)
                {
                    var function = toolDef.Function.AsObject;
                    var functionParametersJsonNode = JsonNode.Parse(JsonSerializer.Serialize(function.Parameters));

                    var newFunction = new ChatFunctionDefinition(function.Name!, function.Description, functionParametersJsonNode);
                    var newTool = new ChatToolDefinition(newFunction);
                    _tools.Add(newTool);
                    _registeredToolNames.Add(function.Name!);
                    _traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                        function.Name!,
                        function.Description,
                        functionParametersJsonNode?.ToJsonString(),
                        ResolveToolTraceSource(function.Name!)));
                }
            }
        }
    }

    internal void AdvertiseClientTools(
        IReadOnlyList<ChatToolDefinition>? clientToolDefinitions,
        HashSet<string> clientHandledToolNames)
    {
        if (clientToolDefinitions != null)
        {
            foreach (var clientTool in clientToolDefinitions)
            {
                var functionName = clientTool.Function?.Name;
                if (string.IsNullOrWhiteSpace(functionName))
                {
                    continue;
                }

                if (!_registeredToolNames.Add(functionName))
                {
                    continue;
                }

                _tools.Add(clientTool);
                clientHandledToolNames.Add(functionName);
                _traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                    functionName,
                    clientTool.Function?.Description,
                    clientTool.Function?.Parameters?.ToJsonString(),
                    "client"));
            }
        }
    }

    internal void AdvertiseSkillsDiscoveryBlock(AssistantDefinition assistantDef)
    {
        if (assistantDef.Skills is { Count: > 0 })
        {
            var visibleSkills = SkillVisibilityFilter.FilterVisibleSkills(assistantDef);
            if (visibleSkills.Count > 0
                && !string.IsNullOrWhiteSpace(SkillDiscoveryBlockBuilder.BuildDiscoveryBlock(visibleSkills)))
            {
                _traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                    "skills.discovery",
                    "Tier-1 skills discovery block",
                    null,
                    "skills"));
            }
        }
    }

    internal void AdvertiseConversationRecall()
    {
        TryAdvertiseRegisteredTool(ThreadRun.ConversationRecallToolName, "compaction");
    }

    internal void CaptureToolDefinitions() =>
        _traceCollector?.CaptureToolDefinitions(_traceTools);

    /// <summary>
    /// Adds a registry-discovered static tool to this run's advertised tool list. Used for tools
    /// whose exposure is decided per run rather than by the assistant's persisted tool list.
    /// Failures are logged and skipped: an unadvertised tool is a missing capability, never a
    /// failed turn.
    /// </summary>
    private void TryAdvertiseRegisteredTool(string operationId, string traceSource)
    {
        var wireName = ToolOperationIdSanitizer.ToWireName(operationId);
        if (_registeredToolNames.Contains(wireName))
        {
            return;
        }

        var match = ToolContractRegistry.GetAllToolOperations()
            .FirstOrDefault(kvp => string.Equals(kvp.Key, operationId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Key))
        {
            Logger.LogWarning(
                "Run-scoped tool {OperationId} is not registered in the tool contract registry",
                LogValueSanitizer.Sanitize(operationId));
            return;
        }

        try
        {
            var schema = ToolContractRegistry.GenerateOpenApiSchema(match.Value);
            foreach (var def in OpenApiHelper.GetToolDefinitionsFromJson(schema))
            {
                var function = def.Function?.AsObject;
                if (function?.Name != wireName)
                {
                    continue;
                }

                var parametersJsonNode = JsonNode.Parse(JsonSerializer.Serialize(function.Parameters));
                _tools.Add(new ChatToolDefinition(
                    new ChatFunctionDefinition(function.Name!, function.Description, parametersJsonNode)));
                _registeredToolNames.Add(function.Name!);
                _traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                    function.Name!, function.Description, parametersJsonNode?.ToJsonString(), traceSource));
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(
                ex,
                "Failed to advertise run-scoped tool {OperationId}",
                LogValueSanitizer.Sanitize(operationId));
        }
    }
}
