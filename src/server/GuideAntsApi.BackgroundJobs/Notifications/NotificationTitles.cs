using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.BackgroundJobs.Notifications;

public static class NotificationTitles
{
    public static string ForFileFailure(NotificationWorkKind kind, int itemCount, string firstDisplayName)
    {
        if (kind == NotificationWorkKind.NotebookSync)
            return itemCount > 1 ? $"{itemCount} notebooks couldn't sync" : $"Notebook {firstDisplayName} couldn't sync";

        var verb = kind switch
        {
            NotificationWorkKind.Extraction => "read",
            NotificationWorkKind.Transcription => "transcribed",
            NotificationWorkKind.Indexing => "indexed for search",
            _ => "processed"
        };
        return itemCount > 1 ? $"{itemCount} files couldn't be {verb}" : $"{firstDisplayName} couldn't be {verb}";
    }
}
