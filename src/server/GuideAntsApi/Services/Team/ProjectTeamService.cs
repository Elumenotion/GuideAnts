using System.Data;
using GuideAntsApi.Database;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Team;

/// <summary>
/// Guard/result pattern for the project-membership API, mirroring
/// <see cref="AdminTeamOperationResult{T}"/>: failures are values, not
/// exceptions, and map to 404 / 400 / 409 at the endpoint layer. An
/// unauthorized caller (not project Owner, not team Owner, not a
/// self-serve global Admin) gets NotFound so no access information leaks.
/// </summary>
public enum ProjectTeamOperationError
{
    NotFound = 0,
    InvalidInput = 1,
    Guarded = 2,
    InvalidState = 3
}

public sealed record ProjectTeamOperationFailure(ProjectTeamOperationError Error, string Message);

public sealed record ProjectTeamOperationResult<T>(T? Value, ProjectTeamOperationFailure? Failure)
{
    public bool IsSuccess => Failure is null;

    public static ProjectTeamOperationResult<T> Success(T value) => new(value, null);

    public static ProjectTeamOperationResult<T> Fail(ProjectTeamOperationError error, string message) =>
        new(default, new ProjectTeamOperationFailure(error, message));
}

public sealed record ProjectMemberDto(
    Guid UserId,
    string Name,
    string Email,
    Role GlobalRole,
    bool IsActive,
    ProjectRole ProjectRole,
    Guid? AssignedByUserId);

public sealed record ProjectMemberDetailDto(
    Guid ProjectId,
    string Title,
    Guid? TeamId,
    string? TeamName,
    IReadOnlyList<ProjectMemberDto> Members);

public interface IProjectTeamService
{
    Task<ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>> ListMembersAsync(
        Guid callerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    /// <summary>Team members not yet on the project. Only team members can join.</summary>
    Task<ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>> GetAvailableUsersAsync(
        Guid callerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default);

    Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> AddMemberAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        ProjectRole role,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default);

    Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> ChangeMemberRoleAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        ProjectRole role,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default);

    Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> RemoveMemberAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default);

    Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> ReplaceMembersAsync(
        Guid callerUserId,
        Guid projectId,
        IReadOnlyList<(Guid UserId, ProjectRole Role)> replacements,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default);
}

public sealed class ProjectTeamService : IProjectTeamService
{
    internal const string ProjectTeamMutationLockResource = "GuideAnts.Auth.ProjectTeam";
    internal static readonly TimeSpan ProjectTeamMutationLockTimeout = TimeSpan.FromSeconds(10);

    private readonly ApplicationDbContext _db;

    public ProjectTeamService(ApplicationDbContext db) => _db = db;

    public async Task<ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>> ListMembersAsync(
        Guid callerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: false, targetUserId: null, cancellationToken).ConfigureAwait(false);
        if (!gate.IsSuccess)
        {
            return ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>.Fail(gate.Failure!.Error, gate.Failure.Message);
        }

