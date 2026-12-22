using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models;
using GuideAntsApi.Services.NotebookHeaderToolbar;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Endpoints;

public static class NotebookHeaderToolbarEndpoints
{
    public static void MapNotebookHeaderToolbarEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/notebooks/{notebookId:guid}/header-toolbar")
            .WithTags("NotebookHeaderToolbar")
            .RequireAuthorization("RequireApprovedUser");

        group.MapGet("/", async (
            [FromServices] INotebookHeaderToolbarService toolbar,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            [FromQuery] Guid? conversationId,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookReaderAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            try
            {
                var dto = await toolbar.GetToolbarAsync(notebookId, conversationId, cancellationToken);
                return Results.Ok(dto);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .RequireAuthorization("RequireAdmin")
        .Produces<NotebookHeaderToolbarDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/chat-readiness", async (
            [FromServices] INotebookHeaderToolbarService toolbar,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            [FromQuery] Guid? conversationId,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookReaderAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            try
            {
                var dto = await toolbar.GetChatReadinessAsync(notebookId, conversationId, cancellationToken);
                return Results.Ok(dto);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .Produces<NotebookChatReadinessDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);
    }
}
