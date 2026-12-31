namespace GuideAntsApi.Models;

public record NotificationLinkDto(string Kind, Guid? ProjectId, Guid? NotebookId, Guid? FileId, Guid? AssistantId,
    Guid? ScheduledJobId, string? RelativePath, string? SettingsTab, Guid? ConversationId = null);

public record NotificationItemDto(Guid Id, string DisplayName, DateTime FailedUtc, DateTime? FixedUtc, NotificationLinkDto? Link);

public record NotificationDto(Guid Id, string Category, string WorkKind, string Title, string? ErrorText,
    DateTime CreatedUtc, DateTime LastActivityUtc, int ItemCount, int FixedCount, DateTime? FixedUtc,
    bool IsMine, bool FoundAtUpgrade, bool CanRetry, NotificationLinkDto? Link, IReadOnlyList<NotificationItemDto> Items);

public record NotificationListResponse(DateTime ServerTimeUtc, DateTime? LastOpenedUtc, int UnreadCount,
    IReadOnlyList<NotificationDto> Notifications);

public record NotificationOpenedResponse(DateTime LastOpenedUtc);

public record NotificationRetryResponse(int Requeued, int Skipped);
