using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services.Conversations;
using Microsoft.EntityFrameworkCore;

namespace GuideAntsApi.Tests.Services.Conversations;

[TestClass]
public sealed class AssistantResolutionTests
{
    private ApplicationDbContext _dbContext = null!;

    [TestInitialize]
    public void TestInitialize()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _dbContext = new ApplicationDbContext(options);
    }

    [TestCleanup]
    public void TestCleanup() => _dbContext.Dispose();

    private Guid SeedAssistant(string name, bool isActive, Guid? ownerTeamId = null)
    {
        var assistant = new Assistant { Id = Guid.NewGuid(), Name = name, IsActive = isActive, OwnerTeamId = ownerTeamId };
        _dbContext.Assistants.Add(assistant);
        _dbContext.SaveChanges();
        return assistant.Id;
    }

    [TestMethod]
    public async Task Resolve_NoTeamContext_ResolvesGlobalOnly_AndIgnoresInactive()
    {
        SeedAssistant("Claude", isActive: false);
        var globalId = SeedAssistant("Claude", isActive: true);
        SeedAssistant("Claude", isActive: true, ownerTeamId: Guid.NewGuid());

        var resolved = await AssistantResolution.ResolveActiveAssistantIdAsync(_dbContext, "Claude", null, CancellationToken.None);

        resolved.Should().Be(globalId);
    }

    [TestMethod]
    public async Task Resolve_TeamContext_PrefersTeamRow_ThenGlobal()
    {
        var teamId = Guid.NewGuid();
        var globalId = SeedAssistant("Claude", isActive: true);
        var teamId2 = Guid.NewGuid();
        SeedAssistant("Claude", isActive: true, ownerTeamId: teamId2);
        var teamIdRow = SeedAssistant("Claude", isActive: true, ownerTeamId: teamId);

        var resolved = await AssistantResolution.ResolveActiveAssistantIdAsync(_dbContext, "Claude", teamId, CancellationToken.None);

        resolved.Should().Be(teamIdRow);
        resolved.Should().NotBe(globalId);
    }

    [TestMethod]
    public async Task Resolve_TeamContext_FallsBackToGlobal_WhenNoTeamRow()
    {
        var globalId = SeedAssistant("Claude", isActive: true);

        var resolved = await AssistantResolution.ResolveActiveAssistantIdAsync(_dbContext, "Claude", Guid.NewGuid(), CancellationToken.None);

        resolved.Should().Be(globalId);
    }

    [TestMethod]
    public async Task Resolve_UnknownName_ReturnsNull()
    {
        var resolved = await AssistantResolution.ResolveActiveAssistantIdAsync(_dbContext, "Nope", null, CancellationToken.None);
        resolved.Should().BeNull();
    }
}
