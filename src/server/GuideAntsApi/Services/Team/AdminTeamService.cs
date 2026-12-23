using System.Data;
using GuideAntsApi.Database;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Core;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Team;

/// <summary>
/// Guard/result pattern for the admin teams API, mirroring
/// <see cref="GuideAntsApi.Services.Auth.AdminUserOperationResult{T}"/>: failures are
/// values, not exceptions, and map to 404 / 400 / 409 at the endpoint layer.
/// </summary>
public enum AdminTeamOperationError
{
    NotFound = 0,
    InvalidInput = 1,
    Guarded = 2,
    InvalidState = 3
}

public sealed record AdminTeamOperationFailure(AdminTeamOperationError Error, string Message);

public sealed record AdminTeamOperationResult<T>(T? Value, AdminTeamOperationFailure? Failure)
{
    public bool IsSuccess => Failure is null;

    public static AdminTeamOperationResult<T> Success(T value) => new(value, null);

    public static AdminTeamOperationResult<T> Fail(AdminTeamOperationError error, string message) =>
        new(default, new AdminTeamOperationFailure(error, message));
}

public sealed record TeamSummaryDto(
    Guid TeamId,
    string Name,
    int MemberCount,
    int ProjectCount,
    Guid? CreatedByUserId,
    DateTime Created);

public sealed record TeamMemberSummaryDto(
    Guid UserId,
    string Name,
    string Email,
    Role GlobalRole,
    bool IsActive,
    TeamRole TeamRole,
    IReadOnlyDictionary<Guid, ProjectRole> ProjectRoles);

public sealed record TeamDetailDto(
    Guid TeamId,
    string Name,
    Guid? CreatedByUserId,
    DateTime Created,
    int ProjectCount,
    IReadOnlyList<TeamMemberSummaryDto> Members,
    IReadOnlyList<ProjectSummaryDto> Projects);

public sealed record ProjectSummaryDto(
    Guid ProjectId,
    string Title,
    bool Deleted);

/// <summary>
/// Read model for the non-admin team read surface (<c>GET /api/teams/me</c> and
/// member-only <c>GET /api/teams/{teamId}</c>). The caller's own team role is
/// carried so the client can render without a second round trip.
/// </summary>
public sealed record TeamReadDto(
    Guid TeamId,
    string Name,
    TeamRole? TeamRole,
    int MemberCount,
    int ProjectCount);

/// <summary>
/// Member-facing team detail for <c>GET /api/teams/{teamId}</c>. Carries the
/// caller's own team role plus the full member and project lists so the
/// non-admin sharing view renders without admin-only data. Built from the
/// same loads as the admin detail, minus admin-only fields.
/// </summary>
public sealed record TeamSharingDto(
    Guid TeamId,
    string Name,
    TeamRole? TeamRole,
    IReadOnlyList<TeamMemberSummaryDto> Members,
    IReadOnlyList<ProjectSummaryDto> Projects);

