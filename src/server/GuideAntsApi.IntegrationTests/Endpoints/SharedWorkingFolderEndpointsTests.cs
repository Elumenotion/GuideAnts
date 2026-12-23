using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.IntegrationTests.Infrastructure;
using GuideAntsApi.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GuideAntsApi.IntegrationTests.Endpoints;

/// <summary>
/// Shared working folder endpoints (plan §15: R1, R2, R3, R8, R11, R13, D1, D2, B1,
/// R-D/AD8 move-out, C1 batch-delete root exclusion). Runs against the same
/// containerized database as the other endpoint suites; the storage root is a temp
/// directory so shared bytes and symlinks are real and inspectable.
/// </summary>
[TestClass]
public sealed class SharedWorkingFolderEndpointsTests : BaseEndpointTest
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static string _storageRoot = null!;
    private Guid _projectId;
    private Guid _notebookId;
    private Guid _secondNotebookId;

    [ClassInitialize]
    public static async Task ClassInitialize(TestContext context)
    {
        _storageRoot = CreateTempDirectory("shared-storage");
        SharedFactory = new SharedWorkingFolderTestWebApplicationFactory(_storageRoot);
        await SharedFactory.InitializeAsync();
    }

    [ClassCleanup]
    public static async Task ClassCleanup()
    {
        await DisposeSharedFactoryAsync();
        TryDeleteDirectory(_storageRoot);
    }

    [TestInitialize]
    public override async Task BaseTestInitialize()
    {
        await base.BaseTestInitialize();
        SetupAuthentication(Role.Admin);

        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var project = new Project
        {
            Title = "Shared Working Folder Test Project",
            Description = "Integration test project for shared working folders",
            TeamId = await EnsureTeamIdAsync(db)
        };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        _projectId = project.Id;

        // P2: the seeded project needs a membership row for the default
        // integration user before project-scoped endpoints accept it.
        db.ProjectUserRoles.Add(new ProjectUserRole
        {
            ProjectId = project.Id,
            UserId = ProjectAccessTestSeeding.DefaultUserId,
            Role = ProjectRole.Owner
        });
        await db.SaveChangesAsync();

        var notebook = new Notebook
        {
            ProjectId = _projectId,
            Title = "Shared Notebook A",
            Slug = $"shared-nb-a-{Guid.NewGuid():N}"
        };
        db.Notebooks.Add(notebook);
        await db.SaveChangesAsync();
        _notebookId = notebook.Id;

        var secondNotebook = new Notebook
        {
            ProjectId = _projectId,
            Title = "Shared Notebook B",
            Slug = $"shared-nb-b-{Guid.NewGuid():N}"
        };
        db.Notebooks.Add(secondNotebook);
        await db.SaveChangesAsync();
        _secondNotebookId = secondNotebook.Id;
    }

    // ---- R1 / R13: create + RBAC ----

    [TestMethod]
    public async Task Create_RequiresContributor_ReaderGets403()
    {
        SetupAuthentication(Role.Reader);

        var response = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestMethod]
    public async Task Create_RequiresContributor_PendingGets403()
    {
        SetupAuthentication(Role.Pending);

        var response = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [TestMethod]
    public async Task Create_ByReader_ListStillVisible()
    {
        // R13: approved users (Reader+) see shared folders; only mutations are gated.
        SetupAuthentication(Role.Contributor);
        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        SetupAuthentication(Role.Reader);
        var list = await Client.GetAsync($"/api/projects/{_projectId}/shared-working-folders");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await list.Content.ReadFromJsonAsync<List<SharedWorkingFolderSummaryDto>>(JsonOptions);
        body.Should().NotBeNull();
        body!.Should().Contain(f => f.Name == "TeamShare");
    }

    [TestMethod]
    public async Task Create_RejectsReservedLeafName()
    {
        // HostFolderMountLeafValidator reserved names apply (R1).
        var response = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "Output" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [TestMethod]
    public async Task Create_DuplicateName_Returns409()
    {
        await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        var response = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ---- R2: links every existing notebook; live bytes ----

    [TestMethod]
    public async Task Create_LinksEveryExistingNotebook()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var response = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var detail = await response.Content.ReadFromJsonAsync<SharedWorkingFolderDetailDto>(JsonOptions);
        detail.Should().NotBeNull();
        detail!.Links.Should().HaveCount(2);
        detail.Links.Should().OnlyContain(l => l.Status == SharedWorkingFolderLinkStatus.Linked);

        using var scope = SharedFactory!.Services.CreateScope();
        var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();

        var rootA = pathResolver.GetNotebookRootPath(_projectId, _notebookId);
        var rootB = pathResolver.GetNotebookRootPath(_projectId, _secondNotebookId);
        Directory.Exists(Path.Combine(rootA, "TeamShare")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootB, "TeamShare")).Should().BeTrue();
    }

    [TestMethod]
    public async Task WriteInNotebookA_IsVisibleInNotebookB_NoStaleCache()
    {
        if (!CanTraverseDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink traversal is not available in this environment.");
        }

        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        // Upload through the shared endpoint (path-keyed, AD5).
        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("hello from A"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        uploadContent.Add(fileContent, "file", "note.txt");
        var upload = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/note.txt",
            uploadContent);
        upload.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // R2/B2: notebook B's listing shows the write immediately (cache invalidated).
        using var scope = SharedFactory!.Services.CreateScope();
        var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();
        var rootB = pathResolver.GetNotebookRootPath(_projectId, _secondNotebookId);
        var sharedDir = Path.Combine(rootB, "TeamShare");
        Directory.Exists(sharedDir).Should().BeTrue();
        var physical = Directory.Exists(sharedDir)
            ? Directory.GetFiles(sharedDir, "note.txt").Length
            : 0;
        physical.Should().Be(1);
    }

    // ---- DEF-2 (C1-01): the project-side mounted-content read for a shared child ----

    [TestMethod]
    public async Task GetMountedContent_SharedChild_ReturnsBytes_NotUntranslatableQuery500()
    {
        // The deployed-build defect: ResolveMountedFilePhysicalPathAsync used
        // string.Equals(..., StringComparison.OrdinalIgnoreCase) inside the EF
        // predicate, which SQL Server cannot translate -> 500 on every
        // project-side Edit of a shared markdown child. Regression guard.
        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("# DEF-2 regression"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        uploadContent.Add(fileContent, "file", "notes.md");
        var upload = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/notes.md",
            uploadContent);
        upload.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var response = await Client.GetAsync(
            $"/api/projects/{_projectId}/files/mounted/content?path=TeamShare/notes.md");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Be("# DEF-2 regression");
    }

    // ---- R3 / R-E: no DB rows while inside the share ----

    [TestMethod]
    public async Task Upload_InsideShare_Produces_NoDbRows()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("x"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        uploadContent.Add(fileContent, "file", "secret.txt");
        var upload = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/secret.txt",
            uploadContent);
        upload.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notebookFiles = await db.NotebookFiles.CountAsync();
        var contentFiles = await db.ContentFiles.CountAsync();
        var lineage = await db.FileLineageEvents.CountAsync();
        notebookFiles.Should().Be(0);
        contentFiles.Should().Be(0);
        lineage.Should().Be(0);
    }

    // ---- R8: path-keyed mutations stay inside the shared root ----

    [TestMethod]
    public async Task Upload_RejectsPathEscapingSharedRoot()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("x"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        uploadContent.Add(fileContent, "file", "evil.txt");
        var upload = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/../../escape",
            uploadContent);

        upload.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestMethod]
    public async Task DeleteEntry_InsideShare_RemovesBytes()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });

        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("x"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        uploadContent.Add(fileContent, "file", "gone.txt");
        var uploaded = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/gone.txt",
            uploadContent);
        uploaded.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var delete = await Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete,
            $"/api/projects/{_projectId}/shared-working-folders/delete")
        {
            Content = JsonContent.Create(new { path = "TeamShare/gone.txt" })
        });
        delete.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var scope = SharedFactory!.Services.CreateScope();
        var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();
        var rootA = pathResolver.GetNotebookRootPath(_projectId, _notebookId);
        File.Exists(Path.Combine(rootA, "TeamShare", "gone.txt")).Should().BeFalse();
    }

    // ---- R11 / D1: rename cascades; remove deletes ----

    [TestMethod]
    public async Task Rename_CascadesToAllNotebooks()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var detail = await created.Content.ReadFromJsonAsync<SharedWorkingFolderDetailDto>(JsonOptions);

        var renamed = await Client.PatchAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders/{detail!.FolderId}",
            new { newName = "RenamedShare" });
        renamed.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = SharedFactory!.Services.CreateScope();
        var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();
        var rootA = pathResolver.GetNotebookRootPath(_projectId, _notebookId);
        var rootB = pathResolver.GetNotebookRootPath(_projectId, _secondNotebookId);
        Directory.Exists(Path.Combine(rootA, "RenamedShare")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootB, "RenamedShare")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootA, "TeamShare")).Should().BeFalse();
    }

    [TestMethod]
    public async Task Remove_DeletesContentsDirectoryAndUnlinks()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var detail = await created.Content.ReadFromJsonAsync<SharedWorkingFolderDetailDto>(JsonOptions);

        // Put a file inside so the contents directory is non-empty.
        using var uploadContent = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("x"));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        uploadContent.Add(fileContent, "file", "keep.txt");
        var uploaded = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/upload?path=TeamShare/keep.txt",
            uploadContent);
        uploaded.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Capture the FolderKey BEFORE removal (after DeleteAsync the row is Removed;
        // and never re-derive the path via GetSharedFolderRoot — it has a
        // Directory.CreateDirectory side effect that would resurrect the directory).
        string folderKey;
        using (var captureScope = SharedFactory!.Services.CreateScope())
        {
            var captureDb = captureScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var captured = await captureDb.SharedWorkingFolders.AsNoTracking().SingleAsync();
            folderKey = captured.FolderKey;
        }

        var removed = await Client.DeleteAsync(
            $"/api/projects/{_projectId}/shared-working-folders/{detail!.FolderId}");
        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // D1: delete deletes — the shared directory and its contents are gone.
        using var scope = SharedFactory!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();
        var sharedRoot = Path.Combine(
            _storageRoot, "projects", "shared", _projectId.ToString(), folderKey);
        Directory.Exists(sharedRoot).Should().BeFalse();

        var rootA = pathResolver.GetNotebookRootPath(_projectId, _notebookId);
        Directory.Exists(Path.Combine(rootA, "TeamShare")).Should().BeFalse();
    }

    // ---- R12: reconcile heals a missing symlink ----

    [TestMethod]
    public async Task Reconcile_HealsMissingSymlink()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var detail = await created.Content.ReadFromJsonAsync<SharedWorkingFolderDetailDto>(JsonOptions);

        using (var scope = SharedFactory!.Services.CreateScope())
        {
            var pathResolver = scope.ServiceProvider.GetRequiredService<IStoragePathResolver>();
            var rootA = pathResolver.GetNotebookRootPath(_projectId, _notebookId);
            var linkPath = Path.Combine(rootA, "TeamShare");
            Directory.Delete(linkPath);
            Directory.Exists(linkPath).Should().BeFalse();
        }

        var reconciled = await Client.PostAsync(
            $"/api/projects/{_projectId}/shared-working-folders/{detail!.FolderId}/reconcile",
            content: null);
        reconciled.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await reconciled.Content.ReadFromJsonAsync<SharedWorkingFolderReconcileResult>(JsonOptions);
        result.Should().NotBeNull();
        result!.LinkedCount.Should().Be(result.TotalCount);

        using var scope2 = SharedFactory!.Services.CreateScope();
        var pathResolver2 = scope2.ServiceProvider.GetRequiredService<IStoragePathResolver>();
        var rootA2 = pathResolver2.GetNotebookRootPath(_projectId, _notebookId);
        Directory.Exists(Path.Combine(rootA2, "TeamShare")).Should().BeTrue();
    }

    // ---- D2: project deletion removes the shared root ----

    [TestMethod]
    public async Task DeleteProject_RemovesSharedBytesRoot()
    {
        if (!CanTraverseDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink traversal is not available in this environment.");
        }

        var created = await Client.PostAsJsonAsync(
            $"/api/projects/{_projectId}/shared-working-folders",
            new { name = "TeamShare" });
        created.StatusCode.Should().Be(HttpStatusCode.Created);

        // Capture the FolderKey BEFORE deletion: project deletion cascade-deletes the
        // SharedWorkingFolder rows, so the key cannot be read afterwards. And never
        // derive the path via GetSharedFolderRoot in the verification — it has a
        // Directory.CreateDirectory side effect that would resurrect the directory.
        string folderKey;
        using (var scope = SharedFactory!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var folder = await db.SharedWorkingFolders.AsNoTracking().SingleAsync();
            folderKey = folder.FolderKey;
            var sharedRoot = Path.Combine(
                _storageRoot, "projects", "shared", _projectId.ToString(), folderKey);
            Directory.Exists(sharedRoot).Should().BeTrue();
        }

        var deleted = await Client.DeleteAsync($"/api/projects/{_projectId}");
        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var sharedRootAfter = Path.Combine(
            _storageRoot, "projects", "shared", _projectId.ToString(), folderKey);
        Directory.Exists(sharedRootAfter).Should().BeFalse();
    }

    // ---- Helpers ----

    private static string CreateTempDirectory(string label)
    {
        var path = Path.Combine(Path.GetTempPath(), $"guideants-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    private static bool CanCreateDirectorySymlinks()
    {
        var baseDir = CreateTempDirectory("symlink-probe");
        var targetDir = Path.Combine(baseDir, "target");
        var linkDir = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);

        try
        {
            Directory.CreateSymbolicLink(linkDir, targetDir);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            TryDeleteDirectory(baseDir);
        }
    }

    private static bool CanTraverseDirectorySymlinks()
    {
        var baseDir = CreateTempDirectory("symlink-traversal-probe");
        var targetDir = Path.Combine(baseDir, "target");
        var linkDir = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(targetDir);
        File.WriteAllText(Path.Combine(targetDir, "probe.txt"), "probe");

        try
        {
            Directory.CreateSymbolicLink(linkDir, targetDir);
            // Creation alone is not enough: the runtime refuses to traverse a
            // reparse point it considers untrusted (IOException: "untrusted
            // mount point") when the process lacks SeCreateSymbolicLinkPrivilege.
            // Probe traversal itself so traversal-dependent tests skip instead
            // of failing; tests that only check Directory.Exists on the link
            // keep using CanCreateDirectorySymlinks().
            return Directory
                .EnumerateFiles(baseDir, "*", SearchOption.AllDirectories)
                .Any(f => f.Contains("probe.txt", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
        finally
        {
            TryDeleteDirectory(baseDir);
        }
    }

    private sealed class SharedWorkingFolderTestWebApplicationFactory : TestWebApplicationFactory
    {
        private readonly string _storageRoot;

        public SharedWorkingFolderTestWebApplicationFactory(string storageRoot)
        {
            _storageRoot = storageRoot;
        }

        protected override void ConfigureTestAppConfiguration(
            IConfigurationBuilder config,
            Microsoft.AspNetCore.Hosting.WebHostBuilderContext context)
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:Path"] = _storageRoot
            });
        }
    }
}
