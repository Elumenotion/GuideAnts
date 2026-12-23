using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Auth;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Services.Team;

/// <summary>
/// P2 enforcement helpers shared by endpoint handlers. Every project-scoped
/// handler resolves the caller through <see cref="ICurrentUserService"/> and
/// calls <see cref="EnsureAsync"/> (or a role-specific variant) before touching
/// the underlying service, so a missing membership row and an insufficient role
/// both surface as <see cref="NotFoundException"/> (404, see Program.cs).
/// </summary>
public static class ProjectAccessEnforcement
{
    /// <summary>
    /// Returns the caller's user id, or throws <see cref="NotFoundException"/>
    /// when the request has no resolvable current user (unauthenticated
    /// handlers are already gated by authorization policies; this is the
    /// membership-check equivalent).
    /// </summary>
    public static async Task<Guid> RequireCurrentUserIdAsync(
        ICurrentUserService currentUserService,
        CancellationToken cancellationToken = default)
    {
        var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser is null)
        {
            throw new NotFoundException("The current user was not found.");
        }

        return currentUser.UserId;
    }

    public static async Task EnsureAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid projectId,
        ProjectRole minimumRole,
        CancellationToken cancellationToken = default)
    {
        var userId = await RequireCurrentUserIdAsync(currentUserService, cancellationToken).ConfigureAwait(false);
        await teamAccessService.EnsureProjectAccessAsync(userId, projectId, minimumRole, cancellationToken).ConfigureAwait(false);
    }

    public static Task EnsureReaderAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid projectId,
        CancellationToken cancellationToken = default)
        => EnsureAsync(teamAccessService, currentUserService, projectId, ProjectRole.Reader, cancellationToken);

    /// <summary>
    /// Owner-only gate for management routes (scheduled jobs, host mounts)
    /// whose group policy no longer carries a global-Admin precondition;
    /// the per-project Owner role is the authority.
    /// </summary>
    public static Task EnsureOwnerAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid projectId,
        CancellationToken cancellationToken = default)
        => EnsureAsync(teamAccessService, currentUserService, projectId, ProjectRole.Owner, cancellationToken);

    public static Task EnsureContributorAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid projectId,
        CancellationToken cancellationToken = default)
        => EnsureAsync(teamAccessService, currentUserService, projectId, ProjectRole.Contributor, cancellationToken);

    /// <summary>
    /// Resolves the owning project of a notebook and enforces access on it.
    /// Used by notebook-keyed routes (/api/notebooks/{notebookId}/...).
    /// </summary>
    public static async Task EnsureNotebookAccessAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid notebookId,
        ProjectRole minimumRole,
        CancellationToken cancellationToken = default)
    {
        var projectId = await db.Set<GuideAntsApi.DataModel.Models.Notebook>()
            .AsNoTracking()
            .Where(n => n.Id == notebookId)
            .Select(n => (Guid?)n.ProjectId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (projectId is null)
        {
            throw new NotFoundException($"Notebook {notebookId} was not found.");
        }

        await EnsureAsync(teamAccessService, currentUserService, projectId.Value, minimumRole, cancellationToken).ConfigureAwait(false);
    }

    public static Task EnsureNotebookReaderAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid notebookId,
        CancellationToken cancellationToken = default)
        => EnsureNotebookAccessAsync(teamAccessService, currentUserService, db, notebookId, ProjectRole.Reader, cancellationToken);

    public static Task EnsureNotebookContributorAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid notebookId,
        CancellationToken cancellationToken = default)
        => EnsureNotebookAccessAsync(teamAccessService, currentUserService, db, notebookId, ProjectRole.Contributor, cancellationToken);

    /// <summary>
    /// Cross-project IDOR guard for project-nested routes that carry BOTH a
    /// route {projectId} and a child {notebookId} (or {fileId}): enforces the
    /// caller's role on the ROUTE project and requires the notebook to belong
    /// to that same project, so a caller with a role on project A can never
    /// reach project B's notebook/file bytes by mixing ids into the route.
    /// Throws <see cref="NotFoundException"/> (404) on either failure, so the
    /// mismatch is indistinguishable from a missing row.
    /// </summary>
    public static async Task EnsureNotebookInProjectAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid projectId,
        Guid notebookId,
        ProjectRole minimumRole,
        CancellationToken cancellationToken = default)
    {
        await EnsureAsync(teamAccessService, currentUserService, projectId, minimumRole, cancellationToken).ConfigureAwait(false);

        var notebookProjectId = await db.Set<GuideAntsApi.DataModel.Models.Notebook>()
            .AsNoTracking()
            .Where(n => n.Id == notebookId)
            .Select(n => (Guid?)n.ProjectId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (notebookProjectId is null || notebookProjectId.Value != projectId)
        {
            throw new NotFoundException($"Notebook {notebookId} was not found in project {projectId}.");
        }
    }

    public static Task EnsureNotebookInProjectReaderAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default)
        => EnsureNotebookInProjectAsync(teamAccessService, currentUserService, db, projectId, notebookId, ProjectRole.Reader, cancellationToken);

    public static Task EnsureNotebookInProjectContributorAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Microsoft.EntityFrameworkCore.DbContext db,
        Guid projectId,
        Guid notebookId,
        CancellationToken cancellationToken = default)
        => EnsureNotebookInProjectAsync(teamAccessService, currentUserService, db, projectId, notebookId, ProjectRole.Contributor, cancellationToken);

    /// <summary>
    /// Delete threshold for projects (D3): project Owner, or global Admin.
    /// Unlike read/write this is not <see cref="ITeamAccessService.EnsureProjectAccessAsync"/>
    /// because a global Admin with no membership row may still delete. The
    /// system-project guard is applied separately by the caller.
    /// </summary>
    public static async Task EnsureProjectDeleteAsync(
        ITeamAccessService teamAccessService,
        ICurrentUserService currentUserService,
        Guid projectId,
        CancellationToken cancellationToken = default)
    {
        var currentUser = await currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser is null)
        {
            throw new NotFoundException("The current user was not found.");
        }

        if (currentUser.Role == Role.Admin)
        {
            return;
        }

        var role = await teamAccessService.GetProjectRoleAsync(currentUser.UserId, projectId, cancellationToken).ConfigureAwait(false);
        if (role != ProjectRole.Owner)
        {
            throw new NotFoundException($"Project {projectId} was not found.");
        }
    }
}
