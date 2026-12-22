using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GuideAntsApi.Tests.Services.Guides;

/// <summary>
/// Happy-path regression for the deployed failure: opening a GLOBAL guide in team
/// context must LOAD (R2/R3 - the merged list shows it and the editor renders it so
/// edit-and-save can copy-on-edit), while WRITES to a global id in team scope still
/// surface as not-found (the update path uses LoadInScopeAsync, unchanged).
/// </summary>
[TestClass]
public sealed class TeamContextReadsGlobalRowsTests
{
    [TestMethod]
    public async Task GetGuideAsync_team_context_loads_global_guide()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"read-global-{Guid.NewGuid():N}");
        await using var db = new ApplicationDbContext(options);
        var teamId = Guid.NewGuid();
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "T", CreatedByUserId = Guid.NewGuid() });
        var globalGuideId = Guid.NewGuid();
        db.Assistants.Add(new Assistant
        {
            Id = globalGuideId,
            Name = "Global Guide",
            Kind = AssistantKind.Guide,
            Created = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = Guid.NewGuid(), Role = TeamRole.Owner });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db, teamId);
        var details = await service.GetGuideAsync(teamId, globalGuideId);

        details.Should().NotBeNull("a global guide must be readable in team context (copy-on-edit prerequisite)");
        details!.Guide.Id.Should().Be(globalGuideId);
        details.Guide.Name.Should().Be("Global Guide");
    }

    [TestMethod]
    public async Task GetAssistantAsync_team_context_loads_global_assistant()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"read-global-a-{Guid.NewGuid():N}");
        await using var db = new ApplicationDbContext(options);
        var teamId = Guid.NewGuid();
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "T", CreatedByUserId = Guid.NewGuid() });
        var globalAssistantId = Guid.NewGuid();
        db.Assistants.Add(new Assistant
        {
            Id = globalAssistantId,
            Name = "Global Assistant",
            Kind = AssistantKind.Assistant,
            Created = DateTime.UtcNow,
        });
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = Guid.NewGuid(), Role = TeamRole.Owner });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db, teamId);
        var details = await service.GetAssistantAsync(teamId, globalAssistantId);

        details.Should().NotBeNull();
        details!.Assistant.Id.Should().Be(globalAssistantId);
    }

    [TestMethod]
    public async Task UpdateGuideAsync_team_context_still_rejects_global_row()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"write-global-{Guid.NewGuid():N}");
        await using var db = new ApplicationDbContext(options);
        var teamId = Guid.NewGuid();
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "T", CreatedByUserId = Guid.NewGuid() });
        var globalGuideId = Guid.NewGuid();
        db.Assistants.Add(new Assistant
        {
            Id = globalGuideId,
            Name = "Global Guide",
            Kind = AssistantKind.Guide,
            Created = DateTime.UtcNow,
        });
        var ownerId = Guid.NewGuid();
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = ownerId, Role = TeamRole.Owner });
        await db.SaveChangesAsync();

        var service = BuildOwnerService(db, teamId, ownerId);
        var dto = new GuideAntsApi.Models.Guides.UpdateGuideDto(
            Name: "Hijacked", Description: "d", Instructions: null, HomePageMarkdown: null,
            ModelId: null, Temperature: null, TopP: null, ReasoningEffort: null, SamplingParametersJson: null,
            AvatarImageBytes: null, AvatarContentType: null, ToolIds: null, CustomTools: null,
            ContextOptions: null, AuthProviders: null, FileIdsToKeep: null, FilesToAdd: null,
            ConversationStarters: null, CrewMemberIds: null);

        var act = async () => await service.UpdateGuideAsync(teamId, globalGuideId, dto);
        await act.Should().ThrowAsync<KeyNotFoundException>("the global row must never be written from team scope (R3 one-way)");

        var unchanged = await db.Assistants.AsNoTracking().SingleAsync(a => a.Id == globalGuideId);
        unchanged.Name.Should().Be("Global Guide");
        unchanged.OwnerTeamId.Should().BeNull();
    }

    private static GuideAntsApi.Services.Guides.GuidesService BuildOwnerService(
        ApplicationDbContext db, Guid teamId, Guid? ownerId = null)
    {
        var membership = db.TeamMemberships.AsNoTracking().First(m => m.TeamId == teamId);
        var userId = ownerId ?? membership.UserId;
        var currentUser = new Moq.Mock<GuideAntsApi.Services.Auth.ICurrentUserService>();
        currentUser.Setup(s => s.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GuideAntsApi.Services.Auth.CurrentUserContext(userId, "owner", "owner@test", Role.Admin, false, userId, null));
        return GuidesServiceTestHelper.CreateGuidesServiceWithCurrentUser(db, currentUser.Object);
    }
}
