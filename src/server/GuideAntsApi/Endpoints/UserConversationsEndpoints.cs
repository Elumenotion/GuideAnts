using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Models.Conversations;

namespace GuideAntsApi.Endpoints;

public static class UserConversationsEndpoints
{
    public static void MapUserConversationsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/conversations")
            .WithTags("UserConversations")
            .RequireAuthorization("RequireApprovedUser");

        // Get user conversations across all projects with pagination, search, and sorting
        group.MapGet("/", async (
            [FromServices] IConversationService svc,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            [FromQuery] string? search = null,
            [FromQuery] string sortBy = "date",
            [FromQuery] string sortOrder = "desc") =>
        {
            var query = new UserConversationsQuery
            {
                Page = page,
                PageSize = pageSize,
                Search = search,
                SortBy = sortBy,
                SortOrder = sortOrder
            };
            
            var result = await svc.GetUserConversationsAsync(query);
            return Results.Ok(result);
        })
        .WithName("GetUserConversations")
        .Produces<PagedUserConversationsDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized);

        // Scoped full-text search over conversation titles and user-visible message content.
        // scope=global|project|notebook; project/notebook require the matching id parameter.
        group.MapGet("/search", async (
            [FromServices] IConversationService svc,
            [FromQuery] string search,
            [FromQuery] string scope = "global",
            [FromQuery] Guid? projectId = null,
            [FromQuery] Guid? notebookId = null,
            [FromQuery] int maxResults = 50) =>
        {
            if (!Enum.TryParse<ConversationSearchScope>(scope, ignoreCase: true, out var parsedScope))
            {
                return Results.BadRequest(new { error = $"Unknown scope '{scope}'. Expected global, project or notebook." });
            }

            var query = new ConversationSearchQuery
            {
                Search = search,
                Scope = parsedScope,
                ProjectId = projectId,
                NotebookId = notebookId,
                MaxResults = maxResults
            };

            try
            {
                var results = await svc.SearchConversationsAsync(query);
                return Results.Ok(results);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("SearchConversations")
        .Produces<IReadOnlyList<ConversationSearchResultDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized);
    }
}






