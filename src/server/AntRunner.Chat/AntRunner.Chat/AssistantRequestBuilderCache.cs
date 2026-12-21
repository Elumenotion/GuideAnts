using System.Collections.Concurrent;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.AssistantDefinitions.Storage;
using AntRunner.ToolCalling.Functions;
using Microsoft.Extensions.Logging;

namespace AntRunner.Chat;

/// <summary>
/// Caches the per-assistant request builders (OpenAPI-derived, registry-annotated,
/// conversation_recall, and crew-bridge tools) with a generation guard so a concurrent
/// Clear during a build prevents a stale commit.
/// Extracted from ThreadRun. Held as a single private static
/// instance inside ThreadRun so the two public clear methods and all external call sites
/// (AssistantUtility, AssistantDefinitionCacheInvalidator) are untouched. DI-singleton
/// conversion is explicitly out of scope.
/// </summary>
public sealed class AssistantRequestBuilderCache
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    private readonly ConcurrentDictionary<string, Dictionary<string, ToolCaller>> _builders = new();
    private readonly ConcurrentDictionary<string, long> _generations = new();

    internal async Task<Dictionary<string, ToolCaller>> GetOrCreateAsync(string assistantName, bool includeSubAgentTool = true, Guid? teamId = null)
    {
        var cacheKey = CacheKey(assistantName, includeSubAgentTool, teamId);
        if (_builders.TryGetValue(cacheKey, out var existing))
        {
            return existing;
        }

        return await BuildAsync(assistantName, includeSubAgentTool, teamId);
    }

    internal bool TryGet(string assistantName, out Dictionary<string, ToolCaller> builders, bool includeSubAgentTool = true, Guid? teamId = null) =>
        _builders.TryGetValue(CacheKey(assistantName, includeSubAgentTool, teamId), out builders!);

    /// <summary>
    /// Clears the cache for a specific assistant.
    /// Call this when an assistant's OpenAPI schemas are updated to force reload from database.
    /// </summary>
    public void Clear(string assistantName, Guid? teamId = null)
    {
        // Both definition variants are cleared together (NFR-2): the variant changes which
        // builders exist, so a stale entry in either one is a correctness bug.
        foreach (var includeSubAgentTool in new[] { true, false })
        {
            var cacheKey = CacheKey(assistantName, includeSubAgentTool, teamId);
            _builders.TryRemove(cacheKey, out _);
            _generations.AddOrUpdate(cacheKey, 1, static (_, generation) => generation + 1);
        }
    }

    /// <summary>
    /// Clears all cached request builders.
    /// Useful for testing or when bulk updates are made to assistants.
    /// </summary>
    public void ClearAll()
    {
        _builders.Clear();
        foreach (var cacheKey in _generations.Keys)
        {
            _generations.AddOrUpdate(cacheKey, 1, static (_, generation) => generation + 1);
        }
    }

    /// <summary>
    /// Generates a cache key for the cache.
    /// RULE: Internally, we use string names for resolution always.
    /// </summary>
    internal static string CacheKey(string assistantName, bool includeSubAgentTool = true, Guid? teamId = null)
    {
        var scope = teamId.HasValue && teamId.Value != Guid.Empty ? $"{teamId.Value}:{assistantName}" : $"global:{assistantName}";
        return includeSubAgentTool ? scope : scope + "\u0000no-subagent";
    }

    /// <summary>
    /// Generation guard: commits the built dictionary only if the generation captured at
    /// build start still matches (a Clear during the build bumps it and rejects the commit).
    /// </summary>
    internal bool TryCommit(string cacheKey, long generation, Dictionary<string, ToolCaller> built)
    {
        if (_generations.TryGetValue(cacheKey, out var currentGeneration) && currentGeneration == generation)
        {
            _builders[cacheKey] = built;
            return true;
        }

        return false;
    }

    internal long GetGeneration(string cacheKey) => _generations.GetOrAdd(cacheKey, 0);

    private async Task<Dictionary<string, ToolCaller>> BuildAsync(string assistantName, bool includeSubAgentTool, Guid? teamId = null)
    {
        var cacheKey = CacheKey(assistantName, includeSubAgentTool, teamId);
        if (_builders.ContainsKey(cacheKey))
        {
            return _builders[cacheKey];
        }

        var cacheGeneration = _generations.GetOrAdd(cacheKey, 0);
        Dictionary<string, ToolCaller> assistantRequestBuilders = [];

        // Try to get OpenAPI schemas from database first
        var storageMetadata = await AssistantDefinitionFiles.GetAssistantComplete(assistantName, teamId);
        if (storageMetadata?.OpenApiSchemas != null && storageMetadata.OpenApiSchemas.Count > 0)
        {
            // Database has the schemas as Dictionary<filename, content>
            foreach (var kvp in storageMetadata.OpenApiSchemas)
            {
                var json = kvp.Value;

                var validationResult = OpenApiHelper.ValidateAndParseOpenApiSpec(json);
                var spec = validationResult.Spec;

                if (!validationResult.Status || spec == null)
                {
                    Logger.LogWarning(
                        "OpenAPI schema {SchemaKey} from database is not valid. Ignoring.",
                        kvp.Key);
                    continue;
                }

                var requestBuilders = storageMetadata.DomainAuth != null
                    ? ToolCaller.GetToolCallers(spec, storageMetadata.DomainAuth)
                    : await ToolCaller.GetToolCallers(spec, assistantName, teamId);

                foreach (var tool in requestBuilders.Keys)
                {
                    assistantRequestBuilders[tool] = requestBuilders[tool];
                }
            }
        }

        // Inject annotated tool builders dynamically based on assistant's tool list
        // This replaces all the hardcoded if blocks with a unified annotation-driven approach
        var assistantDef = await AssistantUtility.GetAssistantCreateRequest(assistantName, includeSubAgentTool, teamId);
        if (assistantDef?.Tools != null)
        {
            var allToolOperations = ToolContractRegistry.GetAllToolOperations();
            var assistantOperationIds = assistantDef.Tools
                .Select(t => t.Function?.AsObject?.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var (operationId, fullyQualifiedMethodName) in allToolOperations)
            {
                if (assistantOperationIds.Contains(operationId))
                {
                    try
                    {
                        var schema = ToolContractRegistry.GenerateOpenApiSchema(fullyQualifiedMethodName);
                        var validationResult = OpenApiHelper.ValidateAndParseOpenApiSpec(schema);

                        if (validationResult.Status && validationResult.Spec != null)
                        {
                            var requestBuilders = await ToolCaller.GetToolCallers(validationResult.Spec, assistantName, teamId);
                            foreach (var (toolName, builder) in requestBuilders)
                            {
                                // Only add builders that appear in assistant's tool list
                                if (assistantOperationIds.Contains(toolName))
                                {
                                    assistantRequestBuilders[toolName] = builder;
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(
                            ex,
                            "Failed to generate schema for {FullyQualifiedMethodName}.",
                            fullyQualifiedMethodName);
                    }
                }
            }
        }

        // conversation_recall never appears in an assistant's persisted tool list -- ThreadRun
        // injects it per run when the conversation has a compaction boundary (W7/D7), so the
        // assistantOperationIds gate above can never see it. Register its builder unconditionally:
        // this prevents the specific failure of an ADVERTISED call having no builder (which would
        // silently drop that tool_result and likely get the request rejected by the provider on
        // the next round). Note dispatch itself is not gated on what this turn advertised -- any
        // name with a registered builder can be invoked if the model emits it -- so this does not
        // by itself guarantee the tool can only run when EnableConversationRecall was set for the
        // turn. The tool's own scoping (InvocationContext.ConversationId, plus the service
        // returning nothing for a conversation with no compaction boundary) is what keeps this safe.
        await TryAddConversationRecallBuilderAsync(assistantName, assistantRequestBuilders, teamId);

        // Inject crew-bridge tool builders for Guide assistants ONLY
        // These are only added when we have explicit __crew_names__ metadata from NotebookTemplate manifests
        if (assistantDef?.Metadata != null && assistantDef.Metadata.TryGetValue("__crew_names__", out var crewNamesStr))
        {
            var crewNames = crewNamesStr.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (crewNames.Count > 0)
            {
                var crewAssistants = new List<AssistantDefinition>();
                foreach (var crewName in crewNames)
                {
                    // Crew members are never guides, so load the top-level variant explicitly (R-1).
                    var crewAssistant = await AssistantUtility.GetAssistantCreateRequest(crewName, includeSubAgentTool: true, teamId: teamId);
                    if (crewAssistant != null)
                    {
                        crewAssistants.Add(crewAssistant);
                    }
                }

                if (crewAssistants.Count > 0)
                {
                    var bridgeSchema = CrewBridgeSchemaGenerator.GetSchema(crewAssistants);
                    var validationResult = OpenApiHelper.ValidateAndParseOpenApiSpec(bridgeSchema);
                    var spec = validationResult.Spec;

                    if (validationResult.Status && spec != null)
                    {
                        var bridgeRequestBuilders = await ToolCaller.GetToolCallers(spec, assistantName, teamId);
                        foreach (var tool in bridgeRequestBuilders.Keys)
                        {
                            // Add crew-bridge tools for this Guide assistant
                            assistantRequestBuilders[tool] = bridgeRequestBuilders[tool];
                        }
                    }
                }
            }
        }

        TryCommit(cacheKey, cacheGeneration, assistantRequestBuilders);
        return assistantRequestBuilders;
    }

    /// <summary>
    /// Registers the request builder for the run-scoped conversation_recall tool, outside the
    /// assistant's own tool list (W7/D7 invariant; see the comment at the call site above).
    /// </summary>
    private static async Task TryAddConversationRecallBuilderAsync(
        string assistantName,
        Dictionary<string, ToolCaller> into,
        Guid? teamId = null)
    {
        var operationId = ThreadRun.ConversationRecallToolName;
        var match = ToolContractRegistry.GetAllToolOperations()
            .FirstOrDefault(kvp => string.Equals(kvp.Key, operationId, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(match.Key))
        {
            return;
        }

        try
        {
            var schema = ToolContractRegistry.GenerateOpenApiSchema(match.Value);
            var validationResult = OpenApiHelper.ValidateAndParseOpenApiSpec(schema);
            if (!validationResult.Status || validationResult.Spec == null)
            {
                return;
            }

            var requestBuilders = await ToolCaller.GetToolCallers(validationResult.Spec, assistantName, teamId);
            var wireName = ToolOperationIdSanitizer.ToWireName(match.Key);
            if (requestBuilders.TryGetValue(wireName, out var builder))
            {
                into[wireName] = builder;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(
                ex,
                "Failed to register request builder for run-scoped tool {OperationId}",
                LogValueSanitizer.Sanitize(operationId));
        }
    }
}

