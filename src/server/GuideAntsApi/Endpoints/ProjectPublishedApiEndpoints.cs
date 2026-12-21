using System.Text.Json;
using System.Text.Json.Serialization;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.SystemGuide;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Management endpoints for the project-level published wire API
/// (models are guides). Mirrors the GuidesPublishingEndpoints patterns:
/// admin authorization, api-key show-once, config serialized as JSON.
/// </summary>
public static class ProjectPublishedApiEndpoints
{
    private static readonly JsonSerializerOptions WireApiJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static ProjectPublishedApiDto ToDto(ProjectPublishedApi api)
    {
        return new ProjectPublishedApiDto
        {
            ProjectId = api.ProjectId,
            Active = api.Active,
            WireApiConfig = DeserializeWireApiConfig(api.WireApiConfigJson),
            HasApiKey = !string.IsNullOrWhiteSpace(api.ApiKeyHash),
            Models = api.Models
                .OrderBy(m => m.ModelName ?? m.Guide.Name)
                .Select(m => new ProjectPublishedApiModelDto
                {
                    Id = m.Id,
                    GuideId = m.GuideId,
                    GuideName = m.Guide?.Name ?? string.Empty,
                    ModelName = m.ModelName,
                    EffectiveModelName = !string.IsNullOrWhiteSpace(m.ModelName) ? m.ModelName : (m.Guide?.Name ?? string.Empty),
                    Enabled = m.Enabled,
                    NotebookId = m.NotebookId,
                    Created = m.Created
                })
                .ToList()
        };
    }

    private static string? SerializeWireApiConfig(ProjectWireApiConfigDto? config)
    {
        if (config is null)
        {
            return null;
        }

        var hasContent = config.AliasMap is { Count: > 0 } || config.MaxRequestSizes is not null;
        return hasContent ? JsonSerializer.Serialize(config, WireApiJsonOptions) : null;
    }

