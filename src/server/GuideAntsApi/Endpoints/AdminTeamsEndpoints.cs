using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Team;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Global-admin team administration under <c>/api/admin/teams</c>. The whole group
/// is <c>RequireAdmin</c>: a team Owner or plain approved user gets 403 from the
/// policy gate before any handler runs. There is no team-level delete or
/// management route anywhere else (D2).
/// </summary>
public static class AdminTeamsEndpoints
{
    public static void MapAdminTeamsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin/teams")
            .WithTags("AdminTeams")
            .RequireAuthorization("RequireAdmin")
            .WithOpenApi();

        group.MapGet("/", async (
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            var teams = await adminTeamService.ListTeamsAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(teams);
        })
        .WithName("ListAdminTeams")
        .Produces<IReadOnlyList<TeamSummaryDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden);

        group.MapPost("/", async (
            [FromBody] CreateTeamRequest request,
            [FromServices] IAdminTeamService adminTeamService,
            [FromServices] GuideAntsApi.Services.Auth.ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var result = await adminTeamService
                .CreateTeamAsync(request.Name, request.InitialOwnerUserId, currentUser.UserId, cancellationToken)
                .ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Created($"/api/admin/teams/{detail.TeamId}", detail));
        })
        .WithName("CreateAdminTeam")
        .Produces<TeamDetailDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapGet("/{teamId:guid}", async (
            Guid teamId,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            var result = await adminTeamService.GetTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Ok(detail));
        })
        .WithName("GetAdminTeam")
        .Produces<TeamDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPut("/{teamId:guid}", async (
            Guid teamId,
            [FromBody] RenameTeamRequest request,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            var result = await adminTeamService.RenameTeamAsync(teamId, request.Name, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Ok(detail));
        })
        .WithName("RenameAdminTeam")
        .Produces<TeamDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        group.MapDelete("/{teamId:guid}", async (
            Guid teamId,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            var result = await adminTeamService.DeleteTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return MapFailure(result.Failure!);
            }

            return Results.NoContent();
        })
        .WithName("DeleteAdminTeam")
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPost("/{teamId:guid}/members", async (
            Guid teamId,
            [FromBody] AddTeamMemberRequest request,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            if (!TryParseTeamRole(request.Role, out var role))
            {
                return Results.BadRequest(new { message = "Team role must be one of: Owner, Member." });
            }

            var result = await adminTeamService.AddMemberAsync(teamId, request.UserId, role, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Ok(detail));
        })
        .WithName("AddAdminTeamMember")
        .Produces<TeamDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPut("/{teamId:guid}/members/{userId:guid}", async (
            Guid teamId,
            Guid userId,
            [FromBody] ChangeTeamMemberRoleRequest request,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            if (!TryParseTeamRole(request.Role, out var role))
            {
                return Results.BadRequest(new { message = "Team role must be one of: Owner, Member." });
            }

            var result = await adminTeamService.ChangeMemberRoleAsync(teamId, userId, role, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Ok(detail));
        })
        .WithName("ChangeAdminTeamMemberRole")
        .Produces<TeamDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{teamId:guid}/members/{userId:guid}", async (
            Guid teamId,
            Guid userId,
            [FromServices] IAdminTeamService adminTeamService,
            CancellationToken cancellationToken) =>
        {
            var result = await adminTeamService.RemoveMemberAsync(teamId, userId, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, detail => Results.Ok(detail));
        })
        .WithName("RemoveAdminTeamMember")
        .Produces<TeamDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);
    }

    private static bool TryParseTeamRole(string? roleValue, out TeamRole role)
    {
        role = default;
        if (string.IsNullOrWhiteSpace(roleValue))
        {
            return false;
        }

        if (!Enum.TryParse<TeamRole>(roleValue.Trim(), ignoreCase: true, out var parsedRole))
        {
            return false;
        }

        // Only Owner and Member exist; reject numeric spellings that parse to
        // undefined values.
        if (parsedRole is not (TeamRole.Owner or TeamRole.Member))
        {
            return false;
        }

        role = parsedRole;
        return true;
    }

    private static IResult MapOperationResult<T>(AdminTeamOperationResult<T> result, Func<T, IResult> success)
    {
        if (result.IsSuccess && result.Value is not null)
        {
            return success(result.Value);
        }

        if (result.Failure is not null)
        {
            return MapFailure(result.Failure);
        }

        return Results.Problem(title: "Team operation failed.", statusCode: StatusCodes.Status500InternalServerError);
    }

    private static IResult MapFailure(AdminTeamOperationFailure failure) => failure.Error switch
    {
        AdminTeamOperationError.NotFound => Results.NotFound(new { message = failure.Message }),
        AdminTeamOperationError.InvalidInput => Results.BadRequest(new { message = failure.Message }),
        AdminTeamOperationError.InvalidState => Results.Conflict(new { message = failure.Message }),
        AdminTeamOperationError.Guarded => Results.Conflict(new { message = failure.Message }),
        _ => Results.Problem(title: "Team operation failed.", detail: failure.Message, statusCode: StatusCodes.Status500InternalServerError)
    };

    public sealed record CreateTeamRequest(string Name, Guid? InitialOwnerUserId);

    public sealed record RenameTeamRequest(string Name);

    public sealed record AddTeamMemberRequest(Guid UserId, string Role);

    public sealed record ChangeTeamMemberRoleRequest(string Role);
}
