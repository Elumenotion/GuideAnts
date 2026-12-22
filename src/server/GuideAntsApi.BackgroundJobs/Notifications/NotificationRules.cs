namespace GuideAntsApi.BackgroundJobs.Notifications;

public static class NotificationRules
{
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(30);
    public static readonly TimeSpan GroupWindow = TimeSpan.FromMinutes(10);
    public const int MaxItemsPerEntryInList = 100;
    public const int MaxEntriesInList = 200;
}
