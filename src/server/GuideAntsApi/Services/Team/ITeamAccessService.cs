using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.Services.Team;

/// <summary>Thrown when a project access check fails. Always maps to 404: a missing
/// membership row and an insufficient role are indistinguishable to the caller, so no
/// access information leaks. Standing ruling (2026-12-20): 404 always, never 403.</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Reserved for future typed access failures that must surface as 403.
/// TeamAccessService never throws this; project access failures are 404-only.</summary>
public sealed class ForbiddenException(string message) : Exception(message);

public interface ITeamAccessService
{
    Task<IReadOnlyList<GuideAntsApi.DataModel.Models.Team>> GetCurrentUserTeamsAsync(CancellationToken cancellationToken = default);

    Task<bool> HasTeamAccessAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default);

    Task<TeamRole?> GetTeamRoleAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default);

    Task<bool> IsTeamOwnerAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default);

    Task<bool> HasProjectAccessAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default);

    Task<ProjectRole?> GetProjectRoleAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default);

    Task<bool> IsProjectOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default);

    Task<bool> IsProjectContributorOrOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Throws <see cref="NotFoundException"/> (404) both when there is no
    /// <see cref="ProjectUserRole"/> row for the user on the project and when the row
    /// exists but the role is below <paramref name="minimumRole"/>. A global
    /// <see cref="Role.Admin"/> with no row gets no access (D1); the
    /// SystemProjectAccessGuard remains the only admin bypass.
    /// </summary>
    Task EnsureProjectAccessAsync(Guid userId, Guid projectId, ProjectRole minimumRole, CancellationToken cancellationToken = default);
}
