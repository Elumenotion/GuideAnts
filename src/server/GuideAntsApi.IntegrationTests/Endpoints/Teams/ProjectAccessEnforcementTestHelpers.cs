using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;

namespace GuideAntsApi.IntegrationTests.Endpoints.Teams;

/// <summary>
/// Seeding helpers for P2 enforcement tests. The synthetic JWTs used by the
/// integration harness carry no DB-backed user row, so a caller must be
/// seeded (User + UserRole) before <see cref="GuideAntsApi.Services.Auth.ICurrentUserService"/>
/// resolves them, and every project they should see needs a ProjectUserRole
/// row. <see cref="BaseIntegrationTest.CleanDatabaseAsync"/> does not delete
/// Users/Teams/memberships, so seeded rows persist across tests within a
/// class; use unique emails per test.
/// </summary>
internal static class ProjectAccessEnforcementTestHelpers
{
    public static async Task<User> SeedUserAsync(
        IServiceProvider services, string email, Role role, string? name = null)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var user = new User
        {
            Id = Guid.NewGuid(),
            Name = name ?? email,
            Email = email,
            ApprovedAt = DateTime.UtcNow
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.UserRoles.Add(new UserRole { UserId = user.Id, Role = role });
        await db.SaveChangesAsync();
        return user;
    }

    public static async Task<GuideAntsApi.DataModel.Models.Team> SeedTeamAsync(
        IServiceProvider services, Guid createdByUserId, string name)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var team = new GuideAntsApi.DataModel.Models.Team { Name = name, CreatedByUserId = createdByUserId };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    public static async Task SeedTeamMembershipAsync(
        IServiceProvider services, Guid teamId, Guid userId, TeamRole role)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    public static async Task<Project> SeedProjectAsync(
        IServiceProvider services, string title, Guid? teamId = null)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Title = title,
            Slug = $"p2-{Guid.NewGuid():N}",
            Description = string.Empty,
            TeamId = teamId,
            Created = DateTime.UtcNow
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    public static async Task SeedProjectRoleAsync(
        IServiceProvider services, Guid projectId, Guid userId, ProjectRole role)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.ProjectUserRoles.Add(new ProjectUserRole { ProjectId = projectId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    public static async Task<Notebook> SeedNotebookAsync(
        IServiceProvider services, Guid projectId, Guid guideId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notebook = new Notebook
        {
            Id = Guid.NewGuid(),
            Title = $"nb-{Guid.NewGuid():N}",
            Slug = $"nb-{Guid.NewGuid():N}",
            ProjectId = projectId,
            GuideId = guideId,
            Created = DateTime.UtcNow
        };
        db.Notebooks.Add(notebook);
        await db.SaveChangesAsync();
        return notebook;
    }

    public static async Task<NotebookConversation> SeedConversationAsync(
        IServiceProvider services, Guid notebookId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var conversation = new NotebookConversation { NotebookId = notebookId, Title = $"conv-{Guid.NewGuid():N}" };
        db.NotebookConversations.Add(conversation);
        await db.SaveChangesAsync();
        return conversation;
    }

    public static async Task<ContentFile> SeedContentFileAsync(
        IServiceProvider services, Guid projectId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var file = new ContentFile
        {
            Id = Guid.NewGuid(),
            FileName = $"file-{Guid.NewGuid():N}.txt",
            Path = $"file-{Guid.NewGuid():N}.txt",
            ProjectId = projectId
        };
        db.ContentFiles.Add(file);
        await db.SaveChangesAsync();
        return file;
    }

    public static async Task<ProjectFolder> SeedFolderAsync(
        IServiceProvider services, Guid projectId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var folder = new ProjectFolder
        {
            Id = Guid.NewGuid(),
            Name = $"folder-{Guid.NewGuid():N}",
            RelativePath = $"folder-{Guid.NewGuid():N}",
            ProjectId = projectId
        };
        db.ProjectFolders.Add(folder);
        await db.SaveChangesAsync();
        return folder;
    }

    public static async Task<Link> SeedLinkAsync(
        IServiceProvider services, Guid projectId)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var link = new Link { Id = Guid.NewGuid(), Url = "https://example.com", ProjectId = projectId };
        db.Links.Add(link);
        await db.SaveChangesAsync();
        return link;
    }

    public static async Task<Guid> GetDefaultGuideIdAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Assistants
            .Where(a => a.Kind == AssistantKind.Guide && a.IsActive)
            .Select(a => a.Id)
            .FirstAsync();
    }
}
