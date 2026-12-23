using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using GuideAntsApi.Services.Core;
using GuideAntsApi.Tests.TestUtils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GuideAntsApi.Tests.Services;

/// <summary>
/// Unit tests for NotebookFileService.CopyAsync - the notebook-tree duplicate
/// behind cut/copy/paste. Covers: duplicate into a subfolder, name collision
/// rejection, and the Copied lineage event.
/// </summary>
[TestClass]
public class NotebookFileServiceCopyTests
{
    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private static IServiceScopeFactory CreateScopeFactory(ApplicationDbContext context)
    {
        var providerMock = new Mock<IServiceProvider>();
        providerMock.Setup(p => p.GetService(typeof(ApplicationDbContext))).Returns(context);

        var scopeMock = new Mock<IServiceScope>();
        scopeMock.SetupGet(s => s.ServiceProvider).Returns(providerMock.Object);

        var scopeFactoryMock = new Mock<IServiceScopeFactory>();
        scopeFactoryMock.Setup(f => f.CreateScope()).Returns(scopeMock.Object);
        return scopeFactoryMock.Object;
    }

    private static NotebookFileService CreateService(
        ApplicationDbContext context,
        string storageRoot,
        out Mock<IFileLineageService> lineageMock)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:Path"] = storageRoot })
            .Build();

        lineageMock = new Mock<IFileLineageService>();
        var sync = NotebookFileSyncTestFactory.Create(CreateScopeFactory(context));

