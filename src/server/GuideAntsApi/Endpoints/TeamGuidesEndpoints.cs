using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Guides;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Endpoints;

public static class TeamGuidesEndpoints
{
    public static void MapTeamGuidesEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/teams/{teamId}/guides")
            .WithTags("Team Guides")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/", async (Guid teamId, IGuidesService guidesService) =>
        {
            try
            {
                var guides = await guidesService.GetGuidesAsync(teamId);
                return Results.Ok(guides);
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamGuides")
          .Produces<IEnumerable<GuideDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        // Static segments are declared before "/{guideId}" so they never bind as an id.
        group.MapGet("/merged", async (Guid teamId, Guid? projectId, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.GetMergedGuidesAsync(teamId, projectId));
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetMergedTeamGuides")
          .Produces<IEnumerable<GuideDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{guideId}", async (Guid teamId, Guid guideId, IGuidesService guidesService) =>
        {
            try
            {
                var guide = await guidesService.GetGuideAsync(teamId, guideId);
                return guide == null ? Results.NotFound() : Results.Ok(guide);
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamGuide")
          .Produces<GuideDetailsDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/", async (Guid teamId, CreateGuideDto dto, IGuidesService guidesService) =>
        {
            try
            {
                var guide = await guidesService.CreateGuideAsync(teamId, dto);
                return Results.Created($"/api/teams/{teamId}/guides/{guide.Id}", guide);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("CreateTeamGuide")
          .WithMetadata(new RequestSizeLimitAttribute(long.MaxValue))
          .Produces<GuideDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status400BadRequest)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapPut("/{guideId}", async (Guid teamId, Guid guideId, UpdateGuideDto dto, IGuidesService guidesService) =>
        {
            try
            {
                var guide = await guidesService.UpdateGuideAsync(teamId, guideId, dto);
                return Results.Ok(guide);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("UpdateTeamGuide")
          .WithMetadata(new RequestSizeLimitAttribute(long.MaxValue))
          .Produces<GuideDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{guideId}", async (Guid teamId, Guid guideId, IGuidesService guidesService) =>
        {
            try
            {
                var result = await guidesService.DeleteGuideAsync(teamId, guideId);
                return result ? Results.NoContent() : Results.NotFound();
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("DeleteTeamGuide")
          .Produces(StatusCodes.Status204NoContent)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{guideId}/duplicate", async (Guid teamId, Guid guideId, IGuidesService guidesService) =>
        {
            try
            {
                var guide = await guidesService.DuplicateGuideAsync(teamId, guideId);
                return Results.Created($"/api/teams/{teamId}/guides/{guide.Id}", guide);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("DuplicateTeamGuide")
          .Produces<GuideDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{guideId}/copy-to-team", async (Guid teamId, Guid guideId, IGuidesService guidesService) =>
        {
            try
            {
                var guide = await guidesService.CopyGlobalGuideToTeamAsync(teamId, guideId);
                return Results.Created($"/api/teams/{teamId}/guides/{guide.Id}", guide);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
        }).WithName("CopyGlobalGuideToTeam")
          .Produces<GuideDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{guideId}/environment", async (Guid teamId, Guid guideId, Guid? projectId, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.GetGuideEnvironmentAsync(teamId, guideId, projectId));
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamGuideEnvironment")
          .Produces<IReadOnlyList<EnvironmentVariableDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/{guideId}/environment", async (Guid teamId, Guid guideId, Guid? projectId, IReadOnlyCollection<EnvironmentVariableDto> variables, IGuidesService guidesService) =>
        {
            try
            {
                await guidesService.SaveGuideEnvironmentAsync(teamId, guideId, projectId, variables);
                return Results.NoContent();
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("SaveTeamGuideEnvironment")
          .Produces(StatusCodes.Status204NoContent)
          .Produces(StatusCodes.Status400BadRequest)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{guideId}/avatar", async (Guid teamId, Guid guideId, IGuidesService guidesService, HttpContext context) =>
        {
            try
            {
                var avatarBytes = await guidesService.GetGuideAvatarBytesAsync(teamId, guideId);
                if (avatarBytes == null) return Results.NotFound();
                context.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.File(avatarBytes, "image/png");
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamGuideAvatar")
          .Produces(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{guideId}/export", async (Guid teamId, Guid guideId, IGuideExportImportService exportImportService) =>
        {
            try
            {
                var zipBytes = await exportImportService.ExportGuideAsync(teamId, guideId);
                return Results.File(zipBytes, "application/zip", $"guide-{guideId}-{DateTime.UtcNow:yyyyMMddHHmmss}.zip");
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("ExportTeamGuide")
          .Produces(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/import", async (Guid teamId, IFormFile file, IGuideExportImportService exportImportService) =>
        {
            if (file == null || file.Length == 0) return Results.BadRequest(new { error = "No file uploaded" });
            if (!file.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "File must be a .zip archive" });
            try
            {
                using var stream = file.OpenReadStream();
                var result = await exportImportService.ImportGuideAsync(teamId, stream);
                return Results.Ok(result);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("ImportTeamGuide")
          .Produces<ImportGuideResultDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound)
          .DisableAntiforgery();
    }
}
