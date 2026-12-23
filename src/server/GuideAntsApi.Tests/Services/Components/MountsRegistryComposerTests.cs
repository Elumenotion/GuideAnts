using System.Text.Json;
using FluentAssertions;
using GuideAntsApi.DataModel;
using GuideAntsApi.DataModel.Models;
using GuideAntsApi.Services;
using GuideAntsApi.Services.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace GuideAntsApi.Tests.Services.Components;

/// <summary>
/// MountsRegistryComposer (plan AD3/B4): skip-absent-root and per-notebook
/// serialization of recompute+write.
/// </summary>
[TestClass]
public sealed class MountsRegistryComposerTests
{
    [TestMethod]
    public async Task ComposeAndWriteAsync_SkipsNotebookWhoseRootIsAbsent()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = Path.Combine(storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());
        // Root deliberately NOT created.

        await using var db = CreateContext();
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });
        db.Notebooks.Add(new Notebook { Id = notebookId, ProjectId = projectId, Title = "NB", Slug = "nb" });
        await db.SaveChangesAsync();

        var composer = new MountsRegistryComposer(new LegacyStoragePathResolver(storageRoot));
        var wrote = await composer.ComposeAndWriteAsync(db, notebookId);

        wrote.Should().BeFalse();
        Directory.Exists(Path.Combine(root, ".guideants")).Should().BeFalse();
    }

    [TestMethod]
    public async Task ComposeAndWriteAsync_WritesUnionOfHostMountAndSharedLinks()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = Path.Combine(storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());
        Directory.CreateDirectory(root);

        await using var db = CreateContext();
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });
        db.Notebooks.Add(new Notebook { Id = notebookId, ProjectId = projectId, Title = "NB", Slug = "nb" });

        var mountId = Guid.NewGuid();
        db.HostFolderMounts.Add(new HostFolderMount
        {
            Id = mountId,
            ProjectId = projectId,
            Scope = HostFolderMountScope.Project,
            SourceKind = SourceKind.LocalPath,
            DisplayName = "HostShare",
            LeafName = "HostShare",
            MountKey = HostFolderMountKeyDeriver.DeriveMountKey(mountId),
            SourceSpec = @"D:\Data\HostShare",
            ContainerSourcePath = HostFolderMountKeyDeriver.DeriveContainerSourcePath(HostFolderMountKeyDeriver.DeriveMountKey(mountId)),
            Status = HostFolderMountStatus.Active,
            CreatedByUserId = Guid.NewGuid()
        });
        db.HostFolderMountLinks.Add(new HostFolderMountLink
        {
            HostFolderMountId = mountId,
            NotebookId = notebookId,
            LinkRelativePath = "HostShare",
            LinkPhysicalPath = Path.Combine(root, "HostShare"),
            Status = HostFolderMountLinkStatus.Linked
        });

        var folderId = Guid.NewGuid();
        db.SharedWorkingFolders.Add(new SharedWorkingFolder
        {
            Id = folderId,
            ProjectId = projectId,
            Name = "TeamShare",
            FolderKey = "teamshare-" + folderId.ToString("N")[..8],
            Status = SharedWorkingFolderStatus.Active,
            CreatedByUserId = Guid.NewGuid()
        });
        db.SharedWorkingFolderLinks.Add(new SharedWorkingFolderLink
        {
            SharedWorkingFolderId = folderId,
            NotebookId = notebookId,
            LinkRelativePath = "TeamShare",
            LinkPhysicalPath = "/app/ContentFiles/projects/shared/" + projectId + "/teamshare-x",
            Status = SharedWorkingFolderLinkStatus.Linked
        });
        await db.SaveChangesAsync();

        var composer = new MountsRegistryComposer(new LegacyStoragePathResolver(storageRoot));
        var wrote = await composer.ComposeAndWriteAsync(db, notebookId);
        wrote.Should().BeTrue();

        var registryPath = Path.Combine(root, ".guideants", "mounts.json");
        File.Exists(registryPath).Should().BeTrue();

        using var registry = JsonDocument.Parse(await File.ReadAllTextAsync(registryPath));
        var mounts = registry.RootElement.GetProperty("mounts").EnumerateArray().ToList();
        mounts.Should().HaveCount(2);
        mounts.Should().Contain(m =>
            m.GetProperty("leafName").GetString() == "HostShare" &&
            m.GetProperty("containerSourcePath").GetString()!.StartsWith("/app/HostMounts"));
        mounts.Should().Contain(m =>
            m.GetProperty("leafName").GetString() == "TeamShare" &&
            m.GetProperty("writable").GetBoolean());
    }

    [TestMethod]
    public async Task ComposeAndWriteAsync_SerializesConcurrentWritesPerNotebook()
    {
        var storageRoot = CreateTempDirectory();
        var projectId = Guid.NewGuid();
        var notebookId = Guid.NewGuid();
        var root = Path.Combine(storageRoot, projectId.ToString(), "notebooks", notebookId.ToString());
        Directory.CreateDirectory(root);

        await using var db = CreateContext();
        db.Projects.Add(new Project { TeamId = Guid.NewGuid(),  Id = projectId, Title = "P", Slug = "p"  });
        db.Notebooks.Add(new Notebook { Id = notebookId, ProjectId = projectId, Title = "NB", Slug = "nb" });
        await db.SaveChangesAsync();

        var composer = new MountsRegistryComposer(new LegacyStoragePathResolver(storageRoot));

        // Concurrent recomputes for the same notebook must not interleave writes;
        // the registry ends up as a complete, parseable union (no torn file).
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await composer.ComposeAndWriteAsync(db, notebookId);
        })).ToArray();
        await Task.WhenAll(tasks);

        var registryPath = Path.Combine(root, ".guideants", "mounts.json");
        File.Exists(registryPath).Should().BeTrue();
        using var registry = JsonDocument.Parse(await File.ReadAllTextAsync(registryPath));
        registry.RootElement.GetProperty("schemaVersion").GetInt32().Should().Be(1);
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
        var dir = Path.Combine(Path.GetTempPath(), "mrc_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
