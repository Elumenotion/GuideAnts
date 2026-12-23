using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Models.Guides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

/// <summary>
/// §5.7.2 integration: team guide list/read-by-id 404 for non-members,
/// per-scope name behaviour end-to-end, publish into a foreign team rejected.
/// </summary>
[TestClass]
public sealed class TeamGuidesEndpointsTests
{
    private static WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [ClassInitialize]
    public static async Task ClassInitialize(TestContext _)
    {
        var baseFactory = new TestWebApplicationFactory();
        await baseFactory.InitializeAsync();
        _factory = baseFactory;
    }

    [TestInitialize]
    public async Task TestInitializeAsync()
    {
        _client = _factory.CreateClient();
        await ResetAuthStateAsync();
    }

    [TestCleanup]
    public void TestCleanup() => _client.Dispose();

    [TestMethod]
    public async Task TeamGuideListAndReadById_Return404_ForNonMembers()
    {
        var (admin, owner, member, outsider) = await SeedTeamAsync();
        var teamId = await SeedTeamGuideAsync(owner.UserId, "Private Guide");

        AuthCookieTestHelper.SetBearerToken(_client, outsider.Token);
        var listResponse = await _client.GetAsync($"/api/teams/{teamId}/guides");
        listResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var guideId = await GetGuideIdAsync(teamId, "Private Guide");
        var readResponse = await _client.GetAsync($"/api/teams/{teamId}/guides/{guideId}");
        readResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A team Member (not Owner) also gets 404 on the management surface.
        AuthCookieTestHelper.SetBearerToken(_client, member.Token);
        var memberList = await _client.GetAsync($"/api/teams/{teamId}/guides");
        memberList.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The team Owner sees it.
        AuthCookieTestHelper.SetBearerToken(_client, owner.Token);
        var ownerList = await _client.GetAsync($"/api/teams/{teamId}/guides");
        ownerList.StatusCode.Should().Be(HttpStatusCode.OK);
        var guides = await ownerList.Content.ReadFromJsonAsync<List<GuideDto>>(JsonOptions);
        guides.Should().ContainSingle(g => g.Name == "Private Guide");
    }

    [TestMethod]
    public async Task PerScopeNameBehaviour_SameNameAcrossTeamsOk_DuplicateWithinTeam409()
    {
        var (admin, ownerA, _, _) = await SeedTeamAsync();
        var (admin2, ownerB, _, _) = await SeedSecondTeamAsync(admin);
        var teamA = await GetTeamIdForAsync(ownerA.UserId);
        var teamB = await GetTeamIdForAsync(ownerB.UserId);

        AuthCookieTestHelper.SetBearerToken(_client, ownerA.Token);
        var createA = await _client.PostAsJsonAsync($"/api/teams/{teamA}/guides", GuidePayload("Shared Name"));
        createA.StatusCode.Should().Be(HttpStatusCode.Created);

        AuthCookieTestHelper.SetBearerToken(_client, ownerB.Token);
        var createB = await _client.PostAsJsonAsync($"/api/teams/{teamB}/guides", GuidePayload("Shared Name"));
        createB.StatusCode.Should().Be(HttpStatusCode.Created);

        var duplicate = await _client.PostAsJsonAsync($"/api/teams/{teamB}/guides", GuidePayload("Shared Name"));
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [TestMethod]
    public async Task PublishIntoForeignTeamProject_IsRejected()
    {
        var (admin, ownerA, _, _) = await SeedTeamAsync();
        var (admin2, ownerB, _, _) = await SeedSecondTeamAsync(admin);
        var teamA = await GetTeamIdForAsync(ownerA.UserId);
        var teamB = await GetTeamIdForAsync(ownerB.UserId);
        await SeedTeamGuideAsync(ownerA.UserId, "Publishable");
        var guideId = await GetGuideIdAsync(teamA, "Publishable");

        // A project in team B.
        Guid projectBId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project { Id = Guid.NewGuid(), Title = "B Project", Slug = "b-project", TeamId = teamB };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectBId = project.Id;
        }

        AuthCookieTestHelper.SetBearerToken(_client, ownerA.Token);
        var response = await _client.PostAsJsonAsync(
            $"/api/teams/{teamA}/guides/{guideId}/publish",
            new { projectId = projectBId });
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task PublishByNonOwner_IsRejected()
    {
        var (admin, owner, member, outsider) = await SeedTeamAsync();
        var teamId = await GetTeamIdForAsync(owner.UserId);
        await SeedTeamGuideAsync(owner.UserId, "OwnerOnlyPublish");
        var guideId = await GetGuideIdAsync(teamId, "OwnerOnlyPublish");

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project { Id = Guid.NewGuid(), Title = "Team Project", Slug = "team-project", TeamId = teamId };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        foreach (var caller in new[] { member, outsider, admin })
        {
            AuthCookieTestHelper.SetBearerToken(_client, caller.Token);
            var response = await _client.PostAsJsonAsync(
                $"/api/teams/{teamId}/guides/{guideId}/publish",
                new { projectId });
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, "only a team Owner may publish, even a global admin without team-Owner rights");
        }

        AuthCookieTestHelper.SetBearerToken(_client, owner.Token);
        var ownerResponse = await _client.PostAsJsonAsync(
            $"/api/teams/{teamId}/guides/{guideId}/publish",
            new { projectId });
        ownerResponse.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    private static object GuidePayload(string name) => new
    {
        name,
        description = "desc",
        instructions = "instructions"
    };

    private async Task<(AuthSession Admin, AuthSession Owner, AuthSession Member, AuthSession Outsider)> SeedTeamAsync()
    {
        var admin = await RegisterAsync("Admin", "tg.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "tg.owner@example.com", "Password123!");
        var member = await RegisterAsync("Member", "tg.member@example.com", "Password123!");
        var outsider = await RegisterAsync("Outsider", "tg.outsider@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member, outsider })
        {
            var approve = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approve.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var team = new GuideAntsApi.DataModel.Models.Team { Name = "Guide Team", CreatedByUserId = admin.UserId };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        db.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = owner.UserId, Role = TeamRole.Owner });
        db.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = member.UserId, Role = TeamRole.Contributor });
        await db.SaveChangesAsync();
        return (admin, owner, member, outsider);
    }

