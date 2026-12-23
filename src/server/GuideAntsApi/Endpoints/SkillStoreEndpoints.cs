using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Skills;

namespace GuideAntsApi.Endpoints;

public static class SkillStoreEndpoints
{
    public static void MapSkillStoreEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/skillstore")
            .WithTags("SkillStore")
            .RequireAuthorization("RequireAdmin")
            .WithOpenApi();

        group.MapGet("/", async (string? search, ISkillCatalogService catalog, CancellationToken ct) =>
        {
            var entries = await catalog.ListAsync(search, ct);
            return Results.Ok(entries);
        })
        .WithName("ListSkillStore")
        .Produces<IReadOnlyList<SkillCatalogEntryDto>>(StatusCodes.Status200OK);

        group.MapGet("/{name}", async (string name, int? version, ISkillCatalogService catalog, CancellationToken ct) =>
        {
            var detail = await catalog.GetAsync(name, version, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        })
        .WithName("GetSkillStoreEntry")
        .Produces<SkillCatalogDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{name}/package", async (string name, int? version, ISkillCatalogService catalog, CancellationToken ct) =>
        {
            var package = await catalog.GetPackageAsync(name, version, ct);
            return package is null ? Results.NotFound() : Results.Ok(package);
        })
        .WithName("GetSkillStorePackage")
        .Produces<SkillCatalogPackageDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/publish", async (SkillPublishRequest request, ISkillCatalogService catalog, CancellationToken ct) =>
        {
            try
            {
                var result = await catalog.PublishFromAssistantAsync(request.AssistantId, request.SkillName, ct);
                return Results.Ok(result);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("PublishSkillToStore")
        .Produces<SkillPublishResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest);

        // Push actions (R4/R5/R7). Existence-scoped: each one updates only the places where the
        // skill already exists and never installs it anywhere new.
        group.MapPost("/{name}/push-to-guides", async (
            string name,
            Guid? teamId,
            ISkillInstallService install,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await install.PushToGuidesAsync(name, teamId, ct));
            }
            catch (SkillInstallService.SkillNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("PushSkillToGuides")
        .Produces<SkillPushToGuidesResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{name}/push-to-notebooks", async (
            string name,
            Guid? teamId,
            ISkillCatalogService catalog,
            ISkillNotebookSyncService sync,
            CancellationToken ct) =>
        {
            if (await catalog.GetAsync(name, null, ct) is null)
            {
                return Results.NotFound(new { error = $"Skill '{name}' is not in the catalog." });
            }

            try
            {
                return Results.Ok(await sync.PushSkillToNotebooksAsync(name, teamId, ct));
            }
            catch (SkillInstallService.SkillNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("PushSkillToNotebooks")
        .Produces<SkillPushToNotebooksResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        // Combined push (R7): guides first, then the notebooks of those guides - notebooks
        // re-copy from the guide, so the guide must hold the new version first.
        group.MapPost("/{name}/push", async (
            string name,
            Guid? teamId,
            ISkillInstallService install,
            ISkillNotebookSyncService sync,
            CancellationToken ct) =>
        {
            try
            {
                var guides = await install.PushToGuidesAsync(name, teamId, ct);
                var notebooks = await sync.PushSkillToNotebooksAsync(name, teamId, ct);
                return Results.Ok(new SkillPushEverywhereResultDto(guides, notebooks));
            }
            catch (SkillInstallService.SkillNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        })
        .WithName("PushSkillEverywhere")
        .Produces<SkillPushEverywhereResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/{name}", async (string name, ISkillCatalogService catalog, CancellationToken ct) =>
        {
            var orphaned = await catalog.DeleteAsync(name, ct);
            return orphaned is null
                ? Results.NotFound()
                : Results.Ok(new { name, orphanedInstalls = orphaned.Value });
        })
        .WithName("DeleteSkillStoreEntry")
        .Produces(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);
    }
}