    private static ProjectWireApiConfigDto? DeserializeWireApiConfig(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProjectWireApiConfigDto>(json, WireApiJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static void MapProjectPublishedApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/projects/{projectId}/published-api")
            .WithTags("Project Published API")
            .RequireAuthorization("RequireAdmin")
            .WithSystemProjectAccessGuard()
            .WithOpenApi();

        // Get the project published API configuration (null when not configured)
        group.MapGet("/", async (
            Guid projectId,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureReaderAsync(teamAccessService, currentUserService, projectId);
            var api = await db.ProjectPublishedApis
                .AsNoTracking()
                .Include(a => a.Models)
                .ThenInclude(m => m.Guide)
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            return api is null ? Results.Ok((ProjectPublishedApiDto?)null) : Results.Ok(ToDto(api));
        })
        .WithName("GetProjectPublishedApi")
        .Produces<ProjectPublishedApiDto?>(StatusCodes.Status200OK);

        // Create or update the project published API configuration
        group.MapPut("/", async (
            Guid projectId,
            UpdateProjectPublishedApiDto dto,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var projectExists = await db.Projects.AnyAsync(p => p.Id == projectId && !p.Deleted);
            if (!projectExists)
            {
                return Results.NotFound();
            }

            var api = await db.ProjectPublishedApis
                .Include(a => a.Models)
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            if (api is null)
            {
                api = new ProjectPublishedApi
                {
                    ProjectId = projectId,
                    Created = DateTime.UtcNow
                };
                db.ProjectPublishedApis.Add(api);
            }

            if (dto.Active.HasValue)
            {
                api.Active = dto.Active.Value;
            }

            if (dto.WireApiConfig is not null)
            {
                api.WireApiConfigJson = SerializeWireApiConfig(dto.WireApiConfig);
            }

            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            var loaded = await db.ProjectPublishedApis
                .AsNoTracking()
                .Include(a => a.Models)
                .ThenInclude(m => m.Guide)
                .FirstAsync(a => a.Id == api.Id);

            return Results.Ok(ToDto(loaded));
        })
        .WithName("UpdateProjectPublishedApi")
        .Produces<ProjectPublishedApiDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // Add a guide as a model
        group.MapPost("/models", async (
            Guid projectId,
            AddProjectPublishedApiModelDto dto,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var guide = await db.Assistants.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == dto.GuideId && a.Kind == AssistantKind.Guide);
            if (guide is null)
            {
                return Results.BadRequest(new { error = "guide_not_found", message = "The selected assistant is not a guide." });
            }

            var api = await db.ProjectPublishedApis
                .Include(a => a.Models)
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            if (api is null)
            {
                api = new ProjectPublishedApi
                {
                    ProjectId = projectId,
                    Created = DateTime.UtcNow
                };
                db.ProjectPublishedApis.Add(api);
            }

            var modelName = string.IsNullOrWhiteSpace(dto.ModelName) ? null : dto.ModelName.Trim();
            var effectiveName = modelName ?? guide.Name;

            var duplicate = await db.ProjectPublishedApiModels.AnyAsync(m =>
                m.ProjectPublishedApiId == api.Id &&
                (m.GuideId == dto.GuideId ||
                 (!string.IsNullOrWhiteSpace(m.ModelName) && m.ModelName.ToLower() == effectiveName.ToLower())));
            if (duplicate)
            {
                return Results.Conflict(new { error = "model_exists", message = $"The guide or model name '{effectiveName}' is already configured." });
            }

            var model = new ProjectPublishedApiModel
            {
                ProjectPublishedApiId = api.Id,
                GuideId = dto.GuideId,
                ModelName = modelName,
                Enabled = dto.Enabled,
                Created = DateTime.UtcNow
            };
            db.ProjectPublishedApiModels.Add(model);

            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            var loaded = await db.ProjectPublishedApis
                .AsNoTracking()
                .Include(a => a.Models)
                .ThenInclude(m => m.Guide)
                .FirstAsync(a => a.Id == api.Id);

            return Results.Ok(ToDto(loaded));
        })
        .WithName("AddProjectPublishedApiModel")
        .Produces<ProjectPublishedApiDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        // Update a model (model name and/or enabled)
        group.MapPut("/models/{modelId:guid}", async (
            Guid projectId,
            Guid modelId,
            AddProjectPublishedApiModelDto dto,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var api = await db.ProjectPublishedApis
                .Include(a => a.Models)
                .ThenInclude(m => m.Guide)
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            var model = api?.Models.FirstOrDefault(m => m.Id == modelId);
            if (api is null || model is null)
            {
                return Results.NotFound();
            }

            var modelName = string.IsNullOrWhiteSpace(dto.ModelName) ? null : dto.ModelName.Trim();
            var effectiveName = modelName ?? model.Guide?.Name ?? string.Empty;

            var duplicate = await db.ProjectPublishedApiModels.AnyAsync(m =>
                m.ProjectPublishedApiId == api.Id &&
                m.Id != modelId &&
                !string.IsNullOrWhiteSpace(m.ModelName) &&
                m.ModelName.ToLower() == effectiveName.ToLower());
            if (duplicate)
            {
                return Results.Conflict(new { error = "model_name_taken", message = $"The model name '{effectiveName}' is already configured." });
            }

            model.ModelName = modelName;
            model.Enabled = dto.Enabled;
            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            var loaded = await db.ProjectPublishedApis
                .AsNoTracking()
                .Include(a => a.Models)
                .ThenInclude(m => m.Guide)
                .FirstAsync(a => a.Id == api.Id);

            return Results.Ok(ToDto(loaded));
        })
        .WithName("UpdateProjectPublishedApiModel")
        .Produces<ProjectPublishedApiDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        // Remove a model
        group.MapDelete("/models/{modelId:guid}", async (
            Guid projectId,
            Guid modelId,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var api = await db.ProjectPublishedApis
                .Include(a => a.Models)
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            var model = api?.Models.FirstOrDefault(m => m.Id == modelId);
            if (api is null || model is null)
            {
                return Results.NotFound();
            }

            db.ProjectPublishedApiModels.Remove(model);
            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            return Results.NoContent();
        })
        .WithName("RemoveProjectPublishedApiModel")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // Generate or regenerate the project API key (shown once)
        group.MapPost("/api-key", async (
            Guid projectId,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var api = await db.ProjectPublishedApis
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            if (api is null)
            {
                return Results.NotFound();
            }

            var plainApiKey = PublishedGuideAuthService.GenerateApiKey();
            api.ApiKeyHash = PublishedGuideAuthService.HashApiKey(plainApiKey);
            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            return Results.Ok(new ApiKeyGenerationResultDto
            {
                ApiKey = plainApiKey,
                Warning = "This API key will only be shown once. Store it securely - you will not be able to retrieve it again."
            });
        })
        .WithName("GenerateProjectPublishedApiKey")
        .Produces<ApiKeyGenerationResultDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);

        // Remove the project API key (rejects all wire requests until regenerated)
        group.MapDelete("/api-key", async (
            Guid projectId,
            [FromServices] ApplicationDbContext db,
            ITeamAccessService teamAccessService, ICurrentUserService currentUserService) =>
        {
            await ProjectAccessEnforcement.EnsureContributorAsync(teamAccessService, currentUserService, projectId);
            var api = await db.ProjectPublishedApis
                .FirstOrDefaultAsync(a => a.ProjectId == projectId);

            if (api is null)
            {
                return Results.NotFound();
            }

            api.ApiKeyHash = null;
            api.Updated = DateTime.UtcNow;
            await db.SaveChangesAsync();

            return Results.NoContent();
        })
        .WithName("RemoveProjectPublishedApiKey")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound);
    }
}
