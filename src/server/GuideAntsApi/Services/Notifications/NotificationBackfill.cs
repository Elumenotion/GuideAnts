using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GuideAntsApi.Services.Notifications;

public interface INotificationBackfill
{
    /// <summary>Imports failures that exist at upgrade time. False if it already ran.</summary>
    Task<bool> RunOnceAsync(CancellationToken ct = default);
}

/// <summary>
/// One-time import of failures that predate the notification store. Job rows are grouped in C# after loading
/// (never an EF GroupBy over PayloadJson). Local-model operations are never brought in.
/// </summary>
public sealed class NotificationBackfill(ApplicationDbContext db, INotificationRecorder recorder, ILogger<NotificationBackfill> logger)
    : INotificationBackfill
{
    private const int StateId = 1;
    private const int BatchSize = 500;

    private static readonly string[] FileJobTypes =
    [
        "ExtractContentVersionMarkdown", "TranscribeContentVersionMarkdown",
        "ExtractNotebookFileMarkdown", "TranscribeNotebookFileMarkdown", "ExtractAssistantFileMarkdown",
        "IndexContentMarkdownShadow", "IndexNotebookMarkdownShadow", "IndexAssistantFileMarkdownShadow",
        "IndexDirectTextFile", "SyncNotebook"
    ];

    private sealed record ShadowRow(string SubjectKey, MarkdownExtractionStatus Status, bool IsIndexed, string? ErrorMessage, DateTime At);
    private sealed record JobRow(string JobType, string PayloadJson, JobStatus Status, DateTime UpdatedUtc, string? ErrorMessage);

    public async Task<bool> RunOnceAsync(CancellationToken ct = default)
    {
        var state = await db.NotificationSystemStates.FirstOrDefaultAsync(s => s.Id == StateId, ct);
        if (state?.BackfillCompletedUtc is not null) return false;

        var recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await ImportShadowFailuresAsync(recorded, ct);
        await ImportFailedJobsAsync(recorded, ct);
        await ImportRebuildAsync(ct);
        await ImportScheduledJobsAsync(ct);

        if (!await MarkCompletedAsync(state, ct))
        {
            logger.LogInformation("Notification backfill was completed by another run first");
            return false;
        }
        logger.LogInformation("Notification backfill finished");
        return true;
    }

    /// <summary>
    /// Records that the backfill ran. Two first runs (two API instances starting together) race on the single row's
    /// primary key; the loser reloads the winner's row instead of failing. Its import was mostly harmless: the recorder
    /// joins a subject to the entry that already holds it (two instances writing the same new group at the same moment
    /// can still each create one). False when another run had already recorded completion.
    /// </summary>
    private async Task<bool> MarkCompletedAsync(NotificationSystemState? state, CancellationToken ct)
    {
        if (state is not null)
        {
            state.BackfillCompletedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }

        var created = new NotificationSystemState { Id = StateId, BackfillCompletedUtc = DateTime.UtcNow };
        db.NotificationSystemStates.Add(created);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.Entry(created).State = EntityState.Detached;
            var winner = await db.NotificationSystemStates.FirstOrDefaultAsync(s => s.Id == StateId, ct);
            if (winner is null) throw;
            if (winner.BackfillCompletedUtc is not null) return false;
            winner.BackfillCompletedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            return true;
        }
    }

    private static readonly RecordOptions Upgrade = new(IgnoreGroupWindow: true, FoundAtUpgrade: true);

    /// <summary>
    /// The entry is dated by this import (it is still broken now), the item by the original failure. Dating the entry
    /// by the failure would hide anything older than the retention period and let the hourly prune delete it.
    /// </summary>
    private static RecordOptions FailedAt(DateTime failedUtc) => Upgrade with { FailedAtUtc = failedUtc };

    private async Task ImportShadowFailuresAsync(HashSet<string> recorded, CancellationToken ct)
    {
        var rows = new List<ShadowRow>();
        rows.AddRange((await db.ContentFileMarkdownShadows.AsNoTracking()
                .Where(s => s.Status == MarkdownExtractionStatus.Failed || (s.Status == MarkdownExtractionStatus.Completed && !s.IsIndexed && s.ErrorMessage != null))
                .Select(s => new { s.OriginalContentFileVersionId, s.Status, s.IsIndexed, s.ErrorMessage, s.Created, s.ProcessedAt })
                .ToListAsync(ct))
            .Select(s => new ShadowRow(NotificationSubjects.ContentFileVersion(s.OriginalContentFileVersionId), s.Status, s.IsIndexed, s.ErrorMessage, s.ProcessedAt ?? s.Created)));
        rows.AddRange((await db.NotebookFileMarkdownShadows.AsNoTracking()
                .Where(s => s.Status == MarkdownExtractionStatus.Failed || (s.Status == MarkdownExtractionStatus.Completed && !s.IsIndexed && s.ErrorMessage != null))
                .Select(s => new { s.OriginalNotebookFileId, s.Status, s.IsIndexed, s.ErrorMessage, s.Created, s.ProcessedAt })
                .ToListAsync(ct))
            .Select(s => new ShadowRow(NotificationSubjects.NotebookFile(s.OriginalNotebookFileId), s.Status, s.IsIndexed, s.ErrorMessage, s.ProcessedAt ?? s.Created)));
        rows.AddRange((await db.AssistantFileMarkdownShadows.AsNoTracking()
                .Where(s => s.Status == MarkdownExtractionStatus.Failed || (s.Status == MarkdownExtractionStatus.Completed && !s.IsIndexed && s.ErrorMessage != null))
                .Select(s => new { s.OriginalAssistantFileId, s.Status, s.IsIndexed, s.ErrorMessage, s.Created, s.ProcessedAt })
                .ToListAsync(ct))
            .Select(s => new ShadowRow(NotificationSubjects.AssistantFile(s.OriginalAssistantFileId), s.Status, s.IsIndexed, s.ErrorMessage, s.ProcessedAt ?? s.Created)));

        var eligible = await EligibleFileKeysAsync(rows.Select(r => r.SubjectKey), ct);
        foreach (var row in rows.Where(r => eligible.Contains(r.SubjectKey)).OrderBy(r => r.At))
        {
            if (row.Status == MarkdownExtractionStatus.Failed)
            {
                await recorder.RecordFileFailureAsync(new FileFailure(NotificationWorkKind.Extraction, row.SubjectKey,
                    row.ErrorMessage ?? "Extraction failed"), FailedAt(row.At), ct);
                recorded.Add(row.SubjectKey);
            }
            else
            {
                await recorder.RecordFileFailureAsync(new FileFailure(NotificationWorkKind.Indexing, row.SubjectKey,
                    row.ErrorMessage!, IndexJobType(row.SubjectKey)), FailedAt(row.At), ct);
                recorded.Add(row.SubjectKey);
            }
        }
    }

    private static string? IndexJobType(string subjectKey) =>
        NotificationSubjects.TryParseGuid(subjectKey, out var prefix, out _)
            ? prefix switch
            {
                "cfv" => "IndexContentMarkdownShadow",
                "nbf" => "IndexNotebookMarkdownShadow",
                "af" => "IndexAssistantFileMarkdownShadow",
                _ => null
            }
            : null;

    private async Task ImportFailedJobsAsync(HashSet<string> recorded, CancellationToken ct)
    {
        // Only the five columns; failed rows first, then completed rows no older than the oldest failure.
        var failed = (await db.JobQueue.AsNoTracking()
            .Where(j => j.Status == JobStatus.Failed && FileJobTypes.Contains(j.JobType))
            .Select(j => new { j.JobType, j.PayloadJson, j.Status, j.UpdatedUtc, j.ErrorMessage })
            .ToListAsync(ct)).Select(j => new JobRow(j.JobType, j.PayloadJson, j.Status, j.UpdatedUtc, j.ErrorMessage)).ToList();
        if (failed.Count == 0) return;

        var oldest = failed.Min(j => j.UpdatedUtc);
        var completed = (await db.JobQueue.AsNoTracking()
            .Where(j => j.Status == JobStatus.Completed && FileJobTypes.Contains(j.JobType) && j.UpdatedUtc >= oldest)
            .Select(j => new { j.JobType, j.PayloadJson, j.Status, j.UpdatedUtc, j.ErrorMessage })
            .ToListAsync(ct)).Select(j => new JobRow(j.JobType, j.PayloadJson, j.Status, j.UpdatedUtc, j.ErrorMessage));

        var latest = failed.Concat(completed)
            .GroupBy(j => (j.JobType, j.PayloadJson))
            .Select(g => g.OrderByDescending(j => j.UpdatedUtc).First())
            .Where(j => j.Status == JobStatus.Failed)
            .OrderBy(j => j.UpdatedUtc)
            .ToList();

        var mapped = new List<(JobRow Job, JobSubject Subject)>();
        foreach (var job in latest)
        {
            if (!JobSubjectMap.TryMap(job.JobType, job.PayloadJson, out var subject) || !subject.IsFileWork) continue;
            if (recorded.Contains(subject.SubjectKey)) continue;
            mapped.Add((job, subject));
        }

        var eligible = await EligibleFileKeysAsync(mapped.Select(m => m.Subject.SubjectKey), ct);
        mapped = mapped.Where(m => eligible.Contains(m.Subject.SubjectKey)).ToList();
        var shadows = await LoadLatestShadowsAsync(mapped.Select(m => m.Subject.SubjectKey), ct);
        foreach (var (job, subject) in mapped)
        {
            if (shadows.TryGetValue(subject.SubjectKey, out var shadow) && job.JobType != "IndexDirectTextFile")
            {
                if (subject.WorkKind == NotificationWorkKind.Indexing && shadow.IsIndexed) continue;
                if (subject.WorkKind is NotificationWorkKind.Extraction or NotificationWorkKind.Transcription
                    && shadow.Status is MarkdownExtractionStatus.Completed or MarkdownExtractionStatus.Skipped) continue;
            }
            if (!recorded.Add(subject.SubjectKey)) continue;
            await recorder.RecordFileFailureAsync(new FileFailure(subject.WorkKind, subject.SubjectKey,
                job.ErrorMessage ?? "Job failed", job.JobType), FailedAt(job.UpdatedUtc), ct);
        }
    }

    /// <summary>Latest shadow per subject key for the given keys; keys are parsed in C#, queries use id lists.</summary>
    private async Task<Dictionary<string, ShadowRow>> LoadLatestShadowsAsync(IEnumerable<string> subjectKeys, CancellationToken ct)
    {
        var byPrefix = new Dictionary<string, List<Guid>>();
        foreach (var key in subjectKeys.Distinct())
        {
            if (!NotificationSubjects.TryParseGuid(key, out var prefix, out var id)) continue;
            if (!byPrefix.TryGetValue(prefix, out var list)) byPrefix[prefix] = list = [];
            list.Add(id);
        }

        var result = new Dictionary<string, ShadowRow>();
        void Keep(ShadowRow row)
        {
            if (!result.TryGetValue(row.SubjectKey, out var cur) || row.At >= cur.At) result[row.SubjectKey] = row;
        }

        foreach (var batch in Batches(byPrefix.GetValueOrDefault("cfv")))
            foreach (var s in await db.ContentFileMarkdownShadows.AsNoTracking().Where(x => batch.Contains(x.OriginalContentFileVersionId)).ToListAsync(ct))
                Keep(new ShadowRow(NotificationSubjects.ContentFileVersion(s.OriginalContentFileVersionId), s.Status, s.IsIndexed, s.ErrorMessage, s.Created));
        foreach (var batch in Batches(byPrefix.GetValueOrDefault("nbf")))
            foreach (var s in await db.NotebookFileMarkdownShadows.AsNoTracking().Where(x => batch.Contains(x.OriginalNotebookFileId)).ToListAsync(ct))
                Keep(new ShadowRow(NotificationSubjects.NotebookFile(s.OriginalNotebookFileId), s.Status, s.IsIndexed, s.ErrorMessage, s.Created));
        foreach (var batch in Batches(byPrefix.GetValueOrDefault("af")))
            foreach (var s in await db.AssistantFileMarkdownShadows.AsNoTracking().Where(x => batch.Contains(x.OriginalAssistantFileId)).ToListAsync(ct))
                Keep(new ShadowRow(NotificationSubjects.AssistantFile(s.OriginalAssistantFileId), s.Status, s.IsIndexed, s.ErrorMessage, s.Created));
        return result;
    }

    /// <summary>
    /// Exclusion of files nobody can act on happens here, before anything is recorded: content versions and notebook files
    /// whose project is soft-deleted (or that no longer exist), and content versions superseded by a later version of the same
    /// file. Other subject types pass through. Keys are parsed in C#; queries use id lists in batches.
    /// </summary>
    private async Task<HashSet<string>> EligibleFileKeysAsync(IEnumerable<string> subjectKeys, CancellationToken ct)
    {
        var keys = subjectKeys.Distinct().ToList();
        var eligible = new HashSet<string>(keys);
        var cfv = new Dictionary<Guid, string>();
        var nbf = new Dictionary<Guid, string>();
        foreach (var key in keys)
        {
            if (!NotificationSubjects.TryParseGuid(key, out var prefix, out var id)) continue;
            if (prefix == "cfv") cfv[id] = key; else if (prefix == "nbf") nbf[id] = key;
        }

        var versions = new List<(Guid Id, Guid FileId, int Number)>();
        foreach (var batch in Batches(cfv.Keys.ToList()))
        {
            var rows = await db.ContentFileVersions.AsNoTracking().Where(v => batch.Contains(v.Id))
                .Select(v => new { v.Id, v.ContentFileId, v.VersionNumber, v.ContentFile.Project.Deleted }).ToListAsync(ct);
            foreach (var r in rows)
            {
                if (r.Deleted) eligible.Remove(cfv[r.Id]); else versions.Add((r.Id, r.ContentFileId, r.VersionNumber));
            }
            foreach (var id in batch.Where(id => rows.All(r => r.Id != id))) eligible.Remove(cfv[id]);
        }

        var latest = new Dictionary<Guid, int>();
        foreach (var batch in Batches(versions.Select(v => v.FileId).Distinct().ToList()))
            foreach (var r in await db.ContentFileVersions.AsNoTracking().Where(v => batch.Contains(v.ContentFileId))
                         .Select(v => new { v.ContentFileId, v.VersionNumber }).ToListAsync(ct))
                if (!latest.TryGetValue(r.ContentFileId, out var cur) || r.VersionNumber > cur) latest[r.ContentFileId] = r.VersionNumber;
        foreach (var v in versions.Where(v => latest.TryGetValue(v.FileId, out var max) && v.Number < max))
            eligible.Remove(cfv[v.Id]);

        foreach (var batch in Batches(nbf.Keys.ToList()))
        {
            var rows = await db.NotebookFiles.AsNoTracking().Where(f => batch.Contains(f.Id))
                .Select(f => new { f.Id, f.Notebook.Project.Deleted }).ToListAsync(ct);
            foreach (var r in rows.Where(r => r.Deleted)) eligible.Remove(nbf[r.Id]);
            foreach (var id in batch.Where(id => rows.All(r => r.Id != id))) eligible.Remove(nbf[id]);
        }
        return eligible;
    }

    private static IEnumerable<List<Guid>> Batches(List<Guid>? ids) =>
        ids is null ? [] : ids.Distinct().Chunk(BatchSize).Select(c => c.ToList());

    private async Task ImportRebuildAsync(CancellationToken ct)
    {
        var latest = (await db.JobQueue.AsNoTracking()
            .Where(j => j.JobType == "RebuildEmbeddings")
            .OrderByDescending(j => j.Created)
            .Select(j => new { j.JobType, j.PayloadJson, j.Status, j.UpdatedUtc, j.ErrorMessage })
            .Take(1)
            .ToListAsync(ct)).FirstOrDefault();
        if (latest is null || latest.Status != JobStatus.Failed) return;

        Guid? starter = JobSubjectMap.TryMap(latest.JobType, latest.PayloadJson, out var s) ? s.StartedByUserId : null;
        await recorder.RecordSystemFailureAsync(new SystemFailure(NotificationWorkKind.EmbeddingRebuild,
            NotificationSubjects.EmbeddingsRebuild, "Embedding rebuild failed", latest.ErrorMessage ?? "Job failed", starter,
            new NotificationLink(NotificationLinkKinds.Settings, SettingsTab: NotificationSettingsTabs.Services)),
            FailedAt(latest.UpdatedUtc), ct);
    }

    private async Task ImportScheduledJobsAsync(CancellationToken ct)
    {
        var jobs = await db.ProjectScheduledJobs.AsNoTracking()
            .Where(j => j.LastRunStatus == ProjectScheduledJobLastRunStatus.Failed && !j.Project.Deleted)
            .Select(j => new { j.Id, j.Name, j.ProjectId })
            .ToListAsync(ct);
        foreach (var job in jobs)
        {
            var jobId = job.Id;
            var run = (await db.ProjectScheduledJobRuns.AsNoTracking()
                .Where(r => r.ScheduledJobId == jobId && r.Status == ProjectScheduledJobRunStatus.Failed)
                .OrderByDescending(r => r.StartedUtc)
                .Select(r => new { r.ErrorMessage, r.StartedUtc })
                .Take(1)
                .ToListAsync(ct)).FirstOrDefault();
            await recorder.RecordSystemFailureAsync(new SystemFailure(NotificationWorkKind.ScheduledJob,
                NotificationSubjects.ScheduledJob(job.Id), $"Scheduled job \"{job.Name}\" failed",
                run?.ErrorMessage ?? "Scheduled job failed", null,
                new NotificationLink(NotificationLinkKinds.ScheduledJob, ProjectId: job.ProjectId, ScheduledJobId: job.Id)),
                FailedAt(run?.StartedUtc ?? DateTime.UtcNow), ct);
        }
    }
}
