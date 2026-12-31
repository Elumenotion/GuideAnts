namespace GuideAntsApi.BackgroundJobs.Notifications;

public static class NotificationSubjects
{
    public static string ContentFileVersion(Guid id) => $"cfv:{id:N}";
    public static string NotebookFile(Guid id) => $"nbf:{id:N}";
    public static string AssistantFile(Guid id) => $"af:{id:N}";
    public static string Notebook(Guid id) => $"nb:{id:N}";
    public const string EmbeddingsRebuild = "embeddings-rebuild";
    public static string LocalModel(string modelKey) => $"local-model:{modelKey}";
    public static string ScheduledJob(Guid id) => $"scheduled-job:{id:N}";
    public static string ChatTurn(Guid id) => $"chat-turn:{id:N}";
    public static string RetentionCleanup(Guid publishedGuideId) => $"retention:{publishedGuideId:N}";
    public static string StartupCheck(string name) => $"startup:{name}";

    /// <summary>Parses "{prefix}:{guid}" keys, e.g. "cfv:…" gives ("cfv", id). Done in C#, never in a query.</summary>
    public static bool TryParseGuid(string subjectKey, out string prefix, out Guid id)
    {
        prefix = string.Empty;
        id = Guid.Empty;
        if (string.IsNullOrEmpty(subjectKey)) return false;
        var idx = subjectKey.IndexOf(':');
        if (idx <= 0) return false;
        if (!Guid.TryParse(subjectKey.AsSpan(idx + 1), out var parsed)) return false;
        prefix = subjectKey[..idx];
        id = parsed;
        return true;
    }
}

public static class NotificationStartupChecks
{
    public const string SharedWorkingFolders = "shared-working-folders";
    public const string HostFolderMounts = "host-folder-mounts";
    public const string LocalModelSweep = "local-model-sweep";
}

public static class NotificationLinkKinds
{
    public const string ContentFile = "contentFile";
    public const string NotebookFile = "notebookFile";
    public const string AssistantFile = "assistantFile";
    public const string GuideFile = "guideFile";
    public const string Notebook = "notebook";
    public const string Conversation = "conversation";
    public const string ScheduledJob = "scheduledJob";
    public const string Settings = "settings";
    public const string Items = "items";
    public const string None = "none";
}

public static class NotificationSettingsTabs
{
    public const string Services = "services";
    public const string ModelsRuntime = "models-runtime";
}
