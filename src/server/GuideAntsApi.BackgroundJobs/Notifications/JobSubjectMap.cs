using System.Text.Json;
using GuideAntsApi.BackgroundJobs.Jobs;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.BackgroundJobs.Notifications;

public readonly record struct JobSubject(NotificationWorkKind WorkKind, string SubjectKey, bool IsFileWork, Guid? StartedByUserId);

/// <summary>Maps a queued job (type + payload) to the notification subject it concerns.</summary>
public static class JobSubjectMap
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

    public static bool TryMap(string jobType, string payloadJson, out JobSubject subject)
    {
        subject = default;
        try
        {
            switch (jobType)
            {
                case "ExtractContentVersionMarkdown":
                    return Set(NotificationWorkKind.Extraction, Read<ExtractContentVersionMarkdownJob>(payloadJson), p => NotificationSubjects.ContentFileVersion(p.ContentFileVersionId), true, out subject);
                case "TranscribeContentVersionMarkdown":
                    return Set(NotificationWorkKind.Transcription, Read<TranscribeContentVersionMarkdownJob>(payloadJson), p => NotificationSubjects.ContentFileVersion(p.ContentFileVersionId), true, out subject);
                case "ExtractNotebookFileMarkdown":
                    return Set(NotificationWorkKind.Extraction, Read<ExtractNotebookFileMarkdownJob>(payloadJson), p => NotificationSubjects.NotebookFile(p.NotebookFileId), true, out subject);
                case "TranscribeNotebookFileMarkdown":
                    return Set(NotificationWorkKind.Transcription, Read<TranscribeNotebookFileMarkdownJob>(payloadJson), p => NotificationSubjects.NotebookFile(p.NotebookFileId), true, out subject);
                case "ExtractAssistantFileMarkdown":
                    return Set(NotificationWorkKind.Extraction, Read<ExtractAssistantFileMarkdownJob>(payloadJson), p => NotificationSubjects.AssistantFile(p.AssistantFileId), true, out subject);
                case "IndexContentMarkdownShadow":
                    return Set(NotificationWorkKind.Indexing, Read<IndexContentMarkdownShadowJob>(payloadJson), p => NotificationSubjects.ContentFileVersion(p.ContentFileVersionId), true, out subject);
                case "IndexNotebookMarkdownShadow":
                    return Set(NotificationWorkKind.Indexing, Read<IndexNotebookMarkdownShadowJob>(payloadJson), p => NotificationSubjects.NotebookFile(p.NotebookFileId), true, out subject);
                case "IndexAssistantFileMarkdownShadow":
                    return Set(NotificationWorkKind.Indexing, Read<IndexAssistantFileMarkdownShadowJob>(payloadJson), p => NotificationSubjects.AssistantFile(p.AssistantFileId), true, out subject);
                case "IndexDirectTextFile":
                    return Set(NotificationWorkKind.Indexing, Read<IndexDirectTextFileJob>(payloadJson),
                        p => p.IsContentFile ? NotificationSubjects.ContentFileVersion(p.FileId) : NotificationSubjects.NotebookFile(p.FileId), true, out subject);
                case "SyncNotebook":
                    return Set(NotificationWorkKind.NotebookSync, Read<SyncNotebookJob>(payloadJson), p => NotificationSubjects.Notebook(p.NotebookId), true, out subject);
                case "RebuildEmbeddings":
                {
                    var p = Read<RebuildEmbeddingsJob>(payloadJson);
                    if (p is null) return false;
                    subject = new JobSubject(NotificationWorkKind.EmbeddingRebuild, NotificationSubjects.EmbeddingsRebuild, false, p.StartedByUserId);
                    return true;
                }
                case "RetentionCleanup":
                    return Set(NotificationWorkKind.RetentionCleanup, Read<RetentionCleanupJob>(payloadJson), p => NotificationSubjects.RetentionCleanup(p.PublishedGuideId), false, out subject);
                case "ProjectScheduledJobExecution":
                {
                    var p = Read<ProjectScheduledJobExecutionJob>(payloadJson);
                    if (p is null) return false;
                    subject = new JobSubject(NotificationWorkKind.ScheduledJob, NotificationSubjects.ScheduledJob(p.ScheduledJobId), false, p.StartedByUserId);
                    return true;
                }
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            subject = default;
            return false;
        }
    }

    private static T? Read<T>(string json) where T : class => JsonSerializer.Deserialize<T>(json, Options);

    private static bool Set<T>(NotificationWorkKind kind, T? payload, Func<T, string> key, bool isFile, out JobSubject subject)
        where T : class
    {
        subject = default;
        if (payload is null) return false;
        subject = new JobSubject(kind, key(payload), isFile, null);
        return true;
    }
}
