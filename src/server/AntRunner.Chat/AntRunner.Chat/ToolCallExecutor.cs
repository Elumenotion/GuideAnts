using AntRunner.Chat.Abstractions;
using AntRunner.ToolCalling;
using AntRunner.ToolCalling.AssistantDefinitions;
using AntRunner.ToolCalling.Functions;
using Microsoft.Extensions.Logging;
using ScriptExecutionResult = AntRunner.ToolCalling.Functions.ScriptExecutionResult;

namespace AntRunner.Chat;

/// <summary>
/// Executes tool calls for one batch: prepares builders, dispatches one method per ActionType
/// arm, collects outputs (with bounded drain on cancellation), truncates, appends tool-result
/// messages, composes synthetic attachment sequences, and extracts file changes.
/// Extracted from ThreadRun. The MCP cancel arms
/// (catch OperationCanceledException when token cancelled) are dead code today because
/// StaticToolBridgeResolver's MCP methods never throw on cancellation -- they stay, dead and
/// commented, to preserve the exact tool-result text contract.
/// </summary>
internal sealed class ToolCallExecutor
{
    private static ILogger Logger => ChatDiagnostics.CreateLogger(ThreadRun.DiagnosticsCategory);

    static readonly HttpClient _httpClient = HttpClientUtility.Get();

    private static readonly TimeSpan CancelledToolOutputTimeout = TimeSpan.FromSeconds(1);

    private static readonly JsonSerializerOptions ScriptExecutionResultJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ToolCallScope _scope;
    private readonly IToolBridgeResolver _bridges;
    private readonly bool _includeSubAgentTool;

    internal ToolCallExecutor(ToolCallScope scope, IToolBridgeResolver bridges, bool includeSubAgentTool = true)
    {
        _scope = scope;
        _bridges = bridges;
        _includeSubAgentTool = includeSubAgentTool;
    }

