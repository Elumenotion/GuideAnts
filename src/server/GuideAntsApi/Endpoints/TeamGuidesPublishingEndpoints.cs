using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Mcp;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Services.Auth;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Team-scoped publishing. A team guide publishes only into projects of the
/// same team; the publish handler rejects a foreign-team project (404) and
/// a non-team-owner caller (404). Modelled on GuidesPublishingEndpoints,
/// limited to the create + in-project lookup + friendly-name validate
/// surface that team publishing needs.
/// </summary>
public static class TeamGuidesPublishingEndpoints
{
    public static void MapTeamGuidesPublishingEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/teams/{teamId}/guides/{guideId}/publish")
            .WithTags("Team Guides Publishing")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/validate-friendly-name/{friendlyName}", async (
            Guid teamId, Guid guideId, string friendlyName,
            [FromServices] ApplicationDbContext db,
            [FromServices] ITeamAccessService teamAccessService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            if (!await IsTeamOwnerAsync(teamAccessService, currentUserService, teamId, cancellationToken))
                return Results.NotFound();

            var ownsGuide = await db.Assistants.AsNoTracking()
                .AnyAsync(a => a.Id == guideId && a.Kind == AssistantKind.Guide && a.OwnerTeamId == teamId);
            if (!ownsGuide)
                return Results.NotFound();

            var encoded = Uri.EscapeDataString(friendlyName);
            if (encoded != friendlyName)
                return Results.Ok(new { available = false, reason = "Friendly name contains invalid characters for URL" });

