using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.BackgroundJobs.Notifications;

/// <summary>Where an entry (or item) links to in the client.</summary>
public sealed record NotificationLink(string Kind, Guid? ProjectId = null, Guid? NotebookId = null,
    Guid? AssistantId = null, Guid? ScheduledJobId = null, string? SettingsTab = null,
    Guid? ConversationId = null);

/// <summary>A file-level processing failure (extraction, transcription, indexing, notebook sync).</summary>
public sealed record FileFailure(NotificationWorkKind WorkKind, string SubjectKey, string Error, string? JobType = null);

/// <summary>A failure of system work, shown to admins. One open entry per subject and error.</summary>
public sealed record SystemFailure(NotificationWorkKind WorkKind, string SubjectKey, string Title, string Error,
    Guid? StartedByUserId = null, NotificationLink? Link = null);

/// <summary>Work finished that the recipient started. Always its own entry.</summary>
public sealed record Completion(NotificationWorkKind WorkKind, string SubjectKey, string Title, Guid RecipientUserId,
    NotificationLink? Link = null);

/// <summary>
/// Overrides for tests and the upgrade import. <paramref name="AtUtc"/> is the entry's activity time (default now);
/// <paramref name="FailedAtUtc"/> is when the failure itself happened, used for the item (default <paramref name="AtUtc"/>).
/// The upgrade import passes the original failure time as <paramref name="FailedAtUtc"/> and leaves the entry at the
/// import time, so an old failure that is still broken is neither hidden nor pruned as expired.
/// </summary>
public sealed record RecordOptions(DateTime? AtUtc = null, bool IgnoreGroupWindow = false, bool FoundAtUpgrade = false,
    DateTime? FailedAtUtc = null);

/// <summary>What the resolver learned about a file-like subject.</summary>
public sealed record ResolvedSubject(string DisplayName, NotificationAudience Audience, string LinkKind,
    Guid? ProjectId, Guid? NotebookId, Guid? FileId, Guid? AssistantId, string? RelativePath);
