using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.EnvironmentVariables;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.EnvironmentVariables;

/// <summary>
/// Phase A2: the resolver's precedence gained the team layer (R4).
/// Order handed to the serializer, later overrides earlier per variable:
/// guide default, then team, then project (guide first, crew in DisplayOrder).
/// </summary>
[TestClass]
public sealed class EnvironmentManifestResolverTests
{
    private static DbContextOptions<ApplicationDbContext> CreateOptions(string name) =>
        BackgroundJobTestHelpers.CreateInMemoryOptions(name);

    private static async Task<(ApplicationDbContext Db, Guid ProjectId, Guid TeamId, Guid GuideId, Guid CrewId)> SeedTeamScenarioAsync(
        DbContextOptions<ApplicationDbContext> options, Guid teamId, Guid projectTeamId)
    {
        var db = new ApplicationDbContext(options);
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var crewId = Guid.NewGuid();
        db.Projects.Add(new Project { Id = projectId, TeamId = projectTeamId });
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "T" });
        db.Assistants.Add(new Assistant { Id = guideId, Name = "Guide", Kind = AssistantKind.Guide, Created = DateTime.UtcNow });
        db.Assistants.Add(new Assistant { Id = crewId, Name = "Crew", Kind = AssistantKind.Assistant, Created = DateTime.UtcNow });
        db.GuideMembers.Add(new GuideMember { GuideId = guideId, AssistantId = crewId, DisplayOrder = 1 });
        await db.SaveChangesAsync();
        return (db, projectId, teamId, guideId, crewId);
    }

    [TestMethod]
    public async Task TeamLayerOverridesGuideDefault_ButProjectOverridesTeam()
    {
        var teamId = Guid.NewGuid();
        var options = CreateOptions($"resolver-full-{Guid.NewGuid():N}");
        var seed = await SeedTeamScenarioAsync(options, teamId, teamId);
        await using var db = seed.Db;
        var projectId = seed.ProjectId;
        var tid = seed.TeamId;
        var guideId = seed.GuideId;
        var crewId = seed.CrewId;

        var assistant = await db.Assistants.SingleAsync(a => a.Id == guideId);
        assistant.DefaultEnvironmentConfigJson = "[{\"A\":\"default\"}]";
        db.TeamAssistantEnvironments.Add(new TeamAssistantEnvironment
        {
            TeamId = tid,
            AssistantId = guideId,
            EnvironmentConfigJson = "[{\"A\":\"team\",\"B\":\"team\"}]",
        });
        db.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
        {
            ProjectId = projectId,
            AssistantId = guideId,
            EnvironmentConfigJson = "[{\"A\":\"project\"}]",
        });
        await db.SaveChangesAsync();

        var result = await EnvironmentManifestResolver.ResolveAsync(db, projectId, guideId, CancellationToken.None);

        Assert.AreEqual(3, result.Length);
        Assert.AreEqual("[{\"A\":\"default\"}]", result[0]);
        Assert.AreEqual("[{\"A\":\"team\",\"B\":\"team\"}]", result[1]);
        Assert.AreEqual("[{\"A\":\"project\"}]", result[2]);
    }

    [TestMethod]
    public async Task CrewTeamLayerSitsBetweenGuideProjectLayers()
    {
        var teamId = Guid.NewGuid();
        var options = CreateOptions($"resolver-crew-{Guid.NewGuid():N}");
        var seed = await SeedTeamScenarioAsync(options, teamId, teamId);
        await using var db = seed.Db;
        var projectId = seed.ProjectId;
        var tid = seed.TeamId;
        var guideId = seed.GuideId;
        var crewId = seed.CrewId;

        db.TeamAssistantEnvironments.Add(new TeamAssistantEnvironment
        {
            TeamId = tid,
            AssistantId = crewId,
            EnvironmentConfigJson = "[{\"C\":\"team\"}]",
        });
        db.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
        {
            ProjectId = projectId,
            AssistantId = crewId,
            EnvironmentConfigJson = "[{\"C\":\"project\"}]",
        });
        await db.SaveChangesAsync();

        var result = await EnvironmentManifestResolver.ResolveAsync(db, projectId, guideId, CancellationToken.None);

        // guide has no default and no team/project row; crew: team then project
        Assert.AreEqual(2, result.Length);
        Assert.AreEqual("[{\"C\":\"team\"}]", result[0]);
        Assert.AreEqual("[{\"C\":\"project\"}]", result[1]);
    }

    [TestMethod]
    public async Task ProjectWithoutTeamEnvironments_ResolvesProjectLayerOnly()
    {
        // Every project has a team; with no team-level environment rows the
        // resolver still yields only the project layer.
        var options = CreateOptions($"resolver-noteam-{Guid.NewGuid():N}");
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        await using var db = new ApplicationDbContext(options);
        db.Teams.Add(new GuideAntsApi.DataModel.Models.Team { Id = teamId, Name = "T", CreatedByUserId = null });
        db.Projects.Add(new Project { Id = projectId, TeamId = teamId });
        db.Assistants.Add(new Assistant { Id = guideId, Name = "Guide", Kind = AssistantKind.Guide, Created = DateTime.UtcNow });
        db.ProjectAssistantEnvironments.Add(new ProjectAssistantEnvironment
        {
            ProjectId = projectId,
            AssistantId = guideId,
            EnvironmentConfigJson = "[{\"A\":\"project\"}]",
        });
        await db.SaveChangesAsync();

        var result = await EnvironmentManifestResolver.ResolveAsync(db, projectId, guideId, CancellationToken.None);

        Assert.AreEqual(1, result.Length);
        Assert.AreEqual("[{\"A\":\"project\"}]", result[0]);
    }

    [TestMethod]
    public async Task TeamLayerIsScopedToTheProjectsTeam()
    {
        var options = CreateOptions($"resolver-otherteam-{Guid.NewGuid():N}");
        var projectId = Guid.NewGuid();
        var guideId = Guid.NewGuid();
        var teamA = Guid.NewGuid();
        var teamB = Guid.NewGuid();
        await using var db = new ApplicationDbContext(options);
        db.Projects.Add(new Project { Id = projectId, TeamId = teamA });
        db.Assistants.Add(new Assistant { Id = guideId, Name = "Guide", Kind = AssistantKind.Guide, Created = DateTime.UtcNow });
        db.TeamAssistantEnvironments.Add(new TeamAssistantEnvironment
        {
            TeamId = teamB,
            AssistantId = guideId,
            EnvironmentConfigJson = "[{\"A\":\"wrong-team\"}]",
        });
        await db.SaveChangesAsync();

        var result = await EnvironmentManifestResolver.ResolveAsync(db, projectId, guideId, CancellationToken.None);

        Assert.AreEqual(0, result.Length);
    }
}
