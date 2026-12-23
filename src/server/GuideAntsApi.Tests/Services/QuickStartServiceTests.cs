using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Tests.BackgroundJobs;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Conversations;
using GuideAntsApi.Services.Core;
using Moq;

namespace GuideAntsApi.Tests.Services;

[TestClass]
public sealed class QuickStartServiceTests
{
    [TestMethod]
    public async Task CreateQuickStartProjectAsync_Throws_when_creative_guide_template_missing()
    {
        var projectId = Guid.NewGuid();
        var projectService = new Mock<IProjectService>();
        projectService
            .Setup(s => s.CreateProjectAsync(It.IsAny<CreateProjectDto>()))
            .ReturnsAsync(new ProjectDto(
                projectId,
                "Quick Start",
                string.Empty,
                DateTime.UtcNow,
                null,
                true));

        var templateService = new Mock<INotebookTemplateService>();
        templateService.Setup(s => s.GetTemplatesAsync(projectId, It.IsAny<Guid?>())).ReturnsAsync([]);

        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"quick-start-{Guid.NewGuid():N}");
        await using var context = new ApplicationDbContext(options);

        // Access services are required: a quick-start project must belong to
        // one of the caller's teams. This test seeds a user with one team so
        // the flow reaches the template lookup.
        var userId = Guid.NewGuid();
        var currentUser = new global::GuideAntsApi.Services.Auth.CurrentUserContext(
            userId, "Quick Start User", "quickstart@guideants.local",
            global::GuideAntsApi.DataModel.Models.Role.Contributor, false, Guid.NewGuid(), DateTime.UtcNow);
        var currentUserService = new Mock<global::GuideAntsApi.Services.Auth.ICurrentUserService>();
        currentUserService.Setup(s => s.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(currentUser);

        var team = new global::GuideAntsApi.DataModel.Models.Team { Name = "Quick Start Team", CreatedByUserId = userId };
        context.Teams.Add(team);
        context.Users.Add(new global::GuideAntsApi.DataModel.Models.User { Id = userId, Name = "Quick Start User", Email = "quickstart@guideants.local", ApprovedAt = DateTime.UtcNow });
        context.TeamMemberships.Add(new global::GuideAntsApi.DataModel.Models.TeamMembership { TeamId = team.Id, UserId = userId, Role = global::GuideAntsApi.DataModel.Models.TeamRole.Owner });
        await context.SaveChangesAsync();

        var teamAccessService = new Mock<global::GuideAntsApi.Services.Team.ITeamAccessService>();
        teamAccessService.Setup(s => s.GetCurrentUserTeamsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { team });

        var service = new QuickStartService(
            projectService.Object,
            Mock.Of<INotebookService>(),
            Mock.Of<IConversationService>(),
            templateService.Object,
            context,
            teamAccessService.Object,
            currentUserService.Object);

        var act = async () => await service.CreateQuickStartProjectAsync();

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Creative Guide template not found*");
    }
}
