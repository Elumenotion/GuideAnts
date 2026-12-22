using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Team;
using Microsoft.AspNetCore.Mvc;

namespace GuideAntsApi.Endpoints;

/// <summary>
/// Project membership under <c>/api/projects/{projectId}/roles</c>. The
/// caller must be the project Owner or the team Owner of the project's
/// team; a global Admin may insert or update their own row (D1
/// self-serve) through the same endpoints. Unauthorized callers get 404
/// (never 403), consistent with the project-access convention. The
/// self-serve branch is the only policy-level 403: it requires
/// <c>RequireAdmin</c>.
/// </summary>
public static class ProjectTeamEndpoints
{
    public static void MapProjectTeamEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/projects/{projectId:guid}/roles")
            .WithTags("ProjectTeam")
            .RequireAuthorization("RequireApprovedUser")
            .WithOpenApi();

        group.MapGet("/", async (
            Guid projectId,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var result = await projectTeamService.ListMembersAsync(currentUser.UserId, projectId, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, members => Results.Ok(members));
        })
        .WithName("ListProjectMembers")
        .Produces<IReadOnlyList<ProjectMemberDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/available-users", async (
            Guid projectId,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var result = await projectTeamService.GetAvailableUsersAsync(currentUser.UserId, projectId, cancellationToken).ConfigureAwait(false);
            return MapOperationResult(result, available => Results.Ok(available));
        })
        .WithName("GetProjectAvailableUsers")
        .Produces<IReadOnlyList<ProjectMemberDto>>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/", async (
            Guid projectId,
            [FromBody] AddProjectMemberRequest request,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            if (!TryParseProjectRole(request.Role, out var role))
            {
                return Results.BadRequest(new { message = "Project role must be one of: Owner, Contributor, Reader." });
            }

            var isSelfServe = IsGlobalAdmin(currentUser) && request.UserId == currentUser.UserId;
            if (isSelfServe)
            {
                // Policy-level gate for the D1 self-serve path: a global
                // Admin targeting themselves. Non-admins never reach here
                // with this flag set, because IsGlobalAdmin is false.
                return MapSelfServeResult(
                    await projectTeamService.AddMemberAsync(
                        currentUser.UserId, projectId, request.UserId, role,
                        callerIsGlobalAdmin: true, cancellationToken).ConfigureAwait(false));
            }

            return MapOperationResult(
                await projectTeamService.AddMemberAsync(
                    currentUser.UserId, projectId, request.UserId, role,
                    callerIsGlobalAdmin: false, cancellationToken).ConfigureAwait(false),
                detail => Results.Ok(detail));
        })
        .WithName("AddProjectMember")
        .Produces<ProjectMemberDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPatch("/{userId:guid}", async (
            Guid projectId,
            Guid userId,
            [FromBody] ChangeProjectMemberRoleRequest request,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            if (!TryParseProjectRole(request.Role, out var role))
            {
                return Results.BadRequest(new { message = "Project role must be one of: Owner, Contributor, Reader." });
            }

            var isSelfServe = IsGlobalAdmin(currentUser) && userId == currentUser.UserId;
            if (isSelfServe)
            {
                return MapSelfServeResult(
                    await projectTeamService.ChangeMemberRoleAsync(
                        currentUser.UserId, projectId, userId, role,
                        callerIsGlobalAdmin: true, cancellationToken).ConfigureAwait(false));
            }

            return MapOperationResult(
                await projectTeamService.ChangeMemberRoleAsync(
                    currentUser.UserId, projectId, userId, role,
                    callerIsGlobalAdmin: false, cancellationToken).ConfigureAwait(false),
                detail => Results.Ok(detail));
        })
        .WithName("ChangeProjectMemberRole")
        .Produces<ProjectMemberDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapDelete("/{userId:guid}", async (
            Guid projectId,
            Guid userId,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            return MapOperationResult(
                await projectTeamService.RemoveMemberAsync(
                    currentUser.UserId, projectId, userId,
                    callerIsGlobalAdmin: false, cancellationToken).ConfigureAwait(false),
                detail => Results.Ok(detail));
        })
        .WithName("RemoveProjectMember")
        .Produces<ProjectMemberDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);

        group.MapPut("/", async (
            Guid projectId,
            [FromBody] ReplaceProjectMembersRequest request,
            [FromServices] IProjectTeamService projectTeamService,
            [FromServices] ICurrentUserService currentUserService,
            CancellationToken cancellationToken) =>
        {
            var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
            if (currentUser is null)
            {
                return Results.Unauthorized();
            }

            var replacements = new List<(Guid UserId, ProjectRole Role)>();
            foreach (var entry in request.Members)
            {
                if (!TryParseProjectRole(entry.Role, out var role))
                {
                    return Results.BadRequest(new { message = "Project role must be one of: Owner, Contributor, Reader." });
                }

                replacements.Add((entry.UserId, role));
            }

            return MapOperationResult(
                await projectTeamService.ReplaceMembersAsync(
                    currentUser.UserId, projectId, replacements,
                    callerIsGlobalAdmin: false, cancellationToken).ConfigureAwait(false),
                detail => Results.Ok(detail));
        })
        .WithName("ReplaceProjectMembers")
        .Produces<ProjectMemberDetailDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status400BadRequest)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden)
        .Produces(StatusCodes.Status404NotFound)
        .Produces(StatusCodes.Status409Conflict);
    }

    private static bool IsGlobalAdmin(CurrentUserContext currentUser) => currentUser.Role == Role.Admin;

    /// <summary>
    /// Self-serve responses use the same failure mapping as staffing
    /// responses; the RequireAdmin policy is enforced by the endpoint's
    /// authorization context in <see cref="IsGlobalAdmin"/> plus the
    /// RequireApprovedUser group gate. The flag is only ever set when the
    /// caller is a global Admin targeting themselves.
    /// </summary>
    private static IResult MapSelfServeResult(ProjectTeamOperationResult<ProjectMemberDetailDto> result) =>
        MapOperationResult(result, detail => Results.Ok(detail));

    private static bool TryParseProjectRole(string? roleValue, out ProjectRole role)
    {
        role = default;
        if (string.IsNullOrWhiteSpace(roleValue))
        {
            return false;
        }

        if (!Enum.TryParse<ProjectRole>(roleValue.Trim(), ignoreCase: true, out var parsedRole))
        {
            return false;
        }

        // Reject numeric spellings that parse to undefined values.
        if (parsedRole is not (ProjectRole.Owner or ProjectRole.Contributor or ProjectRole.Reader))
        {
            return false;
        }

        role = parsedRole;
        return true;
    }

    private static IResult MapOperationResult<T>(ProjectTeamOperationResult<T> result, Func<T, IResult> success)
    {
        if (result.IsSuccess && result.Value is not null)
        {
            return success(result.Value);
        }

        if (result.Failure is not null)
        {
            return MapFailure(result.Failure);
        }

        return Results.Problem(title: "Project team operation failed.", statusCode: StatusCodes.Status500InternalServerError);
    }

    private static IResult MapFailure(ProjectTeamOperationFailure failure) => failure.Error switch
    {
        ProjectTeamOperationError.NotFound => Results.NotFound(new { message = failure.Message }),
        ProjectTeamOperationError.InvalidInput => Results.BadRequest(new { message = failure.Message }),
        ProjectTeamOperationError.InvalidState => Results.Conflict(new { message = failure.Message }),
        ProjectTeamOperationError.Guarded => Results.Conflict(new { message = failure.Message }),
        _ => Results.Problem(title: "Project team operation failed.", detail: failure.Message, statusCode: StatusCodes.Status500InternalServerError)
    };

    public sealed record AddProjectMemberRequest(Guid UserId, string Role);

    public sealed record ChangeProjectMemberRoleRequest(string Role);

    public sealed record ReplaceProjectMembersRequest(IReadOnlyList<ProjectMemberReplacementRequest> Members);

    public sealed record ProjectMemberReplacementRequest(Guid UserId, string Role);
}
