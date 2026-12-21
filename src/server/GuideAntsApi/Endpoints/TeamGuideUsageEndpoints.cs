using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Guides;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Team-scoped guide/assistant usage (FR-11/§4.8), mirroring the global
/// usage groups. Access is enforced by the service: team Owner only, 404
/// otherwise (existence is not leaked). All-projects aggregation for the
/// team-owned guide.
/// </summary>
public static class TeamGuideUsageEndpoints
{
    public static void MapTeamGuideUsageEndpoints(this WebApplication app)
    {
        var guideGroup = app.MapGroup("/api/teams/{teamId}/guides/{guideId}/usage")
            .WithTags("Team Guide Usage")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        guideGroup.MapGet("/summary", async (
            Guid teamId, Guid guideId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var summary = await usageService.GetTeamGuideUsageSummaryAsync(teamId, guideId, from, to);
            return summary == null ? Results.NotFound() : Results.Ok(summary);
        })
        .WithName("TeamGetGuideUsageSummary")
        .Produces<GuideUsageSummaryDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        guideGroup.MapGet("/charts", async (
            Guid teamId, Guid guideId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var buckets = await usageService.GetTeamGuideUsageDailyBucketsAsync(teamId, guideId, from, to);
            return buckets == null ? Results.NotFound() : Results.Ok(buckets);
        })
        .WithName("TeamGetGuideUsageCharts")
        .Produces<List<DailyUsageBucketDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        guideGroup.MapGet("/crew", async (
            Guid teamId, Guid guideId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var crew = await usageService.GetTeamGuideUsageCrewAsync(teamId, guideId, from, to);
            return crew == null ? Results.NotFound() : Results.Ok(crew);
        })
        .WithName("TeamGetGuideUsageCrew")
        .Produces<GuideUsageCrewDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        guideGroup.MapGet("/conversations", async (
            Guid teamId, Guid guideId, DateTime from, DateTime to,
            int? page, int? pageSize,
            IGuideUsageService usageService) =>
        {
            var conversations = await usageService.GetTeamGuideUsageConversationsAsync(
                teamId, guideId, from, to, page ?? 1, pageSize ?? 100);
            return conversations == null ? Results.NotFound() : Results.Ok(conversations);
        })
        .WithName("TeamGetGuideUsageConversations")
        .Produces<GuideUsageConversationsPageDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        guideGroup.MapGet("/api", async (
            Guid teamId, Guid guideId, DateTime from, DateTime to, string? source,
            IGuideUsageService usageService) =>
        {
            var report = await usageService.GetTeamGuideUsageApiReportAsync(teamId, guideId, from, to, source);
            return report == null ? Results.NotFound() : Results.Ok(report);
        })
        .WithName("TeamGetGuideApiUsage")
        .Produces<GuideApiUsageReportDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        var assistantGroup = app.MapGroup("/api/teams/{teamId}/assistants/{assistantId}/usage")
            .WithTags("Team Assistant Usage")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        assistantGroup.MapGet("/summary", async (
            Guid teamId, Guid assistantId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var summary = await usageService.GetTeamGuideUsageSummaryAsync(teamId, assistantId, from, to);
            return summary == null ? Results.NotFound() : Results.Ok(summary);
        })
        .WithName("TeamGetAssistantUsageSummary")
        .Produces<GuideUsageSummaryDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        assistantGroup.MapGet("/charts", async (
            Guid teamId, Guid assistantId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var buckets = await usageService.GetTeamGuideUsageDailyBucketsAsync(teamId, assistantId, from, to);
            return buckets == null ? Results.NotFound() : Results.Ok(buckets);
        })
        .WithName("TeamGetAssistantUsageCharts")
        .Produces<List<DailyUsageBucketDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        assistantGroup.MapGet("/crew", async (
            Guid teamId, Guid assistantId, DateTime from, DateTime to,
            IGuideUsageService usageService) =>
        {
            var crew = await usageService.GetTeamGuideUsageCrewAsync(teamId, assistantId, from, to);
            return crew == null ? Results.NotFound() : Results.Ok(crew);
        })
        .WithName("TeamGetAssistantUsageCrew")
        .Produces<GuideUsageCrewDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        assistantGroup.MapGet("/conversations", async (
            Guid teamId, Guid assistantId, DateTime from, DateTime to,
            int? page, int? pageSize,
            IGuideUsageService usageService) =>
        {
            var conversations = await usageService.GetTeamGuideUsageConversationsAsync(
                teamId, assistantId, from, to, page ?? 1, pageSize ?? 100);
            return conversations == null ? Results.NotFound() : Results.Ok(conversations);
        })
        .WithName("TeamGetAssistantUsageConversations")
        .Produces<GuideUsageConversationsPageDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        assistantGroup.MapGet("/api", async (
            Guid teamId, Guid assistantId, DateTime from, DateTime to, string? source,
            IGuideUsageService usageService) =>
        {
            var report = await usageService.GetTeamGuideUsageApiReportAsync(teamId, assistantId, from, to, source);
            return report == null ? Results.NotFound() : Results.Ok(report);
        })
        .WithName("TeamGetAssistantApiUsage")
        .Produces<GuideApiUsageReportDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);
    }
}
