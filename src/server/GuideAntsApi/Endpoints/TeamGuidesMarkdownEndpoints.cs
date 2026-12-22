using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GuideAntsApi.DataModel;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Team;
using IMarkdownExtractionService = GuideAntsApi.Services.Components.MarkdownExtractionService;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Team-scoped markdown shadow routes for team-owned assistants. Mirrors
/// GuidesMarkdownEndpoints but requires team ownership: the assistant row
/// must belong to the team in the route, otherwise 404.
/// </summary>
public static class TeamGuidesMarkdownEndpoints
{
    public static void MapTeamGuidesMarkdownEndpoints(this IEndpointRouteBuilder app)
    {
        var fileGroup = app.MapGroup("/api/teams/{teamId}/assistants/{assistantId}/files/{fileId}")
            .WithTags("Team Guides")
            .RequireAuthorization("RequireApprovedUser");

        fileGroup.MapGet("/download", async (
            Guid teamId, Guid assistantId, Guid fileId,
            [FromServices] ApplicationDbContext dbContext) =>
        {
            var inScope = await dbContext.Assistants
                .AsNoTracking()
                .AnyAsync(a => a.Id == assistantId && a.OwnerTeamId == teamId);
            if (!inScope) return Results.NotFound(new { message = "File not found" });

            var file = await dbContext.AssistantFiles
                .Include(f => f.Assistant)
                .Where(f => f.Id == fileId && f.AssistantId == assistantId)
                .FirstOrDefaultAsync();
            if (file == null || file.ContentBytes == null)
            {
                return Results.NotFound(new { message = "File not found" });
            }

            return Results.File(file.ContentBytes, file.ContentType ?? "application/octet-stream", file.RelativePath);
        }).WithName("DownloadTeamAssistantFile")
          .Produces(200)
          .Produces(404);

        var group = app.MapGroup("/api/teams/{teamId}/assistants/{assistantId}/files/{fileId}/markdown")
            .WithTags("Team Guides")
            .RequireAuthorization("RequireApprovedUser");

        group.MapGet("", async (
            Guid teamId, Guid assistantId, Guid fileId,
            [FromServices] ApplicationDbContext dbContext,
            [FromServices] IMarkdownExtractionService markdownService) =>
        {
            var inScope = await dbContext.Assistants
                .AsNoTracking()
                .AnyAsync(a => a.Id == assistantId && a.OwnerTeamId == teamId);
            if (!inScope) return Results.NotFound(new { message = "Markdown shadow not found" });

            var shadow = await markdownService.GetAssistantFileMarkdownShadowAsync(fileId);
            if (shadow == null)
            {
                return Results.NotFound(new { message = "Markdown shadow not found" });
            }

            return Results.Ok(new AssistantFileMarkdownShadowDto(
                shadow.Id,
                shadow.OriginalAssistantFileId,
                shadow.ContentHash,
                shadow.FileSize,
                shadow.Status,
                shadow.ErrorMessage,
                shadow.Created,
                shadow.ProcessedAt,
                shadow.IsIndexed));
        }).WithName("GetTeamAssistantFileMarkdownShadow")
          .Produces<AssistantFileMarkdownShadowDto>()
          .Produces(404);

        group.MapGet("/content", async (
            Guid teamId, Guid assistantId, Guid fileId,
            [FromServices] ApplicationDbContext dbContext,
            [FromServices] IMarkdownExtractionService markdownService) =>
        {
            var inScope = await dbContext.Assistants
                .AsNoTracking()
                .AnyAsync(a => a.Id == assistantId && a.OwnerTeamId == teamId);
            if (!inScope) return Results.NotFound(new { message = "Markdown content not found" });

            var result = await markdownService.GetAssistantFileMarkdownContentAsync(fileId);
            if (result == null)
            {
                return Results.NotFound(new { message = "Markdown content not available" });
            }

            var (stream, contentType, fileName) = result.Value;
            if (stream == null)
            {
                return Results.NotFound(new { message = "Markdown content stream not available" });
            }

            return Results.File(stream, contentType, fileName);
        }).WithName("GetTeamAssistantFileMarkdownContent")
          .Produces(200)
          .Produces(404);
    }
}