        return new NotebookFileService(
            CreateScopeFactory(context),
            config,
            sync,
            NullLogger<NotebookFileService>.Instance,
            lineageMock.Object,
            Mock.Of<IContentFileService>(),
            Mock.Of<IMarkdownExtractionService>());
    }

    private static (Project project, Notebook notebook, string notebookRoot) SeedProjectNotebook(ApplicationDbContext context, string storageRoot)
    {
        var project = new Project { TeamId = Guid.NewGuid(),  Id = Guid.NewGuid(), Title = "P"  };
        var notebook = new Notebook { Id = Guid.NewGuid(), ProjectId = project.Id, Title = "NB", NotebookTemplateId = Guid.NewGuid() };
        context.Projects.Add(project);
        context.Notebooks.Add(notebook);
        context.SaveChanges();

        var resolver = new LegacyStoragePathResolver(storageRoot);
        var notebookRoot = resolver.GetNotebookRootPath(project.Id, notebook.Id);
        Directory.CreateDirectory(notebookRoot);
        return (project, notebook, notebookRoot);
    }

    [TestMethod]
    public async Task CopyAsync_DuplicatesFileIntoSubfolder_CreatesNewRowWithCopiedLineage()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "nfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, notebookRoot) = SeedProjectNotebook(ctx, storageRoot);

            Directory.CreateDirectory(Path.Combine(notebookRoot, "sub"));
            var sourcePath = Path.Combine(notebookRoot, "source.txt");
            await File.WriteAllTextAsync(sourcePath, "hello copy");

            ctx.NotebookFiles.Add(new NotebookFile
            {
                Id = Guid.NewGuid(),
                NotebookId = notebook.Id,
                RelativePath = "source.txt",
                FileSize = new FileInfo(sourcePath).Length,
                LastModifiedUtc = DateTime.UtcNow,
                FileHash = "abc",
                Created = DateTime.UtcNow
            });
            await ctx.SaveChangesAsync();

            var service = CreateService(ctx, storageRoot, out var lineageMock);
            var result = await service.CopyAsync(project.Id, notebook.Id, "source.txt", "sub");

            result.RelativePath.Should().Be("sub/source.txt");
            result.FileName.Should().Be("source.txt");

            File.Exists(Path.Combine(notebookRoot, "sub", "source.txt")).Should().BeTrue();
            File.Exists(sourcePath).Should().BeTrue();

            var rows = await ctx.NotebookFiles.AsNoTracking()
                .Where(f => f.NotebookId == notebook.Id)
                .ToListAsync();
            rows.Should().HaveCount(2);
            rows.Should().Contain(r => r.RelativePath == "sub/source.txt");

            lineageMock.Verify(l => l.RecordAsync(
                FileKind.Notebook,
                project.Id,
                It.IsAny<Guid>(),
                null,
                FileLineageAction.Copied,
                notebook.Id,
                It.IsAny<string>(),
                true), Times.Once);
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task CopyAsync_NameCollisionInDestination_Throws()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "nfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, notebookRoot) = SeedProjectNotebook(ctx, storageRoot);

            Directory.CreateDirectory(Path.Combine(notebookRoot, "sub"));
            await File.WriteAllTextAsync(Path.Combine(notebookRoot, "source.txt"), "one");
            await File.WriteAllTextAsync(Path.Combine(notebookRoot, "sub", "source.txt"), "two");

            var service = CreateService(ctx, storageRoot, out _);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                () => service.CopyAsync(project.Id, notebook.Id, "source.txt", "sub"));
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task CopyAsync_MissingSource_ThrowsFileNotFound()
    {
        var storageRoot = Path.Combine(Path.GetTempPath(), "nfs_copy_" + Guid.NewGuid());
        Directory.CreateDirectory(storageRoot);
        try
        {
            await using var ctx = CreateContext();
            var (project, notebook, _) = SeedProjectNotebook(ctx, storageRoot);

            var service = CreateService(ctx, storageRoot, out _);
            await Assert.ThrowsExactlyAsync<FileNotFoundException>(
                () => service.CopyAsync(project.Id, notebook.Id, "missing.txt", string.Empty));
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
        }
    }

    [TestMethod]
    public async Task ClipboardCopyAsync_DbFile_DuplicatesAndKeepsSource()
    {
        using var ctx = CreateContext();
        var storageRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(storageRoot);
        var (project, notebook, notebookRoot) = SeedProjectNotebook(ctx, storageRoot);

        Directory.CreateDirectory(Path.Combine(notebookRoot, "Docs"));
        await File.WriteAllTextAsync(Path.Combine(notebookRoot, "Docs", "readme.txt"), "hello");

        var service = CreateService(ctx, storageRoot, out var lineageMock);
        var result = await service.ClipboardCopyAsync(project.Id, notebook.Id, "Docs/readme.txt", "db", "");

        Assert.AreEqual("readme.txt", result.RelativePath);
        Assert.IsTrue(File.Exists(Path.Combine(notebookRoot, "readme.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(notebookRoot, "Docs", "readme.txt")));
        lineageMock.Verify(l => l.RecordAsync(
            It.IsAny<FileKind>(), project.Id, result.Id, null,
            FileLineageAction.Copied, notebook.Id, It.IsAny<string>(), It.IsAny<bool>()), Times.Once);
    }

    [TestMethod]
    public async Task ClipboardCopyAsync_SharedFile_CopiesThroughSymlink_BytesLandInNotebook()
    {
        if (!CanCreateDirectorySymlinks())
        {
            Assert.Inconclusive("Directory symlink creation is not available in this environment.");
        }

        using var ctx = CreateContext();
        var storageRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(storageRoot);
        var (project, notebook, notebookRoot) = SeedProjectNotebook(ctx, storageRoot);

        // A shared working folder on disk + a symlink inside the notebook root,
        // exactly the layout the tree presents to the client. Built the same way
        // NotebookFileServiceSharedRootTests.SeedSharedFolder does it (target
        // three levels up from the notebook root, then down into projects/shared).
        var sharedDir = Path.Combine(
            notebookRoot, "..", "..", "..", "projects", "shared", project.Id.ToString(), "folderkey");
        Directory.CreateDirectory(sharedDir);
        await File.WriteAllTextAsync(Path.Combine(sharedDir, "share.md"), "shared bytes");
        var linkPath = Path.Combine(notebookRoot, "TeamShare");
        Directory.CreateSymbolicLink(linkPath, Path.GetFullPath(sharedDir));

        // This test host account cannot traverse directory symlinks (verified:
        // both .NET symlinks and NTFS junctions are created but not traversable
        // under the SSH test account). Skip rather than assert a false failure;
        // traversal is exercised in production under the service account.
        if (!File.Exists(Path.Combine(linkPath, "share.md")))
        {
            Assert.Inconclusive("Directory symlink traversal is not available for this test account.");
        }

        var service = CreateService(ctx, storageRoot, out _);
        var result = await service.ClipboardCopyAsync(project.Id, notebook.Id, "TeamShare/share.md", "shared", "");

        Assert.AreEqual("share.md", result.RelativePath);
        Assert.IsTrue(File.Exists(Path.Combine(notebookRoot, "share.md")));
        // The shared source is untouched by a copy.
        Assert.IsTrue(File.Exists(Path.Combine(sharedDir, "share.md")));
    }

    private static bool CanCreateDirectorySymlinks()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "wf_clip_probe_" + Guid.NewGuid());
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
            // Delete the reparse point FIRST (Directory.Delete on a symlink
            // removes the link, not the target) - mirroring the proven cleanup
            // order in NotebookFileServiceSharedRootTests.
            try
            {
                if (Directory.Exists(linkDir)) Directory.Delete(linkDir);
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir);
                if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true);
            }
            catch
            {
                /* best effort */
            }
        }
    }

    [TestMethod]
    public async Task ClipboardMoveAsync_DbFile_CopyThenDeleteSource()
    {
        using var ctx = CreateContext();
        var storageRoot = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(storageRoot);
        var (project, notebook, notebookRoot) = SeedProjectNotebook(ctx, storageRoot);

        Directory.CreateDirectory(Path.Combine(notebookRoot, "Docs"));
        await File.WriteAllTextAsync(Path.Combine(notebookRoot, "Docs", "readme.txt"), "hello");

        var service = CreateService(ctx, storageRoot, out _);
        var result = await service.ClipboardMoveAsync(project.Id, notebook.Id, "Docs/readme.txt", "db", "");

        Assert.AreEqual("readme.txt", result.RelativePath);
        Assert.IsTrue(File.Exists(Path.Combine(notebookRoot, "readme.txt")));
        Assert.IsFalse(File.Exists(Path.Combine(notebookRoot, "Docs", "readme.txt")));
    }
}
