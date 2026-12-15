using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.PublishedWireApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Endpoints.PublishedWire;

/// <summary>
/// GET /models for the project-level wire API: lists the configured, enabled
/// guide models (ModelName ?? Guide.Name). No aliases - the models ARE the guides.
/// </summary>
public static class ProjectWireModelsHandler
{
    public static async Task<IResult> GetModelsAsync(
        HttpContext httpContext,
        [FromRoute] Guid projectId,
        [FromServices] IProjectWireApiExecutionContextResolver resolver,
        [FromServices] GuideAntsApi.DataModel.ApplicationDbContext db)
    {
        var resolution = await resolver.ResolveAsync(
            httpContext,
            projectId,
            requestedModel: null,
            ct: httpContext.RequestAborted);
        if (!resolution.Success)
        {
            return resolution.ErrorResult!;
        }

        var models = await db.ProjectPublishedApiModels
            .AsNoTracking()
            .Include(m => m.Guide)
            .Where(m => m.ProjectPublishedApiId == resolution.Context!.PubId && m.Enabled)
            .OrderBy(m => m.ModelName ?? m.Guide.Name)
            .ToListAsync(httpContext.RequestAborted);

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var data = models.Select(model => new
        {
            id = ProjectWireApiExecutionContextResolver.EffectiveModelName(model),
            @object = "model",
            created = now,
            owned_by = "guideants",
            permission = Array.Empty<object>()
        });

        return Results.Json(new
        {
            @object = "list",
            data
        }, WireJson.SerializationOptions);
    }
}
