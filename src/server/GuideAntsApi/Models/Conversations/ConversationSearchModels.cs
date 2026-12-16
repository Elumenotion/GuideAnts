namespace GuideAntsApi.Models.Conversations;

/// <summary>
/// Scope of a conversation search, declared by the caller (the UI button's scope).
/// </summary>
public enum ConversationSearchScope
{
    /// <summary>All conversations visible to any authenticated user (deleted/system projects excluded).</summary>
    Global,
    /// <summary>Conversations within one project.</summary>
    Project,
    /// <summary>Conversations within one notebook.</summary>
    Notebook
}

/// <summary>Query for the scoped conversation search endpoint.</summary>
public class ConversationSearchQuery
{
    /// <summary>The search term matched against conversation titles and message content.</summary>
    public string Search { get; set; } = string.Empty;

    /// <summary>Scope of the search. Required.</summary>
    public ConversationSearchScope Scope { get; set; } = ConversationSearchScope.Global;

    /// <summary>Project id; required when <see cref="Scope"/> is <see cref="ConversationSearchScope.Project"/>.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>Notebook id; required when <see cref="Scope"/> is <see cref="ConversationSearchScope.Notebook"/>.</summary>
    public Guid? NotebookId { get; set; }

    /// <summary>Maximum number of results (1-100).</summary>
    public int MaxResults { get; set; } = 50;
}

/// <summary>
/// One search result: a conversation ranked by match weight.
/// <paramref name="LastActivity"/> is a UTC instant; clients render it in the browser's locale.
/// </summary>
public record ConversationSearchResultDto(
    Guid ConversationId,
    string Title,
    DateTime LastActivity,
    int Weight,
    string Url
);
