using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models;

public enum NotificationCategory : byte { SystemFailure = 0, FileFailure = 1, Completion = 2 }

public enum NotificationAudience : byte { Admins = 0, ApprovedUsers = 1, User = 2 }

public enum NotificationWorkKind : byte
{
    Extraction = 0, Transcription = 1, Indexing = 2, NotebookSync = 3, EmbeddingRebuild = 4,
    LocalModelOperation = 5, ScheduledJob = 6, RetentionCleanup = 7, StartupCheck = 8, ChatTurn = 9
}

public class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public NotificationCategory Category { get; set; }
    public NotificationAudience Audience { get; set; }
    public Guid? RecipientUserId { get; set; }          // Completion only
    public Guid? StartedByUserId { get; set; }          // failures of started work
    public NotificationWorkKind WorkKind { get; set; }
    [MaxLength(256)] public string Title { get; set; } = string.Empty;
    [MaxLength(4000)] public string? ErrorText { get; set; }
    [MaxLength(64)] public string? GroupKey { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime LastActivityUtc { get; set; }
    public int ItemCount { get; set; }
    public int FixedCount { get; set; }
    public DateTime? FixedUtc { get; set; }
    public bool FoundAtUpgrade { get; set; }
    [MaxLength(32)] public string LinkKind { get; set; } = "none";
    public Guid? ProjectId { get; set; }
    public Guid? NotebookId { get; set; }
    public Guid? AssistantId { get; set; }
    public Guid? ScheduledJobId { get; set; }
    [MaxLength(64)] public string? SettingsTab { get; set; }
    public Guid? ConversationId { get; set; }
    public ICollection<NotificationItem> Items { get; set; } = [];
}
