using GuideAntsApi.Models.Conversations;

namespace GuideAntsApi.Services.Conversations.Queries;

public interface IConversationQueryService
{
    Task<ConversationDto?> GetConversationByIdAsync(Guid conversationId);
    Task<NotebookConversationWithMessagesDto?> GetConversationWithMessagesAsync(Guid conversationId);
    Task<IReadOnlyList<NotebookConversationListDto>> GetListAsync(Guid notebookId);
    Task<PagedUserConversationsDto> GetUserConversationsAsync(UserConversationsQuery query);

    /// <summary>
    /// Full-text search over conversation titles and user-visible message content, scoped to
    /// global, project or notebook. Results are ordered by LastActivity desc, then by match weight desc.
    /// </summary>
    Task<IReadOnlyList<ConversationSearchResultDto>> SearchConversationsAsync(ConversationSearchQuery query);
}
