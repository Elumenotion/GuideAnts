using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.AssistantDefinitions.Storage;
using AntRunner.ToolCalling.Functions;
using AntRunner.Chat.Abstractions;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AntRunner.Chat
{
    /// <summary>
    /// Internal execution engine for running assistant threads.
    /// Extracted from ChatRunner to centralize execution logic.
    /// </summary>
    public static class ThreadRun
    {
        /// <summary>
        /// Must stay under the <c>AntRunner.Chat</c> prefix so Settings → Telemetry
        /// (<c>AntRunnerChat</c>) controls these logs.
        /// </summary>
        public const string DiagnosticsCategory = "AntRunner.Chat.ThreadRun";

        static readonly HttpClient _httpClient = HttpClientUtility.Get();
        private static ILogger Logger => ChatDiagnostics.CreateLogger(DiagnosticsCategory);

        private static readonly JsonSerializerOptions OutboundRequestLogJsonOptions = new()
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
        };

        private static readonly ConcurrentDictionary<string, Dictionary<string, ToolCaller>> RequestBuilderCache = new();
        private static readonly ConcurrentDictionary<string, long> RequestBuilderCacheGenerations = new();

        /// <summary>
        /// Operation id of the recall tool injected per run when a conversation has a compaction
        /// boundary. Never present in an assistant's persisted tool list.
        /// </summary>
        internal const string ConversationRecallToolName = "conversation_recall";

        // Tracks which files have already been announced in a conversation to avoid duplicates
        private static readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, byte>> ConversationFileAnnouncements = new();

        private static bool IsFatalChatRunException(Exception exception)
        {
            if (exception is IChatRunFatalException)
            {
                return true;
            }

            if (exception is AggregateException aggregate
                && aggregate.InnerExceptions.Any(IsFatalChatRunException))
            {
                return true;
            }

            return exception.InnerException != null
                && IsFatalChatRunException(exception.InnerException);
        }

        private static bool AssistantHasFilesContextOption(AssistantDefinition def)
        {
            if (def.ContextOptions == null) return false;
            return def.ContextOptions.Any(kv => kv.Value != null && kv.Value.Contains("[@files]", StringComparison.OrdinalIgnoreCase));
        }

        private const string ToolLimitRuntimeOverrideMarker = ToolLimitState.RuntimeOverrideMarker;

        private static Task InjectLimitToolResultsAsync(
            IReadOnlyList<ChatToolCall> toolCalls,
            List<ChatMessage> messages,
            ToolLimitState limitState,
            int pendingCalls,
            MessageAddedEventHandler? messageAdded)
        {
            var limitMessage = limitState.BuildLimitToolResultMessage(pendingCalls);
            foreach (var toolCall in toolCalls)
            {
                if (!toolCall.IsFunction)
                {
                    continue;
                }

                messages.Add(new ChatMessage(toolCall.Id, toolCall.Function.Name, [new ChatContent(limitMessage)]));
                messageAdded?.Invoke(null, new MessageAddedEventArgs(
                    messages.Last().Role.ToString(),
                    messages.Last().GetText(),
                    toolCall.Id,
                    toolCall.Function.Name,
                    toolCall.Function.Arguments.ToString()));
            }

            return Task.CompletedTask;
        }

        private static void EnsureLimitReachedSystemNudge(
            List<ChatMessage> messages,
            ToolLimitState limitState,
            MessageAddedEventHandler? messageAdded)
        {
            var nudge = limitState.BuildSystemNudgeMessage(ToolLimitHitKind.ToolCalls);

            if (messages.Any(m =>
                    m.Role == ChatRole.System &&
                    m.GetText().Contains("was reached for this turn", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            messages.Add(new ChatMessage(ChatRole.System, nudge));
            messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.System.ToString(), nudge));
        }

        private static void EnsureRuntimeToolLimitOverrideMessage(
            List<ChatMessage> messages,
            ToolLimitState limitState,
            MessageAddedEventHandler? messageAdded)
        {
            var overrideText = limitState.BuildRuntimeOverrideSystemMessage();

            if (messages.Any(m =>
                    m.Role == ChatRole.System &&
                    m.GetText().Contains(ToolLimitState.RuntimeOverrideMarker, StringComparison.Ordinal)))
            {
                return;
            }

            messages.Add(new ChatMessage(ChatRole.System, overrideText));
            messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.System.ToString(), overrideText));
        }

        private static void ForceCompleteOnToolLimit(
            List<ChatMessage> messages,
            MessageAddedEventHandler? messageAdded)
        {
            var forceMessage = ToolLimitState.BuildForceCompleteAssistantMessage(ToolLimitHitKind.ToolCalls);
            messages.Add(new ChatMessage(ChatRole.Assistant, forceMessage));
            messageAdded?.Invoke(null, new MessageAddedEventArgs(ChatRole.Assistant.ToString(), forceMessage));
        }

        private static List<ChatMessage> BuildCompactedHistoryForLimitSummary(IReadOnlyList<ChatMessage> messages)
        {
            var compacted = new List<ChatMessage>();
            foreach (var message in messages)
            {
                if (message.Role == ChatRole.Tool)
                {
                    continue;
                }

                if (message.Role == ChatRole.Assistant && message.ToolCalls is { Count: > 0 })
                {
                    continue;
                }

                compacted.Add(message);
            }

            return compacted;
        }

        private static async Task<string?> TryTier4SummarizeAsync(
            IChatCompletionClient api,
            List<ChatMessage> messages,
            ChatRunOptions options,
            string? reasoningEffort,
            IReadOnlyDictionary<string, double>? samplingParameters,
            CancellationToken token)
        {
            var compacted = BuildCompactedHistoryForLimitSummary(messages);
            compacted.Add(new ChatMessage(
                ChatRole.User,
                "Summarize what you gathered for the user in a concise response. Do not request additional tools."));

            var request = new ChatCompletionRequest(
                compacted,
                tools: null,
                model: options.DeploymentId,
                reasoningEffort: reasoningEffort,
                samplingParameters: samplingParameters);

            try
            {
                var response = await api.GetCompletionAsync(request, token);
                var text = response.FirstChoice?.Message.GetText();
                return string.IsNullOrWhiteSpace(text) ? null : NormalizeAssistantText(text);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Formats new and modified file paths as a console-style code block for improved LLM attention.
        /// </summary>
        private static string FormatFileChangesConsole(List<string> newFiles, List<string> modifiedFiles)
        {
            var sb = new StringBuilder();
            sb.AppendLine("```console");
            if (newFiles.Count > 0)
            {
                sb.AppendLine("# New Files");
                foreach (var p in newFiles)
                {
                    sb.AppendLine(p);
                }
            }
            if (modifiedFiles.Count > 0)
            {
                if (newFiles.Count > 0) sb.AppendLine();
                sb.AppendLine("# Modified Files");
                foreach (var p in modifiedFiles)
                {
                    sb.AppendLine(p);
                }
            }
            sb.Append("```");
            return sb.ToString();
        }

        /// <summary>
        /// Builds the conversation portion of an evaluator request without the terminal assistant
        /// response. This is structural so an empty response, or response text repeated earlier in
        /// the conversation, cannot make string replacement ambiguous.
        /// </summary>
        private static string BuildEvaluatorDialog(ChatRunOutput runResults)
        {
            if (runResults.ConversationMessages.Count == 0 ||
                runResults.ConversationMessages[^1].MessageType != ThreadConversationMessageType.Assistant)
            {
                throw new InvalidOperationException(
                    "Evaluator input requires a terminal assistant conversation message.");
            }

            var sb = new StringBuilder();
            string? lastMessageType = null;
            foreach (var message in runResults.ConversationMessages.Take(runResults.ConversationMessages.Count - 1))
            {
                var messageType = message.MessageType.ToString();
                sb.Append(lastMessageType == messageType ? "\n" : $"\n{messageType}: ");
                sb.Append(message.Message);
                sb.Append('\n');
                lastMessageType = messageType;
            }

            return sb.ToString();
        }

        private static void ApplyAccumulatedFileChanges(
            ChatRunOutput? runResults,
            IReadOnlyCollection<string> accumulatedNewFiles,
            IReadOnlyCollection<string> accumulatedModifiedFiles)
        {
            if (runResults == null)
            {
                return;
            }

            if (accumulatedNewFiles.Count > 0)
            {
                runResults.NewFiles = [.. accumulatedNewFiles];
            }

            if (accumulatedModifiedFiles.Count > 0)
            {
                runResults.ModifiedFiles = [.. accumulatedModifiedFiles];
            }
        }

        /// <summary>
        /// Generates a cache key for RequestBuilderCache.
        /// RULE: Internally, we use string names for resolution always.
        /// </summary>
        private static string GenerateRequestBuilderCacheKey(string assistantName)
        {
            return assistantName;
        }

        /// <summary>
        /// Clears the RequestBuilderCache for a specific assistant.
        /// Call this when an assistant's OpenAPI schemas are updated to force reload from database.
        /// </summary>
        /// <param name="assistantName">The name of the assistant to clear</param>
        public static void ClearRequestBuilderCache(string assistantName)
        {
            var cacheKey = GenerateRequestBuilderCacheKey(assistantName);
            RequestBuilderCache.TryRemove(cacheKey, out _);
            RequestBuilderCacheGenerations.AddOrUpdate(cacheKey, 1, static (_, generation) => generation + 1);
        }

        /// <summary>
        /// Clears all cached request builders.
        /// Useful for testing or when bulk updates are made to assistants.
        /// </summary>
        public static void ClearAllRequestBuilderCache()
        {
            RequestBuilderCache.Clear();
            foreach (var cacheKey in RequestBuilderCacheGenerations.Keys)
            {
                RequestBuilderCacheGenerations.AddOrUpdate(cacheKey, 1, static (_, generation) => generation + 1);
            }
        }

        /// <summary>
        /// Decides whether the run appends a user message carrying <c>options.Instructions</c>.
        /// An attachment-only turn arrives with empty Instructions: the attachment content already travels
        /// as its own user message inside <c>previous</c>. Appending ChatMessage(User, "") would put an empty
        /// content part on the wire for every provider, so the user turn is appended only when it carries
        /// text - or when nothing else in the list would speak for the user.
        /// </summary>
        internal static bool ShouldAppendUserMessage(string instructions, IReadOnlyList<ChatMessage> messages) =>
            !string.IsNullOrEmpty(instructions)
            || !messages.Any(m => m.Role == ChatRole.User);

        /// <summary>
        /// Normalizes assistant-generated text emitted by the LLM stream.
        /// Currently replaces Unicode em-dash (\u2014) with ASCII hyphen-minus ('-').
        /// Applied only to assistant text at the LLM boundary (streaming deltas and final assistant message).
        /// </summary>
        private static string NormalizeAssistantText(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            return text.Replace("\u2014", "\u2013");
        }

        /// <summary>
        /// Core execution engine for running assistant threads.
        /// </summary>
        /// <param name="isAgentInvocation">If true, seeds messages as System → previous → User. Previous must contain only current-turn attachment messages.</param>
        public static Task<ChatRunOutput?> ExecuteAsync(
            ChatRunOptions options,
            IChatCompletionClientFactory clientFactory,
            List<ChatMessage>? previous,
            HttpClient? httpClient,
            MessageAddedEventHandler? onMessage,
            StreamingMessageProgressEventHandler? onStream,
            InvocationContext? ctx,
            CancellationToken token,
            bool isAgentInvocation = false,
            string? contextMessage = null)
        {
            // Backward-compatible overload that forwards to the extended signature
            return ExecuteAsync(
                options,
                clientFactory,
                previous,
                httpClient,
                onMessage,
                onStream,
                onExternalToolCall: null,
                resumeWithoutNewUserMessage: false,
                ctx,
                token,
                isAgentInvocation,
                contextMessage);
        }

        /// <summary>
        /// Core execution engine for running assistant threads.
        /// </summary>
        /// <param name="isAgentInvocation">If true, seeds messages as System → previous → User. Previous must contain only current-turn attachment messages.</param>
        /// <param name="contextMessage">Optional context options message to inject before assistant instructions.</param>
        public static async Task<ChatRunOutput?> ExecuteAsync(
            ChatRunOptions options,
            IChatCompletionClientFactory clientFactory,
            List<ChatMessage>? previous,
            HttpClient? httpClient,
            MessageAddedEventHandler? onMessage,
            StreamingMessageProgressEventHandler? onStream,
            ExternalToolCallEventHandler? onExternalToolCall,
            bool resumeWithoutNewUserMessage,
            InvocationContext? ctx,
            CancellationToken token,
            bool isAgentInvocation = false,
            string? contextMessage = null)
        {
            // Retrieve the assistant ID using the assistant name from the configuration
            ArgumentNullException.ThrowIfNull(ctx);

            var assistantDef = await AssistantUtility.GetAssistantCreateRequest(options.AssistantName) ?? throw new Exception($"Can't find assistant definition for '{options.AssistantName}'");

            if (ctx.ToolLimitState == null)
            {
                ctx.ToolLimitState = ToolLimitState.FromAssistantDefinition(assistantDef);
            }

            // 256000 is the maximum instruction length allowed by the API
            if (options.Instructions.Length >= 256000)
            {
                Logger.LogWarning("Instructions are too long, truncating.");
                options.Instructions = options.Instructions[..255999];
            }

            if (options.ExecutionPolicy == null)
            {
                throw new InvalidOperationException(
                    "Execution policy is required for deterministic parameter resolution.");
            }

            // Deterministic request shaping is policy-driven: model id comes from the resolved policy only.
            options.DeploymentId = options.ExecutionPolicy.ModelId;
            var resolvedModelId = options.ExecutionPolicy.ModelId;
            var resolvedParameterBag = ResolveExecutionParameters(options.ExecutionPolicy);
            var requestedReasoningEffort = TryGetStringParameter(resolvedParameterBag, "reasoning_effort");
            // A guide using its own model takes the Direct/EmptyParameters branch in ChatModelResolver,
            // so the execution-policy bag carries no reasoning_effort. Fall back to the assistant/guide's
            // own persisted ReasoningEffort so the per-guide setting is honored -- without this the
            // request carries no effort and a model row's ThinkingControlJson defaultChoice wins every
            // turn. A global override (ChatDefaults) still wins because it populates the bag above.
            if (string.IsNullOrWhiteSpace(requestedReasoningEffort))
            {
                requestedReasoningEffort = assistantDef.ReasoningEffort;
            }
            var reasoningEffortParam = await ResolveReasoningEffortAsync(
                resolvedModelId,
                requestedReasoningEffort,
                token);
            var samplingParams = BuildSamplingParameters(resolvedParameterBag);

            var api = clientFactory.CreateClient(options.DeploymentId, httpClient);
            var traceCollector = options.TraceCollector;

            MessageAddedEventHandler? tracedMessageAdded = null;
            if (onMessage != null || traceCollector != null)
            {
                tracedMessageAdded = (_, e) =>
                {
                    traceCollector?.CaptureMessageEvent(
                        e.Role ?? string.Empty,
                        e.Message,
                        e.ToolCallId,
                        e.FunctionName,
                        e.ToolCallsJson);
                    onMessage?.Invoke(null, e);
                };
            }

            var messages = new List<ChatMessage>();


            var hasKnowledge = assistantDef.Tools?.FirstOrDefault(t => t.Type == "file_search") != null;

            if (isAgentInvocation)
            {
                // Agent invocation: System instruction(s) → optional knowledge hint → Context Options → previous (attachments) → User

                if (!string.IsNullOrEmpty(assistantDef.Instructions))
                {
                    messages.Add(new ChatMessage(ChatRole.System, assistantDef.Instructions));
                }

                if (hasKnowledge)
                {
                    messages.Add(new ChatMessage(ChatRole.System, "Use SearchAssistantFiles for extended instructions and guidance on performing tasks"));
                }

                // Context options come AFTER primary system prompts to improve LLM attention
                if (!string.IsNullOrEmpty(contextMessage))
                {
                    messages.Add(new ChatMessage(ChatRole.System, contextMessage));
                }

                if (messages.Count > 0)
                {
                    tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
                }

                if (previous != null && previous.Count > 0)
                {
                    foreach (var previousMessage in previous)
                    {
                        messages.Add(previousMessage);
                    }
                }

                if (ShouldAppendUserMessage(options.Instructions, messages))
                {
                    messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
                    tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
                }
            }
            else if (previous != null && previous.Count > 0)
            {
                foreach (var previousMessage in previous)
                {
                    messages.Add(previousMessage);
                }
                if (!resumeWithoutNewUserMessage && ShouldAppendUserMessage(options.Instructions, messages))
                {
                    messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
                    tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
                }
            }
            else
            {
                messages =
                [
                    new ChatMessage(ChatRole.System, !string.IsNullOrEmpty(assistantDef.Instructions) ? assistantDef.Instructions : "You are a helpful assistant"),
                ];
                if (hasKnowledge)
                {
                    messages.Add(new ChatMessage(ChatRole.System, "Use SearchAssistantFiles for extended instructions and reference guidance"));
                }
                if (ShouldAppendUserMessage(options.Instructions, messages))
                {
                    messages.Add(new ChatMessage(ChatRole.User, options.Instructions));
                }

                tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.First().Role.ToString(), messages.First().GetText()));
                tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText()));
            }

            traceCollector?.CaptureSeedMessages(BuildTraceMessageSnapshots(messages));

            var tools = new List<ChatToolDefinition>();
            var clientHandledToolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var registeredToolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var traceTools = new List<ThreadRunTraceToolDefinitionSnapshot>();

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
                        tools.Add(newTool);
                        registeredToolNames.Add(function.Name!);
                        traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                            function.Name!,
                            function.Description,
                            functionParametersJsonNode?.ToJsonString(),
                            ResolveToolTraceSource(function.Name!)));
                    }
                }
            }

            if (options.EnableConversationRecall)
            {
                TryAdvertiseRegisteredTool(
                    ConversationRecallToolName, "compaction", tools, registeredToolNames, traceTools);
            }

            if (options.ClientToolDefinitions != null)
            {
                foreach (var clientTool in options.ClientToolDefinitions)
                {
                    var functionName = clientTool.Function?.Name;
                    if (string.IsNullOrWhiteSpace(functionName))
                    {
                        continue;
                    }

                    if (!registeredToolNames.Add(functionName))
                    {
                        continue;
                    }

                    tools.Add(clientTool);
                    clientHandledToolNames.Add(functionName);
                    traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                        functionName,
                        clientTool.Function?.Description,
                        clientTool.Function?.Parameters?.ToJsonString(),
                        "client"));
                }
            }

            if (assistantDef.Skills is { Count: > 0 })
            {
                var visibleSkills = SkillVisibilityFilter.FilterVisibleSkills(assistantDef);
                if (visibleSkills.Count > 0
                    && !string.IsNullOrWhiteSpace(SkillDiscoveryBlockBuilder.BuildDiscoveryBlock(visibleSkills)))
                {
                    traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
                        "skills.discovery",
                        "Tier-1 skills discovery block",
                        null,
                        "skills"));
                }
            }

            traceCollector?.CaptureToolDefinitions(traceTools);

            bool continueChat = true;
            var roundIndex = 0;
            var tier3ForceCompleted = false;

            ChatChoice? choice = null;
            ChatRunOutput? runResults = null;
            UsageResponse? accumulatedUsage = null;
            int evaluatorTurnCounter = 0;

            // Track files created/modified across all tool calls in this run
            var accumulatedNewFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var accumulatedModifiedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                while (continueChat)
                {
                    token.ThrowIfCancellationRequested();
                    roundIndex++;

                    if (ctx.ToolLimitState?.Phase >= LimitEscalationPhase.SoftBlocked)
                    {
                        EnsureRuntimeToolLimitOverrideMessage(messages, ctx.ToolLimitState, tracedMessageAdded);
                    }

                    string? toolChoice = null;
                    if (ctx.ToolLimitState?.Phase == LimitEscalationPhase.SoftBlocked && api.SupportsToolChoiceNone)
                    {
                        toolChoice = "none";
                        ctx.ToolLimitState = ctx.ToolLimitState with { Phase = LimitEscalationPhase.ToolChoiceNone };
                    }

                    // vLLM (and some OpenAI-compatible servers) reject "tools": [] — send null instead
                    if (tools?.Count == 0) tools = null;

                    var chatRequest = new ChatCompletionRequest(
                        messages,
                        tools: tools,
                        model: options.DeploymentId,
                        reasoningEffort: reasoningEffortParam,
                        samplingParameters: samplingParams,
                        toolChoice: toolChoice);
                    var requestPromptChars = PromptTokenEstimator.CountChars(messages);
                    LogOutboundChatRequest(roundIndex, chatRequest);
                    traceCollector?.CaptureRoundRequest(
                        roundIndex,
                        options.DeploymentId,
                        BuildTraceMessageSnapshots(messages),
                        traceTools);

                    // Context overflow fails cleanly (D5) -- no unwind, no retry, no message
                    // content ever mutated. ChatContextOverflowException propagates like any other
                    // exception; ConversationStreamEngine's outer catch surfaces it to the client as
                    // chat_context_overflow and still records the learned context window from it.
                    var response = await InvokeCompletionAsync(api, chatRequest, onStream, token);

                    messages.Add(response.FirstChoice!.Message);

                    // The model has now responded to every image currently in the thread,
                    // so each image goes to the model exactly once: replace the image
                    // parts of the synthetic attachment messages with text labels.
                    // Idempotent - a no-op while no image parts remain; images added
                    // later this turn are downgraded after their own response.
                    MessageComposer.DowngradeSyntheticImageMessages(messages);

                    string? toolCallJson = null;
                    if (response.FirstChoice.Message.ToolCalls != null && response.FirstChoice.Message.ToolCalls.Count > 0)
                    {
                        toolCallJson = JsonSerializer.Serialize(response.FirstChoice.Message.ToolCalls);
                    }
                    traceCollector?.CaptureRoundResponse(
                        roundIndex,
                        response.FirstChoice.FinishReason,
                        BuildTraceMessageSnapshot(response.FirstChoice.Message, toolCallJson));

                    if (response.Usage != null)
                    {
                        accumulatedUsage = MergeRoundUsage(accumulatedUsage, response.Usage, requestPromptChars);
                    }

                    var lastRole = messages.Last().Role;
                    var lastText = messages.Last().GetText();
                    if (lastRole == ChatRole.Assistant)
                    {
                        lastText = NormalizeAssistantText(lastText);
                    }
                    tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(
                        lastRole.ToString(),
                        lastText,
                        null,
                        null,
                        toolCallJson));
                    choice = response.FirstChoice;

                    switch (choice.FinishReason)
                    {
                        case "stop":
                            continueChat = false;
                            break;
                        case "tool_calls":
                            {
                                // Partition tool calls into client-handled vs server-handled based on ActionType
                                await EnsureRequestBuilderCache(assistantDef.Name!);
                                var cacheKeyPartition = GenerateRequestBuilderCacheKey(assistantDef.Name!);
                                if (!RequestBuilderCache.TryGetValue(cacheKeyPartition, out var buildersPartition))
                                {
                                    buildersPartition = new Dictionary<string, ToolCaller>(StringComparer.OrdinalIgnoreCase);
                                }

                                var clientHandled = new List<ChatToolCall>();
                                var serverHandled = new List<ChatToolCall>();
                                foreach (var tc in choice.Message.ToolCalls!)
                                {
                                    if (!tc.IsFunction)
                                    {
                                        serverHandled.Add(tc);
                                        continue;
                                    }

                                    if (clientHandledToolNames.Contains(tc.Function.Name))
                                    {
                                        clientHandled.Add(tc);
                                        continue;
                                    }

                                    if (buildersPartition.TryGetValue(tc.Function.Name, out var b))
                                    {
                                        if (b.ActionType == ActionType.ClientHandled)
                                        {
                                            clientHandled.Add(tc);
                                        }
                                        else
                                        {
                                            // WebApi, LocalFunction, SandboxHandled, and McpApi are all server-side
                                            serverHandled.Add(tc);
                                        }
                                    }
                                    else
                                    {
                                        // Unknown tool → treat as server-handled to preserve existing error behavior
                                        serverHandled.Add(tc);
                                    }
                                }

                                var batchToolCount = serverHandled.Count + clientHandled.Count;
                                var limitState = ctx.ToolLimitState;
                                ToolLimitHitKind limitHitKind = ToolLimitHitKind.None;
                                if (limitState != null)
                                {
                                    limitHitKind = limitState.EvaluateLimitHit(batchToolCount);
                                    ctx.ToolLimitState = limitState;
                                    traceCollector?.CaptureToolLimitState(
                                        limitState.ToolCallsUsed,
                                        limitState.Phase.ToString());
                                }

                                var limitHit = limitHitKind != ToolLimitHitKind.None;

                                if (limitHit)
                                {
                                    var escalateToTier3 =
                                        limitState!.Phase == LimitEscalationPhase.ToolChoiceNone ||
                                        (limitState.Phase == LimitEscalationPhase.SoftBlocked && !api.SupportsToolChoiceNone);

                                    await InjectLimitToolResultsAsync(
                                        choice.Message.ToolCalls!,
                                        messages,
                                        limitState,
                                        batchToolCount,
                                        tracedMessageAdded);

                                    if (limitState.Phase == LimitEscalationPhase.None)
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(batchToolCount) with
                                        {
                                            Phase = LimitEscalationPhase.SoftBlocked,
                                            LastHitKind = limitHitKind
                                        };
                                        EnsureLimitReachedSystemNudge(messages, limitState, tracedMessageAdded);
                                    }
                                    else if (escalateToTier3)
                                    {
                                        var summarized = await TryTier4SummarizeAsync(
                                            api,
                                            messages,
                                            options,
                                            reasoningEffortParam,
                                            samplingParams,
                                            token);
                                        if (!string.IsNullOrWhiteSpace(summarized))
                                        {
                                            messages.Add(new ChatMessage(ChatRole.Assistant, summarized));
                                            tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(
                                                ChatRole.Assistant.ToString(),
                                                summarized));
                                        }
                                        else
                                        {
                                            ForceCompleteOnToolLimit(messages, tracedMessageAdded);
                                        }

                                        ctx.ToolLimitState = limitState.AddToolCalls(batchToolCount) with
                                        {
                                            Phase = LimitEscalationPhase.ForceCompleted,
                                            LastHitKind = limitHitKind
                                        };
                                        tier3ForceCompleted = true;
                                        continueChat = false;
                                    }
                                    else
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(batchToolCount);
                                    }
                                }
                                else if (clientHandled.Count > 0)
                                {
                                    // Emit client-handled subset to the host/client and pause the run
                                    traceCollector?.CaptureExternalToolCalls(roundIndex, BuildTraceToolCallSnapshots(clientHandled));
                                    try
                                    {
                                        var json = JsonSerializer.Serialize(clientHandled);
                                        onExternalToolCall?.Invoke(null, new ExternalToolCallEventArgs(json));
                                    }
                                    catch { /* non-fatal */ }

                                    if (limitState != null)
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(batchToolCount);
                                    }

                                    // Mark run results as pending client tool and end loop
                                    runResults = BuildRunResults(messages, response) ?? new ChatRunOutput { Messages = messages };
                                    CopyLastRoundUsage(accumulatedUsage, runResults);
                                    runResults.Status = "pending_client_tool";
                                    continueChat = false;
                                }
                                else
                                {
                                    // No client tools → execute all tools as usual
                                    var (newFiles, modifiedFiles) = await DoToolCalls(
                                        assistantDef,
                                        serverHandled,
                                        messages,
                                        externalAuthTokens: options.ExternalAuthTokens,
                                        oAuthUserAccessToken: options.oAuthUserAccessToken,
                                        httpClient: httpClient,
                                        messageAdded: tracedMessageAdded,
                                        ctx: ctx,
                                        cancellationToken: token);
                                    foreach (var f in newFiles) accumulatedNewFiles.Add(f);
                                    foreach (var f in modifiedFiles) accumulatedModifiedFiles.Add(f);

                                    if (limitState != null)
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(serverHandled.Count);
                                    }
                                }
                            }
                            break;
                        case "length":
                            continueChat = false;
                            break;
                        case "function_call":
                            continueChat = false;
                            break;
                        default:
                            break;
                    }

                    if (!string.Equals(runResults?.Status, "pending_client_tool", StringComparison.OrdinalIgnoreCase))
                    {
                        runResults = BuildRunResults(messages, response);
                        if (tier3ForceCompleted)
                        {
                            runResults!.Status = "stop";
                        }

                        if (accumulatedUsage != null)
                        {
                            runResults!.Usage = accumulatedUsage;
                        }

                        // Preserve completed tool side effects before evaluator processing. If an
                        // evaluator fails, the partial result still reports files already created.
                        ApplyAccumulatedFileChanges(
                            runResults,
                            accumulatedNewFiles,
                            accumulatedModifiedFiles);
                    }

                    if (choice.FinishReason == "stop" && !string.IsNullOrEmpty(options.Evaluator) && runResults != null)
                    {
                        while (evaluatorTurnCounter < 2)
                        {
                            var evaluatedPrompt = BuildEvaluatorDialog(runResults)
                                .Replace("User:", "MessageFromUser:")
                                .Replace("Assistant:", "MessageFromLLM:");

                            evaluatorTurnCounter++;
                            var evaluatorOptions = new ChatRunOptions()
                            {
                                AssistantName = options.Evaluator,
                                Instructions = $"[Input conversation]\n---\n{evaluatedPrompt}\n---\n[Assistant response for evaluation]\n---\n{runResults!.LastMessage}",
                                // Keep evaluator calls on the already-resolved deployment path so
                                // global chat override/default semantics are applied consistently.
                                DeploymentId = options.DeploymentId,
                                ExecutionPolicy = options.ExecutionPolicy
                            };

                            var evaluatorOutput = (await ExecuteAsync(evaluatorOptions, clientFactory, null, httpClient, null, null, ctx, token, isAgentInvocation: false))?.LastMessage ?? "";
                            if (!evaluatorOutput.Contains("End Conversation", StringComparison.OrdinalIgnoreCase))
                            {
                                messages.Add(new ChatMessage(ChatRole.User, evaluatorOutput));
                                continueChat = true;
                                break;
                            }
                        }
                    }
                }

                // Store accumulated files in the result for bubbling up to parent
                ApplyAccumulatedFileChanges(
                    runResults,
                    accumulatedNewFiles,
                    accumulatedModifiedFiles);

                traceCollector?.CaptureTerminalStatus(runResults?.Status ?? (choice?.FinishReason ?? "unknown"));
                return runResults;
            }
            catch (Exception ex) when (ex is IChatPartialCompletionException)
            {
                var partialEx = (IChatPartialCompletionException)ex;
                traceCollector?.CaptureTerminalStatus(partialEx.TerminationStatus, ex.Message);
                if (partialEx.PartialResponse != null)
                {
                    IncorporateCancelledStreamResponse(messages, ref accumulatedUsage, partialEx.PartialResponse);
                }

                throw new ChatConversationException(
                    ex,
                    CreateTerminatedException(
                        messages,
                        runResults,
                        accumulatedUsage,
                        accumulatedNewFiles,
                        accumulatedModifiedFiles,
                        partialEx.TerminationStatus));
            }
            catch (ChatStreamCancelledException streamEx)
            {
                traceCollector?.CaptureTerminalStatus("cancelled");
                IncorporateCancelledStreamResponse(messages, ref accumulatedUsage, streamEx.PartialResponse);
                throw CreateCancelledException(
                    messages,
                    runResults,
                    accumulatedUsage,
                    accumulatedNewFiles,
                    accumulatedModifiedFiles);
            }
            catch (OperationCanceledException)
            {
                traceCollector?.CaptureTerminalStatus("cancelled");
                throw CreateCancelledException(
                    messages,
                    runResults,
                    accumulatedUsage,
                    accumulatedNewFiles,
                    accumulatedModifiedFiles);
            }
            catch (Exception ex)
            {
                ApplyAccumulatedFileChanges(
                    runResults,
                    accumulatedNewFiles,
                    accumulatedModifiedFiles);
                traceCollector?.CaptureTerminalStatus("failed", ex.Message);
                throw new ChatConversationException(ex, runResults);
            }
        }

        private static string ResolveToolTraceSource(string toolName) =>
            toolName is "skills_list" or "skills_read" ? "skills" : "guide";

        /// <summary>
        /// Adds a registry-discovered static tool to this run's advertised tool list. Used for tools
        /// whose exposure is decided per run rather than by the assistant's persisted tool list.
        /// Failures are logged and skipped: an unadvertised tool is a missing capability, never a
        /// failed turn.
        /// </summary>
        private static void TryAdvertiseRegisteredTool(
            string operationId,
            string traceSource,
            List<ChatToolDefinition> tools,
            HashSet<string> registeredToolNames,
            List<ThreadRunTraceToolDefinitionSnapshot> traceTools)
        {
            var wireName = ToolOperationIdSanitizer.ToWireName(operationId);
            if (registeredToolNames.Contains(wireName))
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
                    tools.Add(new ChatToolDefinition(
                        new ChatFunctionDefinition(function.Name!, function.Description, parametersJsonNode)));
                    registeredToolNames.Add(function.Name!);
                    traceTools.Add(new ThreadRunTraceToolDefinitionSnapshot(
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

        /// <summary>
        /// Registers the request builder for a registry-discovered static tool, outside the
        /// assistant's own tool list. Mirrors the crew-bridge registration immediately below its
        /// call site.
        /// </summary>
        private static async Task TryRegisterRegisteredToolBuilder(
            string operationId,
            string assistantName,
            Dictionary<string, ToolCaller> builders)
        {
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

                var requestBuilders = await ToolCaller.GetToolCallers(validationResult.Spec, assistantName);
                var wireName = ToolOperationIdSanitizer.ToWireName(match.Key);
                if (requestBuilders.TryGetValue(wireName, out var builder))
                {
                    builders[wireName] = builder;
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

        /// <summary>
        /// Emits the full provider-bound chat request (messages, tools, sampling) when
        /// Telemetry raises <c>AntRunner.Chat</c> to Debug/Trace (Chat providers → Investigating/Verbose).
        /// </summary>
        private static void LogOutboundChatRequest(int roundIndex, ChatCompletionRequest chatRequest)
        {
            if (!Logger.IsEnabled(LogLevel.Debug))
            {
                return;
            }

            Logger.LogDebug(
                "ThreadRun outbound chat request. Round={RoundIndex}. Request={RequestJson}",
                roundIndex,
                LogValueSanitizer.Sanitize(BuildOutboundChatRequestLogPayload(chatRequest)));
        }

        internal static string BuildOutboundChatRequestLogPayload(ChatCompletionRequest chatRequest)
        {
            ArgumentNullException.ThrowIfNull(chatRequest);

            var root = JsonSerializer.SerializeToNode(chatRequest, OutboundRequestLogJsonOptions) as JsonObject
                ?? new JsonObject();

            if (chatRequest.SamplingParameters is { Count: > 0 })
            {
                var sampling = new JsonObject();
                foreach (var (key, value) in chatRequest.SamplingParameters)
                {
                    sampling[key] = value;
                }

                root["sampling_parameters"] = sampling;
            }

            return root.ToJsonString(OutboundRequestLogJsonOptions);
        }

        private static IReadOnlyList<ThreadRunTraceMessageSnapshot> BuildTraceMessageSnapshots(IEnumerable<ChatMessage> messages)
        {
            var list = new List<ThreadRunTraceMessageSnapshot>();
            foreach (var message in messages)
            {
                string? toolCallsJson = null;
                if (message.ToolCalls is { Count: > 0 })
                {
                    toolCallsJson = JsonSerializer.Serialize(message.ToolCalls);
                }

                list.Add(new ThreadRunTraceMessageSnapshot(
                    message.Role.ToString().ToLowerInvariant(),
                    message.GetText(),
                    message.ToolCallId,
                    message.FunctionName,
                    toolCallsJson));
            }

            return list;
        }

        private static ThreadRunTraceMessageSnapshot BuildTraceMessageSnapshot(ChatMessage message, string? toolCallsJson = null) =>
            new(
                message.Role.ToString().ToLowerInvariant(),
                message.GetText(),
                message.ToolCallId,
                message.FunctionName,
                toolCallsJson);

        private static IReadOnlyList<ThreadRunTraceToolCallSnapshot> BuildTraceToolCallSnapshots(IEnumerable<ChatToolCall> toolCalls)
        {
            var list = new List<ThreadRunTraceToolCallSnapshot>();
            foreach (var toolCall in toolCalls)
            {
                if (!toolCall.IsFunction)
                {
                    continue;
                }

                list.Add(new ThreadRunTraceToolCallSnapshot(
                    toolCall.Id,
                    toolCall.Function.Name,
                    toolCall.Function.Arguments.ToString()));
            }

            return list;
        }

        private static async Task<ChatCompletionResponse> GetCompletionAndStreamAsync(
            IChatCompletionClient api,
            ChatCompletionRequest chatRequest,
            StreamingMessageProgressEventHandler streamingMessageProgress,
            CancellationToken cancellationToken)
        {
            if (streamingMessageProgress == null)
            {
                // should not happen but guard anyway
                return await api.GetCompletionAsync(chatRequest, cancellationToken);
            }

            var streamedContent = new StringBuilder();
            var streamedThinking = new StringBuilder();
            var hasStreamed = false;
            Exception? lastException = null;
            var attempt = 0;

            while (true)
            {
                try
                {
                    // Streaming handler returns deltas on the same thread
                    var finalResponse = await api.StreamCompletionAsync(chatRequest, partialResponse =>
                    {
                        var delta = partialResponse.FirstChoice?.Delta;
                        if (!string.IsNullOrEmpty(delta?.Content))
                        {
                            var finishReason = partialResponse.FirstChoice?.FinishReason;
                            var isThinking = string.Equals(finishReason, "thinking", StringComparison.OrdinalIgnoreCase);
                            var roleName = isThinking
                                ? "assistant_thinking"
                                : delta?.Role?.ToString() ?? ChatRole.Assistant.ToString();
                            var normalized = NormalizeAssistantText(delta!.Content);
                            if (!string.IsNullOrEmpty(normalized))
                            {
                                if (isThinking)
                                {
                                    streamedThinking.Append(normalized);
                                }
                                else
                                {
                                    streamedContent.Append(normalized);
                                }
                                hasStreamed = true;
                            }
                            streamingMessageProgress.Invoke(null, new StreamingMessageProgressEventArgs(roleName, normalized));
                        }
                    }, cancellationToken);

                    return finalResponse;
                }
                catch (ChatStreamCancelledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IChatPartialCompletionException partialEx)
                {
                    if (partialEx.PartialResponse == null && hasStreamed)
                    {
                        throw new ChatPartialCompletionException(
                            partialEx.TerminationStatus,
                            BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                            ex);
                    }

                    throw;
                }
                catch (OperationCanceledException) when (hasStreamed)
                {
                    throw new ChatStreamCancelledException(
                        BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (IsTransientStreamFailure(ex, cancellationToken))
                {
                    lastException = ex;

                    if (hasStreamed)
                    {
                        var recovered = await TryRecoverStreamAsync(
                            api,
                            chatRequest,
                            streamedContent.ToString(),
                            streamingMessageProgress,
                            cancellationToken);
                        if (recovered != null)
                        {
                            return recovered;
                        }

                        break;
                    }

                    attempt++;
                    if (attempt >= StreamRetryMaxAttempts)
                    {
                        break;
                    }

                    var delay = GetStreamRetryDelay(attempt);
                    Logger.LogWarning(
                        "Streaming attempt {Attempt} failed with {ExceptionType}. Retrying in {DelayMs}ms.",
                        attempt,
                        ex.GetType().Name,
                        delay.TotalMilliseconds);
                    await Task.Delay(delay, cancellationToken);
                }
            }

            if (lastException != null && hasStreamed)
            {
                if (lastException is IChatPartialCompletionException partialEx && partialEx.PartialResponse == null)
                {
                    throw new ChatPartialCompletionException(
                        partialEx.TerminationStatus,
                        BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                        lastException);
                }

                if (lastException is ChatStreamCancelledException)
                {
                    throw new ChatStreamCancelledException(
                        BuildPartialStreamResponse(streamedContent.ToString(), streamedThinking.ToString()),
                        cancellationToken);
                }
            }

            throw lastException ?? new InvalidOperationException("Streaming failed without exception.");
        }

        private const int StreamRetryMaxAttempts = 2;
        private static readonly TimeSpan[] StreamRetryDelays =
        [
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10)
        ];

        private static TimeSpan GetStreamRetryDelay(int attempt)
        {
            var index = Math.Clamp(attempt - 1, 0, StreamRetryDelays.Length - 1);
            return StreamRetryDelays[index];
        }

        private static bool IsTransientStreamFailure(Exception ex, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            if (ex is OperationCanceledException)
            {
                return false;
            }

            if (ex is HttpRequestException httpEx)
            {
                if (httpEx.StatusCode == null)
                {
                    return true;
                }

                var statusCode = (int)httpEx.StatusCode.Value;
                return statusCode >= 500 || statusCode == 408 || statusCode == 429;
            }

            if (ex is IOException || ex is SocketException)
            {
                return true;
            }

            return ex.InnerException != null && IsTransientStreamFailure(ex.InnerException, cancellationToken);
        }

        private static async Task<ChatCompletionResponse?> TryRecoverStreamAsync(
            IChatCompletionClient api,
            ChatCompletionRequest chatRequest,
            string streamedContent,
            StreamingMessageProgressEventHandler streamingMessageProgress,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(streamedContent))
            {
                return null;
            }

            ChatCompletionResponse response;
            try
            {
                response = await api.GetCompletionAsync(chatRequest, cancellationToken);
            }
            catch (Exception ex) when (IsTransientStreamFailure(ex, cancellationToken))
            {
                Logger.LogWarning("Streaming recovery failed with {ExceptionType}.", ex.GetType().Name);
                return null;
            }

            var fullText = NormalizeAssistantText(response.FirstChoice?.Message?.GetText());
            if (!fullText.StartsWith(streamedContent, StringComparison.Ordinal))
            {
                Logger.LogWarning("Streaming recovery response did not match streamed prefix; aborting recovery.");
                return null;
            }

            var remaining = fullText[streamedContent.Length..];
            if (!string.IsNullOrEmpty(remaining))
            {
                streamingMessageProgress.Invoke(
                    null,
                    new StreamingMessageProgressEventArgs(ChatRole.Assistant.ToString(), remaining));
            }

            return response;
        }

        /// <summary>
        /// Single provider-agnostic chokepoint for issuing a completion. Normalizes any provider's
        /// "context window exceeded" failure into <see cref="ChatContextOverflowException"/> so every
        /// provider surfaces the same typed exception, regardless of which chat provider is in use.
        /// Raw-HTTP clients that strip their body (e.g. llama-server) already throw the typed
        /// exception; SDK-based clients (OpenAI, Anthropic) surface the marker text in their thrown
        /// exception and are translated here. The caller lets it propagate uncaught (D5) -- no
        /// unwind, no retry.
        /// </summary>
        private static async Task<ChatCompletionResponse> InvokeCompletionAsync(
            IChatCompletionClient api,
            ChatCompletionRequest chatRequest,
            StreamingMessageProgressEventHandler? onStream,
            CancellationToken token)
        {
            try
            {
                return onStream != null
                    ? await GetCompletionAndStreamAsync(api, chatRequest, onStream, token)
                    : await api.GetCompletionAsync(chatRequest, token);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ChatContextOverflowException)
            {
                // Already classified at the source (e.g. llama client) — let it propagate (D5).
                throw;
            }
            catch (Exception ex) when (ChatContextOverflowClassifier.Matches(ex))
            {
                throw new ChatContextOverflowException(
                    "The request exceeded the model's context window.",
                    upstreamDetail: ChatContextOverflowClassifier.Excerpt(ex),
                    innerException: ex);
            }
        }


        private static void IncorporateCancelledStreamResponse(
            List<ChatMessage> messages,
            ref UsageResponse? accumulatedUsage,
            ChatCompletionResponse partialResponse)
        {
            var partialMessage = partialResponse.FirstChoice?.Message;
            if (partialMessage != null && !ReferenceEquals(messages.LastOrDefault(), partialMessage))
            {
                messages.Add(partialMessage);
            }

            if (partialResponse.Usage != null)
            {
                accumulatedUsage = MergeRoundUsage(accumulatedUsage, partialResponse.Usage, roundPromptChars: 0); // request messages for the partial round are not in scope
            }
        }

        private static ChatRunCancelledException CreateCancelledException(
            List<ChatMessage> messages,
            ChatRunOutput? runResults,
            UsageResponse? accumulatedUsage,
            HashSet<string> accumulatedNewFiles,
            HashSet<string> accumulatedModifiedFiles)
        {
            return new ChatRunCancelledException(
                CreateTerminatedException(
                    messages,
                    runResults,
                    accumulatedUsage,
                    accumulatedNewFiles,
                    accumulatedModifiedFiles,
                    "cancelled"));
        }

        private static ChatRunOutput CreateTerminatedException(
            List<ChatMessage> messages,
            ChatRunOutput? runResults,
            UsageResponse? accumulatedUsage,
            HashSet<string> accumulatedNewFiles,
            HashSet<string> accumulatedModifiedFiles,
            string status)
        {
            var lastAssistantText = messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.GetText() ?? string.Empty;
            var partial = runResults ?? new ChatRunOutput
            {
                Messages = messages,
                LastMessage = lastAssistantText
            };
            partial.Messages = messages;
            partial.Status = status;
            if (!string.IsNullOrEmpty(lastAssistantText))
            {
                partial.LastMessage = lastAssistantText;
            }

            if (accumulatedUsage != null)
            {
                partial.Usage = accumulatedUsage;
            }

            ApplyAccumulatedFileChanges(partial, accumulatedNewFiles, accumulatedModifiedFiles);
            return partial;
        }

        private static ChatCompletionResponse BuildPartialStreamResponse(string assistantText, string thinkingText)
        {
            IReadOnlyList<ChatThinkingBlock>? thinkingBlocks = string.IsNullOrWhiteSpace(thinkingText)
                ? null
                : [ChatThinkingBlock.ForThinking(thinkingText, string.Empty)];

            IReadOnlyList<ChatContent> content = string.IsNullOrWhiteSpace(assistantText)
                ? []
                : [new ChatContent(assistantText)];

            var message = new ChatMessage(ChatRole.Assistant, content, toolCalls: null, thinkingBlocks);
            return new ChatCompletionResponse(
                [new ChatChoice(message, "cancelled")],
                usage: null);
        }

        /// <summary>
        /// Carries the last-round prompt size onto a result whose Usage was built from a single response.
        /// </summary>
        internal static void CopyLastRoundUsage(UsageResponse? accumulatedUsage, ChatRunOutput runResults)
        {
            if (accumulatedUsage?.LastRoundPromptTokens == null) return;
            runResults.Usage ??= new UsageResponse();
            runResults.Usage.LastRoundPromptTokens = accumulatedUsage.LastRoundPromptTokens;
            runResults.Usage.LastRoundPromptChars = accumulatedUsage.LastRoundPromptChars;
        }

        internal static UsageResponse MergeRoundUsage(
            UsageResponse? accumulated, ChatCompletionUsage roundUsage, int roundPromptChars)
        {
            var roundCached = roundUsage.PromptTokensDetails?.CachedTokens ?? 0;
            var roundPrompt = roundUsage.PromptTokens ?? 0;
            var roundCompletion = roundUsage.CompletionTokens ?? 0;
            var roundTotal = roundUsage.TotalTokens ?? (roundPrompt + roundCompletion);

            // Only a round that reported prompt tokens updates the pair, so the two fields
            // describe the same round. A 0 char count (request unavailable) means no pair.
            var lastTokens = roundPrompt > 0 ? roundPrompt : accumulated?.LastRoundPromptTokens;
            int? lastChars = roundPrompt > 0
                ? (roundPromptChars > 0 ? roundPromptChars : (int?)null)
                : accumulated?.LastRoundPromptChars;

            if (accumulated == null)
            {
                return new UsageResponse
                {
                    PromptTokens = roundPrompt,
                    CompletionTokens = roundCompletion,
                    CachedPromptTokens = roundCached,
                    TotalTokens = roundTotal,
                    LastRoundPromptTokens = lastTokens,
                    LastRoundPromptChars = lastChars
                };
            }

            return new UsageResponse
            {
                PromptTokens = (accumulated.PromptTokens ?? 0) + roundPrompt,
                CompletionTokens = (accumulated.CompletionTokens ?? 0) + roundCompletion,
                CachedPromptTokens = (accumulated.CachedPromptTokens ?? 0) + roundCached,
                TotalTokens = (accumulated.TotalTokens ?? 0) + roundTotal,
                LastRoundPromptTokens = lastTokens,
                LastRoundPromptChars = lastChars
            };
        }

        private static ChatRunOutput? BuildRunResults(List<ChatMessage> messages, ChatCompletionResponse response)
        {
            ChatRunOutput? runResults = new() { Messages = messages };

            var last = messages.Last();
            var lastText = last.GetText();
            if (last.Role == ChatRole.Assistant)
            {
                lastText = NormalizeAssistantText(lastText);
            }
            runResults.LastMessage = lastText;

            var choice = response.FirstChoice;
            runResults.Status = choice?.FinishReason ?? "unknown";

            foreach (var message in messages)
            {
                if (message.Role == ChatRole.System || message.Role == ChatRole.Developer) continue;

                string messageText = message.GetText();

                if (message.Role == ChatRole.User)
                {
                    runResults.ConversationMessages.Add(new() { Message = messageText, MessageType = ThreadConversationMessageType.User });
                }
                else if (message.Role == ChatRole.Assistant)
                {
                    var normalizedAssistant = NormalizeAssistantText(messageText);
                    runResults.ConversationMessages.Add(new() { Message = normalizedAssistant, MessageType = ThreadConversationMessageType.Assistant });
                }
                else if (message.Role == ChatRole.Tool)
                {
                    runResults.ConversationMessages.Add(new() { Message = messageText, MessageType = ThreadConversationMessageType.Tool });
                }
            }

            if (response.Usage != null)
            {
                runResults.Usage = new()
                {
                    CompletionTokens = response.Usage.CompletionTokens,
                    PromptTokens = response.Usage.PromptTokens ?? 0,
                    CachedPromptTokens = response.Usage.PromptTokensDetails?.CachedTokens ?? 0,
                    TotalTokens = response.Usage.TotalTokens ?? 0
                };
            }

            return runResults;
        }

        /// <summary>
        /// Executes tool calls and returns any files created/modified by the tools.
        /// </summary>
        /// <returns>Tuple of (NewFiles, ModifiedFiles) containing CWD-relative paths.</returns>
        public static async Task<(List<string> NewFiles, List<string> ModifiedFiles)> DoToolCalls(
            AssistantDefinition assistantDef,
            IReadOnlyList<ChatToolCall> toolCalls,
            List<ChatMessage> messages,
            IReadOnlyDictionary<string, string>? externalAuthTokens = null,
            string? oAuthUserAccessToken = null,
            HttpClient? httpClient = null,
            MessageAddedEventHandler? messageAdded = null,
            InvocationContext? ctx = null,
            CancellationToken cancellationToken = default)
        {
            var assistantName = assistantDef.Name!;

            if (ctx == null) throw new ArgumentNullException(nameof(ctx), "InvocationContext is required for tool calls");
            var invocationContext = ctx;

            await EnsureRequestBuilderCache(assistantName);

            var cacheKey = GenerateRequestBuilderCacheKey(assistantName);
            if (!RequestBuilderCache.TryGetValue(cacheKey, out var builders)) throw new Exception($"No request builders found for {assistantName}");

            var toolCallTasks = new List<Task<ToolOutput>>();
            var executableToolCalls = new List<ChatToolCall>();

            foreach (var requiredOutput in toolCalls)
            {
                if (!requiredOutput.IsFunction) continue;
                var toolCallId = requiredOutput.Id;
                var toolName = requiredOutput.Function.Name;
                var parameters = requiredOutput.Function.Arguments;
                if (builders.TryGetValue(toolName, out ToolCaller? tool))
                {
                    var builder = tool.Clone();
                    if (builder.ActionType == ActionType.ClientHandled)
                    {
                        // Skip client-handled tools in server execution path
                        continue;
                    }

                    builder.Params = JsonSerializer.Deserialize<Dictionary<string, object>>(parameters.ToString());

                    // Fill in any missing required parameters using defaults from the schema
                    builder.AddMissingRequiredParamsFromSchema();

                    // Inject notebook/project context for known context tools OR for local crew-bridge operations
                    var requiresContext = RequiresNotebookContext(builder.Path)
                        || (builder.ActionType == ActionType.LocalFunction
                            && string.Equals(builder.Path, "AntRunner.Chat.Agent.Invoke", StringComparison.Ordinal));
                    if (requiresContext && ctx != null)
                    {
                        builder.Params ??= [];

                        // For Agent.Invoke, inject the InvocationContext with TriggeringToolCallId set
                        if (builder.ActionType == ActionType.LocalFunction
                            && string.Equals(builder.Path, "AntRunner.Chat.Agent.Invoke", StringComparison.Ordinal))
                        {
                            // Create a new context with the triggering tool call ID for invocation tracking
                            var nestedCtx = ctx with { TriggeringToolCallId = toolCallId, RunId = null };
                            builder.Params["context"] = nestedCtx;
                        }
                        else
                        {
                            // Inject isolated InvocationContext for parallel tool call safety
                            // Each tool call gets its own context copy so RunId mutations don't cross-contaminate
                            var isolatedCtx = ctx with { RunId = null };
                            builder.Params["context"] = isolatedCtx;
                        }

                        // For SearchAssistantFiles and skills tools, inject the AssistantDefinition
                        if (toolName is "SearchAssistantFiles" or "skills_list" or "skills_read")
                        {
                            builder.Params["assistantDefinition"] = assistantDef;
                        }
                    }

                    var task = Task.Run(async () =>
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            return CreateCancelledToolOutput(requiredOutput.Id);
                        }

                        TryReportToolActivity(ctx, toolName, toolCallId);

                        string output;
                        List<VisionAttachment>? visionAttachments = null;
                        if (builder.ActionType == ActionType.WebApi)
                        {
                            string responseContent;
                            try
                            {
                                var resolvedOAuthToken = ResolveOAuthAccessTokenForTool(
                                    builder,
                                    externalAuthTokens,
                                    oAuthUserAccessToken);
                                var response = await builder.ExecuteWebApiAsync(
                                    resolvedOAuthToken,
                                    httpClient ?? _httpClient,
                                    cancellationToken);
                                responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                return CreateCancelledToolOutput(requiredOutput.Id);
                            }
                            catch (AntRunner.ToolCalling.Functions.ToolCaller.MissingAssistantAuthException)
                            {
                                // Bubble up a friendly, actionable message and stop the call
                                return new ToolOutput
                                {
                                    Output = "This tool requires an API key for this host, but it isn't set. Open Guide Builder → Auth and provide the required value. Until then this API cannot be used.",
                                    ToolCallId = requiredOutput.Id
                                };
                            }
                            catch (HttpRequestException ex)
                            {
                                return new ToolOutput
                                {
                                    Output = $"Service unavailable. The API could not be reached: {ex.Message}",
                                    ToolCallId = requiredOutput.Id
                                };
                            }
                            catch (TaskCanceledException ex) when (ex.InnerException is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
                            {
                                return new ToolOutput
                                {
                                    Output = "Service unavailable. The request to the API timed out.",
                                    ToolCallId = requiredOutput.Id
                                };
                            }

                            if (builder.ResponseSchemas.TryGetValue("200", out var schemaJson))
                            {
                                try
                                {
                                    var contentJson = JsonDocument.Parse(responseContent).RootElement;

                                    var filteredJson = ChatRunnerUtils.FilterJsonBySchema(contentJson, schemaJson);
                                    output = filteredJson.GetRawText();
                                }
                                catch
                                {
                                    output = responseContent;
                                }
                            }
                            else
                            {
                                output = responseContent;
                            }
                        }
                        else if (builder.ActionType == ActionType.McpApi)
                        {
                            try
                            {
                                output = await ExecuteMcpApiToolStaticAsync(
                                    assistantName,
                                    builder.Operation,
                                    builder.BaseUrl,
                                    builder.Path,
                                    builder.MethodSchema,
                                    builder.Params,
                                    invocationContext,
                                    cancellationToken);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                return CreateCancelledToolOutput(requiredOutput.Id);
                            }
                            catch (Exception ex)
                            {
                                output = $"ERROR: MCP tool execution failed: {ex.Message}";
                            }
                        }
                        else if (builder.ActionType == ActionType.McpSandbox)
                        {
                            try
                            {
                                output = await ExecuteMcpSandboxToolStaticAsync(
                                    assistantName,
                                    builder.Operation,
                                    builder.BaseUrl,
                                    builder.Path,
                                    builder.MethodSchema,
                                    builder.Params,
                                    invocationContext,
                                    cancellationToken);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                return CreateCancelledToolOutput(requiredOutput.Id);
                            }
                            catch (Exception ex)
                            {
                                output = $"ERROR: MCP sandbox tool execution failed: {ex.Message}";
                            }
                        }
                        else if (builder.ActionType == ActionType.SandboxHandled)
                        {
                            // Execute sandbox tool via SandboxToolService
                            try
                            {
                                // ctx is validated non-null at method entry (line 583)
                                if (ctx == null)
                                {
                                    return new ToolOutput
                                    {
                                        Output = "ERROR: InvocationContext is required for sandbox tool execution.",
                                        ToolCallId = requiredOutput.Id
                                    };
                                }

                                // Extract init script filename from URL: sandbox://init.py -> init.py
                                var initScriptFilename = ExtractSandboxInitFilename(builder.BaseUrl);

                                // Function name is the operationId (matches builder.Operation)
                                var functionName = builder.Operation;

                                // Inject context if not already present
                                builder.Params ??= [];
                                var isolatedCtx = ctx with { RunId = null };
                                builder.Params["context"] = isolatedCtx;

                                // Execute the sandbox tool (calls static method that resolves service via DI)
                                var sandboxResult = await ExecuteSandboxToolStaticAsync(
                                    toolName,
                                    functionName,
                                    builder.Params,
                                    initScriptFilename,
                                    assistantDef.Name!,
                                    isolatedCtx,
                                    cancellationToken);

                                output = SerializeToolResult(sandboxResult);
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                return CreateCancelledToolOutput(requiredOutput.Id);
                            }
                            catch (Exception ex)
                            {
                                output = $"ERROR: Sandbox tool execution failed: {ex.Message}";
                            }
                        }
                        else
                        {
                            try
                            {
                                var toolResult = await builder.ExecuteLocalFunctionAsync(cancellationToken);
                                if (toolResult is VisionToolResult visionResult)
                                {
                                    // Keep image bytes out of the tool-result text: the model-facing
                                    // Output is the tool text, and Attachments ride the ToolOutput side
                                    // channel so the run loop can compose the synthetic bridge +
                                    // user-attachment sequence (see MessageComposer).
                                    output = visionResult.Output;
                                    visionAttachments = visionResult.Attachments.ToList();
                                }
                                else if (toolResult != null)
                                {
                                    output = SerializeToolResult(toolResult);
                                }
                                else
                                {
                                    output = "Operation completed successfully";
                                }
                            }
                            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                            {
                                return CreateCancelledToolOutput(requiredOutput.Id);
                            }
                            catch (Exception ex) when (IsFatalChatRunException(ex))
                            {
                                // A nested inference timeout must terminate the parent conversation.
                                // Returning it as tool output would allow the parent run to keep processing.
                                throw;
                            }
                            catch (ChatConversationException ex) when (ex.ChatRunOutput != null)
                            {
                                // A nested agent can fail after a tool has already created files.
                                // Keep the failure visible while preserving those structured side effects.
                                output = SerializeToolResult(new ScriptExecutionResult
                                {
                                    StandardOutput = ex.ChatRunOutput.LastMessage,
                                    StandardError = $"ERROR: {ex.Message}",
                                    NewFiles = ex.ChatRunOutput.NewFiles,
                                    ModifiedFiles = ex.ChatRunOutput.ModifiedFiles
                                });
                            }
                            catch (Exception ex)
                            {
                                output = $"ERROR: {ex.Message}";
                            }
                        }

                        // Tool call usage: Only record here for agent invocations (CurrentInvocationId set).
                        // Regular conversation tool calls are recorded by ConversationService finalization.
                        try
                        {
                            if (ctx?.CurrentInvocationId != null)
                            {
                                var functionName = requiredOutput.Function!.Name;
                                var metadataJson = JsonSerializer.Serialize(new
                                {
                                    toolCallId = requiredOutput.Id,
                                    arguments = requiredOutput.Function.Arguments
                                });

                                // Record the tool call itself, attributed to the AgentInvocation.
                                ChatUsage.RecordToolCall(
                                    projectId: ctx.ProjectId,
                                    notebookId: ctx.NotebookId,
                                    conversationId: ctx.ConversationId,
                                    functionName: functionName,
                                    assistantId: assistantDef.Id,
                                    agentInvocationId: ctx.CurrentInvocationId,
                                    metadata: metadataJson);

                                // For image-generation tools, also record ImageGeneration usage so that
                                // the cost is attributed directly to the AgentInvocation rather than
                                // only to the outer notebook conversation message.
                                var isImageTool =
                                    string.Equals(functionName, "generate_image", StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(functionName, "MakeImageFromImage", StringComparison.OrdinalIgnoreCase);

                                if (isImageTool)
                                {
                                    ChatUsage.RecordImageGeneration(
                                        projectId: ctx.ProjectId,
                                        notebookId: ctx.NotebookId,
                                        conversationId: ctx.ConversationId,
                                        imageCount: 1,
                                        bytes: 0,
                                        assistantId: assistantDef.Id,
                                        agentInvocationId: ctx.CurrentInvocationId,
                                        notebookConversationMessageId: null,
                                        metadata: metadataJson);
                                }
                            }
                        }
                        catch
                        {
                            // Non-fatal usage logging failure should never abort tool execution.
                        }

                        return new ToolOutput()
                        {
                            Output = output,
                            ToolCallId = requiredOutput.Id,
                            Attachments = visionAttachments
                        };
                    }, cancellationToken);

                    toolCallTasks.Add(task);
                    executableToolCalls.Add(requiredOutput);
                }
                else
                {
                    var task = Task.Run(() =>
                    {
                        Logger.LogError("No request builder found for {ToolName}", toolName);
                        return new ToolOutput()
                        {
                            Output = $"ERROR: {toolName} is not a valid tool.",
                            ToolCallId = requiredOutput.Id
                        };
                    });
                    toolCallTasks.Add(task);
                    executableToolCalls.Add(requiredOutput);
                }
            }

            // Collect all files from tool outputs (always, for bubbling up to parent)
            var allNewFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allModifiedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (toolCallTasks.Count > 0)
            {
                ToolOutput[] toolOutputs;
                var allToolOutputsTask = Task.WhenAll(toolCallTasks);
                if (cancellationToken.IsCancellationRequested)
                {
                    toolOutputs = await CollectToolOutputsAfterCancelAsync(toolCallTasks, executableToolCalls);
                }
                else
                {
                    var cancellationTask = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    var completedTask = await Task.WhenAny(allToolOutputsTask, cancellationTask);
                    if (completedTask == allToolOutputsTask && !cancellationToken.IsCancellationRequested)
                    {
                        toolOutputs = await allToolOutputsTask;
                    }
                    else
                    {
                        // Do not wait for a tool that ignored cancellation. Individual tool tasks
                        // are given a bounded drain window and unresolved calls become explicit
                        // cancellation ERROR results before the turn is terminalized.
                        toolOutputs = await CollectToolOutputsAfterCancelAsync(toolCallTasks, executableToolCalls);
                    }
                }

                foreach (var toolCall in executableToolCalls)
                {
                    if (!toolCall.IsFunction) continue;
                    var id = toolCall.Id;
                    var toolOutput = toolOutputs.FirstOrDefault(to => to.ToolCallId == id)
                        ?? CreateCancelledToolOutput(id);
                    var truncation = ToolOutputTruncator.Truncate(
                        toolOutput.Output,
                        toolCall.Function.Name);
                    if (truncation.WasTruncated)
                    {
                        Logger.LogWarning(
                            "Tool output truncated before sending to model. Function={Function}, ToolCallId={ToolCallId}, OriginalChars={OriginalChars}, LimitChars={LimitChars}.",
                            toolCall.Function.Name,
                            toolCall.Id,
                            truncation.OriginalLength,
                            ToolOutputTruncator.MaxCharacters);
                    }
                    messages.Add(new ChatMessage(id, toolCall.Function.Name, [new ChatContent(truncation.Output ?? string.Empty)]));
                    messageAdded?.Invoke(null, new MessageAddedEventArgs(messages.Last().Role.ToString(), messages.Last().GetText(), toolCall.Id, toolCall.Function.Name, toolCall.Function.Arguments.ToString()));
                }

                // Compose the synthetic bridge + user-attachment message for tool calls that
                // produced image attachments. All tool-result messages for the batch have already
                // been appended above, so this yields the calibrated
                // [tool result(s) ..., assistant bridge, user attachment] ordering (R3).
                var batchAttachments = toolOutputs
                    .SelectMany(to => to.Attachments ?? [])
                    .ToList();
                if (batchAttachments.Count > 0)
                {
                    var (bridge, attachmentMessage) = MessageComposer.ComposeAttachmentSequence(batchAttachments);
                    messages.Add(bridge);
                    messages.Add(attachmentMessage);
                    // OrderIndex must be unique per message (unique index on MessageAttachments),
                    // so enumerate rather than use a constant: a batch can carry up to four images.
                    var attachmentRefs = batchAttachments
                        .Select((a, i) => new SyntheticAttachmentRef(a.NotebookFileId, a.SourcePath, i))
                        .ToList();
                    if (messageAdded != null)
                    {
                        messageAdded(null, new MessageAddedEventArgs(
                            "assistant",
                            bridge.GetText(),
                            isSynthetic: true));
                        messageAdded(null, new MessageAddedEventArgs(
                            "user",
                            attachmentMessage.GetText(),
                            isSynthetic: true,
                            attachments: attachmentRefs));
                    }
                }

                // Extract file lists from all tool outputs
                foreach (var toolOutput in toolOutputs)
                {
                    if (string.IsNullOrEmpty(toolOutput.Output)) continue;

                    // Try to parse as ScriptExecutionResult to get file lists directly
                    try
                    {
                        var result = JsonSerializer.Deserialize<ScriptExecutionResult>(toolOutput.Output, ScriptExecutionResultJsonOptions);
                        if (result?.NewFiles != null)
                        {
                            foreach (var f in result.NewFiles) allNewFiles.Add(f);
                        }
                        if (result?.ModifiedFiles != null)
                        {
                            foreach (var f in result.ModifiedFiles) allModifiedFiles.Add(f);
                        }
                    }
                    catch { /* Not a ScriptExecutionResult, skip */ }
                }

                // Emit consolidated file-change system message (deduplicated per conversation)
                if (ctx != null && AssistantHasFilesContextOption(assistantDef))
                {
                    try
                    {
                        var set = ConversationFileAnnouncements.GetOrAdd(ctx.ConversationId, _ => new());
                        var freshNew = allNewFiles.Where(f => set.TryAdd(f, 0)).ToList();
                        var freshModified = allModifiedFiles.Where(f => set.TryAdd(f, 0)).ToList();

                        if (freshNew.Count > 0 || freshModified.Count > 0)
                        {
                            var payload = FormatFileChangesConsole(freshNew, freshModified);
                            messages.Add(new ChatMessage(ChatRole.System, payload));
                            messageAdded?.Invoke(null, new MessageAddedEventArgs("system", payload));
                        }
                    }
                    catch { /* non-fatal */ }
                }

                // After tool results (including cancel ERROR outputs) are persisted into the run,
                // surface cancellation so the turn terminals instead of continuing to the next LLM round.
                cancellationToken.ThrowIfCancellationRequested();
            }

            return (allNewFiles.ToList(), allModifiedFiles.ToList());
        }

        private static ToolOutput CreateCancelledToolOutput(string toolCallId) =>
            new()
            {
                Output = "ERROR: Operation was cancelled",
                ToolCallId = toolCallId
            };

        private static readonly TimeSpan CancelledToolOutputTimeout = TimeSpan.FromSeconds(1);

        private static async Task<ToolOutput[]> CollectToolOutputsAfterCancelAsync(
            List<Task<ToolOutput>> toolCallTasks,
            List<ChatToolCall> executableToolCalls)
        {
            var outputTasks = toolCallTasks.Select((task, index) =>
                CollectToolOutputAfterCancelAsync(task, executableToolCalls[index]));
            return await Task.WhenAll(outputTasks);
        }

        private static async Task<ToolOutput> CollectToolOutputAfterCancelAsync(
            Task<ToolOutput> task,
            ChatToolCall toolCall)
        {
            try
            {
                return await task.WaitAsync(CancelledToolOutputTimeout);
            }
            catch (TimeoutException)
            {
                Logger.LogWarning(
                    "Tool did not produce a cancellation result within {Timeout}; synthesizing a cancelled result. ToolCallId={ToolCallId}",
                    CancelledToolOutputTimeout,
                    toolCall.Id);
                ObserveToolTaskFault(task);
                return CreateCancelledToolOutput(toolCall.Id);
            }
            catch (OperationCanceledException)
            {
                return CreateCancelledToolOutput(toolCall.Id);
            }
            catch (Exception)
            {
                return CreateCancelledToolOutput(toolCall.Id);
            }
        }

        private static void ObserveToolTaskFault(Task<ToolOutput> task)
        {
            _ = task.ContinueWith(
                completed => _ = completed.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private static string? ResolveOAuthAccessTokenForTool(
            ToolCaller builder,
            IReadOnlyDictionary<string, string>? externalAuthTokens,
            string? defaultToken)
        {
            if (!builder.OAuth || externalAuthTokens == null || externalAuthTokens.Count == 0)
            {
                return defaultToken;
            }

            foreach (var authority in GetAuthorityCandidates(builder.BaseUrl))
            {
                foreach (var kv in externalAuthTokens)
                {
                    if (string.Equals(kv.Key, authority, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Value;
                    }
                }
            }

            return defaultToken;
        }

        private static IEnumerable<string> GetAuthorityCandidates(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                yield break;
            }

            if (!TryParseAbsoluteUri(baseUrl, out var uri))
            {
                yield break;
            }

            if (!string.IsNullOrWhiteSpace(uri.Authority))
            {
                yield return uri.Authority;
            }

            if (!string.IsNullOrWhiteSpace(uri.Host))
            {
                yield return uri.Host;
            }
        }

        private static bool TryParseAbsoluteUri(string raw, out Uri uri)
        {
            if (Uri.TryCreate(raw, UriKind.Absolute, out uri!))
            {
                return true;
            }

            if (!raw.Contains("://", StringComparison.Ordinal)
                && Uri.TryCreate($"https://{raw}", UriKind.Absolute, out uri!))
            {
                return true;
            }

            uri = null!;
            return false;
        }

        static async Task EnsureRequestBuilderCache(string assistantName)
        {
            var cacheKey = GenerateRequestBuilderCacheKey(assistantName);
            if (RequestBuilderCache.ContainsKey(cacheKey))
            {
                return;
            }

            var cacheGeneration = RequestBuilderCacheGenerations.GetOrAdd(cacheKey, 0);
            Dictionary<string, ToolCaller> assistantRequestBuilders = [];

            // Try to get OpenAPI schemas from database first
            var storageMetadata = await AssistantDefinitionFiles.GetAssistantComplete(assistantName);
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
                        : await ToolCaller.GetToolCallers(spec, assistantName);

                    foreach (var tool in requestBuilders.Keys)
                    {
                        assistantRequestBuilders[tool] = requestBuilders[tool];
                    }
                }
            }

            // Inject annotated tool builders dynamically based on assistant's tool list
            // This replaces all the hardcoded if blocks with a unified annotation-driven approach
            var assistantDef = await AssistantUtility.GetAssistantCreateRequest(assistantName);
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
                                var requestBuilders = await ToolCaller.GetToolCallers(validationResult.Spec, assistantName);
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
            await TryRegisterRegisteredToolBuilder(
                ConversationRecallToolName, assistantName, assistantRequestBuilders);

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
                        var crewAssistant = await AssistantUtility.GetAssistantCreateRequest(crewName);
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
                            var bridgeRequestBuilders = await ToolCaller.GetToolCallers(spec, assistantName);
                            foreach (var tool in bridgeRequestBuilders.Keys)
                            {
                                // Add crew-bridge tools for this Guide assistant
                                assistantRequestBuilders[tool] = bridgeRequestBuilders[tool];
                            }
                        }
                    }
                }
            }

            if (RequestBuilderCacheGenerations.TryGetValue(cacheKey, out var currentGeneration)
                && currentGeneration == cacheGeneration)
            {
                RequestBuilderCache[cacheKey] = assistantRequestBuilders;
            }
        }

        /// <summary>
        /// Determines if a tool requires notebook context parameters to be injected.
        /// Uses the ToolContractRegistry to check for RequiresNotebookContext attribute.
        /// </summary>
        /// <param name="path">The fully qualified method path</param>
        /// <returns>True if the tool requires notebook context parameters</returns>
        private static bool RequiresNotebookContext(string path)
        {
            // First check if we have a direct path match in the registry
            var contract = ToolContractRegistry.GetContract(path);
            return contract.RequiresNotebookContext;
        }

        private static readonly JsonSerializerOptions ScriptExecutionResultJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private static string SerializeToolResult(object toolResult) =>
            toolResult is ScriptExecutionResult scriptResult
                ? JsonSerializer.Serialize(scriptResult.ForToolCall(), ScriptExecutionResultJsonOptions)
                : JsonSerializer.Serialize(toolResult);

        private static IReadOnlyDictionary<string, JsonElement> ResolveExecutionParameters(
            ResolvedExecutionPolicy policy)
        {
            return policy.Parameters;
        }

        private static string? TryGetStringParameter(IReadOnlyDictionary<string, JsonElement> parameters, string key)
        {
            if (!parameters.TryGetValue(key, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                var raw = value.GetString();
                return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
            }

            return null;
        }

        private static IReadOnlyDictionary<string, double>? BuildSamplingParameters(IReadOnlyDictionary<string, JsonElement> parameters)
        {
            Dictionary<string, double>? sampling = null;
            foreach (var (key, value) in parameters)
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number))
                {
                    continue;
                }

                sampling ??= new Dictionary<string, double>(StringComparer.Ordinal);
                sampling[key] = number;
            }

            return sampling;
        }

        private static async Task<string?> ResolveReasoningEffortAsync(
            string? modelId,
            string? reasoningEffort,
            CancellationToken token)
        {
            return await DatabaseStorage.ResolveModelReasoningEffortAsync(modelId, reasoningEffort, token);
        }

        private static void TryReportToolActivity(InvocationContext? context, string toolName, string toolCallId)
        {
            try
            {
                context?.ToolActivitySink?.Invoke(new ToolActivityUpdate(
                    NormalizeToolActivityName(toolName),
                    "running",
                    toolCallId,
                    context.CurrentInvocationId,
                    context.InvocationDepth,
                    "tool_call",
                    DateTime.UtcNow));
            }
            catch
            {
                // Activity metadata must not affect tool execution.
            }
        }

        private static string NormalizeToolActivityName(string toolName)
        {
            return string.Equals(toolName, "GetContentFromUrl", StringComparison.OrdinalIgnoreCase)
                ? "ReadWeb"
                : toolName;
        }

        /// <summary>
        /// Extracts the initialization script filename from a sandbox:// URL.
        /// Example: "sandbox://init.py" -> "init.py"
        /// </summary>
        private static string ExtractSandboxInitFilename(string baseUrl)
        {
            // sandbox://init.py -> extract "init.py"
            var uri = new Uri(baseUrl);
            // The host portion contains the filename in sandbox:// URLs
            var filename = uri.Host;
            // If there's a path, append it (in case of sandbox://folder/init.py format)
            if (!string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/")
            {
                filename = uri.AbsolutePath.TrimStart('/');
            }
            return filename;
        }

        /// <summary>
        /// Executes a sandbox tool via the static SandboxToolService method.
        /// This is a bridge from the AntRunner.Chat library to GuideAntsApi services.
        /// </summary>
        private static async Task<ScriptExecutionResult> ExecuteSandboxToolStaticAsync(
            string toolName,
            string functionName,
            Dictionary<string, object> parameters,
            string initializationScriptFilename,
            string assistantName,
            InvocationContext context,
            CancellationToken cancellationToken = default)
        {
            // Remove the injected context from parameters before passing to sandbox
            // (the sandbox service will use it internally, not pass to Python)
            var paramsForPython = new Dictionary<string, object>(parameters);
            paramsForPython.Remove("context");
            paramsForPython.Remove("assistantDefinition");

            // Use reflection to call the static method on SandboxToolService
            // This avoids a circular reference between AntRunner.Chat and GuideAntsApi
            var serviceType = Type.GetType("GuideAntsApi.Services.SandboxToolService, GuideAntsApi");
            if (serviceType == null)
            {
                return new ScriptExecutionResult
                {
                    StandardOutput = string.Empty,
                    StandardError = "ERROR: SandboxToolService not found. Ensure GuideAntsApi is properly referenced."
                };
            }

            var method = serviceType.GetMethod(
                "ExecuteSandboxTool",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                binder: null,
                types:
                [
                    typeof(string),
                    typeof(string),
                    typeof(Dictionary<string, object>),
                    typeof(string),
                    typeof(string),
                    typeof(InvocationContext),
                    typeof(CancellationToken)
                ],
                modifiers: null);
            if (method == null)
            {
                return new ScriptExecutionResult
                {
                    StandardOutput = string.Empty,
                    StandardError = "ERROR: ExecuteSandboxTool method not found on SandboxToolService."
                };
            }

            try
            {
                if (method.Invoke(
                        null,
                        [toolName, functionName, paramsForPython, initializationScriptFilename, assistantName, context, cancellationToken])
                    is not Task<ScriptExecutionResult> task)
                {
                    return new ScriptExecutionResult
                    {
                        StandardOutput = string.Empty,
                        StandardError = "ERROR: ExecuteSandboxTool did not return expected Task type."
                    };
                }

                return await task;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (System.Reflection.TargetInvocationException ex)
                when (ex.InnerException is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw ex.InnerException;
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

        /// <summary>
        /// Executes an MCP API tool via the static McpToolExecutionBridge method.
        /// This is a bridge from the AntRunner.Chat library to GuideAntsApi services.
        /// </summary>
        private static async Task<string> ExecuteMcpApiToolStaticAsync(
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

            var serviceType = Type.GetType("GuideAntsApi.Services.Mcp.McpToolExecutionBridge, GuideAntsApi");
            if (serviceType == null)
            {
                return "ERROR: McpToolExecutionBridge not found. Ensure GuideAntsApi is properly referenced.";
            }

            var method = serviceType.GetMethod(
                "ExecuteMcpApiTool",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (method == null)
            {
                return "ERROR: ExecuteMcpApiTool method not found on McpToolExecutionBridge.";
            }

            try
            {
                if (method.Invoke(null, [assistantName, operationId, mcpServerUrl, toolPath, methodSchema, paramsForMcp, context, cancellationToken])
                    is not Task<string> task)
                {
                    return "ERROR: ExecuteMcpApiTool did not return expected Task type.";
                }

                return await task;
            }
            catch (Exception ex)
            {
                return $"ERROR: Failed to invoke MCP tool: {ex.InnerException?.Message ?? ex.Message}";
            }
        }

        /// <summary>
        /// Executes an MCP sandbox subprocess tool via the static McpToolExecutionBridge method.
        /// </summary>
        private static async Task<string> ExecuteMcpSandboxToolStaticAsync(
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

            var serviceType = Type.GetType("GuideAntsApi.Services.Mcp.McpToolExecutionBridge, GuideAntsApi");
            if (serviceType == null)
            {
                return "ERROR: McpToolExecutionBridge not found. Ensure GuideAntsApi is properly referenced.";
            }

            var method = serviceType.GetMethod(
                "ExecuteMcpSandboxTool",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (method == null)
            {
                return "ERROR: ExecuteMcpSandboxTool method not found on McpToolExecutionBridge.";
            }

            try
            {
                if (method.Invoke(null, [assistantName, operationId, mcpServerUrl, toolPath, methodSchema, paramsForMcp, context, cancellationToken])
                    is not Task<string> task)
                {
                    return "ERROR: ExecuteMcpSandboxTool did not return expected Task type.";
                }

                return await task;
            }
            catch (Exception ex)
            {
                return $"ERROR: Failed to invoke MCP sandbox tool: {ex.InnerException?.Message ?? ex.Message}";
            }
        }
    }
}
