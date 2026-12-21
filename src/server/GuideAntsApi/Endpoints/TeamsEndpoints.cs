using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Team;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Read surface for non-admins under <c>/api/teams</c>. <c>GET /api/teams/me</c>
/// returns only the caller's teams; <c>GET /api/teams/{teamId}</c> is
/// member-only and returns 404 for non-members (existence is not leaked),
/// consistent with the project-access convention.
/// </summary>
public static class TeamsEndpoints
{
    public static void MapTeamsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/teams")
            .WithTags("Teams")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/me", async (
            [FromServices] IAdminTeamService adminTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var teams = await adminTeamService.GetMyTeamsAsync(currentUser.UserId, cancellationToken).ConfigureAwait(false);
            return Results.Ok(teams);
        })
        .WithName("GetMyTeams")
        .Produces<IReadOnlyList<TeamReadDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

        group.MapGet("/{teamId:guid}", async (
            Guid teamId,
            [FromServices] IAdminTeamService adminTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var result = await adminTeamService.GetTeamForMemberAsync(currentUser.UserId, teamId, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return Results.NotFound(new { message = result.Failure!.Message });
            }

            return Results.Ok(result.Value);
        })
        .WithName("GetTeamById")
        .Produces<TeamSharingDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);
    }
}
