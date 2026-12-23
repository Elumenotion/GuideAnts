using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GuideAntsApi.Tests.Services.Team;

[TestClass]
public sealed class AdminTeamServiceTests
{
    private static ApplicationDbContext CreateDbContext()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"admin-team-{Guid.NewGuid():N}");
        return new ApplicationDbContext(options);
    }

    private static AdminTeamService CreateService(ApplicationDbContext db, Mock<IProjectService>? projectService = null)
        => new(db, (projectService ?? new Mock<IProjectService>()).Object);

    private static async Task<User> SeedUserAsync(
        ApplicationDbContext db,
        string email,
        Role role = Role.Contributor,
        bool approved = true)
    {
        var user = new User
        {
            Name = email,
            Email = email,
            ApprovedAt = approved ? DateTime.UtcNow : null
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        db.UserRoles.Add(new UserRole { UserId = user.Id, Role = role });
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

    private static async Task<Project> SeedProjectAsync(ApplicationDbContext db, Guid teamId, string slug)
    {
        var project = new Project
        {
            Title = slug,
            Slug = slug,
            Description = string.Empty,
            TeamId = teamId,
            Created = DateTime.UtcNow
        };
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
    public async Task CreateTeamAsync_sets_created_by_and_adds_initial_owner()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var service = CreateService(db);

        var result = await service.CreateTeamAsync("Alpha", owner.Id, admin.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Name.Should().Be("Alpha");
        result.Value.CreatedByUserId.Should().Be(admin.Id);
        result.Value.Members.Should().ContainSingle()
            .Which.Should().Match<TeamMemberSummaryDto>(member => member.UserId == owner.Id && member.TeamRole == TeamRole.Owner);
        var stored = await db.Teams.SingleAsync();
        stored.CreatedByUserId.Should().Be(admin.Id);
    }

    [TestMethod]
    public async Task CreateTeamAsync_rejects_blank_name_and_unapproved_initial_owner()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var pending = await SeedUserAsync(db, "pending@guideants.local", Role.Pending, approved: false);
        var service = CreateService(db);

        var blank = await service.CreateTeamAsync("  ", null, admin.Id);
        blank.IsSuccess.Should().BeFalse();
        blank.Failure!.Error.Should().Be(AdminTeamOperationError.InvalidInput);

        var unapproved = await service.CreateTeamAsync("Beta", pending.Id, admin.Id);
        unapproved.IsSuccess.Should().BeFalse();
        unapproved.Failure!.Error.Should().Be(AdminTeamOperationError.InvalidState);
        (await db.Teams.CountAsync()).Should().Be(0);
    }

    [TestMethod]
    public async Task ListTeamsAsync_reports_member_and_project_counts()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var otherTeam = await SeedTeamAsync(db, admin.Id);
        await SeedProjectAsync(db, team.Id, "p-one");
        await SeedProjectAsync(db, team.Id, "p-two");
        await SeedProjectAsync(db, otherTeam.Id, "p-other");
        var service = CreateService(db);

        var teams = await service.ListTeamsAsync();

        teams.Should().HaveCount(2);
        teams.Single(s => s.TeamId == team.Id).Should().Match<TeamSummaryDto>(summary =>
            summary.TeamId == team.Id && summary.MemberCount == 2 && summary.ProjectCount == 2);
        teams.Single(s => s.TeamId == otherTeam.Id).Should().Match<TeamSummaryDto>(summary =>
            summary.TeamId == otherTeam.Id && summary.MemberCount == 0 && summary.ProjectCount == 1);
    }

    [TestMethod]
    public async Task RenameTeamAsync_updates_name_and_reports_missing_team()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var team = await SeedTeamAsync(db, admin.Id);
        var service = CreateService(db);

        var renamed = await service.RenameTeamAsync(team.Id, "Renamed");
        renamed.IsSuccess.Should().BeTrue();
        renamed.Value!.Name.Should().Be("Renamed");

        var missing = await service.RenameTeamAsync(Guid.NewGuid(), "Nope");
        missing.IsSuccess.Should().BeFalse();
        missing.Failure!.Error.Should().Be(AdminTeamOperationError.NotFound);
    }

    [TestMethod]
    public async Task AddMemberAsync_rejects_pending_user_and_duplicate_membership()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var pending = await SeedUserAsync(db, "pending@guideants.local", Role.Pending, approved: false);
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        var service = CreateService(db);

        var pendingResult = await service.AddMemberAsync(team.Id, pending.Id, TeamRole.Contributor);
        pendingResult.IsSuccess.Should().BeFalse();
        pendingResult.Failure!.Error.Should().Be(AdminTeamOperationError.InvalidState);

        var added = await service.AddMemberAsync(team.Id, member.Id, TeamRole.Contributor);
        added.IsSuccess.Should().BeTrue();
        added.Value!.Members.Should().Contain(candidate => candidate.UserId == member.Id && candidate.TeamRole == TeamRole.Contributor);

        var duplicate = await service.AddMemberAsync(team.Id, member.Id, TeamRole.Owner);
        duplicate.IsSuccess.Should().BeFalse();
        duplicate.Failure!.Error.Should().Be(AdminTeamOperationError.InvalidState);
    }

    [TestMethod]
    public async Task AddMemberAsync_seeds_team_reader_as_project_reader()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var reader = await SeedUserAsync(db, "reader@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        await SeedProjectAsync(db, team.Id, "p-reader");
        var service = CreateService(db);

        var added = await service.AddMemberAsync(team.Id, reader.Id, TeamRole.Reader);
        added.IsSuccess.Should().BeTrue();

        var projectRole = await db.ProjectUserRoles
            .SingleAsync(row => row.UserId == reader.Id);
        projectRole.Role.Should().Be(ProjectRole.Reader);
    }

    [TestMethod]
    public async Task AddMemberAsync_seeds_team_contributor_as_project_contributor()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        await SeedProjectAsync(db, team.Id, "p-contrib");
        var service = CreateService(db);

        var added = await service.AddMemberAsync(team.Id, member.Id, TeamRole.Contributor);
        added.IsSuccess.Should().BeTrue();

        var projectRole = await db.ProjectUserRoles
            .SingleAsync(row => row.UserId == member.Id);
        projectRole.Role.Should().Be(ProjectRole.Contributor);
    }

    [TestMethod]
    public async Task RemoveMemberAsync_cascades_project_roles_in_team_projects_only()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        var otherTeam = await SeedTeamAsync(db, admin.Id, "Other");
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var teamProject = await SeedProjectAsync(db, team.Id, "team-project");
        var otherProject = await SeedProjectAsync(db, otherTeam.Id, "other-project");
        await SeedProjectRoleAsync(db, teamProject.Id, member.Id, ProjectRole.Contributor);
        await SeedProjectRoleAsync(db, otherProject.Id, member.Id, ProjectRole.Contributor);
        var service = CreateService(db);

        var result = await service.RemoveMemberAsync(team.Id, member.Id);

        result.IsSuccess.Should().BeTrue();
        (await db.TeamMemberships.AnyAsync(m => m.TeamId == team.Id && m.UserId == member.Id)).Should().BeFalse();
        (await db.ProjectUserRoles.AnyAsync(r => r.ProjectId == teamProject.Id && r.UserId == member.Id)).Should().BeFalse();
        (await db.ProjectUserRoles.AnyAsync(r => r.ProjectId == otherProject.Id && r.UserId == member.Id)).Should().BeTrue();
    }

    [TestMethod]
    public async Task RemoveMemberAsync_refuses_to_remove_the_last_team_owner()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var service = CreateService(db);

        var result = await service.RemoveMemberAsync(team.Id, owner.Id);

        result.IsSuccess.Should().BeFalse();
        result.Failure!.Error.Should().Be(AdminTeamOperationError.Guarded);
        (await db.TeamMemberships.AnyAsync(m => m.TeamId == team.Id && m.UserId == owner.Id)).Should().BeTrue();
    }

    [TestMethod]
    public async Task ChangeMemberRoleAsync_refuses_to_demote_the_last_team_owner()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        var service = CreateService(db);

        var demoted = await service.ChangeMemberRoleAsync(team.Id, owner.Id, TeamRole.Contributor);

        demoted.IsSuccess.Should().BeFalse();
        demoted.Failure!.Error.Should().Be(AdminTeamOperationError.Guarded);

        var member = await SeedUserAsync(db, "member@guideants.local");
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var promoted = await service.ChangeMemberRoleAsync(team.Id, member.Id, TeamRole.Owner);
        promoted.IsSuccess.Should().BeTrue();
        var demotedAfterPromotion = await service.ChangeMemberRoleAsync(team.Id, owner.Id, TeamRole.Contributor);
        demotedAfterPromotion.IsSuccess.Should().BeTrue();
    }

    [TestMethod]
    public async Task GetMyTeamsAsync_returns_only_the_callers_teams_with_roles()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var user = await SeedUserAsync(db, "user@guideants.local");
        var mine = await SeedTeamAsync(db, admin.Id, "Mine");
        var theirs = await SeedTeamAsync(db, admin.Id, "Theirs");
        await SeedMembershipAsync(db, mine.Id, user.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, theirs.Id, admin.Id, TeamRole.Owner);
        await SeedProjectAsync(db, mine.Id, "mine-project");
        var service = CreateService(db);

        var teams = await service.GetMyTeamsAsync(user.Id);

        teams.Should().ContainSingle()
            .Which.Should().Match<TeamReadDto>(dto =>
                dto.TeamId == mine.Id && dto.TeamRole == TeamRole.Owner && dto.ProjectCount == 1 && dto.MemberCount == 1);
    }

    [TestMethod]
    public async Task GetTeamForMemberAsync_returns_not_found_for_non_members()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        var service = CreateService(db);

        var result = await service.GetTeamForMemberAsync(outsider.Id, team.Id);

        result.IsSuccess.Should().BeFalse();
        result.Failure!.Error.Should().Be(AdminTeamOperationError.NotFound);
    }

    [TestMethod]
    public async Task GetTeamForMemberAsync_returns_members_projects_and_caller_role_for_members()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id, "Sharing Team");
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "sharing-project");
        await SeedProjectRoleAsync(db, project.Id, member.Id, ProjectRole.Reader);
        var service = CreateService(db);

        var result = await service.GetTeamForMemberAsync(member.Id, team.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value!.TeamId.Should().Be(team.Id);
        result.Value.Name.Should().Be("Sharing Team");
        result.Value.TeamRole.Should().Be(TeamRole.Contributor);
        result.Value.Members.Should().HaveCount(2);
        result.Value.Members.Should().ContainSingle(m => m.UserId == owner.Id && m.TeamRole == TeamRole.Owner);
        result.Value.Members.Should().ContainSingle(m =>
            m.UserId == member.Id && m.TeamRole == TeamRole.Contributor && m.GlobalRole == Role.Contributor
            && m.ProjectRoles.ContainsKey(project.Id) && m.ProjectRoles[project.Id] == ProjectRole.Reader);
        result.Value.Projects.Should().ContainSingle(proj => proj.ProjectId == project.Id && proj.Title == "sharing-project");
    }

    [TestMethod]
    public async Task DeleteTeamAsync_deletes_projects_through_project_service_then_team_rows()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, admin.Id, TeamRole.Owner);
        var project = await SeedProjectAsync(db, team.Id, "doomed");
        var projectService = new Mock<IProjectService>();
        projectService
            .Setup(service => service.DeleteProjectAsync(project.Id))
            .ReturnsAsync(true);
        var service = CreateService(db, projectService);

        var result = await service.DeleteTeamAsync(team.Id);

        result.IsSuccess.Should().BeTrue();
        projectService.Verify(service => service.DeleteProjectAsync(project.Id), Times.Once);
        (await db.Teams.AnyAsync(candidate => candidate.Id == team.Id)).Should().BeFalse();
        (await db.TeamMemberships.AnyAsync(m => m.TeamId == team.Id)).Should().BeFalse();
    }

    [TestMethod]
    public async Task DeleteTeamAsync_reports_missing_team_without_touching_project_service()
    {
        await using var db = CreateDbContext();
        var projectService = new Mock<IProjectService>();
        var service = CreateService(db, projectService);

        var result = await service.DeleteTeamAsync(Guid.NewGuid());

        result.IsSuccess.Should().BeFalse();
        result.Failure!.Error.Should().Be(AdminTeamOperationError.NotFound);
        projectService.VerifyNoOtherCalls();
    }
}
