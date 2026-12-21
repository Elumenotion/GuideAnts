using AntRunner.Chat.Abstractions;
using AntRunner.Chat;
using AntRunner.Chat.Compaction;
using AntRunner.ToolCalling.AssistantDefinitions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Conversations.Attachments;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using ChatMessageRole = AntRunner.Chat.Abstractions.ChatRole;
using DataModelChatRole = GuideAntsApi.DataModel.Models.ChatRole;

namespace GuideAntsApi.Services.Conversations.Mapping;

/// <summary>
/// Builds OpenAI chat message history from notebook conversations, including assistant-switch handoff semantics.
/// </summary>
public class ConversationHistoryBuilder : IConversationHistoryBuilder
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IContextOptionsService _contextOptionsService;
    private readonly IAttachmentContentService _attachmentContentService;
    private readonly ILogger<ConversationHistoryBuilder> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public ConversationHistoryBuilder(
        IServiceScopeFactory scopeFactory,
        IContextOptionsService contextOptionsService,
        IAttachmentContentService attachmentContentService,
        ILogger<ConversationHistoryBuilder> logger)
    {
        _scopeFactory = scopeFactory;
        _contextOptionsService = contextOptionsService;
        _attachmentContentService = attachmentContentService;
        _logger = logger;
    }

    public bool IsNewConversation(NotebookConversation conv) => conv.Messages.Count == 0;

    public bool IsAssistantSwitch(NotebookConversation conv, string assistantName)
    {
        var lastTurn = conv.Turns.OrderByDescending(t => t.TurnIndex).FirstOrDefault();
        return lastTurn != null
               && !string.Equals(lastTurn.AssistantName, assistantName, StringComparison.OrdinalIgnoreCase);
    }

    public string HandoffSystemMessage =>
        "The previous messages between the user and assistant above are from a conversation with a different assistant. " +
        "Use them to understand the conversation context, but follow the system messages that were provided at the start of this message sequence.";

    public IReadOnlyList<NotebookConversationMessage> FilterMessages(
        NotebookConversation conv,
        string assistantName,
        bool isAssistantSwitch)
    {
        if (IsNewConversation(conv))
            return [];

        var deduped = ConversationMessageMapper.FilterDuplicateAssistantMessages(conv.Messages);

        var validToolCallIds = CollectValidToolCallIds(deduped, assistantName);

        var filtered = new List<NotebookConversationMessage>();
        foreach (var m in deduped.OrderBy(x => x.TurnIndex).ThenBy(x => x.MessageSequence))
        {
            if (m.Role == DataModelChatRole.Tool)
            {
                if (string.IsNullOrEmpty(m.ToolCallId) || !validToolCallIds.Contains(m.ToolCallId))
                    continue;
            }
            else if (m.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(m.ToolCalls))
            {
                if (!string.Equals(m.AssistantName, assistantName, StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            else if (m.Role != DataModelChatRole.User && m.Role != DataModelChatRole.Assistant)
            {
                continue;
            }

            filtered.Add(m);
        }

        return filtered;
    }

    private static async Task<Guid?> ResolveTeamIdForConversationAsync(NotebookConversation conv)
    {
        var projectId = conv.Notebook?.ProjectId ?? Guid.Empty;
        if (projectId == Guid.Empty)
        {
            return null;
        }

        return await AntRunner.ToolCalling.AssistantDefinitions.Storage.DatabaseStorage
            .GetTeamIdFromProjectIdAsync(projectId);
    }

    public async Task<List<ChatMessage>> PrepareMessagesForAssistantAsync(
        NotebookConversation conv,
        string assistantName,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        if (!conv.Turns.Any() && conv.Messages.Any())
        {
            _logger.LogWarning("Turns collection not loaded for conversation {ConversationId}", conv.Id);
        }

        var isAssistantSwitch = IsAssistantSwitch(conv, assistantName);
        var isNewConversation = IsNewConversation(conv);

        var messages = new List<ChatMessage>();
        var assistantDef = await AssistantUtility.GetAssistantCreateRequest(assistantName, teamId: await ResolveTeamIdForConversationAsync(conv));
        if (assistantDef != null)
        {
            if (!string.IsNullOrWhiteSpace(assistantDef.Instructions))
            {
                messages.Add(new ChatMessage(ChatMessageRole.System, assistantDef.Instructions));
            }

            var ctxMsg = await _contextOptionsService.BuildContextMessageAsync(
                assistantDef,
                conv.Notebook?.ProjectId ?? Guid.Empty,
                conv.Notebook?.Id ?? Guid.Empty,
                conv.Id);
            if (!string.IsNullOrEmpty(ctxMsg))
            {
                messages.Add(new ChatMessage(ChatMessageRole.System, ctxMsg));
            }

            AddSkillsDiscoveryMessage(messages, assistantDef);
        }

        if (isNewConversation)
        {
            return messages;
        }

        if (isAssistantSwitch)
        {
            var switchMessages = await BuildHistoryTailAsync(
                conv, assistantName, isAssistantSwitch: true, cancellationToken);
            string? ctxContent = null;
            var ctxIndex = messages.FindIndex(m => m.Role == ChatMessageRole.System && m.GetText().StartsWith("{\"contextOptions\""));
            if (ctxIndex >= 0)
            {
                ctxContent = messages[ctxIndex].GetText();
                messages.RemoveAt(ctxIndex);
            }

            messages.AddRange(switchMessages);

            if (ctxContent != null)
            {
                messages.Add(new ChatMessage(ChatMessageRole.System, ctxContent));
            }

            return messages;
        }

        var conversationMessages = await BuildHistoryTailAsync(
            conv, assistantName, isAssistantSwitch: false, cancellationToken);
        messages.AddRange(conversationMessages);
        return messages;
    }

    /// <summary>
    /// Composes the post-instructions portion of history for one assistant path (switch or
    /// continuation): when <see cref="NotebookConversation.CompactionBoundaryTurnIndex"/> is set,
    /// this is <c>[system: summary] + verbatim tail</c> (D3); otherwise it is the unmodified full
    /// history, exactly as before this plan (D7 - zero behavior change when never compacted).
    /// Per the spec's Error handling table, any failure while building the compacted form falls
    /// back to the full-history call rather than failing the turn.
    /// </summary>
    private async Task<List<ChatMessage>> BuildHistoryTailAsync(
        NotebookConversation conv,
        string assistantName,
        bool isAssistantSwitch,
        CancellationToken cancellationToken)
    {
        // No "stale boundary" check here: conv is loaded before the current turn is created, so a
        // boundary equal to the highest loaded turn is the normal just-compacted state.
        // ConversationUndoService clamps the boundary when it deletes turns, which is what keeps
        // a boundary from covering turns the user never asked to compact (D1).
        var boundary = conv.CompactionBoundaryTurnIndex;

        if (!boundary.HasValue)
        {
            return isAssistantSwitch
                ? await ApplyAssistantSwitchLogicAsync(conv, assistantName, cancellationToken: cancellationToken)
                : await BuildOpenAiMessagesAsync(conv, assistantName, cancellationToken: cancellationToken);
        }

        try
        {
            var tail = isAssistantSwitch
                ? await ApplyAssistantSwitchLogicAsync(conv, assistantName, boundary, cancellationToken)
                : await BuildOpenAiMessagesAsync(conv, assistantName, boundary, cancellationToken);
            var summary = await BuildCompactionSummaryMessageAsync(conv.Id, boundary.Value, cancellationToken);

            var result = new List<ChatMessage>(tail.Count + 1) { summary };
            result.AddRange(tail);
            return result;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Compaction failed for conversation {ConversationId} at boundary {BoundaryTurnIndex}; falling back to full uncompacted history",
                conv.Id, boundary.Value);

            return isAssistantSwitch
                ? await ApplyAssistantSwitchLogicAsync(conv, assistantName, cancellationToken: cancellationToken)
                : await BuildOpenAiMessagesAsync(conv, assistantName, cancellationToken: cancellationToken);
        }
    }

    /// <summary>
    /// Loads everything before the compaction boundary and runs it through W3's pure
    /// <see cref="CompactionEngine"/>. Recomputed from source messages every call (never from a
    /// previously-stored summary), so repeated compaction does not compound loss - see D3.
    /// Internal (not private) so the W9 benchmark measures this exact path rather than a re-implementation.
    /// </summary>
    internal async Task<ChatMessage> BuildCompactionSummaryMessageAsync(
        Guid conversationId, int boundaryTurnIndex, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var preBoundaryMessages = await db.NotebookConversationMessages
            .AsNoTracking()
            .Where(m => m.NotebookConversationId == conversationId && m.TurnIndex <= boundaryTurnIndex)
            .OrderBy(m => m.TurnIndex)
            .ThenBy(m => m.MessageSequence)
            .ToListAsync(cancellationToken);

        var deduped = ConversationMessageMapper.FilterDuplicateAssistantMessages(preBoundaryMessages);
        var chatMessages = deduped.Select(ConversationMessageMapper.ToChatMessage).ToList();

        var turnRows = await db.ConversationTurns
            .AsNoTracking()
            .Where(t => t.NotebookConversationId == conversationId && t.TurnIndex <= boundaryTurnIndex)
            .Select(t => new { t.TurnIndex, t.FilesCreated, t.FilesModified })
            .ToListAsync(cancellationToken);

        var turnFacts = turnRows
            .Select(t => new TurnFacts(t.TurnIndex, ParseFileList(t.FilesCreated), ParseFileList(t.FilesModified)))
            .ToList();

        var compaction = CompactionEngine.Compact(chatMessages, turnFacts);

        return new ChatMessage(ChatMessageRole.System, compaction.SummaryText);
    }

    private static List<string> ParseFileList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<List<ChatMessage>> ApplyAssistantSwitchLogicAsync(
        NotebookConversation conv,
        string newAssistantName,
        int? compactionBoundaryTurnIndex = null,
        CancellationToken cancellationToken = default)
    {
        var dedupedMessages = ConversationMessageMapper.FilterDuplicateAssistantMessages(
            conv.Messages,
            m => m.Role,
            m => m.TurnIndex,
            m => m.Content,
            m => !string.IsNullOrEmpty(m.ToolCalls)
        );

        if (compactionBoundaryTurnIndex.HasValue)
        {
            // W4's CompactionService guarantees the boundary always sits on a completed turn, so a
            // plain TurnIndex cut here never splits an assistant tool_calls message from its
            // tool_result pairing.
            dedupedMessages = dedupedMessages
                .Where(m => m.TurnIndex > compactionBoundaryTurnIndex.Value)
                .ToList();
        }

        var assistantDef = await AssistantUtility.GetAssistantCreateRequest(newAssistantName, teamId: await ResolveTeamIdForConversationAsync(conv));
        if (assistantDef == null)
        {
            return dedupedMessages
                .OrderBy(m => m.TurnIndex)
                .ThenBy(m => m.MessageSequence)
                .Select(ConversationMessageMapper.ToChatMessage)
                .ToList();
        }

        var validToolCallIds = new HashSet<string>();
        foreach (var m in dedupedMessages.Where(m => m.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(m.ToolCalls)))
        {
            if (m.AssistantName == newAssistantName)
            {
                try
                {
                    var toolCalls = JsonSerializer.Deserialize<List<ChatToolCall>>(m.ToolCalls!, JsonOptions);
                    if (toolCalls != null)
                    {
                        foreach (var tc in toolCalls)
                        {
                            validToolCallIds.Add(tc.Id);
                        }
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize tool calls for message {MessageId}", m.Id);
                }
            }
        }

        var orderedMessages = dedupedMessages
            .OrderBy(m => m.TurnIndex)
            .ThenBy(m => m.MessageSequence)
            .ToList();

        var attachmentsByMessageId = await LoadAttachmentsByMessageIdAsync(
            orderedMessages.Select(m => m.Id).ToList(), cancellationToken);

        var filteredMessages = new List<ChatMessage>();
        foreach (var m in orderedMessages)
        {
            if (m.Role == DataModelChatRole.Tool)
            {
                if (string.IsNullOrEmpty(m.ToolCallId) || !validToolCallIds.Contains(m.ToolCallId))
                {
                    continue;
                }
            }
            else if (m.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(m.ToolCalls))
            {
                if (m.AssistantName != newAssistantName)
                {
                    continue;
                }
            }
            else if (!(m.Role == DataModelChatRole.User || m.Role == DataModelChatRole.Assistant))
            {
                continue;
            }

            var attachments = attachmentsByMessageId.TryGetValue(m.Id, out var msgAttachments)
                ? msgAttachments
                : [];

            if (attachments.Count > 0)
            {
                var contents = new List<ChatContent>();

                if (!string.IsNullOrEmpty(m.Content))
                {
                    contents.Add(new ChatContent(m.Content));
                }

                foreach (var attachment in attachments)
                {
                    var fileContents = attachment.NotebookFile != null
                        ? await _attachmentContentService.CreateOpenAiContentFromLoadedFileAsync(attachment.NotebookFile, cancellationToken)
                        : m.IsSynthetic
                            ? ExpandVisionAttachmentLabel(attachment)
                            : await _attachmentContentService.ExpandAttachmentToChatContentsAsync(attachment, cancellationToken);
                    contents.AddRange(fileContents);
                }

                if (contents.Count > 0)
                {
                    var role = m.Role switch
                    {
                        DataModelChatRole.User => ChatMessageRole.User,
                        DataModelChatRole.Assistant => ChatMessageRole.Assistant,
                        DataModelChatRole.Tool => ChatMessageRole.Tool,
                        _ => ChatMessageRole.System
                    };
                    var thinkingBlocks = role == ChatMessageRole.Assistant
                        ? ConversationMessageMapper.DeserializeThinkingBlocks(m.ThinkingBlocksJson)
                        : null;

                    filteredMessages.Add(new ChatMessage(role, contents, null, thinkingBlocks));
                    continue;
                }
            }

            filteredMessages.Add(ConversationMessageMapper.ToChatMessage(m));
        }

        var newMessages = new List<ChatMessage>();
        newMessages.AddRange(filteredMessages);

        if (conv.Messages.Any())
        {
            newMessages.Add(new ChatMessage(ChatMessageRole.System, HandoffSystemMessage));
        }

        return newMessages;
    }

    public async Task<List<ChatMessage>> BuildOpenAiMessagesAsync(
        NotebookConversation conv,
        string assistantName,
        int? compactionBoundaryTurnIndex = null,
        CancellationToken cancellationToken = default)
    {
        var list = new List<ChatMessage>();

        var filteredMessages = ConversationMessageMapper.FilterDuplicateAssistantMessages(
            conv.Messages,
            m => m.Role,
            m => m.TurnIndex,
            m => m.Content,
            m => !string.IsNullOrEmpty(m.ToolCalls)
        );

        if (compactionBoundaryTurnIndex.HasValue)
        {
            filteredMessages = filteredMessages
                .Where(m => m.TurnIndex > compactionBoundaryTurnIndex.Value)
                .ToList();
        }

        var validToolCallIds = new HashSet<string>();
        foreach (var dbMsg in filteredMessages.Where(m => m.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(m.ToolCalls)))
        {
            if (dbMsg.AssistantName == assistantName)
            {
                try
                {
                    var toolCalls = JsonSerializer.Deserialize<List<ChatToolCall>>(dbMsg.ToolCalls!, JsonOptions);
                    if (toolCalls != null)
                    {
                        foreach (var tc in toolCalls)
                        {
                            validToolCallIds.Add(tc.Id);
                        }
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize tool calls for message {MessageId}", dbMsg.Id);
                }
            }
        }

        var orderedMessages = filteredMessages
            .OrderBy(m => m.TurnIndex)
            .ThenBy(m => m.MessageSequence)
            .ToList();

        var attachmentsByMessageId = await LoadAttachmentsByMessageIdAsync(
            orderedMessages.Select(m => m.Id).ToList(), cancellationToken);

        foreach (var dbMsg in orderedMessages)
        {
            if (dbMsg.Role == DataModelChatRole.Tool)
            {
                if (string.IsNullOrEmpty(dbMsg.ToolCallId) || !validToolCallIds.Contains(dbMsg.ToolCallId))
                {
                    continue;
                }
            }

            if (dbMsg.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(dbMsg.ToolCalls))
            {
                if (dbMsg.AssistantName != assistantName)
                {
                    continue;
                }
            }

            var attachments = attachmentsByMessageId.TryGetValue(dbMsg.Id, out var msgAttachments)
                ? msgAttachments
                : [];

            if (attachments.Count > 0)
            {
                var contents = new List<ChatContent>();

                if (!string.IsNullOrEmpty(dbMsg.Content))
                {
                    contents.Add(new ChatContent(dbMsg.Content));
                }

                foreach (var attachment in attachments)
                {
                    var fileContents = attachment.NotebookFile != null
                        ? await _attachmentContentService.CreateOpenAiContentFromLoadedFileAsync(attachment.NotebookFile, cancellationToken)
                        : dbMsg.IsSynthetic
                            ? ExpandVisionAttachmentLabel(attachment)
                            : await _attachmentContentService.ExpandAttachmentToChatContentsAsync(attachment, cancellationToken);
                    contents.AddRange(fileContents);
                }

                if (contents.Count > 0)
                {
                    var role = dbMsg.Role switch
                    {
                        DataModelChatRole.User => ChatMessageRole.User,
                        DataModelChatRole.Assistant => ChatMessageRole.Assistant,
                        DataModelChatRole.Tool => ChatMessageRole.Tool,
                        _ => ChatMessageRole.System
                    };

                    list.Add(new ChatMessage(role, contents));
                    continue;
                }
            }

            list.Add(ConversationMessageMapper.ToChatMessage(dbMsg));
        }

        return list;
    }

    public async Task<List<ChatMessage>> BuildPublishedMessagesForAssistantAsync(
        NotebookConversation conv,
        string assistantName,
        string? clientContext,
        IReadOnlyList<ChatMessage>? clientMessages = null,
        CancellationToken cancellationToken = default)
    {
        var list = new List<ChatMessage>();
        AntRunner.ToolCalling.AssistantDefinitions.AssistantDefinition? assistantDef = null;

        SplitPublishedClientPrefix(clientMessages, out var leadingDeveloperMessages, out var conversationalClientPrefix);
        list.AddRange(leadingDeveloperMessages);

        try
        {
            assistantDef = await AssistantUtility.GetAssistantCreateRequest(assistantName, teamId: await ResolveTeamIdForConversationAsync(conv));
            if (assistantDef != null)
            {
                if (!string.IsNullOrWhiteSpace(assistantDef.Instructions))
                {
                    list.Add(new ChatMessage(ChatMessageRole.System, assistantDef.Instructions));
                }

                if (!string.IsNullOrWhiteSpace(clientContext))
                {
                    list.Add(new ChatMessage(ChatMessageRole.System, clientContext));
                }

                AddSkillsDiscoveryMessage(list, assistantDef);
            }
        }
        catch { /* ignore */ }

        if (conversationalClientPrefix.Count > 0)
        {
            list.AddRange(conversationalClientPrefix);
        }

        var isNewConversation = IsNewConversation(conv);
        var isAssistantSwitch = !isNewConversation && IsAssistantSwitch(conv, assistantName);
        var historyMessages = isNewConversation
            ? Array.Empty<NotebookConversationMessage>()
            : FilterMessages(conv, assistantName, isAssistantSwitch);

        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var toolById = IndexToolMessagesByCallId(historyMessages);
            var retainedToolMessageIds = new HashSet<Guid>(toolById.Values.Select(x => x.Id));
            historyMessages = historyMessages
                .Where(m =>
                    m.Role != DataModelChatRole.Tool ||
                    m.ToolCallId == null ||
                    retainedToolMessageIds.Contains(m.Id))
                .ToList();
            var emittedToolCallIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in historyMessages)
            {
                List<MessageAttachment> attachments = await db.MessageAttachments
                    .Include(ma => ma.NotebookFile)
                    .Where(ma => ma.MessageId == m.Id)
                    .OrderBy(ma => ma.OrderIndex)
                    .ToListAsync(cancellationToken);

                if (attachments.Count > 0)
                {
                    var contents = new List<ChatContent>();
                    if (!string.IsNullOrEmpty(m.Content)) contents.Add(new ChatContent(m.Content));
                    foreach (var a in attachments)
                    {
                        var fileContents = a.NotebookFileId.HasValue
                            ? await _attachmentContentService.ExpandAttachmentToChatContentsAsync(
                                db,
                                a,
                                cancellationToken)
                            : m.IsSynthetic
                                ? ExpandVisionAttachmentLabel(a)
                                : await _attachmentContentService.ExpandAttachmentToChatContentsAsync(
                                    db,
                                    a,
                                    cancellationToken);
                        contents.AddRange(fileContents);
                    }
                    var role = m.Role switch
                    {
                        DataModelChatRole.User => ChatMessageRole.User,
                        DataModelChatRole.Assistant => ChatMessageRole.Assistant,
                        DataModelChatRole.Tool => ChatMessageRole.Tool,
                        _ => ChatMessageRole.System
                    };
                    var thinkingBlocks = role == ChatMessageRole.Assistant
                        ? ConversationMessageMapper.DeserializeThinkingBlocks(m.ThinkingBlocksJson)
                        : null;
                    list.Add(new ChatMessage(role, contents, null, thinkingBlocks));
                    continue;
                }

                if (m.Role == DataModelChatRole.Assistant)
                {
                    var thinkingBlocks = ConversationMessageMapper.DeserializeThinkingBlocks(m.ThinkingBlocksJson);
                    var assistantContent = string.IsNullOrEmpty(m.Content) ? Array.Empty<ChatContent>() : new[] { new ChatContent(m.Content) };
                    ChatMessage? msg = new ChatMessage(
                        ChatMessageRole.Assistant,
                        assistantContent,
                        null,
                        thinkingBlocks);
                    if (!string.IsNullOrEmpty(m.ToolCalls))
                    {
                        try
                        {
                            var tc = JsonSerializer.Deserialize<List<ChatToolCall>>(m.ToolCalls, JsonOptions);
                            if (tc != null)
                            {
                                msg = new ChatMessage(
                                    ChatMessageRole.Assistant,
                                    assistantContent,
                                    tc,
                                    thinkingBlocks);

                                foreach (var call in tc)
                                {
                                    if (string.IsNullOrEmpty(call.Id)) continue;
                                    if (emittedToolCallIds.Contains(call.Id)) continue;
                                    if (toolById.TryGetValue(call.Id, out var toolMsg))
                                    {
                                        var toolContent = string.IsNullOrEmpty(toolMsg.Content) ? Array.Empty<ChatContent>() : new[] { new ChatContent(toolMsg.Content) };
                                        if (msg != null)
                                        {
                                            list.Add(msg);
                                            msg = null;
                                        }
                                        list.Add(new ChatMessage(toolMsg.ToolCallId!, toolMsg.FunctionName!, toolContent));
                                        emittedToolCallIds.Add(call.Id);
                                    }
                                }
                            }
                        }
                        catch { /* ignore */ }
                    }
                    if (msg != null) list.Add(msg);
                    continue;
                }

                if (m.Role == DataModelChatRole.Tool && m.ToolCallId != null && m.FunctionName != null)
                {
                    if (emittedToolCallIds.Contains(m.ToolCallId)) continue;
                    var toolMsgContent = string.IsNullOrEmpty(m.Content) ? Array.Empty<ChatContent>() : new[] { new ChatContent(m.Content) };
                    list.Add(new ChatMessage(m.ToolCallId, m.FunctionName, toolMsgContent));
                    emittedToolCallIds.Add(m.ToolCallId);
                    continue;
                }

                var basicRole = m.Role switch
                {
                    DataModelChatRole.User => ChatMessageRole.User,
                    DataModelChatRole.Assistant => ChatMessageRole.Assistant,
                    DataModelChatRole.Tool => ChatMessageRole.Tool,
                    _ => ChatMessageRole.System
                };
                var basicThinkingBlocks = basicRole == ChatMessageRole.Assistant
                    ? ConversationMessageMapper.DeserializeThinkingBlocks(m.ThinkingBlocksJson)
                    : null;
                var basicContent = string.IsNullOrEmpty(m.Content) ? Array.Empty<ChatContent>() : new[] { new ChatContent(m.Content) };
                list.Add(new ChatMessage(basicRole, basicContent, null, basicThinkingBlocks));
            }
        }

        if (isAssistantSwitch && conv.Messages.Count > 0)
        {
            list.Add(new ChatMessage(ChatMessageRole.System, HandoffSystemMessage));
        }

        if (assistantDef != null)
        {
            var serverContextMsg = await _contextOptionsService.BuildPublishedContextMessageAsync(
                assistantDef,
                conv.Notebook?.ProjectId ?? Guid.Empty,
                conv.Notebook?.Id ?? Guid.Empty,
                cancellationToken);
            if (!string.IsNullOrWhiteSpace(serverContextMsg))
            {
                list.Add(new ChatMessage(ChatMessageRole.System, serverContextMsg));
            }
        }

        return list;
    }

    /// <summary>
    /// Splits a published-wire client prefix so guide system instructions can be injected
    /// before replayed user/assistant history. Leading <c>developer</c> messages stay at the
    /// front (Cursor sandbox permissions); conversational replay follows guide instructions.
    /// </summary>
    internal static void SplitPublishedClientPrefix(
        IReadOnlyList<ChatMessage>? clientMessages,
        out List<ChatMessage> leadingDeveloperMessages,
        out List<ChatMessage> conversationalClientPrefix)
    {
        leadingDeveloperMessages = [];
        conversationalClientPrefix = [];

        if (clientMessages == null || clientMessages.Count == 0)
        {
            return;
        }

        var index = 0;
        while (index < clientMessages.Count && clientMessages[index].Role == ChatMessageRole.Developer)
        {
            leadingDeveloperMessages.Add(clientMessages[index]);
            index++;
        }

        for (; index < clientMessages.Count; index++)
        {
            conversationalClientPrefix.Add(clientMessages[index]);
        }
    }

    /// <summary>
    /// One tool result per call id. Defense-in-depth: if a duplicate row for the same call id
    /// exists for any reason, keep only the latest sequence so history rebuild sees exactly one result.
    /// </summary>
    internal static Dictionary<string, NotebookConversationMessage> IndexToolMessagesByCallId(
        IEnumerable<NotebookConversationMessage> historyMessages)
    {
        return historyMessages
            .Where(x => x.Role == DataModelChatRole.Tool && x.ToolCallId != null && x.FunctionName != null)
            .GroupBy(x => x.ToolCallId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.MessageSequence).ThenByDescending(x => x.Created).First(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> CollectValidToolCallIds(
        IEnumerable<NotebookConversationMessage> messages,
        string assistantName)
    {
        var validToolCallIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in messages.Where(m => m.Role == DataModelChatRole.Assistant && !string.IsNullOrEmpty(m.ToolCalls)))
        {
            if (!string.Equals(m.AssistantName, assistantName, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var toolCalls = JsonSerializer.Deserialize<List<ChatToolCall>>(m.ToolCalls!, JsonOptions);
                if (toolCalls == null)
                    continue;

                foreach (var tc in toolCalls)
                {
                    if (!string.IsNullOrEmpty(tc.Id))
                        validToolCallIds.Add(tc.Id);
                }
            }
            catch (JsonException)
            {
                // ignore malformed tool call payloads
            }
        }

        return validToolCallIds;
    }

    /// <summary>
    /// Expands a synthetic (run-loop composed) path-only attachment to its text label during
    /// history replay. Vision tool rows persist the path the model used to retrieve the image
    /// (the tool input, resolved to the existing file); replaying it with no transformation
    /// keeps the model's reference to the file a single canonical string across the whole
    /// conversation. Re-invoking the retrieval tool with the same path re-retrieves the image,
    /// so the label doubles as the recovery path. Non-synthetic path-only rows (host mounts,
    /// unindexed user files) keep the CWD-relative transform via the standard expansion.
    /// </summary>
    private static List<ChatContent> ExpandVisionAttachmentLabel(MessageAttachment attachment)
    {
        return new List<ChatContent> { new(MessageComposer.BuildDegradedImageLabel(attachment.RelativePath)) };
    }

    /// <summary>
    /// Batch-loads message attachments for a set of message ids in a single scope/query, replacing what
    /// used to be a per-message scope+query inside the BuildOpenAiMessagesAsync/ApplyAssistantSwitchLogicAsync
    /// loops. NotebookFile (and its Notebook) is eagerly included so callers can render attachment content
    /// from the already-loaded entity via CreateOpenAiContentFromLoadedFileAsync instead of re-querying per file.
    /// </summary>
    private async Task<Dictionary<Guid, List<MessageAttachment>>> LoadAttachmentsByMessageIdAsync(
        List<Guid> messageIds,
        CancellationToken cancellationToken)
    {
        using var attachmentScope = _scopeFactory.CreateScope();
        var attachmentDb = attachmentScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await attachmentDb.MessageAttachments
                .AsNoTracking()
                .Include(ma => ma.NotebookFile)
                    .ThenInclude(nf => nf!.Notebook)
                .Where(ma => messageIds.Contains(ma.MessageId))
                .OrderBy(ma => ma.OrderIndex)
                .ToListAsync(cancellationToken))
            .GroupBy(ma => ma.MessageId)
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    private static void AddSkillsDiscoveryMessage(
        List<ChatMessage> messages,
        AssistantDefinition? assistantDef)
    {
        if (assistantDef?.Skills is not { Count: > 0 })
        {
            return;
        }

        var visibleSkills = SkillVisibilityFilter.FilterVisibleSkills(assistantDef);
        var discoveryBlock = SkillDiscoveryBlockBuilder.BuildDiscoveryBlock(visibleSkills);
        if (string.IsNullOrWhiteSpace(discoveryBlock))
        {
            return;
        }

        messages.Add(new ChatMessage(ChatMessageRole.System, discoveryBlock));
    }
}
