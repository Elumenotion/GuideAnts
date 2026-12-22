using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Team-scoped guide/assistant handlers surface service-level access failures
/// as 404 (existence is not leaked, §5.7.2). The guard lives in
/// GuidesService.EnsureGuideManageAccessAsync; handlers translate its
/// NotFoundException here.
/// </summary>
internal static class TeamGuidesEndpointHelpers
{
    internal static IResult NotFound() => Results.NotFound();
    internal static bool IsAccessFailure(Exception ex) => ex is NotFoundException;
}
