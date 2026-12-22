using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models.Guides;
using GuideAntsApi.Services.Auth;
using GuideAntsApi.Services.Guides;
using GuideAntsApi.Services.Team;
using GuideAntsApi.Tests.TestUtils;
using GuideAntsApi.Tests.BackgroundJobs;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace GuideAntsApi.Tests.Services.Guides;

/// <summary>
/// §5.7.2 guard matrix, per-scope name uniqueness, crew validation, scoped
/// duplicate, and template shadowing (D5).
/// </summary>
[TestClass]
public sealed class GuideScopeTests
{
    private ApplicationDbContext _context = null!;
    private Mock<ICurrentUserService> _currentUser = null!;

    [TestInitialize]
    public void TestInitialize()
    {
        var options = BackgroundJobTestHelpers.CreateInMemoryOptions($"guide-scope-{Guid.NewGuid():N}");
        _context = new ApplicationDbContext(options);
        _currentUser = new Mock<ICurrentUserService>();
    }

    [TestCleanup]
    public void TestCleanup() => _context.Dispose();

    private GuidesService CreateService(Guid callerUserId, Role callerRole)
    {
        var mock = new Mock<ICurrentUserService>();
        mock
            .Setup(c => c.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CurrentUserContext(callerUserId, "Caller", "caller@test.local", callerRole, false, Guid.Empty, null));
        return GuidesServiceTestHelper.CreateGuidesServiceWithCurrentUser(_context, mock.Object);
    }

    private Guid SeedUser(string email, Role role)
    {
        var user = new User { Id = Guid.NewGuid(), Name = email, Email = email };
        _context.Users.Add(user);
        _context.UserRoles.Add(new UserRole { UserId = user.Id, Role = role });
        _context.SaveChanges();
        return user.Id;
    }