public interface IAdminTeamService
{
    Task<IReadOnlyList<TeamSummaryDto>> ListTeamsAsync(CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> CreateTeamAsync(
        string name,
        Guid? initialOwnerUserId,
        Guid actingAdminUserId,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> GetTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> RenameTeamAsync(
        Guid teamId,
        string name,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<bool>> DeleteTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> AddMemberAsync(
        Guid teamId,
        Guid userId,
        TeamRole role,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> ChangeMemberRoleAsync(
        Guid teamId,
        Guid userId,
        TeamRole role,
        CancellationToken cancellationToken = default);

    Task<AdminTeamOperationResult<TeamDetailDto>> RemoveMemberAsync(
        Guid teamId,
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The caller's own teams with roles and project counts. Membership is
    /// queried live; a global Admin with no membership sees nothing (D1).
    /// </summary>
    Task<IReadOnlyList<TeamReadDto>> GetMyTeamsAsync(
        Guid callerUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Member-only team detail for the read surface. Non-members get
    /// <see cref="AdminTeamOperationError.NotFound"/> so existence is not leaked.
    /// </summary>
    Task<AdminTeamOperationResult<TeamSharingDto>> GetTeamForMemberAsync(
        Guid callerUserId,
        Guid teamId,
        CancellationToken cancellationToken = default);
}

public sealed class AdminTeamService : IAdminTeamService
{
    internal const string AdminTeamMutationLockResource = "GuideAnts.Auth.AdminTeams";
    internal static readonly TimeSpan AdminTeamMutationLockTimeout = TimeSpan.FromSeconds(10);

    private readonly ApplicationDbContext _db;
    private readonly IProjectService _projectService;

    public AdminTeamService(ApplicationDbContext db, IProjectService projectService)
    {
        _db = db;
        _projectService = projectService;
    }

    public async Task<IReadOnlyList<TeamSummaryDto>> ListTeamsAsync(CancellationToken cancellationToken = default)
    {
        var teams = await _db.Teams
            .AsNoTracking()
            .OrderBy(team => team.Name)
            .Select(team => new TeamSummaryDto(
                team.Id,
                team.Name,
                team.Memberships.Count,
                team.Projects.Count,
                team.CreatedByUserId,
                team.Created))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return teams;
    }

    public Task<AdminTeamOperationResult<TeamDetailDto>> CreateTeamAsync(
        string name,
        Guid? initialOwnerUserId,
        Guid actingAdminUserId,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async nowUtc =>
        {
            var normalizedName = NormalizeName(name);
            if (normalizedName is null)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(
                    AdminTeamOperationError.InvalidInput,
                    "Team name is required and must be at most 200 characters.");
            }

            TeamMembership? initialMembership = null;
            if (initialOwnerUserId.HasValue)
            {
                var userResult = await LoadApprovedUserAsync(initialOwnerUserId.Value, cancellationToken).ConfigureAwait(false);
                if (!userResult.IsSuccess)
                {
                    return AdminTeamOperationResult<TeamDetailDto>.Fail(userResult.Failure!.Error, userResult.Failure.Message);
                }

                initialMembership = new TeamMembership
                {
                    TeamId = Guid.NewGuid(),
                    UserId = initialOwnerUserId.Value,
                    Role = TeamRole.Owner,
                    Created = nowUtc
                };
            }

            var team = new GuideAntsApi.DataModel.Models.Team
            {
                Id = initialMembership?.TeamId ?? Guid.NewGuid(),
                Name = normalizedName,
                CreatedByUserId = actingAdminUserId,
                Created = nowUtc
            };
            _db.Teams.Add(team);
            if (initialMembership is not null)
            {
                _db.TeamMemberships.Add(initialMembership);
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminTeamOperationResult<TeamDetailDto>.Success((await LoadDetailAsync(team.Id, cancellationToken).ConfigureAwait(false)) ?? throw new InvalidOperationException("Team detail could not be loaded after mutation."));
        }, cancellationToken);

    public async Task<AdminTeamOperationResult<TeamDetailDto>> GetTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        var detail = await LoadDetailAsync(teamId, cancellationToken).ConfigureAwait(false);
        return detail is null
            ? AdminTeamOperationResult<TeamDetailDto>.Fail(AdminTeamOperationError.NotFound, "Team not found.")
            : AdminTeamOperationResult<TeamDetailDto>.Success(detail);
    }

    public Task<AdminTeamOperationResult<TeamDetailDto>> RenameTeamAsync(
        Guid teamId,
        string name,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var normalizedName = NormalizeName(name);
            if (normalizedName is null)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(
                    AdminTeamOperationError.InvalidInput,
                    "Team name is required and must be at most 200 characters.");
            }

            var team = await LoadTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (!team.IsSuccess)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(team.Failure!.Error, team.Failure.Message);
            }

            team.Value!.Name = normalizedName;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminTeamOperationResult<TeamDetailDto>.Success((await LoadDetailAsync(teamId, cancellationToken).ConfigureAwait(false)) ?? throw new InvalidOperationException("Team detail could not be loaded after mutation."));
        }, cancellationToken);

    public async Task<AdminTeamOperationResult<bool>> DeleteTeamAsync(
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        var team = await _db.Teams
            .AsNoTracking()
            .Where(candidate => candidate.Id == teamId)
            .Select(candidate => new { candidate.Id, candidate.Name })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (team is null)
        {
            return AdminTeamOperationResult<bool>.Fail(AdminTeamOperationError.NotFound, "Team not found.");
        }

        // Step 1 runs outside the transaction below: ProjectService.DeleteProjectAsync
        // uses its own DbContext scope and performs filesystem cleanup. It also
        // refuses projects with active published guides, so those are deactivated
        // here first (a delete is not blocked by publications).
        var projectIds = await _db.Projects
            .AsNoTracking()
            .Where(project => project.TeamId == teamId)
            .Select(project => project.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (projectIds.Count > 0)
        {
            var notebookIds = await _db.Notebooks
                .AsNoTracking()
                .Where(notebook => projectIds.Contains(notebook.ProjectId))
                .Select(notebook => notebook.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (notebookIds.Count > 0)
            {
                var activePublications = await _db.PublishedGuides
                    .Where(publishedGuide => notebookIds.Contains(publishedGuide.NotebookId) && publishedGuide.Active)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var publishedGuide in activePublications)
                {
                    publishedGuide.Active = false;
                }

                if (activePublications.Count > 0)
                {
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var projectId in projectIds)
            {
                var deleted = await _projectService.DeleteProjectAsync(projectId).ConfigureAwait(false);
                if (!deleted)
                {
                    return AdminTeamOperationResult<bool>.Fail(
                        AdminTeamOperationError.InvalidState,
                        $"Project {projectId} could not be deleted.");
                }
            }
        }

        // ProjectService deleted rows through its own scoped context; drop any
        // stale tracked entities from this context before the staged deletes so
        // a tracked PublishedGuide/Assistant association cannot be severed
        // mid-delete.
        _db.ChangeTracker.Clear();

        // Steps 2-8 run in one explicit transaction on relational providers.
        // The InMemory provider used by unit tests has no transactions or bulk
        // deletes, so the same staged deletes run sequentially there instead.
        var strategy = _db.Database.CreateExecutionStrategy();
        var result = await strategy.ExecuteAsync(async () =>
        {
            var transaction = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false)
                : null;
            try
            {
                if (transaction is not null)
                {
                    await DatabaseAppLock.AcquireTransactionLockAsync(
                            _db.Database, AdminTeamMutationLockResource, AdminTeamMutationLockTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }

                var teamGuideIds = await _db.Assistants
                    .Where(assistant => assistant.OwnerTeamId == teamId)
                    .Select(assistant => assistant.Id)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (teamGuideIds.Count > 0)
                {
                    // Step 2: PublishedGuides for team guides not already deleted with notebooks.
                    _db.PublishedGuides.RemoveRange(await _db.PublishedGuides
                        .Where(publishedGuide => teamGuideIds.Contains(publishedGuide.GuideId))
                        .ToListAsync(cancellationToken).ConfigureAwait(false));
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                    // Step 3: ProjectPublishedApiModels for team guides not already deleted with published APIs.
                    _db.ProjectPublishedApiModels.RemoveRange(await _db.ProjectPublishedApiModels
                        .Where(model => teamGuideIds.Contains(model.GuideId))
                        .ToListAsync(cancellationToken).ConfigureAwait(false));
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                    // Step 4: GuideMembers where a team guide is the member (AssistantId).
                    // Defensive: crew validation should keep this empty; the Restrict FK is the tripwire.
                    _db.GuideMembers.RemoveRange(await _db.GuideMembers
                        .Where(member => teamGuideIds.Contains(member.AssistantId))
                        .ToListAsync(cancellationToken).ConfigureAwait(false));
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                    // Steps 5+6: assistant dependents cascade from the guide row;
                    // GuideMember rows where the guide is the owner side cascade too.
                    _db.Assistants.RemoveRange(await _db.Assistants
                        .Where(assistant => assistant.OwnerTeamId == teamId)
                        .ToListAsync(cancellationToken).ConfigureAwait(false));
                    await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }

                // Step 7: memberships (also cascade from the Team row; explicit for order).
                _db.TeamMemberships.RemoveRange(await _db.TeamMemberships
                    .Where(membership => membership.TeamId == teamId)
                    .ToListAsync(cancellationToken).ConfigureAwait(false));
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                // Step 8: the Team row. The Restrict FK on Assistant.OwnerTeamId rejects
                // the transaction if any guide row was missed.
                _db.Teams.RemoveRange(await _db.Teams
                    .Where(candidate => candidate.Id == teamId)
                    .ToListAsync(cancellationToken).ConfigureAwait(false));
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }

                return AdminTeamOperationResult<bool>.Success(true);
            }
            catch (Exception)
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                }

                throw;
            }
            finally
            {
                if (transaction is not null)
                {
                    await transaction.DisposeAsync().ConfigureAwait(false);
                }
            }
        }).ConfigureAwait(false);

        return result;
    }

    public Task<AdminTeamOperationResult<TeamDetailDto>> AddMemberAsync(
        Guid teamId,
        Guid userId,
        TeamRole role,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async nowUtc =>
        {
            var team = await LoadTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (!team.IsSuccess)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(team.Failure!.Error, team.Failure.Message);
            }

            var userResult = await LoadApprovedUserAsync(userId, cancellationToken).ConfigureAwait(false);
            if (!userResult.IsSuccess)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(userResult.Failure!.Error, userResult.Failure.Message);
            }

            var existing = await _db.TeamMemberships
                .SingleOrDefaultAsync(membership => membership.TeamId == teamId && membership.UserId == userId, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(
                    AdminTeamOperationError.InvalidState,
                    "User is already a member of this team.");
            }

            // Team and project roles are now the same taxonomy; map 1:1.
            var defaultProjectRole = (ProjectRole)role;
            _db.TeamMemberships.Add(new TeamMembership
            {
                TeamId = teamId,
                UserId = userId,
                Role = role,
                Created = nowUtc
            });
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // The added user is in every existing project of this team, at the
            // project role their team role implies. Existing project rows are
            // left alone.
            var projectIds = await _db.Projects
                .AsNoTracking()
                .Where(project => project.TeamId == teamId && !project.Deleted)
                .Select(project => project.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (projectIds.Count > 0)
            {
                var existingProjectIds = await _db.ProjectUserRoles
                    .AsNoTracking()
                    .Where(row => row.UserId == userId && projectIds.Contains(row.ProjectId))
                    .Select(row => row.ProjectId)
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);
                foreach (var projectId in projectIds.Where(id => !existingProjectIds.Contains(id)))
                {
                    _db.ProjectUserRoles.Add(new ProjectUserRole
                    {
                        ProjectId = projectId,
                        UserId = userId,
                        Role = defaultProjectRole,
                        Created = nowUtc
                    });
                }
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            return AdminTeamOperationResult<TeamDetailDto>.Success((await LoadDetailAsync(teamId, cancellationToken).ConfigureAwait(false)) ?? throw new InvalidOperationException("Team detail could not be loaded after mutation."));
        }, cancellationToken);

