using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.BackgroundJobs;

/// <summary>Maps job outcomes to notification records. Never throws (except cancellation).</summary>
public sealed class JobOutcomeNotifier(
    IDbContextFactory<ApplicationDbContext> dbFactory,
    INotificationRecorder recorder,
    ILogger<JobOutcomeNotifier> logger) : IJobOutcomeObserver
{
    private static readonly NotificationWorkKind[] ExtractionKinds = [NotificationWorkKind.Extraction, NotificationWorkKind.Transcription];
    private static readonly NotificationWorkKind[] IndexingKinds = [NotificationWorkKind.Indexing];

    private sealed record ShadowState(MarkdownExtractionStatus Status, bool IsIndexed, string? ErrorMessage);

    public async Task OnJobSucceededAsync(JobOutcome outcome, CancellationToken ct)
    {
        try
        {
            if (!JobSubjectMap.TryMap(outcome.JobType, outcome.PayloadJson, out var s)) return;
            switch (s.WorkKind)
            {
                case NotificationWorkKind.Extraction:
                case NotificationWorkKind.Transcription:
                {
                    var shadow = await LoadShadowAsync(s.SubjectKey, ct);
                    if (shadow is null) return;
                    if (shadow.Status is MarkdownExtractionStatus.Completed or MarkdownExtractionStatus.Skipped)
                        await MarkFixedWithOlderVersionsAsync(s.SubjectKey, ExtractionKinds, ct);
                    else if (shadow.Status == MarkdownExtractionStatus.Failed)
                        await recorder.RecordFileFailureAsync(new FileFailure(s.WorkKind, s.SubjectKey,
                            shadow.ErrorMessage ?? "Extraction failed", outcome.JobType), null, ct);
                    break;
                }
                case NotificationWorkKind.Indexing when outcome.JobType == "IndexDirectTextFile":
                    await MarkFixedWithOlderVersionsAsync(s.SubjectKey, IndexingKinds, ct);
                    break;
                case NotificationWorkKind.Indexing:
                {
                    var shadow = await LoadShadowAsync(s.SubjectKey, ct);
                    if (shadow is null) return;
                    if (shadow.IsIndexed)
                        await MarkFixedWithOlderVersionsAsync(s.SubjectKey, IndexingKinds, ct);
                    else if (!string.IsNullOrEmpty(shadow.ErrorMessage))
                        await recorder.RecordFileFailureAsync(new FileFailure(NotificationWorkKind.Indexing, s.SubjectKey,
                            shadow.ErrorMessage, outcome.JobType), null, ct);
                    break;
                }
                case NotificationWorkKind.NotebookSync:
                    await recorder.MarkFixedAsync(s.SubjectKey, [NotificationWorkKind.NotebookSync], ct);
                    break;
                case NotificationWorkKind.EmbeddingRebuild:
                    await recorder.MarkFixedAsync(s.SubjectKey, [NotificationWorkKind.EmbeddingRebuild], ct);
                    if (s.StartedByUserId is { } starter)
                        await recorder.RecordCompletionAsync(new Completion(NotificationWorkKind.EmbeddingRebuild, s.SubjectKey,
                            "Embedding rebuild finished", starter, ServicesLink()), null, ct);
                    break;
                case NotificationWorkKind.RetentionCleanup:
                    await recorder.MarkFixedAsync(s.SubjectKey, [NotificationWorkKind.RetentionCleanup], ct);
                    break;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to record success notification for job {JobId} ({JobType})", outcome.JobId, outcome.JobType);
        }
    }

    public async Task OnJobFailedPermanentlyAsync(JobOutcome outcome, CancellationToken ct)
    {
        try
        {
            if (!JobSubjectMap.TryMap(outcome.JobType, outcome.PayloadJson, out var s)) return;
            var error = outcome.ErrorMessage ?? "Job failed";
            if (s.IsFileWork)
            {
                await recorder.RecordFileFailureAsync(new FileFailure(s.WorkKind, s.SubjectKey, error, outcome.JobType), null, ct);
                return;
            }
            switch (s.WorkKind)
            {
                case NotificationWorkKind.EmbeddingRebuild:
                    await recorder.RecordSystemFailureAsync(new SystemFailure(s.WorkKind, s.SubjectKey,
                        "Embedding rebuild failed", error, s.StartedByUserId, ServicesLink()), null, ct);
                    break;
                case NotificationWorkKind.RetentionCleanup:
                    await recorder.RecordSystemFailureAsync(new SystemFailure(s.WorkKind, s.SubjectKey,
                        "Retention cleanup failed", error), null, ct);
                    break;
                case NotificationWorkKind.ScheduledJob:
                {
                    if (!NotificationSubjects.TryParseGuid(s.SubjectKey, out _, out var jobId)) return;
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    var job = await db.ProjectScheduledJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
                    if (job is null) return;
                    await recorder.RecordSystemFailureAsync(new SystemFailure(s.WorkKind, s.SubjectKey,
                        $"Scheduled job \"{job.Name}\" failed", error, s.StartedByUserId,
                        new NotificationLink(NotificationLinkKinds.ScheduledJob, ProjectId: job.ProjectId, ScheduledJobId: job.Id)), null, ct);
                    break;
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to record failure notification for job {JobId} ({JobType})", outcome.JobId, outcome.JobType);
        }
    }

    private static NotificationLink ServicesLink() =>
        new(NotificationLinkKinds.Settings, SettingsTab: NotificationSettingsTabs.Services);

    /// <summary>
    /// Marks the subject fixed and, for a content-file version, the same kinds of failure on the file's earlier versions:
    /// once a newer version works, the old version's failure can't be acted on and must not keep the entry open.
    /// </summary>
    private async Task MarkFixedWithOlderVersionsAsync(string subjectKey, NotificationWorkKind[] kinds, CancellationToken ct)
    {
        await recorder.MarkFixedAsync(subjectKey, kinds, ct);
        foreach (var older in await OpenOlderVersionKeysAsync(subjectKey, ct))
            await recorder.MarkFixedAsync(older, kinds, ct);
    }

    /// <summary>Keys of earlier versions of the same content file that still have an open item. Keys are built in C#; exact-key lists in batches.</summary>
    private async Task<List<string>> OpenOlderVersionKeysAsync(string subjectKey, CancellationToken ct)
    {
        if (!NotificationSubjects.TryParseGuid(subjectKey, out var prefix, out var id) || prefix != "cfv") return [];
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var olderKeys = (await ContentVersionHistory.OlderVersionIdsAsync(db, id, ct))
            .Select(NotificationSubjects.ContentFileVersion)
            .ToList();
        var open = new List<string>();
        foreach (var chunk in olderKeys.Chunk(500))
        {
            var keys = chunk.ToList();
            open.AddRange(await db.NotificationItems.AsNoTracking()
                .Where(i => keys.Contains(i.SubjectKey) && i.FixedUtc == null)
                .Select(i => i.SubjectKey)
                .Distinct()
                .ToListAsync(ct));
        }
        return open;
    }

    private async Task<ShadowState?> LoadShadowAsync(string subjectKey, CancellationToken ct)
    {
        if (!NotificationSubjects.TryParseGuid(subjectKey, out var prefix, out var id)) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        switch (prefix)
        {
            case "cfv":
                return (await db.ContentFileMarkdownShadows.AsNoTracking().Where(x => x.OriginalContentFileVersionId == id).ToListAsync(ct))
                    .OrderByDescending(x => x.Created).Select(x => new ShadowState(x.Status, x.IsIndexed, x.ErrorMessage)).FirstOrDefault();
            case "nbf":
                return (await db.NotebookFileMarkdownShadows.AsNoTracking().Where(x => x.OriginalNotebookFileId == id).ToListAsync(ct))
                    .OrderByDescending(x => x.Created).Select(x => new ShadowState(x.Status, x.IsIndexed, x.ErrorMessage)).FirstOrDefault();
            case "af":
                return (await db.AssistantFileMarkdownShadows.AsNoTracking().Where(x => x.OriginalAssistantFileId == id).ToListAsync(ct))
                    .OrderByDescending(x => x.Created).Select(x => new ShadowState(x.Status, x.IsIndexed, x.ErrorMessage)).FirstOrDefault();
            default:
                return null;
        }
    }
}
