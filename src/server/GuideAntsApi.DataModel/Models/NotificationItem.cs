using System.ComponentModel.DataAnnotations;

namespace GuideAntsApi.DataModel.Models;

public class NotificationItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid NotificationId { get; set; }
    public Notification Notification { get; set; } = null!;
    [MaxLength(200)] public string SubjectKey { get; set; } = string.Empty;
    [MaxLength(512)] public string DisplayName { get; set; } = string.Empty;
    [MaxLength(64)] public string? JobType { get; set; }
    [MaxLength(32)] public string LinkKind { get; set; } = "none";
    public Guid? ProjectId { get; set; }
    public Guid? NotebookId { get; set; }
    public Guid? FileId { get; set; }
    public Guid? AssistantId { get; set; }
    [MaxLength(1024)] public string? RelativePath { get; set; }
    public Guid? ConversationId { get; set; }
    public DateTime FailedUtc { get; set; }
    public DateTime? FixedUtc { get; set; }
}
