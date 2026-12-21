using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Services.LlamaCpp;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.DataModel;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Endpoints;

public static class NotebookLlamaRuntimeEndpoints
{
    public static void MapNotebookLlamaRuntimeEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/notebooks/{notebookId:guid}/llama-runtime")
            .WithTags("NotebookLlamaRuntime")
            .RequireAuthorization("RequireApprovedUser");

        group.MapGet("/", async (
            [FromServices] INotebookModelRuntimeService runtimeService,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            [FromQuery] Guid? assistantId,
            [FromQuery] string? modelId,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookReaderAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            var status = await runtimeService.GetRuntimeStatusAsync(notebookId, assistantId, cancellationToken, modelId);
            return Results.Ok(status);
        })
        .Produces<NotebookLlamaRuntimeStatusDto>(StatusCodes.Status200OK);

        group.MapPost("/load", async (
            [FromServices] INotebookModelRuntimeService runtimeService,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            [FromBody] LoadRuntimeRequest request,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookContributorAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            try
            {
                var op = await runtimeService.StartLoadOperationAsync(
                    notebookId,
                    request.AssistantId,
                    cancellationToken,
                    request.ModelId);
                return Results.Accepted($"/api/notebooks/{notebookId}/llama-runtime/operations/{op.OperationId}", op);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireAuthorization("RequireContributor")
        .Produces<ModelLoadOperationDto>(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapPost("/unload", async (
            [FromServices] INotebookModelRuntimeService runtimeService,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            [FromBody] UnloadRuntimeRequest? request,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookContributorAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            try
            {
                var op = await runtimeService.StartUnloadForNotebookContextAsync(
                    notebookId,
                    request?.AssistantId,
                    cancellationToken,
                    request?.ModelId);
                return Results.Accepted(
                    $"/api/notebooks/{notebookId}/llama-runtime/operations/{op.OperationId}",
                    op);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .RequireAuthorization("RequireAdmin")
        .Produces<ModelLoadOperationDto>(StatusCodes.Status202Accepted)
        .Produces(StatusCodes.Status400BadRequest);

        group.MapGet("/operations/{operationId}", async (
            [FromServices] INotebookModelRuntimeService runtimeService,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            string operationId,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookReaderAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            var op = await runtimeService.GetOperationStatusAsync(notebookId, operationId, cancellationToken);
            if (op == null)
            {
                return Results.NotFound();
            }
            return Results.Ok(op);
        })
        .Produces<ModelLoadOperationDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        // Operator-initiated llama-server restart. Fronted as a per-notebook endpoint so the
        // browser UI's existing notebook-scoped auth + routing apply; the underlying work is
        // container-wide (one llama-server per ai container).
        group.MapPost("/restart", async (
            [FromServices] ILlamaRuntimeAdminClient adminClient,
            [FromServices] ILogger<LlamaRuntimeRestartLogger> logger,
            [FromServices] ApplicationDbContext db,
            Guid notebookId,
            CancellationToken cancellationToken,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureNotebookContributorAsync(teamAccessService, currentUserService, db, notebookId, cancellationToken);
            try
            {
                var result = await adminClient.RestartLlamaServerAsync(cancellationToken);
                logger.LogInformation(
                    "Llama-server restart requested for notebook {NotebookId}. termed={Termed} oldPid={OldPid} newPid={NewPid}",
                    notebookId,
                    result.Termed,
                    result.OldPid,
                    result.NewPid);
                return Results.Ok(result);
            }
            catch (TimeoutException ex)
            {
                logger.LogWarning(ex, "Llama-server restart timed out for notebook {NotebookId}", notebookId);
                return Results.Problem(
                    detail: ex.Message,
                    statusCode: StatusCodes.Status504GatewayTimeout,
                    title: "Local model runtime did not come back online in time.");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Llama-server restart failed for notebook {NotebookId}", notebookId);
                return Results.Problem(
                    detail: ex.Message,
                    statusCode: StatusCodes.Status502BadGateway,
                    title: "Failed to restart local model runtime.");
            }
        })
        .RequireAuthorization("RequireAdmin")
        .Produces<LlamaAdminRestartResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status502BadGateway)
        .Produces(StatusCodes.Status504GatewayTimeout);
    }

    public record LoadRuntimeRequest(Guid? AssistantId, string? ModelId = null);

    public record UnloadRuntimeRequest(Guid? AssistantId, string? ModelId = null);

    // Marker type: gives the restart endpoint a stable, descriptive logger category without
    // taking a dependency on a service-layer class.
    internal sealed class LlamaRuntimeRestartLogger { }
}