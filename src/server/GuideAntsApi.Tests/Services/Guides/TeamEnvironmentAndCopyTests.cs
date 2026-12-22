using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Moq;
using GuideAntsApi.Services.Team;

namespace GuideAntsApi.Tests.Services.Guides;

/// <summary>
/// Phase A3/A4 + B1 tests: merged lists (R2), copy-on-edit one-way deep copy
/// with crew remap (R3), and the scoped environment endpoints' service layer
/// (R4). Team-Owner gating itself is covered by the existing EnsureGuideManage
/// Access tests; these run without a caller context (global-scope helper path)
/// and pass a team id directly into the scope-aware methods.
/// </summary>
[TestClass]
public sealed class TeamEnvironmentAndCopyTests
{
    private static (ApplicationDbContext Db, Guid TeamId, Guid ProjectId) SeedCore(DbContextOptions<ApplicationDbContext> options)
    {
        var db = new ApplicationDbContext(options);
        var teamId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var ownerUserId = Guid.NewGuid();
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "Team", CreatedByUserId = ownerUserId });
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = ownerUserId, Role = TeamRole.Owner });
        db.Projects.Add(new Project { Id = projectId, TeamId = teamId });
        return (db, teamId, projectId);
    }

    [TestMethod]
    public async Task GetMergedGuidesAsync_returns_global_union_team_tagged()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"merged-{Guid.NewGuid():N}");
        var (db, teamId, _) = SeedCore(options);
        db.Assistants.AddRange(
            new Assistant { Name = "Global Guide", Kind = AssistantKind.Guide, Created = DateTime.UtcNow },
            new Assistant { Name = "Team Guide", Kind = AssistantKind.Guide, OwnerTeamId = teamId, Created = DateTime.UtcNow },
            new Assistant { Name = "Foreign Guide", Kind = AssistantKind.Guide, OwnerTeamId = Guid.NewGuid(), Created = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db);
        var guides = (await service.GetMergedGuidesAsync(teamId)).ToList();

        guides.Should().HaveCount(2);
        guides.Single(g => g.Name == "Global Guide").OwnerTeamId.Should().BeNull();
        guides.Single(g => g.Name == "Team Guide").OwnerTeamId.Should().Be(teamId);
    }

    [TestMethod]
    public async Task CopyGlobalGuideToTeam_copies_deep_never_writes_global()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"copy-{Guid.NewGuid():N}");
        var (db, teamId, _) = SeedCore(options);

        var globalGuideId = Guid.NewGuid();
        var globalCrewId = Guid.NewGuid();
        db.Assistants.AddRange(
            new Assistant
            {
                Id = globalGuideId,
                Name = "Global Guide",
                Kind = AssistantKind.Guide,
                Instructions = "do things",
                Description = "desc",
                DefaultEnvironmentConfigJson = "[{\"A\":\"1\"}]",
                Created = DateTime.UtcNow
            },
            new Assistant { Id = globalCrewId, Name = "Global Crew", Kind = AssistantKind.Assistant, Created = DateTime.UtcNow });
        db.GuideMembers.Add(new GuideMember { GuideId = globalGuideId, AssistantId = globalCrewId, DisplayOrder = 1 });
        db.AssistantContextOptions.Add(new AssistantContextOption { AssistantId = globalGuideId, Key = "k", Value = "v" });
        await db.SaveChangesAsync();

        var beforeGlobal = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == globalGuideId);
        var service = BuildOwnerService(db);

        var copy = await service.CopyGlobalGuideToTeamAsync(teamId, globalGuideId);

        copy.Name.Should().Be("Global Guide");
        copy.OwnerTeamId.Should().Be(teamId);

        // Deep copy: context option + remapped crew exist for the copy.
        var copyEntity = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == copy.Id);
        copyEntity.OwnerTeamId.Should().Be(teamId);
        copyEntity.Instructions.Should().Be("do things");
        copyEntity.DefaultEnvironmentConfigJson.Should().Be("[{\"A\":\"1\"}]");

        var copyContextOptions = await db.AssistantContextOptions.AsNoTracking()
            .Where(co => co.AssistantId == copy.Id).ToListAsync();
        copyContextOptions.Should().ContainSingle();

        var copyCrew = await db.GuideMembers.AsNoTracking()
            .Where(m => m.GuideId == copy.Id).ToListAsync();
        copyCrew.Should().ContainSingle();

        // Crew remap: the global crew member was copied into the team.
        var crewCopy = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == copyCrew[0].AssistantId);
        crewCopy.OwnerTeamId.Should().Be(teamId);
        crewCopy.Name.Should().Be("Global Crew");

        // The global row and its children are untouched.
        var afterGlobal = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == globalGuideId);
        afterGlobal.OwnerTeamId.Should().BeNull();
        afterGlobal.Name.Should().Be("Global Guide");
        afterGlobal.Instructions.Should().Be(beforeGlobal.Instructions);
        var globalCrewAfter = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == globalCrewId);
        globalCrewAfter.OwnerTeamId.Should().BeNull();
        var globalCrewLinks = await db.GuideMembers.AsNoTracking()
            .Where(m => m.GuideId == globalGuideId).ToListAsync();
        globalCrewLinks.Should().ContainSingle();
    }

    [TestMethod]
    public async Task CopyGlobalGuideToTeam_same_name_in_team_collides()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"copy-collision-{Guid.NewGuid():N}");
        var (db, teamId, _) = SeedCore(options);

        var globalGuideId = Guid.NewGuid();
        db.Assistants.AddRange(
            new Assistant { Id = globalGuideId, Name = "Same Name", Kind = AssistantKind.Guide, Created = DateTime.UtcNow },
            new Assistant { Name = "Same Name", Kind = AssistantKind.Guide, OwnerTeamId = teamId, Created = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db);

        var act = async () => await service.CopyGlobalGuideToTeamAsync(teamId, globalGuideId);
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*already exists in this scope*");
    }

    [TestMethod]
    public async Task CopyGlobalGuide_skips_foreign_team_crew_reuses_team_crew()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"copy-crew-{Guid.NewGuid():N}");
        var (db, teamId, _) = SeedCore(options);

        var globalGuideId = Guid.NewGuid();
        var foreignCrewId = Guid.NewGuid();
        var teamCrewId = Guid.NewGuid();
        db.Assistants.AddRange(
            new Assistant { Id = globalGuideId, Name = "Guide", Kind = AssistantKind.Guide, Created = DateTime.UtcNow },
            new Assistant { Id = foreignCrewId, Name = "Foreign", Kind = AssistantKind.Assistant, OwnerTeamId = Guid.NewGuid(), Created = DateTime.UtcNow },
            new Assistant { Id = teamCrewId, Name = "Teammate", Kind = AssistantKind.Assistant, OwnerTeamId = teamId, Created = DateTime.UtcNow });
        db.GuideMembers.AddRange(
            new GuideMember { GuideId = globalGuideId, AssistantId = foreignCrewId, DisplayOrder = 1 },
            new GuideMember { GuideId = globalGuideId, AssistantId = teamCrewId, DisplayOrder = 2 });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db);
        var copy = await service.CopyGlobalGuideToTeamAsync(teamId, globalGuideId);

        var copyCrew = await db.GuideMembers.AsNoTracking()
            .Where(m => m.GuideId == copy.Id).ToListAsync();
        // Foreign crew skipped, team crew reused - exactly one link, pointing at the team member.
        copyCrew.Should().ContainSingle();
        copyCrew[0].AssistantId.Should().Be(teamCrewId);
    }

    [TestMethod]
    public async Task ScopedEnvironment_writes_team_row_and_project_row_separately()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"env-{Guid.NewGuid():N}");
        var (db, teamId, projectId) = SeedCore(options);

        var guideId = Guid.NewGuid();
        db.Assistants.Add(new Assistant { Id = guideId, Name = "Guide", Kind = AssistantKind.Guide, OwnerTeamId = teamId, Created = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db);

        // Team scope
        await service.SaveGuideEnvironmentAsync(teamId, guideId, null,
            [new GuideAntsApi.Models.EnvironmentVariableDto("TEAM_VAR", "team-value", IsSecret: false)]);

        // Project scope
        await service.SaveGuideEnvironmentAsync(teamId, guideId, projectId,
            [new GuideAntsApi.Models.EnvironmentVariableDto("PROJ_VAR", "project-value", IsSecret: false)]);

        var teamRow = await db.TeamAssistantEnvironments.AsNoTracking()
            .SingleAsync(e => e.TeamId == teamId && e.AssistantId == guideId);
        teamRow.EnvironmentConfigJson.Should().NotBeNullOrEmpty();
        teamRow.EnvironmentConfigJson.Should().Contain("TEAM_VAR");

        var projectRow = await db.ProjectAssistantEnvironments.AsNoTracking()
            .SingleAsync(e => e.ProjectId == projectId && e.AssistantId == guideId);
        projectRow.EnvironmentConfigJson.Should().Contain("PROJ_VAR");

        var teamRead = await service.GetGuideEnvironmentAsync(teamId, guideId, null);
        teamRead.Should().ContainSingle(v => v.Name == "TEAM_VAR");
        var projectRead = await service.GetGuideEnvironmentAsync(teamId, guideId, projectId);
        projectRead.Should().ContainSingle(v => v.Name == "PROJ_VAR");
    }

    [TestMethod]
    public async Task ScopedEnvironment_rejects_foreign_project()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"env-foreign-{Guid.NewGuid():N}");
        var (db, teamId, _) = SeedCore(options);
        var otherProjectId = Guid.NewGuid();
        db.Projects.Add(new Project { Id = otherProjectId, TeamId = Guid.NewGuid() });

        var guideId = Guid.NewGuid();
        db.Assistants.Add(new Assistant { Id = guideId, Name = "Guide", Kind = AssistantKind.Guide, OwnerTeamId = teamId, Created = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db);

        var act = async () => await service.SaveGuideEnvironmentAsync(teamId, guideId, otherProjectId,
            [new GuideAntsApi.Models.EnvironmentVariableDto("V", "v", IsSecret: false)]);
        await act.Should().ThrowAsync<NotFoundException>();
    }

    private static GuideAntsApi.Services.Guides.GuidesService BuildOwnerService(ApplicationDbContext db)
    {
        var owner = db.TeamMemberships.AsNoTracking().First();
        var currentUser = new Mock<GuideAntsApi.Services.Auth.ICurrentUserService>();
        currentUser.Setup(s => s.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GuideAntsApi.Services.Auth.CurrentUserContext(owner.UserId, "owner", "owner@test", Role.Admin, false, owner.UserId, null));
        return CreateServiceWithUser(db, currentUser.Object);
    }

    private static GuideAntsApi.Services.Guides.GuidesService CreateServiceWithUser(
        ApplicationDbContext db,
        GuideAntsApi.Services.Auth.ICurrentUserService currentUser)
    {
        return GuidesServiceTestHelper.CreateGuidesServiceWithCurrentUser(db, currentUser);
    }
}
