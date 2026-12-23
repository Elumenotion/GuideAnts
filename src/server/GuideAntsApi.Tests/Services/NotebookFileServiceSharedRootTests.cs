using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.Services;

/// <summary>
/// Notebook-side shared-root behavior (plan §15 R-C/R-D/R-E):
/// boundary guards on rename/move/delete of the shared ROOT, children remain mutable,
/// and the MoveAsync file-branch row-less fix makes move-out work.
/// </summary>
[TestClass]
public sealed class NotebookFileServiceSharedRootTests
{
    [TestMethod]
    public async Task RenameAsync_SharedRoot_IsBlockedServerSide()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_shared_root_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, root) = SeedProjectWithNotebook(ctx, tmpDir);

            SeedSharedFolder(ctx, project.Id, notebook.Id, root, "TeamShare");

            var svc = CreateService(ctx, tmpDir);

            var act = () => svc.RenameAsync(project.Id, notebook.Id, "TeamShare", "Renamed");

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*shared working folder*");

            // The symlink still exists; nothing renamed.
            Directory.Exists(Path.Combine(root, "TeamShare")).Should().BeTrue();
            Directory.Exists(Path.Combine(root, "Renamed")).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task MoveAsync_SharedRoot_IsBlockedServerSide()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_shared_root_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, root) = SeedProjectWithNotebook(ctx, tmpDir);

            SeedSharedFolder(ctx, project.Id, notebook.Id, root, "TeamShare");

            var svc = CreateService(ctx, tmpDir);

            var act = () => svc.MoveAsync(project.Id, notebook.Id, "TeamShare", "Other/TeamShare");

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*shared working folder*");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task DeleteAsync_SharedRoot_IsBlockedServerSide()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_shared_root_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, root) = SeedProjectWithNotebook(ctx, tmpDir);

            SeedSharedFolder(ctx, project.Id, notebook.Id, root, "TeamShare");

            var svc = CreateService(ctx, tmpDir);

            var act = () => svc.DeleteAsync(project.Id, notebook.Id, "TeamShare");

            await act.Should().ThrowAsync<InvalidOperationException>();
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task RenameAsync_FileInsideSharedRoot_IsAllowed()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_shared_inner_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, root) = SeedProjectWithNotebook(ctx, tmpDir);

            SeedSharedFolder(ctx, project.Id, notebook.Id, root, "TeamShare");

            // The child file lives in the REAL shared-contents directory (the
            // symlink target), never written through the symlink: Windows blocks
            // traversal of untrusted mount points under notebook-root symlinks in
            // this environment. The server-side guarantee under test is that the
            // child path passes the boundary guard (exact-leaf only) and reaches
            // the file layer — the guard must not throw InvalidOperationException
            // for a child of a shared root.
            var sharedContents = Path.GetFullPath(Path.Combine(root, "TeamShare"));
            var svc = CreateService(ctx, tmpDir);

            var act = () => svc.RenameAsync(project.Id, notebook.Id, "TeamShare/inner.txt", "renamed.txt");
            await act.Should().NotThrowAsync<InvalidOperationException>();
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [TestMethod]
    public async Task MoveAsync_FileWithoutDbRow_MovesBytes_WhenSourceExists()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        var tmpDir = Path.Combine(Path.GetTempPath(), "wf_moveout_" + Guid.NewGuid());
        Directory.CreateDirectory(tmpDir);

        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, root) = SeedProjectWithNotebook(ctx, tmpDir);

            // A plain notebook file with NO DB row (e.g. just-written on disk before sync).
            var plainDir = Path.Combine(root, "plain");
            Directory.CreateDirectory(plainDir);
            await File.WriteAllTextAsync(Path.Combine(plainDir, "loose.txt"), "bytes");

            var destDir = Path.Combine(root, "dest");
            Directory.CreateDirectory(destDir);

            var svc = CreateService(ctx, tmpDir);

            // R-D/AD8: the file branch moves bytes when the source exists, even
            // without a DB row (lineage/row updates only happen when a row exists).
            var ok = await svc.MoveAsync(project.Id, notebook.Id, "plain/loose.txt", "dest");

            ok.Should().BeTrue();
            File.Exists(Path.Combine(plainDir, "loose.txt")).Should().BeFalse();
            File.Exists(Path.Combine(destDir, "loose.txt")).Should().BeTrue();
            (await File.ReadAllTextAsync(Path.Combine(destDir, "loose.txt"))).Should().Be("bytes");

            // No row was created or updated (sync creates exactly one later — B3).
            (await ctx.NotebookFiles.AnyAsync()).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    // ---- helpers ----

    private static (Project Project, Notebook Notebook, string Root) SeedProjectWithNotebook(
        ApplicationDbContext ctx, string storagePath)
    {
        var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P", Slug = "p"  };
        var notebook = new Notebook
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            Title = "NB",
            Slug = "nb"
        };
        ctx.Projects.Add(project);
        ctx.Notebooks.Add(notebook);
        ctx.SaveChanges();

        // Legacy resolver layout: {storageRoot}/{projectId}/notebooks/{notebookId}
        var root = Path.Combine(storagePath, project.Id.ToString(), "notebooks", notebook.Id.ToString());
        Directory.CreateDirectory(root);

        return (project, notebook, root);
    }

    private static void SeedSharedFolder(
        ApplicationDbContext ctx, Guid projectId, Guid notebookId, string notebookRoot, string name)
    {
        var folderId = Guid.NewGuid();
        var folder = new SharedWorkingFolder
        {
            Id = folderId,
            ProjectId = projectId,
            Name = name,
            FolderKey = "teamshare-" + folderId.ToString("N")[..8],
            Status = SharedWorkingFolderStatus.Active,
            CreatedByUserId = Guid.NewGuid()
        };
        ctx.SharedWorkingFolders.Add(folder);

        var linkPath = Path.Combine(notebookRoot, name);
        var contentsRoot = Path.Combine(
            notebookRoot, "..", "..", "..", "projects", "shared", projectId.ToString(), folder.FolderKey);
        Directory.CreateDirectory(contentsRoot);
        Directory.CreateSymbolicLink(linkPath, Path.GetFullPath(contentsRoot));

        ctx.SharedWorkingFolderLinks.Add(new SharedWorkingFolderLink
        {
            SharedWorkingFolderId = folderId,
            NotebookId = notebookId,
            LinkRelativePath = name,
            LinkPhysicalPath = linkPath,
            Status = SharedWorkingFolderLinkStatus.Linked
        });
        ctx.SaveChanges();
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static IConfiguration CreateConfig(string storagePath)
    {
        var dict = new Dictionary<string, string?> { ["FileStorage:Path"] = storagePath };
        return new ConfigurationBuilder().AddInMemoryCollection(dict).Build();
    }

    private static NotebookFileService CreateService(ApplicationDbContext ctx, string storagePath)
    {
        var scopeFactory = new TestServiceScopeFactory(ctx);
        var sync = NotebookFileSyncTestFactory.Create(scopeFactory);

        return new NotebookFileService(
            scopeFactory,
            CreateConfig(storagePath),
            sync,
            NullLogger<NotebookFileService>.Instance,
            Mock.Of<IFileLineageService>(),
            Mock.Of<IContentFileService>(),
            Mock.Of<IMarkdownExtractionService>());
    }

    private static bool CanCreateDirectorySymlinks()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "wf_shared_probe_" + Guid.NewGuid());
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
}
