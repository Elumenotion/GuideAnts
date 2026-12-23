using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net;
using System.Net.Http.Json;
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
public sealed class AdminTeamsEndpointsTests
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
    public void TestCleanup()
    {
        _client.Dispose();
    }

    [TestMethod]
    public async Task NonAdmins_GetForbidden_FromEveryAdminTeamRoute_IncludingDelete()
    {
        var admin = await RegisterAsync("Admin", "authz.admin@example.com", "Password123!");
        var pendingUser = await RegisterAsync("Pending", "authz.pending@example.com", "Password123!");

        // Seed a team owned by the pending user so the team-Owner case is exercised.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var team = new GuideAntsApi.DataModel.Models.Team
            {
                Name = "Authz Team",
                CreatedByUserId = admin.UserId
            };
            db.Teams.Add(team);
            await db.SaveChangesAsync();
            db.TeamMemberships.Add(new TeamMembership
            {
                TeamId = team.Id,
                UserId = pendingUser.UserId,
                Role = TeamRole.Owner
            });
            await db.SaveChangesAsync();
        }

        var teamId = await _factory.Services.CreateScope().ServiceProvider
            .GetRequiredService<ApplicationDbContext>()
            .Teams.Select(team => team.Id).FirstAsync();

        AuthCookieTestHelper.SetBearerToken(_client, pendingUser.Token);

        var listResponse = await _client.GetAsync("/api/admin/teams");
        var createResponse = await _client.PostAsJsonAsync("/api/admin/teams", new { name = "Nope" });
        var detailResponse = await _client.GetAsync($"/api/admin/teams/{teamId}");
        var renameResponse = await _client.PutAsJsonAsync($"/api/admin/teams/{teamId}", new { name = "Renamed" });
        var deleteResponse = await _client.DeleteAsync($"/api/admin/teams/{teamId}");
        var addMemberResponse = await _client.PostAsJsonAsync(
            $"/api/admin/teams/{teamId}/members",
            new { userId = admin.UserId, role = TeamRole.Contributor.ToString() });
        var changeRoleResponse = await _client.PutAsJsonAsync(
            $"/api/admin/teams/{teamId}/members/{admin.UserId}",
            new { role = TeamRole.Owner.ToString() });
        var removeMemberResponse = await _client.DeleteAsync($"/api/admin/teams/{teamId}/members/{admin.UserId}");

        listResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        createResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        detailResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        renameResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        addMemberResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        changeRoleResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        removeMemberResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The team survives the forbidden delete attempt.
        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Teams.AnyAsync(team => team.Id == teamId)).Should().BeTrue();
    }

    [TestMethod]
    public async Task FullAdminFlow_CreateTeam_AddApprovedUser_Rename_AndMemberSeesOnlyTheirTeams()
    {
        var admin = await RegisterAsync("Admin", "flow.admin@example.com", "Password123!");
        var user = await RegisterAsync("New User", "flow.user@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);

        var createResponse = await _client.PostAsJsonAsync("/api/admin/teams", new { name = "Flow Team" });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);
        created.Should().NotBeNull();
        created!.Name.Should().Be("Flow Team");
        created.CreatedByUserId.Should().Be(admin.UserId);

        // A pending user cannot be added until approved.
        var addPendingResponse = await _client.PostAsJsonAsync(
            $"/api/admin/teams/{created.TeamId}/members",
            new { userId = user.UserId, role = TeamRole.Contributor.ToString() });
        addPendingResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var approveResponse = await _client.PostAsJsonAsync(
            $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
        approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var addResponse = await _client.PostAsJsonAsync(
            $"/api/admin/teams/{created.TeamId}/members",
            new { userId = user.UserId, role = TeamRole.Contributor.ToString() });
        addResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var detail = await addResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);
        detail!.Members.Should().ContainSingle(member =>
            member.UserId == user.UserId && member.TeamRole == TeamRole.Contributor && member.GlobalRole == Role.Contributor);

        var renameResponse = await _client.PutAsJsonAsync(
            $"/api/admin/teams/{created.TeamId}", new { name = "Flow Team Renamed" });
        renameResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var listResponse = await _client.GetAsync("/api/admin/teams");
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var teams = await listResponse.Content.ReadFromJsonAsync<List<TeamSummaryDto>>(JsonOptions);
        teams!.Should().ContainSingle(summary =>
            summary.TeamId == created.TeamId && summary.MemberCount == 1 && summary.Name == "Flow Team Renamed");

        // The approved user sees exactly their own team.
        AuthCookieTestHelper.SetBearerToken(_client, user.Token);
        var myTeamsResponse = await _client.GetAsync("/api/teams/me");
        myTeamsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var myTeams = await myTeamsResponse.Content.ReadFromJsonAsync<List<TeamReadDto>>(JsonOptions);
        myTeams!.Should().ContainSingle(team =>
            team.TeamId == created.TeamId && team.TeamRole == TeamRole.Contributor);

        var teamResponse = await _client.GetAsync($"/api/teams/{created.TeamId}");
        teamResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [TestMethod]
    public async Task GetTeamById_ReturnsNotFound_ForNonMembers()
    {
        var admin = await RegisterAsync("Admin", "member.admin@example.com", "Password123!");
        var outsider = await RegisterAsync("Outsider", "member.outsider@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var approveResponse = await _client.PostAsJsonAsync(
            $"/api/admin/users/{outsider.UserId}/approve", new { role = Role.Reader.ToString() });
        approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var createResponse = await _client.PostAsJsonAsync("/api/admin/teams", new { name = "Members Only" });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);

        AuthCookieTestHelper.SetBearerToken(_client, outsider.Token);
        var response = await _client.GetAsync($"/api/teams/{created!.TeamId}");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var myTeamsResponse = await _client.GetAsync("/api/teams/me");
        myTeamsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var myTeams = await myTeamsResponse.Content.ReadFromJsonAsync<List<TeamReadDto>>(JsonOptions);
        myTeams.Should().BeEmpty();
    }

    [TestMethod]
    public async Task RemoveMember_RefusesLastOwner_AndCascadesProjectRoles()
    {
        var admin = await RegisterAsync("Admin", "guard.admin@example.com", "Password123!");
        var owner = await RegisterAsync("Owner", "guard.owner@example.com", "Password123!");
        var member = await RegisterAsync("Member", "guard.member@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        foreach (var user in new[] { owner, member })
        {
            var approveResponse = await _client.PostAsJsonAsync(
                $"/api/admin/users/{user.UserId}/approve", new { role = Role.Contributor.ToString() });
            approveResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var createResponse = await _client.PostAsJsonAsync(
            "/api/admin/teams",
            new { name = "Guard Team", initialOwnerUserId = owner.UserId });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);
        created!.Members.Should().ContainSingle(member => member.UserId == owner.UserId && member.TeamRole == TeamRole.Owner);

        var addResponse = await _client.PostAsJsonAsync(
            $"/api/admin/teams/{created.TeamId}/members",
            new { userId = member.UserId, role = TeamRole.Contributor.ToString() });
        addResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Removing the only Owner is refused.
        var removeOwnerResponse = await _client.DeleteAsync(
            $"/api/admin/teams/{created.TeamId}/members/{owner.UserId}");
        removeOwnerResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Seed a project role for the member, then remove them: the project role goes too.
        Guid projectId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var project = new Project
            {
                Title = "Guard Project",
                Slug = $"guard-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = created.TeamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            db.ProjectUserRoles.Add(new ProjectUserRole
            {
                ProjectId = project.Id,
                UserId = member.UserId,
                Role = ProjectRole.Contributor
            });
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        var removeResponse = await _client.DeleteAsync(
            $"/api/admin/teams/{created.TeamId}/members/{member.UserId}");
        removeResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.TeamMemberships.AnyAsync(m => m.TeamId == created.TeamId && m.UserId == member.UserId))
            .Should().BeFalse();
        (await verifyDb.ProjectUserRoles.AnyAsync(r => r.ProjectId == projectId && r.UserId == member.UserId))
            .Should().BeFalse();
    }

    [TestMethod]
    public async Task DeleteTeam_RemovesProjectsNotebooksFilesPublishedGuidesAndDependents()
    {
        var admin = await RegisterAsync("Admin", "delete.admin@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var createResponse = await _client.PostAsJsonAsync("/api/admin/teams", new { name = "Doomed Team" });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);

        Guid projectId;
        Guid notebookId;
        Guid teamGuideId;
        Guid globalGuideId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            globalGuideId = await db.Assistants
                .Where(assistant => assistant.Kind == AssistantKind.Guide && assistant.IsActive)
                .Select(assistant => assistant.Id)
                .FirstAsync();

            var project = new Project
            {
                Title = "Doomed Project",
                Slug = $"doomed-{Guid.NewGuid():N}",
                Description = string.Empty,
                TeamId = created!.TeamId,
                Created = DateTime.UtcNow
            };
            db.Projects.Add(project);
            await db.SaveChangesAsync();
            projectId = project.Id;

            var notebook = new Notebook
            {
                Title = "Doomed Notebook",
                Slug = $"doomed-nb-{Guid.NewGuid():N}",
                ProjectId = projectId,
                GuideId = globalGuideId,
                Created = DateTime.UtcNow
            };
            db.Notebooks.Add(notebook);
            await db.SaveChangesAsync();
            notebookId = notebook.Id;

            var teamGuide = new Assistant
            {
                Name = $"Doomed Guide {Guid.NewGuid():N}",
                Kind = AssistantKind.Guide,
                IsActive = true,
                OwnerTeamId = created.TeamId
            };
            db.Assistants.Add(teamGuide);
            await db.SaveChangesAsync();
            teamGuideId = teamGuide.Id;

            db.PublishedGuides.Add(new PublishedGuide
            {
                GuideId = teamGuideId,
                NotebookId = notebookId,
                Active = true,
                AuthMode = PublishedGuideAuthMode.Anonymous,
                Created = DateTime.UtcNow
            });

            var publishedApi = new ProjectPublishedApi
            {
                ProjectId = projectId,
                Created = DateTime.UtcNow
            };
            db.ProjectPublishedApis.Add(publishedApi);
            await db.SaveChangesAsync();
            db.ProjectPublishedApiModels.Add(new ProjectPublishedApiModel
            {
                ProjectPublishedApiId = publishedApi.Id,
                GuideId = teamGuideId,
                Created = DateTime.UtcNow
            });

            db.ContentFiles.Add(new ContentFile
            {
                FileName = $"doomed-{Guid.NewGuid():N}.txt",
                Path = $"doomed-{Guid.NewGuid():N}.txt",
                ProjectId = projectId
            });
            await db.SaveChangesAsync();
        }

        var deleteResponse = await _client.DeleteAsync($"/api/admin/teams/{created!.TeamId}");
        var deleteBody = await deleteResponse.Content.ReadAsStringAsync();
        deleteResponse.StatusCode.Should().Be(HttpStatusCode.NoContent, deleteBody);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Teams.AnyAsync(team => team.Id == created.TeamId)).Should().BeFalse();
        (await verifyDb.TeamMemberships.AnyAsync(m => m.TeamId == created.TeamId)).Should().BeFalse();
        (await verifyDb.Projects.AnyAsync(project => project.Id == projectId)).Should().BeFalse();
        (await verifyDb.Notebooks.AnyAsync(notebook => notebook.Id == notebookId)).Should().BeFalse();
        (await verifyDb.ContentFiles.AnyAsync(file => file.ProjectId == projectId)).Should().BeFalse();
        (await verifyDb.Assistants.AnyAsync(assistant => assistant.Id == teamGuideId)).Should().BeFalse();
        (await verifyDb.PublishedGuides.AnyAsync(published => published.GuideId == teamGuideId)).Should().BeFalse();
        (await verifyDb.ProjectPublishedApiModels.AnyAsync(model => model.GuideId == teamGuideId)).Should().BeFalse();
        // The global guide that the notebook used is untouched.
        (await verifyDb.Assistants.AnyAsync(assistant => assistant.Id == globalGuideId)).Should().BeTrue();
    }

    [TestMethod]
    public async Task DeleteTeam_RejectsOutOfOrderDelete_ViaRestrictForeignKey()
    {
        var admin = await RegisterAsync("Admin", "restrict.admin@example.com", "Password123!");

        AuthCookieTestHelper.SetBearerToken(_client, admin.Token);
        var createResponse = await _client.PostAsJsonAsync("/api/admin/teams", new { name = "Restrict Team" });
        createResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createResponse.Content.ReadFromJsonAsync<TeamDetailDto>(JsonOptions);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Assistants.Add(new Assistant
            {
                Name = $"Restrict Guide {Guid.NewGuid():N}",
                Kind = AssistantKind.Guide,
                IsActive = true,
                OwnerTeamId = created!.TeamId
            });
            await db.SaveChangesAsync();
        }

        // Hand-crafted out-of-order delete: the Team row first, while a guide
        // still references it. The Restrict FK on Assistant.OwnerTeamId must reject it.
        using var deleteScope = _factory.Services.CreateScope();
        var deleteDb = deleteScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var team = await deleteDb.Teams.SingleAsync(candidate => candidate.Id == created!.TeamId);
        deleteDb.Teams.Remove(team);
        Func<Task> deleteTeamRow = () => deleteDb.SaveChangesAsync();
        await deleteTeamRow.Should().ThrowAsync<DbUpdateException>();

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Teams.AnyAsync(candidate => candidate.Id == created.TeamId)).Should().BeTrue();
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
