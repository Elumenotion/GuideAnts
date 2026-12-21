using System.Text.Json;
using GuideAntsApi.BackgroundJobs;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.BackgroundJobs.Notifications;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Notifications;

public interface IIndexingRequeueService
{
    /// <summary>
    /// False when the subject can't be mapped, is a content-file version that a later version supersedes, or a
    /// Pending/Processing job with the same type and payload exists.
    /// </summary>
    Task<bool> RequeueAsync(string subjectKey, string? jobType, CancellationToken ct = default);
}

public sealed class IndexingRequeueService : IIndexingRequeueService
{
    private const string IndexContent = "IndexContentMarkdownShadow";
    private const string IndexNotebook = "IndexNotebookMarkdownShadow";
    private const string IndexAssistant = "IndexAssistantFileMarkdownShadow";
    private const string IndexDirect = "IndexDirectTextFile";

    private readonly ApplicationDbContext _db;
    private readonly IJobQueueService _jobs;

    public IndexingRequeueService(ApplicationDbContext db, IJobQueueService jobs)
    {
        _db = db;
        _jobs = jobs;
    }

    public async Task<bool> RequeueAsync(string subjectKey, string? jobType, CancellationToken ct = default)
    {
        if (!NotificationSubjects.TryParseGuid(subjectKey, out var prefix, out var id)) return false;

        var type = string.IsNullOrWhiteSpace(jobType) ? DefaultJobType(prefix) : jobType;
        if (type is null) return false;

        object? payload = type switch
        {
            IndexContent => prefix == "cfv" ? new IndexContentMarkdownShadowJob(id) : null,
            IndexNotebook => prefix == "nbf" ? new IndexNotebookMarkdownShadowJob(id) : null,
            IndexAssistant => prefix == "af" ? new IndexAssistantFileMarkdownShadowJob(id) : null,
            IndexDirect => prefix is "cfv" or "nbf" ? new IndexDirectTextFileJob(id, prefix == "cfv") : null,
            _ => null
        };
        if (payload is null) return false;
        // Indexing an old version deletes the content file's chunks and writes the stale version's in their place.
        if (prefix == "cfv" && await ContentVersionHistory.IsSupersededAsync(_db, id, ct)) return false;

        var payloadJson = JsonSerializer.Serialize(payload);
        var exists = await _db.JobQueue.AsNoTracking().AnyAsync(j =>
            j.JobType == type && j.PayloadJson == payloadJson
            && (j.Status == JobStatus.Pending || j.Status == JobStatus.Processing), ct);
        if (exists) return false;

        await _jobs.EnqueueAsync(type, payload, ct: ct);
        return true;
    }

    private static string? DefaultJobType(string prefix) => prefix switch
    {
        "cfv" => IndexContent,
        "nbf" => IndexNotebook,
        "af" => IndexAssistant,
        _ => null
    };
}
