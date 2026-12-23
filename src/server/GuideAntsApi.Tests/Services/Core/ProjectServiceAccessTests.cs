using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using TeamModel = GuideAntsApi.DataModel.Models.Team;

namespace GuideAntsApi.Tests.Services.Core;

/// <summary>
/// P2 unit tests for ProjectService enforcement using the real
/// TeamAccessService against an in-memory context. The service is
/// constructed with the access services wired, so membership checks run.
/// </summary>
[TestClass]
public sealed class ProjectServiceAccessTests
{
    private static ApplicationDbContext CreateDbContext()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"project-access-{Guid.NewGuid():N}");
        return new ApplicationDbContext(options);
    }

    private static ProjectService CreateService(ApplicationDbContext db, Guid currentUserId, Role role)
    {
        var providerMock = new Mock<IServiceProvider>();
        providerMock.Setup(p => p.GetService(typeof(ApplicationDbContext))).Returns(db);
        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(providerMock.Object);
        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:Path"] = Path.GetTempPath() })
            .Build();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser
            .Setup(x => x.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrentUserContext(
                currentUserId, "Test User", "test@guideants.local", role,
                false, Guid.NewGuid(), DateTime.UtcNow));

        var teamAccess = new TeamAccessService(db, currentUser.Object);
        var pathResolver = new LegacyStoragePathResolver(config["FileStorage:Path"]!);
        return new ProjectService(
            scopeFactoryMock.Object, config, pathResolver, NullLogger<ProjectService>.Instance,
            currentUser.Object, teamAccess);
    }

    private static async Task<User> SeedUserAsync(ApplicationDbContext db, string email, Role role)
    {
        var user = new User { Name = email, Email = email, ApprovedAt = DateTime.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.UserRoles.Add(new UserRole { UserId = user.Id, Role = role });
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<TeamModel> SeedTeamAsync(ApplicationDbContext db, Guid createdByUserId)
    {
        var team = new TeamModel { Name = "Access Team", CreatedByUserId = createdByUserId };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    private static async Task SeedMembershipAsync(ApplicationDbContext db, Guid teamId, Guid userId, TeamRole role)
    {
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    private static async Task<Project> SeedProjectAsync(ApplicationDbContext db, Guid teamId, string slug = "project")
    {
        var project = new Project { Title = slug, Slug = slug, Description = string.Empty, TeamId = teamId };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project;
    }

    private static async Task SeedProjectRoleAsync(ApplicationDbContext db, Guid projectId, Guid userId, ProjectRole role)
    {
        db.ProjectUserRoles.Add(new ProjectUserRole { ProjectId = projectId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task GetProjectsAsync_filters_to_caller_memberships()
    {
        await using var db = CreateDbContext();
        var member = await SeedUserAsync(db, "member@guideants.local", Role.Contributor);
        var other = await SeedUserAsync(db, "other@guideants.local", Role.Contributor);
        var mineTeam = await SeedTeamAsync(db, member.Id);
        var theirsTeam = await SeedTeamAsync(db, other.Id);
        var mine = await SeedProjectAsync(db, teamId: mineTeam.Id, slug: "mine");
        var theirs = await SeedProjectAsync(db, teamId: theirsTeam.Id, slug: "theirs");
        await SeedProjectRoleAsync(db, mine.Id, member.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, theirs.Id, other.Id, ProjectRole.Owner);

        var service = CreateService(db, member.Id, Role.Contributor);
        var projects = (await service.GetProjectsAsync()).ToList();

        projects.Select(p => p.Id).Should().ContainSingle().Which.Should().Be(mine.Id);
        projects[0].UserRole.Should().Be(ProjectRole.Owner);
    }

    [TestMethod]
    public async Task GetProjectAsync_throws_404_for_non_member()
    {
        await using var db = CreateDbContext();
        var owner = await SeedUserAsync(db, "owner@guideants.local", Role.Contributor);
        var outsider = await SeedUserAsync(db, "outsider@guideants.local", Role.Contributor);
        var ownerTeam = await SeedTeamAsync(db, owner.Id);
        var project = await SeedProjectAsync(db, ownerTeam.Id);
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);

        var service = CreateService(db, outsider.Id, Role.Contributor);
        var act = () => service.GetProjectAsync(project.Id);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task UpdateProjectAsync_throws_404_for_reader()
    {
        await using var db = CreateDbContext();
        var reader = await SeedUserAsync(db, "reader@guideants.local", Role.Contributor);
        var readerTeam = await SeedTeamAsync(db, reader.Id);
        var project = await SeedProjectAsync(db, readerTeam.Id);
        await SeedProjectRoleAsync(db, project.Id, reader.Id, ProjectRole.Reader);

        var service = CreateService(db, reader.Id, Role.Contributor);
        var act = () => service.UpdateProjectAsync(project.Id, new UpdateProjectDto("Nope", "Nope"));
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task CreateProjectAsync_inserts_caller_as_owner()
    {
        await using var db = CreateDbContext();
        var user = await SeedUserAsync(db, "creator@guideants.local", Role.Contributor);
        var team = await SeedTeamAsync(db, user.Id);
        await SeedMembershipAsync(db, team.Id, user.Id, TeamRole.Owner);

        var service = CreateService(db, user.Id, Role.Contributor);
        var created = await service.CreateProjectAsync(new CreateProjectDto("New Project", "desc", team.Id));

        created.TeamId.Should().Be(team.Id);
        created.UserRole.Should().Be(ProjectRole.Owner);
        (await db.ProjectUserRoles.SingleAsync(r => r.ProjectId == created.Id)).Role.Should().Be(ProjectRole.Owner);
    }

    [TestMethod]
    public async Task CreateProjectAsync_rejects_global_reader_and_non_member()
    {
        await using var db = CreateDbContext();
        var creator = await SeedUserAsync(db, "creator2@guideants.local", Role.Contributor);
        var team = await SeedTeamAsync(db, creator.Id);
        await SeedMembershipAsync(db, team.Id, creator.Id, TeamRole.Owner);

        var reader = await SeedUserAsync(db, "reader2@guideants.local", Role.Reader);
        await SeedMembershipAsync(db, team.Id, reader.Id, TeamRole.Contributor);
        var readerService = CreateService(db, reader.Id, Role.Reader);
        await ((Func<Task>)(() => readerService.CreateProjectAsync(new CreateProjectDto("X", "d", team.Id))))
            .Should().ThrowAsync<NotFoundException>();

        var nonMember = await SeedUserAsync(db, "nonmember@guideants.local", Role.Contributor);
        var nonMemberService = CreateService(db, nonMember.Id, Role.Contributor);
        await ((Func<Task>)(() => nonMemberService.CreateProjectAsync(new CreateProjectDto("X", "d", team.Id))))
            .Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task DeleteProjectAsync_allows_global_admin_without_membership()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var adminTeam = await SeedTeamAsync(db, admin.Id);
        var project = await SeedProjectAsync(db, adminTeam.Id);

        var service = CreateService(db, admin.Id, Role.Admin);
        (await service.DeleteProjectAsync(project.Id)).Should().BeTrue();
    }
}