    /// <summary>
    /// Executes tool calls and returns any files created/modified by the tools.
    /// </summary>
    /// <returns>Tuple of (NewFiles, ModifiedFiles) containing CWD-relative paths.</returns>
    internal async Task<(List<string> NewFiles, List<string> ModifiedFiles)> ExecuteAsync(
        IReadOnlyList<ChatToolCall> toolCalls,
        CancellationToken cancellationToken)
    {
        var scope = _scope;
        var assistantDef = scope.AssistantDef;
        var assistantName = assistantDef.Name!;
        var ctx = scope.Context;

        // The facade has already ensured the cache for this assistant before constructing us.
        if (!ThreadRun.RequestBuilders.TryGet(assistantName, out var builders, _includeSubAgentTool, ctx.TeamId))
            throw new Exception($"No request builders found for {assistantName}");

        var toolCallTasks = new List<Task<ToolOutput>>();
        var executableToolCalls = new List<ChatToolCall>();

        foreach (var requiredOutput in toolCalls)
        {
            if (!requiredOutput.IsFunction) continue;
            var toolCallId = requiredOutput.Id;
            var toolName = requiredOutput.Function.Name;
            var parameters = requiredOutput.Function.Arguments;

            if (!builders.TryGetValue(toolName, out ToolCaller? tool))
            {
                var missingTask = Task.Run(() =>
                {
                    Logger.LogError("No request builder found for {ToolName}", toolName);
                    return new ToolOutput()
                    {
                        Output = $"ERROR: {toolName} is not a valid tool.",
                        ToolCallId = requiredOutput.Id
                    };
                });
                toolCallTasks.Add(missingTask);
                executableToolCalls.Add(requiredOutput);
                continue;
            }

            if (!TryPrepareBuilder(tool, parameters, toolCallId, toolName, out var builder))
            {
                continue;
            }

            var task = Task.Run(async () =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return CreateCancelledToolOutput(requiredOutput.Id);
                }

                ToolActivityReporter.TryReport(ctx, toolName, toolCallId);

                string output;
                List<VisionAttachment>? visionAttachments = null;

                if (builder.ActionType == ActionType.WebApi)
                {
                    var webResult = await ExecuteWebApiCallAsync(builder, scope, requiredOutput, cancellationToken);
                    if (webResult.Cancelled)
                    {
                        return CreateCancelledToolOutput(requiredOutput.Id);
                    }
                    output = webResult.Text;
                }
                else if (builder.ActionType == ActionType.McpApi)
                {
                    try
                    {
                        output = await _bridges.ExecuteMcpApiToolAsync(
                            assistantName,
                            builder.Operation,
                            builder.BaseUrl,
                            builder.Path,
                            builder.MethodSchema,
                            builder.Params,
                            ctx,
                            cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Dead code today by contract: StaticToolBridgeResolver's MCP arms never
                        // throw (including on cancellation). Kept so the cancel text contract is
                        // unchanged if that contract ever changes.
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
                        output = await _bridges.ExecuteMcpSandboxToolAsync(
                            assistantName,
                            builder.Operation,
                            builder.BaseUrl,
                            builder.Path,
                            builder.MethodSchema,
                            builder.Params,
                            ctx,
                            cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // Dead code today by contract (see the McpApi arm above).
                        return CreateCancelledToolOutput(requiredOutput.Id);
                    }
                    catch (Exception ex)
                    {
                        output = $"ERROR: MCP sandbox tool execution failed: {ex.Message}";
                    }
                }
                else if (builder.ActionType == ActionType.SandboxHandled)
                {
                    // Execute sandbox tool via the configured ISandboxToolBridge
                    try
                    {
                        // ctx is validated non-null by the facade before the scope is built
                        var initScriptFilename = ExtractSandboxInitFilename(builder.BaseUrl);

                        // Function name is the operationId (matches builder.Operation)
                        var functionName = builder.Operation;

                        // Inject context if not already present
                        builder.Params ??= [];
                        var isolatedCtx = ctx with { RunId = null };
                        builder.Params["context"] = isolatedCtx;

                        // Execute the sandbox tool (resolves the configured bridge)
                        var sandboxResult = await _bridges.ExecuteSandboxToolAsync(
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
                    catch (Exception ex) when (ToolLimitCoordinator.IsFatalChatRunException(ex))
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
                RecordUsageForToolCall(ctx, assistantDef, requiredOutput);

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

            var (newFiles, modifiedFiles) = await AppendToolResultsAsync(toolOutputs, executableToolCalls, cancellationToken);
            foreach (var f in newFiles) allNewFiles.Add(f);
            foreach (var f in modifiedFiles) allModifiedFiles.Add(f);
        }

        return (allNewFiles.ToList(), allModifiedFiles.ToList());
    }

    /// <summary>
    /// Clone + params + schema defaults + context injection. Returns false when the tool is
    /// client-handled and must be skipped in the server execution path.
    /// </summary>
    internal bool TryPrepareBuilder(
        ToolCaller tool,
        JsonElement parameters,
        string toolCallId,
        string toolName,
        out ToolCaller builder)
    {
        builder = tool.Clone();
        if (builder.ActionType == ActionType.ClientHandled)
        {
            // Skip client-handled tools in server execution path
            return false;
        }

        builder.Params = JsonSerializer.Deserialize<Dictionary<string, object>>(parameters.ToString());

        // Fill in any missing required parameters using defaults from the schema
        builder.AddMissingRequiredParamsFromSchema();

        var ctx = _scope.Context;

        // Inject notebook/project context for known context tools OR for local operations on the
        // AntRunner.Chat.Agent declaring type (Agent.Invoke and Agent.InvokeSubAgent, D-7).
        var isAgentMethod = builder.ActionType == ActionType.LocalFunction
            && builder.Path.StartsWith("AntRunner.Chat.Agent.", StringComparison.Ordinal);
        var requiresContext = RequiresNotebookContext(builder.Path) || isAgentMethod;
        if (requiresContext && ctx != null)
        {
            builder.Params ??= [];

            // For AntRunner.Chat.Agent methods, inject the InvocationContext with
            // TriggeringToolCallId set so the child's AgentInvocation records it (FR-4, D-7).
            if (isAgentMethod)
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
                builder.Params["assistantDefinition"] = _scope.AssistantDef;
            }
        }

        return true;
    }

    private static void RecordUsageForToolCall(
        InvocationContext ctx,
        AssistantDefinition assistantDef,
        ChatToolCall requiredOutput)
    {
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
    }

    /// <summary>
    /// Executes a WebApi tool call. Cancelled signals a cancelled call (the token was
    /// cancelled mid-flight); otherwise Text carries the model-facing output.
    /// </summary>
    private async Task<(bool Cancelled, string Text)> ExecuteWebApiCallAsync(
        ToolCaller builder,
        ToolCallScope scope,
        ChatToolCall requiredOutput,
        CancellationToken cancellationToken)
    {
        string responseContent;
        try
        {
            var resolvedOAuthToken = ToolAuthResolver.ResolveOAuthAccessTokenForTool(
                builder,
                scope.ExternalAuthTokens,
                scope.OAuthUserAccessToken);
            var response = await builder.ExecuteWebApiAsync(
                resolvedOAuthToken,
                scope.HttpClient ?? _httpClient,
                cancellationToken);
            responseContent = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (Cancelled: true, Text: string.Empty);
        }
        catch (AntRunner.ToolCalling.Functions.ToolCaller.MissingAssistantAuthException)
        {
            // Bubble up a friendly, actionable message and stop the call
            return (false, "This tool requires an API key for this host, but it isn't set. Open Guide Builder → Auth and provide the required value. Until then this API cannot be used.");
        }
        catch (HttpRequestException ex)
        {
            return (false, $"Service unavailable. The API could not be reached: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (ex.InnerException is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (false, "Service unavailable. The request to the API timed out.");
        }

        if (builder.ResponseSchemas.TryGetValue("200", out var schemaJson))
        {
            try
            {
                var contentJson = JsonDocument.Parse(responseContent).RootElement;

                var filteredJson = ChatRunnerUtils.FilterJsonBySchema(contentJson, schemaJson);
                return (false, filteredJson.GetRawText());
            }
            catch
            {
                return (false, responseContent);
            }
        }

        return (false, responseContent);
    }

    private async Task<(HashSet<string> NewFiles, HashSet<string> ModifiedFiles)> AppendToolResultsAsync(
        ToolOutput[] toolOutputs,
        IReadOnlyList<ChatToolCall> executableToolCalls,
        CancellationToken cancellationToken)
    {
        var scope = _scope;
        var messages = scope.Messages;
        var messageAdded = scope.MessageAdded;

        // Collect file lists from all tool outputs
        var allNewFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allModifiedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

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
        var ctx = scope.Context;
        if (ctx != null && ChatRunRequestSeeder.AssistantHasFilesContextOption(scope.AssistantDef))
        {
            try
            {
                var (freshNew, freshModified) = ConversationFileAnnouncements.ClaimFresh(
                    ctx.ConversationId, allNewFiles, allModifiedFiles);

                if (freshNew.Count > 0 || freshModified.Count > 0)
                {
                    var payload = ChatRunResultFactory.FormatFileChangesConsole(freshNew, freshModified);
                    messages.Add(new ChatMessage(ChatRole.System, payload));
                    messageAdded?.Invoke(null, new MessageAddedEventArgs("system", payload));
                }
            }
            catch { /* non-fatal */ }
        }

        // After tool results (including cancel ERROR outputs) are persisted into the run,
        // surface cancellation so the turn terminals instead of continuing to the next LLM round.
        cancellationToken.ThrowIfCancellationRequested();

        return (allNewFiles, allModifiedFiles);
    }

    /// <summary>
    /// Determines if a tool requires notebook context parameters to be injected.
    /// Uses the ToolContractRegistry to check for RequiresNotebookContext attribute.
    /// </summary>
    internal static bool RequiresNotebookContext(string path)
    {
        // First check if we have a direct path match in the registry
        var contract = ToolContractRegistry.GetContract(path);
        return contract.RequiresNotebookContext;
    }

    /// <summary>
    /// Extracts the initialization script filename from a sandbox:// URL.
    /// Example: "sandbox://init.py" -> "init.py"
    /// </summary>
    internal static string ExtractSandboxInitFilename(string baseUrl)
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

    internal static string SerializeToolResult(object toolResult) =>
        toolResult is ScriptExecutionResult scriptResult
            ? JsonSerializer.Serialize(scriptResult.ForToolCall(), ScriptExecutionResultJsonOptions)
            : JsonSerializer.Serialize(toolResult);

    internal static ToolOutput CreateCancelledToolOutput(string toolCallId) =>
        new()
        {
            Output = "ERROR: Operation was cancelled",
            ToolCallId = toolCallId
        };

    internal static async Task<ToolOutput[]> CollectToolOutputsAfterCancelAsync(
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
}

