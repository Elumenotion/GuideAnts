using Microsoft.AspNetCore.Mvc;
using GuideAntsApi.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Guides;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Endpoints;

public static class TeamAssistantsEndpoints
{
    public static void MapTeamAssistantsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/teams/{teamId}/assistants")
            .WithTags("Team Assistants")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/", async (Guid teamId, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.GetAssistantsAsync(teamId));
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamAssistants")
          .Produces<IEnumerable<AssistantDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        // Static segments are declared before "/{assistantId}" so they never bind as an id.
        group.MapGet("/merged", async (Guid teamId, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.GetMergedAssistantsAsync(teamId));
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetMergedTeamAssistants")
          .Produces<IEnumerable<AssistantDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{assistantId}", async (Guid teamId, Guid assistantId, IGuidesService guidesService) =>
        {
            try
            {
                var assistant = await guidesService.GetAssistantAsync(teamId, assistantId);
                return assistant == null ? Results.NotFound() : Results.Ok(assistant);
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamAssistant")
          .Produces<AssistantDetailsDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/", async (Guid teamId, CreateAssistantDto dto, IGuidesService guidesService) =>
        {
            try
            {
                var assistant = await guidesService.CreateAssistantAsync(teamId, dto);
                return Results.Created($"/api/teams/{teamId}/assistants/{assistant.Id}", assistant);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("CreateTeamAssistant")
          .WithMetadata(new RequestSizeLimitAttribute(long.MaxValue))
          .Produces<AssistantDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapPut("/{assistantId}", async (Guid teamId, Guid assistantId, UpdateAssistantDto dto, IGuidesService guidesService) =>
        {
            try
            {
                var assistant = await guidesService.UpdateAssistantAsync(teamId, assistantId, dto);
                return Results.Ok(assistant);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("UpdateTeamAssistant")
          .WithMetadata(new RequestSizeLimitAttribute(long.MaxValue))
          .Produces<AssistantDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{assistantId}", async (Guid teamId, Guid assistantId, IGuidesService guidesService) =>
        {
            try
            {
                var result = await guidesService.DeleteAssistantAsync(teamId, assistantId);
                return result ? Results.NoContent() : Results.NotFound();
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("DeleteTeamAssistant")
          .Produces(StatusCodes.Status204NoContent)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{assistantId}/duplicate", async (Guid teamId, Guid assistantId, IGuidesService guidesService) =>
        {
            try
            {
                var assistant = await guidesService.DuplicateAssistantAsync(teamId, assistantId);
                return Results.Created($"/api/teams/{teamId}/assistants/{assistant.Id}", assistant);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("DuplicateTeamAssistant")
          .Produces<AssistantDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/{assistantId}/copy-to-team", async (Guid teamId, Guid assistantId, IGuidesService guidesService) =>
        {
            try
            {
                var assistant = await guidesService.CopyGlobalAssistantToTeamAsync(teamId, assistantId);
                return Results.Created($"/api/teams/{teamId}/assistants/{assistant.Id}", assistant);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("already exists in this scope"))
            { return Results.Conflict(new { error = ex.Message }); }
        }).WithName("CopyGlobalAssistantToTeam")
          .Produces<AssistantDto>(StatusCodes.Status201Created)
          .Produces(StatusCodes.Status404NotFound)
          .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{assistantId}/environment", async (Guid teamId, Guid assistantId, Guid? projectId, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.GetAssistantEnvironmentAsync(teamId, assistantId, projectId));
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamAssistantEnvironment")
          .Produces<IReadOnlyList<EnvironmentVariableDto>>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/{assistantId}/environment", async (Guid teamId, Guid assistantId, Guid? projectId, IReadOnlyCollection<EnvironmentVariableDto> variables, IGuidesService guidesService) =>
        {
            try
            {
                await guidesService.SaveAssistantEnvironmentAsync(teamId, assistantId, projectId, variables);
                return Results.NoContent();
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("SaveTeamAssistantEnvironment")
          .Produces(StatusCodes.Status204NoContent)
          .Produces(StatusCodes.Status400BadRequest)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{assistantId}/avatar", async (Guid teamId, Guid assistantId, IGuidesService guidesService, HttpContext context) =>
        {
            try
            {
                var avatarBytes = await guidesService.GetAssistantAvatarBytesAsync(teamId, assistantId);
                if (avatarBytes == null) return Results.NotFound();
                context.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.File(avatarBytes, "image/png");
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamAssistantAvatar")
          .Produces(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{assistantId}/export", async (Guid teamId, Guid assistantId, IGuideExportImportService exportImportService) =>
        {
            try
            {
                var zipBytes = await exportImportService.ExportAssistantAsync(teamId, assistantId);
                return Results.File(zipBytes, "application/zip", $"assistant-{assistantId}-{DateTime.UtcNow:yyyyMMddHHmmss}.zip");
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("ExportTeamAssistant")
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
                var result = await exportImportService.ImportAssistantAsync(teamId, stream);
                return Results.Ok(result);
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("ImportTeamAssistant")
          .Produces<ImportGuideResultDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound)
          .DisableAntiforgery();

        // Team-scoped OpenAPI operations (same shape as the global group).
        var operationsGroup = app.MapGroup("/api/teams/{teamId}/operations")
            .WithTags("Team OpenAPI Operations")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        operationsGroup.MapGet("/{operationId}", async (Guid teamId, Guid operationId, IGuidesService guidesService) =>
        {
            try
            {
                var operation = await guidesService.GetOperationAsync(teamId, operationId);
                return operation == null ? Results.NotFound() : Results.Ok(operation);
            }
            catch (NotFoundException) { return Results.NotFound(); }
        }).WithName("GetTeamOperation")
          .Produces<OpenApiOperationDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        operationsGroup.MapPut("/{operationId}", async (Guid teamId, Guid operationId, UpdateOperationDto dto, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.UpdateOperationAsync(teamId, operationId, dto));
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("UpdateTeamOperation")
          .Produces<OpenApiOperationDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);

        operationsGroup.MapPost("/preview", async (Guid teamId, PreviewToolDefinitionDto dto, IGuidesService guidesService) =>
        {
            try
            {
                return Results.Ok(await guidesService.PreviewToolDefinitionAsync(teamId, dto));
            }
            catch (NotFoundException) { return Results.NotFound(); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        }).WithName("PreviewTeamToolDefinition")
          .Produces<ToolDefinitionPreviewResultDto>(StatusCodes.Status200OK)
          .Produces(StatusCodes.Status404NotFound);
    }
}
