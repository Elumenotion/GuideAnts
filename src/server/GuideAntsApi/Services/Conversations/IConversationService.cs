using GuideAntsApi.Models.Conversations;

namespace GuideAntsApi.Services.Conversations;

public interface IConversationService
{
    // Conversation-specific methods (KEEP - these are the correct ones)
    Task<ConversationDto?> GetConversationByIdAsync(Guid conversationId);
    Task<NotebookConversationWithMessagesDto?> GetConversationWithMessagesAsync(Guid conversationId);
    Task<IReadOnlyList<NotebookConversationListDto>> GetListAsync(Guid notebookId);
    Task<NotebookConversationListDto> CreateConversationAsync(Guid notebookId, string title);

    /// <summary>Creates a conversation, optionally as a full copy of <paramref name="sourceConversationId"/>.</summary>
    Task<NotebookConversationListDto> CreateConversationAsync(Guid notebookId, string title, Guid? sourceConversationId = null);

    /// <summary>
    /// Clone path with an optional fork cut point: when <paramref name="forkBeforeMessageId"/>
    /// is set (requires <paramref name="sourceConversationId"/>), only turns strictly before
    /// that message's TurnIndex are cloned. Throws KeyNotFoundException for an unknown source
    /// conversation or fork-point message.
    /// </summary>
    Task<NotebookConversationListDto> CreateConversationAsync(Guid notebookId, string title, Guid? sourceConversationId, Guid? forkBeforeMessageId);
    Task RenameConversationAsync(Guid conversationId, string title);
    Task DeleteConversationAsync(Guid conversationId);
    
    IAsyncEnumerable<StreamingEvent> SendMessageStreamToConversationAsync(Guid conversationId, SendMessageRequest request, CancellationToken cancellationToken = default, Guid? resolvedAssistantId = null);

    IAsyncEnumerable<StreamingEvent> SendMessageStreamToConversationAsUserAsync(
        Guid conversationId,
        SendMessageRequest request,
        Guid actingUserId,
        CancellationToken cancellationToken = default);
    
    Task EditMessageAsync(Guid messageId, string newContent);
    Task UndoLastForConversationAsync(Guid conversationId);
    Task UndoForConversationAsync(Guid conversationId, Guid messageId);

    /// <summary>
    /// Requests cancellation of an in-process stream for the given turn.
    /// </summary>
    Task<bool> CancelTurnStreamAsync(Guid conversationId, Guid turnId);

    /// <summary>
    /// Subscribe-only SSE stream for live conversation events (observers / reattach).
    /// </summary>
    IAsyncEnumerable<StreamingEvent> ObserveConversationEventsAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);
    
    // User conversations across all projects
    Task<PagedUserConversationsDto> GetUserConversationsAsync(UserConversationsQuery query);

    /// <summary>
    /// Full-text search over conversation titles and user-visible message content, scoped to
    /// global, project or notebook. Results are ordered by LastActivity desc, then by match weight desc.
    /// </summary>
    Task<IReadOnlyList<ConversationSearchResultDto>> SearchConversationsAsync(ConversationSearchQuery query);
}