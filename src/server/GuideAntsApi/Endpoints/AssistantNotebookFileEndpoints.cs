using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Components.Sync;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Assistant-scoped Notebook Files sync: re-materialize this guide's or assistant's own Notebook
/// Files (FolderKind "CodeInterpreter") into the notebooks that use it, after it was edited.
/// A guide syncs its own top-level namespace; an assistant syncs only its crew folders in the
/// notebooks of the guides that have it in crew. One entity never syncs another's files.
/// </summary>
public static class AssistantNotebookFileEndpoints
{
    public static void MapAssistantNotebookFileEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/assistants")
            .WithTags("Assistants")
            .RequireAuthorization("RequireAdmin")
            .WithOpenApi();

        group.MapPost("/{assistantId:guid}/notebook-files/sync", async (
            Guid assistantId,
            IAssistantNotebookFilesSyncService sync,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await sync.SyncNotebookFilesAsync(
                    assistantId, ct));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("SyncGuideNotebookFiles")
        .Produces<NotebookFilesSyncResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);
    }
}