            var exists = await db.PublishedGuides
                .Where(pg => pg.FriendlyName != null && pg.FriendlyName.ToLower() == friendlyName.ToLower())
                .AnyAsync();
            return Results.Ok(new { available = !exists, reason = exists ? "Friendly name is already taken" : null });
        }).WithName("ValidateTeamFriendlyName")
          .Produces<object>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("", async (
            Guid teamId, Guid guideId,
            [FromBody] PublishGuideDto dto,
            [FromServices] ApplicationDbContext db,
            [FromServices] INotebookService notebookService,
            [FromServices] IMcpSandboxPublishGateService mcpSandboxPublishGateService,
            [FromServices] ITeamAccessService teamAccessService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            if (!await IsTeamOwnerAsync(teamAccessService, currentUserService, teamId, cancellationToken))
                return Results.NotFound(new { error = "Only a team owner may publish this guide." });

            var guide = await db.Assistants
                .Where(a => a.Id == guideId && a.Kind == AssistantKind.Guide && a.OwnerTeamId == teamId)
                .FirstOrDefaultAsync();
            if (guide == null)
                return Results.NotFound(new { error = "Guide not found in this team" });

            var projectTeamId = await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == dto.ProjectId)
                .Select(p => (Guid?)p.TeamId)
                .FirstOrDefaultAsync(cancellationToken);
            if (projectTeamId != teamId)
                return Results.NotFound(new { error = "Project does not belong to this team" });

            await McpDescriptorMigrator.BackfillGuideSchemasAsync(db, guideId);

            if (dto.AuthMode == PublishedGuideAuthMode.AppIdentity)
            {
                return Results.BadRequest(new { error = "app_identity_auth_not_configurable_via_api" });
            }

            if (!string.IsNullOrWhiteSpace(dto.FriendlyName))
            {
                var encoded = Uri.EscapeDataString(dto.FriendlyName);
                if (encoded != dto.FriendlyName)
                    return Results.BadRequest(new { error = "Friendly name contains invalid characters for URL", field = "friendlyName" });

                var existingFriendlyName = await db.PublishedGuides
                    .Where(pg => pg.FriendlyName != null && pg.FriendlyName.ToLower() == dto.FriendlyName.ToLower())
                    .AnyAsync();
                if (existingFriendlyName)
                    return Results.Conflict(new { error = "Friendly name is already taken", field = "friendlyName" });
            }

            if (dto.DailyChargeLimitUsd.HasValue && dto.DailyChargeLimitUsd.Value < 0m)
                return Results.BadRequest(new { error = "Daily cost limit must be >= 0", field = "dailyChargeLimitUsd" });
            if (dto.BillingPeriodChargeLimitUsd.HasValue && dto.BillingPeriodChargeLimitUsd.Value < 0m)
                return Results.BadRequest(new { error = "Monthly cost limit must be >= 0", field = "billingPeriodChargeLimitUsd" });

            var guideSchemas = await db.AssistantOpenApiSchemas
                .AsNoTracking()
                .Where(schema => schema.AssistantId == guideId)
                .Select(schema => new { schema.Name, schema.SpecificationJson, schema.ApiHost })
                .ToListAsync(cancellationToken);
            var guideCustomTools = guideSchemas
                .Select(schema => new CustomToolDto(schema.Name, schema.SpecificationJson, schema.ApiHost, null))
                .ToList();

            var sandboxPublishBlock = await mcpSandboxPublishGateService.GetPublishBlockMessageAsync(
                dto.ProjectId, guideId, guideCustomTools, cancellationToken);
            if (sandboxPublishBlock is not null)
            {
                return Results.BadRequest(new { error = "sandbox_mcp_not_applied", message = sandboxPublishBlock });
            }

            var existingPublish = await db.PublishedGuides
                .Include(pg => pg.Notebook)
                .Where(pg => pg.GuideId == guideId && pg.Notebook.ProjectId == dto.ProjectId)
                .FirstOrDefaultAsync();
            if (existingPublish != null)
                return Results.Conflict(new { error = "Guide is already published in this project", publishedGuideId = existingPublish.Id });

            var notebook = await notebookService.CreateAsync(
                dto.ProjectId,
                new CreateNotebookDto
                {
                    Title = $"Published {guide.Name}",
                    Description = $"Published guide notebook for {guide.Name}",
                    GuideId = guideId
                });

            var publishedGuide = new PublishedGuide
            {
                GuideId = guideId,
                NotebookId = notebook.Id,
                Created = DateTime.UtcNow,
                Active = true,
                RetentionPeriod = dto.RetentionPeriod,
                MaxUserMessageLength = dto.MaxUserMessageLength,
                MaxTurns = dto.MaxTurns,
                DailyChargeLimitUsd = dto.DailyChargeLimitUsd,
                BillingPeriodChargeLimitUsd = dto.BillingPeriodChargeLimitUsd,
                AuthValidationWebhookUrl = dto.AuthValidationWebhookUrl,
                AuthWebhookTimeoutSeconds = dto.AuthWebhookTimeoutSeconds,
                AuthMode = PublishedGuideAuthService.EffectiveAuthMode(new DataModel.Models.PublishedGuide
                {
                    ApiKeyHash = null,
                    AuthValidationWebhookUrl = dto.AuthValidationWebhookUrl
                }),
                FriendlyName = dto.FriendlyName,
                DisplayMode = dto.DisplayMode ?? "full",
                CommandMode = dto.CommandMode,
                ShowTurnNavigation = dto.ShowTurnNavigation,
                Collapsible = dto.Collapsible,
                ShowConversationStarters = dto.ShowConversationStarters,
                ShowAttachments = dto.ShowAttachments,
                ShowSpeechToText = dto.ShowSpeechToText,
                WireApiConfigJson = GuidesPublishingEndpoints.SerializeWireApiConfig(dto.WireApiConfig),
                McpEnabled = dto.McpEnabled,
                McpDescription = dto.McpDescription
            };

            db.PublishedGuides.Add(publishedGuide);
            await db.SaveChangesAsync();

            publishedGuide.Guide = guide;
            var result = GuidesPublishingEndpoints.ToDto(publishedGuide, dto.ProjectId);
            return Results.Created($"/api/teams/{teamId}/guides/{guideId}/publish/{publishedGuide.Id}", result);
        }).WithName("PublishTeamGuide")
          .Produces<PublishedGuideDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status400BadRequest)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/in-project/{projectId}", async (
            Guid teamId, Guid guideId, Guid projectId,
            [FromServices] ApplicationDbContext db,
            [FromServices] ITeamAccessService teamAccessService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            if (!await IsTeamOwnerAsync(teamAccessService, currentUserService, teamId, cancellationToken))
                return Results.NotFound();

            var projectTeamId = await db.Projects
                .AsNoTracking()
                .Where(p => p.Id == projectId)
                .Select(p => (Guid?)p.TeamId)
                .FirstOrDefaultAsync();
            if (projectTeamId != teamId)
                return Results.NotFound();

            var publishedGuide = await db.PublishedGuides
                .Include(pg => pg.Guide)
                .Include(pg => pg.Notebook)
                .Where(pg => pg.GuideId == guideId && pg.Notebook.ProjectId == projectId)
                .OrderByDescending(pg => pg.Created)
                .FirstOrDefaultAsync();
            if (publishedGuide == null)
                return Results.Content("null", "application/json");

            return Results.Ok(GuidesPublishingEndpoints.ToDto(publishedGuide, projectId));
        }).WithName("GetTeamPublishedGuideInProject")
          .Produces<PublishedGuideDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// Publisher gate for the team publish surface: only a team Owner of
    /// {teamId} may publish, probe friendly names, or read publish state.
    /// Non-owners (Members, outsiders, global Admins who are not team Owners)
    /// get 404, matching the guide-management guard. Consumer-side auth
    /// (PublishedGuideAuthService) is unchanged and orthogonal.
    /// </summary>
    private static async Task<bool> IsTeamOwnerAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid teamId,
        CancellationToken cancellationToken)
    {
        var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser is null)
            return false;

        return await teamAccessService.IsTeamOwnerAsync(currentUser.UserId, teamId, cancellationToken).ConfigureAwait(false);
    }
}
