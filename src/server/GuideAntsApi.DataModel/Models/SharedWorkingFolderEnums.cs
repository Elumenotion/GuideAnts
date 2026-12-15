namespace GuideAntsApi.DataModel.Models;

public enum SharedWorkingFolderStatus
{
    Active = 0,
    Error = 1,
    Removed = 2
}

public enum SharedWorkingFolderLinkStatus
{
    PendingLink = 0,
    Linked = 1,
    LinkError = 2,
    Unlinked = 3
}
