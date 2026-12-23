using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Moq;
using Team = GuideAntsApi.DataModel.Models.Team;

namespace GuideAntsApi.Tests.Services.Team;

[TestClass]
public sealed class TeamAccessServiceTests
{
    private static ApplicationDbContext CreateDbContext()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"team-access-{Guid.NewGuid():N}");
        return new ApplicationDbContext(options);
    }

    private static TeamAccessService CreateService(ApplicationDbContext db, Guid currentUserId)
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser
            .Setup(x => x.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrentUserContext(
                currentUserId, "Test User", "test@guideants.local", Role.Admin,
                false, Guid.NewGuid(), DateTime.UtcNow));
        return new TeamAccessService(db, currentUser.Object);
    }

    private static async Task<User> SeedUserAsync(ApplicationDbContext db, string email)
    {
        var user = new User { Name = email, Email = email, ApprovedAt = DateTime.UtcNow };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static async Task<GuideAntsApi.DataModel.Models.Team> SeedTeamAsync(ApplicationDbContext db, Guid createdByUserId, string name = "Team")
    {
        var team = new GuideAntsApi.DataModel.Models.Team { Name = name, CreatedByUserId = createdByUserId };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    private static async Task SeedMembershipAsync(ApplicationDbContext db, Guid teamId, Guid userId, TeamRole role)
    {
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    private static async Task<Project> SeedProjectAsync(ApplicationDbContext db, string slug = "project")
    {
        var project = new Project { TeamId = Guid.NewGuid(),  Title = slug, Slug = slug, Description = string.Empty  };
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
    public async Task GetTeamRoleAsync_returns_owner_member_and_null()
    {
        await using var db = CreateDbContext();
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var team = await SeedTeamAsync(db, owner.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var service = CreateService(db, owner.Id);

        (await service.GetTeamRoleAsync(owner.Id, team.Id)).Should().Be(TeamRole.Owner);
        (await service.GetTeamRoleAsync(member.Id, team.Id)).Should().Be(TeamRole.Contributor);
        (await service.GetTeamRoleAsync(outsider.Id, team.Id)).Should().BeNull();
    }

    [TestMethod]
    public async Task IsTeamOwnerAsync_is_false_for_member_and_non_member()
    {
        await using var db = CreateDbContext();
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var team = await SeedTeamAsync(db, owner.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var service = CreateService(db, owner.Id);

        (await service.IsTeamOwnerAsync(owner.Id, team.Id)).Should().BeTrue();
        (await service.IsTeamOwnerAsync(member.Id, team.Id)).Should().BeFalse();
        (await service.IsTeamOwnerAsync(outsider.Id, team.Id)).Should().BeFalse();
        (await service.HasTeamAccessAsync(member.Id, team.Id)).Should().BeTrue();
        (await service.HasTeamAccessAsync(outsider.Id, team.Id)).Should().BeFalse();
    }

    [TestMethod]
    public async Task GetCurrentUserTeamsAsync_returns_only_the_current_users_teams()
    {
        await using var db = CreateDbContext();
        var user = await SeedUserAsync(db, "user@guideants.local");
        var other = await SeedUserAsync(db, "other@guideants.local");
        var ownTeam = await SeedTeamAsync(db, user.Id, "Mine");
        var otherTeam = await SeedTeamAsync(db, other.Id, "Theirs");
        await SeedMembershipAsync(db, ownTeam.Id, user.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, otherTeam.Id, other.Id, TeamRole.Owner);
        var service = CreateService(db, user.Id);

        var teams = await service.GetCurrentUserTeamsAsync();

        teams.Select(t => t.Id).Should().ContainSingle().Which.Should().Be(ownTeam.Id);
    }

    [TestMethod]
    public async Task GetProjectRoleAsync_and_HasProjectAccessAsync_cover_all_roles_and_no_row()
    {
        await using var db = CreateDbContext();
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var contributor = await SeedUserAsync(db, "contrib@guideants.local");
        var reader = await SeedUserAsync(db, "reader@guideants.local");
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var project = await SeedProjectAsync(db);
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, project.Id, contributor.Id, ProjectRole.Contributor);
        await SeedProjectRoleAsync(db, project.Id, reader.Id, ProjectRole.Reader);
        var service = CreateService(db, owner.Id);

        (await service.GetProjectRoleAsync(owner.Id, project.Id)).Should().Be(ProjectRole.Owner);
        (await service.GetProjectRoleAsync(contributor.Id, project.Id)).Should().Be(ProjectRole.Contributor);
        (await service.GetProjectRoleAsync(reader.Id, project.Id)).Should().Be(ProjectRole.Reader);
        (await service.GetProjectRoleAsync(outsider.Id, project.Id)).Should().BeNull();

        (await service.HasProjectAccessAsync(owner.Id, project.Id)).Should().BeTrue();
        (await service.HasProjectAccessAsync(reader.Id, project.Id)).Should().BeTrue();
        (await service.HasProjectAccessAsync(outsider.Id, project.Id)).Should().BeFalse();

        (await service.IsProjectOwnerAsync(owner.Id, project.Id)).Should().BeTrue();
        (await service.IsProjectOwnerAsync(contributor.Id, project.Id)).Should().BeFalse();
        (await service.IsProjectContributorOrOwnerAsync(contributor.Id, project.Id)).Should().BeTrue();
        (await service.IsProjectContributorOrOwnerAsync(reader.Id, project.Id)).Should().BeFalse();
    }

    [TestMethod]
    public async Task EnsureProjectAccessAsync_passes_for_sufficient_role()
    {
        await using var db = CreateDbContext();
        var user = await SeedUserAsync(db, "user@guideants.local");
        var project = await SeedProjectAsync(db);
        await SeedProjectRoleAsync(db, project.Id, user.Id, ProjectRole.Contributor);
        var service = CreateService(db, user.Id);

        await service.Invoking(s => s.EnsureProjectAccessAsync(user.Id, project.Id, ProjectRole.Contributor))
            .Should().NotThrowAsync();
        await service.Invoking(s => s.EnsureProjectAccessAsync(user.Id, project.Id, ProjectRole.Reader))
            .Should().NotThrowAsync();
    }

    [TestMethod]
    public async Task EnsureProjectAccessAsync_throws_NotFound_for_insufficient_role()
    {
        await using var db = CreateDbContext();
        var reader = await SeedUserAsync(db, "reader@guideants.local");
        var project = await SeedProjectAsync(db);
        await SeedProjectRoleAsync(db, project.Id, reader.Id, ProjectRole.Reader);
        var service = CreateService(db, reader.Id);

        await service.Invoking(s => s.EnsureProjectAccessAsync(reader.Id, project.Id, ProjectRole.Contributor))
            .Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task EnsureProjectAccessAsync_throws_NotFound_for_no_row()
    {
        await using var db = CreateDbContext();
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var project = await SeedProjectAsync(db);
        var service = CreateService(db, outsider.Id);

        await service.Invoking(s => s.EnsureProjectAccessAsync(outsider.Id, project.Id, ProjectRole.Reader))
            .Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task Global_admin_with_no_project_role_row_gets_no_project_access()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local");
        db.UserRoles.Add(new UserRole { UserId = admin.Id, Role = Role.Admin });
        await db.SaveChangesAsync();
        var project = await SeedProjectAsync(db);
        var service = CreateService(db, admin.Id);

        (await service.HasProjectAccessAsync(admin.Id, project.Id)).Should().BeFalse();
        (await service.GetProjectRoleAsync(admin.Id, project.Id)).Should().BeNull();
        await service.Invoking(s => s.EnsureProjectAccessAsync(admin.Id, project.Id, ProjectRole.Reader))
            .Should().ThrowAsync<NotFoundException>();
    }
}