    private Guid SeedTeam(Guid ownerId, params (Guid UserId, TeamRole Role)[] members)
    {
        var team = new GuideAntsApi.DataModel.Models.Team { Id = Guid.NewGuid(), Name = "Team " + Guid.NewGuid().ToString("N")[..6] };
        _context.Teams.Add(team);
        _context.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = ownerId, Role = TeamRole.Owner });
        foreach (var (userId, role) in members)
        {
            _context.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = userId, Role = role });
        }

        _context.SaveChanges();
        return team.Id;
    }

    private static CreateGuideDto GuideDto(string name, List<Guid>? crew = null) =>
        new(name, "desc", "instructions", null, null, null, null, null, null, null, null, null, null, null, null, null, null, crew);

    [TestMethod]
    public async Task GuardMatrix_TeamOwnerCreates_MemberAndOtherTeamGet404()
    {
        var owner = SeedUser("owner@test.local", Role.Contributor);
        var member = SeedUser("member@test.local", Role.Contributor);
        var otherOwner = SeedUser("other@test.local", Role.Contributor);
        var teamA = SeedTeam(owner, (member, TeamRole.Contributor));
        var teamB = SeedTeam(otherOwner);

        var ownerService = CreateService(owner, Role.Contributor);
        var created = await ownerService.CreateGuideAsync(teamA, GuideDto("Research"));
        created.Name.Should().Be("Research");

        var memberService = CreateService(member, Role.Contributor);
        var act = () => memberService.CreateGuideAsync(teamA, GuideDto("Second"));
        await act.Should().ThrowAsync<NotFoundException>();

        var otherService = CreateService(otherOwner, Role.Contributor);
        var act2 = () => otherService.CreateGuideAsync(teamA, GuideDto("Third"));
        await act2.Should().ThrowAsync<NotFoundException>();

        // Non-member read-by-id is 404 (NotFoundException, mapped to 404 by
        // the endpoint), not the row.
        var readAct = () => otherService.GetGuideAsync(teamA, created.Id);
        await readAct.Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task GuardMatrix_GlobalAdminOnlyForGlobalScope()
    {
        var admin = SeedUser("admin@test.local", Role.Admin);
        var contributor = SeedUser("contrib@test.local", Role.Contributor);

        var adminService = CreateService(admin, Role.Admin);
        var created = await adminService.CreateGuideAsync(null, GuideDto("Global One"));
        created.Name.Should().Be("Global One");

        var contribService = CreateService(contributor, Role.Contributor);
        var act = () => contribService.CreateGuideAsync(null, GuideDto("Global Two"));
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [TestMethod]
    public async Task NameUniqueness_PerScope()
    {
        var ownerA = SeedUser("a@test.local", Role.Contributor);
        var ownerB = SeedUser("b@test.local", Role.Contributor);
        var teamA = SeedTeam(ownerA);
        var teamB = SeedTeam(ownerB);
        var serviceA = CreateService(ownerA, Role.Contributor);
        var serviceB = CreateService(ownerB, Role.Contributor);

        await serviceA.CreateGuideAsync(teamA, GuideDto("Research"));
        // Same name in another team succeeds.
        var inB = await serviceB.CreateGuideAsync(teamB, GuideDto("Research"));
        inB.Name.Should().Be("Research");
        // Same name within the team is 409-equivalent (InvalidOperationException).
        var act = () => serviceA.CreateGuideAsync(teamA, GuideDto("Research"));
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*already exists in this scope*");
    }

    [TestMethod]
    public async Task CrewValidation_RejectsForeignTeamAssistant()
    {
        var ownerA = SeedUser("a@test.local", Role.Contributor);
        var ownerB = SeedUser("b@test.local", Role.Contributor);
        var teamA = SeedTeam(ownerA);
        var teamB = SeedTeam(ownerB);
        var serviceA = CreateService(ownerA, Role.Contributor);
        var serviceB = CreateService(ownerB, Role.Contributor);

        var foreignAssistant = await serviceB.CreateAssistantAsync(teamB,
            new CreateAssistantDto("Foreign", "desc", "instructions", null, null, null, null, null, null, null, null, null, null, null, null));

        var act = () => serviceA.CreateGuideAsync(teamA, GuideDto("Host", [foreignAssistant.Id]));
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Crew members must be global or owned by the same team*");
    }

    [TestMethod]
    public async Task Duplicate_CreatesScopedCopyWithNewName()
    {
        var owner = SeedUser("owner@test.local", Role.Contributor);
        var team = SeedTeam(owner);
        var service = CreateService(owner, Role.Contributor);

        var original = await service.CreateGuideAsync(team, GuideDto("Original"));
        var copy = await service.DuplicateGuideAsync(team, original.Id);

        copy.Id.Should().NotBe(original.Id);
        copy.Name.Should().Be("Original (copy)");
        var stored = await _context.Assistants.SingleAsync(a => a.Id == copy.Id);
        stored.OwnerTeamId.Should().Be(team);
    }

    [TestMethod]
    public async Task TemplateShadowing_TeamRowWinsAndForeignTeamRejectedById()
    {
        var ownerA = SeedUser("a@test.local", Role.Contributor);
        var ownerB = SeedUser("b@test.local", Role.Contributor);
        var teamA = SeedTeam(ownerA);
        var teamB = SeedTeam(ownerB);
        var serviceA = CreateService(ownerA, Role.Contributor);
        var serviceB = CreateService(ownerB, Role.Contributor);

        var admin = SeedUser("admin@test.local", Role.Admin);
        var adminService = CreateService(admin, Role.Admin);
        var global = await adminService.CreateGuideAsync(null, GuideDto("Shared"));
        var teamRow = await serviceA.CreateGuideAsync(teamA, GuideDto("Shared"));
        await serviceB.CreateGuideAsync(teamB, GuideDto("Shared"));

        var projectA = new Project { Id = Guid.NewGuid(), Title = "P", Slug = "p", TeamId = teamA };
        _context.Projects.Add(projectA);
        _context.SaveChanges();

        var templateService = new GuideAntsApi.Services.NotebookTemplateService(
            new TestServiceScopeFactory(_context),
            EmptySystemGuideCatalogFilter.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<GuideAntsApi.Services.NotebookTemplateService>.Instance);

        var templates = (await templateService.GetTemplatesAsync(projectA.Id)).ToList();
        templates.Should().ContainSingle(t => t.TemplateName == "Shared");
        templates.Single(t => t.TemplateName == "Shared").Id.Should().Be(teamRow.Id);

        // By-id lookup of team B's row from team A's project resolves nothing.
        var byId = await templateService.GetTemplateByIdAsync(teamRow.Id, projectA.Id);
        byId.Should().NotBeNull();
        var foreign = await _context.Assistants.SingleAsync(a => a.Name == "Shared" && a.OwnerTeamId == teamB);
        var foreignLookup = await templateService.GetTemplateByIdAsync(foreign.Id, projectA.Id);
        foreignLookup.Should().BeNull();
    }
}