    private async Task<(AuthSession Admin, AuthSession Owner, AuthSession Member, AuthSession Outsider)> SeedSecondTeamAsync(AuthSession admin)
    {
        var owner = await RegisterAsync("Owner B", "tg.ownerb@example.com", "Password123!");
        var member = await RegisterAsync("Member B", "tg.memberb@example.com", "Password123!");
        var outsider = await RegisterAsync("Outsider B", "tg.outsiderb@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member, outsider })
        {
            var approve = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approve.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var team = new GuideAntsApi.DataModel.Models.Team { Name = "Guide Team B", CreatedByUserId = admin.UserId };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        db.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = owner.UserId, Role = TeamRole.Owner });
        await db.SaveChangesAsync();
        return (admin, owner, member, outsider);
    }

    private async Task<Guid> GetTeamIdForAsync(Guid ownerUserId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.TeamMemberships
            .Where(m => m.UserId == ownerUserId && m.Role == TeamRole.Owner)
            .Select(m => m.TeamId)
            .FirstAsync();
    }

    private async Task<Guid> SeedTeamGuideAsync(Guid ownerUserId, string name)
    {
        var teamId = await GetTeamIdForAsync(ownerUserId);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var guide = new Assistant
        {
            Id = Guid.NewGuid(),
            Kind = AssistantKind.Guide,
            Name = name,
            Description = "desc",
            Instructions = "instructions",
            OwnerTeamId = teamId,
            IsActive = true,
            Created = DateTime.UtcNow
        };
        db.Assistants.Add(guide);
        await db.SaveChangesAsync();
        return teamId;
    }

    private async Task<Guid> GetGuideIdAsync(Guid teamId, string name)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Assistants
            .Where(a => a.OwnerTeamId == teamId && a.Name == name)
            .Select(a => a.Id)
            .FirstAsync();
    }

    private async Task<AuthSession> RegisterAsync(string name, string email, string password)
    {
        AuthCookieTestHelper.SetBearerToken(_client, null);
        var response = await _client.PostAsJsonAsync("/api/auth/register", new { name, email, password });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<AuthResponse>();
        body.Should().NotBeNull();
        var token = AuthCookieTestHelper.ReadAuthToken(response);
        token.Should().NotBeNullOrWhiteSpace();
        return new AuthSession(body!.UserId, body.Name, body.Email, body.Role, body.MustChangePassword, token!);
    }

    private static async Task ResetAuthStateAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.NotebookConversationMessages.ExecuteUpdateAsync(set => set
            .SetProperty(m => m.UserId, (Guid?)null)
            .SetProperty(m => m.LastEditedByUserId, (Guid?)null));
        await db.MessageEditHistories.ExecuteUpdateAsync(set => set.SetProperty(h => h.FirstEditedByUserId, (Guid?)null));
        await db.UserProjectContextOptions.ExecuteDeleteAsync();
        // Scheduled-job rows created by other test classes reference Users;
        // clear them before the user wipe so the shared DB reset succeeds.
        await db.ProjectScheduledJobRuns.ExecuteDeleteAsync();
        await db.ProjectScheduledJobs.ExecuteDeleteAsync();
        await db.ProjectUserRoles.ExecuteDeleteAsync();
        await db.TeamMemberships.ExecuteDeleteAsync();
        // Projects.TeamId is NOT NULL: re-point every project at the System
        // team (created by the EnforceProjectTeam migration) instead of
        // nulling it, so the Teams wipe below cannot orphan a TeamId.
        await db.Projects.ExecuteUpdateAsync(set => set.SetProperty(
            pr => pr.TeamId,
            GuideAntsApi.Services.Bootstrap.GuideAntsSystemSeeder.SystemTeamId));
        await db.Assistants.ExecuteUpdateAsync(set => set.SetProperty(a => a.OwnerTeamId, (Guid?)null));
        await db.Teams
            .Where(tm => tm.Id != GuideAntsApi.Services.Bootstrap.GuideAntsSystemSeeder.SystemTeamId)
            .ExecuteDeleteAsync();
        await db.UserRoles.ExecuteDeleteAsync();
        await db.Users.ExecuteDeleteAsync();
    }

    private sealed record AuthResponse(Guid UserId, string Name, string Email, string Role, bool MustChangePassword);

    private sealed record AuthSession(Guid UserId, string Name, string Email, string Role, bool MustChangePassword, string Token);
}
