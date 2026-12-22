using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.SystemGuide;
using GuideAntsApi.Services.Components;
using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Services.Team;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Shared working folders (plan §8.1). Lifecycle operations are folderId-keyed;
/// content and mutation operations are path-keyed (AD5/C2). RBAC (AD6):
/// read/use = RequireApprovedUser; create/rename/remove/upload/delete-inside/
/// reconcile = RequireContributor. No server path is ever returned (R13).
/// </summary>
public static class SharedWorkingFolderEndpoints
{
    public static void MapSharedWorkingFolderEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/projects/{projectId}/shared-working-folders")
            .WithTags("Shared Working Folders")
            .RequireAuthorization("RequireApprovedUser")
            .WithSystemProjectAccessGuard()
            .WithOpenApi();

        // GET / — list Active folders (Removed filtered server-side).
        group.MapGet("/", async (Guid projectId, ISharedWorkingFolderService service, ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureReaderAsync(teamAccessService, currentUserService, projectId);
            var folders = await service.ListAsync(projectId);
            return Results.Ok(folders);
        })
        .WithName("ListSharedWorkingFolders")
        .Produces<IReadOnlyList<SharedWorkingFolderSummaryDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized);

        // POST / {name} — create (R1). 409 with the validator message on collision.
        group.MapPost("/", async (
            Guid projectId,
            [FromBody] CreateSharedWorkingFolderRequest request,
            ISharedWorkingFolderService service,
            ICurrentUserService currentUserService,
            ITeamAccessService teamAccessService,
            CancellationToken cancellationToken) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken);
            if (currentUser == null)
            {
                return Results.Unauthorized();
            }

            if (request == null || string.IsNullOrWhiteSpace(request.Name))
            {
                return Results.BadRequest(new { message = "A name is required." });
            }

            try
            {
                var detail = await service.CreateAsync(projectId, request.Name, currentUser.UserId, cancellationToken);
                return Results.Created($"/api/projects/{projectId}/shared-working-folders/{detail.FolderId}", detail);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .WithName("CreateSharedWorkingFolder")
        .RequireAuthorization("RequireContributor")
        .Produces<SharedWorkingFolderDetailDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status401Unauthorized);

        // PATCH /{folderId} {newName} — rename + cascade relink (R11, D4).
        group.MapPatch("/{folderId:guid}", async (
            Guid projectId,
            Guid folderId,
            [FromBody] RenameSharedWorkingFolderRequest request,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                var detail = await service.RenameAsync(projectId, folderId, request.NewName);
                return Results.Ok(detail);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .WithName("RenameSharedWorkingFolder")
        .RequireAuthorization("RequireContributor")
        .Produces<SharedWorkingFolderDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // DELETE /{folderId} — remove cascade; delete deletes (R11, D1).
        group.MapDelete("/{folderId:guid}", async (
            Guid projectId,
            Guid folderId,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                await service.RemoveAsync(projectId, folderId);
                return Results.NoContent();
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .WithName("RemoveSharedWorkingFolder")
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // POST /{folderId}/reconcile — re-link/repair; per-notebook summary.
        group.MapPost("/{folderId:guid}/reconcile", async (
            Guid projectId,
            Guid folderId,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            try
            {
                var result = await service.ReconcileAsync(projectId, folderId);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        })
        .WithName("ReconcileSharedWorkingFolder")
        .RequireAuthorization("RequireContributor")
        .Produces<SharedWorkingFolderReconcileResult>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // POST /upload?path=... (multipart) — write bytes under the named shared root.
        // No DB rows, no lineage (R3/R4). Client builds the file and POSTs here.
        group.MapPost("/upload", async (
            Guid projectId,
            [FromQuery] string path,
            HttpContext context,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var form = await context.Request.ReadFormAsync();
            var file = form.Files.FirstOrDefault();
            if (file == null)
            {
                return Results.BadRequest(new { error = "No file was uploaded." });
            }

            await using var stream = file.OpenReadStream();
            var result = await service.UploadAsync(projectId, path, stream, file.FileName);
            return ToMutationResult(result);
        })
        .WithName("UploadSharedWorkingFolderFile")
        .RequireAuthorization("RequireContributor")
        .DisableAntiforgery()
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // POST /create-folder {path} — mkdir under the named shared root.
        group.MapPost("/create-folder", async (
            Guid projectId,
            [FromBody] CreateSharedWorkingFolderFolderRequest request,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var result = await service.CreateFolderAsync(projectId, request.Path);
            return ToMutationResult(result);
        })
        .WithName("CreateSharedWorkingFolderFolder")
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // PATCH /rename {path, newName} — rename a file/folder inside the shared root.
        group.MapPatch("/rename", async (
            Guid projectId,
            [FromBody] RenameSharedWorkingFolderEntryRequest request,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var result = await service.RenameEntryAsync(projectId, request.Path, request.NewName);
            return ToMutationResult(result);
        })
        .WithName("RenameSharedWorkingFolderEntry")
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);

        // DELETE /delete {path} — delete a file/subfolder inside the shared root.
        group.MapDelete("/delete", async (
            Guid projectId,
            [FromBody] DeleteSharedWorkingFolderEntryRequest request,
            ISharedWorkingFolderService service,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var result = await service.DeleteEntryAsync(projectId, request.Path);
            return ToMutationResult(result);
        })
        .WithName("DeleteSharedWorkingFolderEntry")
        .RequireAuthorization("RequireContributor")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status401Unauthorized);
    }

    private static IResult ToMutationResult(SharedWorkingFolderMutationResult result)
    {
        if (result.Success)
        {
            return Results.NoContent();
        }

        return Results.NotFound(new { error = result.Error });
    }

}
