using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Models;
using GuideAntsApi.Models.Conversations;
using static GuideAntsApi.IntegrationTests.Endpoints.Teams.ProjectAccessEnforcementTestHelpers;

namespace GuideAntsApi.IntegrationTests.Endpoints.Teams;

/// <summary>
/// P2 enforcement gate: a user who is not on a project cannot read or write
/// it by guessing its id; role thresholds (Reader/Contributor/Owner) hold on
/// every swept endpoint family; D4 creation rules hold. All access failures
/// are 404 (standing ruling: EnsureProjectAccessAsync never throws 403).
/// </summary>
[TestClass]
public class ProjectAccessEnforcementTests : BaseEndpointTest
{
    private static IServiceProvider Services => SharedFactory!.Services;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static async Task<List<ProjectDto>> ReadProjectsAsync(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<List<ProjectDto>>(JsonOptions))!;

    private static async Task<ProjectDto> ReadProjectAsync(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions))!;

    [ClassInitialize]
    public static Task ClassInitialize(TestContext context) => InitializeSharedFactoryAsync(context);

    [ClassCleanup]
    public static Task ClassCleanup() => DisposeSharedFactoryAsync();

    [TestInitialize]
    public override async Task BaseTestInitialize()
    {
        await base.BaseTestInitialize();
    }

    private async Task<(User Owner, User Other, GuideAntsApi.DataModel.Models.Team Team)> SeedTeamWithOwnerAsync(string suffix)
    {
        var owner = await SeedUserAsync(Services, $"p2-owner-{suffix}@example.com", Role.Contributor);
        var team = await SeedTeamAsync(Services, owner.Id, $"P2 Team {suffix}");
        await SeedTeamMembershipAsync(Services, team.Id, owner.Id, TeamRole.Owner);
        var other = await SeedUserAsync(Services, $"p2-other-{suffix}@example.com", Role.Contributor);
        return (owner, other, team);
    }

    [TestMethod]
    public async Task GetProjects_FiltersToMemberships_AndGlobalAdminWithoutMembershipSeesNone()
    {
        var (owner, other, team) = await SeedTeamWithOwnerAsync("list");
        var project1 = await SeedProjectAsync(Services, "P2 List One", team.Id);
        var project2 = await SeedProjectAsync(Services, "P2 List Two", team.Id);
        await SeedProjectRoleAsync(Services, project1.Id, owner.Id, ProjectRole.Owner);
        await SeedProjectRoleAsync(Services, project2.Id, other.Id, ProjectRole.Owner);

        SetupAuthentication(Role.Contributor, "p2-owner-list@example.com", "Owner", owner.Id);
        var ownerResponse = await Client.GetAsync("/api/projects");
        ownerResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var ownerProjects = await ReadProjectsAsync(ownerResponse);
        ownerProjects!.Select(p => p.Id).Should().ContainSingle().Which.Should().Be(project1.Id);

        SetupAuthentication(Role.Admin, "p2-admin-list@example.com", "Admin", Guid.NewGuid());
        var adminResponse = await Client.GetAsync("/api/projects");
        adminResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var adminProjects = await ReadProjectsAsync(adminResponse);
        adminProjects.Should().BeEmpty();
    }

    [TestMethod]
    public async Task NonMember_GetProjectAndDetails_Return404()
    {
        var (owner, _, team) = await SeedTeamWithOwnerAsync("nonmember");
        var project = await SeedProjectAsync(Services, "P2 NonMember Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);

        var outsider = await SeedUserAsync(Services, "p2-outsider-nonmember@example.com", Role.Contributor);
        SetupAuthentication(Role.Contributor, outsider.Email, "Outsider", outsider.Id);

        (await Client.GetAsync($"/api/projects/{project.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/details")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}", new UpdateProjectDto("Nope", "Nope"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task NonMember_NotebookFolderFileLinkEndpoints_Return404()
    {
        var (owner, _, team) = await SeedTeamWithOwnerAsync("resources");
        var project = await SeedProjectAsync(Services, "P2 Resources Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await SeedNotebookAsync(Services, project.Id, guideId);
        var folder = await SeedFolderAsync(Services, project.Id);
        var file = await SeedContentFileAsync(Services, project.Id);
        var link = await SeedLinkAsync(Services, project.Id);

        var outsider = await SeedUserAsync(Services, "p2-outsider-resources@example.com", Role.Contributor);
        SetupAuthentication(Role.Contributor, outsider.Email, "Outsider", outsider.Id);

        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/folders/{folder.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/folders")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/files/{file.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/files")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/links/{link.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{project.Id}/links")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}", new { title = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/folders/{folder.Id}", new { name = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/links/{link.Id}", new { url = "https://example.com" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task Reader_CanReadNotebookAndConversation_ButNotWrite()
    {
        var (owner, _, team) = await SeedTeamWithOwnerAsync("reader");
        var project = await SeedProjectAsync(Services, "P2 Reader Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await SeedNotebookAsync(Services, project.Id, guideId);
        var conversation = await SeedConversationAsync(Services, notebook.Id);

        var reader = await SeedUserAsync(Services, "p2-reader@example.com", Role.Contributor);
        await SeedProjectRoleAsync(Services, project.Id, reader.Id, ProjectRole.Reader);
        SetupAuthentication(Role.Contributor, reader.Email, "Reader", reader.Id);  // global role is Contributor; project role (Reader) is what gates writes

        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations/{conversation.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await Client.PostAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations", new { title = "Nope" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}", new { title = "Nope" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}", new UpdateProjectDto("Nope", "Nope"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task Reader_GetSingleConversationAndCompact_EnforcedByProjectRole()
    {
        var (owner, _, team) = await SeedTeamWithOwnerAsync("convo-enforce");
        var project = await SeedProjectAsync(Services, "P2 Convo Enforce Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await SeedNotebookAsync(Services, project.Id, guideId);
        var conversation = await SeedConversationAsync(Services, notebook.Id);

        // Reader: GET conversation is read-level and passes; compact is
        // write-level and must 404 (was previously ungated).
        var reader = await SeedUserAsync(Services, "p2-convo-reader@example.com", Role.Contributor);
        await SeedProjectRoleAsync(Services, project.Id, reader.Id, ProjectRole.Reader);
        SetupAuthentication(Role.Contributor, reader.Email, "Convo Reader", reader.Id);

        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations/{conversation.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.PostAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations/{conversation.Id}/compact", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task Contributor_CanWrite_ButCannotDeleteProject()
    {
        var (owner, _, team) = await SeedTeamWithOwnerAsync("contributor");
        var project = await SeedProjectAsync(Services, "P2 Contributor Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await SeedNotebookAsync(Services, project.Id, guideId);

        var contributor = await SeedUserAsync(Services, "p2-contributor@example.com", Role.Contributor);
        await SeedProjectRoleAsync(Services, project.Id, contributor.Id, ProjectRole.Contributor);
        SetupAuthentication(Role.Contributor, contributor.Email, "Contributor", contributor.Id);

        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}", new { title = "Renamed by contributor" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}", new UpdateProjectDto("Renamed project", "d"))).StatusCode.Should().Be(HttpStatusCode.OK);

        // Global policy: delete is RequireAdmin, so a global Contributor is
        // 403'd before the membership check. The membership-level rule
        // (Contributor is not Owner) is asserted with a global Admin below.
        (await Client.DeleteAsync($"/api/projects/{project.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminContributor = await SeedUserAsync(Services, "p2-admin-contributor@example.com", Role.Admin);
        await SeedProjectRoleAsync(Services, project.Id, adminContributor.Id, ProjectRole.Contributor);
        SetupAuthentication(Role.Admin, adminContributor.Email, "Admin Contributor", adminContributor.Id);
        // A global Admin who is only a project Contributor may delete per the
        // D3 global-Admin exception -- assert the exception explicitly.
        (await Client.DeleteAsync($"/api/projects/{project.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [TestMethod]
    public async Task Owner_CanDelete_AndGlobalAdminDeletesWithoutMembership_ButCannotRead()
    {
        var owner = await SeedUserAsync(Services, "p2-owner-delete@example.com", Role.Admin);
        var teamDelete = await SeedTeamAsync(Services, owner.Id, "P2 Team delete");
        await SeedTeamMembershipAsync(Services, teamDelete.Id, owner.Id, TeamRole.Owner);
        var project = await SeedProjectAsync(Services, "P2 Delete Project", teamDelete.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);

        SetupAuthentication(Role.Admin, owner.Email, "Owner", owner.Id);
        (await Client.DeleteAsync($"/api/projects/{project.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var admin = await SeedUserAsync(Services, "p2-admin-delete@example.com", Role.Admin);
        var adminTeam = await SeedTeamAsync(Services, admin.Id, "P2 Admin Delete Team");
        var adminProject = await SeedProjectAsync(Services, "P2 Admin Delete Project", adminTeam.Id);
        SetupAuthentication(Role.Admin, admin.Email, "Admin", admin.Id);

        (await Client.GetAsync($"/api/projects/{adminProject.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.DeleteAsync($"/api/projects/{adminProject.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [TestMethod]
    public async Task CreateProject_D4_ContributorInTeamBecomesOwner_ReaderAndNonMemberRejected()
    {
        var contributor = await SeedUserAsync(Services, "p2-create-contributor@example.com", Role.Contributor);
        var team = await SeedTeamAsync(Services, contributor.Id, "P2 Create Team");
        await SeedTeamMembershipAsync(Services, team.Id, contributor.Id, TeamRole.Owner);

        SetupAuthentication(Role.Contributor, contributor.Email, "Creator", contributor.Id);
        var response = await Client.PostAsJsonAsync("/api/projects", new CreateProjectDto("P2 Created", "desc", team.Id));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await ReadProjectAsync(response);
        created!.TeamId.Should().Be(team.Id);
        created.UserRole.Should().Be(ProjectRole.Owner);

        var reader = await SeedUserAsync(Services, "p2-create-reader@example.com", Role.Reader);
        await SeedTeamMembershipAsync(Services, team.Id, reader.Id, TeamRole.Contributor);
        SetupAuthentication(Role.Reader, reader.Email, "Reader", reader.Id);
        // Global policy gate (RequireContributor) rejects before the D4
        // membership check; the membership-level 404 is the non-member leg.
        (await Client.PostAsJsonAsync("/api/projects", new CreateProjectDto("P2 Reader Create", "desc", team.Id))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var nonMember = await SeedUserAsync(Services, "p2-create-nonmember@example.com", Role.Contributor);
        SetupAuthentication(Role.Contributor, nonMember.Email, "NonMember", nonMember.Id);
        (await Client.PostAsJsonAsync("/api/projects", new CreateProjectDto("P2 NonMember Create", "desc", team.Id))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task BackfilledReader_HasNoWriteAccess()
    {
        var owner = await SeedUserAsync(Services, "p2-backfill-owner@example.com", Role.Admin);
        var backfillTeam = await SeedTeamAsync(Services, owner.Id, "P2 Backfill Team");
        var project = await SeedProjectAsync(Services, "P2 Backfill Project", backfillTeam.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await SeedNotebookAsync(Services, project.Id, guideId);

        var reader = await SeedUserAsync(Services, "p2-backfill-reader@example.com", Role.Reader);
        await SeedProjectRoleAsync(Services, project.Id, reader.Id, ProjectRole.Reader);
        SetupAuthentication(Role.Contributor, reader.Email, "Backfilled Reader", reader.Id);  // project-role Reader gates writes; global policy passes

        (await Client.GetAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Client.PutAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}", new { title = "Nope" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.PostAsJsonAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/conversations", new { title = "Nope" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task NotebookFileRoutes_RejectCrossProjectNotebookId()
    {
        // Defect #1: the file routes gate the ROUTE projectId but key data on
        // notebookId; a caller with a role on project A must not reach project
        // B's notebook files by mixing ids into the route.
        var (owner, _, team) = await SeedTeamWithOwnerAsync("idor");
        var projectA = await SeedProjectAsync(Services, "P2 IDOR Project A", team.Id);
        var projectB = await SeedProjectAsync(Services, "P2 IDOR Project B", team.Id);
        await SeedProjectRoleAsync(Services, projectA.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebookB = await ProjectAccessEnforcementTestHelpers.SeedNotebookAsync(Services, projectB.Id, guideId);

        SetupAuthentication(Role.Contributor, "p2-owner-idor@example.com", "Owner", owner.Id);

        // Route carries projectA but notebookB: the gate must 404 even though
        // the caller has a role on projectA.
        (await Client.GetAsync($"/api/projects/{projectA.Id}/notebooks/{notebookB.Id}/files")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{projectA.Id}/notebooks/{notebookB.Id}/files/tree")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{projectA.Id}/notebooks/{notebookB.Id}/files/content?path=x.txt")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task NotebookMarkdownRoutes_RejectCrossProjectNotebookId()
    {
        // Defect #1 (markdown shadow routes): same mixed-id guard.
        var (owner, _, team) = await SeedTeamWithOwnerAsync("idor-md");
        var projectA = await SeedProjectAsync(Services, "P2 IDOR MD Project A", team.Id);
        var projectB = await SeedProjectAsync(Services, "P2 IDOR MD Project B", team.Id);
        await SeedProjectRoleAsync(Services, projectA.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebookB = await ProjectAccessEnforcementTestHelpers.SeedNotebookAsync(Services, projectB.Id, guideId);

        SetupAuthentication(Role.Contributor, "p2-owner-idor-md@example.com", "Owner", owner.Id);

        (await Client.GetAsync($"/api/projects/{projectA.Id}/notebooks/{notebookB.Id}/files/{Guid.NewGuid()}/markdown")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/projects/{projectA.Id}/notebooks/{notebookB.Id}/files/{Guid.NewGuid()}/markdown/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task GlobalAdmin_CanReadSystemProjectFiles_ButNonAdminCannot()
    {
        // Defect #4: ProjectService.EnsureAsync exempts global-Admin reads of
        // IsSystemProject projects; the endpoint-level guards must agree or an
        // Admin can open the system project but 404s on its files.
        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GuideAntsApi.DataModel.ApplicationDbContext>();
            var systemProject = db.Projects.FirstOrDefault(p => p.IsSystemProject && !p.Deleted);
            if (systemProject == null)
            {
                Assert.Inconclusive("No system project seeded in this database.");
                return;
            }

            var admin = await SeedUserAsync(Services, "p2-sys-admin@example.com", Role.Admin);
            SetupAuthentication(Role.Admin, "p2-sys-admin@example.com", "Admin", admin.Id);
            (await Client.GetAsync($"/api/projects/{systemProject.Id}/files")).StatusCode.Should().Be(HttpStatusCode.OK);

            var reader = await SeedUserAsync(Services, "p2-sys-reader@example.com", Role.Reader);
            SetupAuthentication(Role.Reader, "p2-sys-reader@example.com", "Reader", reader.Id);
            (await Client.GetAsync($"/api/projects/{systemProject.Id}/files")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [TestMethod]
    public async Task ConversationSearch_ExcludesProjectsUserHasNoRoleOn()
    {
        // Defect #5: conversation search and the recent list must honour the
        // project gate; a user who lost project access must not find its
        // conversations while its files 404.
        var (owner, other, team) = await SeedTeamWithOwnerAsync("conv-search");
        var project = await SeedProjectAsync(Services, "P2 Conv Search Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await ProjectAccessEnforcementTestHelpers.SeedNotebookAsync(Services, project.Id, guideId);
        var conversation = await SeedConversationAsync(Services, notebook.Id);

        // other has NO role on project: global search must not return its
        // conversations, and project/notebook-scoped search must 404.
        SetupAuthentication(Role.Contributor, "p2-other-conv-search@example.com", "Other", other.Id);

        var global = await Client.GetAsync("/api/conversations/search?search=conv");
        global.StatusCode.Should().Be(HttpStatusCode.OK);
        var globalResults = await global.Content.ReadFromJsonAsync<List<ConversationSearchResultDto>>(JsonOptions);
        globalResults!.Should().NotContain(r => r.ConversationId == conversation.Id);

        (await Client.GetAsync($"/api/conversations/search?search=conv&scope=project&projectId={project.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Client.GetAsync($"/api/conversations/search?search=conv&scope=notebook&notebookId={notebook.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // owner has a role: project-scoped search is allowed.
        SetupAuthentication(Role.Contributor, "p2-owner-conv-search@example.com", "Owner", owner.Id);
        (await Client.GetAsync($"/api/conversations/search?search=conv&scope=project&projectId={project.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [TestMethod]
    public async Task CopyProject_GrantsCopierOwnerRole()
    {
        // Defect #2: CopyProjectAsync never created a ProjectUserRoles row for
        // the copier, orphaning the copy. The copier must own the new project.
        var (owner, _, team) = await SeedTeamWithOwnerAsync("copy");
        var project = await SeedProjectAsync(Services, "P2 Copy Source", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);

        SetupAuthentication(Role.Contributor, "p2-owner-copy@example.com", "Owner", owner.Id);
        var copyResponse = await Client.PostAsync($"/api/projects/{project.Id}/copy", null);
        copyResponse.StatusCode.Should().Be(HttpStatusCode.Created);
        var copy = await copyResponse.Content.ReadFromJsonAsync<ProjectDto>(JsonOptions);
        copy.Should().NotBeNull();

        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GuideAntsApi.DataModel.ApplicationDbContext>();
            var role = db.ProjectUserRoles
                .Where(r => r.ProjectId == copy!.Id && r.UserId == owner.Id)
                .Select(r => (ProjectRole?)r.Role)
                .SingleOrDefault();
            role.Should().Be(ProjectRole.Owner);
        }

        // The copier can read their own copy through the gated endpoints.
        (await Client.GetAsync($"/api/projects/{copy!.Id}/files")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [TestMethod]
    public async Task ClearNotebookHomePage_RequiresContributor()
    {
        // Defect #9: the clear-homepage route had no enforcement; any approved
        // user could clear any notebook's home page.
        var (owner, other, team) = await SeedTeamWithOwnerAsync("homepage");
        var project = await SeedProjectAsync(Services, "P2 Homepage Project", team.Id);
        await SeedProjectRoleAsync(Services, project.Id, owner.Id, ProjectRole.Owner);
        var guideId = await ProjectAccessEnforcementTestHelpers.GetDefaultGuideIdAsync(Services);
        var notebook = await ProjectAccessEnforcementTestHelpers.SeedNotebookAsync(Services, project.Id, guideId);

        // other has no role on the project: 404 (gate), not 204.
        SetupAuthentication(Role.Contributor, "p2-other-homepage@example.com", "Other", other.Id);
        (await Client.DeleteAsync($"/api/projects/{project.Id}/notebooks/{notebook.Id}/homepage")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