        var members = await LoadMembersAsync(projectId, cancellationToken).ConfigureAwait(false);
        return ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>.Success(members);
    }

    public async Task<ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>> GetAvailableUsersAsync(
        Guid callerUserId,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: false, targetUserId: null, cancellationToken).ConfigureAwait(false);
        if (!gate.IsSuccess)
        {
            return ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>.Fail(gate.Failure!.Error, gate.Failure.Message);
        }

        var project = gate.Value!.Project;
        if (project.TeamId is null)
        {
            return ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>.Success(Array.Empty<ProjectMemberDto>());
        }

        var projectMemberIds = await _db.ProjectUserRoles
            .AsNoTracking()
            .Where(role => role.ProjectId == projectId)
            .Select(role => role.UserId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var available = await _db.TeamMemberships
            .AsNoTracking()
            .Where(membership => membership.TeamId == project.TeamId.Value && !projectMemberIds.Contains(membership.UserId))
            .Select(membership => new
            {
                membership.UserId,
                Name = membership.User.Name,
                Email = membership.User.Email,
                GlobalRole = membership.User.UserRoles.Select(userRole => userRole.Role).FirstOrDefault(),
                ApprovedAt = membership.User.ApprovedAt
            })
            .OrderBy(candidate => candidate.Name)
            .ThenBy(candidate => candidate.Email)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ProjectTeamOperationResult<IReadOnlyList<ProjectMemberDto>>.Success(
            available.Select(candidate => new ProjectMemberDto(
                candidate.UserId,
                candidate.Name,
                candidate.Email,
                candidate.GlobalRole,
                IsActive(candidate.GlobalRole, candidate.ApprovedAt),
                ProjectRole.Reader,
                null)).ToList());
    }

    public Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> AddMemberAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        ProjectRole role,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: callerIsGlobalAdmin, targetUserId, cancellationToken).ConfigureAwait(false);
            if (!gate.IsSuccess)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(gate.Failure!.Error, gate.Failure.Message);
            }

            if (!IsValidProjectRole(role))
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.InvalidInput,
                    "Project role must be one of: Owner, Contributor, Reader.");
            }

            var existing = await _db.ProjectUserRoles
                .SingleOrDefaultAsync(candidate => candidate.ProjectId == projectId && candidate.UserId == targetUserId, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.InvalidState,
                    "User is already a member of this project.");
            }

            if (!gate.Value!.IsSelfServe)
            {
                var teamGate = await RequireTeamMembershipAsync(gate.Value.Project, targetUserId, cancellationToken).ConfigureAwait(false);
                if (!teamGate.IsSuccess)
                {
                    return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(teamGate.Failure!.Error, teamGate.Failure.Message);
                }
            }

            _db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = projectId,
                UserId = targetUserId,
                Role = role,
                Created = DateTime.UtcNow,
                AssignedByUserId = callerUserId
            });
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProjectTeamOperationResult<ProjectMemberDetailDto>.Success(
                (await LoadDetailAsync(projectId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Project detail could not be loaded after mutation."));
        }, cancellationToken);

    public Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> ChangeMemberRoleAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        ProjectRole role,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: callerIsGlobalAdmin, targetUserId, cancellationToken).ConfigureAwait(false);
            if (!gate.IsSuccess)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(gate.Failure!.Error, gate.Failure.Message);
            }

            if (!IsValidProjectRole(role))
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.InvalidInput,
                    "Project role must be one of: Owner, Contributor, Reader.");
            }

            var row = await _db.ProjectUserRoles
                .SingleOrDefaultAsync(candidate => candidate.ProjectId == projectId && candidate.UserId == targetUserId, cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.NotFound, "Project membership not found.");
            }

            if (row.Role == ProjectRole.Owner && role != ProjectRole.Owner)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.Guarded,
                    "The project Owner cannot be demoted.");
            }

            row.Role = role;
            row.AssignedByUserId = callerUserId;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProjectTeamOperationResult<ProjectMemberDetailDto>.Success(
                (await LoadDetailAsync(projectId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Project detail could not be loaded after mutation."));
        }, cancellationToken);

    public Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> RemoveMemberAsync(
        Guid callerUserId,
        Guid projectId,
        Guid targetUserId,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: callerIsGlobalAdmin, targetUserId, cancellationToken).ConfigureAwait(false);
            if (!gate.IsSuccess)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(gate.Failure!.Error, gate.Failure.Message);
            }

            var row = await _db.ProjectUserRoles
                .SingleOrDefaultAsync(candidate => candidate.ProjectId == projectId && candidate.UserId == targetUserId, cancellationToken)
                .ConfigureAwait(false);
            if (row is null)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.NotFound, "Project membership not found.");
            }

            if (row.Role == ProjectRole.Owner)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.Guarded,
                    "The project Owner cannot be removed.");
            }

            _db.ProjectUserRoles.Remove(row);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProjectTeamOperationResult<ProjectMemberDetailDto>.Success(
                (await LoadDetailAsync(projectId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Project detail could not be loaded after mutation."));
        }, cancellationToken);

    public Task<ProjectTeamOperationResult<ProjectMemberDetailDto>> ReplaceMembersAsync(
        Guid callerUserId,
        Guid projectId,
        IReadOnlyList<(Guid UserId, ProjectRole Role)> replacements,
        bool callerIsGlobalAdmin,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var gate = await AuthorizeStaffingAsync(callerUserId, projectId, isSelfServe: callerIsGlobalAdmin, targetUserId: null, cancellationToken).ConfigureAwait(false);
            if (!gate.IsSuccess)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(gate.Failure!.Error, gate.Failure.Message);
            }

            if (replacements.Any(entry => !IsValidProjectRole(entry.Role)))
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.InvalidInput,
                    "Project role must be one of: Owner, Contributor, Reader.");
            }

            if (replacements.Select(entry => entry.UserId).Distinct().Count() != replacements.Count)
            {
                return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                    ProjectTeamOperationError.InvalidInput,
                    "Replacement set contains a duplicate user.");
            }

            var currentRows = await _db.ProjectUserRoles
                .Where(candidate => candidate.ProjectId == projectId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var currentOwner = currentRows.SingleOrDefault(row => row.Role == ProjectRole.Owner);
            if (currentOwner is not null)
            {
                var ownerKept = replacements.Any(entry => entry.UserId == currentOwner.UserId && entry.Role == ProjectRole.Owner);
                if (!ownerKept)
                {
                    return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(
                        ProjectTeamOperationError.Guarded,
                        "The project Owner cannot be demoted or removed.");
                }
            }

            if (!gate.Value!.IsSelfServe)
            {
                foreach (var entry in replacements)
                {
                    var teamGate = await RequireTeamMembershipAsync(gate.Value.Project, entry.UserId, cancellationToken).ConfigureAwait(false);
                    if (!teamGate.IsSuccess)
                    {
                        return ProjectTeamOperationResult<ProjectMemberDetailDto>.Fail(teamGate.Failure!.Error, teamGate.Failure.Message);
                    }
                }
            }

            var nowUtc = DateTime.UtcNow;
            var currentByUser = currentRows.ToDictionary(row => row.UserId);
            var replacementByUser = replacements.ToDictionary(entry => entry.UserId);

            foreach (var row in currentRows)
            {
                if (!replacementByUser.TryGetValue(row.UserId, out var entry))
                {
                    _db.ProjectUserRoles.Remove(row);
                }
                else if (row.Role != entry.Role)
                {
                    row.Role = entry.Role;
                    row.AssignedByUserId = callerUserId;
                }
            }

            foreach (var entry in replacements)
            {
                if (!currentByUser.ContainsKey(entry.UserId))
                {
                    _db.ProjectUserRoles.Add(new ProjectUserRole
                    {
                        ProjectId = projectId,
                        UserId = entry.UserId,
                        Role = entry.Role,
                        Created = nowUtc,
                        AssignedByUserId = callerUserId
                    });
                }
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return ProjectTeamOperationResult<ProjectMemberDetailDto>.Success(
                (await LoadDetailAsync(projectId, cancellationToken).ConfigureAwait(false))
                ?? throw new InvalidOperationException("Project detail could not be loaded after mutation."));
        }, cancellationToken);

    private sealed record StaffingGate(Project Project, bool IsSelfServe);

    /// <summary>
    /// The caller must be the project Owner or the team Owner of the
    /// project's team. A global Admin may act only as self-serve, and only
    /// when the target is themselves. Everything else is NotFound (404).
    /// </summary>
    private async Task<ProjectTeamOperationResult<StaffingGate>> AuthorizeStaffingAsync(
        Guid callerUserId,
        Guid projectId,
        bool isSelfServe,
        Guid? targetUserId,
        CancellationToken cancellationToken)
    {
        var project = await _db.Projects
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == projectId && !candidate.Deleted, cancellationToken)
            .ConfigureAwait(false);
        if (project is null)
        {
            return ProjectTeamOperationResult<StaffingGate>.Fail(ProjectTeamOperationError.NotFound, "Project not found.");
        }

        if (isSelfServe)
        {
            if (targetUserId is null || targetUserId.Value != callerUserId)
            {
                return ProjectTeamOperationResult<StaffingGate>.Fail(ProjectTeamOperationError.NotFound, "Project not found.");
            }

            return ProjectTeamOperationResult<StaffingGate>.Success(new StaffingGate(project, IsSelfServe: true));
        }

        var callerRole = await _db.ProjectUserRoles
            .AsNoTracking()
            .Where(candidate => candidate.ProjectId == projectId && candidate.UserId == callerUserId)
            .Select(candidate => (ProjectRole?)candidate.Role)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (callerRole == ProjectRole.Owner)
        {
            return ProjectTeamOperationResult<StaffingGate>.Success(new StaffingGate(project, IsSelfServe: false));
        }

        if (project.TeamId.HasValue)
        {
            var teamRole = await _db.TeamMemberships
                .AsNoTracking()
                .Where(candidate => candidate.TeamId == project.TeamId.Value && candidate.UserId == callerUserId)
                .Select(candidate => (TeamRole?)candidate.Role)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (teamRole == TeamRole.Owner)
            {
                return ProjectTeamOperationResult<StaffingGate>.Success(new StaffingGate(project, IsSelfServe: false));
            }
        }

        return ProjectTeamOperationResult<StaffingGate>.Fail(ProjectTeamOperationError.NotFound, "Project not found.");
    }

    private async Task<ProjectTeamOperationResult<bool>> RequireTeamMembershipAsync(
        Project project,
        Guid targetUserId,
        CancellationToken cancellationToken)
    {
        if (project.TeamId is null)
        {
            return ProjectTeamOperationResult<bool>.Fail(
                ProjectTeamOperationError.InvalidState,
                "Only team members can be added to a project; this project has no team.");
        }

        var isMember = await _db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(candidate => candidate.TeamId == project.TeamId.Value && candidate.UserId == targetUserId, cancellationToken)
            .ConfigureAwait(false);
        if (!isMember)
        {
            return ProjectTeamOperationResult<bool>.Fail(
                ProjectTeamOperationError.Guarded,
                "Only team members can be added to a project.");
        }

        return ProjectTeamOperationResult<bool>.Success(true);
    }

    private async Task<List<ProjectMemberDto>> LoadMembersAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var rows = await _db.ProjectUserRoles
            .AsNoTracking()
            .Where(role => role.ProjectId == projectId)
            .Select(role => new
            {
                role.UserId,
                role.Role,
                role.AssignedByUserId,
                Name = role.User.Name,
                Email = role.User.Email,
                GlobalRole = role.User.UserRoles.Select(userRole => userRole.Role).FirstOrDefault(),
                ApprovedAt = role.User.ApprovedAt
            })
            .OrderBy(candidate => candidate.Name)
            .ThenBy(candidate => candidate.Email)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(row => new ProjectMemberDto(
            row.UserId,
            row.Name,
            row.Email,
            row.GlobalRole,
            IsActive(row.GlobalRole, row.ApprovedAt),
            row.Role,
            row.AssignedByUserId)).ToList();
    }

    private async Task<ProjectMemberDetailDto?> LoadDetailAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await _db.Projects
            .AsNoTracking()
            .Where(candidate => candidate.Id == projectId)
            .Select(candidate => new { candidate.Id, candidate.Title, candidate.TeamId })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (project is null)
        {
            return null;
        }

        string? teamName = null;
        if (project.TeamId.HasValue)
        {
            teamName = await _db.Teams
                .AsNoTracking()
                .Where(team => team.Id == project.TeamId.Value)
                .Select(team => team.Name)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        return new ProjectMemberDetailDto(
            project.Id,
            project.Title,
            project.TeamId,
            teamName,
            await LoadMembersAsync(projectId, cancellationToken).ConfigureAwait(false));
    }

    private async Task<ProjectTeamOperationResult<T>> ExecuteMutationAsync<T>(
        Func<DateTime, Task<ProjectTeamOperationResult<T>>> mutation,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational())
        {
            // InMemory (unit tests): no transactions or advisory locks exist.
            return await mutation(DateTime.UtcNow).ConfigureAwait(false);
        }

        var executionStrategy = _db.Database.CreateExecutionStrategy();
        return await executionStrategy.ExecuteAsync(async () =>
        {
            try
            {
                await using var transaction = await _db.Database
                    .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
                    .ConfigureAwait(false);

                await DatabaseAppLock.AcquireTransactionLockAsync(
                        _db.Database, ProjectTeamMutationLockResource, ProjectTeamMutationLockTimeout, cancellationToken)
                    .ConfigureAwait(false);

                var result = await mutation(DateTime.UtcNow).ConfigureAwait(false);
                if (!result.IsSuccess)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return result;
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (Exception) when (_db.Database.IsNpgsql())
            {
                // Postgres only: retry transient Npgsql errors after clearing the tracker,
                // mirroring AdminTeamService.ExecuteMutationAsync.
                _db.ChangeTracker.Clear();
                throw;
            }
        }).ConfigureAwait(false);
    }

    private static bool IsValidProjectRole(ProjectRole role) =>
        role is ProjectRole.Owner or ProjectRole.Contributor or ProjectRole.Reader;

    private static bool IsActive(Role role, DateTime? approvedAt) =>
        role != Role.Pending && approvedAt != null;
}
