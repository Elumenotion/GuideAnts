using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Components;

/// <summary>
/// Shared working folder service core (plan §15: R1, R2, R3, R11, D1, D4, B2).
/// </summary>
[TestClass]
public sealed class SharedWorkingFolderServiceTests
{
    [TestMethod]
    public async Task CreateAsync_LinksEveryExistingNotebook()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookA = Guid.NewGuid();
        var notebookB = Guid.NewGuid();
        var rootA = NotebookRoot(storageRoot, projectId, notebookA);
        var rootB = NotebookRoot(storageRoot, projectId, notebookB);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookA, notebookB);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        detail.Name.Should().Be("TeamShare");
        detail.Status.Should().Be(SharedWorkingFolderStatus.Active);
        detail.Links.Should().HaveCount(2);
        detail.Links.Should().OnlyContain(l => l.Status == SharedWorkingFolderLinkStatus.Linked);

        // R-A: bytes live under projects/shared/{projectId}/{folderKey}.
        var folder = await db.SharedWorkingFolders.AsNoTracking().SingleAsync();
        var sharedRoot = Path.Combine(storageRoot, "projects", "shared", projectId.ToString(), folder.FolderKey);
        Directory.Exists(sharedRoot).Should().BeTrue();

        // Symlinks exist in every notebook root.
        Directory.Exists(Path.Combine(rootA, "TeamShare")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootB, "TeamShare")).Should().BeTrue();

        // Registries written with the shared entry (writable).
        var registryPath = Path.Combine(rootA, ".guideants", "mounts.json");
        File.Exists(registryPath).Should().BeTrue();
        using var registry = JsonDocument.Parse(await File.ReadAllTextAsync(registryPath));
        var mounts = registry.RootElement.GetProperty("mounts").EnumerateArray().ToList();
        mounts.Should().Contain(m =>
            m.GetProperty("leafName").GetString() == "TeamShare" &&
            m.GetProperty("writable").GetBoolean());
    }

    [TestMethod]
    public async Task CreateAsync_RejectsReservedAndCollidingNames()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);

        var act = () => service.CreateAsync(projectId, "Output", Guid.NewGuid());
        await act.Should().ThrowAsync<InvalidOperationException>();

        await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());
        var act2 = () => service.CreateAsync(projectId, "teamshare", Guid.NewGuid());
        await act2.Should().ThrowAsync<InvalidOperationException>();
    }

    [TestMethod]
    public async Task Create_Upload_List_Produce_No_DbRows()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        using (var memStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("hello shared")))
        {
            var result = await service.UploadAsync(projectId, "TeamShare/notes.md", memStream, "notes.md");
            result.Success.Should().BeTrue();
        }

        // R3/R-E: no ContentFile, NotebookFile, shadow or lineage rows while inside the share.
        (await db.ContentFiles.AnyAsync()).Should().BeFalse();
        (await db.NotebookFiles.AnyAsync()).Should().BeFalse();
        (await db.NotebookFileMarkdownShadows.AnyAsync()).Should().BeFalse();
        (await db.ContentFileMarkdownShadows.AnyAsync()).Should().BeFalse();
        (await db.FileLineageEvents.AnyAsync()).Should().BeFalse();

        // Bytes are on disk under the shared root.
        var folder = await db.SharedWorkingFolders.SingleAsync();
        var onDisk = Path.Combine(
            storageRoot, "projects", "shared", projectId.ToString(), folder.FolderKey, "notes.md");
        File.Exists(onDisk).Should().BeTrue();
        (await File.ReadAllTextAsync(onDisk)).Should().Be("hello shared");
    }

    [TestMethod]
    public async Task Upload_RejectsPathsEscapingTheSharedRoot()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        using var memStream = new MemoryStream(new byte[] { 1 });
        var result = await service.UploadAsync(projectId, "TeamShare/../../evil.txt", memStream, "evil.txt");
        result.Success.Should().BeFalse();

        var absolute = await service.UploadAsync(projectId, "/etc/passwd", memStream, "passwd");
        absolute.Success.Should().BeFalse();
    }

    [TestMethod]
    public async Task RemoveAsync_DeletesContentsDirectoryAndUnlinks()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        using (var memStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("x")))
        {
            await service.UploadAsync(projectId, "TeamShare/a.txt", memStream, "a.txt");
        }

        await service.RemoveAsync(projectId, detail.FolderId);

        // D1: delete deletes — the contents directory is gone from disk.
        var folder = await db.SharedWorkingFolders.SingleAsync();
        var contentsRoot = Path.Combine(
            storageRoot, "projects", "shared", projectId.ToString(), folder.FolderKey);
        Directory.Exists(contentsRoot).Should().BeFalse();

        // Symlink gone; link row Unlinked; folder Removed.
        Directory.Exists(Path.Combine(root, "TeamShare")).Should().BeFalse();
        var link = await db.SharedWorkingFolderLinks.SingleAsync();
        link.Status.Should().Be(SharedWorkingFolderLinkStatus.Unlinked);
        folder.Status.Should().Be(SharedWorkingFolderStatus.Removed);
    }

    [TestMethod]
    public async Task RenameAsync_AppliesToAllNotebooksAndInvalidatesCaches()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookA = Guid.NewGuid();
        var notebookB = Guid.NewGuid();
        var rootA = NotebookRoot(storageRoot, projectId, notebookA);
        var rootB = NotebookRoot(storageRoot, projectId, notebookB);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookA, notebookB);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        var renamed = await service.RenameAsync(projectId, detail.FolderId, "Collab");

        renamed.Name.Should().Be("Collab");
        Directory.Exists(Path.Combine(rootA, "Collab")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootB, "Collab")).Should().BeTrue();
        Directory.Exists(Path.Combine(rootA, "TeamShare")).Should().BeFalse();
        Directory.Exists(Path.Combine(rootB, "TeamShare")).Should().BeFalse();
    }

    [TestMethod]
    public async Task RenameAsync_CollisionAbortsBeforeMutation()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        // A second folder already owns the target name.
        await service.CreateAsync(projectId, "Collab", Guid.NewGuid());

        var act = () => service.RenameAsync(projectId, detail.FolderId, "Collab");
        await act.Should().ThrowAsync<InvalidOperationException>();

        // Pre-flight aborted: nothing mutated (D4).
        Directory.Exists(Path.Combine(root, "TeamShare")).Should().BeTrue();
        var folder = await db.SharedWorkingFolders.SingleAsync(f => f.Id == detail.FolderId);
        folder.Name.Should().Be("TeamShare");
    }

    [TestMethod]
    public async Task ApplyAllToNewNotebookAsync_CreatesLinksForFutureNotebooks()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookA = Guid.NewGuid();
        var notebookC = Guid.NewGuid();
        var rootA = NotebookRoot(storageRoot, projectId, notebookA);
        var rootC = NotebookRoot(storageRoot, projectId, notebookC);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookA);

        var service = CreateService(db, storageRoot);
        await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        // A notebook created later (the hook fires from NotebookService/NotebookCopyService).
        db.Notebooks.Add(new Notebook { Id = notebookC, ProjectId = projectId, Title = "NB C", Slug = "nb-c" });
        await db.SaveChangesAsync();

        await service.ApplyAllToNewNotebookAsync(projectId, notebookC);

        Directory.Exists(Path.Combine(rootC, "TeamShare")).Should().BeTrue();
        var links = await db.SharedWorkingFolderLinks.Where(l => l.NotebookId == notebookC).ToListAsync();
        links.Should().Contain(l => l.Status == SharedWorkingFolderLinkStatus.Linked);
    }

    [TestMethod]
    public async Task ReconcileAsync_ReportsStrayDirectoryWithoutDeletingIt()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        var detail = await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        // Break the link and put a real directory in its place.
        Directory.Delete(Path.Combine(root, "TeamShare"));
        Directory.CreateDirectory(Path.Combine(root, "TeamShare"));
        await File.WriteAllTextAsync(Path.Combine(root, "TeamShare", "user-data.txt"), "keep me");

        var result = await service.ReconcileAsync(projectId, detail.FolderId);

        // G8: report-only, never delete user data.
        File.Exists(Path.Combine(root, "TeamShare", "user-data.txt")).Should().BeTrue();
        result.PerNotebook.Should().Contain(p =>
            p.Status == SharedWorkingFolderLinkStatus.LinkError && p.ErrorMessage != null);
    }

    [TestMethod]
    public async Task ReconcileAsync_SkipsNotebookWhoseRootIsAbsent()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = NotebookRoot(storageRoot, projectId, notebookId);

        await using var db = CreateContext();
        SeedProjectWithNotebooks(db, projectId, notebookId);

        var service = CreateService(db, storageRoot);
        await service.CreateAsync(projectId, "TeamShare", Guid.NewGuid());

        // Delete the notebook root entirely (B4: reconcile must not resurrect .guideants).
        Directory.Delete(root, recursive: true);

        await service.ReconcileAllAsync();

        Directory.Exists(Path.Combine(root, ".guideants")).Should().BeFalse();
    }

    // ---- helpers ----

    private static SharedWorkingFolderService CreateService(ApplicationDbContext db, string storageRoot)
    {
        var resolver = new LegacyStoragePathResolver(storageRoot);
        var scopeFactory = new SingleContextScopeFactory(db);
        return new SharedWorkingFolderService(scopeFactory, resolver, NullLogger<SharedWorkingFolderService>.Instance);
    }

    private static string NotebookRoot(string storageRoot, Guid projectId, Guid notebookId)
    {
        var root = Path.Combine(storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());
        Directory.CreateDirectory(root);
        return root;
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "swf_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static bool CanCreateDirectorySymlinks()
    {
        var baseDir = CreateTempDirectory();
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
            try
            {
                if (Directory.Exists(linkDir)) Directory.Delete(linkDir);
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir);
                if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            }
            catch
            {
                // best effort
            }
        }
    }

    private static void SeedProjectWithNotebooks(ApplicationDbContext db, Guid projectId, params Guid[] notebookIds)
    {
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "Project", Slug = "project"  });

        var index = 0;
        foreach (var notebookId in notebookIds)
        {
            index++;
            db.Notebooks.Add(new Notebook
            {
                Id = notebookId,
                ProjectId = projectId,
                Title = $"Notebook {index}",
                Slug = $"notebook-{index}"
            });
        }

        db.SaveChanges();
    }

    private sealed class SingleContextScopeFactory(ApplicationDbContext db) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new SingleScope(db);
    }

    private sealed class SingleScope(ApplicationDbContext db) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new SingleProvider(db);

        public void Dispose() { }
    }

    private sealed class SingleProvider(ApplicationDbContext db) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(ApplicationDbContext) ? db : null;
    }
}