    public Task<AdminTeamOperationResult<TeamDetailDto>> ChangeMemberRoleAsync(
        Guid teamId,
        Guid userId,
        TeamRole role,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var team = await LoadTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (!team.IsSuccess)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(team.Failure!.Error, team.Failure.Message);
            }

            var membership = await _db.TeamMemberships
                .SingleOrDefaultAsync(candidate => candidate.TeamId == teamId && candidate.UserId == userId, cancellationToken)
                .ConfigureAwait(false);
            if (membership is null)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(AdminTeamOperationError.NotFound, "Team membership not found.");
            }

            if (membership.Role == TeamRole.Owner && role != TeamRole.Owner)
            {
                var ownerCount = await _db.TeamMemberships
                    .CountAsync(candidate => candidate.TeamId == teamId && candidate.Role == TeamRole.Owner, cancellationToken)
                    .ConfigureAwait(false);
                if (ownerCount <= 1)
                {
                    return AdminTeamOperationResult<TeamDetailDto>.Fail(
                        AdminTeamOperationError.Guarded,
                        "Cannot demote the last team Owner.");
                }
            }

            membership.Role = role;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminTeamOperationResult<TeamDetailDto>.Success((await LoadDetailAsync(teamId, cancellationToken).ConfigureAwait(false)) ?? throw new InvalidOperationException("Team detail could not be loaded after mutation."));
        }, cancellationToken);

    public Task<AdminTeamOperationResult<TeamDetailDto>> RemoveMemberAsync(
        Guid teamId,
        Guid userId,
        CancellationToken cancellationToken = default) =>
        ExecuteMutationAsync(async _ =>
        {
            var team = await LoadTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
            if (!team.IsSuccess)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(team.Failure!.Error, team.Failure.Message);
            }

            var membership = await _db.TeamMemberships
                .SingleOrDefaultAsync(candidate => candidate.TeamId == teamId && candidate.UserId == userId, cancellationToken)
                .ConfigureAwait(false);
            if (membership is null)
            {
                return AdminTeamOperationResult<TeamDetailDto>.Fail(AdminTeamOperationError.NotFound, "Team membership not found.");
            }

            if (membership.Role == TeamRole.Owner)
            {
                var ownerCount = await _db.TeamMemberships
                    .CountAsync(candidate => candidate.TeamId == teamId && candidate.Role == TeamRole.Owner, cancellationToken)
                    .ConfigureAwait(false);
                if (ownerCount <= 1)
                {
                    return AdminTeamOperationResult<TeamDetailDto>.Fail(
                        AdminTeamOperationError.Guarded,
                        "Cannot remove the last team Owner.");
                }
            }

            // Cascade to this user's ProjectUserRoles in the team's projects, in the
            // same transaction as the membership removal.
            var projectIds = await _db.Projects
                .Where(project => project.TeamId == teamId)
                .Select(project => project.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (projectIds.Count > 0)
            {
                _db.ProjectUserRoles.RemoveRange(await _db.ProjectUserRoles
                    .Where(role => role.UserId == userId && projectIds.Contains(role.ProjectId))
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false));
            }

            _db.TeamMemberships.Remove(membership);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return AdminTeamOperationResult<TeamDetailDto>.Success((await LoadDetailAsync(teamId, cancellationToken).ConfigureAwait(false)) ?? throw new InvalidOperationException("Team detail could not be loaded after mutation."));
        }, cancellationToken);

    public async Task<IReadOnlyList<TeamReadDto>> GetMyTeamsAsync(
        Guid callerUserId,
        CancellationToken cancellationToken = default)
    {
        var memberships = await _db.TeamMemberships
            .AsNoTracking()
            .Where(membership => membership.UserId == callerUserId)
            .OrderBy(membership => membership.Team.Name)
            .Select(membership => new { membership.TeamId, membership.Team.Name, membership.Role })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var result = new List<TeamReadDto>(memberships.Count);
        foreach (var membership in memberships)
        {
            result.Add(await BuildReadDtoAsync(membership.TeamId, membership.Name, membership.Role, cancellationToken).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<AdminTeamOperationResult<TeamSharingDto>> GetTeamForMemberAsync(
        Guid callerUserId,
        Guid teamId,
        CancellationToken cancellationToken = default)
    {
        var membership = await _db.TeamMemberships
            .AsNoTracking()
            .Where(candidate => candidate.TeamId == teamId && candidate.UserId == callerUserId)
            .Select(candidate => new { candidate.Team.Name, candidate.Role })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (membership is null)
        {
            return AdminTeamOperationResult<TeamSharingDto>.Fail(AdminTeamOperationError.NotFound, "Team not found.");
        }

        return AdminTeamOperationResult<TeamSharingDto>.Success(
            await BuildSharingDtoAsync(teamId, membership.Name, membership.Role, cancellationToken).ConfigureAwait(false));
    }

    private async Task<TeamSharingDto> BuildSharingDtoAsync(
        Guid teamId,
        string name,
        TeamRole role,
        CancellationToken cancellationToken)
    {
        var projects = await _db.Projects
            .AsNoTracking()
            .Where(project => project.TeamId == teamId)
            .OrderBy(project => project.Title)
            .Select(project => new ProjectSummaryDto(project.Id, project.Title, project.Deleted))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var memberships = await _db.TeamMemberships
            .AsNoTracking()
            .Where(membership => membership.TeamId == teamId)
            .Select(membership => new
            {
                membership.UserId,
                membership.Role,
                Name = membership.User.Name,
                Email = membership.User.Email,
                GlobalRole = membership.User.UserRoles.Select(userRole => userRole.Role).FirstOrDefault(),
                ApprovedAt = membership.User.ApprovedAt
            })
            .OrderBy(candidate => candidate.Name)
            .ThenBy(candidate => candidate.Email)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var members = new List<TeamMemberSummaryDto>(memberships.Count);
        foreach (var membership in memberships)
        {
            var projectRoles = await _db.ProjectUserRoles
                .AsNoTracking()
                .Where(role => role.UserId == membership.UserId && projects.Select(project => project.ProjectId).Contains(role.ProjectId))
                .Select(role => new KeyValuePair<Guid, ProjectRole>(role.ProjectId, role.Role))
                .ToDictionaryAsync(pair => pair.Key, pair => pair.Value, cancellationToken)
                .ConfigureAwait(false);

            members.Add(new TeamMemberSummaryDto(
                membership.UserId,
                membership.Name,
                membership.Email,
                membership.GlobalRole,
                IsActive(membership.GlobalRole, membership.ApprovedAt),
                membership.Role,
                projectRoles));
        }

        return new TeamSharingDto(teamId, name, role, members, projects);
    }

    private async Task<TeamReadDto> BuildReadDtoAsync(
        Guid teamId,
        string name,
        TeamRole role,
        CancellationToken cancellationToken)
    {
        var memberCount = await _db.TeamMemberships
            .AsNoTracking()
            .CountAsync(membership => membership.TeamId == teamId, cancellationToken)
            .ConfigureAwait(false);
        var projectCount = await _db.Projects
            .AsNoTracking()
            .CountAsync(project => project.TeamId == teamId, cancellationToken)
            .ConfigureAwait(false);

        return new TeamReadDto(teamId, name, role, memberCount, projectCount);
    }

    private async Task<TeamDetailDto?> LoadDetailAsync(Guid teamId, CancellationToken cancellationToken)
    {
        var team = await _db.Teams
            .AsNoTracking()
            .Where(candidate => candidate.Id == teamId)
            .Select(candidate => new { candidate.Id, candidate.Name, candidate.CreatedByUserId, candidate.Created })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (team is null)
        {
            return null;
        }

        var projects = await _db.Projects
            .AsNoTracking()
            .Where(project => project.TeamId == teamId)
            .OrderBy(project => project.Title)
            .Select(project => new ProjectSummaryDto(project.Id, project.Title, project.Deleted))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var memberships = await _db.TeamMemberships
            .AsNoTracking()
            .Where(membership => membership.TeamId == teamId)
            .Select(membership => new
            {
                membership.UserId,
                membership.Role,
                Name = membership.User.Name,
                Email = membership.User.Email,
                GlobalRole = membership.User.UserRoles.Select(userRole => userRole.Role).FirstOrDefault(),
                ApprovedAt = membership.User.ApprovedAt
            })
            .OrderBy(candidate => candidate.Name)
            .ThenBy(candidate => candidate.Email)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var members = new List<TeamMemberSummaryDto>(memberships.Count);
        foreach (var membership in memberships)
        {
            var projectRoles = await _db.ProjectUserRoles
                .AsNoTracking()
                .Where(role => role.UserId == membership.UserId && projects.Select(project => project.ProjectId).Contains(role.ProjectId))
                .Select(role => new KeyValuePair<Guid, ProjectRole>(role.ProjectId, role.Role))
                .ToDictionaryAsync(pair => pair.Key, pair => pair.Value, cancellationToken)
                .ConfigureAwait(false);

            members.Add(new TeamMemberSummaryDto(
                membership.UserId,
                membership.Name,
                membership.Email,
                membership.GlobalRole,
                IsActive(membership.GlobalRole, membership.ApprovedAt),
                membership.Role,
                projectRoles));
        }

        return new TeamDetailDto(team.Id, team.Name, team.CreatedByUserId, team.Created, projects.Count, members, projects);
    }

    private async Task<AdminTeamOperationResult<GuideAntsApi.DataModel.Models.Team>> LoadTeamAsync(Guid teamId, CancellationToken cancellationToken)
    {
        var team = await _db.Teams
            .SingleOrDefaultAsync(candidate => candidate.Id == teamId, cancellationToken)
            .ConfigureAwait(false);
        return team is null
            ? AdminTeamOperationResult<GuideAntsApi.DataModel.Models.Team>.Fail(AdminTeamOperationError.NotFound, "Team not found.")
            : AdminTeamOperationResult<GuideAntsApi.DataModel.Models.Team>.Success(team);
    }

    /// <summary>
    /// Approved-only rule: a user may join a team only when they have a
    /// non-Pending global role and an approval timestamp. The candidate (§5.4)
    /// says "add an <i>existing</i> user" and is silent on Pending users, so
    /// Pending and deactivated users are rejected here.
    /// </summary>
    private async Task<AdminTeamOperationResult<User>> LoadApprovedUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await _db.Users
            .SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return AdminTeamOperationResult<User>.Fail(AdminTeamOperationError.NotFound, "User not found.");
        }

        var userRole = await _db.UserRoles
            .SingleOrDefaultAsync(candidate => candidate.UserId == userId, cancellationToken)
            .ConfigureAwait(false);
        if (userRole is null)
        {
            return AdminTeamOperationResult<User>.Fail(AdminTeamOperationError.InvalidState, "User role row is missing.");
        }

        if (userRole.Role == Role.Pending || user.ApprovedAt is null)
        {
            return AdminTeamOperationResult<User>.Fail(
                AdminTeamOperationError.InvalidState,
                "Only approved users can be added to a team. Approve the user first.");
        }

        return AdminTeamOperationResult<User>.Success(user);
    }

    private async Task<AdminTeamOperationResult<T>> ExecuteMutationAsync<T>(
        Func<DateTime, Task<AdminTeamOperationResult<T>>> mutation,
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
                        _db.Database, AdminTeamMutationLockResource, AdminTeamMutationLockTimeout, cancellationToken)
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
                // mirroring AdminUserService.ExecuteMutationAsync.
                _db.ChangeTracker.Clear();
                throw;
            }
        }).ConfigureAwait(false);
    }

    private static string? NormalizeName(string? name)
    {
        var normalized = name?.Trim();
        return string.IsNullOrWhiteSpace(normalized) || normalized.Length > 200 ? null : normalized;
    }

    private static bool IsActive(Role role, DateTime? approvedAt) =>
        role != Role.Pending && approvedAt != null;
}
