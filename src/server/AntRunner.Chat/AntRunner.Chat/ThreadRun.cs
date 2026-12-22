using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.Functions;
using AntRunner.Chat.Abstractions;
using Microsoft.Extensions.Logging;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AntRunner.Chat
{
    /// <summary>
    /// Internal execution engine for running assistant threads.
    /// Extracted from ChatRunner to centralize execution logic.
    /// Refactored into a facade + round loop; the heavy lifting lives in the
    /// single-responsibility types next to this file (ChatRunRequestSeeder,
    /// StreamingCompletionRunner, ToolCallExecutor, ToolLimitCoordinator, ...).
    /// </summary>
    public static class ThreadRun
    {
        /// <summary>
        /// Must stay under the <c>AntRunner.Chat</c> prefix so Settings → Telemetry
        /// (<c>AntRunnerChat</c>) controls these logs.
        /// </summary>
        public const string DiagnosticsCategory = "AntRunner.Chat.ThreadRun";

        /// <summary>
        /// Operation id of the recall tool injected per run when a conversation has a compaction
        /// boundary. Never present in an assistant's persisted tool list.
        /// </summary>
        internal const string ConversationRecallToolName = "conversation_recall";

        private static ILogger Logger => ChatDiagnostics.CreateLogger(DiagnosticsCategory);

        internal static readonly AssistantRequestBuilderCache RequestBuilders = new();

        /// <summary>
        /// Clears the RequestBuilderCache for a specific assistant.
        /// Call this when an assistant's OpenAPI schemas are updated to force reload from database.
        /// </summary>
        /// <param name="assistantName">The name of the assistant to clear</param>
        public static void ClearRequestBuilderCache(string assistantName, Guid? teamId = null) =>
            RequestBuilders.Clear(assistantName, teamId);

        /// <summary>
        /// Clears all cached request builders.
        /// Useful for testing or when bulk updates are made to assistants.
        /// </summary>
        public static void ClearAllRequestBuilderCache() =>
            RequestBuilders.ClearAll();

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

            // Invocation runs load the definition variant without the InvokeSubAgent tool,
            // which is what keeps subagent invocations exactly one level deep (FR-5, D-5).
            var includeSubAgentTool = !isAgentInvocation;
            var assistantDef = await AssistantUtility.GetAssistantCreateRequest(options.AssistantName, includeSubAgentTool, ctx.TeamId) ?? throw new Exception($"Can't find assistant definition for '{options.AssistantName}'");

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
            var resolvedParameterBag = RunParameterResolver.ResolveExecutionParameters(options.ExecutionPolicy);
            var requestedReasoningEffort = RunParameterResolver.TryGetStringParameter(resolvedParameterBag, "reasoning_effort");
            // A guide using its own model takes the Direct/EmptyParameters branch in ChatModelResolver,
            // so the execution-policy bag carries no reasoning_effort. Fall back to the assistant/guide's
            // own persisted ReasoningEffort so the per-guide setting is honored -- without this the
            // request carries no effort and a model row's ThinkingControlJson defaultChoice wins every
            // turn. A global override (ChatDefaults) still wins because it populates the bag above.
            if (string.IsNullOrWhiteSpace(requestedReasoningEffort))
            {
                requestedReasoningEffort = assistantDef.ReasoningEffort;
            }
            var reasoningEffortParam = await RunParameterResolver.ResolveReasoningEffortAsync(
                resolvedModelId,
                requestedReasoningEffort,
                token);
            var samplingParams = RunParameterResolver.BuildSamplingParameters(resolvedParameterBag);

            // The client is created once per ExecuteAsync, before the round loop.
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

            var inputs = new RunInputs(
                options,
                assistantDef,
                clientFactory,
                api,
                httpClient,
                ctx,
                reasoningEffortParam,
                samplingParams,
                onMessage,
                onStream,
                onExternalToolCall,
                resumeWithoutNewUserMessage);

            var messages = ChatRunRequestSeeder.SeedMessages(inputs, previous, isAgentInvocation, contextMessage, tracedMessageAdded);
            traceCollector?.CaptureSeedMessages(RunTraceSnapshots.BuildMessageSnapshots(messages));

            var clientHandledToolNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var advertiser = new ChatRunToolAdvertiser(traceCollector);
            advertiser.AdvertiseAssistantTools(assistantDef);

            if (options.EnableConversationRecall)
            {
                advertiser.AdvertiseConversationRecall();
            }

            advertiser.AdvertiseClientTools(options.ClientToolDefinitions, clientHandledToolNames);
            advertiser.AdvertiseSkillsDiscoveryBlock(assistantDef);
            advertiser.CaptureToolDefinitions();

            var scope = new ToolCallScope(
                assistantDef,
                messages,
                tracedMessageAdded,
                ctx,
                options.ExternalAuthTokens,
                options.oAuthUserAccessToken,
                httpClient);

            var state = new RoundState { ContinueChat = true };

            return await RunLoopAsync(inputs, state, scope, advertiser, clientHandledToolNames, includeSubAgentTool, token);
        }

        /// <summary>
        /// The round loop: request → completion → tool dispatch → evaluator, plus the four
        /// terminal catch blocks. Loop control (RoundState) is owned here; extracted types
        /// receive explicit parameters and return outcomes.
        /// </summary>
        private static async Task<ChatRunOutput?> RunLoopAsync(
            RunInputs inputs,
            RoundState state,
            ToolCallScope scope,
            ChatRunToolAdvertiser advertiser,
            HashSet<string> clientHandledToolNames,
            bool includeSubAgentTool,
            CancellationToken token)
        {
            var options = inputs.Options;
            var assistantDef = inputs.AssistantDef;
            var api = inputs.Client;
            var ctx = inputs.InvocationContext;
            var traceCollector = options.TraceCollector;
            var tracedMessageAdded = scope.MessageAdded;
            var messages = scope.Messages;

            var limitCoordinator = new ToolLimitCoordinator(api, options);
            var evaluator = new EvaluatorRunner(opts => RunCoreAsync(opts, inputs, null, token));

            try
            {
                while (state.ContinueChat)
                {
                    token.ThrowIfCancellationRequested();
                    state.RoundIndex++;

                    if (ctx.ToolLimitState?.Phase >= LimitEscalationPhase.SoftBlocked)
                    {
                        ToolLimitCoordinator.EnsureRuntimeToolLimitOverrideMessage(messages, ctx.ToolLimitState, tracedMessageAdded);
                    }

                    string? toolChoice = null;
                    if (ctx.ToolLimitState?.Phase == LimitEscalationPhase.SoftBlocked && api.SupportsToolChoiceNone)
                    {
                        toolChoice = "none";
                        ctx.ToolLimitState = ctx.ToolLimitState with { Phase = LimitEscalationPhase.ToolChoiceNone };
                    }

                    // vLLM (and some OpenAI-compatible servers) reject "tools": [] — send null instead
                    var tools = advertiser.Tools;
                    if (tools?.Count == 0) tools = null;

                    var chatRequest = new ChatCompletionRequest(
                        messages,
                        tools: tools,
                        model: options.DeploymentId,
                        reasoningEffort: inputs.ReasoningEffort,
                        samplingParameters: inputs.SamplingParameters,
                        toolChoice: toolChoice);
                    var requestPromptChars = PromptTokenEstimator.CountChars(messages);
                    OutboundRequestLogger.LogOutboundChatRequest(state.RoundIndex, chatRequest);
                    traceCollector?.CaptureRoundRequest(
                        state.RoundIndex,
                        options.DeploymentId,
                        RunTraceSnapshots.BuildMessageSnapshots(messages),
                        advertiser.TraceTools);

                    // Context overflow fails cleanly -- no unwind, no retry, no message
                    // content ever mutated. ChatContextOverflowException propagates like any other
                    // exception; ConversationStreamEngine's outer catch surfaces it to the client as
                    // chat_context_overflow and still records the learned context window from it.
                    var response = await StreamingCompletionRunner.InvokeCompletionAsync(api, chatRequest, inputs.OnStream, token);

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
                        state.RoundIndex,
                        response.FirstChoice.FinishReason,
                        RunTraceSnapshots.BuildMessageSnapshot(response.FirstChoice.Message, toolCallJson));

                    if (response.Usage != null)
                    {
                        state.AccumulatedUsage = RoundUsageAccumulator.MergeRoundUsage(state.AccumulatedUsage, response.Usage, requestPromptChars);
                    }

                    var lastRole = messages.Last().Role;
                    var lastText = messages.Last().GetText();
                    if (lastRole == ChatRole.Assistant)
                    {
                        lastText = ChatRunResultFactory.NormalizeAssistantText(lastText);
                    }
                    tracedMessageAdded?.Invoke(null, new MessageAddedEventArgs(
                        lastRole.ToString(),
                        lastText,
                        null,
                        null,
                        toolCallJson));
                    state.Choice = response.FirstChoice;

                    switch (state.Choice.FinishReason)
                    {
                        case "stop":
                            state.ContinueChat = false;
                            break;
                        case "tool_calls":
                            {
                                // Partition tool calls into client-handled vs server-handled based on ActionType
                                await RequestBuilders.GetOrCreateAsync(assistantDef.Name!, includeSubAgentTool, ctx.TeamId);
                                if (!RequestBuilders.TryGet(assistantDef.Name!, out var buildersPartition, includeSubAgentTool, ctx.TeamId))
                                {
                                    buildersPartition = new Dictionary<string, ToolCaller>(StringComparer.OrdinalIgnoreCase);
                                }

                                var clientHandled = new List<ChatToolCall>();
                                var serverHandled = new List<ChatToolCall>();
                                foreach (var tc in state.Choice.Message.ToolCalls!)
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

                                    var (nextState, forceCompleted, _) = await limitCoordinator.HandleLimitHitAsync(
                                        limitState,
                                        state.Choice.Message.ToolCalls!,
                                        messages,
                                        batchToolCount,
                                        escalateToTier3,
                                        inputs.ReasoningEffort,
                                        inputs.SamplingParameters,
                                        tracedMessageAdded,
                                        token);

                                    ctx.ToolLimitState = nextState;
                                    if (forceCompleted)
                                    {
                                        state.Tier3ForceCompleted = true;
                                        state.ContinueChat = false;
                                    }
                                }
                                else if (clientHandled.Count > 0)
                                {
                                    // Emit client-handled subset to the host/client and pause the run
                                    traceCollector?.CaptureExternalToolCalls(state.RoundIndex, RunTraceSnapshots.BuildToolCallSnapshots(clientHandled));
                                    try
                                    {
                                        var json = JsonSerializer.Serialize(clientHandled);
                                        inputs.OnExternalToolCall?.Invoke(null, new ExternalToolCallEventArgs(json));
                                    }
                                    catch { /* non-fatal */ }

                                    if (limitState != null)
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(batchToolCount);
                                    }

                                    // Mark run results as pending client tool and end loop
                                    state.RunResults = ChatRunResultFactory.BuildRunResults(messages, response) ?? new ChatRunOutput { Messages = messages };
                                    RoundUsageAccumulator.CopyLastRoundUsage(state.AccumulatedUsage, state.RunResults);
                                    state.RunResults.Status = "pending_client_tool";
                                    state.ContinueChat = false;
                                }
                                else
                                {
                                    // No client tools → execute all tools as usual
                                    await RequestBuilders.GetOrCreateAsync(assistantDef.Name!, includeSubAgentTool, ctx.TeamId);
                                    var executor = new ToolCallExecutor(scope, StaticToolBridgeResolver.Instance, includeSubAgentTool);
                                    var (newFiles, modifiedFiles) = await executor.ExecuteAsync(serverHandled, token);
                                    foreach (var f in newFiles) state.AccumulatedNewFiles.Add(f);
                                    foreach (var f in modifiedFiles) state.AccumulatedModifiedFiles.Add(f);

                                    if (limitState != null)
                                    {
                                        ctx.ToolLimitState = limitState.AddToolCalls(serverHandled.Count);
                                    }
                                }
                            }
                            break;
                        case "length":
                            state.ContinueChat = false;
                            break;
                        case "function_call":
                            state.ContinueChat = false;
                            break;
                        default:
                            break;
                    }

                    if (!string.Equals(state.RunResults?.Status, "pending_client_tool", StringComparison.OrdinalIgnoreCase))
                    {
                        state.RunResults = ChatRunResultFactory.BuildRunResults(messages, response);
                        if (state.Tier3ForceCompleted)
                        {
                            state.RunResults!.Status = "stop";
                        }

                        if (state.AccumulatedUsage != null)
                        {
                            state.RunResults!.Usage = state.AccumulatedUsage;
                        }

                        // Preserve completed tool side effects before evaluator processing. If an
                        // evaluator fails, the partial result still reports files already created.
                        ChatRunResultFactory.ApplyAccumulatedFileChanges(
                            state.RunResults,
                            state.AccumulatedNewFiles,
                            state.AccumulatedModifiedFiles);
                    }

                    if (state.Choice.FinishReason == "stop" && !string.IsNullOrEmpty(options.Evaluator) && state.RunResults != null)
                    {
                        while (state.EvaluatorTurnCounter < 2)
                        {
                            if (!evaluator.TryBuildPrompt(state.RunResults, out var evaluatorInstructions))
                            {
                                break;
                            }

                            state.EvaluatorTurnCounter++;
                            var evaluatorOptions = new ChatRunOptions()
                            {
                                AssistantName = options.Evaluator,
                                Instructions = evaluatorInstructions,
                                // Keep evaluator calls on the already-resolved deployment path so
                                // global chat override/default semantics are applied consistently.
                                DeploymentId = options.DeploymentId,
                                ExecutionPolicy = options.ExecutionPolicy
                            };

                            var evaluatorOutput = await evaluator.EvaluateOnceAsync(
                                evaluatorOptions, inputs.HttpClient, ctx, token) ?? string.Empty;
                            if (!evaluatorOutput.Contains("End Conversation", StringComparison.OrdinalIgnoreCase))
                            {
                                messages.Add(new ChatMessage(ChatRole.User, evaluatorOutput));
                                state.ContinueChat = true;
                                break;
                            }
                        }
                    }
                }

                // Store accumulated files in the result for bubbling up to parent
                ChatRunResultFactory.ApplyAccumulatedFileChanges(
                    state.RunResults,
                    state.AccumulatedNewFiles,
                    state.AccumulatedModifiedFiles);

                traceCollector?.CaptureTerminalStatus(state.RunResults?.Status ?? (state.Choice?.FinishReason ?? "unknown"));
                return state.RunResults;
            }
            catch (Exception ex) when (ex is IChatPartialCompletionException)
            {
                var partialEx = (IChatPartialCompletionException)ex;
                traceCollector?.CaptureTerminalStatus(partialEx.TerminationStatus, ex.Message);
                if (partialEx.PartialResponse != null)
                {
                    ChatRunResultFactory.IncorporateCancelledStreamResponse(messages, ref state.AccumulatedUsage, partialEx.PartialResponse);
                }

                throw new ChatConversationException(
                    ex,
                    ChatRunResultFactory.CreateTerminatedException(
                        messages,
                        state.RunResults,
                        state.AccumulatedUsage,
                        state.AccumulatedNewFiles,
                        state.AccumulatedModifiedFiles,
                        partialEx.TerminationStatus));
            }
            catch (ChatStreamCancelledException streamEx)
            {
                traceCollector?.CaptureTerminalStatus("cancelled");
                ChatRunResultFactory.IncorporateCancelledStreamResponse(messages, ref state.AccumulatedUsage, streamEx.PartialResponse);
                throw ChatRunResultFactory.CreateCancelledException(
                    messages,
                    state.RunResults,
                    state.AccumulatedUsage,
                    state.AccumulatedNewFiles,
                    state.AccumulatedModifiedFiles);
            }
            catch (OperationCanceledException)
            {
                traceCollector?.CaptureTerminalStatus("cancelled");
                throw ChatRunResultFactory.CreateCancelledException(
                    messages,
                    state.RunResults,
                    state.AccumulatedUsage,
                    state.AccumulatedNewFiles,
                    state.AccumulatedModifiedFiles);
            }
            catch (Exception ex)
            {
                ChatRunResultFactory.ApplyAccumulatedFileChanges(
                    state.RunResults,
                    state.AccumulatedNewFiles,
                    state.AccumulatedModifiedFiles);
                traceCollector?.CaptureTerminalStatus("failed", ex.Message);
                throw new ChatConversationException(ex, state.RunResults);
            }
        }

        /// <summary>
        /// Engine entry for nested runs (the evaluator path binds here, never to the public
        /// facade, so there is no facade → engine → runner → facade cycle).
        /// </summary>
        private static Task<ChatRunOutput?> RunCoreAsync(
            ChatRunOptions options,
            RunInputs parent,
            List<ChatMessage>? previous,
            CancellationToken token) =>
            ExecuteAsync(
                options,
                parent.ClientFactory,
                previous,
                parent.HttpClient,
                // Evaluator runs must not stream or announce into the parent conversation:
                // pre-refactor this call passed onMessage: null, onStream: null (HEAD ThreadRun.cs:907).
                onMessage: null,
                onStream: null,
                parent.InvocationContext,
                token,
                isAgentInvocation: false);

        /// <summary>
        /// Executes tool calls and returns any files created/modified by the tools.
        /// Public entry path: builds the ToolCallScope and delegates to ToolCallExecutor.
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

            // A resumed deferred-server-tool turn is a top-level run, so it uses the
            // top-level definition variant (R-2, section 4.4).
            await RequestBuilders.GetOrCreateAsync(assistantName, includeSubAgentTool: true, ctx.TeamId);
            if (!RequestBuilders.TryGet(assistantName, out _, includeSubAgentTool: true, ctx.TeamId)) throw new Exception($"No request builders found for {assistantName}");
            // The executor's builder lookup uses the same top-level variant.

            var scope = new ToolCallScope(
                assistantDef,
                messages,
                messageAdded,
                ctx,
                externalAuthTokens,
                oAuthUserAccessToken,
                httpClient);

            var executor = new ToolCallExecutor(scope, StaticToolBridgeResolver.Instance, includeSubAgentTool: true);
            return await executor.ExecuteAsync(toolCalls, cancellationToken);
        }
    }
}

