using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Auth;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Team;

/// <summary>
/// Live-database team/project access checks. Membership is queried on every call;
/// no team claims are minted or consulted. A global Admin does not bypass project
/// checks (D1); the SystemProjectAccessGuard remains the only admin bypass.
/// </summary>
public sealed class TeamAccessService(ApplicationDbContext db, ICurrentUserService currentUserService) : ITeamAccessService
{
    public async Task<IReadOnlyList<GuideAntsApi.DataModel.Models.Team>> GetCurrentUserTeamsAsync(CancellationToken cancellationToken = default)
    {
        var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser is null)
        {
            return [];
        }

        return await db.TeamMemberships
            .AsNoTracking()
            .Where(m => m.UserId == currentUser.UserId)
            .OrderBy(m => m.Team.Name)
            .Select(m => m.Team)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> HasTeamAccessAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default)
        => await db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.UserId == userId && m.TeamId == teamId, cancellationToken)
            .ConfigureAwait(false);

    public async Task<TeamRole?> GetTeamRoleAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default)
        => await db.TeamMemberships
            .AsNoTracking()
            .Where(m => m.UserId == userId && m.TeamId == teamId)
            .Select(m => (TeamRole?)m.Role)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<bool> IsTeamOwnerAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default)
        => await GetTeamRoleAsync(userId, teamId, cancellationToken).ConfigureAwait(false) == TeamRole.Owner;

    public async Task<bool> HasProjectAccessAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
        => await db.ProjectUserRoles
            .AsNoTracking()
            .AnyAsync(r => r.UserId == userId && r.ProjectId == projectId, cancellationToken)
            .ConfigureAwait(false);

    public async Task<ProjectRole?> GetProjectRoleAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
        => await db.ProjectUserRoles
            .AsNoTracking()
            .Where(r => r.UserId == userId && r.ProjectId == projectId)
            .Select(r => (ProjectRole?)r.Role)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<bool> IsProjectOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
        => await GetProjectRoleAsync(userId, projectId, cancellationToken).ConfigureAwait(false) == ProjectRole.Owner;

    public async Task<bool> IsProjectContributorOrOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
    {
        var role = await GetProjectRoleAsync(userId, projectId, cancellationToken).ConfigureAwait(false);
        return role is ProjectRole.Owner or ProjectRole.Contributor;
    }

    public async Task EnsureProjectAccessAsync(Guid userId, Guid projectId, ProjectRole minimumRole, CancellationToken cancellationToken = default)
    {
        var role = await GetProjectRoleAsync(userId, projectId, cancellationToken).ConfigureAwait(false);
        if (role is null)
        {
            throw new NotFoundException($"Project {projectId} was not found.");
        }

        // ProjectRole values rank privilege: Owner=1, Contributor=2, Reader=3.
        if (role.Value > minimumRole)
        {
            throw new NotFoundException($"Project {projectId} was not found.");
        }
    }
}
