using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Services.Team;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

[TestClass]
public sealed class ProjectTeamEndpointsTests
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
    public async Task OnlyTeamMembersCanBeAdded_AndAvailableUsersAreExactlyTeamMembersNotOnProject()
    {
        var admin = await RegisterAsync("Admin", "pt.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "pt.owner@example.com", "Password123!");
        var member = await RegisterAsync("Member", "pt.member@example.com", "Password123!");
        var outsider = await RegisterAsync("Outsider", "pt.outsider@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member, outsider })
        {
            var approveResponse = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var teamId = await CreateTeamWithMembersAsync(admin, owner, new[] { member });

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "PT Project",
                Slug = $"pt-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = teamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = owner.UserId,
                Role = ProjectRole.Owner
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        AuthCookieTestHelper.SetBearerToken(_client, owner.Token);

        var availableResponse = await _client.GetAsync($"/api/projects/{projectId}/roles/available-users");
        availableResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var available = await availableResponse.Content.ReadFromJsonAsync<List<ProjectMemberDto>>(JsonOptions);
        available!.Should().ContainSingle(user => user.UserId == member.UserId);

        var addOutsiderResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = outsider.UserId, role = ProjectRole.Reader.ToString() });
        addOutsiderResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var addResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = member.UserId, role = ProjectRole.Reader.ToString() });
        addResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await addResponse.Content.ReadFromJsonAsync<ProjectMemberDetailDto>(JsonOptions);
        detail!.Members.Should().Contain(m => m.UserId == member.UserId && m.ProjectRole == ProjectRole.Reader);

        var availableAfter = await _client.GetAsync($"/api/projects/{projectId}/roles/available-users");
        var availableAfterList = await availableAfter.Content.ReadFromJsonAsync<List<ProjectMemberDto>>(JsonOptions);
        availableAfterList!.Should().BeEmpty();
    }

    [TestMethod]
    public async Task Authorization_ProjectOwnerAndTeamOwnerCanStaff_OthersGet404()
    {
        var admin = await RegisterAsync("Admin", "authz.pt.admin@example.com", "Password123!");
        var teamOwner = await RegisterAsync("Team Owner", "authz.pt.teamowner@example.com", "Password123!");
        var projectOwner = await RegisterAsync("Project Owner", "authz.pt.projectowner@example.com", "Password123!");
        var plainContributor = await RegisterAsync("Plain", "authz.pt.plain@example.com", "Password123!");
        var teamMember = await RegisterAsync("Team Member", "authz.pt.teammember@example.com", "Password123!");
        var target = await RegisterAsync("Target", "authz.pt.target@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { teamOwner, projectOwner, plainContributor, teamMember, target })
        {
            var approveResponse = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var teamId = await CreateTeamWithMembersAsync(
            admin, teamOwner, new[] { projectOwner, teamMember, target });

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "Authz Project",
                Slug = $"authz-pt-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = teamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = projectOwner.UserId,
                Role = ProjectRole.Owner
            });
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = plainContributor.UserId,
                Role = ProjectRole.Contributor
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        // A plain Contributor (project role) cannot staff.
        AuthCookieTestHelper.SetBearerToken(_client, plainContributor.Token);
        var contributorResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = teamMember.UserId, role = ProjectRole.Reader.ToString() });
        contributorResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A team Member who is not the project Owner cannot staff.
        AuthCookieTestHelper.SetBearerToken(_client, teamMember.Token);
        var teamMemberResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = target.UserId, role = ProjectRole.Reader.ToString() });
        teamMemberResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A non-member cannot staff.
        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var nonMemberResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = target.UserId, role = ProjectRole.Reader.ToString() });
        nonMemberResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The team Owner can staff.
        AuthCookieTestHelper.SetBearerToken(_client, teamOwner.Token);
        var teamOwnerResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = teamMember.UserId, role = ProjectRole.Reader.ToString() });
        teamOwnerResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // The project Owner can staff.
        AuthCookieTestHelper.SetBearerToken(_client, projectOwner.Token);
        var projectOwnerResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = target.UserId, role = ProjectRole.Contributor.ToString() });
        projectOwnerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [TestMethod]
    public async Task Guards_ProjectOwnerCannotBeDemotedOrRemoved_AndBulkPreservesOwner()
    {
        var admin = await RegisterAsync("Admin", "guard.pt.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "guard.pt.owner@example.com", "Password123!");
        var member = await RegisterAsync("Member", "guard.pt.member@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member })
        {
            var approveResponse = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var teamId = await CreateTeamWithMembersAsync(admin, owner, new[] { member });

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "Guard Project",
                Slug = $"guard-pt-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = teamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = owner.UserId,
                Role = ProjectRole.Owner
            });
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = member.UserId,
                Role = ProjectRole.Reader
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        AuthCookieTestHelper.SetBearerToken(_client, owner.Token);

        var demoteResponse = await _client.PatchAsJsonAsync(
            $"/api/projects/{projectId}/roles/{owner.UserId}",
            new { role = ProjectRole.Reader.ToString() });
        demoteResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var removeResponse = await _client.DeleteAsync($"/api/projects/{projectId}/roles/{owner.UserId}");
        removeResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var bulkDropsOwnerResponse = await _client.PutAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { members = new[] { new { userId = member.UserId, role = ProjectRole.Reader.ToString() } } });
        bulkDropsOwnerResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var bulkKeepsOwnerResponse = await _client.PutAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new
            {
                members = new[]
                {
                    new { userId = owner.UserId, role = ProjectRole.Owner.ToString() },
                    new { userId = member.UserId, role = ProjectRole.Contributor.ToString() }
                }
            });
        bulkKeepsOwnerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await bulkKeepsOwnerResponse.Content.ReadFromJsonAsync<ProjectMemberDetailDto>(JsonOptions);
        detail!.Members.Should().Contain(m => m.UserId == member.UserId && m.ProjectRole == ProjectRole.Contributor);
    }

    [TestMethod]
    public async Task SelfServe_GlobalAdminInsertsOwnRowBecomesOwnerAndSeesProject()
    {
        var admin = await RegisterAsync("Admin", "self.pt.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "self.pt.owner@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var approveResponse = await _client.PostAsJsonAsync(
            $"/api/admin/users/{owner.UserId}/approve", new { role = Role.Contributor.ToString() });
        approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var teamId = await CreateTeamWithMembersAsync(admin, owner, Array.Empty<AuthSession>());

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "Self-serve Project",
                Slug = $"self-pt-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = teamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = owner.UserId,
                Role = ProjectRole.Owner
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        // The admin has no project access by default (D1).
        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        (await _client.GetAsync($"/api/projects/{projectId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The admin cannot insert a row for another user.
        var otherUserResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = owner.UserId, role = ProjectRole.Reader.ToString() });
        otherUserResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The admin inserts their own row as Reader, then promotes themselves to Owner.
        var selfAddResponse = await _client.PostAsJsonAsync(
            $"/api/projects/{projectId}/roles",
            new { userId = admin.UserId, role = ProjectRole.Reader.ToString() });
        selfAddResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var selfPromoteResponse = await _client.PatchAsJsonAsync(
            $"/api/projects/{projectId}/roles/{admin.UserId}",
            new { role = ProjectRole.Owner.ToString() });
        selfPromoteResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // The row is attributed to the acting admin.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.ProjectUserRoles.SingleAsync(r => r.ProjectId == projectId && r.UserId == admin.UserId);
            row.Role.Should().Be(ProjectRole.Owner);
            row.AssignedByUserId.Should().Be(admin.UserId);
        }

        // The admin now sees and can use the project.
        (await _client.GetAsync($"/api/projects/{projectId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var projectsResponse = await _client.GetAsync("/api/projects");
        projectsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var projects = await projectsResponse.Content.ReadFromJsonAsync<JsonElement>();
        projects.GetArrayLength().Should().BeGreaterThan(0);
    }

    [TestMethod]
    public async Task RemovingUserFromTeam_RemovesProjectAccessImmediately()
    {
        var admin = await RegisterAsync("Admin", "cascade.pt.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "cascade.pt.owner@example.com", "Password123!");
        var member = await RegisterAsync("Member", "cascade.pt.member@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member })
        {
            var approveResponse = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var teamId = await CreateTeamWithMembersAsync(admin, owner, new[] { member });

        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "Cascade Project",
                Slug = $"cascade-pt-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = teamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = owner.UserId,
                Role = ProjectRole.Owner
            });
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = member.UserId,
                Role = ProjectRole.Contributor
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        // The member can see the project.
        AuthCookieTestHelper.SetBearerToken(_client, member.Token);
        (await _client.GetAsync($"/api/projects/{projectId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Remove the member from the team (P3 endpoint).
        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var removeResponse = await _client.DeleteAsync($"/api/admin/teams/{teamId}/members/{member.UserId}");
        removeResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // The member's project access is gone immediately, no re-login.
        AuthCookieTestHelper.SetBearerToken(_client, member.Token);
        (await _client.GetAsync($"/api/projects/{projectId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await _client.GetAsync($"/api/projects/{projectId}/details")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Guid> CreateTeamWithMembersAsync(
        AuthSession admin,
        AuthSession initialOwner,
        IEnumerable<AuthSession> additionalMembers)
    {
        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var createResponse = await _client.PostAsJsonAsync(
            "/api/admin/teams",
            new { name = $"PT Team {Guid.NewGuid():N}", initialOwnerUserId = initialOwner.UserId });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);
        created.Should().NotBeNull();

        foreach (var member in additionalMembers)
        {
            var addResponse = await _client.PostAsJsonAsync(
                $"/api/admin/teams/{created!.TeamId}/members",
                new { userId = member.UserId, role = TeamRole.Contributor.ToString() });
            addResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        return created!.TeamId;
    }

    private async Task<AuthSession> RegisterAsync(string name, string email, string password)
    {
        AuthCookieTestHelper.SetBearerToken(_client, null);

        var response = await _client.PostAsJsonAsync("/api/auth/register", new
        {
            name,
            email,
            password
        });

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
        // Scheduled jobs reference Users (Restrict) and Projects; other test
        // classes may leave rows behind in the shared container, so clear
        // them before deleting Users (same pattern as BaseEndpointTest).
        await db.ProjectScheduledJobRuns.ExecuteDeleteAsync();
        await db.ProjectScheduledJobs.ExecuteDeleteAsync();
        await db.UserRoles.ExecuteDeleteAsync();
        await db.Users.ExecuteDeleteAsync();
    }

    private sealed record AuthResponse(
        Guid UserId,
        string Name,
        string Email,
        string Role,
        bool MustChangePassword);

    private sealed record AuthSession(
        Guid UserId,
        string Name,
        string Email,
        string Role,
        bool MustChangePassword,
        string Token);
}
