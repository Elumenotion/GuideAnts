using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.Team;

[TestClass]
public sealed class ProjectTeamServiceTests
{
    private static ApplicationDbContext CreateDbContext()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"project-team-{Guid.NewGuid():N}");
        return new ApplicationDbContext(options);
    }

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

    private static async Task<GuideAntsApi.DataModel.Models.Team> SeedTeamAsync(
        ApplicationDbContext db,
        Guid createdByUserId,
        string name = "Team")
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

    private static async Task<Project> SeedProjectAsync(ApplicationDbContext db, Guid? teamId, string slug)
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

    private static async Task SeedProjectRoleAsync(
        ApplicationDbContext db,
        Guid projectId,
        Guid userId,
        ProjectRole role,
        Guid? assignedByUserId = null)
    {
        db.ProjectUserRoles.Add(new ProjectUserRole
        {
            ProjectId = projectId,
            UserId = userId,
            Role = role,
            AssignedByUserId = assignedByUserId
        });
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task AddMemberAsync_rejects_non_team_member_and_accepts_team_member()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner, admin.Id);
        var service = new ProjectTeamService(db);

        var rejected = await service.AddMemberAsync(owner.Id, project.Id, outsider.Id, ProjectRole.Reader, callerIsGlobalAdmin: false);
        rejected.IsSuccess.Should().BeFalse();
        rejected.Failure!.Error.Should().Be(ProjectTeamOperationError.Guarded);

        var accepted = await service.AddMemberAsync(owner.Id, project.Id, member.Id, ProjectRole.Contributor, callerIsGlobalAdmin: false);
        accepted.IsSuccess.Should().BeTrue();
        accepted.Value!.Members.Should().ContainSingle(m => m.UserId == member.Id && m.ProjectRole == ProjectRole.Contributor);
        var stored = await db.ProjectUserRoles.SingleAsync(r => r.UserId == member.Id);
        stored.AssignedByUserId.Should().Be(owner.Id);
    }

    [TestMethod]
    public async Task GetAvailableUsersAsync_returns_only_team_members_not_on_project()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var onProject = await SeedUserAsync(db, "onproject@guideants.local");
        var available = await SeedUserAsync(db, "available@guideants.local");
        var outsider = await SeedUserAsync(db, "outsider@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, onProject.Id, TeamRole.Contributor);
        await SeedMembershipAsync(db, team.Id, available.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, project.Id, onProject.Id, ProjectRole.Reader);
        var service = new ProjectTeamService(db);

        var result = await service.GetAvailableUsersAsync(owner.Id, project.Id);

        result.IsSuccess.Should().BeTrue();
        result.Value!.Should().ContainSingle().Which.UserId.Should().Be(available.Id);
    }

    [TestMethod]
    public async Task Staffing_authorization_project_owner_and_team_owner_only()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var teamOwner = await SeedUserAsync(db, "teamowner@guideants.local");
        var projectOwner = await SeedUserAsync(db, "projectowner@guideants.local");
        var plainContributor = await SeedUserAsync(db, "plain@guideants.local");
        var teamMember = await SeedUserAsync(db, "teammember@guideants.local");
        var target = await SeedUserAsync(db, "target@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, teamOwner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, projectOwner.Id, TeamRole.Contributor);
        await SeedMembershipAsync(db, team.Id, teamMember.Id, TeamRole.Contributor);
        await SeedMembershipAsync(db, team.Id, target.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, projectOwner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, project.Id, plainContributor.Id, ProjectRole.Contributor);
        var service = new ProjectTeamService(db);

        (await service.AddMemberAsync(projectOwner.Id, project.Id, target.Id, ProjectRole.Reader, callerIsGlobalAdmin: false))
            .IsSuccess.Should().BeTrue();

        (await service.AddMemberAsync(teamOwner.Id, project.Id, target.Id, ProjectRole.Reader, callerIsGlobalAdmin: false))
            .IsSuccess.Should().BeFalse("target already added by the project Owner above");

        var contributorAttempt = await service.AddMemberAsync(plainContributor.Id, project.Id, teamMember.Id, ProjectRole.Reader, callerIsGlobalAdmin: false);
        contributorAttempt.IsSuccess.Should().BeFalse();
        contributorAttempt.Failure!.Error.Should().Be(ProjectTeamOperationError.NotFound);

        var teamMemberAttempt = await service.AddMemberAsync(teamMember.Id, project.Id, plainContributor.Id, ProjectRole.Reader, callerIsGlobalAdmin: false);
        teamMemberAttempt.IsSuccess.Should().BeFalse();
        teamMemberAttempt.Failure!.Error.Should().Be(ProjectTeamOperationError.NotFound);
    }

    [TestMethod]
    public async Task Owner_cannot_be_demoted_or_removed_via_patch_delete_or_bulk()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, project.Id, member.Id, ProjectRole.Reader);
        var service = new ProjectTeamService(db);

        var demote = await service.ChangeMemberRoleAsync(owner.Id, project.Id, owner.Id, ProjectRole.Contributor, callerIsGlobalAdmin: false);
        demote.IsSuccess.Should().BeFalse();
        demote.Failure!.Error.Should().Be(ProjectTeamOperationError.Guarded);

        var remove = await service.RemoveMemberAsync(owner.Id, project.Id, owner.Id, callerIsGlobalAdmin: false);
        remove.IsSuccess.Should().BeFalse();
        remove.Failure!.Error.Should().Be(ProjectTeamOperationError.Guarded);

        var bulkDropsOwner = await service.ReplaceMembersAsync(
            owner.Id, project.Id,
            new[] { (member.Id, ProjectRole.Reader) },
            callerIsGlobalAdmin: false);
        bulkDropsOwner.IsSuccess.Should().BeFalse();
        bulkDropsOwner.Failure!.Error.Should().Be(ProjectTeamOperationError.Guarded);

        var bulkDemotesOwner = await service.ReplaceMembersAsync(
            owner.Id, project.Id,
            new[] { (owner.Id, ProjectRole.Reader), (member.Id, ProjectRole.Reader) },
            callerIsGlobalAdmin: false);
        bulkDemotesOwner.IsSuccess.Should().BeFalse();
        bulkDemotesOwner.Failure!.Error.Should().Be(ProjectTeamOperationError.Guarded);

        var bulkKeepsOwner = await service.ReplaceMembersAsync(
            owner.Id, project.Id,
            new[] { (owner.Id, ProjectRole.Owner), (member.Id, ProjectRole.Contributor) },
            callerIsGlobalAdmin: false);
        bulkKeepsOwner.IsSuccess.Should().BeTrue();
        bulkKeepsOwner.Value!.Members.Should().Contain(m => m.UserId == member.Id && m.ProjectRole == ProjectRole.Contributor);
    }

    [TestMethod]
    public async Task Self_serve_admin_can_insert_and_update_only_their_own_row()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);
        var service = new ProjectTeamService(db);

        var otherUser = await service.AddMemberAsync(admin.Id, project.Id, owner.Id, ProjectRole.Reader, callerIsGlobalAdmin: true);
        otherUser.IsSuccess.Should().BeFalse();
        otherUser.Failure!.Error.Should().Be(ProjectTeamOperationError.NotFound);

        var selfAdd = await service.AddMemberAsync(admin.Id, project.Id, admin.Id, ProjectRole.Reader, callerIsGlobalAdmin: true);
        selfAdd.IsSuccess.Should().BeTrue();
        var stored = await db.ProjectUserRoles.SingleAsync(r => r.UserId == admin.Id);
        stored.Role.Should().Be(ProjectRole.Reader);
        stored.AssignedByUserId.Should().Be(admin.Id);

        var promote = await service.ChangeMemberRoleAsync(admin.Id, project.Id, admin.Id, ProjectRole.Owner, callerIsGlobalAdmin: true);
        promote.IsSuccess.Should().BeTrue();
        (await db.ProjectUserRoles.SingleAsync(r => r.UserId == admin.Id)).Role.Should().Be(ProjectRole.Owner);
    }

    [TestMethod]
    public async Task ChangeMemberRole_and_RemoveMember_round_trip()
    {
        await using var db = CreateDbContext();
        var admin = await SeedUserAsync(db, "admin@guideants.local", Role.Admin);
        var owner = await SeedUserAsync(db, "owner@guideants.local");
        var member = await SeedUserAsync(db, "member@guideants.local");
        var team = await SeedTeamAsync(db, admin.Id);
        await SeedMembershipAsync(db, team.Id, owner.Id, TeamRole.Owner);
        await SeedMembershipAsync(db, team.Id, member.Id, TeamRole.Contributor);
        var project = await SeedProjectAsync(db, team.Id, "proj");
        await SeedProjectRoleAsync(db, project.Id, owner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(db, project.Id, member.Id, ProjectRole.Reader);
        var service = new ProjectTeamService(db);

        var changed = await service.ChangeMemberRoleAsync(owner.Id, project.Id, member.Id, ProjectRole.Contributor, callerIsGlobalAdmin: false);
        changed.IsSuccess.Should().BeTrue();
        changed.Value!.Members.Should().Contain(m => m.UserId == member.Id && m.ProjectRole == ProjectRole.Contributor);

        var removed = await service.RemoveMemberAsync(owner.Id, project.Id, member.Id, callerIsGlobalAdmin: false);
        removed.IsSuccess.Should().BeTrue();
        removed.Value!.Members.Should().NotContain(m => m.UserId == member.Id);
    }
}
