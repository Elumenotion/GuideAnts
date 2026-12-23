using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Services.Core;

public interface IProjectService
{
    Task<ProjectDto> CreateProjectAsync(CreateProjectDto createProjectDto);
    Task<ProjectDto?> GetProjectAsync(Guid projectId);
    Task<ProjectDetailsDto?> GetProjectDetailsAsync(Guid projectId);
    Task<IEnumerable<ProjectDto>> GetProjectsAsync();
    Task<ProjectDto?> UpdateProjectAsync(Guid projectId, UpdateProjectDto updateProjectDto);
    Task<bool> DeleteProjectAsync(Guid projectId);
    Task<ProjectDto?> CopyProjectAsync(Guid projectId);
    Task<bool> SetHomePageAsync(Guid projectId, Guid contentFileId);
    Task<bool> ClearHomePageAsync(Guid projectId);
}

public class ProjectService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    IStoragePathResolver pathResolver,
    ILogger<ProjectService> logger,
    ICurrentUserService currentUserService,
    ITeamAccessService teamAccessService) : IProjectService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly IConfiguration _configuration = configuration;
    private readonly IStoragePathResolver _pathResolver = pathResolver;
    private readonly ILogger<ProjectService> _logger = logger;
    private readonly ICurrentUserService _currentUserService = currentUserService;
    private readonly ITeamAccessService _teamAccessService = teamAccessService;

    // Enforcement is fail-closed: there is no construction path without access
    // services. Tests that need the legacy unenforced behaviour must opt in
    // explicitly via ForUnitTests().
    private bool IsUnitTestMode { get; init; }

    private const string UnitTestFixtureTeamName = "Unit Test Team";

    /// <summary>
    /// Test-only construction with membership enforcement explicitly disabled.
    /// Production code must never call this: DI always supplies both access
    /// services through the primary constructor.
    /// </summary>
    public static ProjectService ForUnitTests(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<ProjectService> logger,
        IStoragePathResolver? pathResolver = null)
        => new(
            scopeFactory,
            configuration,
            pathResolver ?? new LegacyStoragePathResolver(configuration["FileStorage:Path"] ?? throw new InvalidOperationException("FileStorage:Path is not configured")),
            logger,
            new UnitTestCurrentUser(),
            new UnitTestTeamAccessService())
        { IsUnitTestMode = true };

    private sealed class UnitTestCurrentUser : ICurrentUserService
    {
        public Task<CurrentUserContext?> GetCurrentUserAsync(CancellationToken cancellationToken = default) => Task.FromResult<CurrentUserContext?>(null);
    }

    private sealed class UnitTestTeamAccessService : ITeamAccessService
    {
        public Task<IReadOnlyList<DataModel.Models.Team>> GetCurrentUserTeamsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DataModel.Models.Team>>([]);
        public Task<bool> HasTeamAccessAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<DataModel.Models.TeamRole?> GetTeamRoleAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default) => Task.FromResult<DataModel.Models.TeamRole?>(null);
        public Task<bool> IsTeamOwnerAsync(Guid userId, Guid teamId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasProjectAccessAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<DataModel.Models.ProjectRole?> GetProjectRoleAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult<DataModel.Models.ProjectRole?>(null);
        public Task<bool> IsProjectOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> IsProjectContributorOrOwnerAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task EnsureProjectAccessAsync(Guid userId, Guid projectId, DataModel.Models.ProjectRole minimumRole, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private async Task EnsureAsync(Guid projectId, ProjectRole minimumRole, CancellationToken cancellationToken = default)
    {
        if (IsUnitTestMode)
        {
            return;
        }

        // System-project reads are governed by the system-project guard
        // (global Admin only), not membership: the endpoint filter has
        // already rejected non-admins, so an Admin reading a system project
        // must not be 404'd here. Writes to system projects stay
        // membership-gated except for that same admin read exemption.
        if (minimumRole == ProjectRole.Reader)
        {
            using var scope = CreateDbScope();
            var context = GetDbContext(scope);
            var isSystemProject = await context.Projects
                .AsNoTracking()
                .AnyAsync(p => p.Id == projectId && !p.Deleted && p.IsSystemProject, cancellationToken)
                .ConfigureAwait(false);
            if (isSystemProject)
            {
                var currentUser = await _currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
                if (currentUser?.Role == Role.Admin)
                {
                    return;
                }
            }
        }

        await ProjectAccessEnforcement.EnsureAsync(_teamAccessService, _currentUserService, projectId, minimumRole, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Guid?> TryGetCurrentUserIdAsync(CancellationToken cancellationToken = default)
    {
        if (IsUnitTestMode)
        {
            return null;
        }

        var currentUser = await _currentUserService.GetCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        return currentUser?.UserId;
    }

    /// <summary>
    /// Creates a new scope and returns the DbContext. Use with 'using' statement.
    /// </summary>
    private IServiceScope CreateDbScope() => _scopeFactory.CreateScope();

    /// <summary>
    /// Gets the DbContext from a scope. Use with CreateDbScope().
    /// </summary>
    private static ApplicationDbContext GetDbContext(IServiceScope scope) => 
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    private static ProjectDto ToProjectDto(
        Project project,
        string? teamName = null,
        ProjectRole? userRole = null,
        IReadOnlyDictionary<Guid, ProjectRole>? userRoles = null,
        IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? members = null)
    {
        return new ProjectDto(
            project.Id,
            project.Title,
            project.Description,
            project.Created,
            project.HomePageContentFileId,
            true,
            project.TeamId,
            teamName,
            userRole,
            userRoles,
            members
        );
    }

    private static ProjectDetailsDto ToProjectDetailsDto(
        Project project,
        IReadOnlyDictionary<Guid, DateTime> lastActivityByNotebook,
        string? teamName = null,
        ProjectRole? userRole = null,
        IReadOnlyDictionary<Guid, ProjectRole>? userRoles = null,
        IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? members = null)
    {
        return new ProjectDetailsDto(
            project.Id,
            project.Title,
            project.Description,
            project.Created,
            project.HomePageContentFileId,
            project.Notebooks.Select(n => {
                var guideId = n.GuideId ?? n.NotebookTemplateId ?? throw new InvalidOperationException("Notebook must have either GuideId or NotebookTemplateId");
                var lastActivity = lastActivityByNotebook.TryGetValue(n.Id, out var value) ? value : n.Created;
                return new NotebookDto(
                    n.Id,
                    n.Title,
                    n.Description,
                    guideId,
                    n.HomePageFileId,
                    lastActivity
                );
            }),
            project.ContentFiles.Select(cf => new ContentFileDto(
                cf.Id,
                cf.FileName,
                cf.Path
            )),
            project.Links.Select(l => new LinkDto(
                l.Id,
                l.Url
            )),
            project.SemiStructuredDatas.Select(sd => new SemiStructuredProjectDataDto(
                sd.Id,
                sd.Placeholder
            )),
            true,
            project.TeamId,
            teamName,
            userRole,
            userRoles,
            members
        );
    }

    private static async Task<(string? TeamName, ProjectRole? UserRole, IReadOnlyDictionary<Guid, ProjectRole>? UserRoles, IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? Members)> LoadProjectEnrichmentAsync(
        ApplicationDbContext context,
        Project project,
        Guid? currentUserId,
        CancellationToken cancellationToken = default)
    {
        var teamName = await context.Teams
            .AsNoTracking()
            .Where(t => t.Id == project.TeamId)
            .Select(t => t.Name)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        var userRoles = await context.ProjectUserRoles
            .AsNoTracking()
            .Where(r => r.ProjectId == project.Id)
            .ToDictionaryAsync(r => r.UserId, r => r.Role, cancellationToken)
            .ConfigureAwait(false);

        ProjectRole? userRole = null;
        if (currentUserId.HasValue && userRoles.TryGetValue(currentUserId.Value, out var foundRole))
        {
            userRole = foundRole;
        }

        // Member directory (names/emails) only for callers with project
        // access; anonymous/unit-test paths keep UserRoles but no directory.
        IReadOnlyDictionary<Guid, ProjectMemberDirectoryDto>? members = null;
        if (userRole.HasValue)
        {
            members = await context.ProjectUserRoles
                .AsNoTracking()
                .Where(r => r.ProjectId == project.Id)
                .Select(r => new ProjectMemberDirectoryDto(r.UserId, r.User.Name, r.User.Email, r.Role))
                .ToDictionaryAsync(m => m.UserId, cancellationToken)
                .ConfigureAwait(false);
        }

        return (teamName, userRole, userRoles, members);
    }

    public async Task<ProjectDto> CreateProjectAsync(CreateProjectDto createProjectDto)
    {
        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        Guid? currentUserId = null;
        if (!IsUnitTestMode)
        {
            currentUserId = await ProjectAccessEnforcement.RequireCurrentUserIdAsync(_currentUserService, default).ConfigureAwait(false);

            // D4: a project is created inside a team, by a team member whose
            // global role is Contributor or above. Global Readers and
            // non-members get 404 (membership is not leaked). When the caller
            // omits TeamId (pre-P2 clients), fall back to the caller's first
            // team; the membership and role gates still apply.
            var currentUser = await _currentUserService.GetCurrentUserAsync().ConfigureAwait(false);
            if (currentUser is null || currentUser.Role is Role.Pending or Role.Reader)
            {
                throw new NotFoundException("The current user cannot create projects.");
            }

            Guid teamId;
            if (createProjectDto.TeamId is null)
            {
                var teams = await _teamAccessService.GetCurrentUserTeamsAsync().ConfigureAwait(false);
                if (teams.Count == 0)
                {
                    throw new NotFoundException("The current user does not belong to a team.");
                }

                teamId = teams[0].Id;
            }
            else
            {
                teamId = createProjectDto.TeamId.Value;
                if (!await _teamAccessService.HasTeamAccessAsync(currentUserId.Value, teamId).ConfigureAwait(false))
                {
                    throw new NotFoundException($"Team {teamId} was not found.");
                }
            }

            createProjectDto = createProjectDto with { TeamId = teamId };
        }
        else if (createProjectDto.TeamId is null)
        {
            // Unit-test mode (enforcement opted out): every project must still
            // belong to a team, so fall back to a shared test team row.
            createProjectDto = createProjectDto with { TeamId = await EnsureUnitTestFixtureTeamAsync(context).ConfigureAwait(false) };
        }

        var project = new Project
        {
            Title = createProjectDto.Title,
            Slug = await GenerateUniqueProjectSlugAsync(context, createProjectDto.Title),
            Description = createProjectDto.Description ?? string.Empty,
            TeamId = createProjectDto.TeamId ?? throw new InvalidOperationException("A project must belong to a team.")
        };

        context.Projects.Add(project);
        if (currentUserId.HasValue)
        {
            context.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = currentUserId.Value,
                Role = ProjectRole.Owner
            });
        }
        await context.SaveChangesAsync();

        // Every member of the project team is in the new project, at the
        // project role their membership grants in this team. The creator
        // stays Owner (the row above); existing rows are left alone.
        if (createProjectDto.TeamId.HasValue && currentUserId.HasValue)
        {
            var memberships = await context.TeamMemberships
                .AsNoTracking()
                .Where(membership => membership.TeamId == createProjectDto.TeamId.Value)
                .ToListAsync()
                .ConfigureAwait(false);
            foreach (var membership in memberships.Where(m => m.UserId != currentUserId.Value))
            {
                var alreadyHasRow = await context.ProjectUserRoles
                    .AsNoTracking()
                    .AnyAsync(row => row.ProjectId == project.Id && row.UserId == membership.UserId)
                    .ConfigureAwait(false);
                if (!alreadyHasRow)
                {
                    context.ProjectUserRoles.Add(new ProjectUserRole
                    {
                        ProjectId = project.Id,
                        UserId = membership.UserId,
                        // Team and project roles share a taxonomy; map 1:1.
                        Role = (ProjectRole)membership.Role
                    });
                }
            }
            await context.SaveChangesAsync();
        }

        var refreshedProject = await context.Projects
            .FirstOrDefaultAsync(p => p.Id == project.Id);

        var dtoSource = refreshedProject ?? project;
        var (teamName, userRole, userRoles, members) = await LoadProjectEnrichmentAsync(context, dtoSource, currentUserId).ConfigureAwait(false);
        return ToProjectDto(dtoSource, teamName, userRole, userRoles, members);
    }

    public async Task<ProjectDto?> GetProjectAsync(Guid projectId)
    {
        await EnsureAsync(projectId, ProjectRole.Reader).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var project = await context.Projects
            .FirstOrDefaultAsync(p => p.Id == projectId && !p.Deleted);

        if (project == null)
        {
            return null;
        }

        var currentUserId = await TryGetCurrentUserIdAsync().ConfigureAwait(false);
        var (teamName, userRole, userRoles, members) = await LoadProjectEnrichmentAsync(context, project, currentUserId).ConfigureAwait(false);
        return ToProjectDto(project, teamName, userRole, userRoles, members);
    }

    public async Task<ProjectDetailsDto?> GetProjectDetailsAsync(Guid projectId)
    {
        await EnsureAsync(projectId, ProjectRole.Reader).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var project = await context.Projects
            .Where(p => p.Id == projectId && !p.Deleted)
            .AsSingleQuery()
            .Include(p => p.Notebooks)
            .Include(p => p.ContentFiles)
            .Include(p => p.Links)
            .Include(p => p.SemiStructuredDatas)
            .FirstOrDefaultAsync();

        if (project == null)
            return null;

        // Use READ UNCOMMITTED for this read-only aggregation — dirty reads are acceptable
        // for display purposes and this prevents lock contention with retention cleanup.
        // SQL Server only: Postgres readers never wait for writers (and it has no dirty reads).
        var isSqlServer = context.Database.IsSqlServer();
        if (isSqlServer)
        {
            await context.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED");
        }
        var lastActivityByNotebook = await context.UsageEvents
            .Where(e => e.ProjectId == projectId && e.NotebookId != null)
            .GroupBy(e => e.NotebookId!.Value)
            .Select(g => new { NotebookId = g.Key, LastActivity = g.Max(e => e.Created) })
            .ToDictionaryAsync(x => x.NotebookId, x => x.LastActivity);
        if (isSqlServer)
        {
            await context.Database.ExecuteSqlRawAsync("SET TRANSACTION ISOLATION LEVEL READ COMMITTED");
        }

        var currentUserId = await TryGetCurrentUserIdAsync().ConfigureAwait(false);
        var (teamName, userRole, userRoles, members) = await LoadProjectEnrichmentAsync(context, project, currentUserId).ConfigureAwait(false);
        return ToProjectDetailsDto(project, lastActivityByNotebook, teamName, userRole, userRoles, members);
    }

    public async Task<IEnumerable<ProjectDto>> GetProjectsAsync()
    {
        var totalStopwatch = Stopwatch.StartNew();
        var phaseStopwatch = Stopwatch.StartNew();

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        Guid? currentUserId = await TryGetCurrentUserIdAsync().ConfigureAwait(false);
        var userLookupMs = phaseStopwatch.ElapsedMilliseconds;

        // Order by last activity using UsageEvents (indexed by ProjectId + Created).
        phaseStopwatch.Restart();
        // P2: a project is listed only when the caller holds a ProjectUserRole
        // row for it (D1: global Admin gets no bypass). Without access
        // services (direct test construction) the historical unfiltered list
        // is preserved.
        IQueryable<ProjectUserRole> callerRoleRows = currentUserId.HasValue
            ? context.ProjectUserRoles.Where(r => r.UserId == currentUserId.Value)
            : context.ProjectUserRoles.Where(r => r.UserId == Guid.Empty);

        var projects = await (
            from p in context.Projects
            where !p.Deleted && !p.IsSystemProject
            join pur in callerRoleRows on p.Id equals pur.ProjectId into purJoin
            from pur in purJoin.DefaultIfEmpty()
            where pur != null || IsUnitTestMode
            join ue in
                (
                    from e in context.UsageEvents
                    where e.ProjectId != null
                    group e by e.ProjectId into g
                    select new { ProjectId = g.Key!.Value, LastActivity = (DateTime?)g.Max(x => x.Created) }
                )
                on p.Id equals ue.ProjectId into ueLeft
            from ue in ueLeft.DefaultIfEmpty()
            orderby (ue.LastActivity ?? p.Created) descending
            select new
            {
                p.Id,
                p.Title,
                p.Description,
                p.Created,
                p.HomePageContentFileId,
                p.TeamId
            }
        ).ToListAsync();

        var teamNames = new Dictionary<Guid, string>();
        var teamIds = projects.Select(p => p.TeamId).Distinct().ToList();
        if (teamIds.Count > 0)
        {
            teamNames = await context.Teams
                .AsNoTracking()
                .Where(t => teamIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name)
                .ConfigureAwait(false);
        }

        var callerRoles = new Dictionary<Guid, ProjectRole>();
        if (currentUserId.HasValue)
        {
            callerRoles = await context.ProjectUserRoles
                .AsNoTracking()
                .Where(r => r.UserId == currentUserId.Value)
                .ToDictionaryAsync(r => r.ProjectId, r => r.Role)
                .ConfigureAwait(false);
        }
        var projectsQueryMs = phaseStopwatch.ElapsedMilliseconds;

        if (projects.Count == 0)
        {
            _logger.LogInformation(
                "GetProjectsAsync timing: userLookupMs={UserLookupMs}, projectsQueryMs={ProjectsQueryMs}, enrichmentMs={EnrichmentMs}, totalMs={TotalMs}, projectCount=0",
                userLookupMs, projectsQueryMs, 0, totalStopwatch.ElapsedMilliseconds);
            return [];
        }

        phaseStopwatch.Restart();
        var enrichmentMs = phaseStopwatch.ElapsedMilliseconds;

        _logger.LogInformation(
            "GetProjectsAsync timing: userLookupMs={UserLookupMs}, projectsQueryMs={ProjectsQueryMs}, enrichmentMs={EnrichmentMs}, totalMs={TotalMs}, projectCount={ProjectCount}",
            userLookupMs, projectsQueryMs, enrichmentMs, totalStopwatch.ElapsedMilliseconds, projects.Count);

        return projects.Select(p => new ProjectDto(
            p.Id,
            p.Title,
            p.Description,
            p.Created,
            p.HomePageContentFileId,
            true,
            p.TeamId,
            teamNames.TryGetValue(p.TeamId, out var teamName) ? teamName : null,
            callerRoles.TryGetValue(p.Id, out var callerRole) ? callerRole : null
        )).ToList();
    }

    public async Task<ProjectDto?> UpdateProjectAsync(Guid projectId, UpdateProjectDto updateProjectDto)
    {
        await EnsureAsync(projectId, ProjectRole.Contributor).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var project = await context.Projects
            .FirstOrDefaultAsync(p => p.Id == projectId);

        if (project == null)
            return null;

        if (!string.IsNullOrWhiteSpace(updateProjectDto.Title))
        {
            var nextSlug = await GenerateUniqueProjectSlugAsync(context, updateProjectDto.Title, projectId);
            if (!string.Equals(project.Slug, nextSlug, StringComparison.Ordinal))
            {
                var oldRoot = _pathResolver.GetProjectRootPath(projectId);
                project.Slug = nextSlug;
                _pathResolver.InvalidateProject(projectId);
                var newRoot = _pathResolver.GetProjectRootPath(projectId);

                if (Directory.Exists(oldRoot) && !string.Equals(oldRoot, newRoot, StringComparison.OrdinalIgnoreCase))
                {
                    if (Directory.Exists(newRoot))
                    {
                        throw new InvalidOperationException($"Cannot rename project folder to '{newRoot}' because it already exists.");
                    }

                    Directory.Move(oldRoot, newRoot);
                }
            }

            project.Title = updateProjectDto.Title;
        }
        project.Description = updateProjectDto.Description ?? project.Description;
        await context.SaveChangesAsync();

        return ToProjectDto(project);
    }

    public async Task<bool> DeleteProjectAsync(Guid projectId)
    {
        if (!IsUnitTestMode)
        {
            await ProjectAccessEnforcement.EnsureProjectDeleteAsync(_teamAccessService, _currentUserService, projectId).ConfigureAwait(false);
        }

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var project = await context.Projects
            .Include(p => p.Notebooks)
            .Include(p => p.ContentFiles)
            .Include(p => p.Folders)
            .Include(p => p.ExternalAuths)
            .Include(p => p.Links)
            .Include(p => p.SemiStructuredDatas)
            .FirstOrDefaultAsync(p => p.Id == projectId);

        if (project == null)
            return false;

        // Single-user deployment behavior: always hard-delete and clean up filesystem.
        var projectRoot = _pathResolver.GetProjectRootPath(project.Id);
        if (Directory.Exists(projectRoot))
        {
            try
            {
                Directory.Delete(projectRoot, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete project root at {ProjectRoot}", projectRoot);
            }
        }

        // Shared working folders die with their project (D2/G2): delete
        // projects/shared/{projectId}/ so orphaned shared bytes cannot exist.
        // DB rows cascade via the SharedWorkingFolders.ProjectId FK.
        var sharedRoot = _pathResolver.GetProjectSharedRoot(project.Id);
        if (Directory.Exists(sharedRoot))
        {
            try
            {
                Directory.Delete(sharedRoot, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete shared working folders root at {SharedRoot}", sharedRoot);
            }
        }

        // Remove publications tied to this project's notebooks first:
        // FK_PublishedGuides_Notebooks_NotebookId is Restrict (no cascade), and
        // publishing stays the notebook's decision, so unlink rather than cascade.
        // Mirrors NotebookService.DeleteAsync: active publications block deletion.
        var publishedGuides = await context.PublishedGuides
            .Where(pg => project.Notebooks.Select(n => n.Id).Contains(pg.NotebookId))
            .ToListAsync();

        if (publishedGuides.Any(pg => pg.Active))
        {
            throw new InvalidOperationException(
                "Cannot delete project {ProjectId}: notebook(s) are attached to active published guides. Deactivate the published guide(s) first."
                    .Replace("{ProjectId}", projectId.ToString()));
        }

        if (publishedGuides.Count > 0)
        {
            context.PublishedGuides.RemoveRange(publishedGuides);
        }

        context.Notebooks.RemoveRange(project.Notebooks);
        context.ContentFiles.RemoveRange(project.ContentFiles);
        context.ProjectFolders.RemoveRange(project.Folders);
        context.ProjectExternalAuths.RemoveRange(project.ExternalAuths);
        context.Links.RemoveRange(project.Links);
        context.SemiStructuredProjectDatas.RemoveRange(project.SemiStructuredDatas);
        context.Projects.Remove(project);
        await context.SaveChangesAsync();
        _pathResolver.InvalidateProject(project.Id);
        return true;
    }

    private static async Task<Guid> EnsureUnitTestFixtureTeamAsync(ApplicationDbContext context)
    {
        var existing = await context.Teams
            .AsNoTracking()
            .Where(team => team.Name == UnitTestFixtureTeamName)
            .Select(team => team.Id)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        if (existing != Guid.Empty)
        {
            return existing;
        }

        var teamId = Guid.NewGuid();
        context.Teams.Add(new DataModel.Models.Team
        {
            Id = teamId,
            Name = UnitTestFixtureTeamName,
            CreatedByUserId = null,
            Created = DateTime.UtcNow
        });
        await context.SaveChangesAsync().ConfigureAwait(false);
        return teamId;
    }

    public async Task<ProjectDto?> CopyProjectAsync(Guid projectId)
    {
        await EnsureAsync(projectId, ProjectRole.Contributor).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var strategy = context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            // Use database transaction for atomicity
            using var transaction = await context.Database.BeginTransactionAsync();
            try
            {
                var sourceProject = await context.Projects
                .Include(p => p.Notebooks)
                    .ThenInclude(n => n.NotebookLinks)
                .Include(p => p.Notebooks)
                    .ThenInclude(n => n.NotebookSemiStructuredDatas)
                .Include(p => p.Notebooks)
                    .ThenInclude(n => n.Guide)
                .Include(p => p.Notebooks)
                    .ThenInclude(n => n.Conversations)
                        .ThenInclude(c => c.Messages)
                .Include(p => p.Notebooks)
                    .ThenInclude(n => n.NotebookFiles)
                .Include(p => p.ContentFiles)
                    .ThenInclude(cf => cf.Versions)
                        .ThenInclude(v => v.OriginVersion)
                .Include(p => p.ContentFiles)
                    .ThenInclude(cf => cf.Versions)
                        .ThenInclude(v => v.OriginNotebookFile)
                .Include(p => p.Links)
                .Include(p => p.SemiStructuredDatas)
                .Include(p => p.Folders)
                .Include(p => p.ExternalAuths)
                .Include(p => p.AssistantEnvironments)
                .FirstOrDefaultAsync(p => p.Id == projectId);

            if (sourceProject == null)
                return null;

            var newProject = new Project
            {
                Title = $"Copy of {sourceProject.Title}",
                Slug = await GenerateUniqueProjectSlugAsync(context, $"Copy of {sourceProject.Title}"),
                Description = sourceProject.Description,
                TeamId = sourceProject.TeamId
            };
            // Every project must belong to a team. The source is guaranteed to
            // have one (NOT NULL column); keep the guard as a tripwire.
            if (newProject.TeamId == Guid.Empty)
            {
                throw new InvalidOperationException("Cannot copy a project with no team.");
            }

            context.Projects.Add(newProject);
            await context.SaveChangesAsync();

            // Grant the copier Owner on the new project (CreateProjectAsync
            // does the same for creators). Without this row the copier has no
            // membership on their own copy and every gated endpoint 404s.
            var copierUserId = await TryGetCurrentUserIdAsync().ConfigureAwait(false);
            if (copierUserId.HasValue)
            {
                context.ProjectUserRoles.Add(new ProjectUserRole
                {
                    ProjectId = newProject.Id,
                    UserId = copierUserId.Value,
                    Role = ProjectRole.Owner
                });
                await context.SaveChangesAsync();
            }

            // Mirror CreateProjectAsync: every member of the project team is in
            // the new project, at the project role their membership grants in
            // this team. The copier stays Owner (the row above); existing rows
            // are left alone.
            if (copierUserId.HasValue)
            {
                var memberships = await context.TeamMemberships
                    .AsNoTracking()
                    .Where(membership => membership.TeamId == newProject.TeamId)
                    .ToListAsync()
                    .ConfigureAwait(false);
                foreach (var membership in memberships.Where(m => m.UserId != copierUserId.Value))
                {
                    var alreadyHasRow = await context.ProjectUserRoles
                        .AsNoTracking()
                        .AnyAsync(row => row.ProjectId == newProject.Id && row.UserId == membership.UserId)
                        .ConfigureAwait(false);
                    if (!alreadyHasRow)
                    {
                        context.ProjectUserRoles.Add(new ProjectUserRole
                        {
                            ProjectId = newProject.Id,
                            UserId = membership.UserId,
                            // Team and project roles share a taxonomy; map 1:1.
                            Role = (ProjectRole)membership.Role
                        });
                    }
                }

                await context.SaveChangesAsync();
            }

            // Copy folders first (maintain hierarchy)
            var folderMap = new Dictionary<Guid, ProjectFolder>();
            var rootFolders = sourceProject.Folders.Where(f => f.ParentFolderId == null).ToList();
            await CopyFoldersRecursively(context, sourceProject.Folders, newProject.Id, folderMap, null);

            // Copy content files with all versions and shadow data
            var contentFileMap = new Dictionary<Guid, ContentFile>();
            var contentFileVersionMap = new Dictionary<Guid, ContentFileVersion>();
            await CopyContentFilesWithVersionsAndShadows(context, sourceProject.ContentFiles, newProject.Id, folderMap, contentFileMap, contentFileVersionMap);

            // Copy links
            var linkMap = new Dictionary<Guid, Link>();
            foreach (var link in sourceProject.Links)
            {
                var newLink = new Link
                {
                    Url = link.Url,
                    ProjectId = newProject.Id
                };
                context.Links.Add(newLink);
                linkMap[link.Id] = newLink;
            }
            await context.SaveChangesAsync();

            // Copy semi-structured data
            var semiStructuredDataMap = new Dictionary<Guid, SemiStructuredProjectData>();
            foreach (var data in sourceProject.SemiStructuredDatas)
            {
                var newData = new SemiStructuredProjectData
                {
                    Placeholder = data.Placeholder,
                    ProjectId = newProject.Id
                };
                context.SemiStructuredProjectDatas.Add(newData);
                semiStructuredDataMap[data.Id] = newData;
            }
            await context.SaveChangesAsync();

            // Copy external auth configurations (per-provider overrides)
            foreach (var ea in sourceProject.ExternalAuths)
            {
                var newEa = new ProjectExternalAuth
                {
                    ProjectId = newProject.Id,
                    ProviderId = ea.ProviderId,
                    AuthType = ea.AuthType,
                    ClientId = ea.ClientId,
                    Tenant = ea.Tenant,
                    HeaderName = ea.HeaderName,
                    HeaderValue = ea.HeaderValue
                };
                context.ProjectExternalAuths.Add(newEa);
            }
            await context.SaveChangesAsync();

            // Copy project-bounded guide/assistant environment configurations.
            foreach (var environment in sourceProject.AssistantEnvironments)
            {
                context.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
                {
                    ProjectId = newProject.Id,
                    AssistantId = environment.AssistantId,
                    EnvironmentConfigJson = environment.EnvironmentConfigJson,
                    Created = DateTime.UtcNow
                });
            }
            await context.SaveChangesAsync();

            // Copy notebooks with conversations and files (single user only)
            var notebookMap = new Dictionary<Guid, Notebook>();
            var notebookFileMap = new Dictionary<Guid, NotebookFile>();
            await CopyNotebooksWithConversationsAndFiles(context, sourceProject.Notebooks, sourceProject.Id, newProject.Id, notebookMap, linkMap, semiStructuredDataMap, contentFileVersionMap, notebookFileMap);

            // Copy notebook links and semi-structured data associations
            foreach (var notebook in sourceProject.Notebooks)
            {
                var newNotebook = notebookMap[notebook.Id];

                foreach (var nl in notebook.NotebookLinks)
                {
                    if (linkMap.TryGetValue(nl.LinkId, out var newLink))
                    {
                        var newNl = new NotebookLink
                        {
                            NotebookId = newNotebook.Id,
                            LinkId = newLink.Id
                        };
                        context.NotebookLinks.Add(newNl);
                    }
                }

                foreach (var nsd in notebook.NotebookSemiStructuredDatas)
                {
                    if (semiStructuredDataMap.TryGetValue(nsd.SemiStructuredProjectDataId, out var newData))
                    {
                        var newNsd = new NotebookSemiStructuredData
                        {
                            NotebookId = newNotebook.Id,
                            SemiStructuredProjectDataId = newData.Id
                        };
                        context.NotebookSemiStructuredDatas.Add(newNsd);
                    }
                }
            }
            await context.SaveChangesAsync();

            // Copy project home page
            if (sourceProject.HomePageContentFileId.HasValue && contentFileMap.TryGetValue(sourceProject.HomePageContentFileId.Value, out var newHomePageFile))
            {
                newProject.HomePageContentFileId = newHomePageFile.Id;
            }

            // Save all changes before committing transaction
            await context.SaveChangesAsync();

            // Commit transaction
            await transaction.CommitAsync();

            var refreshedProject = await context.Projects
                .FirstOrDefaultAsync(p => p.Id == newProject.Id);

            return refreshedProject == null ? null : ToProjectDto(refreshedProject);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });
    }

    public async Task<bool> SetHomePageAsync(Guid projectId, Guid contentFileId)
    {
        await EnsureAsync(projectId, ProjectRole.Contributor).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);

        var project = await context.Projects.FirstOrDefaultAsync(p => p.Id == projectId && !p.Deleted);
        if (project == null)
            return false;

        project.HomePageContentFileId = contentFileId;
        await context.SaveChangesAsync();
        return true;
    }

    public async Task<bool> ClearHomePageAsync(Guid projectId)
    {
        await EnsureAsync(projectId, ProjectRole.Contributor).ConfigureAwait(false);

        using var scope = CreateDbScope();
        var context = GetDbContext(scope);
        
        var project = await context.Projects.FirstOrDefaultAsync(p => p.Id == projectId && !p.Deleted);
        if (project == null)
            return false;
            
        project.HomePageContentFileId = null;
        await context.SaveChangesAsync();
        return true;
    }

    private async Task CopyFoldersRecursively(ApplicationDbContext context, ICollection<ProjectFolder> sourceFolders, Guid newProjectId, Dictionary<Guid, ProjectFolder> folderMap, Guid? parentFolderId)
    {
        var foldersToProcess = sourceFolders.Where(f => f.ParentFolderId == parentFolderId).ToList();
        
        foreach (var sourceFolder in foldersToProcess)
        {
            var newFolder = new ProjectFolder
            {
                Name = sourceFolder.Name,
                RelativePath = sourceFolder.RelativePath,
                ProjectId = newProjectId,
                ParentFolderId = parentFolderId
            };
            
            context.ProjectFolders.Add(newFolder);
            await context.SaveChangesAsync();
            
            folderMap[sourceFolder.Id] = newFolder;
            
            // Recursively copy child folders
            await CopyFoldersRecursively(context, sourceFolders, newProjectId, folderMap, newFolder.Id);
        }
    }

    private async Task CopyContentFilesWithVersionsAndShadows(ApplicationDbContext context, ICollection<ContentFile> sourceFiles, Guid newProjectId, Dictionary<Guid, ProjectFolder> folderMap, Dictionary<Guid, ContentFile> contentFileMap, Dictionary<Guid, ContentFileVersion> contentFileVersionMap)
    {
        foreach (var sourceFile in sourceFiles)
        {
            var newContentFile = new ContentFile
            {
                FileName = sourceFile.FileName,
                Path = sourceFile.Path,
                RelativePath = sourceFile.RelativePath,
                FileSize = sourceFile.FileSize,
                ContentType = sourceFile.ContentType,
                ProjectId = newProjectId,
                FolderId = sourceFile.FolderId.HasValue && folderMap.TryGetValue(sourceFile.FolderId.Value, out var newFolder) ? newFolder.Id : null,
                LatestVersion = sourceFile.LatestVersion,
                IsSnapshot = sourceFile.IsSnapshot
            };
            
            // Generate DocumentId after creation
            newContentFile.GenerateDocumentId();
            
            context.ContentFiles.Add(newContentFile);
            await context.SaveChangesAsync();
            contentFileMap[sourceFile.Id] = newContentFile;

            // Copy all versions
            foreach (var sourceVersion in sourceFile.Versions)
            {
                var newVersion = new ContentFileVersion
                {
                    ContentFileId = newContentFile.Id,
                    VersionNumber = sourceVersion.VersionNumber,
                    FileName = sourceVersion.FileName,
                    ContentHash = sourceVersion.ContentHash,
                    StoragePath = sourceVersion.StoragePath,
                    OriginalRelativePath = sourceVersion.OriginalRelativePath,
                    OriginalFolderId = sourceVersion.OriginalFolderId.HasValue && folderMap.TryGetValue(sourceVersion.OriginalFolderId.Value, out var newOriginalFolder) ? newOriginalFolder.Id : null,
                    Path = sourceVersion.Path,
                    RelativePath = sourceVersion.RelativePath,
                    FileSize = sourceVersion.FileSize,
                    ContentType = sourceVersion.ContentType,
                    Indexed = sourceVersion.Indexed,
                    FromNotebook = sourceVersion.FromNotebook,
                    OriginNotebookId = sourceVersion.OriginNotebookId,
                    OriginNotebookFileId = sourceVersion.OriginNotebookFileId
                };
                
                context.ContentFileVersions.Add(newVersion);
                await context.SaveChangesAsync();
                contentFileVersionMap[sourceVersion.Id] = newVersion;
            }

            // Copy markdown shadows for the latest version
            var latestVersion = sourceFile.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
            if (latestVersion != null && contentFileVersionMap.TryGetValue(latestVersion.Id, out var newLatestVersion))
            {
                var sourceShadow = await context.ContentFileMarkdownShadows
                    .FirstOrDefaultAsync(s => s.OriginalContentFileVersionId == latestVersion.Id);
                
                if (sourceShadow != null)
                {
                    var newShadow = new ContentFileMarkdownShadow
                    {
                        OriginalContentFileVersionId = newLatestVersion.Id,
                        ContentHash = sourceShadow.ContentHash,
                        StoragePath = sourceShadow.StoragePath,
                        FileSize = sourceShadow.FileSize,
                        Status = sourceShadow.Status,
                        ErrorMessage = sourceShadow.ErrorMessage,
                        ProcessedAt = sourceShadow.ProcessedAt,
                        IsIndexed = sourceShadow.IsIndexed
                    };
                    
                    context.ContentFileMarkdownShadows.Add(newShadow);
                }
            }
        }
        
        await context.SaveChangesAsync();
    }

    private async Task CopyNotebooksWithConversationsAndFiles(ApplicationDbContext context, ICollection<Notebook> sourceNotebooks, Guid sourceProjectId, Guid newProjectId, Dictionary<Guid, Notebook> notebookMap, Dictionary<Guid, Link> linkMap, Dictionary<Guid, SemiStructuredProjectData> semiStructuredDataMap, Dictionary<Guid, ContentFileVersion> contentFileVersionMap, Dictionary<Guid, NotebookFile> notebookFileMap)
    {
        foreach (var sourceNotebook in sourceNotebooks)
        {
            var newNotebook = new Notebook
            {
                Title = sourceNotebook.Title,
                Slug = await GenerateUniqueNotebookSlugAsync(context, newProjectId, sourceNotebook.Title),
                Description = sourceNotebook.Description,
                ProjectId = newProjectId,
                GuideId = sourceNotebook.GuideId,
                SourceNotebookId = sourceNotebook.Id // Track the source for template initialization
            };
            
            context.Notebooks.Add(newNotebook);
            await context.SaveChangesAsync();
            notebookMap[sourceNotebook.Id] = newNotebook;

            // Copy conversations (single user only - reassign all messages to current user)
            foreach (var sourceConversation in sourceNotebook.Conversations)
            {
                var newConversation = new NotebookConversation
                {
                    Title = sourceConversation.Title,
                    Summary = sourceConversation.Summary,
                    NotebookId = newNotebook.Id
                };
                
                context.NotebookConversations.Add(newConversation);
                await context.SaveChangesAsync();

                // Copy conversation turns first (if any exist)
                var turnMap = new Dictionary<(Guid, int), ConversationTurn>();
                if (sourceConversation.Turns.Any())
                {
                    foreach (var sourceTurn in sourceConversation.Turns.OrderBy(t => t.TurnIndex))
                    {
                        var newTurn = new ConversationTurn
                        {
                            NotebookConversationId = newConversation.Id,
                            TurnIndex = sourceTurn.TurnIndex,
                            AssistantName = sourceTurn.AssistantName,
                            ModelDeploymentId = sourceTurn.ModelDeploymentId,
                            Instructions = sourceTurn.Instructions,
                            ChatRunOutputJson = sourceTurn.ChatRunOutputJson,
                            UsageJson = sourceTurn.UsageJson,
                            FilesCreated = sourceTurn.FilesCreated,
                            FilesModified = sourceTurn.FilesModified,
                            WorkingDirectory = sourceTurn.WorkingDirectory
                        };
                        
                        context.ConversationTurns.Add(newTurn);
                        turnMap[(sourceTurn.NotebookConversationId, sourceTurn.TurnIndex)] = newTurn;
                    }
                    await context.SaveChangesAsync();
                }

                // Copy messages, reassigning all to current user
                // First, collect all unique turn indices from messages
                var messageTurnIndices = sourceConversation.Messages
                    .Where(m => m.TurnIndex > 0)
                    .Select(m => m.TurnIndex)
                    .Distinct()
                    .ToList();

                // Create any missing turns for messages
                foreach (var turnIndex in messageTurnIndices)
                {
                    if (!turnMap.ContainsKey((newConversation.Id, turnIndex)))
                    {
                        var defaultTurn = new ConversationTurn
                        {
                            NotebookConversationId = newConversation.Id,
                            TurnIndex = turnIndex,
                            AssistantName = "Unknown",
                            Instructions = "Copied from template"
                        };
                        
                        context.ConversationTurns.Add(defaultTurn);
                        turnMap[(newConversation.Id, turnIndex)] = defaultTurn;
                    }
                }

                // Save any new turns before creating messages
                if (messageTurnIndices.Any())
                {
                    await context.SaveChangesAsync();
                }

                // Now create the messages
                foreach (var sourceMessage in sourceConversation.Messages.OrderBy(m => m.Created))
                {
                    var newMessage = new NotebookConversationMessage
                    {
                        Content = UpdateContentUrls(sourceMessage.Content, sourceProjectId, newProjectId, sourceNotebook.Id, newNotebook.Id),
                        Role = sourceMessage.Role,
                        NotebookConversationId = newConversation.Id,
                        UserId = Guid.Empty,
                        AssistantName = sourceMessage.AssistantName,
                        ModelDeploymentId = sourceMessage.ModelDeploymentId,
                        ToolCalls = sourceMessage.ToolCalls,
                        FunctionName = sourceMessage.FunctionName,
                        ToolCallId = sourceMessage.ToolCallId,
                        TurnIndex = sourceMessage.TurnIndex,
                        MessageSequence = sourceMessage.MessageSequence,
                        MessageContentType = sourceMessage.MessageContentType,
                        IsEdited = sourceMessage.IsEdited,
                        LastEditedByUserId = sourceMessage.LastEditedByUserId,
                        LastEditedAt = sourceMessage.LastEditedAt,
                        IsStreaming = sourceMessage.IsStreaming
                    };
                    
                    context.NotebookConversationMessages.Add(newMessage);
                }
            }
            
            // Copy notebook files (both database records and physical files)
            CopyNotebookFiles(context, sourceNotebook.NotebookFiles, newNotebook, contentFileVersionMap, notebookFileMap);
            
            // Copy notebook home page
            if (sourceNotebook.HomePageFileId.HasValue && notebookFileMap.TryGetValue(sourceNotebook.HomePageFileId.Value, out var newHomePageFile))
            {
                newNotebook.HomePageFileId = newHomePageFile.Id;
            }
            
            await context.SaveChangesAsync();
        }
    }

    private void CopyNotebookFiles(ApplicationDbContext context, ICollection<NotebookFile> sourceFiles, Notebook newNotebook, Dictionary<Guid, ContentFileVersion> contentFileVersionMap, Dictionary<Guid, NotebookFile> notebookFileMap)
    {
        var storagePath = _configuration["FileStorage:Path"] ?? throw new InvalidOperationException("FileStorage:Path is not configured");
        
        foreach (var sourceFile in sourceFiles)
        {
            // Create database record
            var newNotebookFile = new NotebookFile
            {
                NotebookId = newNotebook.Id,
                RelativePath = sourceFile.RelativePath,
                FileSize = sourceFile.FileSize,
                LastModifiedUtc = sourceFile.LastModifiedUtc,
                FileHash = sourceFile.FileHash,
                OriginContentFileVersionId = sourceFile.OriginContentFileVersionId.HasValue && contentFileVersionMap.TryGetValue(sourceFile.OriginContentFileVersionId.Value, out var newVersion) ? newVersion.Id : null
            };
            
            // Generate DocumentId after setting the properties
            newNotebookFile.GenerateDocumentId(newNotebook.Id);
            
            context.NotebookFiles.Add(newNotebookFile);
            notebookFileMap[sourceFile.Id] = newNotebookFile;
            
            // Copy physical file
            var sourceProjectId = sourceFile.Notebook.ProjectId;
            var sourceNotebookId = sourceFile.NotebookId;
            
            var sourceFilePath = Path.Combine(_pathResolver.GetNotebookRootPath(sourceProjectId, sourceNotebookId), sourceFile.RelativePath.Replace("/", Path.DirectorySeparatorChar.ToString()));
            var destFilePath = Path.Combine(_pathResolver.GetNotebookRootPath(newNotebook.ProjectId, newNotebook.Id), sourceFile.RelativePath.Replace("/", Path.DirectorySeparatorChar.ToString()));
            
            // Create destination directory if it doesn't exist
            var destDirectory = Path.GetDirectoryName(destFilePath);
            if (!string.IsNullOrEmpty(destDirectory) && !Directory.Exists(destDirectory))
            {
                Directory.CreateDirectory(destDirectory);
            }
            
            // Copy the file if it exists
            if (File.Exists(sourceFilePath))
            {
                File.Copy(sourceFilePath, destFilePath, overwrite: true);
            }
        }
    }

    /// <summary>
    /// Updates URLs in message content to point to the new project and notebook
    /// </summary>
    private static string UpdateContentUrls(string content, Guid sourceProjectId, Guid newProjectId, Guid sourceNotebookId, Guid newNotebookId)
    {
        if (string.IsNullOrEmpty(content))
            return content;

        // Pattern to match URLs like: /api/projects/{projectId}/notebooks/{notebookId}/files/content?path=...
        var urlPattern = $@"/api/projects/{sourceProjectId}/notebooks/{sourceNotebookId}/files/content";
        var replacement = $"/api/projects/{newProjectId}/notebooks/{newNotebookId}/files/content";
        
        return content.Replace(urlPattern, replacement);
    }

    private static async Task<string> GenerateUniqueProjectSlugAsync(ApplicationDbContext context, string title, Guid? excludeProjectId = null)
    {
        var baseSlug = SlugGenerator.Generate(title);
        var slug = baseSlug;
        var suffix = 2;

        while (await context.Projects.AnyAsync(p => p.Slug == slug && (!excludeProjectId.HasValue || p.Id != excludeProjectId.Value)))
        {
            slug = SlugGenerator.AddNumericSuffix(baseSlug, suffix++);
        }

        return slug;
    }

    private static async Task<string> GenerateUniqueNotebookSlugAsync(ApplicationDbContext context, Guid projectId, string title, Guid? excludeNotebookId = null)
    {
        var baseSlug = SlugGenerator.Generate(title);
        var slug = baseSlug;
        var suffix = 2;

        while (await context.Notebooks.AnyAsync(n => n.ProjectId == projectId && n.Slug == slug && (!excludeNotebookId.HasValue || n.Id != excludeNotebookId.Value)))
        {
            slug = SlugGenerator.AddNumericSuffix(baseSlug, suffix++);
        }

        return slug;
    }
}